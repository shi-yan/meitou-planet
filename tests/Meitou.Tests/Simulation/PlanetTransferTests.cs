using System.Numerics;
using Meitou.Data.Save;
using PlanetCircuit;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A party's persistent identity crosses the boundary. Its native actor and container handles are face-local.
/// </summary>
public class PlanetTransferTests
{
    /// <summary>
    /// Distinct source and target equipment, money and time make a failed transfer visible in the native save.
    /// </summary>
    [Fact]
    public void Round_trip_keeps_party_and_calendar_on_destination_ground()
    {
        var mars = Checkpoint(17, 335, 100, "coat");
        var home = Checkpoint(19, 724, 300, "hat");
        var original = mars.Clone();
        PartyTransfer.Arrive(mars, home);
        Verify(home, 724, 100);
        home.Camera.Minute++;
        PartyTransfer.Arrive(home, original);
        Verify(original, 335, 101);
    }

    /// <summary>
    /// Never invent ids to fill an incomplete departure manifest.
    /// </summary>
    [Fact]
    public void Reject_missing_identity_before_replacing_the_parked_party()
    {
        var source = Checkpoint(17, 335, 100, "coat");
        var destination = Checkpoint(19, 724, 300, "hat");
        source.LastingIds = null;
        Assert.Throws<InvalidDataException>(() => PartyTransfer.Arrive(source, destination));
        Assert.Equal(19UL, Assert.Single(PartyTransfer.Ids(destination).Entries).Id);
    }

    /// <summary>
    /// Construct native records with a wearable item and a valid lasting id.
    /// </summary>
    static SaveGame Checkpoint(ulong id, int height, int minute, string item)
    {
        var builder = new SaveBuilder(id);
        var game = builder.Game;
        var faction = builder.AddFaction("player", "Travellers", true, 1);
        var at = new Vector3(10, height, 50);
        // Make the destination allocate a different container for the travelling squad.
        if (id == 19)
        {
            var local = builder.AddFaction("local", "Residents", false, 1);
            var residents = builder.AddPlatoon("local_0", local.Name, local.Id, "", at);
            builder.AddCharacter(residents, "guard", "Guard", local.Id, at, Quaternion.Identity, false);
        }

        var squad = builder.AddPlatoon("player_0", faction.Name, faction.Id, "", at);
        var actor = builder.AddCharacter(squad, "traveller", "Mira", faction.Id, at, Quaternion.Identity, true);
        builder.SetInventory(squad, actor, [new SaveItem { BaseId = item, Section = "body" }]);
        game.LastingIds = SaveLastingIds.Write([new(actor.Handle, id, actor.RecordId)], 1, 30);
        game.Camera.Hour = minute / 60;
        game.Camera.Minute = minute % 60;
        game.Camera.PlayerMoney = (int)id * 10;
        game.Reindex();
        game.UpdateDerived();
        return game;
    }

    /// <summary>
    /// Load the records and identity sidecar by their new native handles.
    /// </summary>
    static void Verify(SaveGame game, int height, int minutes)
    {
        var actor = Assert.Single(Assert.Single(PartyTransfer.Party(game)).Characters);
        var saved = Assert.Single(PartyTransfer.Ids(game).Entries);
        Assert.Equal(17UL, saved.Id);
        Assert.Equal(actor.Handle, saved.Hand);
        Assert.Equal(actor.Handle, game.Camera.SelectedCharacter);
        Assert.Equal(height, actor.Position.Y);
        Assert.Equal("coat", Assert.Single(SaveInventory.Read(actor.Platoon.File!, actor.Inventory!)).BaseId);
        Assert.Equal(170, game.Camera.PlayerMoney);
        Assert.Equal(minutes, game.Camera.Hour * 60 + game.Camera.Minute);
    }
}
