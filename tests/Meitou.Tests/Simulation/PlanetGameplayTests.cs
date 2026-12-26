using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Production;
using Meitou.Data.Gameplay.Combat;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Combat;
using static Meitou.Tests.Bodies.BodyFixtures;
using static Meitou.Tests.Combat.CombatFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Cross-chart gameplay using the normal task, weapon, and save pipelines.
/// </summary>
public class PlanetGameplayTests
{
    /// <summary>
    /// The east edge of the home chart.
    /// </summary>
    const int Edge = WorldLayout.HalfWorldSize;

    /// <summary>
    /// A high flat ground provider would intercept every shot if the wrong terrain were read.
    /// </summary>
    static SimWorld Make(IEnumerable<ITickSystem> systems, IWalkability walk) =>
        new(new WorldSettings { Seed = 5, Threads = 2 }, walk, systems, null, new PlanetTerrain(_ => null));

    /// <summary>
    /// Hit the real neighbour with a bolt or mounted harpoon, ignoring a closer planar decoy.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shot_crosses_a_seam(bool turret)
    {
        var combat = new CombatSystem(KatanaTechniques(), Constants, BaseGame, BodyOptions.Default, DuelFixture.Lengths,
            new CombatOptions { RecordLog = true }) { TurretGuns = new TurretCatalog(TurretTests.Turret()) };
        using var world = Make([combat], new OpenGroundWalkability((_, _) => 940));
        var table = world.Characters;
        var cold = turret ? new Combatant().MakeCold() : RangedTests.Shooter(100, 100, 8);
        var start = new CharacterHot { Surface = new(PlanetFace.PositiveY, Edge - 150, 0, 150), Health = 100, Yaw = MathF.PI / 2 };
        if (turret) cold.CarriedTurret = new CarriedTurret("t", "2-t") { Position = start.Position, Yaw = start.Yaw };
        var gunner = table.Spawn(start, cold, 0);

        CharacterId Enemy(PlanetFace face, double x)
        {
            var target = new Combatant().MakeCold();
            target.Faction = 1;
            return table.Spawn(new CharacterHot { Surface = new(face, x, 0, 150), Health = 100 }, target, 0);
        }

        var decoy = Enemy(PlanetFace.NegativeY, Edge - 70);
        var victim = Enemy(PlanetFace.PositiveX, -Edge + 150);
        if (!turret) world.Commands.Enqueue(new AttackOrder([gunner], victim) { Tick = 0 });

        world.RunTicks(900);

        Assert.True(combat.ProjectilesFired > 0);
        Assert.Contains(combat.Log, e => e.Ranged && e.Defender == victim.Slot && e.Pierce > 0);
        Assert.DoesNotContain(combat.Log, e => e.Defender == decoy.Slot);
    }

    /// <summary>
    /// A player-built gun on Mars accepts the local gunner even with another character at matching Kenshi coordinates.
    /// </summary>
    [Fact]
    public void Mounted_gun_only_accepts_a_local_operator()
    {
        var combat = new CombatSystem(KatanaTechniques(), Constants, BaseGame, BodyOptions.Default, DuelFixture.Lengths, new CombatOptions())
        {
            TurretGuns = new TurretCatalog(TurretTests.Turret()),
        };
        using var world = Make([combat], new OpenGroundWalkability((_, _) => 150));
        world.Buildings.Add(new Meitou.Simulation.Construction.BuildSite
        {
            Id = "post", Record = "2-t", Face = PlanetFace.PositiveX, Position = new(0, 150, 0),
            Rotation = Quaternion.Identity, Complete = true, Materials = [],
        });

        CharacterCold Operator(PlanetFace face)
        {
            var cold = new Combatant().MakeCold();
            cold.IsPlayer = true;
            cold.Operating = true;
            cold.OperateSite = "post";
            var state = new CharacterHot { Surface = new(face, 0, 0, 150), Health = 100, Task = (byte)CharacterTask.Operate };
            world.Characters.Spawn(state, cold, 0);
            return cold;
        }

        var distant = Operator(PlanetFace.PositiveY);
        var local = Operator(PlanetFace.PositiveX);
        world.RunTick();
        Assert.Null(distant.Gunning);
        Assert.Equal("post", local.Gunning);
    }

    /// <summary>
    /// Normal settlement AI, player jobs and the same movement owner the client uses.
    /// </summary>
    static SimWorld Session(out PopulationData data, bool start)
    {
        var db = SyntheticTown.Database(anatomy: true, carriable: true);
        data = SyntheticTown.Data(db);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var built = StandardSystems.Build(data, walk, new StandardSystemOptions
        {
            Planetary = true,
            Parts = StandardParts.Population | StandardParts.Player | StandardParts.Movement | StandardParts.Ai | StandardParts.Production
                | StandardParts.Carry,
            Population = new PopulationSettings { CheckEveryTicks = 1 }
        });
        var world = Make(built.Systems, walk);
        if (start) built.Population!.StartPlayer(world, NewGameStart.From(db.Find("40-t")!));
        return world;
    }

    /// <summary>
    /// An identical address on another face neither activates the home outpost nor brings that face into Kenshi campaign range.
    /// </summary>
    [Fact]
    public void Raid_presence_requires_a_player_on_the_home_face()
    {
        using var world = Session(out _, true);
        var population = world.SystemOf<PopulationSystem>()!;
        var party = world.Squads.Find(world.Player.Squad)!;
        var home = world.Buildings.AddTown(new(50000, 100, 50000), party.Faction);
        var away = world.Buildings.AddTown(home.Position, party.Faction);
        away.Face = PlanetFace.PositiveX;
        foreach (var id in party.Members) Place(world, id, new(away.Face, 50000, 50000, 100));

        Assert.False(population.TownActive(world, CampaignTown.OfPlayer(home.Number)));
        Assert.False(population.TownActive(world, CampaignTown.OfPlayer(away.Number)));

        world.RunTicks(1);
        Place(world, party.Members[0], new(home.Face, 50000, 50000, 100));
        Assert.True(population.TownActive(world, CampaignTown.OfPlayer(home.Number)));
    }

    /// <summary>
    /// The knockout order must reach a local target and ignore a target on another face at the same coordinates.
    /// </summary>
    [Fact]
    public void Knockout_orders_are_local_to_the_attackers_face()
    {
        using var world = Session(out _, true);
        var party = world.Squads.Find(world.Player.Squad)!;
        var attacker = party.Members[0];
        var target = party.Members[1];
        Place(world, attacker, new(PlanetFace.PositiveX, 0, 0, 100));
        Place(world, target, new(PlanetFace.PositiveY, 0, 5, 100));
        world.Commands.Enqueue(new StealthKoOrder([attacker], target) { Tick = world.Tick });
        world.RunTick();
        Assert.NotEqual((byte)CharacterTask.StealthKo, world.Characters.Previous[attacker.Slot].Task);

        Place(world, target, new(PlanetFace.PositiveX, 0, 5, 100));
        world.Commands.Enqueue(new StealthKoOrder([attacker], target) { Tick = world.Tick });
        world.RunTick();
        Assert.Equal((byte)CharacterTask.StealthKo, world.Characters.Previous[attacker.Slot].Task);
    }

    /// <summary>
    /// Approach and lift across the seam, cross with the passenger, reload and set them down across the edge.
    /// </summary>
    [Fact]
    public void Carry_across_seam_survives_reload()
    {
        using var world = Session(out var data, true);
        var squad = world.Squads.Find(world.Player.Squad)!;
        var carrier = squad.Members[0];
        var mate = squad.Members[1];
        var table = world.Characters;
        Place(world, carrier, new(PlanetFace.PositiveY, Edge - 80, 0, 100));
        Place(world, mate, new(PlanetFace.PositiveX, -Edge + 6, 0, 100));
        Assert.True(CarrySystem.CanCarry(world, table.Cold(carrier.Slot)!));
        Assert.True(CarrySystem.CanBeLifted(world, table.Cold(mate.Slot)!, table.Cold(carrier.Slot)!));
        world.Commands.Enqueue(new PickUpOrder([carrier], mate) { Tick = 0 });
        world.RunTicks(240);

        Assert.Equal(carrier, table.Cold(mate.Slot)!.CarriedBy);
        Assert.Equal(PlanetFace.PositiveY, table.Previous[carrier.Slot].Surface.Face);
        Assert.True(table.Previous[carrier.Slot].Surface.X > Edge - 80);
        Assert.Equal(table.Previous[carrier.Slot].Surface, table.Previous[mate.Slot].Surface);
        world.Commands.Enqueue(new MoveOrder([carrier], new(-Edge + 1, 100, 0)) { Tick = world.Tick, TargetFace = PlanetFace.PositiveX });
        world.RunTicks(180);
        var at = table.Previous[carrier.Slot].Surface;
        Assert.Equal(PlanetFace.PositiveX, at.Face);
        Assert.Equal(at, table.Previous[mate.Slot].Surface);

        var root = Directory.CreateTempSubdirectory();
        try
        {
            var folder = Path.Combine(root.FullName, QuickSave.Name);
            SaveCapture.Capture(world, data, new SaveClock(1, 12, 0)).Write(folder);
            using var loaded = Session(out var fresh, false);
            SaveLoader.Load(loaded, SaveGame.Load(folder), fresh);
            loaded.RunTicks(24);

            var members = loaded.Squads.Find(loaded.Player.Squad)!.Members;
            var restored = loaded.Characters;
            Assert.Equal(members[0], restored.Cold(members[1].Slot)!.CarriedBy);
            restored.Place(members[0].Slot, restored.Previous[members[0].Slot].Position, MathF.PI);
            loaded.Commands.Enqueue(new PutDownOrder([members[0]]) { Tick = loaded.Tick });
            loaded.RunTicks(90);

            Assert.True(restored.Cold(members[1].Slot)!.CarriedBy.IsNone);
            var landing = restored.Previous[members[1].Slot].Surface;
            Assert.Equal(PlanetFace.PositiveY, landing.Face);
            Assert.Equal(100, landing.Height);
            Assert.Equal(3, PlanetSurface.Distance(at, landing), 4);
        }
        finally
        {
            root.Delete(true);
        }
    }

    /// <summary>
    /// A permanent follow job uses the squad member's global identity across the eastern edge.
    /// </summary>
    [Fact]
    public void Permanent_follow_job_crosses_the_seam()
    {
        using var world = Session(out _, true);
        var squad = world.Squads.Find(world.Player.Squad)!;
        var leader = squad.Members[0];
        var mate = squad.Members[1];
        var table = world.Characters;
        Place(world, leader, new(PlanetFace.PositiveX, -Edge + 80, 0));
        Place(world, mate, new(PlanetFace.PositiveY, Edge - 50, 0));
        var cold = table.Cold(mate.Slot)!;
        var job = PermaJob.OfCharacter(TaskType.StayCloseToTarget, leader);
        Assert.True(PermaJobs.Restore(cold, job.Type, job));

        world.RunTicks(360);

        var end = table.Previous[mate.Slot].Surface;
        Assert.Equal(PlanetFace.PositiveX, end.Face);
        Assert.InRange(PlanetSurface.Distance(end, table.Previous[leader.Slot].Surface), 0, MovementSystem.FollowSlack + 0.1);
    }

    /// <summary>
    /// Place an actor between ticks on a specified chart.
    /// </summary>
    internal static void Place(SimWorld world, CharacterId player, SurfacePosition actor)
    {
        ref var state = ref world.Characters.Next[player.Slot];
        state.Surface = actor;
        world.Characters.Place(player.Slot, state.Position, state.Yaw);
    }

    /// <summary>
    /// Keep a precise address, a queued destination and per-face edits through the actual disk format.
    /// </summary>
    [Fact]
    public void Planetary_save_round_trip()
    {
        using var world = Session(out var data, true);
        var player = world.Squads.Find(world.Player.Squad)!.Members[0];
        var actor = new SurfacePosition(PlanetFace.PositiveX, 1234.123456, 300, 100);
        Place(world, player, actor);
        world.Commands.Enqueue(new DebugSpawn("2-t", new(1190, 300), DebugSpawn.HostileFaction) { Tick = 0, Face = actor.Face });
        world.Commands.Enqueue(new MoveOrder([player], new(2000, 100, 300)) { Tick = 0, TargetFace = PlanetFace.PositiveX });
        world.Commands.Enqueue(new MoveOrder([player], new(3000, 100, 300)) { Tick = 0, TargetFace = PlanetFace.NegativeZ, Queued = true });
        world.RunTicks(4);
        var before = world.Characters.Previous[player.Slot].Surface;
        Assert.Equal(PlanetFace.PositiveX, before.Face);
        Assert.True(before.X > actor.X);

        var patch = new TerrainPatch("rim", 1, 1, 1, 1, [222]);
        world.Planet!.Terrain.SetPatches(actor.Face, TerrainPatches.Empty.With(patch));
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var folder = Path.Combine(root.FullName, QuickSave.Name);
            SaveCapture.Capture(world, data, new SaveClock(1, 12, 0)).Write(folder);
            var save = SaveGame.Load(folder);
            using var loaded = Session(out var fresh, false);
            var result = SaveLoader.Load(loaded, save, fresh);
            Assert.True(result.WildPlatoons > 0, string.Join(" ", result.Notes));
            var restored = loaded.Squads.Find(loaded.Player.Squad)!.Members[0];
            var terrain = loaded.Planet!.Terrain;
            Assert.NotNull(terrain.Patches(actor.Face).Find("rim"));
            Assert.Null(terrain.Patches(PlanetFace.PositiveY).Find("rim"));
            Assert.Equal(before, loaded.Characters.Previous[restored.Slot].Surface);

            loaded.RunTicks(4);
            Assert.True(loaded.Characters.Previous[restored.Slot].Surface.X > before.X);
            Assert.Contains(loaded.Characters.Cold(restored.Slot)!.SecondList, entry => entry.Face == PlanetFace.NegativeZ);
            loaded.RunTicks(60);
            var live = loaded.Characters.Previous.ToArray().Where(hot => hot.Alive).Select(hot => hot.Surface).ToArray();
            Assert.Contains(live, at => at.Face == PlanetFace.PositiveX && Math.Abs(at.X - 1190) < 1);
        }
        finally
        {
            root.Delete(true);
        }
    }
}
