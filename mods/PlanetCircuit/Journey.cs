using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using HarmonyLib;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Terrain;
using Meitou.Simulation;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Planet;
using static PlanetCircuit.CircuitMod;

namespace PlanetCircuit;

/// <summary>
/// One tracked player from the game's new-game snapshot, with a separate surface position for this replay.
/// </summary>
internal static class Journey
{
    /// <summary>
    /// Keep the Wanderer at the original start for the camera-only reveal.
    /// </summary>
    static readonly bool Reveal = Environment.GetEnvironmentVariable("MEITOU_GLOBE_REVEAL") == "1";

    /// <summary>
    /// The presentation scale of the globe.
    /// </summary>
    internal const float Scale = 1f / 64;

    /// <summary>
    /// Centre in draw coordinates.
    /// </summary>
    internal static readonly Vector3 Centre = new(0, 8000, 0);

    /// <summary>
    /// The independent travelling population.
    /// </summary>
    static PlanetPopulation? s_world;

    /// <summary>
    /// Player identity across faces.
    /// </summary>
    static PlanetCharacter s_id;

    /// <summary>
    /// Full-resolution surface shared with the scripted traveller.
    /// </summary>
    static PlanetTerrain s_terrain = null!;

    /// <summary>
    /// The replay owns its Mars reader until the renderer closes.
    /// </summary>
    static TerrainHeightmap? s_mars;

    /// <summary>
    /// Close the replay reader.
    /// </summary>
    internal static void Release()
    {
        s_mars?.Dispose();
        s_mars = null;
        s_world = null;
    }

    /// <summary>
    /// Cumulative playback weights at regular arc intervals. Spend more time on land.
    /// </summary>
    static readonly double[] Timing = new double[6145];

    /// <summary>
    /// Distance already travelled along the route.
    /// </summary>
    static double s_distance;

    /// <summary>
    /// Player's rendered appearance from the character feed.
    /// </summary>
    static CharacterInstance? s_player;

    /// <summary>
    /// Whether a player has been bound for this session.
    /// </summary>
    internal static bool Active => s_world is not null;

    /// <summary>
    /// Current surface location.
    /// </summary>
    internal static SurfacePosition Position => s_world?[s_id].Position ?? default;

    /// <summary>
    /// Whether the current draw surface is water.
    /// </summary>
    static bool s_wet;

    /// <summary>
    /// Player facing in planet space.
    /// </summary>
    static Vector3 s_forward;

    /// <summary>
    /// Player's foot position in draw coordinates.
    /// </summary>
    static Vector3 s_foot;

    /// <summary>
    /// Start the great circle through The Hub. Orient its plane to intersect all six continents.
    /// </summary>
    internal static bool Begin(WorldSnapshot snapshot, object scene, object gpu)
    {
        if (s_world is not null) return true;
        var player = snapshot.Characters.FirstOrDefault(c => c.IsPlayer && c.Appearance is not null);
        if (player is null) return false;

        s_mars = Continents.OpenMars();
        s_terrain = Continents.Create((TerrainHeightmap)Member(scene, "Heightmap"), s_mars);
        s_world = new PlanetPopulation(s_terrain, new WorldSettings());
        s_world.Seed(new WorldSnapshot(snapshot.Tick, [player]));
        s_id = new PlanetCharacter(PlanetFace.PositiveY, player.Id);
        var basis = PlanetSurface.Frame(Position);
        var up = basis.Up;
        var normal = new Vector3d(1, -(up.X - .86 * up.Z) / up.Y, -.86);
        var dir = basis.Local(Vector3d.Cross(normal, up).Normalized());
        s_world.Move(s_id, 0, Math.Atan2(dir.X, dir.Z));
        if (!Reveal) Schedule(s_world[s_id], s_terrain);
        Console.WriteLine("PlanetCircuit player " + player.Id + " " + Position);
        Town(scene, (WorldObjectRenderer)Member(gpu, "Objects"));
        return true;
    }

    /// <summary>
    /// Stage the original settlement's exterior placements around the starting point.
    /// </summary>
    static void Town(object scene, WorldObjectRenderer objects)
    {
        var source = Member(scene, "Objects");
        var build = AccessTools.Method(source.GetType(), "BuildZone");
        var list = new List<PlacedMesh>();
        var zone = Position.Zone.Local;
        for (int x = zone.X - 1; x <= zone.X + 1; x++)
        for (int z = zone.Y - 1; z <= zone.Y + 1; z++)
        {
            var cell = build.Invoke(source, [new ZoneCoordinate(x, z)])!;
            foreach (var mesh in (List<PlacedMesh>)Member(cell, "Items"))
            {
                var m = mesh.Transform;
                var p = m.Translation;
                if (mesh.Interior || mesh.Contained || Math.Abs(p.X - Position.X) > 2304 || Math.Abs(p.Z - Position.Z) > 2304) continue;

                var at = new SurfacePosition(PlanetFace.PositiveY, p.X, p.Z, p.Y);
                m.Translation = default;
                m *= Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Tilt(at));
                m.Translation = Project(at);
                list.Add(mesh with { Transform = m, PlacementId = "circuit-" + mesh.PlacementId });
            }
        }

        objects.Isolated = "circuit-";
        objects.Staged = list;
        Console.WriteLine("PlanetCircuit exterior parts " + list.Count);
    }

    /// <summary>
    /// Align rigid objects with the home face.
    /// </summary>
    static Quaternion Tilt(SurfacePosition point)
    {
        var up = PlanetSurface.Direction(point).ToVector3();

        return Meitou.Data.SimRotation.RotationTo(Vector3.UnitY, up);
    }

    /// <summary>
    /// Render position including the game height.
    /// </summary>
    static Vector3 Project(SurfacePosition point) => Centre + point.Cartesian.ToVector3() * Scale;

    /// <summary>
    /// Meitou lowers the rig after scaling. The offset must follow the miniature world too.
    /// </summary>
    internal static void Lower(ref float lowering)
    {
        if (Active) lowering *= Scale;
    }

    /// <summary>
    /// Match the terrain shader's streamed height grid, coastal taper and water plane.
    /// </summary>
    static SurfacePosition Ground(SurfacePosition point) => point with { Height = s_terrain.TravelHeight(point) };

    /// <summary>
    /// Allocate time by sampling each interval on the same great circle as the traveller.
    /// </summary>
    static void Schedule(SurfaceMotion start, PlanetTerrain terrain)
    {
        double span = PlanetSurface.HalfCircumference * 2 / (Timing.Length - 1);
        for (int i = 1; i < Timing.Length; i++)
        {
            var sample = start.Advance((i - .5) * span).Position;
            double weight = terrain.Ground(sample) > WorldWater.Height ? 1 : .075;

            Timing[i] = Timing[i - 1] + weight;
        }
    }

    /// <summary>
    /// Interpolate within a weighted interval, with a short walk at each end.
    /// </summary>
    static double DistanceAt(int frame)
    {
        const double circuit = PlanetSurface.HalfCircumference * 2;
        int walk = Math.Min(120, Steps / 10);
        if (frame <= walk) return .84 * frame;
        if (frame >= Steps - walk) return circuit - .84 * (Steps - frame);

        double t = (frame - walk) / (double)(Steps - 2 * walk);
        const double ramp = .025;
        double edge = Math.Min(t, 1 - t);
        double eased = edge < ramp ? edge * edge / (2 * ramp) : edge - ramp / 2;
        double progress = eased / (1 - ramp);
        double at = (t < .5 ? progress : 1 - progress) * Timing[^1];
        int i = Array.BinarySearch(Timing, at);
        i = Math.Clamp(i < 0 ? ~i : i, 1, Timing.Length - 1);
        double fraction = (at - Timing[i - 1]) / (Timing[i] - Timing[i - 1]);

        return .84 * frame + (circuit - .84 * Steps) * ((i - 1 + fraction) / (Timing.Length - 1));
    }

    /// <summary>
    /// Advance the same resident even when a fast water crossing spans several steps.
    /// </summary>
    static void Advance()
    {
        double distance = DistanceAt(Math.Max(Frame, 0));
        var previous = Position.Face;
        while (distance > s_distance)
        {
            double step = Math.Min(48, distance - s_distance);
            s_world!.Move(s_id, step);
            s_distance += step;
        }

        if (previous != Position.Face) Console.WriteLine($"Crossing {Frame} {previous} -> {Position.Face} at {s_distance:F2}");
    }

    /// <summary>
    /// Follow the transported heading from a fixed distance behind the character.
    /// </summary>
    internal static WorldCamera Camera()
    {
        if (!Reveal) Advance();
        var state = s_world![s_id];
        var basis = PlanetSurface.Frame(Position);
        var up = basis.Up.ToVector3();
        s_forward = basis.Global(new(Math.Sin(state.Yaw), 0, Math.Cos(state.Yaw))).ToVector3();
        var side = Vector3.Cross(up, s_forward);
        var ground = Ground(Position);
        s_wet = ground.Height <= WorldWater.Height;
        s_foot = Project(ground);
        var at = s_foot + up * (8 * Scale);
        if (Reveal) return RevealCamera(at, up, side);

        var behind = state.Advance(-80).Position;
        float rise = (float)(Ground(behind).Height - ground.Height);
        float pitch = Math.Clamp(.31f + Math.Max(0, rise / 80), .31f, 1.45f);
        var back = Vector3.Normalize(up * MathF.Tan(pitch) - s_forward + side * .12f);
        return Look(at, back, up, 89 * Scale);
    }

    /// <summary>
    /// Ease in log distance, then centre on the globe while the eye arcs around it. Both ends use the same local ground target.
    /// </summary>
    static WorldCamera RevealCamera(Vector3 subject, Vector3 up, Vector3 side)
    {
        float t = Math.Clamp((float)Frame / Steps, 0, 1);
        float lift = Ease((Math.Min(t, 1 - t) - .055f) / .34f);
        float azimuth = .19f + 2.38f * Ease((t - .24f) / .52f);
        // Climb above the Hub roofs on departure. The return approaches from the open side.
        float climb = t < .5f ? Ease(lift / .20f) * (1 - Ease((lift - .24f) / .50f)) : 0;
        float pitch = .195f + .43f * lift + .76f * climb;
        float range = 54 * Scale * MathF.Pow(8700 / (54 * Scale), lift);
        var tangent = side * MathF.Sin(azimuth) - s_forward * MathF.Cos(azimuth);
        var eye = subject + (tangent * MathF.Cos(pitch) + up * MathF.Sin(pitch)) * range;
        var target = Vector3.Lerp(subject, Centre, Ease(range / 8300));
        var delta = eye - target;

        return Look(target, Vector3.Normalize(delta), up, delta.Length());
    }

    /// <summary>
    /// Smooth both ends of a camera interval.
    /// </summary>
    static float Ease(float t)
    {
        t = Math.Clamp(t, 0, 1);

        return t * t * (3 - 2 * t);
    }

    /// <summary>
    /// Align the camera with local radial up throughout the shot.
    /// </summary>
    internal static WorldCamera Look(Vector3 at, Vector3 back, Vector3 up, float distance)
    {
        var forward = -back;
        float roll = MathF.Atan2(Vector3.Dot(forward, Vector3.Cross(Vector3.UnitY, up)),
            up.Y - forward.Y * Vector3.Dot(forward, up));

        return new WorldCamera
        {
            Target = at, Distance = distance, Pitch = MathF.Asin(Math.Clamp(back.Y, -1, 1)),
            Yaw = MathF.Atan2(back.X, back.Z), Roll = roll, EyeClearance = 1
        };
    }

    /// <summary>
    /// Keep the actual character's mesh, clothes and gear. Pose it with game clips while travelling.
    /// </summary>
    internal static void Characters(CharacterDrawList list)
    {
        if (s_world is null) return;
        for (int i = list.Items.Count - 1; i >= 0; i--)
        {
            var c = list.Items[i];
            if (c.IsPlayer && !c.Hidden) s_player = c;
            if (c.IsPlayer || c.Hidden || Position.Face != PlanetFace.PositiveY || c.Anchor != null)
            {
                list.Items.RemoveAt(i);
                continue;
            }

            var p = c.Position;
            var at = Ground(new SurfacePosition(PlanetFace.PositiveY, p.X, p.Z));
            var rot = c.Rotation ?? Quaternion.CreateFromAxisAngle(Vector3.UnitY, c.Yaw);
            list.Items[i] = c with
            {
                World = null, Position = Project(at), Rotation = Quaternion.Concatenate(rot, Tilt(at)), Scale = c.Scale * Scale
            };
        }

        if (Frame == 0) Console.WriteLine("PlanetCircuit player look " + s_player?.Key);
        if (s_player is not { } actor) return;

        if (Reveal)
        {
            var rotation = actor.Rotation ?? Quaternion.CreateFromAxisAngle(Vector3.UnitY, actor.Yaw);
            list.Items.Add(actor with
            {
                World = null, Position = s_foot, Rotation = Quaternion.Concatenate(rotation, Tilt(Position)), Scale = actor.Scale * Scale,
                Hidden = false, FullRateAnimation = true
            });
            return;
        }

        float time = Math.Max(Frame, 0) / 30f;
        var up = PlanetSurface.Direction(Position).ToVector3();
        var right = Vector3.Cross(up, s_forward);
        var f = s_forward;
        var matrix = new Matrix4x4(right.X,right.Y,right.Z,0, up.X,up.Y,up.Z,0, f.X,f.Y,f.Z,0, 0,0,0,1);
        CharacterPose[] clips = s_wet
            ? [new("swim2", time, 1)]
            : [new(AnimationLayers.WalkLower, time, 1), new(AnimationLayers.WalkUpper, time, 1)];
        list.Items.Add(actor with
        {
            Position = s_wet ? s_foot - up * (7 * Scale) : s_foot,
            Rotation = Quaternion.CreateFromRotationMatrix(matrix), Scale = Scale,
            DrawDistanceScale = 1000, Hidden = false, FullRateAnimation = true, Poses = clips, Bones = null
        });
    }
}
