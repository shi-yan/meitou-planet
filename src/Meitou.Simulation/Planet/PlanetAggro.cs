using Meitou.Data.World;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Planet;

/// <summary>
/// Nearby hostile NPCs issue ordinary attack orders. Only the serial phase can check a path against streamed terrain.
/// </summary>
public sealed class PlanetAggro(CombatSystem combat) : ITickSystem
{
    /// <summary>
    /// Stagger idle actors over a second. The index, search origin and candidate positions all use the previous tick.
    /// </summary>
    public void SlowWorld(World world)
    {
        var table = world.Characters;
        int period = Math.Max(1, (int)Math.Round(1 / world.TickSeconds));
        for (int i = (int)(world.Tick % period); i < table.HighWater; i += period)
        {
            ref readonly var actor = ref table.Previous[i];
            if (!actor.Alive || actor.Dormant || !table.Next[i].Alive || actor.Generation != table.Next[i].Generation) continue;
            if (table.Next[i].Task != (byte)CharacterTask.Idle || table.Cold(i) is not { IsPlayer: false, Fighter: not null } cold) continue;
            if (cold.Fleeing || !CharacterFacts.Conscious(cold) || cold.IsImprisoned || !cold.CarriedBy.IsNone || !AggroSystem.WantsToAttack(cold)) continue;

            double reach = AggroSystem.RangeOf(cold, AggroSystem.OutdoorSight);
            if (reach <= 0) continue;

            var scan = (world, combat, i, cold, best: double.PositiveInfinity, target: -1);
            world.Grid.QuerySurface(actor.Surface, reach, ref scan, Consider);
            if (scan.target < 0) continue;

            world.Defer(new AttackOrder([table.IdOf(i)], table.IdOf(scan.target)) { Tick = world.Tick + 1 });
        }
    }

    /// <summary>
    /// Take the closest conscious enemy with a clear approach or a fortification the raiding party can attack. Equal distances keep the lower slot.
    /// </summary>
    static void Consider(int slot, ref (World world, CombatSystem combat, int i, CharacterCold cold, double best, int target) scan)
    {
        var table = scan.world.Characters;
        ref readonly var other = ref table.Previous[slot];
        if (slot == scan.i || other.Dormant || !table.Next[slot].Alive || other.Generation != table.Next[slot].Generation) return;

        var target = table.Cold(slot)!;
        if (target.Medical is null || !CharacterFacts.Conscious(target) || target.IsImprisoned || !target.CarriedBy.IsNone) return;
        if (!CharacterFacts.RegardsEnemy(scan.world, scan.combat.Memory, scan.combat.Relations, scan.i, scan.cold, slot, target)
            && !CampaignEnemy(scan.world, scan.i, scan.cold, slot, target)) return;

        if ((target.Orders & CharacterOrders.Sneak) != 0 && scan.world.SystemOf<AggroSystem>() is { } senses
            && !senses.Spotted(scan.i, table.IdOf(slot))) return;

        var origin = table.Previous[scan.i].Surface;
        double distance = PlanetSurface.Distance(origin, other.Surface);
        if (distance >= scan.best) return;

        var passage = scan.world.Planet!.Navigation.Sweep(origin, other.Surface, 0);
        if (passage == PlanetNavigation.Passage.Pending) return;
        if (passage == PlanetNavigation.Passage.Blocked && !SiegeTarget(scan.world, scan.i, scan.cold, slot, target)) return;

        scan.best = distance;
        scan.target = slot;
    }

    /// <summary>
    /// A faction can send a hostile assault while its permanent relations with the town owner are neutral.
    /// </summary>
    static bool CampaignEnemy(World world, int attacker, CharacterCold cold, int defender, CharacterCold target)
    {
        if (world.Squads.Find(cold.SquadId) is not { War.IsSet: true } squad) return false;

        var table = world.Characters;
        return table.OnHome(attacker) && table.OnHome(defender) && world.SystemOf<AggroSystem>() is { } senses
            && AggroSystem.CampaignEnemy(world, senses.Towns, senses.Relations, squad.War, cold.Faction, target, table.Previous[defender].Position);
    }

    /// <summary>
    /// A locked route to a defender starts the normal melee plan, which must breach the gate before pursuit can begin.
    /// </summary>
    static bool SiegeTarget(World world, int attacker, CharacterCold cold, int defender, CharacterCold target)
    {
        var table = world.Characters;
        if (!target.IsPlayer || cold.Fighter!.IsAnimal || !table.OnHome(attacker) || !table.OnHome(defender)) return false;
        if (world.Squads.Find(cold.SquadId) is not { War.IsSet: true }) return false;

        return world.SystemOf<LockSystem>() is { } locks
            && locks.BlockedForFight(world, table.Previous[attacker].Position, defender, table.Previous[defender].Position, cold);
    }
}
