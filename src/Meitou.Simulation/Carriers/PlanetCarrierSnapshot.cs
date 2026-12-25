using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Carriers;

/// <summary>
/// An occupied station in the carrier's model coordinates. The first station anchors the carrier when it crosses before its occupants.
/// </summary>
public readonly record struct CarrierStation(CharacterId Occupant, Vector3 Local);

/// <summary>
/// A snapshot extra for a rigid carrier spanning planetary charts. Transform the hull once and rotate its station offsets without chart shear.
/// </summary>
public abstract record PlanetCarrierSnapshot(Vector3 Position, float Yaw, PlanetFace Face)
{
    /// <summary>
    /// Only characters held by this carrier use its station positions.
    /// </summary>
    public CarrierId Carrier { get; init; }

    /// <summary>
    /// Published with the hull pose, in anchor order.
    /// </summary>
    public IReadOnlyList<CarrierStation> Stations { get; init; } = [];

    /// <summary>
    /// A rigid pose for the current view. Preserve the tracked station's position when the hull crosses first.
    /// </summary>
    public bool TryPose(PlanetFace view, out Vector3 origin, out float yaw)
    {
        origin = Position;
        yaw = Yaw;
        if (view == Face) return true;

        var address = new SurfacePosition(Face, Position.X, Position.Z, Position.Y);
        if (!PlanetSurface.TryView(view, address, 128, out var local, out var turn)) return false;

        origin = local.ToVector3();
        yaw += (float)turn;
        if (Stations.Count == 0) return true;

        var anchor = Stations[0].Local;
        var at = Position + Offset(anchor, Yaw);
        var point = PlanetSurface.Resolve(Face, at.X, at.Z);
        if (point.Face == view) origin = new Vector3((float)point.X, at.Y, (float)point.Z) - Offset(anchor, yaw);

        return true;
    }

    /// <summary>
    /// Model-space marker rotated into the chosen chart.
    /// </summary>
    public static Vector3 Offset(Vector3 local, float yaw) => Vector3.TransformNormal(local, Matrix4x4.CreateRotationY(yaw));
}
