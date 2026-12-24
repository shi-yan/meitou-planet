using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation.Saving;

namespace PlanetCircuit;

/// <summary>
/// Move a complete shared party between private checkpoints. The caller owns both in-memory saves.
/// </summary>
internal static class PartyTransfer
{
    /// <summary>
    /// Only player platoons with fully accounted-for bodies can travel.
    /// </summary>
    internal static List<SavePlatoon> Party(SaveGame game)
    {
        if (game.Clans is { Clans.Count: > 0 } || game.RejectedFiles.Count != 0)
            throw new InvalidDataException("Clan saves and saves with rejected files cannot travel.");

        var squads = SquadReset.PlayerSquads(game);
        if (squads.Count == 0 || squads.Sum(p => p.Characters.Count) == 0 || squads.Any(p => p.CharCount != p.Characters.Count))
            throw new InvalidDataException("Missing or incomplete player platoons.");

        return squads;
    }

    /// <summary>
    /// Validate the player ids against their native save handles, including the record that created each character.
    /// </summary>
    internal static SaveLastingIds.Contents Ids(SaveGame game)
    {
        var ids = SaveLastingIds.Read(game.LastingIds) ?? throw new InvalidDataException("Invalid identity data.");
        var lookup = ids.Entries.ToDictionary(e => e.Hand);
        foreach (var member in Party(game).SelectMany(p => p.Characters))
        {
            if (!lookup.TryGetValue(member.Handle, out var entry) || entry.Record != member.RecordId)
                throw new InvalidDataException("Player has no matching persistent identity.");
        }

        return ids;
    }

    /// <summary>
    /// Replace only the dormant face's party. Its towns, terrain edits, population, weather, and local spawn point stay local.
    /// </summary>
    internal static void Arrive(SaveGame source, SaveGame destination)
    {
        var travelling = Party(source);
        var parked = Party(destination);
        var people = travelling.SelectMany(p => p.Characters).ToList();
        var ids = Ids(source);
        var oldIds = Ids(destination);
        if (source.PlayerFaction!.Id != destination.PlayerFaction!.Id) throw new InvalidDataException("Player factions differ.");

        var origin = parked.SelectMany(p => p.Characters).First().Position;
        var removed = parked.SelectMany(p => p.Characters).Select(c => c.Handle).ToHashSet();
        var keep = oldIds.Entries.Where(e => !removed.Contains(e.Hand)).ToList();
        var visiting = people.Select(c => c.Handle).ToHashSet();
        var incoming = ids.Entries.Where(e => visiting.Contains(e.Hand)).ToList();
        if (incoming.Select(e => e.Id).Intersect(keep.Select(e => e.Id)).Any())
            throw new InvalidDataException("A traveller already exists on the destination.");

        var builder = new SaveBuilder(destination);
        var handles = Allocate(builder, parked, travelling);
        var leader = handles[people[0].Handle];
        foreach (var squad in travelling)
        {
            Remap(squad.Record, handles);
            foreach (var record in squad.File!.Records) Remap(record, handles);
        }

        SquadReset.Move(travelling, origin);
        foreach (var entry in incoming) keep.Add(entry with { Hand = handles[entry.Hand] });
        destination.LastingIds = SaveLastingIds.Write(keep, ids.Prefix, ids.Next);
        destination.Portraits = source.Portraits;
        destination.PlayerFaction.PlatoonCounter = Math.Max(destination.PlayerFaction.PlatoonCounter, source.PlayerFaction.PlatoonCounter);
        CopyClockAndParty(source.Camera, destination.Camera, origin, leader);
        destination.Reindex();
        destination.UpdateDerived();
    }

    /// <summary>
    /// Allocate destination-local containers. Retain complete platoon files, including nested inventory and body records.
    /// </summary>
    static Dictionary<Hand, Hand> Allocate(SaveBuilder builder, List<SavePlatoon> parked, List<SavePlatoon> squads)
    {
        var game = builder.Game;
        int container = game.Platoons.Select(p => p.Handle.C).DefaultIfEmpty().Max();
        foreach (var squad in parked) builder.RemovePlatoon(squad);

        var map = new Dictionary<Hand, Hand>();
        foreach (var squad in squads)
        {
            if (builder.IsPlatoonNameTaken(squad.Name) || game.Platoons.Any(p => p.FileName == squad.FileName))
                throw new InvalidDataException("Platoon name already in use.");

            int serial = builder.Serial();
            var local = squad.Handle with { C = checked(++container), Cs = serial };
            map.Add(squad.Handle, local);
            foreach (var person in squad.Characters) map.Add(person.Handle, person.Handle with { C = container, Cs = serial });

            squad.Record.Id = SaveBuilder.NextNumber(game.Quick);
            game.Quick.Records.Add(squad.Record);
            game.Quick.Data.NextId = Math.Max(game.Quick.Data.NextId, squad.Record.Id);
            game.Platoons.Add(squad);
        }

        return map;
    }

    /// <summary>
    /// Internal links follow the party. A local actor, building or town handle must not resolve on a different face.
    /// </summary>
    static void Remap(FcsRecord record, Dictionary<Hand, Hand> handles)
    {
        foreach (string prefix in Hand.Prefixes(record).ToArray())
        {
            var old = Hand.Read(record, prefix);
            if (old.IsNull) continue;
            if (handles.TryGetValue(old, out var replacement)) replacement.Write(record, prefix);
            else if (old.RecordType is FcsRecordType.Character or FcsRecordType.Platoon or FcsRecordType.Building or FcsRecordType.Town)
                Hand.Null.Write(record, prefix);
        }
    }

    /// <summary>
    /// The active party owns the calendar and funds. Arrival uses the destination's last ground location.
    /// </summary>
    static void CopyClockAndParty(SaveCamera from, SaveCamera to, Vector3 point, Hand leader)
    {
        to.Day = from.Day;
        to.Hour = from.Hour;
        to.Minute = from.Minute;
        to.PlaySeconds = from.PlaySeconds;
        to.PlayerMoney = from.PlayerMoney;
        to.PlayerFactionName = from.PlayerFactionName;
        to.Members = from.Members;
        to.Squads = from.Squads;
        to.Position = point;
        to.SelectedCharacter = leader;
        to.Tracking = Hand.Null;
    }
}
