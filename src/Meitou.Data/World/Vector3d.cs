using System.Numerics;

namespace Meitou.Data.World;

/// <summary>
/// A vector of doubles: plane arithmetic at world coordinates.
/// </summary>
public readonly record struct Vector3d(double X, double Y, double Z)
{
    /// <summary>
    /// The sum.
    /// </summary>
    public static Vector3d operator +(Vector3d a, Vector3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    /// <summary>
    /// The displacement from b to a.
    /// </summary>
    public static Vector3d operator -(Vector3d a, Vector3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    /// <summary>
    /// Euclidean length.
    /// </summary>
    public double Length => Math.Sqrt(Dot(this, this));

    /// <summary>
    /// Unit vector in this direction.
    /// </summary>
    public Vector3d Normalized()
    {
        double length = Length;
        if (!(length > 0) || !double.IsFinite(length)) throw new ArgumentException(nameof(length));

        return this / length;
    }

    /// <summary>
    /// The vector scaled.
    /// </summary>
    public static Vector3d operator *(Vector3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    /// <summary>
    /// The vector divided.
    /// </summary>
    public static Vector3d operator /(Vector3d a, double s) => new(a.X / s, a.Y / s, a.Z / s);

    /// <summary>
    /// The dot product.
    /// </summary>
    public static double Dot(Vector3d a, Vector3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    /// <summary>
    /// The cross product.
    /// </summary>
    public static Vector3d Cross(Vector3d a, Vector3d b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    /// <summary>
    /// As floats.
    /// </summary>
    public Vector3 ToVector3() => new((float)X, (float)Y, (float)Z);
}
