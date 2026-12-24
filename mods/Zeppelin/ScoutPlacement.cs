using System;
using System.Collections.Generic;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ragdolls;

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
        var walk = world.Walkability;
        pad = at;
        var turn = Matrix4x4.CreateRotationY(yaw);
        float high = float.NegativeInfinity;
        float low = float.PositiveInfinity;
        for (int x = -42; x <= 42; x += 14)
        {
            for (int z = -12; z <= 12; z += 12)
            {
                var p = at + Vector3.TransformNormal(new Vector3(x, 0, z), turn);
                float y = walk.TerrainHeight(p.X, p.Z);
                if (!float.IsFinite(y) || y <= WorldWater.Height || walk.AwaitsMesh(p.X, p.Z)) return false;

                low = Math.Min(low, y);
                high = Math.Max(high, y);
                if (high - low > 8) return false;
            }
        }

        pad.Y = high + 1;
        if (!Exit(walk, pad, yaw, false, out _) || !Exit(walk, pad, yaw, true, out _)) return false;

        var top = pad with { Y = Math.Max(at.Y, pad.Y) };
        return Clear(walk, pad, top, yaw);
    }

    /// <summary>
    /// Separate dismounts outside the door, on the terrain layer.
    /// </summary>
    internal static bool Exit(IWalkability walk, Vector3 pad, float yaw, bool gunner, out Vector3 p)
    {
        p = pad + Vector3.TransformNormal(new Vector3(gunner ? 1 : 16, 0, 29), Matrix4x4.CreateRotationY(yaw));
        float y = walk.TerrainHeight(p.X, p.Z);
        if (y <= WorldWater.Height || walk.AwaitsMesh(p.X, p.Z) || Math.Abs(y - pad.Y) > 10) return false;
        if (!walk.TryStand(p.X, p.Z, y, out float floor) || Math.Abs(y - floor) > 3) return false;

        p.Y = floor;
        return walk.InteriorNear(p, 1) is null;
    }

    /// <summary>
    /// Check the entire step and stop at missing collision data.
    /// </summary>
    internal bool Clear(IWalkability walk, Vector3 from, Vector3 to, float yaw, float turn = 0)
    {
        Unloaded = false;
        float middle = yaw + turn / 2;
        float sin = MathF.Abs(MathF.Sin(middle));
        float cos = MathF.Abs(MathF.Cos(middle));
        var min = Vector3.Min(from, to);
        var max = Vector3.Max(from, to);
        var hull = Extents(60, 19);
        var bag = Extents(83, 31);

        return Empty(walk, min - hull, max + hull + Vector3.UnitY * 37)
            && Empty(walk, min - bag + Vector3.UnitY * 32, max + bag + Vector3.UnitY * 95);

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
    bool Empty(IWalkability walk, Vector3 min, Vector3 max)
    {
        if (environment is null) return false;
        for (float x = min.X; x <= max.X; x += 10)
        {
            for (float z = min.Z; z <= max.Z; z += 10)
            {
                float y = walk.TerrainHeight(x, z);
                if (!float.IsFinite(y) || walk.AwaitsMesh(x, z))
                {
                    Unloaded = true;
                    return false;
                }

                if (y >= min.Y) return false;
            }
        }

        _triangles.Clear();
        if (!environment.Buildings(min, max, _triangles) || !environment.Roofs(min, max, _triangles)
            || !environment.Features(min, max, _triangles) || !environment.Foliage(min, max, _triangles))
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
