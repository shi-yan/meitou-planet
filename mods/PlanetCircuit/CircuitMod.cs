using System;
using System.IO;
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Terrain;
using Meitou.Modding;
using Meitou.Simulation;

namespace PlanetCircuit;

/// <summary>
/// Playable crossing with orbital zoom, or a separate cinematic replay.
/// </summary>
public sealed class CircuitMod : IMod, IModDataPhase
{
    /// <summary>
    /// Frames are raw top-down RGBA.
    /// </summary>
    static FileStream? s_output;

    /// <summary>
    /// Warm up streaming and character poses before the first recorded frame.
    /// </summary>
    internal static int Frame = -40;

    /// <summary>
    /// Last frame, included.
    /// </summary>
    internal static int Steps = 900;

    /// <summary>
    /// The active game snapshot.
    /// </summary>
    static WorldSnapshot? s_snapshot;

    /// <summary>
    /// The game can build the terrain before it loads code mods. Keep its pipeline resources alive until device teardown.
    /// </summary>
    static IDisposable? s_original;

    /// <summary>
    /// Dimensions of the backbuffer.
    /// </summary>
    static (int Width, int Height) s_size;

    /// <summary>
    /// Whether the world was drawn during this frame.
    /// </summary>
    static bool s_drawn;

    /// <summary>
    /// Select the crossing before Meitou decides which zones to load for the new game.
    /// </summary>
    public void EditData(ModDataContext context)
    {
        if (!Crossing.Enabled || FaceSession.Active?.Face == PlanetFace.PositiveY) return;

        var start = NewGameStart.Find(NewGameStart.LoadAll(context.Data), NewGameStart.DefaultName);
        if (start is null) return;

        var record = context.Edit(start.Id);
        var location = FaceSession.Active is null ? Crossing.Start : FaceSession.Start;
        record.Bools["force start pos"] = true;
        record.Ints["start pos X"] = (int)Math.Round(location.X);
        record.Ints["start pos Z"] = (int)Math.Round(location.Y);
    }

    /// <summary>
    /// Report native persistent ids rather than the character table's reusable slots.
    /// </summary>
    static string Party(FaceGrid grid, ConsoleCommandContext input)
    {
        var ids = new System.Collections.Generic.List<ulong>();
        bool ready = true;
        foreach (var actor in input.Snapshot.Characters)
        {
            if (!actor.IsPlayer) continue;

            ids.Add(actor.LastingId.Value);
            if (actor.LastingId.IsNone || actor.InCombat || actor.Down || !actor.CarriedBy.IsNone || !actor.Carrying.IsNone) ready = false;
        }

        ids.Sort();
        return $"{grid.Face} {(ready && ids.Count > 0 ? "ready" : "busy")} {string.Join(",", ids)}";
    }

    /// <summary>
    /// Qualify the selected character's local handle and coordinates with the native world's face.
    /// </summary>
    static string Location(FaceGrid grid, ConsoleCommandContext input)
    {
        var point = input.Target;
        string who = "camera";
        if (input.Selected.Count > 0)
        {
            foreach (var actor in input.Snapshot.Characters)
            {
                if (actor.Id != input.Selected[0]) continue;

                var key = grid.Character(actor.Id);
                who = $"{key.Face}/c:{key.Id.Slot}.{key.Id.Generation}";
                point = actor.Position;
                break;
            }
        }

        var address = grid.Address(point);
        return FormattableString.Invariant($"{who} zone {address.Face}/{address.Zone.Local} X {address.X:F1} Z {address.Z:F1} height {address.Height:F1}");
    }

    /// <summary>
    /// Install the terrain, character, camera and capture hooks for this session.
    /// </summary>
    public void Initialize(ModContext context)
    {
        if (FaceSession.Active is { } grid)
        {
            context.AddConsoleCommand("planet-location", "planet-location", "Show the selected character or camera on the planet.",
                input => Location(grid, input));
            context.AddConsoleCommand("planet-party", "planet-party", "Show persistent party ids and travel readiness.",
                input => Party(grid, input));
            context.AddSystem("face", ctx => new FaceSession(grid, ctx), SystemAnchor.End);
            Orbit.Install(context);
            return;
        }

        if (Crossing.Enabled)
        {
            context.AddSystem("crossing", ctx => new CrossingSystem(ctx), SystemAnchor.End);
            if (Hybrid.Enabled) Vegetation.Install(context.Harmony);
            else context.AddFrame(new CrossingView(context.Terrain).Update);
            Orbit.Install(context);
            return;
        }

        if (Environment.GetEnvironmentVariable("MEITOU_CIRCUIT") is not { Length: > 0 } path) return;
        if (int.TryParse(Environment.GetEnvironmentVariable("MEITOU_CIRCUIT_STEPS"), out int count) && count > 0) Steps = count;

        var mode = Environment.GetEnvironmentVariable("MEITOU_CIRCUIT_PIPE") == "1" ? FileMode.Open : FileMode.CreateNew;
        s_output = File.Open(path, mode, FileAccess.Write, FileShare.Read);
        context.AddFrame(Observe);
        var h = context.Harmony;
        TerrainLateColour.Enabled = false;
        h.Patch(typeof(TerrainRenderer).GetMethod("Dispose")!, prefix: new HarmonyMethod(typeof(CircuitMod), nameof(Release)));
        h.Patch(typeof(TerrainStreamer).GetMethod("Update", [typeof(Vector3)])!,
            prefix: new HarmonyMethod(typeof(CircuitMod), nameof(Stream)));
        Hook(h, "Rendering.Terrain.TerrainShaders", "Native", typeof(Globe), nameof(Globe.Shader));
        h.Patch(typeof(TerrainQuadtree).GetMethod("Select")!, prefix: new HarmonyMethod(typeof(Globe), nameof(Globe.Select)));
        Hook(h, "Rendering.Characters.CharacterRenderer", "Turned", typeof(Journey), nameof(Journey.Lower));
        Hook(h, "Rendering.Frame.WorldFrame", "Draw", typeof(CircuitMod), nameof(Draw));
        Hook(h, "Host.WorldSync.CharacterFeed", "FillDrawList", typeof(Journey), nameof(Journey.Characters), true);
        Hook(h, "Host.WorldSync.CharacterFeed", "FillWorldDrawList", typeof(Journey), nameof(Journey.Characters), true);
        Hook(h, "Host.GameLoop", "DrawInterface", typeof(CircuitMod), nameof(ShowInterface));
        Hook(h, "Host.GameLoop", "DrawPointer", typeof(CircuitMod), nameof(ShowInterface));
        Hook(h, "Host.GameLoop", "DrawLoadingCover", typeof(CircuitMod), nameof(ShowInterface));
        Hook(h, "Host.GameLoop", "SavePictures", typeof(CircuitMod), nameof(Capture), true);
        if (typeof(WorldCamera).Assembly.GetType("Meitou.Game.Host.MetalGameLoop") is not null)
        {
            Hook(h, "Host.MetalGameLoop", "DrawOverlays", typeof(CircuitMod), nameof(ShowInterface));
            Hook(h, "Host.MetalGameLoop", "SavePictures", typeof(CircuitMod), nameof(CaptureMetal), true);
        }

        Console.WriteLine("PlanetCircuit ready");
    }

    /// <summary>
    /// Keep the normal camera through the game’s loading screen so the player and the starting town are resident.
    /// </summary>
    static void Observe(ModFrame frame)
    {
        var transitions = Member(Member(frame, "_host"), "Transitions");
        s_snapshot = frame.TitleOpen || (bool)Member(transitions, "Covered") ? null : frame.Snapshot;
    }

    /// <summary>
    /// Resolve private host types in the running game.
    /// </summary>
    internal static void Hook(Harmony h, string type, string method, Type owner, string name, bool after = false)
    {
        var target = AccessTools.Method(typeof(WorldCamera).Assembly.GetType("Meitou.Game." + type, true), method);
        var patch = new HarmonyMethod(owner, name);

        h.Patch(target, after ? null : patch, after ? patch : null);
    }

    /// <summary>
    /// Stream in source coordinates. The eye for the globe is in miniature and cannot index map textures.
    /// </summary>
    static void Stream(ref Vector3 eye)
    {
        if (!Journey.Active) return;

        var p = Journey.Position;
        eye = new Vector3((float)p.X, (float)p.Height, (float)p.Z);
    }

    /// <summary>
    /// Read the host's private scene and display references.
    /// </summary>
    internal static object Member(object instance, string name)
    {
        var type = instance.GetType();

        return AccessTools.Field(type, name)?.GetValue(instance) ?? AccessTools.Property(type, name)!.GetValue(instance)!;
    }

    /// <summary>
    /// Supply the planet camera only for drawing. Streaming and simulation keep the normal player camera.
    /// </summary>
    static void Draw(object gpu, object scene, ref WorldCamera camera, WorldRenderOptions render, int width, int height)
    {
        if (s_snapshot is null || !Journey.Begin(s_snapshot, scene, gpu)) return;

        if (s_original is null)
        {
            var terrain = Member(gpu, "Terrain");
            s_original = (IDisposable)Member(terrain, "_programs");
            Continents.Prepare((TerrainRenderer)terrain);
            var patched = Globe.Programs(s_original);
            AccessTools.Field(terrain.GetType(), "_programs").SetValue(terrain, patched);
        }

        s_size = (width, height);
        render.Water = false;
        render.Reflections = false;
        camera = Journey.Camera();
        s_drawn = true;
    }

    /// <summary>
    /// Release the retained programs alongside the cinematic programs.
    /// </summary>
    static void Release()
    {
        s_original?.Dispose();
        s_original = null;
        Continents.Release();
        Journey.Release();
    }

    /// <summary>
    /// Exclude the HUD and cursor from the movie.
    /// </summary>
    static bool ShowInterface() => !s_drawn;

    /// <summary>
    /// Record the game frame before the next present, stopping cleanly after a complete circuit.
    /// </summary>
    static void Capture(object __instance, GpuTexture picture, bool topDown, ref bool ____quit)
    {
        if (!s_drawn) return;
        s_drawn = false;
        if (Frame >= 0)
        {
            var ctx = (GpuContext)Member(Member(__instance, "_display"), "Context");
            s_output!.Write(FramebufferCapture.ReadPicture(ctx, picture, s_size.Width, s_size.Height, topDown));
        }

        Finish(ref ____quit);
    }

    /// <summary>
    /// Metal exposes its own top-down screenshot readback.
    /// </summary>
    static void CaptureMetal(object __instance, GpuTexture backbuffer, ref bool ____quit)
    {
        if (!s_drawn) return;
        s_drawn = false;
        if (Frame >= 0)
        {
            var read = AccessTools.Method(__instance.GetType(), "OpaquePixels");
            s_output!.Write((byte[])read.Invoke(null, [Member(__instance, "_ctx"), backbuffer])!);
        }

        Finish(ref ____quit);
    }

    /// <summary>
    /// Advance once per completed picture.
    /// </summary>
    static void Finish(ref bool quit)
    {
        if (Frame % 30 == 0) Console.WriteLine("PlanetCircuit frame " + Frame + " " + Journey.Position);
        if (++Frame <= Steps) return;

        s_output!.Dispose();
        quit = true;
    }
}
