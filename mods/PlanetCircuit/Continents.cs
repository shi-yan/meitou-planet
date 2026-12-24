using System;
using System.IO;
using HarmonyLib;
using Meitou.Data.World;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Terrain;
using static PlanetCircuit.CircuitMod;

namespace PlanetCircuit;

/// <summary>
/// Height sources for the crossing, the scripted traveller and the orbital mesh.
/// </summary>
internal static class Continents
{
    /// <summary>
    /// An optional exported heightmap, independent of the installation's terrain edits and repairs.
    /// </summary>
    static readonly string? MarsPath = Environment.GetEnvironmentVariable("MEITOU_MARS");

    /// <summary>
    /// The orbital mesh uses a decimated copy. Ground queries always read full-resolution tiles.
    /// </summary>
    const int Step = 8;

    /// <summary>
    /// GPU copy kept alive for the lifetime of the globe programs.
    /// </summary>
    static IDisposable? s_texture;

    /// <summary>
    /// The terrain shader uses the native bindless array on both backends.
    /// </summary>
    static uint s_index;

    /// <summary>
    /// Retained class raster for the hybrid landing.
    /// </summary>
    static IDisposable? s_climate;

    /// <summary>
    /// On other faces the native terrain texture no longer contains Kenshi.
    /// </summary>
    static IDisposable? s_home;

    /// <summary>
    /// Home terrain for orbital sampling.
    /// </summary>
    static uint s_homeIndex;

    /// <summary>
    /// Index used by the orbital fragment shader.
    /// </summary>
    static uint s_climateIndex;

    /// <summary>
    /// Open one reader for the calling worker.
    /// </summary>
    internal static TerrainHeightmap? OpenMars()
    {
        if (string.IsNullOrEmpty(MarsPath)) return null;

        var map = TerrainHeightmap.OpenUnrepaired(MarsPath);
        if (map.Size == WorldLayout.HeightmapSize) return map;

        map.Dispose();
        throw new InvalidDataException("PlanetCircuit needs a 16385 by 16385 heightmap.");
    }

    /// <summary>
    /// Keep the original repeated-map demo when no second map is configured.
    /// </summary>
    internal static PlanetTerrain Create(TerrainHeightmap home, TerrainHeightmap? mars)
    {
        if (mars is null) return new PlanetTerrain(home);

        return new PlanetTerrain(face => face switch
        {
            PlanetFace.PositiveY => home,
            PlanetFace.PositiveX => mars,
            _ => null
        });
    }

    /// <summary>
    /// Register a separate R16 texture before the first globe shader is compiled.
    /// </summary>
    internal static void Prepare(TerrainRenderer renderer)
    {
        if (s_texture is not null) return;

        using var mars = OpenMars();
        if (mars is null) return;

        const int side = (WorldLayout.HeightmapSize - 1) / Step + 1;
        if (FaceSession.Active is { Face: not PlanetFace.PositiveY })
        {
            using var home = TerrainHeightmap.OpenBase(Environment.GetEnvironmentVariable("MEITOU_HOME_MAP")!);
            s_home = Upload(renderer, home.ReadWindow(0, 0, side, side, Step).Raw, side, out s_homeIndex);
        }

        var samples = mars.ReadWindow(0, 0, side, side, Step);
        s_texture = Upload(renderer, samples.Raw, side, out s_index);
        if (Hybrid.Enabled)
        {
            var codes = Array.ConvertAll(Hybrid.Climate!.Classes.ToArray(), code => (ushort)(code * 8192));
            s_climate = Upload(renderer, codes, MapPatch.GridSize(MapKind.Biome), out s_climateIndex);
        }

        Console.WriteLine($"PlanetCircuit +Y Kenshi, +X {Path.GetFileName(MarsPath)}, four oceans, {side} orbital samples per side");
    }

    /// <summary>
    /// Use the renderer’s R16 upload and sampler on both backends.
    /// </summary>
    static IDisposable Upload(TerrainRenderer renderer, ushort[] raw, int side, out uint index)
    {
        IDisposable texture;
        var gpu = (IGpuContext)Member(renderer, "_gpu");
        var create = AccessTools.Method(typeof(TerrainRenderer), "HeightTexture");
        using (var batch = gpu.Uploads.Begin())
        {
            texture = (IDisposable)create.Invoke(renderer, [batch, raw, side, side])!;
        }

        var bind = AccessTools.Method(texture.GetType(), "Bindless");
        index = ((BindlessHandle)bind.Invoke(texture, null)!).Index;
        return texture;
    }

    /// <summary>
    /// Match the six preview classes in the lit overview. The local pass uses the game's own biome materials.
    /// </summary>
    internal static string Surface(string original)
    {
        if (s_climate is null) return original;

        string colour = $$"""
            ivec2 cell = ivec2(clamp((texWorld.xz - uCoarseRect.xy) / (uCoarseRect.zw - uCoarseRect.xy)
                * 1024., vec2(0.), vec2(1023.)));
            float region = round(texelFetch(textures2D[{{s_climateIndex}}], cell, 0).r * 8.);
            vec3 pigment = vec3(.58,.32,.105);
            if (region == 2.) pigment = vec3(.74,.58,.23);
            if (region == 3.) pigment = vec3(.26,.46,.106);
            if (region == 4.) pigment = vec3(.054,.212,.095);
            if (region == 5.) pigment = vec3(.27,.18,.134);
            if (region == 6.) pigment = vec3(.84,.78,.64);
            albedo = vec4(pigment,.13);
            """;

        return original.Replace("albedo = vec4(mix(rust,vec3(.69,.49,.32),smoothstep(2400.,7500.,texWorld.y)),.13);", colour);
    }

    /// <summary>
    /// Select a height field before the seam override. The unused cliff channel identifies Mars for the colour pass.
    /// </summary>
    internal static string Vertex(string source)
    {
        if (s_texture is null) return source;

        const int cells = (WorldLayout.HeightmapSize - 1) / Step;
        string home = s_home == null ? "terrainHeight(p)" : $"gridHeight(textures2D[{s_homeIndex}], p, uCoarseRect, vec2({cells}.0))";
        string surface = FaceSession.Active?.Face == PlanetFace.PositiveX
            ? "terrainHeight(p)"
            : $"gridHeight(textures2D[{s_index}], p, uCoarseRect, vec2({cells}.0))";
        string height = $$"""
            float h = 0.0;
            if (face == {{(int)PlanetFace.PositiveY}}) h = {{home}} * edge;
            if (face == {{(int)PlanetFace.PositiveX}}) {
                h = {{surface}} * edge;
            }
            """;

        return source.Replace("float h = terrainHeight(p)*edge;", height)
            .Replace("vCliffBlend=vec2(0.5);", $"vCliffBlend=vec2(face == {(int)PlanetFace.PositiveX} ? 1.0 : 0.0);");
    }

    /// <summary>
    /// Release the native texture and its descriptor after the last globe frame.
    /// </summary>
    internal static void Release()
    {
        s_home?.Dispose();
        s_home = null;
        s_climate?.Dispose();
        s_climate = null;
        s_texture?.Dispose();
        s_texture = null;
    }
}
