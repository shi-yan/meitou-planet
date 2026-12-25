using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// Distant ground is sampled along rays from the camera target's tangent plane. At a shared edge, the camera turn maps the two tangent bases
/// onto one another, unlike the skewed chart grids. The nearest half zone retains exact gameplay coordinates.
/// </summary>
internal readonly record struct PlanetHorizon(Vector4 Pivot, Vector4 X, Vector4 Z, float MeshWeight)
{
    /// <summary>
    /// Reach the tangent plane within a zone. A wider transition straddles the first offshore cliffs.
    /// </summary>
    const float Detail = WorldLayout.ZoneSize * 0.5f;

    /// <summary>
    /// Work in the current chart's own axes (the +Y basis). Normalize the ray to a unit chart normal.
    /// Scale the tangent axes by the same divisor to preserve distances in the tangent plane.
    /// </summary>
    internal static PlanetHorizon At(Vector3 target)
    {
        const int edge = WorldLayout.HalfWorldSize;
        var centre = Vector2.Clamp(new(target.X, target.Z), new(-edge), new(edge));
        float inland = edge - Math.Max(Math.Abs(centre.X), Math.Abs(centre.Y));
        float weight = 1 - Math.Clamp(inland / (8 * WorldLayout.ZoneSize), 0, 1);

        // Fade chart-space meshes down to the detail radius before the ground beneath them starts moving.
        float meshWeight = Math.Clamp(9 - inland / WorldLayout.ZoneSize, 0, 1);
        if (meshWeight == 0) return default;

        var frame = PlanetSurface.Frame(new(PlanetFace.PositiveY, centre.X, centre.Y));
        double scale = 1 / frame.Up.Y;
        var ray = frame.Up * scale;

        return new(new(centre, weight, Detail),
            new((frame.X * scale).ToVector3(), (float)ray.X),
            new((frame.Z * scale).ToVector3(), (float)ray.Z), meshWeight);
    }

    /// <summary>
    /// Meshes retain their chart positions. Allow for the distance from the eye to the centre of the unprojected area.
    /// </summary>
    internal float MeshRange(float range, Vector3 eye)
    {
        if (MeshWeight == 0) return range;

        float offset = Vector2.Distance(new(eye.X, eye.Z), new(Pivot.X, Pivot.Y));
        float limit = Math.Max(Detail - offset, 0);
        return float.Lerp(range, Math.Min(limit, range), MeshWeight);
    }

    /// <summary>
    /// The chart's height pyramid cannot reject a distant patch sampling another part of the grid.
    /// </summary>
    internal void Expand(ref Vector3 min, ref Vector3 max)
    {
        if (Pivot.Z == 0) return;

        float x = Math.Max(Math.Abs(min.X - Pivot.X), Math.Abs(max.X - Pivot.X));
        float z = Math.Max(Math.Abs(min.Z - Pivot.Y), Math.Abs(max.Z - Pivot.Y));
        if (x * x + z * z <= Detail * Detail) return;

        min.Y = 0;
        max.Y = WorldLayout.MaxHeight;
    }
}
