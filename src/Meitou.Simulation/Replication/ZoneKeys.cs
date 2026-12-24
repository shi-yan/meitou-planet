using Meitou.Data.World;

namespace Meitou.Simulation.Replication;

/// <summary>
/// Flat worlds put X in the high 16 bits and Y in the low 16 (both as signed 16-bit numbers, so a position beyond the world's
/// edge keeps its own zone). Planet worlds use dense face, row and column indices.
/// </summary>
public static class ZoneKeys
{
    /// <summary>
    /// The key of <paramref name="zone"/>.
    /// </summary>
    public static int KeyOf(ZoneCoordinate zone) => unchecked((int)(((uint)(ushort)zone.X << 16) | (ushort)zone.Y));

    /// <summary>
    /// The zone <paramref name="key"/> names.
    /// </summary>
    public static ZoneCoordinate ZoneOf(int key) => new((short)(key >> 16), (short)(key & 0xFFFF));

    /// <summary>
    /// The key of the zone a position stands in (<see cref="WorldLayout.ZoneOf"/>).
    /// </summary>
    public static int KeyAt(float x, float z) => KeyOf(WorldLayout.ZoneOf(x, z));

    /// <summary>
    /// The keys of the 3 by 3 zones round <paramref name="centre"/>: what a client holds for its view.
    /// </summary>
    public static IEnumerable<int> Around(int centre)
    {
        var zone = ZoneOf(centre);

        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dy = -1; dy <= 1; dy++) yield return KeyOf(new ZoneCoordinate(zone.X + dx, zone.Y + dy));
        }
    }

    /// <summary>
    /// A unique stream per planetary tile. No face occupies coordinates in another chart.
    /// </summary>
    public static int SurfaceKey(PlanetZone zone)
    {
        if (!Enum.IsDefined(zone.Face) || !zone.Local.IsInsideGrid) throw new ArgumentOutOfRangeException(nameof(zone));

        const int size = WorldLayout.ZoneCount;
        return ((int)zone.Face * size + zone.Local.Y) * size + zone.Local.X;
    }

    /// <summary>
    /// Decode a planetary stream independently of the current view.
    /// </summary>
    public static PlanetZone SurfaceZone(int key)
    {
        const int size = WorldLayout.ZoneCount;
        var face = (PlanetFace)(key / (size * size));
        if (key < 0 || !Enum.IsDefined(face)) throw new ArgumentOutOfRangeException(nameof(key));

        return new(face, new(key % size, key / size % size));
    }

    /// <summary>
    /// Neighbours sharing an edge or vertex. Step along the in-bounds axis first to preserve orientation at a seam.
    /// A cube vertex has three incident tiles, so there is no fourth tile diagonally beyond a corner.
    /// </summary>
    public static IEnumerable<int> AroundSurface(int centre)
    {
        var zone = SurfaceZone(centre);
        for (int dx = -1; dx <= 1; dx++)
        for (int dz = -1; dz <= 1; dz++)
        {
            var local = new ZoneCoordinate(zone.Local.X + dx, zone.Local.Y + dz);
            if (local.IsInsideGrid) yield return SurfaceKey(new(zone.Face, local));
            else if ((uint)local.X < WorldLayout.ZoneCount)
                yield return SurfaceKey(new PlanetZone(zone.Face, new(local.X, zone.Local.Y)).Neighbour(0, dz));
            else if ((uint)local.Y < WorldLayout.ZoneCount)
                yield return SurfaceKey(new PlanetZone(zone.Face, new(zone.Local.X, local.Y)).Neighbour(dx, 0));
        }
    }
}
