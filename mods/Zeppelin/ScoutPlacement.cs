using System;
using System.Collections.Generic;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ragdolls;
using Meitou.Simulation.Planet;

namespace Zeppelin;

/// <summary>
/// Check conservative boxes around its two rigid volumes.
/// </summary>
internal sealed class ScoutPlacement(IRagdollEnvironment? environment)
{
    /// <summary>
    /// World collision triangles reused on the simulation thread.
    /// </summary>
    readonly List<Vector3> _triangles = [];

    /// <summary>
    /// Current chart of the skids. A horizontal step commits this together with the pose.
    /// </summary>
    internal PlanetFace Face { get; set; }

    /// <summary>
    /// Ground under a sample, including the coastal taper on either side of an edge.
    /// </summary>
    internal float Ground(World world, float x, float z) => world.Planet is { } planet
        ? (float)planet.Terrain.Ground(PlanetSurface.Resolve(Face, x, z))
        : world.Walkability.TerrainHeight(x, z);

    /// <summary>
    /// Only the inland home chart uses the original level and its streaming gate.
    /// </summary>
    bool Home(World world, float x, float z) => world.Planet is null ||
        Face == PlanetFace.PositiveY && Math.Max(Math.Abs(x), Math.Abs(z)) <= WorldLayout.HalfWorldSize - PlanetTerrain.CoastWidth;

    /// <summary>
    /// Preview a local heading from the current chart.
    /// </summary>
    internal float CruiseHeight(World world, Vector3 at, Vector3 direction, float distance)
    {
        var start = new SurfacePosition(Face, at.X, at.Z, at.Y);
        return CruiseHeight(world, new SurfaceMotion(start, Math.Atan2(direction.X, direction.Z)), distance);
    }

    /// <summary>
    /// Plan a shallow climb along the actual flight arc. Reserve the final four seconds at full speed for easing out of the climb.
    /// </summary>
    internal float CruiseHeight(World world, SurfaceMotion course, float distance)
    {
        const int reach = 2592;
        const int interval = 36;
        const float clearance = 90;
        float height = WorldWater.Height + clearance;
        float end = Math.Min(reach, distance);

        for (float d = 0; ; d = Math.Min(d + interval, end))
        {
            float top = CorridorTop(world, course.Advance(d));
            height = Math.Max(height, top + clearance - Math.Max(0, d - 260) * 0.16f);
            if (d == end) return height;
        }
    }

    /// <summary>
    /// Resolve the cross-section in the chart reached by the route, including the ground on both sides of the basket.
    /// </summary>
    static float CorridorTop(World world, SurfaceMotion sample)
    {
        var planet = world.Planet!;
        var point = sample.Position;
        var centre = new Vector3((float)point.X, 0, (float)point.Z);
        var size = new Vector3(100, 100000, 100);
        float top = planet.Navigation.Canopy?.Top(point.Face, centre - size, centre + size) ?? float.NegativeInfinity;
        var side = new Vector3(MathF.Cos((float)sample.Yaw), 0, -MathF.Sin((float)sample.Yaw)) * 42;

        for (int i = -1; i <= 1; i++)
        {
            var p = centre + side * i;
            top = Math.Max(top, (float)planet.Terrain.Ground(PlanetSurface.Resolve(point.Face, p.X, p.Z)));
        }

        return top;
    }

    /// <summary>
    /// Search outward with the hatch facing the player.
    /// </summary>
    internal bool Find(World world, Vector3 at, out Vector3 position, out float yaw)
    {
        for (int i = 0; i < 32; i++)
        {
            yaw = i % 4 * MathF.PI / 2;
            var side = Vector3.TransformNormal(Vector3.UnitZ, Matrix4x4.CreateRotationY(yaw));
            var centre = at - side * (42 + i / 4 * 40);
            if (Landing(world, centre, yaw, out position)) return true;
        }

        position = default;
        yaw = 0;
        return false;
    }

    /// <summary>
    /// Require dry, even terrain, a passable exit, and no overhead obstruction on the way down.
    /// </summary>
    internal bool Landing(World world, Vector3 at, float yaw, out Vector3 pad)
    {
        pad = at;
        var turn = Matrix4x4.CreateRotationY(yaw);
        float high = float.NegativeInfinity;
        float low = float.PositiveInfinity;
        for (int x = -42; x <= 42; x += 14)
        {
            for (int z = -12; z <= 12; z += 12)
            {
                var p = at + Vector3.TransformNormal(new Vector3(x, 0, z), turn);
                float y = Ground(world, p.X, p.Z);
                if (!float.IsFinite(y) || y <= WorldWater.Height || Home(world, p.X, p.Z) && world.Walkability.AwaitsMesh(p.X, p.Z)) return false;

                low = Math.Min(low, y);
                high = Math.Max(high, y);
                if (high - low > 8) return false;
            }
        }

        pad.Y = high + 1;
        if (!Exit(world, pad, yaw, false, out _) || !Exit(world, pad, yaw, true, out _)) return false;

        var top = pad with { Y = Math.Max(at.Y, pad.Y) };
        return Clear(world, pad, top, yaw);
    }

    /// <summary>
    /// Separate dismounts outside the door, on the terrain layer.
    /// </summary>
    internal bool Exit(World world, Vector3 pad, float yaw, bool gunner, out Vector3 p)
    {
        p = pad + Vector3.TransformNormal(new Vector3(gunner ? 1 : 16, 0, 29), Matrix4x4.CreateRotationY(yaw));
        float y = Ground(world, p.X, p.Z);
        if (y <= WorldWater.Height || Home(world, p.X, p.Z) && world.Walkability.AwaitsMesh(p.X, p.Z) || Math.Abs(y - pad.Y) > 10) return false;
        IWalkability? walk = world.Walkability;
        if (world.Planet is { } planet)
        {
            var point = PlanetSurface.Resolve(Face, p.X, p.Z) with { Height = y };
            if (point.Face != Face || planet.Navigation.Canopy?.BlocksFoot(point, 3) == true) return false;

            walk = planet.Navigation.Floors(point);
            if (walk is null)
            {
                p.Y = y;
                return true;
            }
        }

        if (!walk.TryStand(p.X, p.Z, y, out float floor) || Math.Abs(y - floor) > 3) return false;

        p.Y = floor;
        return walk.InteriorNear(p, 1) is null;
    }

    /// <summary>
    /// Check the entire step and stop at missing collision data.
    /// </summary>
    internal bool Clear(World world, Vector3 from, Vector3 to, float yaw, float turn = 0)
    {
        Unloaded = false;
        float middle = yaw + turn / 2;
        float sin = MathF.Abs(MathF.Sin(middle));
        float cos = MathF.Abs(MathF.Cos(middle));
        var min = Vector3.Min(from, to);
        var max = Vector3.Max(from, to);
        var hull = Extents(60, 19);
        var bag = Extents(83, 31);

        return Empty(world, min - hull, max + hull + Vector3.UnitY * 37)
            && Empty(world, min - bag + Vector3.UnitY * 32, max + bag + Vector3.UnitY * 95);

        // No corner travels farther from its mid-turn position than its arc length.
        Vector3 Extents(float length, float width)
        {
            float margin = MathF.Sqrt(length * length + width * width) * MathF.Abs(turn) / 2;
            return new Vector3(length * cos + width * sin + margin, 0, length * sin + width * cos + margin);
        }
    }

    /// <summary>
    /// True when the last sweep was inconclusive. Missing geometry is never an impact.
    /// </summary>
    internal bool Unloaded { get; private set; }

    /// <summary>
    /// Bound triangle extents conservatively. The host streams nearby collision asynchronously.
    /// </summary>
    bool Empty(World world, Vector3 min, Vector3 max)
    {
        if (world.Planet?.Navigation.Canopy?.Top(Face, min, max) >= min.Y) return false;

        for (float x = min.X; x <= max.X; x += 10)
        {
            for (float z = min.Z; z <= max.Z; z += 10)
            {
                float y = Ground(world, x, z);
                if (!float.IsFinite(y) || Home(world, x, z) && world.Walkability.AwaitsMesh(x, z))
                {
                    Unloaded = true;
                    return false;
                }

                if (y >= min.Y) return false;
            }
        }

        bool home = Home(world, (min.X + max.X) / 2, (min.Z + max.Z) / 2);
        var geometry = home ? environment : world.Planet?.Navigation.Buildings(Face);
        if (geometry is null) return !home;

        _triangles.Clear();
        if (!geometry.Buildings(min, max, _triangles) || !geometry.Roofs(min, max, _triangles)
            || home && (!geometry.Features(min, max, _triangles) || !geometry.Foliage(min, max, _triangles)))
        {
            Unloaded = true;
            return false;
        }

        for (int i = 0; i < _triangles.Count; i += 3)
        {
            var a = _triangles[i];
            var b = _triangles[i + 1];
            var c = _triangles[i + 2];
            var lo = Vector3.Min(a, Vector3.Min(b, c));
            var hi = Vector3.Max(a, Vector3.Max(b, c));
            if (hi.X < min.X || lo.X > max.X || hi.Z < min.Z || lo.Z > max.Z) continue;
            if (hi.Y >= min.Y && lo.Y <= max.Y) return false;
        }

        return true;
    }
}
