using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Routing for simultaneous native reservations, independent of which player is observed.
/// </summary>
public class PlanetAtlasTests
{
    /// <summary>
    /// Equal chart addresses on distinct faces must stay separate even with observers interleaved.
    /// </summary>
    [Fact]
    public void Two_regions_and_home_round_trip_independently()
    {
        var a = new PlanetRegion(new(59, 52), new(PlanetFace.PositiveX, 12000, -5000));
        var b = new PlanetRegion(new(59, 11), new(PlanetFace.NegativeX, 12000, -5000));
        var atlas = new PlanetAtlas(a, b);
        var home = new Vector3(12000, 200, -5000);
        Assert.Equal(new SurfacePosition(PlanetFace.PositiveY, 12000, -5000, 200), atlas.Address(home));

        foreach (var region in new[] { a, b, a })
        foreach (int x in new[] { -PlanetRegion.Radius, 0, PlanetRegion.Radius - 1 })
        foreach (int z in new[] { -PlanetRegion.Radius, 0, PlanetRegion.Radius - 1 })
        {
            var local = region.Origin + new Vector2(x, z);
            var point = atlas.Address(new Vector3(local.X, 330, local.Y));
            Assert.Equal(region.Site.Face, point.Face);
            Assert.Equal(330, point.Height);
            Assert.True(atlas.TryLocal(point, out var restored));
            Assert.Equal(local, restored);
        }

        Assert.False(atlas.TryLocal(new(PlanetFace.PositiveY, a.Origin.X, a.Origin.Y), out _));
        Assert.False(atlas.TryLocal(new(PlanetFace.PositiveX, 90000, 0), out _));
    }

    /// <summary>
    /// A collision in either coordinate space makes the reservation list invalid.
    /// </summary>
    [Fact]
    public void Reject_overlapping_blocks_and_overlapping_planet_locations()
    {
        var a = new PlanetRegion(new(59, 52), new(PlanetFace.PositiveX, -70000, 50000));
        var native = new PlanetRegion(new(58, 53), new(PlanetFace.PositiveX, 80000, 0));
        var planet = new PlanetRegion(new(59, 11), new(PlanetFace.PositiveX, -71000, 50000));
        Assert.Throws<ArgumentException>(() => new PlanetAtlas(a, native));
        Assert.Throws<ArgumentException>(() => new PlanetAtlas(a, planet));
    }
}
