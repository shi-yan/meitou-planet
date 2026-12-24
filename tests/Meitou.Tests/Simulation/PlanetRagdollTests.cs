using System.Numerics;
using Meitou.Content;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay;
using Meitou.Data.Ogre;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Ragdolls;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Installed character rigs in the same charted world on the client and dedicated server.
/// </summary>
public class PlanetRagdollTests
{
    /// <summary>
    /// Distance from the chart centre to its edge.
    /// </summary>
    const int Edge = WorldLayout.HalfWorldSize;

    /// <summary>
    /// Use the installed player squad without running town streaming. The flat fallback must never support a planetary body.
    /// </summary>
    static SimWorld Start(bool proxy, PlanetTerrain terrain, out RagdollSystem physics)
    {
        var install = GameInstall.Locate();
        Assert.SkipWhen(install is null, "No Kenshi install configured.");

        var db = InstallData.BaseGame!;
        var data = PopulationData.Create(db, InstallData.Levels!.Towns(), new GeneratedAppearances(db, install!.Root));
        var walk = new OpenGroundWalkability((_, _) => 940);
        var built = StandardSystems.Build(data, walk, new StandardSystemOptions
        {
            Planetary = true,
            Parts = StandardParts.Population | StandardParts.Player | StandardParts.Movement | StandardParts.Carry | StandardParts.Animation,
            Ragdolls = CharacterRigs.For(db, new AssetLocator(install)),
            AnimationLengths = AnimationLengths.Load(install.Root, db)
        });
        var settings = new WorldSettings { Seed = 5, Threads = 2, Server = proxy ? new ServerScaling() : null };
        var world = new SimWorld(settings, walk, built.Systems.Where(s => s != built.Population), null, terrain);
        var start = NewGameStart.Find(NewGameStart.LoadAll(db), NewGameStart.DefaultName)!;
        built.Population!.StartPlayer(world, start with { Squad = [.. start.Squad, .. start.Squad] });
        world.Player.Faction = data.PlayerFaction;
        world.Player.InCreation = false;
        physics = built.Ragdolls!;

        return world;
    }

    /// <summary>
    /// Place one existing member on a chart before the first tick.
    /// </summary>
    static CharacterId Member(SimWorld world, int index, SurfacePosition point, bool down = true)
    {
        var id = world.Squads.All.SelectMany(squad => squad.Members).ElementAt(index);
        var table = world.Characters;
        table.Next[id.Slot].Surface = point;
        table.Place(id.Slot, table.Next[id.Slot].Position, MathF.PI);
        if (down) table.Cold(id.Slot)!.Medical!.KnockOut(600);

        return id;
    }

    /// <summary>
    /// A throw along +Z on +X continues along -X on +Z. The opposite face at matching X/Z stays behind.
    /// </summary>
    [Theory, Slow]
    [InlineData(false)]
    [InlineData(true)]
    public void Throw_rotates_at_the_edge(bool proxy)
    {
        using var world = Start(proxy, new PlanetTerrain(_ => null), out var system);
        using var physics = system;
        var origin = new SurfacePosition(PlanetFace.PositiveX, 0, Edge - 5, 160);
        var thrown = Member(world, 0, origin);
        var other = Member(world, 1, origin with { Face = PlanetFace.NegativeX });
        var table = world.Characters;
        table.Cold(thrown.Slot)!.Launch = new Vector3(0, 0, 90);
        world.RunTicks(20);

        Assert.True(physics.WasWhole(thrown));
        Assert.True(physics.WasWhole(other));
        Assert.Equal(2, proxy ? physics.MovingProxies : physics.MovingWhole);
        var at = table.Previous[thrown.Slot].Surface;
        Assert.Equal(PlanetFace.PositiveZ, at.Face);
        Assert.InRange(at.X, Edge - 100, Edge - 8);
        Assert.InRange(Math.Abs(at.Z), 0, 6);
        Assert.InRange(at.Height, 90, 180);
        var still = table.Previous[other.Slot].Surface;
        Assert.Equal(PlanetFace.NegativeX, still.Face);
        Assert.InRange(Math.Abs(still.Z - origin.Z), 0, 3);
    }

    /// <summary>
    /// The passenger leaves the shoulder on the other side of the seam, then falls in the destination frame.
    /// </summary>
    [Theory, Slow]
    [InlineData(false)]
    [InlineData(true)]
    public void Downed_passenger_released_from_Mars_lands_on_home(bool proxy)
    {
        using var world = Start(proxy, new PlanetTerrain(_ => null), out var system);
        using var physics = system;
        var at = new SurfacePosition(PlanetFace.PositiveX, -Edge + 1, 0);
        var pickup = at with { X = at.X + 500 };
        var carrier = Member(world, 0, pickup, down: false);
        var passenger = Member(world, 1, pickup with { X = pickup.X + 2 });
        var cold = world.Characters.Cold(passenger.Slot)!;
        world.Commands.Enqueue(new PickUpOrder([carrier], passenger) { Tick = 0 });
        world.RunTicks(120);

        Assert.Equal(carrier, cold.CarriedBy);
        if (!proxy) Assert.Equal(1, physics.MovingCarried);

        int tiles = physics.Tiles;
        world.Characters.Place(carrier.Slot, new Vector3((float)at.X, (float)at.Height, 0), MathF.PI);
        world.RunTicks(10);

        Assert.Equal(carrier, cold.CarriedBy);
        if (!proxy) Assert.True(physics.Tiles > tiles);

        world.Characters.Place(carrier.Slot, world.Characters.Previous[carrier.Slot].Position, MathF.PI);
        world.Commands.Enqueue(new PutDownOrder([carrier]) { Tick = world.Tick });
        world.RunTicks(90);

        Assert.True(cold.CarriedBy.IsNone);
        Assert.True(physics.WasWhole(passenger));
        var landing = world.Characters.Previous[passenger.Slot].Surface;
        Assert.Equal(PlanetFace.PositiveY, landing.Face);
        Assert.InRange(PlanetSurface.Distance(at, landing), 0, 15);
        Assert.InRange(landing.Height, 0, 120);
    }

    /// <summary>
    /// Falling at the same X/Z on two different heightfields must produce two distinct resting heights.
    /// </summary>
    [Theory, Slow]
    [InlineData(false)]
    [InlineData(true)]
    public void Each_root_lands_on_its_own_terrain(bool proxy)
    {
        var install = GameInstall.Locate();
        Assert.SkipWhen(install is null, "No Kenshi install configured.");
        var path = Environment.GetEnvironmentVariable("MEITOU_MARS");
        Assert.SkipWhen(!File.Exists(path), "Set MEITOU_MARS to the second heightmap.");
        using var home = TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(install!));
        using var mars = TerrainHeightmap.OpenUnrepaired(path!);
        var terrain = new PlanetTerrain(home, mars);
        using var world = Start(proxy, terrain, out var system);
        using var physics = system;
        var a = new SurfacePosition(PlanetFace.PositiveY, -79884, 57024);
        var b = a with { Face = PlanetFace.PositiveX };
        var first = Member(world, 0, a with { Height = terrain.Ground(a) + 15 });
        var second = Member(world, 1, b with { Height = terrain.Ground(b) + 15 });
        world.RunTicks(300);

        Assert.True(Math.Abs(terrain.Ground(a) - terrain.Ground(b)) > 20);
        foreach (var id in new[] { first, second })
        {
            Assert.True(physics.WasWhole(id));
            var root = world.Characters.Previous[id.Slot].Surface;
            Assert.InRange(root.Height - terrain.Ground(root), -2, 6);
        }
    }

    /// <summary>
    /// Both physics paths use the player house even before a navmesh is ready.
    /// </summary>
    [Theory, Slow]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Mars_house_supports_falls_and_stops_throws_at_the_wall(bool proxy, bool throwing)
    {
        var install = GameInstall.Locate();
        Assert.SkipWhen(install is null, "No Kenshi install configured.");
        var path = Environment.GetEnvironmentVariable("MEITOU_MARS");
        Assert.SkipWhen(!File.Exists(path), "Set MEITOU_MARS to the second heightmap.");
        using var home = TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(install!));
        using var mars = TerrainHeightmap.OpenUnrepaired(path!);
        var terrain = new PlanetTerrain(home, mars);
        using var nav = new NavSystem(install!, InstallData.BaseGame!, new(), (x, z) => home.HeightAt(x, z));
        using var world = Start(proxy, terrain, out var system);
        using var physics = system;
        world.Planet!.Navigation.AttachKenshi(nav);

        var house = PlanetBuildingTests.House(terrain);
        world.Buildings.Add(house);
        if (throwing) ThrowAtEntrance(world, nav, house);
        else FallOnHouse(world, physics, house);
    }

    /// <summary>
    /// A body falling on the centre settles above the lower room.
    /// </summary>
    static void FallOnHouse(SimWorld world, RagdollSystem physics, BuildSite house)
    {
        var at = new SurfacePosition(house.Face, house.Position.X, house.Position.Z, house.Position.Y + 90);
        var id = Member(world, 0, at);
        Member(world, 1, at with { Face = PlanetFace.NegativeX }, down: false);
        world.RunTicks(300);

        Assert.True(physics.WasWhole(id));
        var root = world.Characters.Previous[id.Slot].Surface;
        Assert.InRange(root.Height - house.Position.Y, 45, 85);
    }

    /// <summary>
    /// Parallel throws at the doorway and the adjacent wall. The leaf blocks walkers only.
    /// </summary>
    static void ThrowAtEntrance(SimWorld world, NavSystem nav, BuildSite house)
    {
        var door = nav.Walkability.DoorGeometry!.Spot(house.Record, 0)!.Value;
        var centre = house.Position + door.Centre;
        var inward = Vector3.Dot(door.Centre, door.Normal) > 0 ? -door.Normal : door.Normal;
        var side = Vector3.Cross(Vector3.UnitY, inward);
        var start = centre - inward * 12 - Vector3.UnitY * 6;
        var beside = start + side * (door.HalfWidth + 10);
        var through = Member(world, 0, new(house.Face, start.X, start.Z, start.Y));
        var blocked = Member(world, 1, new(house.Face, beside.X, beside.Z, beside.Y));
        var table = world.Characters;
        table.Cold(through.Slot)!.Launch = inward * 100;
        table.Cold(blocked.Slot)!.Launch = inward * 100;
        nav.Doors.Close(house.Id);
        world.RunTicks(9);

        Assert.True(Vector3.Dot(table.Previous[through.Slot].Position - centre, inward) > 4);
        Assert.True(Vector3.Dot(table.Previous[blocked.Slot].Position - centre, inward) < 0);
    }
}
