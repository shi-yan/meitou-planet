using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Planet;
using Meitou.Tests.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Geometry and surface travel on six copies of a map.
/// </summary>
public class PlanetSurfaceTests
{
    /// <summary>
    /// Steps along map axes.
    /// </summary>
    static readonly (int X, int Z)[] Steps = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    /// <summary>
    /// Projection, inverse and tangent basis agree off axis, at the edge and at every corner.
    /// </summary>
    [Fact]
    public void Projection_preserves_position_height_and_local_vectors()
    {
        const int half = WorldLayout.HalfWorldSize;
        var local = new Vector3d(2, -5, 11);
        foreach (var face in Enum.GetValues<PlanetFace>())
        foreach (int x in new[] { -half, 0, 53121, half })
        foreach (int z in new[] { -half, -76121, 0, half })
        {
            var p = new SurfacePosition(face, x, z, 456);
            var back = PlanetSurface.FromCartesian(p.Cartesian);
            Assert.True(back.Zone.Local.IsInsideGrid);
            Assert.InRange((p.Cartesian - back.Cartesian).Length, 0, 1e-8);
            Assert.Equal(p.Height, back.Height, 8);

            var frame = PlanetSurface.Frame(p);
            Assert.InRange((frame.Local(frame.Global(local)) - local).Length, 0, 1e-12);
        }
    }

    /// <summary>
    /// Each of the 24 directed edges matches the same physical midpoint on the adjacent face, including reversed edges.
    /// </summary>
    [Fact]
    public void Every_boundary_zone_has_a_reciprocal_neighbour()
    {
        foreach (var face in Enum.GetValues<PlanetFace>())
        foreach (var (dx, dz) in Steps)
        for (int i = 0; i < WorldLayout.ZoneCount; i++)
        {
            var zone = new PlanetZone(face, new(Boundary(dx, i), Boundary(dz, i)));
            var other = zone.Neighbour(dx, dz);
            Assert.NotEqual(face, other.Face);
            Assert.True(other.Local.IsInsideGrid);

            var back = Assert.Single(Steps, step => other.Neighbour(step.X, step.Z) == zone);
            var a = EdgeCentre(zone, dx, dz);
            var b = EdgeCentre(other, back.X, back.Z);
            Assert.InRange(PlanetSurface.Distance(a, b), 0, 1e-8);
        }
    }

    /// <summary>
    /// Map index along or perpendicular to a boundary.
    /// </summary>
    static int Boundary(int step, int i) => step switch
    {
        -1 => 0,
        1 => WorldLayout.ZoneCount - 1,
        _ => i
    };

    /// <summary>
    /// Centre of the specified zone edge in its own chart.
    /// </summary>
    static SurfacePosition EdgeCentre(PlanetZone zone, int dx, int dz)
    {
        var (x, z) = WorldLayout.ZoneOrigin(zone.Local);
        const int half = WorldLayout.ZoneSize / 2;

        return new(zone.Face, x + (1 + dx) * half, z + (1 + dz) * half);
    }

    /// <summary>
    /// Cardinal routes remain on the same side of zone boundaries through the axis reversals on the far side.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void Cardinal_routes_keep_the_centre_zone(int degrees)
    {
        var current = new SurfaceMotion(new(PlanetFace.PositiveY, 0, 0), double.DegreesToRadians(degrees));
        var centre = WorldLayout.ZoneOf(0, 0);

        for (int i = 0; i < 16; i++)
        {
            current = current.Advance(WorldLayout.WorldSize / 4);
            if (i % 4 == 3) Assert.Equal(centre, current.Position.Zone.Local);
        }

        Assert.Equal(PlanetFace.PositiveY, current.Position.Face);
    }

    /// <summary>
    /// Oblique travel crosses charts without a turn and returns to the same tangent after one circuit.
    /// </summary>
    [Fact]
    public void Circumnavigation_preserves_heading()
    {
        var start = new SurfaceMotion(new(PlanetFace.PositiveY, 32000, -65000), 0.71);
        var current = start;
        const int steps = 360;
        const double distance = PlanetSurface.HalfCircumference * 2 / steps;

        for (int i = 0; i < steps; i++)
        {
            var next = current.Advance(distance);
            Assert.Equal(distance, PlanetSurface.Distance(current.Position, next.Position), 7);
            current = next;
        }

        Assert.InRange(PlanetSurface.Distance(start.Position, current.Position), 0, 1e-6);
        Assert.Equal(start.Yaw, current.Yaw, 10);
    }

    /// <summary>
    /// More than 27 residents exercise the cell search. The +X copy at the opposite chart edge is the only neighbour.
    /// </summary>
    [Fact]
    public void Residents_keep_identity_and_find_each_other_across_an_edge()
    {
        using var map = TerrainHeightmap.Open(new MemoryStream(TerrainTests.Tiff(3, 3, (_, _) => 10000)));
        var population = new PlanetPopulation(new PlanetTerrain(map), new WorldSettings());
        const int x = WorldLayout.HalfWorldSize - 4;
        var source = new[] { Resident(0, x), Resident(1, -x), Resident(2, 0), Resident(3, 100), Resident(4, 200) };
        population.Seed(new WorldSnapshot(0, source));

        var actor = new PlanetCharacter(PlanetFace.PositiveY, source[0].Id);
        var neighbour = new PlanetCharacter(PlanetFace.PositiveX, source[1].Id);
        var start = population[actor].Position;
        var other = population[neighbour];
        Assert.Equal([actor], population.Nearby(start, 7));
        Assert.Equal([actor, neighbour], population.Nearby(start, 9));

        var moved = population.Move(actor, 8, Math.PI / 2);
        Assert.Equal(neighbour.Origin, moved.Position.Face);
        Assert.Equal(WorldWater.Height, moved.Position.Height);
        Assert.InRange(PlanetSurface.Distance(moved.Position, other.Position), 0, 1e-8);
        Assert.Equal(other, population[neighbour]);

        population.Move(actor, 100);
        Assert.Equal([neighbour], population.Nearby(start, 9));
        Assert.Equal(30, population.Nearby(start, PlanetSurface.HalfCircumference).Count);
    }

    /// <summary>
    /// One source character on the centre line.
    /// </summary>
    static CharacterSnapshot Resident(int slot, int x) => new(new CharacterId(slot, 1), null, new Vector3(x, WorldWater.Height, 0), 0, []);
}
