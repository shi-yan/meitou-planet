using System.Numerics;
using Meitou.Data.World;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Planet;

/// <summary>
/// Door panels, motion and automatic opening for walkers on each chart.
/// </summary>
internal sealed class PlanetDoors(LockSystem locks) : IPausedCommandHandler
{
    /// <summary>
    /// Gate panel actions address an owned site by its unique key, including from the other side of the seam.
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
        {
            if (command is ToggleDoorsOrder or ToggleDoorLocksOrder) locks.DoorInputs(world, command);
        }
    }

    /// <summary>
    /// The fixture registry publishes locks and leaf progress to the same navigation table used on every chart.
    /// </summary>
    public void SlowWorld(World world)
    {
        locks.SyncPlayerBuildings(world);
        world.Fixtures.StepDoors(world.TickSeconds, world.Offline, world);
        LockSystem.HoldAtLeaves(world);
        if (world.Tick % LockSystem.WalkerEveryTicks != 0) return;

        foreach (var door in world.Fixtures.DoorFixtures)
        {
            if (door.OpenForEntry || door.Lock is { EffectivelyLocked: true } || world.Offline.Frozen(door.Owner)) continue;
            if (world.Fixtures.DoorSpotOf(door) is not { } spot) continue;
            var face = world.Buildings.SiteFace(door.Building);
            var scan = new Approach(world, face, spot);
            var centre = new SurfacePosition(face, spot.Centre.X, spot.Centre.Z, spot.Foot);
            world.Grid.QuerySurface(centre, 2 * (LockSystem.OpenReach + spot.HalfWidth), ref scan, CheckWalker);
            if (scan.Opener is { } opener) locks.OpenBy(world, door, opener.Faction);
        }
    }

    /// <summary>
    /// The first eligible walker crossing this leaf in slot order.
    /// </summary>
    record struct Approach(World World, PlanetFace Face, DoorSpot Spot)
    {
        /// <summary>
        /// The character opening the door.
        /// </summary>
        internal CharacterCold? Opener;
    }

    /// <summary>
    /// Native corridors carry their floor and chart. Project surface legs into the door's chart before testing them.
    /// </summary>
    static void CheckWalker(int slot, ref Approach scan)
    {
        if (scan.Opener is not null) return;

        var table = scan.World.Characters;
        ref readonly var actor = ref table.Next[slot];
        if (!actor.Alive || actor.Dormant || table.Cold(slot) is not { IsImprisoned: false } cold || cold.Medical is { Incapacitated: true }) return;
        if (!PlanetSurface.TryView(scan.Face, actor.Surface, WorldLayout.ZoneSize, out var p, out _)) return;

        var here = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
        if (Math.Abs(here.Y - scan.Spot.Foot) > LockSystem.DoorHeight || LockSystem.FromLeaf(here, scan.Spot) > LockSystem.OpenReach) return;
        if (!TaskStart.Eligible(scan.World, cold, TaskType.OpenDoor)) return;

        if (cold.SurfaceGoal is null && ((MoveFlags)actor.Flags & MoveFlags.HasPath) != 0 && actor.Surface.Face == scan.Face
            && LockSystem.Crosses(here, cold.Path, actor.PathCursor, scan.Spot, 2))
        {
            scan.Opener = cold;
            return;
        }

        var next = cold.SurfaceRoute is { Count: > 0 } route ? route.Peek() : cold.SurfaceGoal;
        if (next is null && actor.Task == (byte)CharacterTask.Attack && scan.World.SystemOf<Combat.CombatSystem>() is { } combat)
        {
            var (target, generation) = combat.TargetOf(slot, actor.Generation);
            if (table.IsAlive(new(target, generation))) next = table.Previous[target].Surface;
        }

        if (next is not { } point || !PlanetSurface.TryView(scan.Face, point, WorldLayout.ZoneSize, out var aim, out _)) return;

        Vector3 end = new((float)aim.X, (float)aim.Y, (float)aim.Z);
        if (LockSystem.Crosses(here, [end], 0, scan.Spot, 1)) scan.Opener = cold;
    }
}
