using System;
using System.Numerics;
using HarmonyLib;
using Meitou.Content;
using Meitou.Data.World;

namespace PlanetCircuit;

/// <summary>
/// Projected Mars foliage on the native 36-unit paint grid. Only the hybrid scenario replaces the base ground for placement.
/// </summary>
internal static class Vegetation
{
    /// <summary>
    /// Build the paint from the same surface the navigation grid and the player see.
    /// </summary>
    internal static MapPatch Build(MarsBlock block, TerrainPatch terrain) =>
        Build(block.Region, block.Corner, block.PaintId, terrain.Raw, terrain.Columns);

    /// <summary>
    /// Native face terrain and projected landings use the same runoff and ground cover rules.
    /// </summary>
    internal static MapPatch Build(PlanetRegion? region, Vector2 corner, string id, ReadOnlySpan<ushort> samples, int columns)
    {
        int side = (columns - 1) / 2;
        var (column, row) = MapPatch.ToSample(MapKind.Paint, corner.X, corner.Y);
        var elevation = new float[side * side];
        var wetness = new float[elevation.Length];
        for (int i = 0; i < elevation.Length; i++)
        {
            int x = i % side, z = i / side;
            int sample = (z * 2 + 1) * columns + x * 2 + 1;
            elevation[i] = WorldLayout.RawToHeight(samples[sample]);
            var centre = corner + new Vector2(x + .5f, z + .5f) * FoliageOverlay.PixelSize;
            wetness[i] = Hybrid.Moisture[Hybrid.CellAt(region, centre)] / 255f;
        }

        var runoff = Drain(elevation, wetness, side);
        var paint = new uint[elevation.Length];
        for (int i = 0; i < paint.Length; i++)
        {
            var point = corner + new Vector2(i % side + .5f, i / side + .5f) * FoliageOverlay.PixelSize;
            paint[i] = Cover(point, elevation[i], Slope(elevation, i, side), wetness[i], runoff[i]);
        }

        Report(paint);
        return new MapPatch(MapKind.Paint, id, column, row, side, side, paint);
    }

    /// <summary>
    /// Route rainfall to the steepest downhill neighbour, retaining some at each step. Equal heights cannot form cycles.
    /// </summary>
    static float[] Drain(float[] heights, float[] wetness, int side)
    {
        var flow = (float[])wetness.Clone();
        var order = new int[flow.Length];
        for (int i = 0; i < order.Length; i++) order[i] = i;
        Array.Sort(order, (a, b) => heights[b].CompareTo(heights[a]));

        foreach (int i in order)
        {
            if (heights[i] <= WorldWater.Height) continue;

            float best = 0;
            int target = i;
            for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int x = i % side + dx, z = i / side + dz;
                if ((uint)x >= side || (uint)z >= side) continue;

                int next = z * side + x;
                float fall = (heights[i] - heights[next]) * (dx * dz == 0 ? 1 : .70710678f);
                if (fall <= best) continue;

                best = fall;
                target = next;
            }

            if (target != i) flow[target] += .84f * flow[i];
        }

        return flow;
    }

    /// <summary>
    /// Gradient magnitude in world units per horizontal unit.
    /// </summary>
    static float Slope(float[] heights, int i, int side)
    {
        int left = i % side == 0 ? i : i - 1;
        int right = i % side == side - 1 ? i : i + 1;
        float dx = heights[right] - heights[left];
        float dz = heights[Math.Min(i + side, heights.Length - side + i % side)] - heights[Math.Max(i - side, i % side)];
        return MathF.Sqrt(dx * dx + dz * dz) / (2 * FoliageOverlay.PixelSize);
    }

    /// <summary>
    /// Fade out the shore, cliffs and peaks. Broad clearings break the grass cover, with a second smaller pattern for taller tufts.
    /// Blue is exposed soil and alpha stays clear because this landing has no roads.
    /// </summary>
    static uint Cover(Vector2 point, float height, float slope, float moisture, float runoff)
    {
        if (height <= WorldWater.Height) return 0;

        float shore = Math.Clamp((height - WorldWater.Height) / 24, 0, 1);
        float altitude = Math.Clamp((4350 - height) / 2500, 0, 1);
        float gentle = Math.Clamp((.64f - slope) / .52f, 0, 1);
        float valley = Math.Clamp((runoff - moisture) * .17f, 0, 1);
        float fertility = Math.Clamp(moisture * 1.28f + valley * .26f, 0, 1) * shore * altitude * gentle;
        float clearing = FoliageNoise.Coverage(point.X, point.Y, 630, .24f, 2.25f);
        float detail = FoliageNoise.Coverage(point.X, point.Y, 136, .18f, 2);
        float tufts = FoliageNoise.Coverage(point.X + 50007, point.Y + 50007, 225, .51f, 3);
        float cover = fertility * (.14f + .86f * clearing) * (.4f + .6f * detail);
        uint grass = (uint)MathF.Round(255 * cover);
        uint spots = (uint)MathF.Round(96 * tufts * cover);
        uint dirt = (uint)MathF.Round(155 * (1 - cover) * (1 - cover));

        return grass | (spots << 8) | (dirt << 16);
    }

    /// <summary>
    /// Compare the generated grid with the old offshore coverage.
    /// </summary>
    static void Report(uint[] paint)
    {
        int red = 0, green = 0, dense = 0;
        foreach (uint pixel in paint)
        {
            uint r = pixel & 255, g = (pixel >> 8) & 255;
            if (r > 0) red++;
            if (g > 0) green++;
            if (r + g > FoliageLayout.GrassAreaThreshold) dense++;
        }

        Console.WriteLine($"Mars vegetation {paint.Length} pixels, R {red}, G {green}, grass areas {dense}");
    }

    /// <summary>
    /// Meitou normally places on unedited ground then moves roots by the edit delta. The landing replaces the seabed itself.
    /// Scope its baseline to one worker and one load, including both navigation and rendering.
    /// </summary>
    internal static void Install(Harmony harmony)
    {
        foreach (string name in new[] { nameof(FoliageWorld.Load), nameof(FoliageWorld.LoadGrouped) })
        {
            harmony.Patch(AccessTools.Method(typeof(FoliageWorld), name), prefix: new HarmonyMethod(typeof(Vegetation), nameof(Begin)),
                finalizer: new HarmonyMethod(typeof(Vegetation), nameof(End)));
        }
    }

    /// <summary>
    /// Reader to restore after the host has also applied later player edits.
    /// </summary>
    sealed record Scope(TerrainHeightmap Original, TerrainHeightmap Landing);

    /// <summary>
    /// Substitute the Mars base only where the new overlay is active. Other regions and saved worlds retain their own reader.
    /// </summary>
    static void Begin(FoliageWorld __instance, ZoneCoordinate zone, GameInstall ____install, ref TerrainHeightmap? ____map, ref Scope? __state)
    {
        var layer = __instance.Terrain;
        if (layer is null) return;

        var terrain = layer.Current;
        if (MarsLayout.For(terrain.All).Atlas.Owner(zone) is not { } region) return;

        var block = new MarsBlock(region, Hybrid.Atlas.Owner(zone) == null ? zone : region.Centre);
        var patch = terrain.Find(block.TerrainId) ?? terrain.Find(block.LegacyId);
        if (patch is null || layer.Maps.Paint.Find(block.PaintId) is null) return;

        var baseline = new TerrainEditLayer();
        baseline.Publish(TerrainPatches.Empty.With(patch));
        string path = TerrainHeightmap.PathOf(____install);
        ____map ??= TerrainHeightmap.OpenBase(path);
        var landing = TerrainHeightmap.Open(path, baseline);
        __state = new Scope(____map, landing);
        ____map = landing;
    }

    /// <summary>
    /// Release the temporary map even if loading failed.
    /// </summary>
    static void End(ref TerrainHeightmap? ____map, Scope? __state)
    {
        if (__state is null) return;

        ____map = __state.Original;
        __state.Landing.Dispose();
    }
}
