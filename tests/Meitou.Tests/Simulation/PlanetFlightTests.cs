using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Planet;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;
using Meitou.Simulation.Ragdolls;
using Meitou.Tests.Bodies;
using Meitou.Tests.World;
using Zeppelin;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Exercise the actual mod and both crew slots through the simulation command barrier.
/// </summary>
public class PlanetFlightTests
{
    /// <summary>
    /// Level, empty launch field. Ocean and coast still use the planetary taper.
    /// </summary>
    sealed class Field : IRagdollEnvironment
    {
        /// <inheritdoc/>
        public float GroundHeight(float x, float z, float nearY) => 300;

        /// <inheritdoc/>
        public bool Buildings(Vector3 min, Vector3 max, List<Vector3> triangles) => true;
    }

    /// <summary>
    /// Stand two passengers at the hatch, fly through the actual chart transition, then disembark and fly back.
    /// </summary>
    [Fact]
    public void Crew_cross_both_ways_and_land_without_switching_worlds()
    {
        using var map = TerrainHeightmap.Open(new MemoryStream(TerrainTests.Tiff(3, 3, (_, _) => WorldLayout.HeightToRaw(300))));
        var ship = Scout(new Field());
        using var world = new SimWorld(new WorldSettings(), new OpenGroundWalkability((_, _) => 300), [ship], null, new PlanetTerrain(map, map));
        const float x = WorldLayout.HalfWorldSize - 2600;
        var start = new CharacterHot { Surface = new(PlanetFace.PositiveY, x, 42, 300) };
        var pilot = world.Characters.Spawn(start, new CharacterCold { IsPlayer = true }, 0);
        var gunner = world.Characters.Spawn(start, new CharacterCold { IsPlayer = true }, 0);
        var other = world.Characters.Spawn(new CharacterHot { Surface = new(PlanetFace.PositiveX, x, 42, 300) }, new CharacterCold { IsPlayer = true }, 0);
        world.RunTicks(32);
        Assert.Equal("Parked", State().Phase);
        Leg(PlanetFace.PositiveX, -x);
        Leg(PlanetFace.PositiveY, x);

        ScoutState State() => Assert.IsType<ScoutState>(ship.Publish(world));

        void Order(string action, int ticks, SurfacePosition? target = null)
        {
            world.Commands.Enqueue(new ScoutOrder(action, [other, pilot, gunner], 0, target) { Tick = world.Tick });
            world.RunTicks(ticks);
        }

        void Leg(PlanetFace face, float goal)
        {
            Order("board", 2);
            Assert.Equal(pilot, State().Pilot);
            Assert.Equal(gunner, State().Gunner);
            Order("up", 180);
            Order("fly", 1, new(face, goal, 0));
            CheckCrossing(world, pilot, gunner);
            var arrived = State();
            Assert.Equal(face, arrived.Face);
            Assert.Equal("Hovering", arrived.Result);
            Assert.InRange(Math.Abs(arrived.Position.X - goal), 0, .05f);
            Assert.Equal(face, world.Characters.Previous[pilot.Slot].Surface.Face);
            Assert.Equal(face, world.Characters.Previous[gunner.Slot].Surface.Face);
            Assert.Equal(300, arrived.Hp);
            Order("land", 200);
            Assert.Equal("Parked", State().Phase);
            Order("leave", 2);
            Assert.True(State().Pilot.IsNone && State().Gunner.IsNone);
        }
    }

    /// <summary>
    /// The moving hold opens on Mars. A character on Kenshi at the same coordinates cannot open it or withdraw the ration.
    /// </summary>
    [Fact]
    public void Only_the_local_crew_can_open_and_unload_the_scout_on_Mars()
    {
        using var map = TerrainHeightmap.Open(new MemoryStream(TerrainTests.Tiff(3, 3, (_, _) => WorldLayout.HeightToRaw(300))));
        var data = SyntheticTown.Data(SyntheticTown.Database(items: true));
        var ship = Scout(new Field());
        ITickSystem[] systems = [new PlayerSystem(data), new ProductionSystem(data), ship];
        using var world = new SimWorld(new WorldSettings(), new OpenGroundWalkability((_, _) => 300), systems, null, new PlanetTerrain(map, map));
        world.Player.Faction = 0;
        var seat = world.Players.Seats[0];
        var squad = new Squad { Id = world.Squads.NextId(), TemplateId = "crew", Faction = 0 };
        world.Squads.Add(squad);
        var pilot = Spawn(PlanetFace.PositiveX, 42);
        var remote = Spawn(PlanetFace.PositiveY, 0);
        world.RunTicks(32);
        world.Commands.Enqueue(new ScoutOrder("board", [pilot], 0) { Tick = world.Tick });
        world.RunTicks(2);
        Assert.Equal(pilot, Assert.IsType<ScoutState>(ship.Publish(world)).Pilot);
        var hold = ship.Container(world, Cargo.Key)!.Contents!;
        Assert.True(hold.Add(data.Items.Create("70-t")!));

        Open(remote);
        Assert.Null(seat.OpenContainer);
        Take(remote);
        Assert.Single(hold.Items);

        Open(pilot);
        Assert.Equal(Cargo.Key, seat.OpenContainer);
        var box = Assert.Single(world.Snapshot.OnChart(PlanetFace.PositiveX).Machines);
        Assert.Equal(Cargo.Key, box.Site);
        Assert.Single(box.Storage!.Items);
        Assert.Empty(world.Snapshot.OnChart(PlanetFace.PositiveY).Machines);
        Take(pilot);
        Assert.Empty(hold.Items);
        Assert.Single(world.Characters.Cold(pilot.Slot)!.Inventory!.Items);

        CharacterId Spawn(PlanetFace face, float z)
        {
            var crew = new CharacterCold
            {
                IsPlayer = true, Faction = 0, Inventory = new(), SquadId = squad.Id, Stats = new(),
                Race = BodyFixtures.Human, Medical = MedicalState.Create(BodyFixtures.Human, 50)
            };
            var id = world.Characters.Spawn(new CharacterHot { Surface = new(face, 0, z, 300) }, crew, 0);
            squad.Members.Add(id);
            if (squad.Leader.IsNone) squad.Leader = id;

            return id;
        }

        void Open(CharacterId actor)
        {
            world.Commands.Enqueue(new OpenContainerOrder([actor], Cargo.Key) { Tick = world.Tick });
            world.RunTicks(3);
        }

        void Take(CharacterId actor)
        {
            world.Commands.Enqueue(new TakeFromMachine(actor, Cargo.Key, -1) { Tick = world.Tick });
            world.RunTicks(2);
        }
    }

    /// <summary>
    /// The bow enters the next chart before the helm. Both stations remain one vehicle length apart in the pilot's view.
    /// </summary>
    static void CheckCrossing(SimWorld world, CharacterId pilot, CharacterId gunner)
    {
        bool split = false;
        var before = world.Characters.Previous[pilot.Slot].Surface;
        for (int i = 1; i < 2800; i++)
        {
            world.RunTick();
            var helm = world.Characters.Previous[pilot.Slot].Surface;
            var bow = world.Characters.Previous[gunner.Slot].Surface;
            Assert.InRange(PlanetSurface.Distance(before, helm), 0, 3);
            before = helm;
            if (helm.Face == bow.Face) continue;

            split = true;
            Assert.True(PlanetSurface.TryView(helm.Face, bow, 128, out var local, out _));
            Assert.InRange(Math.Abs(helm.X - local.X), 60, 61);
            var view = world.Snapshot.OnChart(helm.Face);
            var ship = Assert.IsType<ScoutState>(ScoutState.Visible(view));
            Assert.InRange(Math.Abs(ship.Position.X - helm.X), 25, 26);
        }

        Assert.True(split);
    }

    /// <summary>
    /// Synthetic crew stations straddle the centre of the craft.
    /// </summary>
    static Flight Scout(IRagdollEnvironment collision)
    {
        var data = SyntheticTown.Data(SyntheticTown.Database());
        var pivots = new Dictionary<string, float[]> { ["Pilot"] = [25.4f, 7.05f, 0], ["Gunner"] = [-35.26f, 7.05f, 0], ["Hatch"] = [4, 7, 11.2f] };
        return new Flight(collision, new(1, 1), pivots, new(null, null, default), data);
    }

    /// <summary>
    /// The surveyed crop and installed home relief, with real building triangles and canopy but no NPC population.
    /// </summary>
    [Fact, Slow]
    public void Installed_flight_reaches_the_woodland_corridor()
    {
        var install = InstallData.Install;
        string? path = Environment.GetEnvironmentVariable("MEITOU_MARS");
        string? grid = Environment.GetEnvironmentVariable("MEITOU_PLANET_CLIMATE");
        Assert.SkipWhen(install is null || path is null || grid is null, "Requires the surveyed crop, climate grids and Kenshi.");
        var db = InstallData.BaseGame!;
        var levels = InstallData.Levels!;
        using var home = TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(install));
        using var mars = TerrainHeightmap.OpenUnrepaired(path);
        float Ground(float x, float z) => home.HeightAt(x, z);
        using var collision = new RagdollGeometry(install, db, levels, Ground, synchronous: true);
        var ship = Scout(collision);
        var terrain = new PlanetTerrain(home, mars);
        using var world = new SimWorld(new WorldSettings(), new OpenGroundWalkability(Ground), [ship], null, terrain);
        var landscape = new MarsLandscape(path, new MarsClimate(grid), db);
        world.Planet!.Navigation.Canopy = new PlanetCanopy(install, db, levels, landscape);
        var start = new CharacterHot { Surface = new(PlanetFace.PositiveY, -50979, 2932, Ground(-50979, 2932)) };
        var pilot = world.Characters.Spawn(start, new CharacterCold { IsPlayer = true }, 0);
        var gunner = world.Characters.Spawn(start, new CharacterCold { IsPlayer = true }, 0);
        world.RunTicks(32);
        var target = new SurfacePosition(PlanetFace.PositiveX, -79884, 57024);
        world.Commands.Enqueue(new ScoutOrder("board", [pilot, gunner], 0) { Tick = world.Tick });
        world.Commands.Enqueue(new ScoutOrder("up", [pilot], 0) { Tick = world.Tick + 5 });
        world.Commands.Enqueue(new ScoutOrder("fly", [pilot], 0, target) { Tick = world.Tick + 200 });

        var state = FlyToHover(world, ship, pilot, gunner);
        Assert.Equal(target.Face, state.Face);
        Assert.InRange(Math.Abs(state.Position.X - target.X), 0, .1);
        Assert.InRange(Math.Abs(state.Position.Z - target.Z), 0, .1);
        Assert.Equal(target.Face, world.Characters.Previous[pilot.Slot].Surface.Face);
        Assert.Equal(target.Face, world.Characters.Previous[gunner.Slot].Surface.Face);
        Assert.Equal(300, state.Hp);

        world.Commands.Enqueue(new ScoutOrder("land", [pilot], 0) { Tick = world.Tick });
        world.RunTicks(2);
        Assert.Equal("Landing area blocked", Assert.IsType<ScoutState>(ship.Publish(world)).Result);

        var clearing = new SurfacePosition(target.Face, -80100, 57024);
        world.Commands.Enqueue(new ScoutOrder("fly", [pilot], 0, clearing) { Tick = world.Tick });
        world.RunTicks(320);
        var above = Assert.IsType<ScoutState>(ship.Publish(world));
        Assert.InRange(Math.Abs(above.Position.X - clearing.X), 0, .1);
        Assert.Equal("Hovering", above.Result);

        world.Commands.Enqueue(new ScoutOrder("land", [pilot], 0) { Tick = world.Tick });
        world.RunTicks(1600);
        var parked = Assert.IsType<ScoutState>(ship.Publish(world));
        Assert.True(parked.Phase == "Parked", parked.ToString());
        world.Commands.Enqueue(new ScoutOrder("leave", [pilot], 0) { Tick = world.Tick });
        world.RunTicks(2);
        var empty = Assert.IsType<ScoutState>(ship.Publish(world));
        Assert.True(empty.Pilot.IsNone && empty.Gunner.IsNone);
    }

    /// <summary>
    /// Simulate every tick without publishing the intermediate views.
    /// </summary>
    static ScoutState FlyToHover(SimWorld world, Flight ship, CharacterId pilot, CharacterId gunner)
    {
        for (int i = 0; i < 160; i++)
        {
            for (int j = 0; j < 1000; j++) world.RunTick(publish: false, views: false);
            var state = Assert.IsType<ScoutState>(ship.Publish(world));
            Assert.True(state.Pilot == pilot && state.Gunner == gunner && state.Phase == "Flying", state.ToString());
            if (state.Result == "Hovering") return state;

            Assert.True(state.Result is "Cruising" or "Turning" or "Climbing", state.ToString());
        }

        throw new InvalidOperationException(ship.Publish(world)?.ToString());
    }
}
