using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Planet;

namespace Meitou.Game.Host;

/// <summary>
/// Display poses in the extended terrain chart. Only confirmed build commands travel in the inverse direction.
/// </summary>
internal static class PlanetDisplay
{
    /// <summary>
    /// Three zone rows cover the half width of the finest gameplay window. Normal draw and shadow culls still apply.
    /// </summary>
    internal const int Reach = 3 * WorldLayout.ZoneSize;

    /// <summary>
    /// Resolve each piece separately so a long wall line can straddle an edge. Leave invalid coordinates to the placement validator.
    /// </summary>
    internal static PlannedBuilding Resolve(PlanetFace view, PlannedBuilding plan)
    {
        var p = plan.Position;
        if (!(Math.Max(Math.Abs(p.X), Math.Abs(p.Z)) < WorldLayout.WorldSize)) return plan with { Face = view };

        var owner = PlanetSurface.Resolve(view, p.X, p.Z);
        if (owner.Face == view) return plan with { Face = view };

        return plan with
        {
            Face = owner.Face,
            Position = new((float)owner.X, p.Y, (float)owner.Z),
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)PlanetSurface.ChartTurn(view, owner)) * plan.Rotation
        };
    }

    /// <summary>
    /// Return a render placement in the view chart without changing the building's owning address.
    /// </summary>
    internal static BuildingSnapshot? Project(PlanetFace view, BuildingSnapshot building)
    {
        if (!BuildingChart.Project(view, building.Face, building.Position, building.Rotation, Reach, out var at, out var rotation)) return null;

        return building with { Position = at, Rotation = rotation };
    }

    /// <summary>
    /// Interpolate both ticks in the same frame. Reuse the local actors and copy only those projected through the boundary.
    /// </summary>
    internal static IEnumerable<CharacterSnapshot> Actors(WorldSnapshot source, PlanetFace view, bool interactive)
    {
        foreach (var actor in source.Characters)
        {
            // A standing patient can need treatment across the edge before the medic changes charts.
            if (actor.Face != view && interactive && actor.HeldBy.IsNone && !actor.Down &&
                actor.Body is not ({ NeedsAid: true } or { NeedsSplint: true })) continue;

            var p = actor.Position;
            var address = new SurfacePosition(actor.Face, p.X, p.Z, p.Y);
            if (!PlanetSurface.TryView(view, address, interactive ? 128 : Reach, out var at, out double angle)) continue;

            var position = at.ToVector3();
            if (!actor.HeldBy.IsNone) position = Station(source, view, actor, position);
            if (actor.Face == view && position == p)
            {
                yield return actor;
                continue;
            }

            var shown = actor.Copy();
            shown.Position = position;
            shown.Yaw += (float)angle;
            shown.DrawYaw += (float)angle;
            if (shown.DrawnPose is { } pose)
            {
                var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)angle);
                shown.DrawnPose = new(shown.Position + Vector3.Transform(pose.Position - p, turn), turn * pose.Rotation);
            }

            yield return shown;
        }
    }

    /// <summary>
    /// Use the carrier's projected origin even for an occupant already in the view chart when the other end of the hull has crossed.
    /// </summary>
    static Vector3 Station(WorldSnapshot source, PlanetFace view, CharacterSnapshot actor, Vector3 fallback)
    {
        foreach (var extra in source.Extras)
        {
            if (extra is not PlanetCarrierSnapshot hull || hull.Carrier != actor.HeldBy) continue;
            if (actor.Face == view && hull.Face == view) return fallback;

            foreach (var seat in hull.Stations)
            {
                if (seat.Occupant == actor.Id && hull.TryPose(view, out var origin, out var yaw))
                    return origin + PlanetCarrierSnapshot.Offset(seat.Local, yaw);
            }
        }

        return fallback;
    }
}
