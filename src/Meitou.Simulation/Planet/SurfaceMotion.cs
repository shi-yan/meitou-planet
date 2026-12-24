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
    internal static SurfaceMotion Towards(SurfacePosition start, SurfacePosition target, double fallback = 0)
    {
        var local = PlanetSurface.Frame(start).Local(PlanetSurface.Direction(target));
        return new(start, local.X == 0 && local.Z == 0 ? fallback : StrictMath.Atan2(local.X, local.Z));
    }

    /// <summary>
    /// Follow the current great circle. Rotate the heading with the radius, then express it in the destination frame.
    /// </summary>
    public SurfaceMotion Advance(double distance)
    {
        if (!double.IsFinite(distance)) throw new ArgumentOutOfRangeException(nameof(distance));
        if (distance == 0) return this;

        var frame = PlanetSurface.Frame(Position);
        // Preserve exact cardinal directions on zone boundaries, even after a face reverses an axis.
        double headingPi = Yaw / Math.PI;
        double x = StrictMath.SinPi(headingPi);
        double z = StrictMath.CosPi(headingPi);
        var forward = frame.X * x + frame.Z * z;
        double arcPi = distance / PlanetSurface.HalfCircumference;
        double sin = StrictMath.SinPi(arcPi);
        double cos = StrictMath.CosPi(arcPi);
        var up = frame.Up * cos + forward * sin;
        var next = PlanetSurface.FromCartesian(up * PlanetSurface.Radius) with { Height = Position.Height };
        var heading = PlanetSurface.Frame(next).Local(forward * cos - frame.Up * sin);

        return new(next, StrictMath.Atan2(heading.X, heading.Z));
    }
}
