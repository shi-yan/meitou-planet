using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;
using static Meitou.Simulation.Planet.PlanetNavigation;

namespace Meitou.Simulation.Planet;

/// <summary>
/// Tick-local navigation for one chart, covering either the original level or the zones reached by player sites.
/// </summary>
internal sealed class KenshiNavigation(NavMeshService service, NavRuntimeBuildings runtime, PlanetFace face, bool hostStreams,
    IReadOnlySet<ZoneCoordinate>? coverage = null)
{
    /// <summary>
    /// The original level placements are in this chart only.
    /// </summary>
    const PlanetFace Home = PlanetFace.PositiveY;

    /// <summary>
    /// Prefetch near tile borders beyond the local detour horizon.
    /// </summary>
    const int Reach = 768;

    /// <summary>
    /// The mesh snapshot used for every actor throughout this tick.
    /// </summary>
    internal NavmeshWalkability Walk { get; } = new(service.Walkability) { Obstacles = new() };

    /// <summary>
    /// A new identity on every streamed tick. Worker caches keep only this token, never a world or its terrain.
    /// </summary>
    object _pass = new();

    /// <summary>
    /// A detour tests many edges from each node. A longer sweep also starts its next segment on the last segment's end.
    /// </summary>
    [ThreadStatic] static Stand[]? s_floors;

    /// <summary>
    /// Exact stand test, including the walker's input floor at stacked surfaces.
    /// </summary>
    readonly record struct Stand(object Pass, Vector3 Point, float Height, bool Reachable);

    /// <summary>
    /// Zones requested by at least one active actor.
    /// </summary>
    readonly HashSet<ZoneCoordinate> _wanted = [];

    /// <summary>
    /// Outstanding and completed builds, until their last user moves away.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, Task<NavZoneReady>> _requests = [];

    /// <summary>
    /// The original heightmap and level placements coincide only inland of the coastal taper.
    /// </summary>
    internal static bool Covers(SurfacePosition p, double margin = 0) =>
        p.Face == Home && Math.Max(Math.Abs(p.X), Math.Abs(p.Z)) <= WorldLayout.HalfWorldSize - PlanetTerrain.CoastWidth - margin;

    /// <summary>
    /// Unqualified level data ends at the taper. Runtime-only charts build over the tapered ground itself.
    /// </summary>
    internal bool Contains(SurfacePosition p) => coverage is null ? Covers(p) : p.Face == face && coverage.Contains(p.Zone.Local);

    /// <summary>
    /// Forget stale requests as well as their published polygons.
    /// </summary>
    internal void Invalidate(IReadOnlyCollection<ZoneCoordinate> zones)
    {
        if (zones.Count == 0) return;

        service.Unload(zones);
        foreach (var zone in zones) _requests.Remove(zone);
    }

    /// <summary>
    /// Collect all users before evicting anything. Never let a pending tile answer through the open-ground fallback.
    /// </summary>
    internal void Stream(World world, PlanetSpace space)
    {
        if (!hostStreams) RequestTiles(world, space);

        Walk.SetWorld(service.Walkability.World);
        Walk.TickStarts(world.Tick, world.TickSeconds);
        _pass = new object();
    }

    /// <summary>
    /// Simulation-only hosts request their own tiles.
    /// </summary>
    void RequestTiles(World world, PlanetSpace space)
    {
        _wanted.Clear();
        foreach (ref readonly var actor in world.Characters.Next)
        {
            if (!actor.Alive) continue;
            if (space.LoadedZones is { } loaded && !loaded.Contains(actor.Surface.Zone)) continue;

            if (actor.Surface.Face == face) Include(actor.Surface, space.LoadedZones);
            else if (coverage is not null && Math.Max(Math.Abs(actor.Surface.X), Math.Abs(actor.Surface.Z)) >= WorldLayout.HalfWorldSize - Reach
                && PlanetSurface.TryView(face, actor.Surface, Reach, out var at, out _))
                Include(new(face, at.X, at.Z), space.LoadedZones);
        }

        var patches = space.Terrain.Patches(face);
        bool changed = !ReferenceEquals(runtime.Terrain.Current, patches);
        var dropped = _requests.Keys.Where(z => changed || !_wanted.Contains(z)).ToArray();
        Invalidate(dropped);
        if (changed) runtime.Terrain.Publish(patches);

        foreach (var zone in _wanted)
        {
            if (!_requests.TryGetValue(zone, out var task) || task.IsCanceled) _requests[zone] = service.Request(zone);
            else if (task.IsFaulted) task.GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Drop the world's tile claims before returning the service to its host.
    /// </summary>
    internal void Release()
    {
        if (_requests.Count > 0) service.Unload(_requests.Keys.ToArray());

        _requests.Clear();
        Walk.SetWorld(NavWorld.Empty);
    }

    /// <summary>
    /// Include a diagonal only when the actor is also close to the second border.
    /// </summary>
    void Include(SurfacePosition p, IReadOnlySet<PlanetZone>? loaded)
    {
        if (coverage is { Count: 0 }) return;

        const int edge = WorldLayout.HalfWorldSize - PlanetTerrain.CoastWidth;
        if (coverage is null && Math.Max(Math.Abs(p.X), Math.Abs(p.Z)) > edge + Reach) return;

        var first = WorldLayout.ZoneOf(p.X - Reach, p.Z - Reach);
        var last = WorldLayout.ZoneOf(p.X + Reach, p.Z + Reach);
        for (int x = first.X; x <= last.X; x++)
        for (int z = first.Y; z <= last.Y; z++)
        {
            var zone = new ZoneCoordinate(x, z);
            if (coverage is not null && !coverage.Contains(zone)) continue;
            if (loaded is null || loaded.Contains(new(face, zone))) _wanted.Add(zone);
        }
    }

    /// <summary>
    /// Carry the walker's floor through short samples. The native sweep catches wall ends and the polygon walk rejects closed doors and gaps.
    /// </summary>
    internal Passage Step(SurfacePosition from, SurfacePosition to, double radius, out double height)
    {
        height = from.Height;
        var a = Local(from);
        var b = Local(to);
        if (Walk.AwaitsMesh(a.X, a.Z) || Walk.AwaitsMesh(b.X, b.Z)) return Passage.Pending;
        if (!CanStand(a, out a.Y) || !CanStand(b with { Y = a.Y }, out b.Y)) return Passage.Blocked;

        var delta = new Vector2(b.X - a.X, b.Z - a.Z);
        if (Vector2.DistanceSquared(Walk.SlideWithin(a, delta, (float)radius, coverage is not null), delta) > 1e-8f) return Passage.Blocked;
        if (!NavLineOfSight.ClearStep(Walk.World, Walk.Doors, a, b)) return Passage.Blocked;

        height = b.Y;
        return Passage.Clear;
    }

    /// <summary>
    /// Only the layer query is shared. Walls, doors and the particular footprint are tested for each edge.
    /// </summary>
    bool CanStand(Vector3 point, out float height)
    {
        var floors = s_floors ??= new Stand[512];
        ref var hit = ref floors[point.GetHashCode() & (floors.Length - 1)];
        if (hit.Pass == _pass && hit.Point == point)
        {
            height = hit.Height;
            return hit.Reachable;
        }

        bool reachable = Walk.TryStand(point.X, point.Z, point.Y, out height);
        hit = new(_pass, point, height, reachable);
        return reachable;
    }

    /// <summary>
    /// A distant goal can be above the walker's step height. Use the native layer at that point, including its lowest floor
    /// when none is within a single step. The route and every stride must still reach it from the walker's current layer.
    /// </summary>
    internal double? Floor(SurfacePosition at, double near)
    {
        var p = Local(at);
        if (Walk.AwaitsMesh(p.X, p.Z)) return null;

        return Walk.GroundHeight(p.X, p.Z, (float)near);
    }

    /// <summary>
    /// Resolve an off-mesh click as the native pathfinder does. Aim a footprint inside the edge so a swept walker can reach it.
    /// Keep the click unchanged when the inset would leave the chosen floor or cross a wall.
    /// </summary>
    internal SurfacePosition MoveGoal(SurfacePosition goal, float radius)
    {
        var click = Local(goal);
        if (Walk.AwaitsMesh(click.X, click.Z)) return goal;

        click.Y = Walk.GroundHeight(click.X, click.Z, click.Y);
        if (Walk.TryStand(click.X, click.Z, click.Y, out _)) return goal;
        if (!Walk.World.TryFindGoalPolygon(click, out _, out var edge)) return goal;

        var inward = new Vector2(edge.X - click.X, edge.Z - click.Z);
        if (inward.LengthSquared() == 0) return goal;

        inward = Vector2.Normalize(inward) * radius;
        var point = new Vector3(edge.X + inward.X, edge.Y, edge.Z + inward.Y);
        if (Walk.AwaitsMesh(point.X, point.Z) || !Walk.TryStand(point.X, point.Z, edge.Y, out point.Y)) return goal;
        if (!Walk.LineOfSight(edge, point)) return goal;

        return new(face, point.X, point.Z, point.Y);
    }

    /// <summary>
    /// Ask the native polygon pathfinder for a local corridor, excluding provisional or partial results.
    /// </summary>
    internal IEnumerable<SurfacePosition> Corridor(SurfacePosition start, SurfacePosition target, int budget = PlanetDetour.Budget)
    {
        if (!Contains(start) || !Contains(target)) yield break;

        var a = Local(start);
        var b = Local(target);
        if (Walk.AwaitsMesh(a.X, a.Z) || Walk.AwaitsMesh(b.X, b.Z)) yield break;

        // This local probe cannot consume partial paths or road continuations. Leave a difficult leg to the sliced surface search.
        var query = new NavQuery(Walk.World, Walk.Doors) { IterationLimit = budget };
        var path = Walk.Exact(query, a, b, NavAgent.Human);
        if (!path.Found || path.IsProvisional || Vector3.DistanceSquared(path.Points[^1], b) > 4) yield break;

        for (int i = 1; i < path.Points.Count - 1; i++)
        {
            var point = path.Points[i];
            yield return new(face, point.X, point.Z, point.Y);
        }
    }

    /// <summary>
    /// Local coordinates are meaningful only inside one chart.
    /// </summary>
    static Vector3 Local(SurfacePosition p)
    {
        // The closed chart owns its positive edge. Casting to float can also round a stride just inside it to the first nonexistent tile.
        float last = MathF.BitDecrement(WorldLayout.HalfWorldSize);
        return new(Math.Min(last, (float)p.X), (float)p.Height, Math.Min(last, (float)p.Z));
    }
}
