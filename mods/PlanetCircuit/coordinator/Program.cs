using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Meitou.Data.Save;
using Meitou.Simulation.Replication.Protocol;
using PlanetCircuit;

if (args is ["identity", var path])
{
    if (File.Exists(path))
    {
        using var existing = PlayerKey.Import(File.ReadAllBytes(path));
        Console.WriteLine(existing.Identity);
        return;
    }

    using var player = PlayerKey.Create();
    using var file = new FileStream(path, new FileStreamOptions
    {
        Mode = FileMode.CreateNew,
        Access = FileAccess.Write,
        UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
    });
    file.Write(player.Export());
    Console.WriteLine(player.Identity);
    return;
}


if (args is ["roster", var folder])
{
    var saved = SaveGame.Load(folder);
    if (saved.RejectedFiles.Count != 0 || saved.Clans is not { Mode: 1 } clans)
        throw new InvalidDataException("Expected a complete multiplayer clan save.");

    var ids = SaveLastingIds.Read(saved.LastingIds)?.Entries.ToDictionary(e => e.Hand);
    var members = clans.Platoons.SelectMany(p => p.Characters)
        .Select(c => new
        {
            faction = c.Platoon.FactionId,
            id = ids is not null && ids.TryGetValue(c.Handle, out var entry) ? entry.Id.ToString() : null,
            name = c.Name
        });
    Console.WriteLine(JsonSerializer.Serialize(new { clans.Bindings, members }));
    return;
}

if (args.Length is not (1 or 3)) throw new ArgumentException("Expected a save or source, destination and output.");

var source = SaveGame.Load(args[0]);
var game = source;
if (args.Length == 3)
{
    if (Directory.Exists(args[2]) || File.Exists(args[2])) throw new IOException("Output checkpoint already exists.");

    game = SaveGame.Load(args[1]);
    PartyTransfer.Arrive(source, game);
    game.Write(args[2]);
    game = SaveGame.Load(args[2]);
}

var entries = PartyTransfer.Ids(game).Entries.ToDictionary(e => e.Hand);
var party = PartyTransfer.Party(game)
    .SelectMany(p => p.Characters)
    .Select(c => new
    {
        id = entries[c.Handle].Id.ToString(),
        c.RecordId,
        c.Name,
        items = c.Inventory == null ? [] : Inventory(SaveInventory.Read(c.Platoon.File!, c.Inventory))
    })
    .OrderBy(c => c.id)
    .ToArray();
var clock = game.Camera;
Console.WriteLine(JsonSerializer.Serialize(new { party, money = clock.PlayerMoney, clock.Day, clock.Hour, clock.Minute }));

/// <summary>
/// Include backpack contents in the arrival check, independent of record order.
/// </summary>
static object[] Inventory(IEnumerable<SaveItem> items)
{
    return items.OrderBy(i => i.BaseId)
        .ThenBy(i => i.Section)
        .ThenBy(i => i.Quantity)
        .Select(i => i.Contents is { Count: > 0 }
            ? (object)new { i.BaseId, i.Section, i.Quantity, contents = Inventory(i.Contents) }
            : new { i.BaseId, i.Section, i.Quantity })
        .ToArray();
}
