using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ground;
using PlanetCircuit;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Native Meitou worlds with independent chart-local positions, edits and character grids.
/// </summary>
public class PlanetFaceWorldTests
{
    /// <summary>
    /// Every grid cell can own the same local coordinates without sharing an overlay identifier.
    /// </summary>
    [Fact]
    public void All_native_zones_have_unique_keys()
    {
        var names = new HashSet<string>();
        foreach (var face in Enum.GetValues<PlanetFace>())
        {
            var grid = new FaceGrid(face);
            for (int z = 0; z < WorldLayout.ZoneCount; z++)
            for (int x = 0; x < WorldLayout.ZoneCount; x++)
            {
                var zone = new PlanetZone(face, new ZoneCoordinate(x, z));
                var (left, top) = WorldLayout.ZoneOrigin(zone.Local);
                var position = new Vector3((float)left + 1, 200, (float)top + 1);
                Assert.Equal(zone, grid.Zone(position));
                Assert.True(names.Add(grid.Prefix(zone)));
            }
        }

        Assert.Equal(24576, names.Count);
    }

    /// <summary>
    /// Two live native worlds accept the same slot and coordinate while retaining separate terrain and neighbour queries.
    /// </summary>
    [Fact]
    public void Overlapping_native_coordinates_keep_separate_occupants_and_edits()
    {
        var home = new FaceGrid(PlanetFace.PositiveY);
        var mars = new FaceGrid(PlanetFace.PositiveX);
        using var a = new SimWorld(new WorldSettings(), new OpenGroundWalkability((_, _) => 200));
        using var b = new SimWorld(new WorldSettings(), new OpenGroundWalkability((_, _) => 350));
        var point = new Vector3(0, 200, 0);
        var first = a.Characters.Spawn(new CharacterHot { Position = point }, new CharacterCold(), 0);
        var second = b.Characters.Spawn(new CharacterHot { Position = point }, new CharacterCold(), 0);
        b.Characters.Spawn(new CharacterHot { Position = point + Vector3.UnitX }, new CharacterCold(), 0);
        Assert.Equal(first, second);
        Assert.NotEqual(home.Character(first), mars.Character(second));

        a.Commands.Enqueue(new SetTerrainPatch(new TerrainPatch("same", 8192, 8192, 1, 1, [1234])) { Tick = 0 });
        b.Commands.Enqueue(new SetTerrainPatch(new TerrainPatch("same", 8192, 8192, 1, 1, [5678])) { Tick = 0 });
        a.RunTick();
        b.RunTick();

        Assert.Equal(1, Nearby(a));
        Assert.Equal(2, Nearby(b));
        Assert.Equal(1234, a.Terrain.Patches.Find("same")!.Raw[0]);
        Assert.Equal(5678, b.Terrain.Patches.Find("same")!.Raw[0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => home.Prefix(mars.Zone(point)));
    }

    /// <summary>
    /// Query the actual character index built during the simulation tick.
    /// </summary>
    static int Nearby(SimWorld world)
    {
        int count = 0;
        world.Grid.QueryWithin(0, 0, 10, ref count, static (int _, ref int total) => total++);
        return count;
    }
}
