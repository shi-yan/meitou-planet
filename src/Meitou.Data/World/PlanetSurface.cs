namespace Meitou.Data.World;

/// <summary>
/// Face numbers follow the globe prototype. The original map starts on +Y.
/// </summary>
public enum PlanetFace
{
    /// <summary>
    /// Home face.
    /// </summary>
    PositiveY,
    /// <summary>
    /// Opposite home.
    /// </summary>
    NegativeY,
    /// <summary>
    /// Home's +X neighbour.
    /// </summary>
    PositiveX,
    /// <summary>
    /// Home's -X neighbour.
    /// </summary>
    NegativeX,
    /// <summary>
    /// Home's +Z neighbour.
    /// </summary>
    PositiveZ,
    /// <summary>
    /// Home's -Z neighbour.
    /// </summary>
    NegativeZ
}

/// <summary>
/// A map address in game units. Height uses the original map datum, with sea at WorldWater.Height.
/// </summary>
public readonly record struct SurfacePosition(PlanetFace Face, double X, double Z, double Height = WorldWater.Height)
{
    /// <summary>
    /// The containing zone. A face owns its closed outer edge for sampling.
    /// </summary>
    public PlanetZone Zone
    {
        get
        {
            Validate();
            var zone = WorldLayout.ZoneOf(ZoneAxis(X), ZoneAxis(Z));
            const int last = WorldLayout.ZoneCount - 1;

            return new(Face, new(Math.Min(zone.X, last), Math.Min(zone.Y, last)));
        }
    }

    /// <summary>
    /// Resolve round-off at zone lines after projecting a point into a new chart. This affects only zone selection.
    /// </summary>
    static double ZoneAxis(double value)
    {
        double boundary = Math.Round(value / WorldLayout.ZoneSize) * WorldLayout.ZoneSize;

        return Math.Abs(value - boundary) <= 1e-8 ? boundary : value;
    }

    /// <summary>
    /// Reject addresses outside the closed chart before indexing a face or sampling its terrain.
    /// </summary>
    internal void Validate()
    {
        if (!Enum.IsDefined(Face)) throw new ArgumentOutOfRangeException(nameof(Face));
        if (!(Math.Abs(X) <= WorldLayout.HalfWorldSize)) throw new ArgumentOutOfRangeException(nameof(X));
        if (!(Math.Abs(Z) <= WorldLayout.HalfWorldSize)) throw new ArgumentOutOfRangeException(nameof(Z));
        if (!double.IsFinite(Height)) throw new ArgumentOutOfRangeException(nameof(Height));
    }

    /// <summary>
    /// Planet-centred position including elevation.
    /// </summary>
    public Vector3d Cartesian => PlanetSurface.Direction(this) * (PlanetSurface.Radius + Height - WorldWater.Height);
}

/// <summary>
/// The face distinguishes instances of the same source zone.
/// </summary>
public readonly record struct PlanetZone(PlanetFace Face, ZoneCoordinate Local)
{
    /// <summary>
    /// One cardinal step, folding the zone centre around the shared edge when it leaves a face.
    /// </summary>
    public PlanetZone Neighbour(int dx, int dz)
    {
        if (!Local.IsInsideGrid) throw new InvalidOperationException(nameof(Local));
        if ((long)dx * dx + (long)dz * dz != 1) throw new ArgumentException("Expected one cardinal step.");

        var next = new ZoneCoordinate(Local.X + dx, Local.Y + dz);
        if (next.IsInsideGrid) return new(Face, next);

        return PlanetSurface.AcrossEdge(this, dx, dz);
    }
}

/// <summary>
/// Orthonormal axes at a surface point. X follows increasing map X. Z completes the frame toward increasing map Z.
/// </summary>
public readonly record struct SurfaceFrame(Vector3d X, Vector3d Up, Vector3d Z)
{
    /// <summary>
    /// Express a planet-space displacement in local game axes.
    /// </summary>
    public Vector3d Local(Vector3d delta) => new(Vector3d.Dot(delta, X), Vector3d.Dot(delta, Up), Vector3d.Dot(delta, Z));

    /// <summary>
    /// Rotate a local vector into planet space.
    /// </summary>
    public Vector3d Global(Vector3d local) => X * local.X + Up * local.Y + Z * local.Z;
}

/// <summary>
/// Equiangular cube sphere. Each face spans a quarter of a great circle along its centre lines.
/// </summary>
public static class PlanetSurface
{
    /// <summary>
    /// Sea-level radius in game units.
    /// </summary>
    public const double Radius = HalfCircumference / Math.PI;

    /// <summary>
    /// Distance between opposite face centres.
    /// </summary>
    public const double HalfCircumference = WorldLayout.WorldSize * 2;

    /// <summary>
    /// Signed axes of the six map charts. The same basis defines projection, inversion and edge orientation.
    /// </summary>
    static readonly SurfaceFrame[] Faces =
    [
        new(new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)),
        new(new(1, 0, 0), new(0, -1, 0), new(0, 0, -1)),
        new(new(0, -1, 0), new(1, 0, 0), new(0, 0, 1)),
        new(new(0, 1, 0), new(-1, 0, 0), new(0, 0, 1)),
        new(new(1, 0, 0), new(0, 0, 1), new(0, -1, 0)),
        new(new(-1, 0, 0), new(0, 0, -1), new(0, -1, 0))
    ];

    /// <summary>
    /// Unit radial vector for a map point.
    /// </summary>
    public static Vector3d Direction(SurfacePosition point)
    {
        point.Validate();
        return Ray(point.Face, point.X, point.Z);
    }

    /// <summary>
    /// Extend a local pick over a chart boundary, preserving the exact coordinates of every pick within the chart.
    /// </summary>
    public static SurfacePosition Resolve(PlanetFace face, double x, double z)
    {
        if (!(Math.Max(Math.Abs(x), Math.Abs(z)) < WorldLayout.WorldSize)) throw new ArgumentOutOfRangeException(nameof(x));
        if (Math.Max(Math.Abs(x), Math.Abs(z)) <= WorldLayout.HalfWorldSize) return new(face, x, z);

        return FromCartesian(Ray(face, x, z) * Radius) with { Height = WorldWater.Height };
    }

    /// <summary>
    /// Unit ray of the extended equiangular chart up to its horizon.
    /// </summary>
    static Vector3d Ray(PlanetFace face, double x, double z)
    {
        var axes = Faces[(int)face];
        return axes.Global(new(StrictMath.TanPi(x / HalfCircumference), 1, StrictMath.TanPi(z / HalfCircumference))).Normalized();
    }

    /// <summary>
    /// Local orthogonal frame, correcting the skew of the chart away from the face centre.
    /// </summary>
    public static SurfaceFrame Frame(SurfacePosition point) => Frame(point.Face, Direction(point));

    /// <summary>
    /// Rotation taking local headings from the extended source chart into the destination frame at the same point.
    /// </summary>
    public static double ChartTurn(PlanetFace source, SurfacePosition destination)
    {
        var target = Frame(destination);
        var forward = target.Local(Frame(source, target.Up).Z);

        return StrictMath.Atan2(forward.X, forward.Z);
    }

    /// <summary>
    /// Tangent axes for a chart at a unit radial vector.
    /// </summary>
    static SurfaceFrame Frame(PlanetFace face, Vector3d up)
    {
        var z = Vector3d.Cross(Faces[(int)face].X, up).Normalized();

        return new(Vector3d.Cross(up, z), up, z);
    }

    /// <summary>
    /// Extend a chart just far enough to draw a rigid vehicle while its occupants straddle a seam.
    /// The returned coordinates are for display only and must never be stored as a surface address.
    /// </summary>
    public static bool TryView(PlanetFace view, SurfacePosition source, double margin, out Vector3d position, out double turn)
    {
        position = new(source.X, source.Height, source.Z);
        turn = 0;
        if (source.Face == view) return true;

        var local = Faces[(int)view].Local(Direction(source));
        if (local.Y <= 0) return false;

        double x = Chart(local.X, local.Y);
        double z = Chart(local.Z, local.Y);
        if (Math.Max(Math.Abs(x), Math.Abs(z)) > WorldLayout.HalfWorldSize + margin) return false;

        position = new(x, source.Height, z);
        turn = -ChartTurn(view, source);
        return true;
    }

    /// <summary>
    /// Inverse projection. Exact ties take the first face in enum order.
    /// </summary>
    public static SurfacePosition FromCartesian(Vector3d position)
    {
        var up = position.Normalized();
        var face = FaceOf(up);
        var local = Faces[(int)face].Local(up);

        return new(face, Chart(local.X, local.Y), Chart(local.Z, local.Y),
            position.Length - Radius + WorldWater.Height);
    }

    /// <summary>
    /// Signed map coordinate in game units.
    /// </summary>
    static double Chart(double axis, double normal) => StrictMath.Atan2Pi(axis, normal) * HalfCircumference;

    /// <summary>
    /// The outward normal most closely aligned with the direction.
    /// </summary>
    static PlanetFace FaceOf(Vector3d direction)
    {
        int best = 0;
        for (int i = 1; i < Faces.Length; i++)
        {
            if (Vector3d.Dot(direction, Faces[i].Up) > Vector3d.Dot(direction, Faces[best].Up)) best = i;
        }

        return (PlanetFace)best;
    }

    /// <summary>
    /// Fold a centre in doubled grid units. The old face normal points back towards the edge on the new face.
    /// </summary>
    internal static PlanetZone AcrossEdge(PlanetZone zone, int dx, int dz)
    {
        const int last = WorldLayout.ZoneCount - 1;
        var axes = Faces[(int)zone.Face];
        var face = FaceOf(axes.X * dx + axes.Z * dz);
        int x = dx == 0 ? 2 * zone.Local.X - last : 0;
        int z = dz == 0 ? 2 * zone.Local.Y - last : 0;
        var local = Faces[(int)face].Local(axes.Global(new(x, last, z)));

        return new(face, new(((int)local.X + last) / 2, ((int)local.Z + last) / 2));
    }

    /// <summary>
    /// Shortest sea-level arc, independent of altitude.
    /// </summary>
    public static double Distance(SurfacePosition a, SurfacePosition b)
    {
        var u = Direction(a);
        var v = Direction(b);

        return Radius * StrictMath.Atan2(Vector3d.Cross(u, v).Length, Vector3d.Dot(u, v));
    }
}
