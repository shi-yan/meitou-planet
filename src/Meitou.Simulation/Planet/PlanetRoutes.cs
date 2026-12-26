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
    /// Blocked first strides while walkers wait for a route. A neighbouring stride or a different footprint still gets a full sweep.
    /// </summary>
    readonly HashSet<Request> _stops = [];

    /// <summary>
    /// The immutable set of published home tiles.
    /// </summary>
    NavWorld? _mesh;

    /// <summary>
    /// Changes independently of tile publication.
    /// </summary>
    int _doors;

    /// <summary>
    /// Multi-tick NPC walks sharing the exact request cache.
    /// </summary>
    readonly WalkQueue _walks = new();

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
        /// Null while the search is unfinished or needs a serial retry outside the native mesh.
        /// </summary>
        internal Answer? Result;

        /// <summary>
        /// Last movement barrier requesting the path and a stable FIFO tie break.
        /// </summary>
        internal long Seen, Sequence;

        /// <summary>
        /// Whether the search has already had a first turn.
        /// </summary>
        internal bool Started => search.More;

        /// <summary>
        /// A worker reaching the coastal taper hands the whole search back to the tick thread.
        /// </summary>
        internal bool Inland => search.Inland;

        /// <summary>
        /// The native corridor and destination floor were checked before dispatch.
        /// </summary>
        internal void Run(int pops = PlanetDetour.Budget)
        {
            var route = search.Find(grid, null, inlandOnly: true, pops);
            if (search.Inland && (route is not null || !search.More)) Result = new(route?.ToArray(), search.Pending);
        }

        /// <summary>
        /// Discard partial searches only where a mesh or a neighbour changed.
        /// </summary>
        internal bool Changed(NavWorld before, NavWorld after) => search.Changed(before, after);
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

        _walks.Refresh(_mesh, walk?.World, _doors != (walk?.Doors.Version ?? 0));
        _mesh = walk?.World;
        _doors = walk?.Doors.Version ?? 0;
        _routes.Clear();
        _blocked.Clear();
        _stops.Clear();
    }

    /// <summary>
    /// Remember a known obstruction only for a short, exact inland step on the same collision snapshot.
    /// </summary>
    internal PlanetNavigation.Passage Stride(PlanetNavigation navigation, Request step, out double height)
    {
        var (from, to, radius) = step;
        const int margin = WorldLayout.SampleSpacing;
        bool reuse = _mesh is not null && navigation.Loaded is null && navigation.Kenshi?.Walk.Doors.Version == _doors
            && KenshiNavigation.Covers(from, margin) && KenshiNavigation.Covers(to, margin)
            && Math.Max(Math.Abs(from.X - to.X), Math.Abs(from.Z - to.Z)) < margin;
        if (reuse && _stops.Contains(step))
        {
            height = from.Height;
            return PlanetNavigation.Passage.Blocked;
        }

        var result = navigation.Sweep(from, to, radius, out height);
        if (reuse && result == PlanetNavigation.Passage.Blocked)
        {
            if (_stops.Count >= Capacity * 8) _stops.Clear();
            _stops.Add(step);
        }

        return result;
    }

    /// <summary>
    /// Hauling also consults current machine state. Other charts can use mutable foliage and terrain outside the mesh.
    /// </summary>
    internal Queue<SurfacePosition>? Find(PlanetNavigation navigation, Request request, Predicate<SurfacePosition>? arrived,
        Follower? follower, out bool pending, bool slice = false)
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

        if (reuse && slice && _walks.Waiting(request, out slice))
        {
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

            if (reuse && slice && search.Inland)
            {
                _walks.Enqueue(new(request, search, lattice));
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
    /// Advance blocked NPC walks separately from same-tick followers.
    /// </summary>
    internal void Advance(World world) => _walks.Advance(world, this);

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

    /// <summary>
    /// Deterministic scheduling for ordinary inland walks. Workers own their search until the barrier.
    /// </summary>
    sealed class WalkQueue
    {
        /// <summary>
        /// Outstanding inland NPC walks, shared by exact request.
        /// </summary>
        readonly Dictionary<Request, Work> _slices = [];

        /// <summary>
        /// Oldest walks first. Reserve half the batch for quick routes before long searches can monopolize the workers.
        /// </summary>
        const int Lanes = 3;

        /// <summary>
        /// A fresh job gets a short first turn. Long searches then progress in submission order.
        /// </summary>
        readonly Work?[] _batch = new Work[2 * Lanes];

        /// <summary>
        /// Stable order even when cancelled walks leave holes in the request table.
        /// </summary>
        long _sequence;

        /// <summary>
        /// Movement barriers since the world started.
        /// </summary>
        long _tick;

        /// <summary>
        /// Mesh publication in a distant town leaves local frontiers intact.
        /// </summary>
        internal void Refresh(NavWorld? before, NavWorld? after, bool doorsChanged)
        {
            if (before is null || after is null || doorsChanged) _slices.Clear();
            else
            {
                foreach (var job in _slices.Values)
                {
                    if (job.Changed(before, after)) _slices.Remove(job.Key);
                }
            }
        }

        /// <summary>
        /// A worker crossing the inland limit needs one serial retry on the current terrain.
        /// </summary>
        internal bool Waiting(Request request, out bool slice)
        {
            slice = true;
            if (!_slices.TryGetValue(request, out var running)) return false;
            if (running.Inland)
            {
                running.Seen = _tick;
                return true;
            }

            _slices.Remove(request);
            slice = false;
            return false;
        }

        /// <summary>
        /// Each distinct request gets one place in line.
        /// </summary>
        internal void Enqueue(Work job)
        {
            job.Seen = _tick;
            job.Sequence = _sequence++;
            _slices.Add(job.Key, job);
        }

        /// <summary>
        /// Bound the work per tick independent of thread count. Only an actor still blocked on the same request consumes a turn.
        /// </summary>
        internal void Advance(World world, PlanetRoutes routes)
        {
            Array.Clear(_batch);
            foreach (var job in _slices.Values)
            {
                if (job.Seen == _tick && job.Inland) Select(job);
                else if (_tick - job.Seen > 30) _slices.Remove(job.Key);
            }

            _tick++;
            if (_batch[0] is null && _batch[Lanes] is null) return;

            world.ParallelFor(Lanes, RunLane);
            foreach (var job in _batch)
            {
                if (job?.Result is not { } answer) continue;

                _slices.Remove(job.Key);
                routes.Remember(job.Key, answer);
            }
        }

        /// <summary>
        /// Keep only the first few jobs of each kind without sorting the whole backlog.
        /// </summary>
        void Select(Work job)
        {
            int first = job.Started ? Lanes : 0;
            for (int i = first; i < first + Lanes; i++)
            {
                if (_batch[i] is not { } other)
                {
                    _batch[i] = job;
                    return;
                }

                if (other.Sequence < job.Sequence) continue;

                _batch[i] = job;
                job = other;
            }
        }

        /// <summary>
        /// Give quick local detours eight pops and the oldest longer walks the remaining slice.
        /// </summary>
        void RunLane(int lane)
        {
            _batch[lane]?.Run(8);
            _batch[lane + Lanes]?.Run(24);
        }
    }
}
