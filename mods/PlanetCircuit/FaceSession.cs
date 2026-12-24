using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ground;

namespace PlanetCircuit;

/// <summary>
/// The native host owns movement, physics, navigation, saves and replication for this face.
/// Only Mars needs procedural climate layers. Elevation always comes from the face's own fullmap.
/// </summary>
internal sealed class FaceSession(FaceGrid grid, SystemBuildContext context) : IWorldReady, IStateHashed
{
    /// <summary>
    /// World identity is immutable for the lifetime of the native process.
    /// </summary>
    internal static readonly FaceGrid? Active = Environment.GetEnvironmentVariable("MEITOU_FACE") is { } face
        ? new FaceGrid(Enum.Parse<PlanetFace>(face))
        : null;

    /// <summary>
    /// The climate generator's forest edge, in native chart coordinates.
    /// </summary>
    internal static Vector2 Start
    {
        get
        {
            if (Active?.Face != PlanetFace.PositiveX) return Vector2.Zero;

            var point = Hybrid.Landing(Environment.GetEnvironmentVariable("MEITOU_SITE")!.Split(';')[0]);
            return new Vector2((float)point.X - 108, (float)point.Z);
        }
    }

    /// <summary>
    /// Delay the introductory patrol until the landing is navigable.
    /// </summary>
    bool _patrol;

    /// <summary>
    /// Hash the face as well as any pending spawn.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        hasher.Add((int)grid.Face);
        hasher.Add(_patrol);
    }

    /// <summary>
    /// Initialize around the start before walking begins. Saved layers are already in the host's map list.
    /// </summary>
    public void Ready(World world, bool fromSave)
    {
        Console.WriteLine($"Planet world {grid.Face}, {WorldLayout.ZoneCount}x{WorldLayout.ZoneCount} native zones");
        if (grid.Face != PlanetFace.PositiveX || fromSave || world.Start.Kind != WorldStartKind.NewGame) return;

        var start = grid.Zone(new Vector3(Start.X, 0, Start.Y));
        using var map = Continents.OpenMars()!;
        foreach (var zone in Ring(start)) Paint(world, map, zone);

        _patrol = true;
    }

    /// <summary>
    /// No camera dependency. Reconstruct loaded zones from published layers after a save load.
    /// </summary>
    public void SlowWorld(World world)
    {
        var players = new HashSet<PlanetZone>();
        var table = world.Characters;
        for (int i = 0; i < table.HighWater; i++)
        {
            var actor = table.Previous[i];
            if (!actor.Alive || table.Cold(i)?.IsPlayer != true) continue;

            var id = table.IdOf(i);
            if (table.Cold(i)!.LastingId.IsNone) world.LastingIds.GetOrGive(id);
            if (grid.Face == PlanetFace.PositiveX) players.Add(grid.Zone(actor.Position));
        }

        if (players.Count == 0) return;

        Stream(world, players);
        if (_patrol) Spawn(world);
    }

    /// <summary>
    /// Generate at most one new overlay per tick. The game streams the actual heightmap independently.
    /// </summary>
    void Stream(World world, HashSet<PlanetZone> players)
    {
        var maps = world.Maps.Patches;
        foreach (var patch in maps.Paint.All)
        {
            if (!patch.Id.StartsWith("PlanetCircuit/face/", StringComparison.Ordinal)) continue;

            const int cells = FoliageOverlay.ZonePixels;
            var zone = new PlanetZone(grid.Face, new(patch.Column0 / cells, patch.Row0 / cells));
            if (players.Any(p => Math.Abs(p.Local.X - zone.Local.X) <= 2 && Math.Abs(p.Local.Y - zone.Local.Y) <= 2)) continue;

            var prefix = grid.Prefix(zone);
            foreach (var biome in maps.Biome.All)
                if (biome.Id.StartsWith(prefix, StringComparison.Ordinal))
                    world.Commands.Enqueue(new RemoveMapPatch(MapKind.Biome, biome.Id) { Tick = world.Tick });

            world.Commands.Enqueue(new RemoveMapPatch(MapKind.Paint, patch.Id) { Tick = world.Tick });
        }

        foreach (var player in players.OrderBy(p => p.Local.Y).ThenBy(p => p.Local.X))
        foreach (var zone in Ring(player))
        {
            if (maps.Paint.Find(grid.Prefix(zone) + "vegetation") is not null) continue;
            if (maps.Paint.Count >= WorldMaps.MaxPatches || maps.Biome.Count + 12 > WorldMaps.MaxPatches) return;

            using var map = Continents.OpenMars()!;
            Paint(world, map, zone);
            return;
        }
    }

    /// <summary>
    /// Centre first, then all neighbours within this face.
    /// </summary>
    static IEnumerable<PlanetZone> Ring(PlanetZone centre)
    {
        yield return centre;
        for (int z = -1; z <= 1; z++)
        for (int x = -1; x <= 1; x++)
        {
            var zone = new ZoneCoordinate(centre.Local.X + x, centre.Local.Y + z);
            if (zone.IsInsideGrid && zone != centre.Local) yield return new PlanetZone(centre.Face, zone);
        }
    }

    /// <summary>
    /// Read only this tile. Do not publish a terrain patch or replace any other face's ground.
    /// </summary>
    void Paint(World world, TerrainHeightmap map, PlanetZone zone)
    {
        const int n = WorldLayout.SamplesPerZone;
        var window = map.ReadWindow(zone.Local.X * n, zone.Local.Y * n, n + 1, n + 1);
        var (x, z) = WorldLayout.ZoneOrigin(zone.Local);
        var corner = new Vector2((float)x, (float)z);
        var prefix = grid.Prefix(zone);
        var paint = Vegetation.Build(null, corner, prefix + "vegetation", window.Raw, n + 1);
        Hybrid.Paint(world, null, corner, WorldLayout.ZoneSize, prefix);
        world.Commands.Enqueue(new SetMapPatch(paint) { Tick = world.Tick });
        Console.WriteLine($"Planet climate {grid.Face} {zone.Local} at tick {world.Tick}");
    }

    /// <summary>
    /// Start the Tech Hunters on native Mars ground, once per new world.
    /// </summary>
    void Spawn(World world)
    {
        var at = Start + new Vector2(252, 0);
        if (!world.Walkability.IsWalkable(at.X, at.Y)) return;

        var records = context.Data.Db.OfType(FcsRecordType.Character);
        var npc = records.First(r => r.BaseName.Equals("Drifter", StringComparison.OrdinalIgnoreCase));
        world.Commands.Enqueue(new DebugSpawnSquad(npc.StringId, at, "Tech Hunters", 2) { Tick = world.Tick + 1 });
        _patrol = false;
    }
}
