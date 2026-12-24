using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Meitou.Content;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ground;

namespace PlanetCircuit;

/// <summary>
/// Authoritative streaming. Residency is stored entirely in native terrain and map patches.
/// </summary>
internal sealed class MarsStream
{
    /// <summary>
    /// Original unedited heightmap classification, independent of save state.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, bool> _sea = [];

    /// <summary>
    /// Enqueue all layers at the same tick, after expensive generation succeeds.
    /// </summary>
    internal static TerrainPatch Install(World world, MarsBlock block)
    {
        var patch = Crossing.Build(block.Zone, block.TerrainId, block);
        var paint = Vegetation.Build(block, patch);
        world.Commands.Enqueue(new SetTerrainPatch(patch) { Tick = world.Tick });
        Hybrid.Paint(world, block);
        world.Commands.Enqueue(new SetMapPatch(paint) { Tick = world.Tick });
        Console.WriteLine($"Mars mounted {block.Zone} from {block.Region.Centre} at tick {world.Tick}");
        return patch;
    }

    /// <summary>
    /// Observe all parties together, never the display camera. A saved fixed landing has no untapered surface to extend.
    /// </summary>
    internal void Update(World world)
    {
        var terrain = world.Terrain.Patches;
        var first = Hybrid.Atlas.Regions[0];
        if (terrain.Find(new MarsBlock(first, first.Centre).TerrainId) is null) return;

        var layout = MarsLayout.For(terrain.All);
        var players = new HashSet<ZoneCoordinate>();
        var occupied = new HashSet<ZoneCoordinate>();
        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            var actor = table.Previous[slot];
            if (!actor.Alive) continue;

            var zone = Zone(actor.Position);
            occupied.Add(zone);
            if (table.Cold(slot)?.IsPlayer == true) players.Add(zone);
        }

        if (layout.Tiles.Count == 0 && !players.Any(p => layout.Atlas.Owner(p) is { } r && p != r.Centre)) return;

        foreach (var building in world.Buildings.All) occupied.Add(Zone(building.Position));
        foreach (var tile in layout.Tiles)
            if (Edited(world, tile.Zone)) occupied.Add(tile.Zone);

        var plan = new PlanetStreaming(layout.Atlas, layout.Tiles, players, occupied, tile => Available(world, tile));
        foreach (var tile in plan.Unload) Remove(world, new MarsBlock(tile.Region, tile.Zone));

        if (plan.Load is { } next) Install(world, new MarsBlock(next.Region, next.Zone));
    }

    /// <summary>
    /// Native X/Z occupancy.
    /// </summary>
    static ZoneCoordinate Zone(Vector3 point) => WorldLayout.ZoneOf(point.X, point.Z);

    /// <summary>
    /// Leave existing terrain and map edits intact, including edits on a shared outer sample.
    /// </summary>
    static bool Edited(World world, ZoneCoordinate zone)
    {
        int x = zone.X * WorldLayout.SamplesPerZone;
        int z = zone.Y * WorldLayout.SamplesPerZone;
        const int width = WorldLayout.SamplesPerZone + 1;
        foreach (var patch in world.Terrain.Patches.All)
        {
            if (patch.Id.StartsWith("PlanetCircuit/", StringComparison.Ordinal)) continue;
            if (patch.Touches(x, z, x + width, z + width)) return true;
        }

        var maps = world.Maps.Patches;
        return Edited(maps.Paint, zone) || Edited(maps.Biome, zone) || Edited(maps.Area, zone);
    }

    /// <summary>
    /// Overlay cells belong to one zone, unlike shared terrain vertices.
    /// </summary>
    static bool Edited(MapPatches maps, ZoneCoordinate zone)
    {
        int width = MapPatch.GridSize(maps.Kind) / WorldLayout.ZoneCount;
        int x = zone.X * width;
        int z = zone.Y * width;
        foreach (var patch in maps.All)
        {
            if (patch.Id.StartsWith("PlanetCircuit/", StringComparison.Ordinal)) continue;
            if (patch.Touches(x, z, x + width, z + width)) return true;
        }

        return false;
    }

    /// <summary>
    /// Require a vacant ocean zone and space for all six solid and six blended biome layers.
    /// </summary>
    bool Available(World world, PlanetTile tile)
    {
        var maps = world.Maps.Patches;
        if (world.Terrain.Patches.Count >= WorldTerrain.MaxPatches || maps.Paint.Count >= WorldMaps.MaxPatches
            || maps.Biome.Count + 12 > WorldMaps.MaxPatches) return false;

        var zone = tile.Zone;
        if (Edited(world, zone)) return false;
        if (_sea.TryGetValue(zone, out bool sea)) return sea;

        var install = GameInstall.Locate() ?? throw new InvalidOperationException("Kenshi installation missing");
        using var map = TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(install));
        const int cells = WorldLayout.SamplesPerZone;
        var heights = map.ReadWindow(zone.X * cells, zone.Y * cells, cells + 1, cells + 1);
        sea = Array.TrueForAll(heights.Raw, sample => WorldLayout.RawToHeight(sample) < WorldWater.Height);
        _sea.Add(zone, sea);
        return sea;
    }

    /// <summary>
    /// Retire exactly the overlay layers created for this extension, leaving all other mods alone.
    /// </summary>
    static void Remove(World world, MarsBlock block)
    {
        var prefix = block.Prefix;
        foreach (var patch in world.Maps.Patches.Biome.All)
            if (patch.Id.StartsWith(prefix, StringComparison.Ordinal))
                world.Commands.Enqueue(new RemoveMapPatch(MapKind.Biome, patch.Id) { Tick = world.Tick });

        world.Commands.Enqueue(new RemoveMapPatch(MapKind.Paint, block.PaintId) { Tick = world.Tick });
        world.Commands.Enqueue(new RemoveTerrainPatch(block.TerrainId) { Tick = world.Tick });
        Console.WriteLine($"Mars retired {block.Zone} at tick {world.Tick}");
    }
}
