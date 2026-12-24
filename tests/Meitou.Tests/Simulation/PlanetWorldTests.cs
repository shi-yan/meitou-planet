using Meitou.Content;
using Meitou.Tests.Replication;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Player;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// One live table, tick and spatial index for all six charts.
/// </summary>
public class PlanetWorldTests
{
    /// <summary>
    /// Positive Y's eastern edge meets positive X's western edge.
    /// </summary>
    const int Half = WorldLayout.HalfWorldSize;

    /// <summary>
    /// A shared clock and character table, with unobstructed water on all six charts.
    /// </summary>
    static SimWorld Make(int threads = 1) =>
        new(new WorldSettings { Threads = threads }, new OpenGroundWalkability((_, _) => 0), null, null, new PlanetTerrain(_ => null));

    /// <summary>
    /// One world unit a tick, with a normal cold record and stable character id.
    /// </summary>
    static CharacterId Spawn(SimWorld world, PlanetFace face, double x, double z = 0) =>
        world.Characters.Spawn(new CharacterHot { Surface = new(face, x, z), MaxSpeed = 30, WalkSpeed = 30 }, new CharacterCold(), world.Tick);

    /// <summary>
    /// Same local point on a distant chart is excluded. Nearby actors across an edge share a search even in the bucketed path.
    /// </summary>
    [Fact]
    public void Neighbours_use_arc_distance_in_one_world()
    {
        using var world = Make();
        var home = Spawn(world, PlanetFace.PositiveY, Half - 1);
        Spawn(world, PlanetFace.PositiveX, Half - 1);
        var near = Spawn(world, PlanetFace.PositiveX, -Half + 1);
        for (int i = 0; i < 40; i++) Spawn(world, PlanetFace.NegativeY, i);

        world.RunTick();
        var slots = new List<int>();
        var point = world.Characters.Previous[home.Slot].Surface;
        world.Grid.QuerySurface(point, 3, ref slots, static (int i, ref List<int> found) => found.Add(i));
        Assert.Equal([home.Slot, near.Slot], slots);
        Assert.Throws<InvalidOperationException>(() => world.Grid.QueryWithin(0, 0, 3, ref slots, static (int _, ref List<int> _) => { }));
    }

    /// <summary>
    /// A wire-delivered order carries the destination face through the native move phase and publication.
    /// </summary>
    [Fact]
    public void Order_crosses_without_replacing_actor_or_world()
    {
        using var world = Make(2);
        var id = Spawn(world, PlanetFace.PositiveY, Half - 2);
        var other = Spawn(world, PlanetFace.PositiveX, Half - 2);
        var cold = world.Characters.Cold(id.Slot)!;
        var identity = world.LastingIds.GetOrGive(id);
        var order = new MoveOrder([id], new(-Half + 3, 0, 0)) { Tick = 0, TargetFace = PlanetFace.PositiveX };
        var wire = new CommandWire();
        using var writer = new WireWriter();
        wire.Encode(writer, order);
        var reader = new WireReader();
        reader.Reset(writer.ToArray());
        Assert.True(wire.TryDecode(reader, 0, out var decoded, out var error), error);
        world.Commands.Enqueue(Assert.IsType<MoveOrder>(decoded));

        for (int i = 0; i < 7; i++) world.RunTick();

        Assert.Equal(7, world.Tick);
        Assert.Equal(2, world.Characters.Spawns);
        Assert.Same(cold, world.Characters.Cold(id.Slot));
        Assert.Equal(identity, cold.LastingId);
        Assert.False(identity.IsNone);
        Assert.Null(cold.SurfaceGoal);
        Assert.Equal(WalkEnd.Finished, cold.WalkEnd);
        Assert.Equal(new SurfacePosition(PlanetFace.PositiveX, -Half + 3, 0), world.Characters.Previous[id.Slot].Surface);
        Assert.Equal(Half - 2, world.Characters.Previous[other.Slot].Position.X);
        Assert.Equal(PlanetFace.PositiveX, world.Snapshot.Characters.Single(c => c.Id == id).Face);
    }

    /// <summary>
    /// A crossing waits for the exact neighbouring zone, then resumes without a repeated order.
    /// </summary>
    [Fact]
    public void Residency_is_face_specific_and_retains_unfinished_orders()
    {
        using var world = Make();
        var id = Spawn(world, PlanetFace.PositiveY, Half - 0.25);
        var from = world.Characters.Previous[id.Slot].Surface;
        var to = new SurfacePosition(PlanetFace.PositiveX, -Half + 2, 0);
        var loaded = new HashSet<PlanetZone> { from.Zone, new(PlanetFace.PositiveY, to.Zone.Local) };
        world.Planet!.LoadedZones = loaded;
        world.Commands.Enqueue(new MoveOrder([id], new((float)to.X, 0, 0)) { Tick = 0, TargetFace = to.Face });
        world.RunTick();
        Assert.Equal(from, world.Characters.Previous[id.Slot].Surface);
        loaded.Add(to.Zone);
        world.RunTick();
        Assert.Equal(to.Face, world.Characters.Previous[id.Slot].Surface.Face);
        world.Commands.Enqueue(new StopCommand([id]) { Tick = world.Tick });
        var stopped = world.Characters.Previous[id.Slot].Surface;
        world.RunTick();
        Assert.Equal(stopped, world.Characters.Previous[id.Slot].Surface);
        Assert.Null(world.Characters.Cold(id.Slot)!.SurfaceGoal);
    }

    /// <summary>
    /// Neither a face nor a step below local float precision can disappear from the simulation hash.
    /// </summary>
    [Fact]
    public void State_hash_distinguishes_charts_and_small_steps()
    {
        using var a = Make();
        using var b = Make();
        using var c = Make();
        Spawn(a, PlanetFace.PositiveY, Half - 1);
        Spawn(b, PlanetFace.PositiveX, Half - 1);
        Spawn(c, PlanetFace.PositiveY, Half - 1.001);
        Assert.NotEqual(a.StateHash(), b.StateHash());
        Assert.NotEqual(a.StateHash(), c.StateHash());
    }

    /// <summary>
    /// Two seated clans at the same map coordinates receive independent keyframes, then enter and leave each other's view by changing chart.
    /// </summary>
    [Fact]
    public void Two_planetary_seats_see_only_their_neighbourhood()
    {
        var (world, _, _, _) = ServerTown.Started(ServerScaling.Default, parts: StandardParts.Population | StandardParts.Player,
            planet: new PlanetTerrain(_ => null));
        using var server = world;
        var first = ServerTown.JoinClan(world);
        ServerTown.Give(world, new SeatJoinCommand("second", "Second", "Test start") { Tick = world.Tick });
        var second = world.Players.Seats[^1];
        world.RunTicks(3);
        var a = new FakeClient(first);
        var b = new FakeClient(second);
        var left = world.Squads.Find(first.Squad)!;
        var right = world.Squads.Find(second.Squad)!;
        Assert.NotEqual(first.Faction.Index, second.Faction.Index);
        Assert.NotEmpty(left.Members);
        Assert.NotEmpty(right.Members);

        ReplicationSend? previous = null;
        foreach (var face in new[] { PlanetFace.PositiveX, PlanetFace.PositiveY, PlanetFace.NegativeX })
        {
            foreach (var id in right.Members)
            {
                ref var hot = ref world.Characters.Next[id.Slot];
                hot.Surface = new(face, 1000, 2000, 300);
                world.Characters.Place(id.Slot, hot.Position, hot.Yaw);
            }

            world.RunTick();
            var send = ReplicationSend.Encode(world, previous);
            previous = send;
            a.Receive(send, [.. send.OwnZones(first.Faction.Index)]);
            b.Receive(send, [.. send.OwnZones(second.Faction.Index)]);
            var local = a.Replica.Current!.Characters;
            var remote = b.Replica.Current!.Characters;

            Assert.Contains(local, c => c.Id == left.Leader);
            Assert.Contains(remote, c => c.Id == right.Leader && c.Face == face);
            Assert.Equal(face == PlanetFace.PositiveY, local.Any(c => c.Id == right.Leader));
            Assert.Equal(face == PlanetFace.PositiveY, remote.Any(c => c.Id == left.Leader));
        }
    }

    /// <summary>
    /// Six characters at identical local coordinates go to separate zone payloads, including after decoding.
    /// </summary>
    [Fact]
    public void Replica_keeps_same_coordinate_characters_in_six_streams()
    {
        using var world = Make();
        var ids = Enum.GetValues<PlanetFace>().ToDictionary(face => face, face => Spawn(world, face, 0));
        world.RunTick();

        var send = ReplicationSend.Encode(world, null);
        var decoder = new StreamDecoder();
        decoder.Global(send.GlobalKeyframe());
        foreach (int key in send.Zones) decoder.Zone(key, send.ZoneKeyframe(key), true);

        Assert.Equal(6, decoder.Zones.Count);
        foreach (var (face, id) in ids)
        {
            int key = ZoneKeys.SurfaceKey(new SurfacePosition(face, 0, 0).Zone);
            var actor = Assert.Single(decoder.Zones[key]).Value;
            Assert.Equal(id, actor.Id);
            Assert.Equal(face, actor.Face);
        }
    }

    /// <summary>
    /// Every streaming neighbourhood is reciprocal even across an axis reversal or a three-way vertex.
    /// </summary>
    [Fact]
    public void All_zone_stream_addresses_are_unique_and_reciprocal()
    {
        var rings = new Dictionary<int, HashSet<int>>();
        foreach (var face in Enum.GetValues<PlanetFace>())
        for (int x = 0; x < WorldLayout.ZoneCount; x++)
        for (int z = 0; z < WorldLayout.ZoneCount; z++)
        {
            var zone = new PlanetZone(face, new(x, z));
            int key = ZoneKeys.SurfaceKey(zone);
            Assert.Equal(zone, ZoneKeys.SurfaceZone(key));
            var ring = ZoneKeys.AroundSurface(key).ToHashSet();
            rings.Add(key, ring);
            const int last = WorldLayout.ZoneCount - 1;
            Assert.Equal(x is 0 or last && z is 0 or last ? 8 : 9, ring.Count);
        }

        foreach (var (key, ring) in rings)
        foreach (int neighbour in ring)
            Assert.Contains(key, rings[neighbour]);
    }

    /// <summary>
    /// The installed Kenshi terrain and a user-supplied Mars TIFF feed the same tick, with open water on the other four faces.
    /// </summary>
    [Fact]
    [Slow]
    public void Both_continents_and_ocean_move_in_one_tick()
    {
        var install = GameInstall.Locate();
        Assert.SkipWhen(install is null, "No Kenshi install configured.");
        string? path = Environment.GetEnvironmentVariable("MEITOU_MARS");
        Assert.SkipWhen(!File.Exists(path), "Set MEITOU_MARS to the second heightmap.");

        using var kenshi = TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(install!));
        using var mars = TerrainHeightmap.OpenUnrepaired(path!);
        var terrain = new PlanetTerrain(kenshi, mars);
        using var world = new SimWorld(new WorldSettings(), new OpenGroundWalkability((_, _) => 0), null, null, terrain);
        var faces = Enum.GetValues<PlanetFace>();
        foreach (var face in faces)
        {
            var id = Spawn(world, face, -79884, 57024);
            world.Commands.Enqueue(new MoveOrder([id], new(-79883, 0, 57024)) { Tick = 0, TargetFace = face });
        }

        world.RunTick();
        Assert.Equal(2, terrain.TileReads);
        foreach (var c in world.Snapshot.Characters)
        {
            var map = c.Face == PlanetFace.PositiveX ? mars : c.Face == PlanetFace.PositiveY ? kenshi : null;
            double ground = map?.HeightAt(c.Position.X, c.Position.Z) ?? 0;
            Assert.Equal(Math.Max(WorldWater.Height, ground), c.Position.Y, 2);
            Assert.True(c.Position.X > -79884);
        }
    }
}
