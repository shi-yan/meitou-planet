using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Locks;

namespace Meitou.Simulation.Planet;

/// <summary>
/// Local player door controls and motion without the flat map's prison, crime or NPC routines.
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
        if (world.Tick % LockSystem.WalkerEveryTicks != 0) return;

        foreach (var door in world.Fixtures.DoorFixtures)
        {
            if (door.OpenForEntry || door.Lock is { EffectivelyLocked: true } || world.Offline.Frozen(door.Owner)) continue;
            if (world.Buildings.Find(door.Building) is not { } site || world.Fixtures.DoorSpotOf(door) is not { } spot) continue;
            if (Approaching(world.Characters, site.Face, spot)) FixtureRegistry.OpenDoor(door);
        }
    }

    /// <summary>
    /// Planetary walkers keep their next leg in surface coordinates. Test it against the leaf in the building's chart.
    /// </summary>
    static bool Approaching(CharacterTable table, PlanetFace face, DoorSpot spot)
    {
        Span<Vector3> path = stackalloc Vector3[1];
        foreach (int slot in table.Slots(ColdColumn.Player))
        {
            ref readonly var actor = ref table.Next[slot];
            if (!actor.Alive || actor.Dormant || table.Cold(slot) is not { SurfaceGoal: { } goal } cold) continue;
            if (!PlanetSurface.TryView(face, actor.Surface, WorldLayout.ZoneSize, out var p, out _)) continue;

            var here = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
            if (Math.Abs(here.Y - spot.Foot) > LockSystem.DoorHeight || LockSystem.FromLeaf(here, spot) > LockSystem.OpenReach) continue;

            var next = cold.SurfaceRoute is { Count: > 0 } route ? route.Peek() : goal;
            if (!PlanetSurface.TryView(face, next, WorldLayout.ZoneSize, out var target, out _)) continue;

            path[0] = new((float)target.X, (float)target.Y, (float)target.Z);
            if (LockSystem.Crosses(here, path, 0, spot, 1)) return true;
        }

        return false;
    }
}
