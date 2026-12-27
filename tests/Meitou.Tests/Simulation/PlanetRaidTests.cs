using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Game.Building;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using BuildingBuildData = Meitou.Data.Gameplay.Construction.BuildingBuildData;
using Passage = Meitou.Simulation.Planet.PlanetNavigation.Passage;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Run the base game's campaign packages on flat ground and the installed heightmap with real actors and fixtures.
/// </summary>
[Slow]
public class PlanetRaidTests
{
    /// <summary>
    /// Installed town whose faction rolls the territorial assault.
    /// </summary>
    const string SandNinjas = "96159-Dialogue.mod";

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
        return CreateSession(map, observer, [source], server, new OpenGroundWalkability(SyntheticTown.Ground), 5);
    }

    /// <summary>
    /// Build a fresh population for each side of a save round trip.
    /// </summary>
    static SimWorld CreateSession(TerrainHeightmap map, Observer observer, IReadOnlyList<TownPlacement> towns, bool server, IWalkability walk,
        ulong seed, SaveGame? save = null)
    {
        var db = InstallData.BaseGame!;
        var data = SiegePopulation(map, towns);
        var built = StandardSystems.Build(data, walk, new StandardSystemOptions
        {
            Planetary = true,
            Population = new PopulationSettings { CheckEveryTicks = 10 }
        });
        var settings = new WorldSettings { Seed = seed, Threads = 2, Server = server ? new ServerScaling() : null };
        var world = new SimWorld(settings, walk, [.. built.Systems, observer], null, new PlanetTerrain(map));

        if (save is not null)
        {
            SaveLoader.Load(world, save, data, new SaveLoadOptions { Placements = towns, Levels = InstallData.Levels! });
            return world;
        }

        var population = built.Population!;
        var start = db.OfType(FcsRecordType.NewGameStartoff).First(t => t.Name is "The Wanderer" or "Wanderer");
        population.StartPlayer(world, NewGameStart.From(start));
        world.Player.InCreation = false;

        return world;
    }

    /// <summary>
    /// The isolated tests need one campaign source. The populated ridge also streams town residents and biome squads.
    /// </summary>
    static PopulationData SiegePopulation(TerrainHeightmap map, IReadOnlyList<TownPlacement> towns)
    {
        var db = InstallData.BaseGame!;
        var install = InstallData.Install!;
        var appearances = new GeneratedAppearances(db, install.Root);
        if (towns.Count == 1) return PopulationData.Create(db, towns, appearances);

        var levels = InstallData.Levels!;
        var buildings = TownBuildings.Build(db, levels, WorldBoot.LevelLayouts(db, levels), (x, z) => map.HeightAt((float)x, (float)z));
        var biomes = BiomeMap.Create(db, WeatherAreas.Load(install));
        return PopulationData.Create(db, towns, appearances, biomes: biomes, buildings: buildings, roads: levels.Roads(),
            townZones: levels.TownZones(), level: levels.Level);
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
    public async Task Raid_requires_a_local_defender(string townName, int sourceX, string campaign, PlanetFace face, bool server, bool fortified)
    {
        Assert.SkipWhen(InstallData.Install is null, "Kenshi install not found.");
        using var map = Terrain();
        using var nav = fortified
            ? new NavSystem(InstallData.Install!, InstallData.BaseGame!, new(), SyntheticTown.Ground, null, null,
                new NavRuntimeBuildings { Chart = (new PlanetTerrain(map), PlanetFace.PositiveY) })
            : null;
        var observer = new Observer();
        using var world = Session(map, observer, townName, sourceX, server);
        var population = world.SystemOf<PopulationSystem>()!;
        var data = population.Data;
        var party = world.Squads.Find(world.Player.Squad)!;
        var player = party.Members[0];
        var town = Outpost(world, party.Faction, player, face);

        var gate = nav is null ? null : await Fortify(world, town, party.Faction, player, nav);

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
    /// Enclose the wind generator with a west gate, two flanks and a solid east wall.
    /// </summary>
    static void Enclose(SimWorld world, CampaignTown town, int faction, Vector3 centre, float depthUnits, float widthUnits, bool faceWest,
        TerrainHeightmap? map = null)
    {
        var parts = BuildingBuildData.LoadAll(InstallData.BaseGame!).ToDictionary(b => b.Id);
        var gate = parts["3007-Walls.mod"];
        var wall = parts["3005-Walls.mod"];
        float length = wall.LinkLength;
        var start = centre - Vector3.UnitZ * (gate.LinkLength / 2);
        var at = start;
        Place(gate, Vector3.UnitZ);

        int depth = (int)MathF.Ceiling(depthUnits / length);
        int width = (int)MathF.Ceiling(widthUnits / length);
        for (int i = 0; i < depth; i++) Place(wall, Vector3.UnitZ);
        for (int i = 0; i < width; i++) Place(wall, Vector3.UnitX);
        while (at.Z - start.Z > 2 * length) Place(wall, -Vector3.UnitZ);

        // Close the remaining span with two equal pieces meeting at their common tip.
        float half = (at.Z - start.Z) / 2;
        float reach = MathF.Sqrt(length * length - half * half);
        Place(wall, new(reach, 0, -half));
        Place(wall, new(-reach, 0, -half));
        for (int i = 0; i < depth; i++) Place(wall, -Vector3.UnitZ);
        for (int i = 0; i < width; i++) Place(wall, -Vector3.UnitX);
        for (int i = 0; i < depth; i++) Place(wall, Vector3.UnitZ);
        Assert.InRange(Vector3.Distance(at, start), 0, 0.1f);

        void Place(BuildingBuildData part, Vector3 direction)
        {
            var end = at + Vector3.Normalize(direction) * part.LinkLength;
            var piece = part == gate && faceWest ? WallLine.Facing(part, end, at) : WallLine.Facing(part, at, end);
            if (map is not null)
            {
                // Embed the level gate sill and pitch each wall along the slope, with its footing below the ground.
                if (part == gate) piece = piece with { Position = piece.Position - Vector3.UnitY * 2 };
                else piece = WallLine.Facing(part, Foot(at), Foot(end));
            }

            world.Buildings.Add(new BuildSite
            {
                Id = world.Buildings.NewId(WorldLayout.ZoneOf(piece.Position.X, piece.Position.Z)),
                Town = town.PlayerTown, Owner = faction, Position = piece.Position, Rotation = piece.Rotation,
                Record = part.Id, Complete = true, Materials = []
            });
            at = end;
        }

        Vector3 Foot(Vector3 point) => point with { Y = map!.HeightAt(point.X, point.Z) - 5 };
    }

    /// <summary>
    /// Build both zones on the march from Spring and publish the same gate regions as the host streamer.
    /// </summary>
    static async Task<Fixture> Fortify(SimWorld world, CampaignTown town, int faction, CharacterId player, NavSystem nav)
    {
        Reinforce(world, player, new(5560, 2000));
        Enclose(world, town, faction, new(5000, 300, 2000), 400, 1300, faceWest: false);
        var door = await StreamSiege(world, nav, new(1000, 300, 2000), new(5500, 300, 2000));
        Assert.Equal(0, world.SystemOf<LockSystem>()!.Regions!.CodeAt(new(4400, 300, 2000)));
        LockGate(world, door);
        return door;
    }

    /// <summary>
    /// The stand point must replace pursuit. The defenders stay behind the locked gate until the attackers break it.
    /// </summary>
    static void VerifyBreach(SimWorld world, CampaignInstance raid, Fixture door, NavSystem nav)
    {
        var spot = world.Fixtures.DoorSpotOf(door)!.Value;
        var a = spot.Centre - spot.Normal * 8;
        var b = spot.Centre + spot.Normal * 8;
        var start = new SurfacePosition(PlanetFace.PositiveY, a.X, a.Z, spot.Foot);
        var end = start with { X = b.X, Z = b.Z };
        Assert.Equal(Passage.Blocked, world.Planet!.Navigation.Sweep(start, end, 4));
        Assert.True(nav.Doors.IsClosed(door.Building));
        var regions = world.SystemOf<LockSystem>()!.Regions!;
        int courtyard = regions.CodeAt(new(5500, 300, 2000));
        var lead = world.Platoons.Find(raid.Leader)!;
        bool Inside(CharacterId id) => regions.CodeAt(world.Characters.Previous[id.Slot].Position) == courtyard;

        for (int i = 0; i < 240 && !door.DoorBroken; i++)
        {
            Assert.False(raid.FoughtPlayer);
            if (world.Squads.Find(lead.SquadId) is { } attackers) Assert.DoesNotContain(attackers.Members, Inside);
            world.RunTicks(30);
        }

        Assert.True(door.DoorBroken);
        Assert.True(door.DoorProgress <= 0);
        Assert.False(door.Lock!.Locked);
        Assert.Equal(Passage.Clear, world.Planet.Navigation.Sweep(start, end, 4));
        Assert.False(nav.Doors.IsClosed(door.Building));

        var squad = world.Squads.Find(lead.SquadId);
        Assert.NotNull(squad);
        for (int i = 0; i < 120 && !squad.Members.Exists(Inside); i++) world.RunTicks(15);
        Assert.Contains(squad.Members, Inside);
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
    static CampaignTown Outpost(SimWorld world, int faction, CharacterId player, PlanetFace face) =>
        Outpost(world, faction, player, face, new(6000, 300, 2000), new(5500, 300, 2000));

    /// <summary>
    /// Place a wind generator at the town centre and its owner inside the planned walls.
    /// </summary>
    static CampaignTown Outpost(SimWorld world, int faction, CharacterId player, PlanetFace face, Vector3 centre, Vector3 defender)
    {
        var home = world.Buildings.AddTown(centre, faction);
        world.Buildings.Add(new BuildSite
        {
            Id = world.Buildings.NewId(WorldLayout.ZoneOf(centre.X, centre.Z)), Town = home.Number, Owner = faction, Position = home.Position,
            Record = "42188-rebirth.mod", Complete = true, Materials = []
        });
        PlanetGameplayTests.Place(world, player, new(face, defender.X, defender.Z, defender.Y));

        return CampaignTown.OfPlayer(home.Number);
    }

    /// <summary>
    /// Add a second defender before the first tick.
    /// </summary>
    static void Reinforce(SimWorld world, CharacterId player, Vector2 at)
    {
        var record = world.Characters.Cold(player.Slot)!.RecordId;
        world.Commands.Enqueue(new DebugSpawn(record, at, "player") { Tick = world.Tick });
    }

    /// <summary>
    /// Seed the navigation worker from the simulation's actual player sites.
    /// </summary>
    static async Task BuildMesh(SimWorld world, NavSystem nav)
    {
        world.Planet!.Navigation.AttachKenshi(nav, hostStreams: true);
        var cache = new Dictionary<string, BuildingBuildData?>();
        var placements = world.Buildings.All
            .Select(site => Assert.IsType<BuildingPlacement>(SaveNavSeed.PlayerPlacement(InstallData.BaseGame!, site, cache)));
        await nav.AddRuntimeBuildings(placements.ToArray());
    }

    /// <summary>
    /// Publish the initial locked leaf to collision and navigation.
    /// </summary>
    static void LockGate(SimWorld world, Fixture door)
    {
        door.Motion = DoorMotion.Closed;
        door.OpenAmount = 0;
        door.Lock!.Locked = true;
        Assert.True(door.Lock.EffectivelyLocked);
        world.Fixtures.Touch(door);
    }

    /// <summary>
    /// Roll the Sand Ninjas' territorial campaign, then resume it from disk after the first gate damage.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Natural_siege_resumes_after_reload(bool levelPlot) => NaturalSiege(levelPlot, populated: false);

    /// <summary>
    /// Seed 42 puts several melee fighters outside the wall and two on the same approach to a defender.
    /// The assault must win through combat after the breach, without expiring at the four-hour limit.
    /// </summary>
    [Fact]
    public Task Populated_ridge_siege_finishes_after_the_breach() => NaturalSiege(levelPlot: false, populated: true);

    /// <summary>
    /// Run the same siege before and after a fresh navigation mesh and disk reload.
    /// </summary>
    static async Task NaturalSiege(bool levelPlot, bool populated)
    {
        Assert.SkipWhen(InstallData.Install is null, "Kenshi install not found.");
        int x = levelPlot ? 16300 : 19720;
        const int z = -58462;
        var edits = new TerrainEditLayer();
        using var map = TerrainHeightmap.Open(TerrainHeightmap.PathOf(InstallData.Install!), edits);
        if (levelPlot) LevelPlot(map, edits, x, z);

        float Ground(float x, float z) => map.HeightAt(x, z);
        var levels = InstallData.Levels!;
        var source = levels.Towns().Single(t => t.TownId == SandNinjas);
        using var nav = new NavSystem(InstallData.Install!, InstallData.BaseGame!, InstallData.Levels!, Ground);
        IReadOnlyList<TownPlacement> towns = populated ? levels.Towns().ToList() : [source];
        ulong seed = populated ? 42UL : 55UL;
        using var world = CreateSession(map, new Observer(), towns, false, new NavAdapter(nav.Walkability), seed);
        world.Planet!.Terrain.SetPatches(PlanetFace.PositiveY, edits.Current);
        var population = world.SystemOf<PopulationSystem>()!;
        var party = world.Squads.Find(world.Player.Squad)!;
        Vector3 At(int offset) => new(x + offset, Ground(x + offset, z), z);
        var defender = At(levelPlot ? 100 : 80);
        var town = Outpost(world, party.Faction, party.Members[0], PlanetFace.PositiveY, At(315), defender);
        Reinforce(world, party.Members[0], new(x + 120, z));
        Enclose(world, town, party.Faction, At(0), 90, 400, faceWest: true, levelPlot ? null : map);
        Vector3[] visitors = populated ? VisitorTowns(population.Data) : [];
        var door = await StreamSiege(world, nav, source.Position, defender, visitors);
        LockGate(world, door);

        var raid = WaitForRaid(world, population, town);
        foreach (var at in visitors) Reinforce(world, party.Members[0], new(at.X, at.Z));

        for (int i = 0; i < 1800 && door.DoorProgress >= 1; i++) world.RunTicks(10);
        Assert.InRange(door.DoorProgress, float.Epsilon, MathF.BitDecrement(1));
        Assert.Equal(1, raid.Phase);
        Assert.True(raid.AnnouncedAt >= 0);
        Assert.True(nav.Doors.IsClosed(door.Building));

        // FoughtPlayer includes a lead squad in combat within 300 units. On the ridge they can be that close while bashing the gate.
        if (levelPlot) Assert.False(raid.FoughtPlayer);
        Assert.Equal(2 + visitors.Length, party.Members.Count);
        Assert.DoesNotContain(party.Members.Take(2), id => world.Characters.Cold(id.Slot)?.Medical?.Incapacitated == true);

        var save = Checkpoint(world, population.Data, towns);
        using var next = new NavSystem(InstallData.Install!, InstallData.BaseGame!, InstallData.Levels!, Ground);
        var observer = new Observer();
        using var loaded = CreateSession(map, observer, towns, false, new NavAdapter(next.Walkability), seed, save);
        var restored = await StreamSiege(loaded, next, source.Position, defender, visitors);
        Assert.Equal(2 + visitors.Length, loaded.Squads.Find(loaded.Player.Squad)!.Members.Count);
        Assert.True(next.Doors.IsClosed(restored.Building));
        Assert.True(restored.Lock!.Locked);
        Assert.Equal(door.DoorProgress, restored.DoorProgress, 4);
        VerifyResume(loaded, raid, restored, observer);
    }

    /// <summary>
    /// Keep three distant towns active throughout the populated assault.
    /// </summary>
    static Vector3[] VisitorTowns(PopulationData data)
    {
        var towns = data.Sites
            .Where(site => site.Record.Name is "Heng" or "Heft" or "Stoat")
            .Select(site => site.Position)
            .ToArray();
        Assert.Equal(3, towns.Length);
        return towns;
    }

    /// <summary>
    /// Level the short approach to isolate the gate from the slope.
    /// </summary>
    static void LevelPlot(TerrainHeightmap map, TerrainEditLayer edits, int x, int z)
    {
        var (column, row) = WorldLayout.ToSample(x - 160, z - 438);
        var raw = WorldLayout.HeightToRaw(map.HeightAt(x - 160, z));
        var plot = new TerrainPatch("outpost", (int)column, (int)row, 50, 50, Enumerable.Repeat(raw, 2500).ToArray());
        edits.Publish(TerrainPatches.Empty.With(plot));
    }

    /// <summary>
    /// Use the installed terrain and level geometry for the approach and the outpost. Publish the regions before the campaign runs.
    /// </summary>
    static async Task<Fixture> StreamSiege(SimWorld world, NavSystem nav, Vector3 source, Vector3 defender, params Vector3[] visitors)
    {
        world.Fixtures.Doors = new NavAdapter(nav.Walkability);
        nav.Runtime.Terrain.Publish(world.Planet!.Terrain.Patches(PlanetFace.PositiveY));
        await BuildMesh(world, nav);
        var centre = WorldLayout.ZoneOf(defender.X, defender.Z);
        var zones = new List<ZoneCoordinate> { WorldLayout.ZoneOf(source.X, source.Z), centre };
        if (visitors.Length > 0)
        {
            for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++) zones.Add(new(centre.X + dx, centre.Y + dz));

            foreach (var at in visitors) zones.Add(WorldLayout.ZoneOf(at.X, at.Z));
        }

        await Task.WhenAll(zones.Distinct().Select(nav.LoadZone))
            .WaitAsync(TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);
        var regions = nav.LabelGates();
        Assert.True(regions.CodeAt(defender) > 0, string.Join(", ", regions.Log));
        world.Commands.Enqueue(new FocusCommand(defender) { Tick = world.Tick });
        world.Commands.Enqueue(new GateRegionsCommand(regions) { Tick = world.Tick });
        world.RunTick();

        if (visitors.Length == 0) Assert.Equal(2, world.Squads.Find(world.Player.Squad)!.Members.Count);
        var gate = Assert.Single(regions.Gates, g => world.Buildings.Find(g.Building)?.Owner == world.Player.Faction);
        var door = LockSystem.FirstDoor(world, gate.Building);
        Assert.NotNull(door);
        return door;
    }

    /// <summary>
    /// Skip the intervals between manager checks. The manager still chooses the campaign, target, home and squads.
    /// </summary>
    static CampaignInstance WaitForRaid(SimWorld world, PopulationSystem population, CampaignTown town)
    {
        var data = population.Data;
        var source = Assert.Single(data.Sites, site => site.Record.Id == SandNinjas);
        int faction = data.FactionOfSite(source.Index);
        var manager = population.WarOf(faction)!;
        for (int i = 0; i < 120 && manager.Actives.Count == 0; i++)
        {
            world.GameHours = manager.UpdateTime + 0.01;
            world.RunTicks(data.Factions.Count);
        }

        var raid = Assert.Single(manager.Actives);
        Assert.Equal("96688-Dialogue.mod", raid.CampaignId);
        Assert.Equal(town, raid.Target);
        return raid;
    }

    /// <summary>
    /// Write the same town handles as the host and retain the simulation time to the save clock's minute.
    /// </summary>
    static SaveGame Checkpoint(SimWorld world, PopulationData data, IReadOnlyList<TownPlacement> towns)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var folder = Path.Combine(root.FullName, QuickSave.Name);
            int minute = (int)(world.GameHours * 60);
            var clock = new SaveClock(minute / 1440, minute / 60 % 24, minute % 60);
            var options = new SaveCaptureOptions { Placements = towns, Levels = InstallData.Levels! };
            SaveCapture.Capture(world, data, clock, options: options).Write(folder);
            return SaveGame.Load(folder);
        }
        finally
        {
            root.Delete(true);
        }
    }

    /// <summary>
    /// The same campaign and platoons finish the breach and engage the defenders without another roll.
    /// </summary>
    static void VerifyResume(SimWorld loaded, CampaignInstance raid, Fixture restored, Observer observer)
    {
        var wars = loaded.SystemOf<PopulationSystem>()!.WarOf(raid.Faction)!;
        var active = Assert.Single(wars.Actives);
        Assert.Equal(raid.Id, active.Id);
        Assert.Equal(raid.Target, active.Target);
        Assert.Equal(raid.Home, active.Home);
        Assert.Equal(raid.Phase, active.Phase);
        Assert.Equal(raid.CampaignId, active.CampaignId);
        Assert.Equal(raid.Platoons.Count, active.Platoons.Count);
        Assert.NotEmpty(active.Platoons);
        var defenders = loaded.Squads.Find(loaded.Player.Squad)!;
        Assert.DoesNotContain(defenders.Members.Take(2), Down);

        for (int i = 0; i < 240 && !restored.DoorBroken; i++) loaded.RunTicks(30);
        Assert.True(restored.DoorBroken);
        Assert.False(restored.Lock!.Locked);

        for (int i = 0; i < 240 && observer.Ends.Count == 0; i++) loaded.RunTicks(30);
        var end = Assert.Single(observer.Ends);
        Assert.Equal(active.Id, end.Instance);
        Assert.Equal(RaidOutcome.WonWithOpenDefences, end.Outcome);
        Assert.Contains(defenders.Members.Take(2), Down);

        bool Down(CharacterId id) => loaded.Characters.Cold(id.Slot)?.Medical?.Incapacitated == true;
    }
}
