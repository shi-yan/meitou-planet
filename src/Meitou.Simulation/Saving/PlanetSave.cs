using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation.Construction;

namespace Meitou.Simulation.Saving;

/// <summary>
/// Chart-qualified state on the character's own record, independent of runtime slots and platoon order.
/// </summary>
internal static class PlanetSave
{
    /// <summary>
    /// A versioned field, including the exact location and optional active walk.
    /// </summary>
    const string Key = "meitou planet v1";

    /// <summary>
    /// Optional chart of a settlement, building or loose item.
    /// </summary>
    const string Chart = "meitou planet face";

    /// <summary>
    /// Flat saves omit the field.
    /// </summary>
    internal static void WriteFace(FcsRecord state, PlanetFace face)
    {
        if (face == PlanetFace.PositiveY) state.Ints.Remove(Chart);
        else state.Ints[Chart] = (int)face;
    }

    /// <summary>
    /// Reject corrupted face numbers instead of silently assigning a placement to another continent.
    /// </summary>
    internal static PlanetFace SiteFace(FcsRecord state)
    {
        var face = (PlanetFace)state.Ints.GetValueOrDefault(Chart);
        return Enum.IsDefined(face) ? face : throw new InvalidDataException("Invalid placement chart.");
    }

    /// <summary>
    /// Terrain under a placement when captured. External heightmaps can be replaced between sessions.
    /// </summary>
    const string Datum = "meitou planet ground";

    /// <summary>
    /// Sample in the object's own frame, including local terrain edits.
    /// </summary>
    internal static void WriteGround(World world, FcsRecord state, SurfacePosition at)
    {
        if (world.Planet is not { } planet) return;

        state.Floats[Datum] = (float)planet.Terrain.RayHeight(at);
    }

    /// <summary>
    /// Keep the original altitude on unchanged ground. On changed ground, move walkers to ground or water and retain a structure's foundation offset.
    /// </summary>
    internal static double Rebase(PlanetTerrain? terrain, FcsRecord state, SurfacePosition at, bool walker)
    {
        if (terrain is null || !state.Floats.TryGetValue(Datum, out float saved)) return at.Height;

        double ground = terrain.RayHeight(at);
        if ((float)ground == saved) return at.Height;

        return walker ? Math.Max(ground, WorldWater.Height) : at.Height + (ground - saved);
    }

    /// <summary>
    /// Apply one vertical translation per foundation after loading all parent and mount links. A hillside beneath a shelf or turret
    /// must not move it independently of the floor. A missing or foreign-chart host leaves the site's own ground as the reference.
    /// </summary>
    internal static void RebaseSites(BuildingRegistry buildings, PlanetTerrain? terrain, Dictionary<BuildSite, FcsRecord>? states)
    {
        if (terrain is null || states is null) return;

        var shifts = new Dictionary<BuildSite, double>();
        foreach (var site in states.Keys)
        {
            var root = buildings.TownRoot(site);
            if (root.Face != site.Face || !states.ContainsKey(root)) root = site;
            if (!shifts.TryGetValue(root, out double shift))
            {
                var at = root.Position;
                shift = Rebase(terrain, states[root], new(root.Face, at.X, at.Z, 0), false);
                shifts.Add(root, shift);
            }

            if (shift != 0) site.MoveTo(site.Position with { Y = (float)(site.Position.Y + shift) }, site.Rotation);
        }
    }

    /// <summary>
    /// Store double coordinates without losing precision to FCS floats.
    /// </summary>
    internal static void WriteActor(World world, FcsRecord state, SurfacePosition at, SurfacePosition? goal)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        WriteGround(world, state, at);
        Point(writer, at);
        if (goal is { } destination) Point(writer, destination);

        state.Strings[Key] = Convert.ToBase64String(stream.ToArray());
    }

    /// <summary>
    /// The chart precedes three little-endian doubles.
    /// </summary>
    static void Point(BinaryWriter writer, SurfacePosition point)
    {
        writer.Write((byte)point.Face);
        writer.Write(point.X);
        writer.Write(point.Z);
        writer.Write(point.Height);
    }

    /// <summary>
    /// Reject invalid addresses before exposing them to streaming.
    /// </summary>
    static SurfacePosition Point(BinaryReader reader)
    {
        var point = new SurfacePosition((PlanetFace)reader.ReadByte(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());
        const int half = WorldLayout.HalfWorldSize;
        if (!Enum.IsDefined(point.Face) || !(Math.Abs(point.X) <= half && Math.Abs(point.Z) <= half && double.IsFinite(point.Height)))
            throw new InvalidDataException("Invalid planetary address.");

        return point;
    }

    /// <summary>
    /// A reset or a platoon that has already moved takes its new coordinates on its own face.
    /// </summary>
    internal static (SurfacePosition At, SurfacePosition? Goal)? ReadActor(World world, FcsRecord? state, Vector3 position)
    {
        if (state is null || !state.Strings.TryGetValue(Key, out var value)) return null;
        if (world.Planet is not { } planet) throw new InvalidDataException("Planetary character requires a planet.");

        var (at, goal) = Decode(value);
        if ((float)at.X == position.X && (float)at.Z == position.Z)
            return (at with { Height = Rebase(planet.Terrain, state, at, true) }, goal);

        var moved = PlanetSurface.Resolve(at.Face, position.X, position.Z);
        return (moved with { Height = planet.Terrain.TravelHeight(moved) }, null);
    }

    /// <summary>
    /// Locate an unloaded character without allocating a live character slot.
    /// </summary>
    internal static SurfacePosition? Stored(FcsRecord? state) =>
        state is not null && state.Strings.TryGetValue(Key, out var value) ? Decode(value).At : null;

    /// <summary>
    /// A record has one address, or two while walking.
    /// </summary>
    static (SurfacePosition At, SurfacePosition? Goal) Decode(string value)
    {
        using var stream = new MemoryStream(Convert.FromBase64String(value));
        if (stream.Length is not (25 or 50)) throw new InvalidDataException("Invalid planetary character.");

        using var reader = new BinaryReader(stream);
        return (Point(reader), stream.Length == 50 ? Point(reader) : null);
    }

    /// <summary>
    /// One framed edit stream per face in enum order. An empty edit set still identifies a planet save.
    /// </summary>
    internal static byte[] Write(PlanetTerrain terrain)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("MPL1"u8);
        foreach (var face in Enum.GetValues<PlanetFace>())
        {
            writer.Write(terrain.HasTerrain(face));
            var edits = SaveTerrainPatches.Write(terrain.Patches(face)) ?? [];
            writer.Write(edits.Length);
            writer.Write(edits);
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Validate all faces before installing any edit. Flat saves can be imported onto the home face.
    /// </summary>
    internal static void Restore(World world, byte[]? bytes)
    {
        if (bytes is null) return;
        if (world.Planet is not { } planet) throw new InvalidDataException("Planetary save requires a planet.");

        using var stream = new MemoryStream(bytes);
        using var reader = new BinaryReader(stream);
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("MPL1"u8)) throw new InvalidDataException("Unknown planet format.");

        var patches = new Dictionary<PlanetFace, TerrainPatches>();
        foreach (var face in Enum.GetValues<PlanetFace>())
        {
            if (reader.ReadByte() != (planet.Terrain.HasTerrain(face) ? 1 : 0)) throw new InvalidDataException("Different planet layout.");

            int length = reader.ReadInt32();
            if (length < 0 || length > stream.Length - stream.Position) throw new InvalidDataException("Invalid face size.");
            patches[face] = length == 0 ? TerrainPatches.Empty
                : SaveTerrainPatches.Read(reader.ReadBytes(length)) ?? throw new InvalidDataException("Invalid planetary edits.");
        }

        if (stream.Position != stream.Length) throw new InvalidDataException("Unexpected planetary data.");
        foreach (var (face, patch) in patches) planet.Terrain.SetPatches(face, patch);
    }
}
