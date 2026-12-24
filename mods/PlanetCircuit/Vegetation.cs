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
        var patch = Hybrid.Climate!.Paint(region, corner, id, samples, columns);
        Report(patch.Samples);
        return patch;
    }

    /// <summary>
    /// Compare the generated grid with the old offshore coverage.
    /// </summary>
    static void Report(ReadOnlySpan<uint> paint)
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
