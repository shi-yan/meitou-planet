using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Run the base game's campaign packages on a short, flat route with an undefended approach.
/// </summary>
[Slow]
public class PlanetRaidTests
{
    /// <summary>
    /// Record the outcome to distinguish a combat victory from the four-hour timeout.
    /// </summary>
    sealed class Observer : IRaidObserver
    {
        /// <summary>
        /// All hostile campaigns that ended against a player town.
        /// </summary>
        public List<RaidEnd> Ends { get; } = [];

        /// <inheritdoc/>
        public void RaidEnded(SimWorld world, in RaidEnd raid) => Ends.Add(raid);
    }

    /// <summary>
    /// The Anti-Slavers attack a local Wanderer and delay for an empty town. The United Cities need a local camera for their announcement.
    /// </summary>
    [Theory]
    [InlineData("Spring", 1000, "95993-Dialogue.mod", PlanetFace.PositiveY, false)]
    [InlineData("Spring", 1000, "95993-Dialogue.mod", PlanetFace.PositiveX, false)]
    [InlineData("Heng", -1000, "61094-Dialogue.mod", PlanetFace.PositiveY, true)]
    public void Raid_requires_a_local_defender(string townName, int sourceX, string campaign, PlanetFace face, bool server)
    {
        var db = InstallData.BaseGame;
        Assert.SkipWhen(db is null, "Kenshi install not found.");

        var origin = db.OfType(FcsRecordType.Town).First(t => t.Name == townName);
        var source = new TownPlacement("source", origin.StringId, new(sourceX, 300, 2000), null);
        var data = PopulationData.Create(db, [source], new GeneratedAppearances(db, InstallData.Install!.Root));
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var built = StandardSystems.Build(data, walk, new StandardSystemOptions
        {
            Planetary = true,
            Population = new PopulationSettings { CheckEveryTicks = 10 }
        });
        var observer = new Observer();
        using var map = TerrainHeightmap.Open(new MemoryStream(World.TerrainTests.Tiff(3, 3, (_, _) => WorldLayout.HeightToRaw(300))));
        var settings = new WorldSettings { Seed = 5, Threads = 2, Server = server ? new ServerScaling() : null };
        using var world = new SimWorld(settings, walk, [.. built.Systems, observer], null, new PlanetTerrain(map));

        var population = built.Population!;
        var start = db.OfType(FcsRecordType.NewGameStartoff).First(t => t.Name is "The Wanderer" or "Wanderer");
        var party = population.StartPlayer(world, NewGameStart.From(start));
        world.Player.InCreation = false;
        var player = party.Members[0];
        var town = Outpost(world, party.Faction, player, face);

        int seat = server ? world.Players.AddSeat(world.Players.Factions[0]).Id : 0;
        Focus(world, seat, server ? PlanetFace.PositiveX : face);

        int faction = data.FactionOfSite(0);
        Assert.False(data.Relations.IsHostile(faction, party.Faction));
        Assert.True(population.RequestCampaign(world, faction, campaign, town));
        var manager = population.WarOf(faction)!;
        world.RunTicks(data.Factions.Count + 1);
        if (face != PlanetFace.PositiveY)
        {
            Assert.Empty(manager.Actives);
            Assert.True(Assert.Single(manager.Requests).Due > world.GameHours);
            return;
        }

        var raid = Assert.Single(manager.Actives);
        Assert.Equal(0, raid.Phase);
        Assert.False(raid.Reached);
        if (server) WaitForCamera(world, raid, seat);

        VerifyAssault(world, raid, town, observer, manager, data.Factions.Count);
    }

    /// <summary>
    /// Hold the local coordinates fixed across the chart change.
    /// </summary>
    static void Focus(SimWorld world, int seat, PlanetFace face) =>
        world.Commands.Enqueue(new FocusCommand(new(5500, 300, 2000)) { Face = face, Tick = world.Tick, Seat = seat });

    /// <summary>
    /// Give the leader time to reach the announcement point after entering the town radius.
    /// </summary>
    static void WaitForCamera(SimWorld world, CampaignInstance raid, int seat)
    {
        for (int i = 0; i < 60 && raid.ArrivedAt < 0; i++) world.RunTicks(300);
        Assert.True(raid.ArrivedAt >= 0);
        world.RunTicks(4500);
        Assert.True(raid.AnnouncedAt < 0);
        Assert.Equal(0, raid.Phase);

        Focus(world, seat, PlanetFace.PositiveY);
        for (int i = 0; i < 20 && raid.AnnouncedAt < 0; i++) world.RunTicks(100);
        Assert.True(raid.AnnouncedAt >= 0);
    }

    /// <summary>
    /// Wait for actual combat, then check the end notification and release of the platoons.
    /// </summary>
    static void VerifyAssault(SimWorld world, CampaignInstance raid, CampaignTown town, Observer observer, WarManager manager, int cycle)
    {
        for (int i = 0; i < 40 && observer.Ends.Count == 0; i++) world.RunTicks(300);

        Assert.True(raid.Reached);
        Assert.True(raid.FoughtPlayer);
        var end = Assert.Single(observer.Ends);
        Assert.Equal(town, end.Town);
        Assert.Equal(RaidOutcome.WonWithOpenDefences, end.Outcome);
        Assert.Equal(2, raid.Phase);

        // Skip only the post-assault grace period. Each faction gets one manager turn per cycle.
        world.GameHours += 3.1;
        world.RunTicks(cycle + 1);
        Assert.DoesNotContain(raid, manager.Actives);
        Assert.Empty(raid.Platoons);
        Assert.Single(observer.Ends);
    }

    /// <summary>
    /// A player-owned wind generator, with the defender on the approach from the west.
    /// </summary>
    static CampaignTown Outpost(SimWorld world, int faction, CharacterId player, PlanetFace face)
    {
        var home = world.Buildings.AddTown(new(6000, 300, 2000), faction);
        world.Buildings.Add(new BuildSite
        {
            Id = "wind", Town = home.Number, Owner = faction, Position = home.Position,
            Record = "42188-rebirth.mod", Complete = true, Materials = []
        });
        PlanetGameplayTests.Place(world, player, new(face, 5500, 2000, 300));

        return CampaignTown.OfPlayer(home.Number);
    }
}
