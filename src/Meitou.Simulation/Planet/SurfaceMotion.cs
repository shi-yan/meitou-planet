using Meitou.Data.World;

namespace Meitou.Simulation.Planet;

/// <summary>
/// Surface motion with yaw measured from local +Z towards +X, in radians. Travel distances use the sea-level sphere.
/// </summary>
public readonly record struct SurfaceMotion(SurfacePosition Position, double Yaw)
{
    /// <summary>
    /// Aim along the shorter arc, retaining the supplied heading when the destination has no tangent direction.
    /// </summary>
    public static SurfaceMotion Towards(SurfacePosition start, SurfacePosition target, double fallback = 0) =>
        Towards(start, PlanetSurface.Frame(start), target, fallback);

    /// <summary>
    /// Aim from an existing tangent frame at the start of a sampled arc.
    /// </summary>
    internal static SurfaceMotion Towards(SurfacePosition start, in SurfaceFrame frame, SurfacePosition target, double fallback = 0)
    {
        var local = frame.Local(PlanetSurface.Direction(target));
        return new(start, local.X == 0 && local.Z == 0 ? fallback : StrictMath.Atan2(local.X, local.Z));
    }

    /// <summary>
    /// Follow the current great circle. Rotate the heading with the radius, then express it in the destination frame.
    /// </summary>
    public SurfaceMotion Advance(double distance)
    {
        if (!double.IsFinite(distance)) throw new ArgumentOutOfRangeException(nameof(distance));
        if (distance == 0) return this;

        var next = Project(PlanetSurface.Frame(Position), distance, out var tangent);
        var heading = PlanetSurface.Frame(next).Local(tangent);

        return new(next, StrictMath.Atan2(heading.X, heading.Z));
    }

    /// <summary>
    /// Sample an arc without building the destination frame or resolving its heading. All samples share the frame at Position.
    /// </summary>
    internal SurfacePosition Sample(in SurfaceFrame frame, double distance)
    {
        if (!double.IsFinite(distance)) throw new ArgumentOutOfRangeException(nameof(distance));

        return distance == 0 ? Position : Project(frame, distance, out _);
    }

    /// <summary>
    /// Rotate the radius and forward vector together in the great-circle plane.
    /// </summary>
    SurfacePosition Project(in SurfaceFrame frame, double distance, out Vector3d tangent)
    {
        // Preserve exact cardinal directions on zone boundaries, even after a face reverses an axis.
        double headingPi = Yaw / Math.PI;
        double x = StrictMath.SinPi(headingPi);
        double z = StrictMath.CosPi(headingPi);
        var forward = frame.X * x + frame.Z * z;
        double arcPi = distance / PlanetSurface.HalfCircumference;
        double sin = StrictMath.SinPi(arcPi);
        double cos = StrictMath.CosPi(arcPi);
        var up = frame.Up * cos + forward * sin;
        tangent = forward * cos - frame.Up * sin;

        return PlanetSurface.FromCartesian(up * PlanetSurface.Radius) with { Height = Position.Height };
    }
}
