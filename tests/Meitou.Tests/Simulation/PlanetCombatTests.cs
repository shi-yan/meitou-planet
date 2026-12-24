using Meitou.Data;
using Meitou.Data.World;
using Meitou.Simulation.Movement;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Tests.Combat;
using static Meitou.Tests.Bodies.BodyFixtures;
using static Meitou.Tests.Combat.CombatFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Exercise ordinary attack tasks, swing timing and actual limb damage over a surface seam.
/// </summary>
public class PlanetCombatTests
{
    /// <summary>
    /// The target's chart is one step east of home.
    /// </summary>
    const int Edge = WorldLayout.HalfWorldSize;

    /// <summary>
    /// Uniform ground without a body system changing swimming state during the test.
    /// </summary>
    static SimWorld Make(bool retaliation = false)
    {
        var combat = new CombatSystem(KatanaTechniques(), Constants, BaseGame, BodyOptions.Default, DuelFixture.Lengths,
            new CombatOptions { TickMedical = false });

        var systems = new List<ITickSystem> { combat };
        if (retaliation) systems.Add(new RetaliationSystem(combat));
        systems.Add(new Meitou.Simulation.Planet.PlanetAggro(combat));

        return new(new WorldSettings { Threads = 2, MinPartitionSize = 1, Seed = 1 }, new OpenGroundWalkability((_, _) => 940),
            systems, null, new PlanetTerrain(_ => null));
    }

    /// <summary>
    /// One NPC and passive targets in another faction.
    /// </summary>
    static CharacterId Spawn(SimWorld world, PlanetFace face, double x, bool npc = false)
    {
        var cold = new Combatant { Defence = 1, Attack = 90 }.MakeCold();
        cold.IsPlayer = !npc;
        cold.Faction = npc ? 1 : 2;
        var actor = new CharacterHot { Surface = new(face, x, 0, 100), Health = 100, MaxSpeed = 60, WalkSpeed = 30, Mode = SpeedMode.Free };
        return world.Characters.Spawn(actor, cold, world.Tick);
    }

    /// <summary>
    /// A second candidate with exactly the victim's local coordinates must escape both selection and collateral damage.
    /// </summary>
    [Theory]
    [InlineData(7)]
    [InlineData(140)]
    public void Npc_acquires_and_wounds_only_the_neighbour(int offset)
    {
        using var world = Make();
        var attacker = Spawn(world, PlanetFace.PositiveY, Edge - 9, true);
        var distant = Spawn(world, PlanetFace.NegativeY, -Edge + offset);
        var victim = Spawn(world, PlanetFace.PositiveX, -Edge + offset);
        var table = world.Characters;

        world.RunTicks(3);
        Assert.Equal(victim.Slot, world.SystemOf<CombatSystem>()!.StateOf(attacker).TargetSlot);
        world.RunTicks(900);

        if (offset > 100) Assert.Equal(PlanetFace.PositiveX, table.Previous[attacker.Slot].Surface.Face);
        Assert.Contains(table.Cold(victim.Slot)!.Medical!.Parts, part => part.Fraction < 1);
        Assert.DoesNotContain(table.Cold(distant.Slot)!.Medical!.Parts, part => part.Fraction < 1);
    }

    /// <summary>
    /// An obstruction across the seam prevents automatic acquisition until removed.
    /// </summary>
    [Fact]
    public void Wall_occludes_an_adjacent_target()
    {
        using var world = Make();
        var attacker = Spawn(world, PlanetFace.PositiveY, Edge - 9, true);
        var victim = Spawn(world, PlanetFace.PositiveX, -Edge + 7);
        var point = new SurfacePosition(PlanetFace.PositiveX, -Edge + 2, 0);
        var nav = world.Planet!.Navigation;
        nav.SetWalls([new(point with { Z = -20 }, point with { Z = 20 })]);

        world.RunTicks(90);
        var combat = world.SystemOf<CombatSystem>()!;
        Assert.False(combat.StateOf(attacker).Fighting);

        nav.SetWalls([]);
        world.RunTicks(3);
        Assert.Equal(victim.Slot, combat.StateOf(attacker).TargetSlot);

        world.RunTicks(37);
        Assert.True(combat.StateOf(attacker).Fighting || world.Characters.Cold(victim.Slot)!.Medical!.Incapacitated,
            "The attack must continue while the adjacent enemy stands.");
    }

    /// <summary>
    /// An idle target can turn and defend across a seam before the first swing lands.
    /// </summary>
    [Fact]
    public void Alerted_target_fights_back()
    {
        using var world = Make(retaliation: true);
        var attacker = Spawn(world, PlanetFace.PositiveY, Edge - 9, true);
        var victim = Spawn(world, PlanetFace.PositiveX, -Edge + 7);

        world.RunTicks(10);

        Assert.Equal(attacker.Slot, world.SystemOf<CombatSystem>()!.StateOf(victim).TargetSlot);
    }

    /// <summary>
    /// An attack clip crossing the seam must finish on the destination floor, even with a different planar ground provider.
    /// </summary>
    [Fact]
    public void Swing_root_uses_destination_floor()
    {
        using var world = Make();
        var id = Spawn(world, PlanetFace.PositiveY, Edge - 2, true);
        var actor = world.Characters.Previous[id.Slot];

        AnimationSystem.Relocate(world, id.Slot, ref actor, new(8, 0));

        Assert.Equal(PlanetFace.PositiveX, actor.Surface.Face);
        Assert.Equal(WorldWater.Height, actor.Surface.Height);
    }

    /// <summary>
    /// Coincident local positions on opposite charts do not start a fight.
    /// </summary>
    [Fact]
    public void Opposite_faces_are_out_of_sight()
    {
        using var world = Make();
        var attacker = Spawn(world, PlanetFace.PositiveY, 0, true);
        Spawn(world, PlanetFace.NegativeY, 0);

        world.RunTicks(90);

        Assert.False(world.SystemOf<CombatSystem>()!.StateOf(attacker).Fighting);
    }
}
