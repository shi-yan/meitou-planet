using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Construction;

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
        var p = building.Position;
        var address = new SurfacePosition(building.Face, p.X, p.Z, p.Y);
        if (!PlanetSurface.TryView(view, address, Reach, out var at, out double angle)) return null;

        return building with
        {
            Position = new((float)at.X, p.Y, (float)at.Z),
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)angle) * building.Rotation
        };
    }

    /// <summary>
    /// Interpolate both ticks in the same frame. Reuse the local actors and copy only those projected through the boundary.
    /// </summary>
    internal static IEnumerable<CharacterSnapshot> Actors(WorldSnapshot source, PlanetFace view, bool crewOnly)
    {
        foreach (var actor in source.Characters)
        {
            if (actor.Face == view)
            {
                yield return actor;
                continue;
            }

            if (crewOnly && actor.HeldBy.IsNone) continue;
            var p = actor.Position;
            var address = new SurfacePosition(actor.Face, p.X, p.Z, p.Y);
            if (!PlanetSurface.TryView(view, address, crewOnly ? 128 : Reach, out var at, out double angle)) continue;

            var shown = actor.Copy();
            shown.Position = new((float)at.X, p.Y, (float)at.Z);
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
}
