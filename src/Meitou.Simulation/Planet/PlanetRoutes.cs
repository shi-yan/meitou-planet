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
    internal readonly record struct Request(SurfacePosition Start, SurfacePosition Goal, double Radius)
    {
        /// <summary>
        /// Keep NPC approaches separate from clicks and moving-target searches at the same coordinates.
        /// </summary>
        internal bool Guide { get; init; }

        /// <summary>
        /// A shopper can spend unused search work on narrow passages. Include that choice in the cached answer key.
        /// </summary>
        internal bool Shop { get; init; }
    }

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
    /// Scheduling at the movement barrier. Queued classes are ordered by priority for requests shared in the same tick.
    /// </summary>
    internal enum Schedule { Immediate, Npc, Combat, Player }

    /// <summary>
    /// Multi-tick walks sharing the exact request cache.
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
        /// Highest priority among the actors still waiting for this route.
        /// </summary>
        internal Schedule Priority;

        /// <summary>
        /// Only server NPC treatment requests compete as a group. Never hold a player or a fighter behind another medic.
        /// </summary>
        internal CharacterId? Patient;

        /// <summary>
        /// Other medics for the same patient may use the remaining slots after the first responders and fighters.
        /// </summary>
        internal bool Backup;

        /// <summary>
        /// Whether the search has already had a worker turn. The player's initial serial probe does not count.
        /// </summary>
        internal bool Started { get; private set; }

        /// <summary>
        /// A worker reaching the coastal taper hands the whole search back to the tick thread.
        /// </summary>
        internal bool Inland => search.Inland;

        /// <summary>
        /// The native corridor and destination floor were checked before dispatch.
        /// </summary>
        internal void Run(int pops = PlanetDetour.Budget)
        {
            Started = true;
            var route = search.Find(grid, null, inlandOnly: true, pops);
            if (route is null && Key.Shop && search.RetryTightSpace()) return;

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
    /// One moving opponent and the point a blocked attacker's current search aims at.
    /// </summary>
    internal sealed record Pursuit(CharacterId Opponent, Request Key);

    /// <summary>
    /// Keep the same frontier while a target runs. As with planar pursuit, refresh a stale goal once the pending search finishes.
    /// Check the live target before consuming an answer, including a failed one. Never pin a missing tile or a cancelled job.
    /// </summary>
    internal Queue<SurfacePosition>? Chase(PlanetNavigation navigation, Request live, CharacterCold cold, CharacterId enemy,
        Schedule schedule, out bool pending)
    {
        var previous = cold.SurfacePursuit;
        var request = live;
        if (previous is { Key: var key } && previous.Opponent == enemy && key.Start == live.Start && key.Radius == live.Radius
            && (_walks.Contains(key) || !Stale(key.Goal, live.Goal)))
            request = key;

        var route = Find(navigation, request, null, null, out pending, schedule);
        if (pending && route is null && _walks.Contains(request))
        {
            if (previous?.Opponent != enemy || previous.Key != request) cold.SurfacePursuit = new(enemy, request);
            return null;
        }

        cold.SurfacePursuit = null;
        if (request == live || !Stale(request.Goal, live.Goal)) return route;

        pending = true;
        return null;
    }

    /// <summary>
    /// Do not take a turn for a target that changed floors, charts or moved beyond the pursuit tolerance.
    /// </summary>
    static bool Stale(SurfacePosition previous, SurfacePosition live) =>
        previous.Face != live.Face || Math.Abs(previous.Height - live.Height) > Combat.PursuitSystem.RepathDistance
        || PlanetSurface.Distance(previous, live) > Combat.PursuitSystem.RepathDistance;

    /// <summary>
    /// Hauling also consults current machine state. Other charts can use mutable foliage and terrain outside the mesh.
    /// </summary>
    internal Queue<SurfacePosition>? Find(PlanetNavigation navigation, Request request, Predicate<SurfacePosition>? arrived,
        Follower? follower, out bool pending, Schedule schedule = Schedule.Immediate, CharacterId? patient = null)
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

        if (reuse && schedule != Schedule.Immediate && _walks.Waiting(request, patient, ref schedule))
        {
            pending = true;
            return null;
        }

        var search = new PlanetDetour(navigation, start, radius);
        var route = search.Prepare(goal, arrived is not null, out var grid, request.Guide);
        if (grid is { } lattice)
        {
            if (reuse && search.Inland && follower is { } actor)
            {
                QueueSearch(actor, request, search, lattice);
                pending = true;
                return null;
            }

            if (!reuse || !search.Inland || schedule == Schedule.Immediate) route = search.Find(lattice, arrived);
            else if (Defer(request, search, lattice, schedule, patient, out route))
            {
                pending = true;
                return null;
            }
        }

        // The ordinary lattice can straddle a doorway. Retry close interaction goals with half the spacing and the same work bound.
        if (route is null && arrived is not null && !search.Pending && grid is { } local && navigation.Mesh(start) is not null
            && PlanetSurface.Distance(start, goal) <= WorldLayout.ZoneSize / 8)
        {
            search = new PlanetDetour(navigation, start, radius, fine: true);
            route = search.Find(local, arrived);
        }

        pending = search.Pending;
        if (reuse && search.Inland) Remember(request, new(route?.ToArray(), pending));

        return route;
    }

    /// <summary>
    /// Keep quick player detours on the requesting tick. A longer walk continues with the same frontier and tie breaks.
    /// Crossing the inland boundary still requires the tick thread.
    /// </summary>
    bool Defer(Request request, PlanetDetour search, PlanetDetour.Grid lattice, Schedule schedule, CharacterId? patient,
        out Queue<SurfacePosition>? route)
    {
        route = null;
        if (schedule == Schedule.Player)
        {
            route = search.Find(lattice, null, pops: 8);
            if (route is not null || !search.More) return false;
            if (!search.Inland)
            {
                route = search.Find(lattice, null);
                return false;
            }
        }

        _walks.Enqueue(new(request, search, lattice) { Priority = schedule, Patient = patient });
        return true;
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
    /// Advance blocked walks separately from same-tick followers.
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
        /// Outstanding inland walks, shared by exact request.
        /// </summary>
        readonly Dictionary<Request, Work> _slices = [];

        /// <summary>
        /// Choose a first responder per patient for each row. Backups can take unused slots.
        /// </summary>
        readonly Dictionary<(CharacterId Patient, bool Started), Work> _responders = [];

        /// <summary>
        /// Each queue has three lanes, independent of the number of simulation threads.
        /// </summary>
        const int Lanes = 3;

        /// <summary>
        /// A fresh job gets a short first turn. Long searches then progress in submission order.
        /// </summary>
        const int Slots = 2 * Lanes * (int)Schedule.Player;

        /// <summary>
        /// Selected requests in publication order.
        /// </summary>
        readonly Work?[] _batch = new Work[Slots];

        /// <summary>
        /// Worker order, independent of publication order.
        /// </summary>
        readonly (Work Job, int Pops)[] _dispatch = new (Work, int)[Slots];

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
        /// Whether this request still owns a frontier in the current geometry.
        /// </summary>
        internal bool Contains(Request request) => _slices.ContainsKey(request);

        /// <summary>
        /// A worker crossing the inland limit needs one serial retry on the current terrain.
        /// </summary>
        internal bool Waiting(Request request, CharacterId? patient, ref Schedule schedule)
        {
            if (!_slices.TryGetValue(request, out var running)) return false;
            if (running.Inland)
            {
                if (running.Seen != _tick || schedule > running.Priority) running.Priority = schedule;
                running.Patient = running.Seen != _tick || running.Patient == patient ? patient : null;
                running.Seen = _tick;
                return true;
            }

            _slices.Remove(request);
            schedule = Schedule.Immediate;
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
            Array.Clear(_dispatch);
            _responders.Clear();
            foreach (var job in _slices.Values)
            {
                if (job.Seen == _tick && job.Inland) Nominate(job);
                else if (_tick - job.Seen > 30) _slices.Remove(job.Key);
            }

            foreach (var job in _responders.Values) Select(job);

            _tick++;
            int count = Dispatch();
            if (count == 0) return;

            world.ParallelFor(count, RunSearch);
            foreach (var job in _batch)
            {
                if (job?.Result is not { } answer) continue;

                _slices.Remove(job.Key);
                routes.Remember(job.Key, answer);
            }
        }

        /// <summary>
        /// Let the closest new medic try first. Preserve submission order for searches already in progress.
        /// </summary>
        void Nominate(Work job)
        {
            if (job.Patient is not { } patient)
            {
                Select(job);
                return;
            }

            var key = (patient, job.Started);
            if (_responders.TryAdd(key, job)) return;

            var other = _responders[key];
            if (job.Started ? job.Sequence < other.Sequence : Nearer(job, other))
            {
                _responders[key] = job;
                job = other;
            }

            Select(job, backup: true);
        }

        /// <summary>
        /// Use surface distance even at chart seams. Equal distances keep the older request.
        /// </summary>
        static bool Nearer(Work a, Work b)
        {
            double first = PlanetSurface.Distance(a.Key.Start, a.Key.Goal);
            double second = PlanetSurface.Distance(b.Key.Start, b.Key.Goal);
            return first < second || first == second && a.Sequence < b.Sequence;
        }

        /// <summary>
        /// Keep only the first few jobs of each kind without sorting the whole backlog.
        /// </summary>
        void Select(Work job, bool backup = false)
        {
            job.Backup = backup;
            int first = Offset(job.Priority) + (job.Started ? Lanes : 0);

            for (int i = first; i < first + Lanes; i++)
            {
                if (_batch[i] is not { } other)
                {
                    _batch[i] = job;
                    return;
                }

                if (other.Backup != job.Backup ? !other.Backup : other.Sequence < job.Sequence) continue;

                _batch[i] = job;
                job = other;
            }
        }

        /// <summary>
        /// Schedule the largest budgets first. A worker finishing early can take any remaining search.
        /// Publication still follows the original batch order.
        /// </summary>
        int Dispatch()
        {
            int count = 0;
            AddRow(Schedule.Player, true, 72, ref count);
            AddRow(Schedule.Player, false, 48, ref count);
            AddRow(Schedule.Combat, true, 48, ref count);
            AddRow(Schedule.Npc, true, 24, ref count);
            AddRow(Schedule.Combat, false, 16, ref count);
            AddRow(Schedule.Npc, false, 8, ref count);
            return count;
        }

        /// <summary>
        /// Queue only occupied slots. Each frontier has exactly one owner until the barrier.
        /// </summary>
        void AddRow(Schedule priority, bool continuing, int pops, ref int count)
        {
            int first = Offset(priority) + (continuing ? Lanes : 0);
            for (int i = first; i < first + Lanes; i++)
            {
                if (_batch[i] is { } job) _dispatch[count++] = (job, pops);
            }
        }

        /// <summary>
        /// Run one independent slice.
        /// </summary>
        void RunSearch(int index)
        {
            var (job, pops) = _dispatch[index];
            job.Run(pops);
        }

        /// <summary>
        /// Each queued priority owns two rows. Immediate searches never enter the batch.
        /// </summary>
        static int Offset(Schedule priority) => ((int)priority - 1) * 2 * Lanes;
    }
}
