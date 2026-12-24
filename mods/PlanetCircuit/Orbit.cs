using System;
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Terrain;
using Meitou.Game.Ui;
using Meitou.Modding;
using static PlanetCircuit.CircuitMod;

namespace PlanetCircuit;

/// <summary>
/// A display-only view above the crossing. The host still simulates, streams and stores its camera in the local physics frame.
/// </summary>
internal static class Orbit
{
    /// <summary>
    /// The first part of the strategy camera's boom keeps Meitou's original distance.
    /// </summary>
    const float Start = 1100;

    /// <summary>
    /// The native camera target remains in the local chart.
    /// </summary>
    static bool s_playing;

    /// <summary>
    /// Resolve the camera against the published frame rather than the latest simulation tick.
    /// </summary>
    static PlanetAtlas s_atlas = Hybrid.Atlas;

    /// <summary>
    /// The native face refines terrain around the actual camera instead of the old landing patches.
    /// </summary>
    static SurfacePosition s_target;

    /// <summary>
    /// Block ground presses while the pointer is over the overview.
    /// </summary>
    static bool s_overview;

    /// <summary>
    /// True only inside a globe draw, including its lazy pipeline compilation.
    /// </summary>
    internal static bool Drawing { get; private set; }

    /// <summary>
    /// Reuse compiled pipelines on subsequent trips to orbit.
    /// </summary>
    static IDisposable? s_programs;

    /// <summary>
    /// The terrain renderer holds its shader programs across frames.
    /// </summary>
    static readonly FieldInfo Programs = AccessTools.Field(typeof(TerrainRenderer), "_programs");

    /// <summary>
    /// Install only in the playable scenario. A finalizer restores the native pass even on an interrupted frame.
    /// </summary>
    internal static void Install(ModContext context)
    {
        var h = context.Harmony;
        context.AddFrame(Observe);
        context.AddUi(new OrbitLabels());
        context.AddWorldPress(_ => s_overview);
        Hook(h, "Rendering.Terrain.TerrainShaders", "Native", typeof(Globe), nameof(Globe.Shader));
        h.Patch(typeof(TerrainQuadtree).GetMethod("Select")!, prefix: new HarmonyMethod(typeof(Globe), nameof(Globe.Select)));
        h.Patch(typeof(TerrainRenderer).GetMethod("Dispose")!, prefix: new HarmonyMethod(typeof(Orbit), nameof(Release)));

        var frame = typeof(WorldCamera).Assembly.GetType("Meitou.Game.Rendering.Frame.WorldFrame", true);
        h.Patch(AccessTools.Method(frame, "Draw"), prefix: new HarmonyMethod(typeof(Orbit), nameof(Begin)),
            finalizer: new HarmonyMethod(typeof(Orbit), nameof(End)));
    }

    /// <summary>
    /// Ground labels use the local camera and would float over unrelated parts of the globe.
    /// </summary>
    sealed class OrbitLabels : IUiExtension
    {
        /// <summary>
        /// Registration prefix for the crossing.
        /// </summary>
        public string Id => "PlanetCircuit";

        /// <summary>
        /// Defer to the player's name setting on the ground.
        /// </summary>
        public void Register(UiRegistration registration) =>
            registration.AddNameTagOverrides(_ => s_overview ? new UiNameTagOverride { Visible = false } : null);
    }

    /// <summary>
    /// Keep the title, loading screens, and photo tool on their native camera.
    /// </summary>
    static void Observe(ModFrame frame)
    {
        s_playing = !frame.TitleOpen && !frame.PhotoModeActive && frame.Snapshot.Characters.Count > 0;
        if (Hybrid.Enabled && FaceSession.Active is null) s_atlas = MarsLayout.For(frame.Snapshot.TerrainPatches).Atlas;
        if (!s_playing) s_overview = false;
    }

    /// <summary>
    /// Both chart edges need the fine mesh, whichever side the camera targets.
    /// </summary>
    internal static bool NearSeam(PlanetFace face, int x, int z, int span)
    {
        const int half = WorldLayout.HalfWorldSize;
        const int margin = 2 * WorldLayout.ZoneSize;
        if (FaceSession.Active is not null)
            return face == s_target.Face && Math.Abs(x + span / 2 - s_target.X) <= span / 2 + margin
                && Math.Abs(z + span / 2 - s_target.Z) <= span / 2 + margin;

        if (Hybrid.Enabled)
        {
            foreach (var region in Hybrid.Atlas.Regions)
            {
                var site = region.Site;
                if (face == site.Face && Math.Abs(x + span / 2 - site.X) <= span / 2 + margin
                    && Math.Abs(z + span / 2 - site.Z) <= span / 2 + margin) return true;
            }

            return false;
        }

        if (z > half / 2 + margin || z + span < half / 2 - margin) return false;

        return face == PlanetFace.PositiveY && x + span >= half - margin || face == PlanetFace.PositiveX && x <= -half + margin;
    }

    /// <summary>
    /// Express a planet direction in the tangent patch's coordinates, including the live causeway height and material address.
    /// </summary>
    internal static string Vertex(string source)
    {
        if (Hybrid.Enabled) return source;

        static string Axis(Vector3d v) => FormattableString.Invariant($"vec3({v.X:F9},{v.Y:F9},{v.Z:F9})");

        string patch = $$"""
            float facing = dot(dir, {{Axis(Crossing.Up)}});
            if (facing > 0.0) {
                vec2 offset = vec2(dot(dir, {{Axis(Crossing.Across)}}),dot(dir, {{Axis(Crossing.Along)}}))
                    * ({{PlanetSurface.Radius.ToString("F6", System.Globalization.CultureInfo.InvariantCulture)}} / facing);
                if (max(abs(offset.x),abs(offset.y)) < {{Crossing.Radius}}.0) {
                    p = offset + vec2({{(int)Crossing.Origin.X}}.0,{{(int)Crossing.Origin.Y}}.0);
                    h = terrainHeight(p);
                }
            }
            """;

        return source.Replace("vNormal=vec3(p.x,h,p.y);", patch + "\nvNormal=vec3(p.x,h,p.y);");
    }

    /// <summary>
    /// Project the real camera pivot, turning about local up. At long range move the aim to the sphere's centre.
    /// </summary>
    static WorldCamera Project(WorldCamera camera)
    {
        var targetZone = WorldLayout.ZoneOf(camera.Target.X, camera.Target.Z);
        var point = FaceSession.Active?.Address(camera.Target)
            ?? (Hybrid.Enabled ? s_atlas.Address(camera.Target) : Crossing.Address(camera.Target));
        s_target = point;
        var up = PlanetSurface.Direction(point).ToVector3();
        var axis = Hybrid.Enabled ? s_atlas.Owner(targetZone)?.Frame.X ?? PlanetSurface.Frame(point).X : Crossing.Across;
        var side = axis.ToVector3();
        var along = Vector3.Normalize(Vector3.Cross(side, up));
        side = Vector3.Cross(up, along);
        float t = Math.Clamp((camera.Distance - Start) / (KenshiCamera.MaxDistance - Start), 0, 1);
        float range = Start * Journey.Scale * MathF.Pow(10000 / (Start * Journey.Scale), t);
        float tilt = Math.Clamp(camera.Pitch, .24f, 1.25f);
        var horizontal = MathF.Sin(camera.Yaw) * side + MathF.Cos(camera.Yaw) * along;
        var direction = up * MathF.Sin(tilt) + horizontal * MathF.Cos(tilt);
        var pivot = Journey.Centre + point.Cartesian.ToVector3() * Journey.Scale;
        var eye = pivot + direction * range;
        float blend = Math.Clamp(range / 9000, 0, 1);
        var target = Vector3.Lerp(pivot, Journey.Centre, blend * blend * (3 - 2 * blend));
        var delta = eye - target;

        return Journey.Look(target, Vector3.Normalize(delta), up, delta.Length());
    }

    /// <summary>
    /// Use a dedicated colour pass for the curved mesh and leave the simulation's camera alone.
    /// </summary>
    static void Begin(object gpu, ref WorldCamera camera, ref WorldRenderOptions render, ref Scope? __state)
    {
        bool overview = s_playing && camera.Distance > Start;
        if (s_overview != overview) Console.WriteLine(overview ? "PlanetCircuit orbit" : "PlanetCircuit ground");
        s_overview = overview;
        if (!overview) return;

        camera = Project(camera);
        render = new WorldRenderOptions { Objects = false, Water = false, Reflections = false };
        __state = new Scope(gpu);
        Drawing = true;
        __state.Apply();
    }

    /// <summary>
    /// Restore all state before the host draws its HUD.
    /// </summary>
    static void End(Scope? __state)
    {
        if (__state is null) return;

        Drawing = false;
        __state.Restore();
    }

    /// <summary>
    /// Free the globe passes with the renderer.
    /// </summary>
    static void Release()
    {
        s_programs?.Dispose();
        s_programs = null;
        Continents.Release();
    }

    /// <summary>
    /// Park local-only renderers for one orbital frame. Their resident zones must not follow the miniature globe's eye.
    /// </summary>
    sealed class Scope(object gpu)
    {
        /// <summary>
        /// Components that assume a flat ground plane.
        /// </summary>
        static readonly string[] Local = ["Shadow", "Foliage", "Objects", "Particles", "Characters", "Streamer", "FogVolumes"];

        /// <summary>
        /// Previous frame services.
        /// </summary>
        readonly object?[] _saved = new object?[Local.Length];

        /// <summary>
        /// Current world's terrain.
        /// </summary>
        readonly TerrainRenderer _terrain = (TerrainRenderer)Member(gpu, "Terrain");

        /// <summary>
        /// Original colour, displacement and parallax options.
        /// </summary>
        readonly (bool, bool, bool) _options = (TerrainLateColour.Enabled, GroundRelief.DisplaceActive, GroundRelief.ParallaxActive);

        /// <summary>
        /// Ground shaders to restore.
        /// </summary>
        IDisposable? _normal;

        /// <summary>
        /// Number of parked services.
        /// </summary>
        int _count;

        /// <summary>
        /// Install the globe programs only while drawing the sphere.
        /// </summary>
        internal void Apply()
        {
            TerrainLateColour.Enabled = GroundRelief.DisplaceActive = GroundRelief.ParallaxActive = false;
            _normal = (IDisposable)Programs.GetValue(_terrain)!;
            Continents.Prepare(_terrain);
            s_programs ??= Globe.Programs(_normal);
            Programs.SetValue(_terrain, s_programs);
            for (; _count < Local.Length; _count++)
            {
                var field = AccessTools.Field(gpu.GetType(), Local[_count]);
                _saved[_count] = field.GetValue(gpu);
                field.SetValue(gpu, null);
            }
        }

        /// <summary>
        /// Resume native rendering, including shadows and local characters.
        /// </summary>
        internal void Restore()
        {
            (TerrainLateColour.Enabled, GroundRelief.DisplaceActive, GroundRelief.ParallaxActive) = _options;
            if (_normal != null) Programs.SetValue(_terrain, _normal);
            for (int i = 0; i < _count; i++) AccessTools.Field(gpu.GetType(), Local[i]).SetValue(gpu, _saved[i]);
        }
    }
}
