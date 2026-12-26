using Meitou.Data.World;

namespace Meitou.Simulation.Planet;

/// <summary>
/// An impassable minor great-circle arc, optionally thickened. A zero-length arc is a round obstacle.
/// All geometry lives on the unit sphere, so a wall has the same footprint from either chart.
/// </summary>
public sealed class PlanetWall
{
    /// <summary>
    /// Endpoints and unit plane normal, zero for a point.
    /// </summary>
    readonly Arc _arc;

    /// <summary>
    /// Additional clearance in sea-level units.
    /// </summary>
    readonly double _radius;

    /// <summary>
    /// An antipodal pair cannot specify a unique wall.
    /// </summary>
    public PlanetWall(SurfacePosition start, SurfacePosition end, double radius = 0)
    {
        if (!(radius >= 0 && radius < PlanetSurface.HalfCircumference / 2)) throw new ArgumentOutOfRangeException(nameof(radius));

        _arc = new(PlanetSurface.Direction(start), PlanetSurface.Direction(end));
        _radius = radius;
    }

    /// <summary>
    /// Nonintersecting minor arcs achieve their minimum separation at an endpoint of at least one of them.
    /// </summary>
    internal bool Blocks(Arc step, double footprint)
    {
        var axis = Vector3d.Cross(_arc.Normal, step.Normal);
        if (axis.Length > 0 && (Crosses(axis) || Crosses(axis * -1))) return true;

        double chord = Arc.UnitChord(_radius + footprint);
        return _arc.Near(step.A, chord) || _arc.Near(step.B, chord) || step.Near(_arc.A, chord) || step.Near(_arc.B, chord);

        bool Crosses(Vector3d point) => _arc.Contains(point) && step.Contains(point);
    }

    /// <summary>
    /// Oriented spherical segment. Use chord distances to retain precision at walking scales.
    /// </summary>
    internal readonly struct Arc
    {
        /// <summary>
        /// Unit sphere chord subtending a sea-level arc.
        /// </summary>
        internal static double UnitChord(double length) => 2 * StrictMath.Sin(length / (2 * PlanetSurface.Radius));

        /// <summary>
        /// Unit vectors for the endpoints and oriented great-circle pole.
        /// </summary>
        internal readonly Vector3d A, B, Normal;

        /// <summary>
        /// Nearly coincident endpoints represent a point.
        /// </summary>
        internal Arc(Vector3d a, Vector3d b)
        {
            A = a;
            B = b;
            var normal = Vector3d.Cross(a, b);
            if (normal.Length < 1e-14 && Vector3d.Dot(a, b) < 0) throw new ArgumentException(nameof(b));

            Normal = normal.Length < 1e-14 ? default : normal.Normalized();
        }

        /// <summary>
        /// Test an in-plane direction against the endpoints.
        /// </summary>
        internal bool Contains(Vector3d p) =>
            Vector3d.Dot(Vector3d.Cross(A, p), Normal) >= 0 && Vector3d.Dot(Vector3d.Cross(p, B), Normal) >= 0;

        /// <summary>
        /// The closest point is an endpoint or the normalized projection onto the great-circle plane.
        /// </summary>
        internal bool Near(Vector3d p, double chord)
        {
            if ((p - A).Length <= chord || (p - B).Length <= chord) return true;
            if (Normal == default) return false;

            var projected = p - Normal * Vector3d.Dot(p, Normal);
            return projected.Length > 0 && Contains(projected) && (projected.Normalized() - p).Length <= chord;
        }
    }
}
