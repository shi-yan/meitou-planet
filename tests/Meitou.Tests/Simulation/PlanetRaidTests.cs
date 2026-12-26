using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Run the base game's campaign packages on a short, flat route with real actors and fixtures.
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
    /// Flat dry land across all charts.
    /// </summary>
    static TerrainHeightmap Terrain() =>
        TerrainHeightmap.Open(new MemoryStream(World.TerrainTests.Tiff(3, 3, (_, _) => WorldLayout.HeightToRaw(300))));

    /// <summary>
    /// Start a Wanderer near one faction town, leaving the outpost approach free of unrelated encounters.
    /// </summary>
    static SimWorld Session(TerrainHeightmap map, Observer observer, string townName, int sourceX, bool server)
    {
        var db = InstallData.BaseGame!;
        var origin = db.OfType(FcsRecordType.Town).First(t => t.Name == townName);
        var source = new TownPlacement("source", origin.StringId, new(sourceX, 300, 2000), null);
        var data = PopulationData.Create(db, [source], new GeneratedAppearances(db, InstallData.Install!.Root));
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var built = StandardSystems.Build(data, walk, new StandardSystemOptions
        {
            Planetary = true,
            Population = new PopulationSettings { CheckEveryTicks = 10 }
        });
        var settings = new WorldSettings { Seed = 5, Threads = 2, Server = server ? new ServerScaling() : null };
        var world = new SimWorld(settings, walk, [.. built.Systems, observer], null, new PlanetTerrain(map));

        var population = built.Population!;
        var start = db.OfType(FcsRecordType.NewGameStartoff).First(t => t.Name is "The Wanderer" or "Wanderer");
        population.StartPlayer(world, NewGameStart.From(start));
        world.Player.InCreation = false;

        return world;
    }

    /// <summary>
    /// A protection demand has two distinct outcomes. Payment hires the visitors. Refusal sends them home.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Black_dog_protection_demand(bool pay)
    {
        Assert.SkipWhen(InstallData.Install is null, "Kenshi install not found.");
        using var map = Terrain();
        var observer = new Observer();
        using var world = Session(map, observer, "Black Dog HQ", -1000, false);
        var population = world.SystemOf<PopulationSystem>()!;
        var party = world.Squads.Find(world.Player.Squad)!;
        var player = party.Members[0];
        var town = Outpost(world, party.Faction, player, PlanetFace.PositiveY);
        Focus(world, 0, PlanetFace.PositiveY);
        world.Player.Money = 100000;

        int faction = population.Data.FactionOfSite(0);
        Assert.True(population.RequestCampaign(world, faction, "96522-Dialogue.mod", town));
        var manager = population.WarOf(faction)!;
        world.RunTicks(population.Data.Factions.Count + 1);
        var raid = Assert.Single(manager.Actives);
        for (int i = 0; i < 200 && raid.AnnouncedAt < 0; i++) world.RunTicks(60);
        Assert.True(raid.AnnouncedAt >= 0);

        var leader = raid.Announcer;
        world.RunTicks(450);
        AnswerDemand(world, player, leader, pay);
        var start = world.Characters.Previous[leader.Slot].Position;
        world.RunTicks(2400);

        Assert.False(raid.FoughtPlayer);
        Assert.Equal(pay ? 96000 : 100000, world.Player.Money);
        if (pay)
        {
            Assert.Empty(observer.Ends);
            Assert.Equal(1, raid.Phase);
            Assert.False(world.Squads.Find(world.Platoons.Find(raid.Leader)!.SquadId)!.War.IsSet);
        }
        else
        {
            Assert.Equal(RaidOutcome.Retreated, Assert.Single(observer.Ends).Outcome);
            Assert.True(world.Characters.Previous[leader.Slot].Position.X < start.X - 500);
            Assert.Empty(manager.Requests);
        }
    }

    /// <summary>
    /// Approach the announcing leader and follow the base game's reply order up to the payment decision.
    /// </summary>
    static void AnswerDemand(SimWorld world, CharacterId player, CharacterId leader, bool pay)
    {
        var talk = world.SystemOf<DialogueSystem>()!;
        world.Commands.Enqueue(new TalkOrder(player, leader) { Tick = world.Tick });
        for (int i = 0; i < 3000 && talk.PublishConversation() is null; i++) world.RunTick();

        foreach (int choice in new[] { 0, 0, pay ? 0 : 1 })
        {
            var view = Assert.IsType<ConversationView>(talk.PublishConversation());
            Assert.Equal(leader, view.Npc);
            Assert.InRange(choice, 0, view.Choices.Count - 1);
            world.Commands.Enqueue(new DialogueChoice(choice) { Tick = world.Tick });
            world.RunTicks(5);
        }

        if (talk.PublishConversation() is { Choices.Count: 1 })
        {
            world.Commands.Enqueue(new DialogueChoice(0) { Tick = world.Tick });
            world.RunTicks(5);
        }

        Assert.Null(talk.PublishConversation());
    }

    /// <summary>
    /// The Anti-Slavers attack a local Wanderer and delay for an empty town. The United Cities need a local camera for their announcement.
    /// </summary>
    [Theory]
    [InlineData("Spring", 1000, "95993-Dialogue.mod", PlanetFace.PositiveY, false, false)]
    [InlineData("Spring", 1000, "95993-Dialogue.mod", PlanetFace.PositiveY, false, true)]
    [InlineData("Spring", 1000, "95993-Dialogue.mod", PlanetFace.PositiveX, false, false)]
    [InlineData("Heng", -1000, "61094-Dialogue.mod", PlanetFace.PositiveY, true, false)]
    public void Raid_requires_a_local_defender(string townName, int sourceX, string campaign, PlanetFace face, bool server, bool fortified)
    {
        Assert.SkipWhen(InstallData.Install is null, "Kenshi install not found.");
        using var nav = fortified ? new NavSystem(InstallData.Install!, InstallData.BaseGame!, new(), SyntheticTown.Ground) : null;
        using var map = Terrain();
        var observer = new Observer();
        using var world = Session(map, observer, townName, sourceX, server);
        var population = world.SystemOf<PopulationSystem>()!;
        var data = population.Data;
        var party = world.Squads.Find(world.Player.Squad)!;
        var player = party.Members[0];
        var town = Outpost(world, party.Faction, player, face);

        var gate = nav is null ? null : Fortify(world, town, party.Faction, player, nav);

        int seat = server ? world.Players.AddSeat(world.Players.Factions[0]).Id : 0;
        Focus(world, seat, server ? PlanetFace.PositiveX : face);

        int faction = data.FactionOfSite(0);
        Assert.False(data.Relations.IsHostile(faction, party.Faction));
        if (fortified) data.Relations.Set(faction, party.Faction, -100);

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
        if (gate is not null) VerifyBreach(world, raid, gate, nav!);

        VerifyAssault(world, raid, town, observer, manager, data.Factions.Count);
    }

    /// <summary>
    /// Model the two regions on either side of the west gate.
    /// </summary>
    sealed class GateRegions(float leafX) : IGateRegions
    {
        /// <inheritdoc/>
        public int CodeAt(Vector3 at) => at.X < leafX ? 0 : 1;

        /// <inheritdoc/>
        public IReadOnlyList<GateLink> Gates { get; } = [new("gate", [0, 1])];
    }

    /// <summary>
    /// Register a locked gate and supply the same region command as the host streamer.
    /// </summary>
    static Fixture Fortify(SimWorld world, CampaignTown town, int faction, CharacterId player, NavSystem nav)
    {
        world.Fixtures.Doors = new NavAdapter(nav.Walkability);
        var record = world.Characters.Cold(player.Slot)!.RecordId;
        world.Commands.Enqueue(new DebugSpawn(record, new(5560, 2000), "player") { Tick = world.Tick });
        world.Buildings.Add(new BuildSite
        {
            Id = "gate", Town = town.PlayerTown, Owner = faction, Position = new(5000, 300, 2000),
            Record = "3007-Walls.mod", Complete = true, Materials = []
        });
        world.RunTick();
        Assert.Equal(2, world.Squads.Find(world.Player.Squad)!.Members.Count);

        var door = LockSystem.FirstDoor(world, "gate")!;
        Assert.NotNull(door);
        var spot = world.Fixtures.DoorSpotOf(door);
        Assert.NotNull(spot);
        world.Commands.Enqueue(new GateRegionsCommand(new GateRegions(spot.Value.Centre.X)) { Tick = world.Tick });

        door.Motion = DoorMotion.Closed;
        door.OpenAmount = 0;
        door.Lock!.Locked = true;
        Assert.True(door.Lock.EffectivelyLocked);
        world.Fixtures.Touch(door);

        return door;
    }

    /// <summary>
    /// The stand point must replace pursuit. The defenders stay behind the locked gate until the attackers break it.
    /// </summary>
    static void VerifyBreach(SimWorld world, CampaignInstance raid, Fixture door, NavSystem nav)
    {
        Assert.True(nav.Doors.IsClosed(door.Building));
        for (int i = 0; i < 240 && !door.DoorBroken; i++)
        {
            Assert.False(raid.FoughtPlayer);
            world.RunTicks(30);
        }

        Assert.True(door.DoorBroken);
        Assert.True(door.DoorProgress <= 0);
        Assert.False(door.Lock!.Locked);
        Assert.False(nav.Doors.IsClosed(door.Building));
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
