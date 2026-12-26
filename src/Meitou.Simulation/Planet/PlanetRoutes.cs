using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Planet;

/// <summary>
/// Share identical inland searches, including a search that cannot finish until a neighbouring mesh arrives.
/// Only the movement barrier reads and writes this table.
/// </summary>
internal sealed class PlanetRoutes
{
    /// <summary>
    /// Bound each table even when the same geometry stays loaded indefinitely.
    /// </summary>
    const int Capacity = 512;

    /// <summary>
    /// Include both floors and the actual footprint. Overlapping followers need not have the same size.
    /// </summary>
    internal readonly record struct Request(SurfacePosition Start, SurfacePosition Goal, double Radius);

    /// <summary>
    /// A private copy for each walker so consuming a waypoint never changes another actor's route.
    /// </summary>
    readonly record struct Answer(SurfacePosition[]? Points, bool Pending)
    {
        /// <summary>
        /// A null route waits for streaming when pending and otherwise reports failure.
        /// </summary>
        internal Queue<SurfacePosition>? Copy() => Points is null ? null : new(Points);
    }

    /// <summary>
    /// Exact requests against the current mesh and door state.
    /// </summary>
    readonly Dictionary<Request, Answer> _routes = [];

    /// <summary>
    /// A moving herd generates fresh endpoints and footprints. Its successful paths must not evict repeated blocked searches.
    /// </summary>
    readonly Dictionary<Request, Answer> _blocked = [];

    /// <summary>
    /// The immutable set of published home tiles.
    /// </summary>
    NavWorld? _mesh;

    /// <summary>
    /// Changes independently of tile publication.
    /// </summary>
    int _doors;

    /// <summary>
    /// A follower stopped before spending any of its movement budget.
    /// </summary>
    internal readonly record struct Follower(int Slot, float Speed, float Seconds);

    /// <summary>
    /// One isolated search per distinct request. No actor or cache writes until the worker barrier.
    /// </summary>
    sealed class Work(Request request, PlanetDetour search, PlanetDetour.Grid grid)
    {
        /// <summary>
        /// Exact key for publication in submission order.
        /// </summary>
        internal readonly Request Key = request;

        /// <summary>
        /// Null when the search left the native mesh and must be retried serially.
        /// </summary>
        internal Answer? Result;

        /// <summary>
        /// The native corridor and destination floor were checked before dispatch.
        /// </summary>
        internal void Run()
        {
            var route = search.Find(grid, null, inlandOnly: true);
            if (search.Inland) Result = new(route?.ToArray(), search.Pending);
        }
    }

    /// <summary>
    /// Unique outstanding searches in slot order.
    /// </summary>
    readonly List<Work> _work = [];

    /// <summary>
    /// Coalesce identical requests before dispatch.
    /// </summary>
    readonly Dictionary<Request, Work> _queued = [];

    /// <summary>
    /// Every waiting follower, including those sharing a request.
    /// </summary>
    readonly List<(Follower Actor, Work Job)> _waiting = [];

    /// <summary>
    /// Drop old results when any collision input changes. External residency sets can change in place.
    /// </summary>
    internal void Refresh(PlanetNavigation navigation)
    {
        var walk = navigation.Loaded is null ? navigation.Kenshi?.Walk : null;
        if (_mesh == walk?.World && _doors == (walk?.Doors.Version ?? 0)) return;

        _mesh = walk?.World;
        _doors = walk?.Doors.Version ?? 0;
        _routes.Clear();
        _blocked.Clear();
    }

    /// <summary>
    /// Hauling also consults current machine state. Other charts can use mutable foliage and terrain outside the mesh.
    /// </summary>
    internal Queue<SurfacePosition>? Find(PlanetNavigation navigation, Request request, Predicate<SurfacePosition>? arrived,
        Follower? follower, out bool pending)
    {
        var (start, goal, radius) = request;
        bool reuse = _mesh is not null && arrived is null && KenshiNavigation.Covers(start) && KenshiNavigation.Covers(goal);
        if (reuse && (_blocked.TryGetValue(request, out var known) || _routes.TryGetValue(request, out known)))
        {
            pending = known.Pending;
            return known.Copy();
        }

        if (reuse && follower is { } other && _queued.TryGetValue(request, out var job))
        {
            _waiting.Add((other, job));
            pending = true;
            return null;
        }

        var search = new PlanetDetour(navigation, start, radius);
        var route = search.Prepare(goal, arrived is not null, out var grid);
        if (grid is { } lattice)
        {
            if (reuse && search.Inland && follower is { } actor)
            {
                QueueSearch(actor, request, search, lattice);
                pending = true;
                return null;
            }

            route = search.Find(lattice, arrived);
        }

        pending = search.Pending;
        if (reuse && search.Inland) Remember(request, new(route?.ToArray(), pending));

        return route;
    }

    /// <summary>
    /// Limit the number of stored answers regardless of the number of actors.
    /// </summary>
    void Remember(Request request, Answer answer)
    {
        var cache = answer.Points is null ? _blocked : _routes;
        if (cache.Count >= Capacity) cache.Clear();

        cache[request] = answer;
    }

    /// <summary>
    /// Followers use previous-tick leader positions. Their routes can be resolved together before the action phase.
    /// </summary>
    void QueueSearch(Follower actor, Request request, PlanetDetour search, PlanetDetour.Grid grid)
    {
        var job = new Work(request, search, grid);
        _queued.Add(request, job);
        _work.Add(job);
        _waiting.Add((actor, job));
    }

    /// <summary>
    /// Join workers in the same tick, then consume independent routes in the original follower order.
    /// </summary>
    internal void Finish(World world, PlanetSpace space)
    {
        if (_work.Count == 0) return;

        world.ParallelFor(_work.Count, i => _work[i].Run());
        foreach (var job in _work)
        {
            if (job.Result is { } answer) Remember(job.Key, answer);
        }

        foreach (var (actor, job) in _waiting)
        {
            bool pending;
            Queue<SurfacePosition>? route;
            if (job.Result is { } answer)
            {
                pending = answer.Pending;
                route = answer.Copy();
            }
            else route = Find(space.Navigation, job.Key, null, null, out pending);

            if (route is not null || !pending) space.ResumeFollower(world, actor, job.Key.Goal, route);
        }

        _work.Clear();
        _queued.Clear();
        _waiting.Clear();
    }
}
