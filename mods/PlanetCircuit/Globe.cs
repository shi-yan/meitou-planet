using System;
using System.Collections.Generic;
using Meitou.Data.World;
using static PlanetCircuit.CircuitMod;

namespace PlanetCircuit;

/// <summary>
/// Six equiangular charts reusing the active game's terrain material and height textures.
/// </summary>
internal static class Globe
{
    /// <summary>
    /// A separate set keeps the game's ground shaders unchanged.
    /// </summary>
    internal static IDisposable Programs(IDisposable original) =>
        (IDisposable)Activator.CreateInstance(original.GetType(), Member(original, "_gpu"), Member(original, "_sets"))!;

    /// <summary>
    /// Encode the face in the patch origin. The vertex stage recovers the original map address before sampling.
    /// </summary>
    internal static bool Select(List<TerrainNode> result)
    {
        if (!Journey.Active && !Orbit.Drawing) return true;

        result.Clear();
        const int span = WorldLayout.WorldSize / 4;
        for (int face = 0; face < 6; face++)
        for (int z = -WorldLayout.HalfWorldSize; z < WorldLayout.HalfWorldSize; z += span)
        for (int x = -WorldLayout.HalfWorldSize; x < WorldLayout.HalfWorldSize; x += span)
            Add(result, face, x, z, span);

        return false;
    }

    /// <summary>
    /// Refine near the traveller and the home settlement.
    /// </summary>
    static void Add(List<TerrainNode> nodes, int face, int x, int z, int span)
    {
        var p = Journey.Position;
        bool near = Orbit.Drawing
            ? Orbit.NearSeam((PlanetFace)face, x, z, span)
            : face == (int)p.Face && p.X >= x - 2304 && p.X <= x + span + 2304 && p.Z >= z - 2304 && p.Z <= z + span + 2304;
        if ((span > 1152 && near) || (face == (int)PlanetFace.PositiveX && span > WorldLayout.WorldSize / 8))
        {
            int half = span / 2;
            Add(nodes, face, x, z, half);
            Add(nodes, face, x + half, z, half);
            Add(nodes, face, x, z + half, half);
            Add(nodes, face, x + half, z + half, half);
            return;
        }

        nodes.Add(new TerrainNode(0, x + (face + 1) * 524288, z, span, -1));
    }

    /// <summary>
    /// Apply the projection before Meitou ports the shader and applies eye-relative rendering.
    /// </summary>
    internal static void Shader(ref string legacy)
    {
        if (Crossing.Enabled && !Orbit.Drawing) return;

        if (legacy.Contains("integer grid coordinates 0..cells") && legacy.Contains("vNormal = vWorld;"))
        {
            string vertex = Continents.Vertex(Vertex);
            legacy = legacy[..legacy.IndexOf("void main()", StringComparison.Ordinal)] + (Orbit.Drawing ? Orbit.Vertex(vertex) : vertex);
            Console.WriteLine("PlanetCircuit terrain vertex");
        }
        else if (legacy.Contains("texWorld = uHeightNormals ? vNormal : vWorld;") && !legacy.Contains("in vec3 vTexWorld;"))
        {
            legacy = legacy.Replace("(vWorld.xz - uRegion.xy)", "(texWorld.xz - uRegion.xy)")
                .Replace("smoothstep(uFarStart, uFarEnd, distance)", "smoothstep(uFarStart, uFarEnd, distance * 64.0)")
                .Replace("heightTint(vWorld.y)", "heightTint(texWorld.y)")
                .Replace("atmoSurfaceNormal = n;", Continents.Surface(Surface));
        }
    }

    /// <summary>
    /// Project game terrain and raise the seabed to the ocean surface.
    /// </summary>
    const string Vertex = """
        void main() {
            int face = int(floor(uNode.x / 524288.0 + 0.5));
            vec2 p = uNode.xy - vec2(float(face)*524288.0, 0) + aGrid * (uNode.z / uNode.w);
            if (face == 0) {
                vNormal = vWorld = vec3(p.x, terrainHeight(p), p.y);
                vCliffBlend = vec2(0.5);
                gl_Position = uViewProjection * vec4(vWorld, 1.0);
                return;
            }
            face -= 1;
            vec2 uv = tan(p * (0.7853981634 / 147456.0));
            vec3 dir = vec3(uv.x,1,uv.y);
            if (face == 1) dir=vec3(uv.x,-1,-uv.y);
            if (face == 2) dir=vec3(1,-uv.x,uv.y);
            if (face == 3) dir=vec3(-1,uv.x,uv.y);
            if (face == 4) dir=vec3(uv.x,-uv.y,1);
            if (face == 5) dir=vec3(-uv.x,-uv.y,-1);
            float edge = clamp((147456.0 - max(abs(p.x),abs(p.y)))/2304.0,0.0,1.0);
            float h = terrainHeight(p)*edge;
            vNormal=vec3(p.x,h,p.y);
            vCliffBlend=vec2(0.5);
            vWorld=vec3(0,8000,0)+normalize(dir)*((147456.0*4.0/3.14159265+max(0.0,h-100.0))/64.0);
            gl_Position = uViewProjection * vec4(vWorld, 1.0);
        }
        """;

    /// <summary>
    /// Rotate the material normal to local up and tint the ocean by depth.
    /// </summary>
    const string Surface = """
        vec3 globeUp=normalize(vWorld-vec3(0,8000,0));
        vec3 globeSide=normalize(cross(globeUp,abs(globeUp.z)>.95?vec3(0,1,0):vec3(0,0,1)));
        shadingNormal=normalize(mat3(globeSide,globeUp,cross(globeSide,globeUp))*shadingNormal);
        if (vCliffBlend.x > .95 && !uFeature) {
            float plateau = smoothstep(100., 2400., texWorld.y);
            vec3 rust = mix(vec3(.55,.32,.17),vec3(.34,.105,.05),plateau);
            albedo = vec4(mix(rust,vec3(.69,.49,.32),smoothstep(2400.,7500.,texWorld.y)),.13);
            vec3 relief = cross(dFdx(vWorld),dFdy(vWorld));
            shadingNormal = normalize(globeUp*.000001 + relief*sign(dot(relief,globeUp)));
            reliefShade = 1.;
            atmoSelfShadow = 1.;
        }
        if (texWorld.y<100.) {
            albedo = vec4(mix(vec3(.045,.106,.117),vec3(.13,.235,.226),texWorld.y*.01),.44);
            shadingNormal=globeUp;
        }
        atmoSurfaceNormal=globeUp;
        """;
}
