using Meitou.Data.World;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// Shader counterpart of PlanetSurface.Resolve. Emit the exact same signed chart bases for both rendering backends.
/// </summary>
internal static class PlanetMaterialShader
{
    /// <summary>
    /// GLSL matrix columns in PlanetFace order. Face order also breaks ties at corners.
    /// </summary>
    static string Basis(PlanetFace face)
    {
        var frame = PlanetSurface.Frame(new(face, 0, 0));
        static string Axis(Vector3d v) => FormattableString.Invariant($"vec3({(int)v.X},{(int)v.Y},{(int)v.Z})");
        return $"mat3({Axis(frame.X)}, {Axis(frame.Up)}, {Axis(frame.Z)})";
    }

    /// <summary>
    /// Return the biome address and generated slot number (zero selects home). Clamp to sample centres within each patch, including at coarser mips.
    /// </summary>
    internal static readonly string Lookups = $$"""

        // The bake and height grids stay in view coordinates. Layer tiling and ambient colour follow the source chart.
        vec2 layerPoint;
        const mat3 chartAxes[6] = mat3[6]({{string.Join(", ", Enum.GetValues<PlanetFace>().Select(Basis))}});
        const float slotWidth = {{PlanetMaterials.SlotZones * WorldLayout.ZoneSize}}.0;
        const float paintWidth = {{MarsLandscape.WindowZones * WorldLayout.ZoneSize}}.0;
        vec3 materialAddress(vec2 p, out vec2 source)
        {
            source = p;
            if (terrain.planetView == 0) { source += frame.worldOrigin.xy; return vec3(p, 0.0); }
            int face = terrain.planetView - 1;
            float h = terrain.halfWorld;
            if (max(abs(p.x), abs(p.y)) > h)
            {
                float scale = 0.7853981633974483 / h;
                vec2 t = tan(p * scale);
                vec3 ray = chartAxes[face] * vec3(t.x, 1.0, t.y);
                float best = 0.0;
                for (int i = 0; i < 6; i++)
                {
                    float d = dot(ray, chartAxes[i][1]);
                    if (d > best) { best = d; face = i; }
                }
                vec3 localRay = ray * chartAxes[face];
                p = atan(localRay.xz / localRay.y) / scale;
            }
            source = p;
            if (face == 0) return vec3(clamp(p, -h + 1.0, h - 1.0), 0.0);
            vec4 slot = terrain.planetSlots[face];
            if ((terrain.planetMask & (1u << face)) == 0u) return vec3(p, 0.0);
            float inset = {{(int)MapPatch.SampleSize(MapKind.Biome)}}.0 * 0.5;
            return vec3(slot.zw + clamp(p - slot.xy, inset, paintWidth - inset), float(face));
        }

        vec3 materialAddress(vec2 p)
        {
            vec2 source;
            return materialAddress(p, source);
        }

        vec4 planetOverlay(vec3 address, float footprint)
        {
            float unit = {{(int)MapPatch.SampleSize(MapKind.Paint)}}.0;
            float lod = clamp(log2(max(1.0, footprint / unit)), 0.0, 6.0);
            float inset = 0.5 * unit * exp2(ceil(lod));
            vec2 start = terrain.planetSlots[int(address.z)].zw;
            vec2 pos = clamp(address.xy - start, inset, paintWidth - inset) + start;
            return textureLod(textures2D[terrain.planetPaint], pos / (2.0 * slotWidth) + 0.5, lod);
        }

        """;
}
