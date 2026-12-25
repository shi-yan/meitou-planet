using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// Reserve the central sixteen zones of the biome grid for generated windows only while home is distant or seen from its rim.
/// The matching paint atlas has the same layout at paint resolution. Home paint and colour retain the full native window.
/// </summary>
internal sealed class PlanetMaterials
{
    /// <summary>
    /// Slots include a gutter and align to whole zones.
    /// </summary>
    internal const int SlotZones = MarsLandscape.WindowZones + 1;

    /// <summary>
    /// Pixels across both slots.
    /// </summary>
    internal static readonly int PaintSide = 2 * SlotZones * MapPatch.GridSize(MapKind.Paint) / WorldLayout.ZoneCount;

    /// <summary>
    /// One worker per generated face, retained on a turn back.
    /// </summary>
    readonly Dictionary<PlanetFace, MarsMaterialWindow> _windows = [];

    /// <summary>
    /// Sources within reach of the eye, in their own chart coordinates.
    /// </summary>
    internal readonly Dictionary<PlanetFace, Vector3> Eyes = [];

    /// <summary>
    /// Current projection.
    /// </summary>
    internal PlanetFace View { get; private set; }

    /// <summary>
    /// Requested atlas. The renderer publishes it with the corresponding biome cells.
    /// </summary>
    internal Atlas Requested { get; private set; } = new(MapPatches.Empty(MapKind.Biome), []);

    /// <summary>
    /// Only visible workers can hold up a capture.
    /// </summary>
    internal bool Idle => Eyes.Keys.All(face => !_windows.TryGetValue(face, out var window) || window.Idle);

    /// <summary>
    /// Keep each approaching face warm before the camera can reach its border, including both neighbours at corners.
    /// </summary>
    internal void Update(PlanetFace view, Vector3 eye, IReadOnlyDictionary<PlanetFace, MarsLandscape> landscapes, MapPatches home)
    {
        View = view;
        Locate(view, eye, Eyes);
        int count = 0;
        Dictionary<PlanetFace, GroundMaps>? changed = null;
        foreach (var (face, centre) in Eyes)
        {
            if (!landscapes.TryGetValue(face, out var landscape)) continue;
            if (!_windows.TryGetValue(face, out var window)) _windows[face] = window = new();

            var maps = window.Update(face, landscape, centre);
            if (maps is null || maps.Paint.IsEmpty) continue;

            count++;
            if (ReferenceEquals(maps, Requested.Sources.GetValueOrDefault(face))) continue;
            changed ??= new(Requested.Sources);
            changed[face] = maps;
        }

        if (changed is null && count == Requested.Sources.Count && ReferenceEquals(home, Requested.Home)) return;

        changed ??= new(Requested.Sources);
        foreach (var face in Requested.Sources.Keys)
            if (!Eyes.ContainsKey(face) || !landscapes.ContainsKey(face)) changed.Remove(face);

        Requested = new(home, changed);
    }

    /// <summary>
    /// Use the closest point on each edge, just across the seam to select its owner.
    /// </summary>
    internal static void Locate(PlanetFace view, Vector3 eye, Dictionary<PlanetFace, Vector3> eyes)
    {
        const int edge = WorldLayout.HalfWorldSize, reach = 6 * WorldLayout.ZoneSize;
        float x = Math.Clamp(eye.X, -edge, edge), z = Math.Clamp(eye.Z, -edge, edge);
        eyes.Clear();
        eyes[view] = eye;
        if (Math.Abs(x) >= edge - reach) Add(PlanetSurface.Resolve(view, Math.CopySign(edge + 1, x), z));
        if (Math.Abs(z) >= edge - reach) Add(PlanetSurface.Resolve(view, x, Math.CopySign(edge + 1, z)));

        void Add(SurfacePosition p) => eyes[p.Face] = new((float)p.X, eye.Y, (float)p.Z);
    }

    /// <summary>
    /// Immutable placement shared by the biome worker and GPU uploads.
    /// </summary>
    internal sealed class Atlas(MapPatches home, Dictionary<PlanetFace, GroundMaps> sources)
    {
        /// <summary>
        /// Native biome edits.
        /// </summary>
        internal readonly MapPatches Home = home;

        /// <summary>
        /// Original face-local maps.
        /// </summary>
        internal readonly Dictionary<PlanetFace, GroundMaps> Sources = sources;

        /// <summary>
        /// Native first sample in xy and virtual biome origin in zw, in world units.
        /// </summary>
        internal Vector4 Placement(PlanetFace face)
        {
            int slot = face switch
            {
                PlanetFace.NegativeY => 0,
                PlanetFace.PositiveX => 1,
                PlanetFace.NegativeX => 2,
                PlanetFace.NegativeZ => 3,
                _ => throw new ArgumentOutOfRangeException(nameof(face))
            };
            var first = Sources[face].Paint.All[0];
            float unit = MapPatch.SampleSize(MapKind.Paint);
            const int span = SlotZones * WorldLayout.ZoneSize;
            return new(first.Column0 * unit - WorldLayout.HalfWorldSize, first.Row0 * unit - WorldLayout.HalfWorldSize,
                (slot % 2 - 1) * span, (slot / 2 - 1) * span);
        }

        /// <summary>
        /// Address a zone in the separate paint texture, whose centre corresponds to biome world (0,0).
        /// </summary>
        internal (int X, int Z) PaintOrigin(PlanetFace face, MapPatch tile)
        {
            var p = Placement(face);
            float unit = MapPatch.SampleSize(MapKind.Paint);
            int offset = PaintSide / 2 - MapPatch.GridSize(MapKind.Paint) / 2;
            return (tile.Column0 + offset + (int)((p.Z - p.X) / unit), tile.Row0 + offset + (int)((p.W - p.Y) / unit));
        }

        /// <summary>
        /// Keep ownership masks and layer order intact. Distinct IDs prevent coincident climate layers replacing each other.
        /// </summary>
        internal MapPatches Biomes()
        {
            var result = Home;
            float unit = MapPatch.SampleSize(MapKind.Biome);
            foreach (var (face, maps) in Sources)
            {
                var p = Placement(face);
                foreach (var patch in maps.Biome.All)
                {
                    int x = patch.Column0 + (int)((p.Z - p.X) / unit), z = patch.Row0 + (int)((p.W - p.Y) / unit);
                    result = result.With(patch.Placed(face + "/" + patch.Id, x, z));
                }
            }

            return result;
        }
    }
}
