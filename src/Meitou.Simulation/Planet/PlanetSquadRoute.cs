using Meitou.Data.World;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Planet;

/// <summary>
/// One group click can share the first local detour. A walker must be able to join on its own floor and continue towards its own goal.
/// </summary>
internal sealed class PlanetSquadRoute
{
    /// <summary>
    /// First successful inland walk in slot order. The final waypoint may be an intermediate point on a much longer walk.
    /// </summary>
    PlanetRoutes.Request _leader;

    /// <summary>
    /// Immutable after publication. Each member receives an independent queue.
    /// </summary>
    SurfacePosition[]? _points;

    /// <summary>
    /// A member can offer its own pending path until someone has published a detour.
    /// </summary>
    internal bool HasRoute => _points is not null;

    /// <summary>
    /// Only ordinary group movement can contribute a route. A new obstruction never replaces the plan of a member already walking.
    /// </summary>
    internal void Offer(PlanetRoutes.Request request, Queue<SurfacePosition> route)
    {
        if (_points is not null || !Eligible(request) || route.Count == 0) return;
        if (route.Any(point => !KenshiNavigation.Covers(point))) return;

        _leader = request;
        _points = route.ToArray();
    }

    /// <summary>
    /// Keep the native squad's minimum trip length and start and destination tolerances, measured on the sphere.
    /// </summary>
    static bool Eligible(PlanetRoutes.Request request) =>
        KenshiNavigation.Covers(request.Start) && KenshiNavigation.Covers(request.Goal)
        && PlanetSurface.Distance(request.Start, request.Goal) >= SquadRoute.StartReach;

    /// <summary>
    /// Join at the nearest remaining turn. Check every segment on the current mesh, including the member's own approach.
    /// </summary>
    internal Queue<SurfacePosition>? Join(PlanetNavigation navigation, PlanetRoutes.Request request)
    {
        if (_points is null || !Eligible(request)) return null;
        if (PlanetSurface.Distance(request.Start, _leader.Start) > SquadRoute.StartReach
            || PlanetSurface.Distance(request.Goal, _leader.Goal) > SquadRoute.GoalReach) return null;

        var end = _points[^1];
        if (PlanetSurface.Distance(end, request.Goal) >= PlanetSurface.Distance(request.Start, request.Goal)) return null;

        int first = 0;
        double best = double.PositiveInfinity;
        for (int i = 0; i < _points.Length; i++)
        {
            double distance = PlanetSurface.Distance(request.Start, _points[i]);
            if (distance >= best) continue;

            best = distance;
            first = i;
        }

        var from = request.Start;
        for (int i = first; i < _points.Length; i++)
        {
            var point = _points[i];
            if (navigation.Sweep(from, point, request.Radius, out double height) != PlanetNavigation.Passage.Clear) return null;
            if (height != point.Height) return null;

            from = point;
        }

        return new(_points[first..]);
    }
}
