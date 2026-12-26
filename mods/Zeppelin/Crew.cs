using Meitou.Data.World;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Locks;

namespace Zeppelin;

/// <summary>
/// Two fixed crew stations with a shared carrier identity.
/// </summary>
internal sealed class Crew(CarrierId carrier, Dictionary<string, float[]> pivots, Meitou.Simulation.Ragdolls.IRagdollEnvironment? environment)
{
    /// <summary>
    /// Shared hold owned by this craft only.
    /// </summary>
    readonly CharacterHold _hold = new(carrier);

    /// <summary>
    /// Current vehicle frame for boarding, dismounts and carried positions.
    /// </summary>
    internal ScoutPlacement Sites { get; } = new(environment);

    /// <summary>
    /// Helm occupant.
    /// </summary>
    internal CharacterId Pilot { get; private set; } = CharacterId.None;

    /// <summary>
    /// Bow occupant, independent of the weapon on the mount.
    /// </summary>
    internal CharacterId Gunner { get; private set; } = CharacterId.None;

    /// <summary>
    /// Persistent identities for the occupied stations. Never serialize world-local slots.
    /// </summary>
    internal LastingId PilotKey => Pilot.IsNone ? default : _pilotKey;

    /// <summary>
    /// Persistent bow occupant, including when the weapon is unmounted.
    /// </summary>
    internal LastingId GunnerKey => Gunner.IsNone ? default : _gunnerKey;

    /// <summary>
    /// Allocated at boarding, before save capture freezes the world's id table.
    /// </summary>
    LastingId _pilotKey, _gunnerKey;

    /// <summary>
    /// Reuse the immutable station list until the crew changes. The pilot is the camera anchor.
    /// </summary>
    (CharacterId Pilot, CharacterId Gunner, CarrierStation[]? Seats) _published;

    /// <summary>
    /// Resolve an exported marker against the current pose.
    /// </summary>
    Vector3 Point(string name, Vector3 at, float yaw) =>
        at + PlanetCarrierSnapshot.Offset(new Vector3(pivots[name]), yaw);

    /// <summary>
    /// Only occupied markers participate in the display pose.
    /// </summary>
    internal IReadOnlyList<CarrierStation> Stations
    {
        get
        {
            if (_published.Seats is { } seats && _published.Pilot == Pilot && _published.Gunner == Gunner) return seats;

            var occupied = new List<CarrierStation>(2);
            if (!Pilot.IsNone) occupied.Add(new(Pilot, new Vector3(pivots["Pilot"])));
            if (!Gunner.IsNone) occupied.Add(new(Gunner, new Vector3(pivots["Gunner"])));

            _published = (Pilot, Gunner, occupied.ToArray());
            return _published.Seats;
        }
    }

    /// <summary>
    /// Whether an order names a held character.
    /// </summary>
    internal bool Contains(CharacterId id) => !id.IsNone && (Pilot == id || Gunner == id);

    /// <summary>
    /// Whether the helm can steer.
    /// </summary>
    internal bool CanFly(World world) => world.Characters.TryResolveNext(Pilot, out int slot)
        && world.Characters.Cold(slot) is { IsPlayer: true } cold && cold.ModHold == _hold && !CharacterFacts.Down(cold);

    /// <summary>
    /// Measure approach at the hinge, including the height difference.
    /// </summary>
    internal bool Near(World world, Vector3 at, float yaw)
    {
        var table = world.Characters;
        var hinge = Point("Hatch", at, yaw);
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!table.Next[i].Alive || table.Cold(i)?.IsPlayer != true) continue;
            if (table.Next[i].Surface.Face == Sites.Face && AtDoor(table.Next[i].Position, hinge)) return true;
        }

        return false;
    }

    /// <summary>
    /// Four metres from the gate.
    /// </summary>
    static bool AtDoor(Vector3 position, Vector3 hinge) => Vector3.DistanceSquared(position, hinge) <= 40 * 40;

    /// <summary>
    /// Fill the helm first, then the bow. Never steal a passenger from another hold.
    /// </summary>
    internal string Board(World world, ScoutOrder command, Vector3 at, float yaw)
    {
        var table = world.Characters;
        var hinge = Point("Hatch", at, yaw);
        int count = 0;
        foreach (var id in world.Ordered(command, command.Crew))
        {
            if (!Pilot.IsNone && !Gunner.IsNone) break;
            if (!table.TryResolveNext(id, out int slot) || table.Next[slot].Surface.Face != Sites.Face
                || !AtDoor(table.Next[slot].Position, hinge)) continue;
            if (table.Cold(slot) is not { IsPlayer: true, ModHold: null, CarriedTurret: null, Aboard: null, InSomething: HeldState.None } cold) continue;
            if (CharacterFacts.Down(cold) || !cold.Carrying.IsNone) continue;

            var key = world.LastingIds.GetOrGive(id);
            if (Pilot.IsNone) (Pilot, _pilotKey) = (id, key);
            else (Gunner, _gunnerKey) = (id, key);
            cold.ModHold = _hold;
            count++;
        }

        return count == 0 ? "Select available crew near the hatch" : "Boarded";
    }

    /// <summary>
    /// Restore the original stations independently. Missing occupants leave empty seats.
    /// </summary>
    internal void Restore(World world, LastingId pilot, LastingId gunner)
    {
        (Pilot, _pilotKey) = (Attach(world, pilot), pilot);
        (Gunner, _gunnerKey) = (Attach(world, gunner), gunner);
    }

    /// <summary>
    /// Never displace another carrier or attach a different character reusing a saved slot.
    /// </summary>
    CharacterId Attach(World world, LastingId key)
    {
        var id = world.LastingIds.Find(key);
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot)) return CharacterId.None;
        if (table.Cold(slot) is not { IsPlayer: true, ModHold: null, Aboard: null, InSomething: HeldState.None } cold)
            return CharacterId.None;

        cold.ModHold = _hold;
        return id;
    }

    /// <summary>
    /// Keep the crew attached until both exits are usable.
    /// </summary>
    internal string Leave(World world, Vector3 at, float yaw)
    {
        if (!TryLeave(world, at, yaw)) return "Exit blocked";
        return "Disembarked";
    }

    /// <summary>
    /// Use the same exit validation for normal disembarking and crash recovery.
    /// </summary>
    internal bool TryLeave(World world, Vector3 at, float yaw)
    {
        if (!Sites.Exit(world, at, yaw, false, out var helm)
            || !Sites.Exit(world, at, yaw, true, out var bow)) return false;

        Release(world.Characters, Pilot, helm, yaw);
        Release(world.Characters, Gunner, bow, yaw);
        Pilot = Gunner = CharacterId.None;
        return true;
    }

    /// <summary>
    /// Clear only this craft's own holds.
    /// </summary>
    void Release(CharacterTable table, CharacterId id, Vector3 point, float yaw)
    {
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold || cold.ModHold != _hold) return;

        cold.ModHold = null;
        table.Place(slot, point, yaw);
    }

    /// <summary>
    /// Reposition occupied stations and drop stale character generations.
    /// </summary>
    internal void Carry(World world, Vector3 at, float yaw)
    {
        Pilot = Place(world.Characters, Pilot, Point("Pilot", at, yaw), yaw);
        Gunner = Place(world.Characters, Gunner, Point("Gunner", at, yaw), yaw);
    }

    /// <summary>
    /// Both occupants face the bow, local negative X.
    /// </summary>
    CharacterId Place(CharacterTable table, CharacterId id, Vector3 at, float yaw)
    {
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot)?.ModHold != _hold) return CharacterId.None;

        var point = PlanetSurface.Resolve(Sites.Face, at.X, at.Z);
        table.Next[slot].Surface = point;
        var local = new Vector3((float)point.X, at.Y, (float)point.Z);
        if (point.Face != Sites.Face) yaw += (float)PlanetSurface.ChartTurn(Sites.Face, point);
        table.Place(slot, local, yaw + BowMount.Forward);
        return id;
    }
}
