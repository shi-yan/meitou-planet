namespace Meitou.Data.World;

/// <summary>
/// One native zone projected in its anchor's tangent frame. Adjacent tiles share their outer height samples.
/// </summary>
public readonly record struct PlanetTile(PlanetRegion Region, ZoneCoordinate Zone);

/// <summary>
/// A deterministic streaming decision from one published terrain snapshot. The caller applies it through world commands.
/// </summary>
public sealed class PlanetStreaming
{
    /// <summary>
    /// At most one new zone per decision, to bound generation work.
    /// </summary>
    public PlanetTile? Load { get; }

    /// <summary>
    /// Zones outside the retention margin of every player, with no protected occupants or edits.
    /// </summary>
    public IReadOnlyList<PlanetTile> Unload { get; }

    /// <summary>
    /// Request one zone ahead and retain two. An unmounted player belongs to Kenshi and cannot trigger Mars generation.
    /// </summary>
    public PlanetStreaming(PlanetAtlas atlas, IReadOnlyList<PlanetTile> resident, IEnumerable<ZoneCoordinate> players,
        IReadOnlySet<ZoneCoordinate> protectedZones, Func<PlanetTile, bool> available)
    {
        var anchors = players.Distinct().OrderBy(z => z.Y).ThenBy(z => z.X).ToArray();
        var unload = new List<PlanetTile>();
        foreach (var tile in resident)
        {
            if (protectedZones.Contains(tile.Zone) || anchors.Any(p => Distance(tile.Zone, p) <= 2)) continue;

            unload.Add(tile);
        }

        Unload = unload;
        foreach (var player in anchors)
        {
            if (atlas.Owner(player) is not { } region) continue;

            foreach (var offset in Neighbours)
            {
                var zone = new ZoneCoordinate(player.X + offset.X, player.Y + offset.Y);
                var tile = new PlanetTile(region, zone);
                if (protectedZones.Contains(zone) || !atlas.CanExtend(tile) || !available(tile)) continue;

                Load = tile;
                return;
            }
        }
    }

    /// <summary>
    /// Prefer cardinal neighbours before diagonals, independent of the order in which players joined.
    /// </summary>
    static readonly ZoneCoordinate[] Neighbours = [new(1, 0), new(-1, 0), new(0, 1), new(0, -1),
        new(1, 1), new(1, -1), new(-1, 1), new(-1, -1)];

    /// <summary>
    /// Square activation footprint.
    /// </summary>
    static int Distance(ZoneCoordinate a, ZoneCoordinate b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
}
