using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// Carry the sky and ocean through the same rigid change of coordinates as the chase camera.
/// The default frame is the original world. A remote camera jump starts a fresh local frame.
/// </summary>
internal readonly record struct PlanetLightFrame(float Yaw, Vector2 Pivot, Vector2 WaveOrigin)
{
    /// <summary>
    /// Translate about the followed actor so every nearby wave keeps its phase when the camera turns.
    /// </summary>
    internal PlanetLightFrame Cross(PlanetFace from, SurfacePosition to, out float turn)
    {
        turn = 0;
        if (!PlanetSurface.TryView(from, to, 256, out var previous, out double angle)) return default;

        turn = -(float)angle;
        var origin = WavePoint(new((float)previous.X, (float)previous.Z));
        return new(MathF.IEEERemainder(Yaw + turn, MathF.Tau), new((float)to.X, (float)to.Z), origin);
    }

    /// <summary>
    /// Camera yaw is positive from Z towards X.
    /// </summary>
    internal Quaternion Rotation => Quaternion.CreateFromAxisAngle(Vector3.UnitY, Yaw);

    /// <summary>
    /// Preserve time of day, latitude and any staged lighting.
    /// </summary>
    internal Vector3 Sun(SkyClock clock, float hour) => Vector3.Transform(clock.SunDirection(hour), Rotation);

    /// <summary>
    /// Transform a position in the current chart into the ocean simulation's coordinates.
    /// </summary>
    internal Vector2 WavePoint(Vector2 point) => WaveOrigin + Vector2.Transform(point - Pivot, Matrix3x2.CreateRotation(Yaw));

    /// <summary>
    /// Return a simulated horizontal vector to the chart's axes.
    /// </summary>
    internal Vector2 ToView(Vector2 vector) => Vector2.TransformNormal(vector, Matrix3x2.CreateRotation(-Yaw));

    /// <summary>
    /// Map current coordinates into an earlier chart while its shoreline texture is still displayed.
    /// </summary>
    internal PlanetLightFrame RelativeTo(PlanetLightFrame previous)
    {
        if (this == previous) return default;

        var anchor = previous.Pivot + previous.ToView(WaveOrigin - previous.WaveOrigin);
        return new(Yaw - previous.Yaw, Pivot, anchor);
    }

    /// <summary>
    /// Two corresponding points for the water shader.
    /// </summary>
    internal Vector4 Anchor => new(Pivot, WaveOrigin.X, WaveOrigin.Y);

    /// <summary>
    /// The rotation columns are (cos, sin) and (-sin, cos).
    /// </summary>
    internal Vector2 Axes => new(MathF.Cos(Yaw), MathF.Sin(Yaw));
}
