using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Movement-driven residency in a shared authoritative world.
/// </summary>
public class PlanetStreamingTests
{
    /// <summary>
    /// A tile entering the atlas shares the exact edge projection, then returns to the native chart on eviction.
    /// </summary>
    [Fact]
    public void An_extension_round_trips_and_leaves_the_original_view_unchanged()
    {
        var region = new PlanetRegion(new(42, 34), new(PlanetFace.PositiveX, 49000, -39000));
        var initial = new PlanetAtlas(region);
        var plan = new PlanetStreaming(initial, [], [new(43, 34)], new HashSet<ZoneCoordinate>(), _ => true);
        var tile = Assert.IsType<PlanetTile>(plan.Load);
        Assert.Equal(new ZoneCoordinate(44, 34), tile.Zone);

        var extended = initial.WithTiles([tile]);
        var edge = region.Origin + new Vector2(PlanetRegion.Radius, 0);
        var address = extended.Address(new Vector3(edge.X, 290, edge.Y));
        Assert.Equal(region.Address(edge, 290), address);
        Assert.True(extended.TryLocal(address, out var restored));
        Assert.Equal(edge, restored);
        Assert.False(initial.TryLocal(address, out _));
        Assert.Equal(PlanetFace.PositiveY, initial.Address(new Vector3(edge.X, 290, edge.Y)).Face);

        var away = new PlanetStreaming(extended, [tile], [new(40, 34)], new HashSet<ZoneCoordinate>(), _ => false);
        Assert.Equal(tile, Assert.Single(away.Unload));
        Assert.Null(away.Load);
    }

    /// <summary>
    /// Crossing the old limit grows a second ring. Distant players, inhabitants and edits keep their own tiles.
    /// </summary>
    [Fact]
    public void Retain_all_parties_and_protected_ground_regardless_of_player_order()
    {
        var a = new PlanetRegion(new(42, 34), new(PlanetFace.PositiveX, 49000, -39000));
        var b = new PlanetRegion(new(42, 11), new(PlanetFace.PositiveX, 49000, 49000));
        var first = new PlanetTile(a, new(44, 34));
        var second = new PlanetTile(b, new(44, 11));
        var occupied = new PlanetTile(b, new(39, 11));
        PlanetTile[] resident = [first, second, occupied];
        var atlas = new PlanetAtlas(a, b).WithTiles(resident);
        var blocked = new HashSet<ZoneCoordinate> { occupied.Zone, new(45, 34) };
        ZoneCoordinate[] players = [first.Zone, b.Centre];

        var plan = new PlanetStreaming(atlas, resident, players, blocked, t => t.Zone.Y > 34);
        var reverse = new PlanetStreaming(atlas, resident, players.Reverse(), blocked, t => t.Zone.Y > 34);
        Assert.Empty(plan.Unload);
        Assert.Empty(reverse.Unload);
        Assert.Equal(new PlanetTile(a, new(44, 35)), plan.Load);
        Assert.Equal(plan.Load, reverse.Load);

        var gone = new PlanetStreaming(atlas, resident, [first.Zone], blocked, _ => false);
        Assert.Equal(second, Assert.Single(gone.Unload));
    }
}
