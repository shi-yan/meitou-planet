using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Planet;

/// <summary>
/// Ballistics in the launch tangent frame. A bolt retains this frame even when its shooter moves or leaves the world.
/// </summary>
public static class SurfaceRay
{
    /// <summary>
    /// Map an address to horizontal arc offsets in the launch frame.
    /// </summary>
    public static Vector3 Project(SurfacePosition origin, SurfacePosition other)
    {
        double distance = PlanetSurface.Distance(origin, other);
        double yaw = SurfaceMotion.Towards(origin, other).Yaw;

        return new((float)origin.X + (float)(distance * StrictMath.Sin(yaw)), (float)other.Height,
            (float)origin.Z + (float)(distance * StrictMath.Cos(yaw)));
    }

    /// <summary>
    /// Inverse projection for a point on a local firing line.
    /// </summary>
    internal static SurfacePosition At(SurfacePosition origin, Vector3 point) => At(origin, PlanetSurface.Frame(origin), point);

    /// <summary>
    /// Use the same launch axes for the whole ray, including samples on another face.
    /// </summary>
    static SurfacePosition At(SurfacePosition origin, in SurfaceFrame frame, Vector3 point)
    {
        var delta = new Vector2(point.X - (float)origin.X, point.Z - (float)origin.Z);
        var ray = new SurfaceMotion(origin, StrictMath.Atan2(delta.X, delta.Y));
        return ray.Sample(frame, delta.Length()) with { Height = point.Y };
    }

    /// <summary>
    /// Walk the terrain under a shot, stopping at an unloaded zone or an occluding wall.
    /// </summary>
    internal static float Hit(PlanetSpace planet, SurfacePosition origin, Vector3 from, Vector3 step, float spacing,
        out bool building, out bool ready)
    {
        building = false;
        ready = true;
        int count = Math.Max(1, (int)MathF.Ceiling(step.Length() / spacing));
        var frame = PlanetSurface.Frame(origin);
        var previous = At(origin, frame, from);
        for (int i = 1; i <= count; i++)
        {
            float t = (float)i / count;
            var point = At(origin, frame, from + step * t);
            if (planet.LoadedZones is { } loaded && !loaded.Contains(point.Zone))
            {
                ready = false;
                return t;
            }

            building = planet.Navigation.WallBetween(previous, point, 0);
            if (building || point.Height <= planet.Terrain.RayHeight(point)) return t;

            previous = point;
        }

        return -1;
    }
}
