using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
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
    /// A player Storm House near the Mars canyon, away from zone edges.
    /// </summary>
    internal static BuildSite House(PlanetTerrain terrain)
    {
        var point = new SurfacePosition(PlanetFace.PositiveX, -79884, 57024);
        return new BuildSite
        {
            Id = "mars-house",
            Face = point.Face,
            Record = "3384-TwoStorey.mod",
            Position = new((float)point.X, (float)terrain.Ground(point), (float)point.Z),
            Complete = true,
            Materials = []
        };
    }

    /// <summary>
    /// The actual entrance has an openable leaf between its two walls, with no walkable gaps at the joints.
    /// </summary>
    [Fact]
    public async Task Mars_outpost_gate_opens_between_two_solid_wall_sections()
    {
        var install = InstallData.Install;
        Assert.SkipWhen(install is null, "Kenshi install not found.");
        using var map = TerrainHeightmap.Open(new MemoryStream(World.TerrainTests.Tiff(3, 3, (_, _) => WorldLayout.HeightToRaw(300))));
        using var nav = new NavSystem(install!, InstallData.BaseGame!, new(), (_, _) => 300);
        using var world = new PlanetWorldSource(new PlanetTerrain(map), nav).Create(new());
        var at = MarsOutpost.Centre with { X = MarsOutpost.Centre.X + 432, Height = 300 };
        var navigation = world.Planet!.Navigation;
        world.Characters.Spawn(new CharacterHot { Surface = at }, new CharacterCold(), 0);
        var db = InstallData.BaseGame!;
        var parts = Meitou.Data.Gameplay.Construction.BuildingBuildData.LoadAll(db).ToDictionary(b => b.Id);
        var entrance = MarsOutpost.Entrance(world.Planet.Terrain, id => parts[id]);
        foreach (var plan in entrance)
        {
            world.Buildings.Add(new BuildSite
            {
                Id = world.Buildings.NewId(at.Zone.Local), Record = plan.Record, Position = plan.Position, Rotation = plan.Rotation,
                Face = plan.Face, Complete = true, Materials = []
            });
        }

        world.RunTick();
        var walk = navigation.Mesh(at)!.Walk;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        while (walk.AwaitsMesh((float)at.X, (float)at.Z))
        {
            await Task.Delay(20, timeout.Token);
            world.RunTick();
        }

        var gate = world.Buildings.All[1];
        CheckDoor(nav, navigation, gate);
        foreach (var piece in world.Buildings.All.Where(b => b != gate))
        {
            var middle = at with { Z = piece.Position.Z + parts[piece.Record].LinkLength / 2 };
            Assert.Equal(Passage.Blocked, navigation.Sweep(middle with { X = at.X - 45 }, middle with { X = at.X + 45 }, 4));
        }
    }

    /// <summary>
    /// A single gate straddles the +X to +Z turn. The only walker is on +X, so the other half must stream before crossing.
    /// </summary>
    [Fact]
    public async Task Gate_and_walls_block_on_both_sides_of_a_turning_edge()
    {
        var install = InstallData.Install;
        Assert.SkipWhen(install is null, "Kenshi install not found.");
        var db = InstallData.BaseGame!;
        using var map = TerrainHeightmap.Open(new MemoryStream(World.TerrainTests.Tiff(3, 3, (_, _) => WorldLayout.HeightToRaw(300))));
        using var nav = new NavSystem(install!, db, new(), (_, _) => 300);
        using var world = new PlanetWorldSource(new PlanetTerrain(map) { AuthoredCoasts = true }, nav).Create(new());
        var parts = Meitou.Data.Gameplay.Construction.BuildingBuildData.LoadAll(db).ToDictionary(b => b.Id);
        var plans = MarsOutpost.Entrance(world.Planet!.Terrain, id => parts[id]).ToArray();
        const int edge = WorldLayout.HalfWorldSize;
        const PlanetFace view = PlanetFace.PositiveX;
        var door = nav.Walkability.DoorGeometry!.Spot(plans[1].Record, 0)!.Value;
        var offset = new Vector3(1200, 300, edge - 1) - plans[1].Position - door.Centre;
        foreach (var source in plans)
        {
            var plan = PlanetDisplay.Resolve(view, source with { Position = source.Position + offset });
            world.Buildings.Add(new BuildSite
            {
                Id = world.Buildings.NewId(WorldLayout.ZoneOf(plan.Position.X, plan.Position.Z)), Record = plan.Record, Position = plan.Position,
                Rotation = plan.Rotation, Face = plan.Face, Complete = true, Materials = []
            });
        }

        SurfacePosition Point(float x, float z) => PlanetSurface.Resolve(view, 1200 + x, edge + z) with { Height = 300 };
        var start = Point(-45, -10);
        var other = Point(-45, 10);
        Assert.NotEqual(start.Face, other.Face);
        world.Characters.Spawn(new CharacterHot { Surface = start }, new CharacterCold(), 0);
        world.RunTick();
        var navigation = world.Planet.Navigation;
        bool Pending(SurfacePosition p) => navigation.Mesh(p)!.Walk.AwaitsMesh((float)p.X, (float)p.Z);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        while (Pending(start) || Pending(other))
        {
            await Task.Delay(20, timeout.Token);
            world.RunTick();
        }

        foreach (var plan in new[] { plans[0], plans[2] })
        {
            float z = plan.Position.Z + offset.Z - edge + parts[plan.Record].LinkLength / 2;
            Assert.Equal(Passage.Blocked, navigation.Sweep(Point(-45, z), Point(45, z), 4));
        }

        var gate = world.Buildings.All[1];
        Assert.Equal(Passage.Clear, navigation.Sweep(Point(-90, -4), Point(-90, 0), 4));
        Assert.Equal(Passage.Clear, navigation.Sweep(Point(-90, 0), Point(-90, 4), 4));
        Assert.Equal(Passage.Clear, navigation.Sweep(Point(-90, -12), Point(-90, 12), 4));
        Assert.Equal(Passage.Clear, navigation.Sweep(Point(-90, 12), Point(-90, -12), 4));

        var diagonalStart = Point(-8, -2);
        var diagonalEnd = Point(8, 2);
        Assert.Equal(Passage.Clear, navigation.Sweep(diagonalStart, diagonalEnd, 0));
        nav.Doors.Close(gate.Id);
        Assert.Equal(Passage.Blocked, navigation.Sweep(diagonalStart, diagonalEnd, 0));
        Assert.Equal(Passage.Blocked, navigation.Sweep(diagonalEnd, diagonalStart, 0));
        nav.Doors.Open(gate.Id);

        foreach (float z in new[] { -6f, 6f })
        {
            var a = Point(-8, z);
            var b = Point(8, z);
            Assert.Equal(Passage.Clear, navigation.Sweep(a, b, 4));
            nav.Doors.Close(gate.Id);
            Assert.Equal(Passage.Blocked, navigation.Sweep(a, b, 4));
            nav.Doors.Open(gate.Id);
            Assert.Equal(Passage.Clear, navigation.Sweep(b, a, 4));
        }
    }

    /// <summary>
    /// Load only the chart with the new house. Its door follows the host table and its geometry disappears on dismantling.
    /// </summary>
    [Fact]
    public async Task Mars_house_has_a_wall_door_and_upper_floor()
    {
        var install = InstallData.Install;
        Assert.SkipWhen(install is null, "Kenshi install not found.");
        var path = Environment.GetEnvironmentVariable("MEITOU_MARS");
        Assert.SkipWhen(!File.Exists(path), "Set MEITOU_MARS to the second heightmap.");
        using var home = TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(install!));
        using var mars = TerrainHeightmap.OpenUnrepaired(path!);
        var terrain = new PlanetTerrain(home, mars);
        using var nav = new NavSystem(install!, InstallData.BaseGame!, new(), (x, z) => home.HeightAt(x, z));
        using var world = new PlanetWorldSource(terrain, nav).Create(new());
        var house = House(terrain);
        var at = new SurfacePosition(house.Face, house.Position.X, house.Position.Z, house.Position.Y);
        var navigation = world.Planet!.Navigation;
        world.Characters.Spawn(new CharacterHot { Surface = at }, new CharacterCold(), 0);
        world.Buildings.Add(house);
        world.RunTicks(1);

        var walk = navigation.Mesh(at)!.Walk;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        while (walk.AwaitsMesh(house.Position.X, house.Position.Z))
        {
            await Task.Delay(20, timeout.Token);
            world.RunTicks(1);
        }

        Assert.Empty(nav.Walkability.World.Zones);
        var mesh = walk.World.Find(at.Zone.Local)!;
        CheckWall(mesh, walk, navigation, house.Face, PlanetFace.NegativeX);
        CheckDoor(nav, navigation, house);
        var floor = RaisedFloor(mesh, terrain, navigation, house.Face);
        Assert.True(floor.Height > house.Position.Y + 40);
        Assert.Same(walk, SiteReach.Floors(world, house));

        Dismantle(world, navigation, house, terrain, floor);
    }

    /// <summary>
    /// The next tick must discard both the mesh and the gathered collision triangles.
    /// </summary>
    static void Dismantle(Meitou.Simulation.World world, PlanetNavigation navigation, BuildSite house, PlanetTerrain terrain, SurfacePosition floor)
    {
        var geometry = navigation.Buildings(house.Face)!;
        var above = house.Position + Vector3.UnitY * 100;
        var down = -Vector3.UnitY * 100;
        Assert.InRange(SolidHits.BuildingHit(geometry, above, down, out bool ready, includeFeatures: false), 0, 0.55f);
        Assert.True(ready);

        world.Buildings.Remove(house);
        world.RunTicks(1);
        Assert.Null(navigation.Mesh(floor));
        Assert.Equal(-1, SolidHits.BuildingHit(geometry, above, down, out ready, includeFeatures: false));
        Assert.True(ready);
        Assert.Equal(Passage.Clear, navigation.Sweep(floor, floor, 4, out double ground));
        Assert.Equal(terrain.TravelHeight(floor), ground);
    }

    /// <summary>
    /// A sweep across the door leaf follows the live door state without a rebuild. Ragdolls collide with the frame and skip the leaf.
    /// </summary>
    static void CheckDoor(NavSystem nav, PlanetNavigation navigation, BuildSite house)
    {
        var door = nav.Walkability.DoorGeometry!.Spot(house.Record, 0)!.Value;
        var centre = house.Position + door.Centre;
        var across = door.Normal * 8;
        var a = centre - across;
        var b = centre + across;
        var start = new SurfacePosition(house.Face, a.X, a.Z, centre.Y - door.HalfHeight);
        var end = start with { X = b.X, Z = b.Z };
        Assert.Equal(Passage.Clear, navigation.Sweep(start, end, 4));

        nav.Doors.Close(house.Id);
        Assert.Equal(Passage.Blocked, navigation.Sweep(start, end, 4));
        var geometry = navigation.Buildings(house.Face)!;
        Assert.Equal(-1, SolidHits.BuildingHit(geometry, a, b - a, out bool ready, includeFeatures: false));
        Assert.True(ready);

        nav.Doors.Open(house.Id);
        Assert.Equal(Passage.Clear, navigation.Sweep(start, end, 4));
    }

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
    static SurfacePosition RaisedFloor(ZoneNavMesh mesh, PlanetTerrain terrain, PlanetNavigation navigation, PlanetFace face = PlanetFace.PositiveY)
    {
        for (int i = 0; i < mesh.PolygonCount; i++)
        {
            if (!mesh.Kept[i] || !(mesh.BuildingOf?[i] >= 0 || i >= mesh.InteriorStart)) continue;

            var p = mesh.Centre(i);
            var start = new SurfacePosition(face, p.X, p.Z, p.Y);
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
    static void CheckWall(ZoneNavMesh mesh, NavmeshWalkability walk, PlanetNavigation navigation,
        PlanetFace face = PlanetFace.PositiveY, PlanetFace ocean = PlanetFace.PositiveX)
    {
        var delta = new Vector2(12, 0);
        for (int i = 0; i < mesh.PolygonCount; i++)
        {
            if (!mesh.Kept[i] || !(mesh.BuildingOf?[i] >= 0 || i >= mesh.InteriorStart)) continue;

            var p = mesh.Centre(i);
            if (walk.Slide(p, delta, 4).Length() >= 10) continue;

            var start = new SurfacePosition(face, p.X, p.Z, p.Y);
            if (navigation.Sweep(start, start, 4) != Passage.Clear) continue;
            var end = start with { X = start.X + delta.X };
            Assert.Equal(Passage.Blocked, navigation.Sweep(start, end, 4));
            Assert.Equal(Passage.Clear, navigation.Sweep(start with { Face = ocean }, end with { Face = ocean }, 4));
            return;
        }

        Assert.Fail("No wall on the loaded building polygons.");
    }
}
