using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Planet;

/// <summary>
/// Simulation-thread bounds of the same placed meshes that the client draws. Walking uses the trunk cutter, flight the entire crown.
/// </summary>
public sealed class PlanetCanopy : IDisposable
{
    /// <summary>
    /// World bounds including leaves, and the ground cutter.
    /// </summary>
    readonly record struct Tree(Vector3 Min, Vector3 Max, Vector3 Root, float Cutter);

    /// <summary>
    /// Layout sources live as long as the planet.
    /// </summary>
    readonly GameInstall _install;
    /// <summary>
    /// Home has its own overlay, levels and fixed towns.
    /// </summary>
    readonly FoliageWorld _home;
    /// <summary>
    /// Independent generated landscapes.
    /// </summary>
    readonly IReadOnlyDictionary<PlanetFace, MarsLandscape> _landscapes;
    /// <summary>
    /// Read mesh bounds once per asset.
    /// </summary>
    readonly Dictionary<string, (Vector3 Min, Vector3 Max)?> _bounds = [];
    /// <summary>
    /// Small cache for the current leg. Eviction changes only the cost of the next query.
    /// </summary>
    readonly Dictionary<PlanetZone, Tree[]> _zones = [];
    /// <summary>
    /// Explicit FIFO order. Dictionary slots are reused immediately after removal.
    /// </summary>
    readonly Queue<PlanetZone> _order = new();
    /// <summary>
    /// Player-owned clearings, separated by chart.
    /// </summary>
    readonly Dictionary<PlanetFace, List<FoliageTown>> _towns = [];
    /// <summary>
    /// Radius used by the renderer.
    /// </summary>
    readonly float _range;
    /// <summary>
    /// Last building changes applied to the cache.
    /// </summary>
    (long Revision, int Moves) _seen = (-1, 0);
    /// <summary>
    /// Track edits to original terrain and paint.
    /// </summary>
    TerrainPatches? _terrain;
    /// <summary>
    /// Original map edits used by the cached zones.
    /// </summary>
    GroundMaps? _maps;

    /// <summary>
    /// Use the same load order on both continents.
    /// </summary>
    internal PlanetCanopy(GameInstall install, GameDatabase db, WorldLevelData levels, MarsLandscape? mars,
        IReadOnlyDictionary<PlanetFace, MarsLandscape>? landscapes = null)
    {
        _install = install;
        _home = new(install, db, levels);
        _range = FoliageWorld.OutpostRange(db);
        if (landscapes is null)
        {
            var single = new Dictionary<PlanetFace, MarsLandscape>();
            if (mars is not null) single.Add(mars.Face, mars);
            landscapes = single;
        }

        _landscapes = landscapes;
        foreach (var face in landscapes.Keys) _towns[face] = [];
    }

    /// <summary>
    /// A moved outpost can clear a different set of trees.
    /// </summary>
    internal void Refresh(World world)
    {
        var edits = TerrainEditLayer.Shared;
        var stamp = (world.Buildings.Revision, world.Buildings.Moves);
        if (_seen == stamp && _terrain == edits.Current && ReferenceEquals(_maps, edits.Maps)) return;

        _seen = stamp;
        _terrain = edits.Current;
        _maps = edits.Maps;
        _zones.Clear();
        _order.Clear();
        foreach (var towns in _towns.Values) towns.Clear();
        var home = new List<FoliageTown>();
        foreach (var town in world.Buildings.Towns)
        {
            var entry = new FoliageTown(new(town.Position.X, town.Position.Z), _range, Owned: true);
            if (town.Face == PlanetFace.PositiveY) home.Add(entry);
            if (_towns.TryGetValue(town.Face, out var towns)) towns.Add(entry);
        }

        _home.ExtraTowns = home;
    }

    /// <summary>
    /// Highest crown intersecting a swept footprint above its lower limit. Negative infinity means clear.
    /// </summary>
    public float Top(PlanetFace face, Vector3 min, Vector3 max) => Query(face, min, max, false);

    /// <summary>
    /// A walker may pass under branches but not through the cutter.
    /// </summary>
    public bool BlocksFoot(SurfacePosition at, double radius)
    {
        var centre = new Vector3((float)at.X, (float)at.Height, (float)at.Z);
        var extent = new Vector3((float)radius, 0, (float)radius);
        return float.IsFinite(Query(at.Face, centre - extent, centre + extent, true));
    }

    /// <summary>
    /// Include neighbouring roots for overhanging branches.
    /// </summary>
    float Query(PlanetFace face, Vector3 min, Vector3 max, bool foot)
    {
        if (face != PlanetFace.PositiveY && !_landscapes.ContainsKey(face)) return float.NegativeInfinity;

        const float reach = ZoneGeometryGatherer.FoliageReach;
        var first = WorldLayout.ZoneOf(min.X - reach, min.Z - reach);
        var last = WorldLayout.ZoneOf(max.X + reach, max.Z + reach);
        float top = float.NegativeInfinity;
        for (int z = Math.Max(0, first.Y); z <= Math.Min(WorldLayout.ZoneCount - 1, last.Y); z++)
        for (int x = Math.Max(0, first.X); x <= Math.Min(WorldLayout.ZoneCount - 1, last.X); x++)
        {
            foreach (var tree in Zone(new(face, new(x, z))))
            {
                if (foot)
                {
                    float r = tree.Cutter;
                    if (r > 0 && tree.Root.X + r >= min.X && tree.Root.X - r <= max.X && tree.Root.Z + r >= min.Z && tree.Root.Z - r <= max.Z
                        && min.Y <= tree.Max.Y) return tree.Max.Y;
                    continue;
                }

                if (tree.Max.X < min.X || tree.Min.X > max.X || tree.Max.Z < min.Z || tree.Min.Z > max.Z) continue;
                if (tree.Max.Y >= min.Y && tree.Min.Y <= max.Y) top = Math.Max(top, tree.Max.Y);
            }
        }

        return top;
    }

    /// <summary>
    /// Grouping transfers instances to GPU batches, so read the original placement list.
    /// </summary>
    Tree[] Zone(PlanetZone key)
    {
        if (_zones.TryGetValue(key, out var cached)) return cached;

        var layout = key.Face == PlanetFace.PositiveY
            ? _home.Zone(key.Local)
            : _landscapes[key.Face].Layout(key.Local, _home.Catalog, false, _towns[key.Face]).Zone;
        var trees = new List<Tree>();
        foreach (var item in layout.Instances)
        {
            float cutter = item.Mesh.Record.GetFloat("navmesh cutter") * item.Scale;
            var min = item.Position;
            var max = item.Position;
            Expand(item.Mesh.MeshPath, item.Transform, ref min, ref max);
            if (item.Mesh.LeavesMesh is { Length: > 0 } leaves) Expand(leaves, item.Transform, ref min, ref max);
            if (cutter <= 0 && max.Y - min.Y < 10) continue;

            trees.Add(new(min, max, item.Position, cutter));
        }

        if (_zones.Count >= 16) _zones.Remove(_order.Dequeue());
        _order.Enqueue(key);
        return _zones[key] = trees.ToArray();
    }

    /// <summary>
    /// Transform all eight corners, including instance scale and tilt.
    /// </summary>
    void Expand(string path, Matrix4x4 transform, ref Vector3 min, ref Vector3 max)
    {
        if (!_bounds.TryGetValue(path, out var found)) _bounds[path] = found = ZoneGeometryGatherer.ReadMeshBounds(_install, path);
        if (found is not { } box) return;

        for (int i = 0; i < 8; i++)
        {
            var point = new Vector3((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y,
                (i & 4) == 0 ? box.Min.Z : box.Max.Z);
            var world = Vector3.Transform(point, transform);
            min = Vector3.Min(min, world);
            max = Vector3.Max(max, world);
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _home.Dispose();
}
