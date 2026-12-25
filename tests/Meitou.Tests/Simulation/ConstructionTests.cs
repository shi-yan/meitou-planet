using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Simulation.Saving;
using Meitou.Simulation.Replication;
using Meitou.Tests.Replication;
using Meitou.Tests.World;
using static Meitou.Tests.Bodies.BodyFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Player construction (docs/simulation.md "Buildings", docs/game/buildings-production.md "Construction"): sites, builders, materials, dismantling.
/// </summary>
public class ConstructionTests
{
    internal const string Plank = "70-t", Iron = "71-t", Hut = "80-t", Shed = "81-t", Outpost = "82-t", Research = "90-t";
    const string WallRecord = "83-t", ShortRecord = "84-t", GateRecord = "85-t", ConnectorRecord = "86-t";
    const string GateMk1 = "87-t", GateMk2 = "88-t", StoreMk1 = "91-t", StoreMk2 = "92-t", Crate = "94-t", CrateFunction = "95-t";
    /// <summary>
    /// Engineering 41.17647: lerp(0.3, 2, e/100) is 1, the factor the build window's estimate leaves out.
    /// </summary>
    const float Unit = 100 * 0.7f / 1.7f;

    /// <summary>
    /// The base game's build speed (6) and refund fraction (0.6), which the shared constants fixture lacks.
    /// </summary>
    internal static readonly GameConstants Constants = BaseGame with { BuildSpeed = 6, MinDismantleMaterialsFraction = 0.6f };

    internal static readonly Vector3 HutAt = new(1060, 300, 2000), ShedAt = new(1100, 300, 2040);

    static FcsRecord Rec(string id, FcsRecordType type, string name) => new() { StringId = id, Flags = 0x10, Name = name, RecordType = type };

    /// <summary>
    /// Two items, a hut (3 planks, 2 iron, build speed mult 2), a shed (4 Building Materials) and a camp hut that creates a player town (2 Building
    /// Materials), unlocked by one research.
    /// </summary>
    internal static GameDatabase Database()
    {
        FcsRecord Item(string id, string name)
        {
            var r = Rec(id, FcsRecordType.Item, name);
            r.Floats["weight kg"] = 1;
            return r;
        }
        var hut = Rec(Hut, FcsRecordType.Building, "Test Hut");
        hut.References["construction"] = [new FcsReference(Plank, 3, 0, 0), new FcsReference(Iron, 2, 0, 0)];
        hut.Floats["build speed mult"] = 2;
        var shed = Rec(Shed, FcsRecordType.Building, "Test Shed");
        shed.Ints["build materials"] = 4;
        var research = Rec(Research, FcsRecordType.Research, "Test Research");
        var outpost = Rec(Outpost, FcsRecordType.Building, "Test Camp Hut");
        outpost.Ints["build materials"] = 2;
        outpost.Bools["creates player town"] = true;
        outpost.References["interior"] = [new FcsReference("93-t", 0, 0, 0)];   // a house: it alone sets the outpost's centre
        FcsRecord Wall(string id, string name, int linkType, float length, int materials)
        {
            var r = Rec(id, FcsRecordType.Building, name);
            r.Bools["links together"] = true;
            r.Ints["link type"] = linkType;
            r.Floats["link length"] = length;
            r.Ints["build materials"] = materials;
            return r;
        }
        var wall = Wall(WallRecord, "Test Wall", 0, 100, 2);
        wall.References["wall subsections"] = [new FcsReference(ShortRecord, 0, 0, 0), new FcsReference(ConnectorRecord, 0, 0, 0)];
        var gate = Wall(GateRecord, "Test Gate", 3, 100, 2);
        gate.Bools["is wall gate"] = true;
        gate.References["wall subsections"] = [new FcsReference(ConnectorRecord, 0, 0, 0)];

        // A gate chain whose upgrade costs more than the 50 units an upgrade keeps.
        var mk1 = Wall(GateMk1, "Test Gate Mk1", 3, 100, 55);
        mk1.Bools["is wall gate"] = true;
        mk1.References["upgrades to"] = [new FcsReference(GateMk2, 0, 0, 0)];
        var mk2 = Wall(GateMk2, "Test Gate Mk2", 3, 100, 60);
        mk2.Bools["is wall gate"] = true;

        // A storage chain: its machine's inventory is where an upgrade takes materials from.
        FcsRecord Store(string id, string name, int materials, int size)
        {
            var r = Rec(id, FcsRecordType.Building, name);
            r.Ints["build materials"] = materials;
            r.Bools["has inventory"] = true;
            (r.Ints["storage size width"], r.Ints["storage size height"]) = (size, size);
            return r;
        }
        var store1 = Store(StoreMk1, "Test Store Mk1", 2, 4);
        store1.References["upgrades to"] = [new FcsReference(StoreMk2, 0, 0, 0)];
        var store2 = Store(StoreMk2, "Test Store Mk2", 10, 6);

        // A resource storage keeping Building Materials and planks (two items: its storage size, not one item's footprint), which a "Hauling to"
        // job on it takes from a carrier.
        var crate = Store(Crate, "Test Materials Crate", 2, 4);
        crate.References["functionality"] = [new FcsReference(CrateFunction, 0, 0, 0)];
        var kept = new FcsReference(BuildingBuildData.BuildingMaterialsItem, 0, 0, 0);
        crate.References["limit inventory"] = [kept, new FcsReference(Plank, 0, 0, 0)];
        var crateFunction = Rec(CrateFunction, FcsRecordType.BuildingFunctionality, "Test Resource Storage");
        crateFunction.Ints["function"] = MachineData.ResourceStorageFunction;
        research.References["enable buildings"] = [new FcsReference(Hut, 0, 0, 0), new FcsReference(Shed, 0, 0, 0),
                new FcsReference(Outpost, 0, 0, 0),
            new FcsReference(WallRecord, 0, 0, 0), new FcsReference(GateRecord, 0, 0, 0), new FcsReference(GateMk1, 0, 0, 0),
                    new FcsReference(GateMk2, 0, 0, 0),
            new FcsReference(StoreMk1, 0, 0, 0), new FcsReference(StoreMk2, 0, 0, 0)];
        var file = new FcsFile();
        file.Records.AddRange([Item(Plank, "Plank"), Item(Iron, "Iron"), Item(BuildingBuildData.BuildingMaterialsItem, "Building Materials"), hut,
                shed, outpost, research,
            wall, gate, mk1, mk2, store1, store2, crate, crateFunction, Wall(ShortRecord, "Test Wall Short", 4, 50, 1),
                    Wall(ConnectorRecord, "Test Wall Connector", 1, 20, 1)]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }

    sealed class Rig : IDisposable
    {
        public const int PlayerFaction = 2;
        public SimWorld World { get; }
        public GameDatabase Db { get; }
        public ItemFactory Items { get; }
        public List<CharacterId> Ids { get; } = [];

        public Rig(int threads = 1, bool snapshots = false, ulong seed = 6, bool production = false,
            PopulationData? population = null, PlanetTerrain? terrain = null)
        {
            var db = Db = Database();
            Items = new ItemFactory(db, Constants);
            var walk = new OpenGroundWalkability(SyntheticTown.Ground);
            var construction = new ConstructionSystem(db, Constants, BodyOptions.Default, Items, [], "", new ConstructionSettings());
            var systems = new List<ITickSystem> { new PlayerSystem(), new MovementSystem(new PathService(walk, true)) { SurfaceOrders = terrain is not null }, construction };
            if (production)
            {
                systems.Add(new ProductionSystem(db, Constants, BodyOptions.Default, Items, null)
                {
                    Construction = construction,
                });
            }
            if (population is not null) systems.Add(new PopulationSystem(population));
            World = new SimWorld(new WorldSettings { Seed = seed, Threads = threads, PublishSnapshots = snapshots, MinPartitionSize = 1 }, walk,
                    systems, null, terrain);
            World.Player.Faction = PlayerFaction;
            World.Research.Set(db, [Research]);
        }

        /// <summary>
        /// A player character at a spot with an engineering level and what it carries.
        /// </summary>
        public CharacterId Add(float x, float z, float engineering, params (string Item, int Count)[] carried)
        {
            var inventory = new Inventory();
            foreach (var (item, count) in carried) inventory.Add(Items.Create(item, count)!);
            var stats = new CharacterStats();
            stats[StatsEnumerated.Engineering] = engineering;
            var cold = new CharacterCold { Name = "builder" + Ids.Count, Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50),
                    Inventory = inventory, IsPlayer = true, Faction = PlayerFaction };
            var id = World.Characters.Spawn(new CharacterHot { Position = new Vector3(x, 300, z), MaxSpeed = 40, WalkSpeed = 15,
                    Task = (byte)CharacterTask.Idle }, cold, 0);
            Ids.Add(id);
            return id;
        }

        public CharacterCold Cold(CharacterId id) => World.Characters.Cold(id.Slot)!;
        public void Say(SimCommand c) => World.Commands.Enqueue(c);
        public int Carried(CharacterId id, string item) => Cold(id).Inventory!.All().Where(i => i.Record == item).Sum(i => i.Quantity);
        public void Dispose() => World.Dispose();
    }

    /// <summary>
    /// Identical local plots must remain separate for town founding, work orders, snapshot selection, wire transmission and saving.
    /// </summary>
    [Fact]
    public void Outposts_on_overlapping_charts_stay_independent()
    {
        using var rig = new Rig(snapshots: true, production: true, terrain: new PlanetTerrain(_ => null));
        var world = rig.World;
        var worker = rig.Add(HutAt.X, HutAt.Z, Unit);
        var plan = new PlannedBuilding(Outpost, HutAt, Quaternion.Identity);
        rig.Say(new PlaceBuildings([plan]) { Tick = 0 });
        rig.Say(new PlaceBuildings([plan with { Face = PlanetFace.PositiveX }]) { Tick = 1 });
        world.RunTicks(4);

        var home = Assert.Single(world.Snapshot.OnChart(PlanetFace.PositiveY).Buildings);
        var mars = Assert.Single(world.Snapshot.OnChart(PlanetFace.PositiveX).Buildings);
        Assert.NotEqual(home.Id, mars.Id);
        Assert.Equal(2, world.Buildings.Towns.Count);
        Assert.NotEqual(world.Buildings.Find(home.Id)!.Town, world.Buildings.Find(mars.Id)!.Town);
        Assert.True(world.Buildings.OnWorkerFace(world, worker.Slot, home.Id));
        Assert.False(world.Buildings.OnWorkerFace(world, worker.Slot, mars.Id));

        var decoder = new StreamDecoder();
        var send = ReplicationSend.Encode(world, null);
        decoder.Global(send.GlobalKeyframe());
        int key = ZoneKeys.BuildingStream(ZoneKeys.SurfaceKey(new SurfacePosition(mars.Face, mars.Position.X, mars.Position.Z).Zone));
        decoder.Zone(key, send.ZoneKeyframe(key), true);
        var member = SpatialMembers.All.Single(m => m.Member.Name == nameof(WorldSnapshot.Buildings));
        var sites = decoder.Items[key].Held[member.Ordinal]!.Cast<BuildingSnapshot>();
        Assert.Contains(sites, s => s.Id == mars.Id && s.Face == PlanetFace.PositiveX);

        var state = Rec("test", FcsRecordType.GamestateBuilding, "test");
        BuildingSave.WriteSiteKeys(state, world.Buildings.Find(mars.Id)!, "player", Hand.Null, Hand.Null, world);
        var restored = BuildingSave.SiteFrom(mars.Id, rig.Db.Find(Outpost)!, mars.Position, mars.Rotation, state, Rig.PlayerFaction, default);
        Assert.Equal(mars.Face, restored.Face);
        Assert.Equal(0f, SiteReach.Floors(world, restored).GroundHeight(HutAt.X, HutAt.Z));
        Assert.Equal(300f, SiteReach.Floors(world, world.Buildings.Find(home.Id)!).GroundHeight(HutAt.X, HutAt.Z));
    }

    /// <summary>
    /// The optional Wanderer start uses real site records. Each saved building keeps its identity and its surface, including both wind turbines.
    /// </summary>
    [Fact, Slow]
    public void Mars_outpost_round_trips_as_one_player_town()
    {
        var db = InstallData.BaseGame;
        Assert.SkipWhen(db is null, "Kenshi install not found.");
        using var files = new MarsLandscapeTests();
        using var map = TerrainHeightmap.Open(new MemoryStream(TerrainTests.Tiff(3, 3, (_, _) => WorldLayout.HeightToRaw(300))));
        var terrain = new PlanetTerrain(map);
        var items = new ItemFactory(db!, Constants);
        var construction = new ConstructionSystem(db!, Constants, BodyOptions.Default, items, [], "", new ConstructionSettings());
        using var world = new SimWorld(new WorldSettings(), new OpenGroundWalkability(SyntheticTown.Ground), [construction], null, terrain);
        world.Player.Faction = Rig.PlayerFaction;
        var land = new MarsLandscape("", files.TestClimate(155), db!);
        world.Planet!.Landscapes = new Dictionary<PlanetFace, MarsLandscape> { [land.Face] = land };
        var lead = world.Characters.Spawn(new CharacterHot(), new CharacterCold { IsPlayer = true, Faction = Rig.PlayerFaction }, 0);

        MarsOutpost.Found(world, [lead]);

        Assert.Equal(land.Face, world.Characters.Previous[lead.Slot].Surface.Face);
        var town = Assert.Single(world.Buildings.Towns);
        Assert.Equal(16, world.Buildings.Count);
        var wallLinks = Meitou.Game.Building.WallLine.Links(world.Buildings.All.Select(b => (construction.Data(b.Record)!, b.Position, b.Rotation)));
        Assert.Equal(3, wallLinks.Count);
        Assert.Equal(1, wallLinks[1].JoinsAtStart);
        Assert.Equal(1, wallLinks[1].JoinsAtEnd);
        var restored = new HashSet<string>();
        foreach (var site in world.Buildings.All)
        {
            Assert.Equal(town.Number, site.Town);
            var state = Rec("test", FcsRecordType.GamestateBuilding, "test");
            BuildingSave.WriteSiteKeys(state, site, "player", Hand.Null, Hand.Null, world);
            var links = new BuildingSave.SiteLinks(null, null, town.Number, null, false);
            var copy = BuildingSave.SiteFrom(site.Id, db!.Find(site.Record)!, site.Position, site.Rotation, state, site.Owner, links, terrain: terrain);
            Assert.True(restored.Add(copy.Id));
            Assert.True(copy.Complete);
            Assert.Equal(land.Face, copy.Face);
            Assert.Equal(site.Position, copy.Position);
        }
    }

    /// <summary>
    /// Replacing a continent changes the terrain datum without moving the actor to another chart or erasing its orders.
    /// </summary>
    [Fact]
    public void Replaced_relief_regrounds_actors_and_offsets_foundations()
    {
        using var low = TerrainHeightmap.Open(new MemoryStream(TerrainTests.Tiff(3, 3, (_, _) => 10000)));
        using var high = TerrainHeightmap.Open(new MemoryStream(TerrainTests.Tiff(3, 3, (_, _) => 30000)));
        using var first = new Rig(terrain: new PlanetTerrain(_ => low));
        using var second = new Rig(terrain: new PlanetTerrain(_ => high));
        var terrain = second.World.Planet!.Terrain;
        var point = new SurfacePosition(PlanetFace.PositiveX, 0, 0);
        double ground = first.World.Planet!.Terrain.Ground(point);
        var at = point with { Height = ground + 10 };
        var state = Rec("test", FcsRecordType.GamestateCharacter, "test");
        PlanetSave.WriteActor(first.World, state, at, point);

        var restored = PlanetSave.ReadActor(second.World, state, Vector3.Zero)!.Value;
        Assert.NotEqual(at.Height, restored.At.Height);
        Assert.Equal(point with { Height = terrain.TravelHeight(point) }, restored.At);
        Assert.Equal(point, restored.Goal);
        Assert.Equal(terrain.Ground(point) + 10, PlanetSave.Rebase(terrain, state, at, false), 2);
    }

    internal static string SiteId(int n, Vector3 at) => BuildingRegistry.IdOf(n, WorldLayout.ZoneOf(at.X, at.Z));

    // ------------------------------------------------------------------ determinism (the golden hash)

    /// <summary>
    /// A hut and a shed are placed; one builder carries the hut's materials, another the shed's. The first finishes the hut, the shed is paused for a
    /// while, and the hut is taken apart (its refund falls on the ground). Hashes at eight checkpoints.
    /// </summary>
    internal static List<ulong> Scripted(int threads)
    {
        using var rig = new Rig(threads, seed: 9);
        var a = rig.Add(1000, 2000, 60, (Plank, 3), (Iron, 2));
        var b = rig.Add(1010, 2000, 20, (BuildingBuildData.BuildingMaterialsItem, 4));
        string hut = SiteId(1, HutAt), shed = SiteId(2, ShedAt);
        rig.Say(new PlaceBuildings([new PlannedBuilding(Hut, HutAt, Quaternion.Identity),
                new PlannedBuilding(Shed, ShedAt, Quaternion.Identity)]) { Tick = 2 });
        rig.Say(new BuildOrder([a], hut) { Tick = 5 });
        rig.Say(new BuildOrder([b], shed) { Tick = 5 });
        rig.Say(new PauseSite(shed, true) { Tick = 1200 });
        rig.Say(new PauseSite(shed, false) { Tick = 1600 });
        rig.Say(new DismantleOrder([a], hut) { Tick = 2300 });
        var hashes = new List<ulong>();
        foreach (int target in new[] { 1, 5, 60, 600, 1500, 2000, 2400, 3200 })
        {
            rig.World.RunTicks(target - (int)rig.World.Tick);
            hashes.Add(rig.World.StateHash());
        }
        return hashes;
    }

    /// <summary>
    /// The units of <paramref name="record"/> in a storage's grid.
    /// </summary>
    static int Stored(Rig rig, string storage, string record) =>
        rig.World.Machines.Find(storage)!.Storage!.Items.Where(i => i.Record == record).Sum(i => i.Quantity);
}
