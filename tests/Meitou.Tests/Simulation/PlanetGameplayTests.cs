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
    /// Normal settlement AI, player jobs and the same movement owner the client uses.
    /// </summary>
    static SimWorld Session(out PopulationData data, bool start)
    {
        var db = SyntheticTown.Database(anatomy: true);
        data = SyntheticTown.Data(db);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var built = StandardSystems.Build(data, walk, new StandardSystemOptions
        {
            Planetary = true,
            Parts = StandardParts.Population | StandardParts.Player | StandardParts.Movement | StandardParts.Ai | StandardParts.Production,
            Population = new PopulationSettings { CheckEveryTicks = 1 }
        });
        var world = Make(built.Systems, walk);
        if (start) built.Population!.StartPlayer(world, NewGameStart.From(db.Find("40-t")!));
        return world;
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
    static void Place(SimWorld world, CharacterId player, SurfacePosition actor)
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
