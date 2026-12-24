using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Planet;
using Meitou.Tests.Navigation;
using static Meitou.Simulation.Planet.PlanetNavigation;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Real settlement geometry enters the shared simulation through its tick-driven tile requests.
/// </summary>
[Slow]
[Collection(InstallNavmeshCollection.Name)]
public class PlanetBuildingTests
{
    /// <summary>
    /// The Hub and the ocean at the same map coordinates.
    /// </summary>
    static readonly SurfacePosition Hub = new(PlanetFace.PositiveY, -51290, 2625, 1566);

    /// <summary>
    /// Request from the world, await the service's notification without requesting the tile from the test, then move on a real raised floor.
    /// </summary>
    [Fact]
    public async Task Hub_geometry_is_streamed_only_for_the_home_chart()
    {
        var install = InstallData.Install;
        Assert.SkipWhen(install is null, "Kenshi install not found.");
        using var map = TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(install!));
        var dir = Directory.CreateTempSubdirectory("meitou-planet-nav-");
        try
        {
            using var nav = new NavSystem(install!, InstallData.FullLoadOrder!, InstallData.LevelsWithInteriors!,
                (x, z) => map.HeightAt(x, z), cache: new NavMeshCache(dir.FullName));
            var terrain = new PlanetTerrain(face => face == Hub.Face ? map : null);
            using var session = new WorldSession(new PlanetWorldSource(terrain, nav), new(-51290, 1566, 2625),
                (-55000, 0, -50000, 4608), (x, z) => map.HeightAt(x, z));
            session.RequestPause();
            var world = session.World;
            var planet = world.Planet!;
            var ocean = Hub with { Face = PlanetFace.PositiveX, Height = WorldWater.Height };
            var loaded = new HashSet<PlanetZone> { Hub.Zone, ocean.Zone };
            planet.LoadedZones = loaded;
            world.Characters.Spawn(new CharacterHot { Surface = ocean }, new CharacterCold(), 0);
            session.Step(1);
            Assert.Empty(nav.Walkability.World.Zones);

            var ready = new TaskCompletionSource<NavZoneReady>(TaskCreationOptions.RunContinuationsAsynchronously);
            nav.ZoneReady += result => ready.TrySetResult(result);
            world.Characters.Spawn(new CharacterHot { Surface = Hub }, new CharacterCold(), world.Tick);
            session.Step(1);
            var built = await ready.Task.WaitAsync(TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);
            Assert.Equal(Hub.Zone.Local, built.Zone);
            session.Step(1);

            var mesh = nav.Walkability.World.Find(built.Zone)!;
            var floor = RaisedFloor(mesh, terrain, planet.Navigation);
            WalkOnFloor(session, floor);
            CheckWall(mesh, nav.Walkability, planet.Navigation);

            loaded.Remove(Hub.Zone);
            session.Step(1);
            Assert.Empty(nav.Walkability.World.Zones);
            Assert.Equal(Passage.Pending, planet.Navigation.Sweep(floor, floor, 4));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    /// <summary>
    /// Choose a kept building polygon with room for a step, well clear of the heightmap.
    /// </summary>
    static SurfacePosition RaisedFloor(ZoneNavMesh mesh, PlanetTerrain terrain, PlanetNavigation navigation)
    {
        for (int i = 0; i < mesh.PolygonCount; i++)
        {
            if (!mesh.Kept[i] || !(mesh.BuildingOf?[i] >= 0 || i >= mesh.InteriorStart)) continue;

            var p = mesh.Centre(i);
            var start = new SurfacePosition(Hub.Face, p.X, p.Z, p.Y);
            if (start.Height < terrain.TravelHeight(start) + 20) continue;
            if (navigation.Sweep(start, start with { X = start.X + 1 }, 4, out var y) == Passage.Clear && Math.Abs(y - p.Y) < 5)
                return start;
        }

        throw new InvalidOperationException("The Hub has no usable elevated building floor.");
    }

    /// <summary>
    /// An actual movement tick must preserve the floor rather than grounding the actor below the building.
    /// </summary>
    static void WalkOnFloor(WorldSession session, SurfacePosition floor)
    {
        var world = session.World;
        var actor = new CharacterHot { Surface = floor, MaxSpeed = 60, WalkSpeed = 60 };
        var id = world.Characters.Spawn(actor, new CharacterCold(), world.Tick);
        var goal = new Vector3((float)floor.X + 1, 0, (float)floor.Z);
        session.Enqueue(new MoveOrder([id], goal) { Tick = world.Tick, TargetFace = floor.Face });
        session.Step(1);
        var at = world.Characters.Previous[id.Slot].Surface;
        Assert.Equal(goal.X, at.X);
        Assert.InRange(Math.Abs(at.Height - floor.Height), 0, 5);
    }

    /// <summary>
    /// A swept body hits a building wall where its counterpart on the other chart walks freely.
    /// </summary>
    static void CheckWall(ZoneNavMesh mesh, NavmeshWalkability walk, PlanetNavigation navigation)
    {
        var delta = new Vector2(12, 0);
        for (int i = 0; i < mesh.PolygonCount; i++)
        {
            if (!mesh.Kept[i] || !(mesh.BuildingOf?[i] >= 0 || i >= mesh.InteriorStart)) continue;

            var p = mesh.Centre(i);
            if (walk.Slide(p, delta, 4).Length() >= 10) continue;

            var start = new SurfacePosition(Hub.Face, p.X, p.Z, p.Y);
            if (navigation.Sweep(start, start, 4) != Passage.Clear) continue;
            var end = start with { X = start.X + delta.X };
            Assert.Equal(Passage.Blocked, navigation.Sweep(start, end, 4));
            Assert.Equal(Passage.Clear, navigation.Sweep(start with { Face = PlanetFace.PositiveX }, end with { Face = PlanetFace.PositiveX }, 4));
            return;
        }

        Assert.Fail("No wall on the loaded building polygons.");
    }
}
