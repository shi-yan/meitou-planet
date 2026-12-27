using Meitou.Data.World;
using Meitou.Simulation.Navigation;
using static Meitou.Simulation.Planet.PlanetNavigation;

namespace Meitou.Simulation.Planet;

/// <summary>
/// Bounded A* on the tangent plane at an obstruction. Project lattice nodes onto the sphere before testing any edge.
/// </summary>
internal sealed class PlanetDetour(PlanetNavigation navigation, SurfacePosition start, double radius, bool fine = false)
{
    /// <summary>
    /// Bound work for an enclosed actor across all slices.
    /// </summary>
    internal const int Budget = 1024;

    /// <summary>
    /// Half a heightmap sample per lattice step.
    /// </summary>
    const int Spacing = WorldLayout.SampleSpacing / 2;

    /// <summary>
    /// Aim beyond nearby corners where the walker could otherwise keep circling the same turn.
    /// </summary>
    internal const int TurnReach = 8 * Spacing;

    /// <summary>
    /// The ridge approach in PlanetRaidTests needs more than 1,024 polygon expansions to reach the gate from below.
    /// </summary>
    const int CorridorBudget = 2048;

    /// <summary>
    /// Bound the length of each candidate sweep, including a corridor corner several tiles away.
    /// </summary>
    const int Horizon = 16 * Spacing;

    /// <summary>
    /// Look ahead four local horizons for an explicit travel order.
    /// </summary>
    internal const int MaxLeg = 4 * Horizon;

    /// <summary>
    /// Search a wider area around a ridge before trying the narrow grid for doors.
    /// </summary>
    int _spacing = Spacing;

    /// <summary>
    /// Coordinates are relative to the starting frame, independent of chart orientation.
    /// </summary>
    readonly record struct Cell(int X, int Z);

    /// <summary>
    /// Shortest known route to a cell.
    /// </summary>
    sealed record Node(Cell Cell, SurfacePosition Point, double Cost, Node? Previous);

    /// <summary>
    /// Stable insertion order breaks ties.
    /// </summary>
    readonly PriorityQueue<Node, (double Estimate, int Serial)> _open = new();

    /// <summary>
    /// Cheapest arrival at each lattice point.
    /// </summary>
    readonly Dictionary<Cell, Node> _best = [];

    /// <summary>
    /// Keep tie breaks and the total pop limit independent of the number of worker slices.
    /// </summary>
    int _serial, _popped;

    /// <summary>
    /// More work remains on the same lattice.
    /// </summary>
    internal bool More => _popped < Budget && _open.Count != 0;

    /// <summary>
    /// A coarse grid can miss a narrow opening. Once its frontier empties, try half spacing if more than half the budget remains.
    /// Keep the pop count and the footprint of previously visited zones across both attempts.
    /// </summary>
    internal bool RetryTightSpace()
    {
        if (fine || Pending || !Inland || More || _popped >= Budget / 2) return false;

        fine = true;
        _best.Clear();
        return true;
    }

    /// <summary>
    /// Conservatively bound all earlier sweep endpoints before resuming against a new mesh snapshot.
    /// </summary>
    bool _local = true;

    /// <summary>
    /// The central zone and its eight neighbours enclose arcs with endpoints less than half a zone from the start.
    /// A longer detour restarts on any publication.
    /// </summary>
    internal bool Changed(NavWorld before, NavWorld after)
    {
        if (!_local) return true;

        var centre = start.Zone.Local;
        for (int dx = -1; dx <= 1; dx++)
        for (int dz = -1; dz <= 1; dz++)
        {
            var zone = new ZoneCoordinate(centre.X + dx, centre.Y + dz);
            if (before.StampOf(zone) != after.StampOf(zone)) return true;
        }

        return false;
    }

    /// <summary>
    /// Project each candidate relative to this fixed frame, including candidates beyond an edge.
    /// </summary>
    readonly SurfaceFrame _frame = PlanetSurface.Frame(start);

    /// <summary>
    /// An incomplete search at a streaming boundary must not consume the move order.
    /// </summary>
    internal bool Pending { get; private set; }

    /// <summary>
    /// Only an inland search depends exclusively on the home mesh, doors and static walls.
    /// </summary>
    internal bool Inland { get; private set; } = KenshiNavigation.Covers(start);

    /// <summary>
    /// Record missing terrain even when another candidate may still give a complete path.
    /// </summary>
    Passage Check(SurfacePosition from, SurfacePosition to)
    {
        Inland = Inland && KenshiNavigation.Covers(to);
        var result = navigation.Sweep(from, to, radius);
        if (result == Passage.Pending) Pending = true;

        return result;
    }

    /// <summary>
    /// A clear destination and its native corridor are resolved on the simulation thread before any worker search.
    /// </summary>
    internal readonly record struct Grid(SurfacePosition Target, bool Clear, bool Intermediate = false);

    /// <summary>
    /// A distant map click has no required local endpoint. Look ahead before walking into a wall or down a dead end.
    /// Prefer a clear forward arc, then a turn on the side the walker is already taking around a ridge.
    /// </summary>
    internal Queue<SurfacePosition>? Travel(SurfacePosition goal, double heading, Queue<SurfacePosition>? trail)
    {
        var aim = SurfaceMotion.Towards(start, _frame, goal, heading);
        int side = StrictMath.Sin(heading - aim.Yaw) < 0 ? -1 : 1;
        var ahead = navigation.Destination(start, aim.Sample(_frame, MaxLeg));
        var direct = Check(start, ahead);

        // An unpublished neighbour is not a cliff. Strides can approach its boundary and wait there for streaming.
        if (direct == Passage.Pending) return new([ahead]);

        var recent = trail?.Select(p => PlanetSurface.Direction(p) * PlanetSurface.Radius).ToArray() ?? [];
        bool clear = Outside(ahead) && Penalty(ahead, recent) == 0;
        if (clear && direct == Passage.Clear) return new([ahead]);

        clear = clear && Check(ahead, ahead) == Passage.Clear;
        if (clear && Corridor(ahead) is { } path) return path;

        _spacing = TurnReach;
        var grid = new Grid(ahead, clear);
        var route = Find(grid, null) ?? Exit(aim.Yaw, side, recent);
        if (route is not null || More || _popped >= Budget / 2) return route;

        _spacing = Spacing;
        _best.Clear();
        route = Find(grid, null) ?? Exit(aim.Yaw, side, recent);
        if (route is null && RetryTightSpace()) route = Find(grid, null) ?? Exit(aim.Yaw, side, recent);
        return route;
    }

    /// <summary>
    /// Repeated visits increase the cost of turning back. Chord distances stay continuous at chart seams.
    /// </summary>
    static double Penalty(SurfacePosition point, Vector3d[] recent)
    {
        var position = PlanetSurface.Direction(point) * PlanetSurface.Radius;
        double cost = 0;
        foreach (var previous in recent) cost += Math.Max(0, MaxLeg - (position - previous).Length);

        return cost;
    }

    /// <summary>
    /// Mesh interiors can be above a traversable patch of terrain at the same coordinates.
    /// </summary>
    bool Outside(SurfacePosition point) =>
        navigation.Mesh(point)?.Walk.InteriorNear(new((float)point.X, (float)point.Height, (float)point.Z), (float)radius) is null;

    /// <summary>
    /// When the direct sample is unreachable, choose a reachable outdoor turn. Prefer progress along the obstacle to reversing.
    /// </summary>
    Queue<SurfacePosition>? Exit(double yaw, int side, Vector3d[] recent)
    {
        Node? best = null;
        double score = double.NegativeInfinity;
        double x = StrictMath.Sin(yaw), z = StrictMath.Cos(yaw);
        foreach (var node in _best.Values)
        {
            if (node.Previous is null || PlanetSurface.Distance(start, node.Point) < TurnReach / 2) continue;

            double forward = x * node.Cell.X + z * node.Cell.Z;
            double lateral = side * (z * node.Cell.X - x * node.Cell.Z);
            double value = (forward + lateral * 0.6) * _spacing - 2 * Penalty(node.Point, recent);
            if (value <= score || !Outside(node.Point)) continue;

            best = node;
            score = value;
        }

        return best?.Previous is { } parent ? Trace(parent, best.Point) : null;
    }

    /// <summary>
    /// Rejoin the original arc locally so distant orders do not cause continent-wide terrain reads.
    /// </summary>
    internal Queue<SurfacePosition>? Prepare(SurfacePosition goal, bool canStopShort, out Grid? grid, bool guide = false)
    {
        grid = null;
        var aim = SurfaceMotion.Towards(start, _frame, goal);
        double distance = PlanetSurface.Distance(start, goal);
        if (guide && distance > TurnReach && KenshiNavigation.Covers(start) && KenshiNavigation.Covers(goal)
            && navigation.Mesh(start) is { } mesh && Waypoint(mesh, goal) is { } via)
        {
            grid = new(via, true, true);
            return null;
        }

        var target = goal;
        for (double d = Horizon; d < distance; d += Horizon)
        {
            target = navigation.Destination(start, aim.Sample(_frame, d));
            if (Check(target, target) != Passage.Blocked) break;
            if (d >= MaxLeg) return null;

            target = goal;
        }

        target = navigation.Destination(start, target);
        bool clear = Check(target, target) == Passage.Clear;
        if (!clear && (Pending || !canStopShort)) return null;
        if (clear && Corridor(target) is { } path) return path;

        grid = new(target, clear, canStopShort && PlanetSurface.Distance(target, goal) > Spacing);
        return null;
    }

    /// <summary>
    /// Follow the polygon corridor around ridges, with the surface search responsible for clearance at the corners.
    /// </summary>
    SurfacePosition? Waypoint(KenshiNavigation mesh, SurfacePosition goal)
    {
        var target = navigation.Destination(start, goal);
        foreach (var corner in mesh.Corridor(start, target, CorridorBudget))
        {
            double distance = PlanetSurface.Distance(start, corner);
            if (distance < TurnReach) continue;

            // Keep each grid search within the same four-horizon limit as the direct approach.
            if (distance <= MaxLeg) return corner;

            var aim = SurfaceMotion.Towards(start, _frame, corner);
            return navigation.Destination(start, aim.Sample(_frame, MaxLeg));
        }

        return null;
    }

    /// <summary>
    /// Each worker has its own queue and queries only the tick's inland mesh. Crossing the taper hands the search back to the tick thread.
    /// </summary>
    internal Queue<SurfacePosition>? Find(Grid grid, Predicate<SurfacePosition>? arrived, bool inlandOnly = false, int pops = Budget)
    {
        var (target, clear, intermediate) = grid;
        if (_best.Count == 0)
        {
            var root = new Node(default, start, 0, null);
            _best.Add(default, root);
            _open.Enqueue(root, default);
        }

        int stop = Math.Min(Budget, _popped + pops);
        while (_popped < stop && _open.TryDequeue(out var node, out _))
        {
            _popped++;
            if (!ReferenceEquals(_best[node.Cell], node)) continue;
            if (node.Previous is { } parent && arrived?.Invoke(node.Point) == true) return Trace(parent, node.Point);

            // A horizon sample can lie just inside a wall. Only a temporary leg can end nearby. The actor still keeps the actual goal.
            if (intermediate && node.Previous is not null && PlanetSurface.Distance(node.Point, target) <= Spacing * 2)
                return Trace(node.Previous, node.Point);

            if (clear && Check(node.Point, target) == Passage.Clear) return Trace(node, target);

            for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++)
            {
                if (dx == 0 && dz == 0) continue;

                Visit(node, new(node.Cell.X + dx, node.Cell.Z + dz), target, _serial++, inlandOnly);
                if (inlandOnly && !Inland) return null;
            }
        }

        return null;
    }

    /// <summary>
    /// Native corridors still have to clear the planetary footprint, additional walls and streaming gate.
    /// </summary>
    Queue<SurfacePosition>? Corridor(SurfacePosition target)
    {
        if (navigation.Mesh(start) is not { } native) return null;

        var previous = start;
        var route = new Queue<SurfacePosition>();
        foreach (var point in native.Corridor(start, target))
        {
            if (Check(previous, point) != Passage.Clear) return null;

            route.Enqueue(point);
            previous = point;
        }

        if (route.Count == 0 || Check(previous, target) != Passage.Clear) return null;

        route.Enqueue(target);
        return route;
    }

    /// <summary>
    /// Price each edge by its actual surface length. A diagonal must pass the same swept test as a cardinal step.
    /// </summary>
    void Visit(Node parent, Cell cell, SurfacePosition target, int serial, bool inlandOnly)
    {
        // A positive edge cannot improve the root or the predecessor. Other arrivals share the same horizontal projection.
        if (cell == default || parent.Previous?.Cell == cell) return;

        // Even a zero-length edge cannot improve an arrival already cheaper than its parent.
        if (_best.TryGetValue(cell, out var known) && known.Cost <= parent.Cost) return;

        var point = (known?.Point ?? Project(cell)) with { Height = WorldWater.Height };
        double length = PlanetSurface.Distance(parent.Point, point);
        double cost = parent.Cost + length;
        if (known is not null && known.Cost <= cost) return;
        Inland = Inland && KenshiNavigation.Covers(point);
        if (inlandOnly && !Inland) return;

        if (Math.Max(Math.Abs(point.X - start.X), Math.Abs(point.Z - start.Z)) >= WorldLayout.ZoneSize / 2) _local = false;

        var passage = navigation.Sweep(parent.Point, point, radius, out double height, length);
        if (passage == Passage.Pending) Pending = true;
        if (passage != Passage.Clear) return;

        point = point with { Height = height };

        var node = new Node(cell, point, cost, parent);
        _best[cell] = node;
        _open.Enqueue(node, (cost + PlanetSurface.Distance(point, target), serial));
    }

    /// <summary>
    /// The lattice frame is fixed for the lifetime of a search. Each edge still resolves its own floor.
    /// </summary>
    SurfacePosition Project(Cell cell)
    {
        double step = fine ? Spacing / 2.0 : _spacing;
        var offset = _frame.X * (cell.X * step) + _frame.Z * (cell.Z * step);
        return PlanetSurface.FromCartesian(_frame.Up * PlanetSurface.Radius + offset);
    }

    /// <summary>
    /// Convert predecessor links to a forward route without the starting point.
    /// </summary>
    static Queue<SurfacePosition> Trace(Node node, SurfacePosition target)
    {
        var points = new Stack<SurfacePosition>();
        points.Push(target);
        while (node.Previous is { } parent)
        {
            points.Push(node.Point);
            node = parent;
        }

        return new(points);
    }
}
