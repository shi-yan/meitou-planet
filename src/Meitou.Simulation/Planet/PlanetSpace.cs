using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Planet;

/// <summary>
/// A world's spherical terrain and zone residency. Actors, orders, clock and identities live in the owning World.
/// </summary>
public sealed class PlanetSpace
{
    /// <summary>
    /// Six terrain sources and their tile cache. Only the tick thread samples the cache.
    /// </summary>
    public PlanetTerrain Terrain { get; }

    /// <summary>
    /// Generated charts supplied by this world, including when a replacement world loads a save.
    /// </summary>
    public IReadOnlyDictionary<PlanetFace, MarsLandscape> Landscapes { get; internal set; } = new Dictionary<PlanetFace, MarsLandscape>();

    /// <summary>
    /// Shared surface collision and terrain queries.
    /// </summary>
    public PlanetNavigation Navigation { get; }

    /// <summary>
    /// Occupied tiles for all active actors, regardless of player or face.
    /// </summary>
    readonly HashSet<PlanetZone> _active = [];

    /// <summary>
    /// Town selections made before the destination polygons arrived. Only the original, unmoved character can claim the floor.
    /// </summary>
    readonly List<(CharacterId Id, SurfacePosition Point, float TownY)> _spawns = [];

    /// <summary>
    /// Terrain-only floor samplers for local work spots on charts without original level geometry.
    /// </summary>
    internal IReadOnlyDictionary<PlanetFace, OpenGroundWalkability> WorkFloors { get; }

    /// <summary>
    /// Reachable pairs checked at the serial movement barrier for parallel strikes and defences.
    /// </summary>
    readonly HashSet<(int, int)> _clear = [];

    /// <summary>
    /// Read only during the combat phase.
    /// </summary>
    internal bool ClearForMelee(int attacker, int target) => _clear.Contains((attacker, target));

    /// <summary>
    /// Collision queries use the same previous positions as the attack box.
    /// </summary>
    internal bool CheckMelee(CharacterTable table, int attacker, int target)
    {
        var actors = table.Previous;
        if (Navigation.Sweep(actors[attacker].Surface, actors[target].Surface, 0, out double floor) != PlanetNavigation.Passage.Clear) return false;
        if (Navigation.Mesh(actors[target].Surface) is not null && Math.Abs(floor - actors[target].Surface.Height) >= MovementSystem.FinalRise)
            return false;

        _clear.Add((attacker, target));
        return true;
    }

    /// <summary>
    /// Navigation and movement must use the same terrain snapshots.
    /// </summary>
    public PlanetSpace(PlanetTerrain terrain)
    {
        Terrain = terrain;
        Navigation = new(terrain);
        WorkFloors = Enum.GetValues<PlanetFace>().ToDictionary(face => face,
            face => new OpenGroundWalkability((x, z) => (float)terrain.RayHeight(PlanetSurface.Resolve(face, x, z))));
    }

    /// <summary>
    /// Residency across all charts. Null means no streaming gate is active.
    /// </summary>
    public IReadOnlySet<PlanetZone>? LoadedZones
    {
        get => Navigation.Loaded;
        set => Navigation.Loaded = value;
    }

    /// <summary>
    /// Prevent two different movement integrators writing the same actor.
    /// </summary>
    internal void CheckSystem(ITickSystem system)
    {
        if (system is MovementSystem { SurfaceOrders: false }) throw new ArgumentException("Planet movement replaces planar movement.", nameof(system));
    }

    /// <summary>
    /// Resolve named actors through the ordinary seat and generation checks before setting a destination.
    /// </summary>
    internal void Inputs(World world, IReadOnlyList<SimCommand> due)
    {
        var table = world.Characters;
        bool nativeOrders = world.SystemOf<MovementSystem>() is not null;
        foreach (var command in due)
        {
            if (command is StopCommand stop)
            {
                foreach (var actor in world.Ordered(stop, stop.Characters))
                {
                    if (!table.TryResolveNext(actor, out int slot)) continue;

                    Ai.TaskStart.Stand(table, slot);
                    table.Next[slot].Velocity = Vector3.Zero;
                }
                continue;
            }

            if (nativeOrders) continue;
            if (command is not MoveOrder { TargetFace: { } face } order || !Enum.IsDefined(face)) continue;
            foreach (var actor in world.Ordered(order, order.Characters))
            {
                if (!table.TryResolveNext(actor, out int slot)) continue;

                var point = order.Points?.GetValueOrDefault(actor, order.Target) ?? order.Target;
                const int half = WorldLayout.HalfWorldSize;
                if (!(Math.Abs(point.X) <= half && Math.Abs(point.Z) <= half)) continue;

                Ai.TaskStart.Stand(table, slot);
                table.Cold(slot)!.SurfaceGoal = new(face, point.X, point.Z);
                Ai.TaskStart.Step(table, slot, CharacterTask.GoTo);
            }
        }
    }

    /// <summary>
    /// A joining squad can be placed on terrain before its town streams in. Keep the town height used by CharacterPlacement.
    /// </summary>
    internal void TrackTownSpawn(CharacterTable table, CharacterId[] members, float townY)
    {
        foreach (var id in members)
        {
            if (CharacterPlacement.Eligible(table, id, out int slot) is null) continue;

            var point = table.Next[slot].Surface;
            if (point.Face == PlanetFace.PositiveY && Navigation.Mesh(point)?.Walk.AwaitsMesh((float)point.X, (float)point.Z) == true)
                _spawns.Add((id, point, townY));
        }
    }

    /// <summary>
    /// Repair an unreachable provisional height once, before movement, without cancelling commands received during streaming.
    /// </summary>
    void ResolveTownSpawns(CharacterTable table)
    {
        for (int i = _spawns.Count - 1; i >= 0; i--)
        {
            var (id, point, townY) = _spawns[i];
            if (CharacterPlacement.Eligible(table, id, out int slot) is not null && table.Next[slot].Surface == point
                && Navigation.Mesh(point) is { } mesh)
            {
                float x = (float)point.X, z = (float)point.Z;
                if (mesh.Walk.AwaitsMesh(x, z)) continue;

                if (!mesh.Walk.TryStand(x, z, (float)point.Height, out _)
                    && mesh.Walk.TryStand(x, z, mesh.Walk.GroundHeight(x, z, townY), out float floor))
                    table.Next[slot].Surface = point with { Height = floor };
            }

            _spawns.RemoveAt(i);
        }
    }

    /// <summary>
    /// Integrate surface travel in slot order at the movement barrier, before any action observes the new positions.
    /// </summary>
    internal void Move(World world)
    {
        var table = world.Characters;
        var next = table.Next;
        _active.Clear();
        _clear.Clear();
        foreach (ref readonly var actor in next)
        {
            if (actor.Alive && (LoadedZones is null || LoadedZones.Contains(actor.Surface.Zone))) _active.Add(actor.Surface.Zone);
        }

        Terrain.Stream(_active);
        Navigation.Stream(world, this);
        ResolveTownSpawns(table);
        world.Profile.Part("planet stream");

        var combat = world.SystemOf<Combat.CombatSystem>();
        bool nativeMovement = world.SystemOf<MovementSystem>() is not null;
        for (int i = 0; i < next.Length; i++)
        {
            if (!next[i].Alive || table.Previous[i].Dormant || !world.Steps(i)) continue;

            var cold = table.Cold(i)!;
            if (!cold.CarriedBy.IsNone) continue;

            ref var actor = ref next[i];
            if (nativeMovement) MovementSystem.UpdateSurfaceWater(world, actor, cold);

            if (actor.Task == (byte)CharacterTask.Attack && combat is not null)
            {
                if (cold.Bashing is not null) Walk(world, i, cold, ref actor);
                else if (CharacterFacts.Conscious(cold)) combat.Approach(world, i);
                continue;
            }

            if (actor.Task == (byte)CharacterTask.Follow)
            {
                Follow(world, i, cold, ref actor);
                continue;
            }

            Walk(world, i, cold, ref actor);
        }

        world.Profile.Part("planet strides");
        Navigation.Routes.Advance(world);
        world.Profile.Part("planet detours");
        Navigation.Routes.Finish(world, this);
        world.Profile.Part("planet followers");
    }

    /// <summary>
    /// Resolve the chart before checking whether this walk repeats an unreachable destination.
    /// </summary>
    void Walk(World world, int i, CharacterCold cold, ref CharacterHot actor)
    {
        if (WalkOnHomeFloor(world, i, cold, actor)) return;

        // The bash planner owns the stand point and stops the walk as soon as the leaf is in reach.
        if (cold.Bashing is not null && (actor.Flags & (ushort)MoveFlags.AnyPath) == 0)
        {
            actor.Velocity = Vector3.Zero;
            return;
        }

        if ((actor.Flags & (ushort)MoveFlags.NeedPath) != 0)
        {
            if (cold.Bashing is not null) cold.SurfaceGoal = null;
            var goal = cold.SurfaceGoal ?? PlanetSurface.Resolve(actor.Surface.Face, actor.Goal.X, actor.Goal.Y);
            if (cold.OrderMove && actor.Task == (byte)CharacterTask.GoTo && Navigation.Kenshi is { } home && home.Contains(goal))
                goal = home.MoveGoal(goal, MovementSystem.Footprint(cold));

            cold.SurfaceGoal = goal;
            cold.SurfaceRoute = null;
            actor.Flags = (ushort)((actor.Flags & ~(ushort)MoveFlags.AnyPath) | (ushort)MoveFlags.HasPath);
        }

        if (cold.SurfaceGoal is not { } target) return;

        actor.Goal = new((float)target.X, (float)target.Z);
        if (!CharacterFacts.Conscious(cold) || MovementSystem.WaitsAfterGivingUp(world, actor, cold))
        {
            actor.Velocity = Vector3.Zero;
            return;
        }

        float speed = Math.Min(actor.MaxSpeed, SpeedMode.Cap(cold.ModeOverride ?? actor.Mode, actor.WalkSpeed));
        if (!(speed > 0))
        {
            actor.Velocity = Vector3.Zero;
            return;
        }

        var result = Step(world, ref actor, cold, target, speed, world.StepSeconds(i));
        if (result == WalkEnd.None) return;

        EndWalk(world, i, cold, ref actor, result);
    }

    /// <summary>
    /// Report the result to the order that owns this movement. A gate bash has its own stopping rule.
    /// </summary>
    static void EndWalk(World world, int i, CharacterCold cold, ref CharacterHot actor, WalkEnd result)
    {
        cold.SurfaceRoute = null;
        if (cold.Bashing is not null) MovementSystem.StopApproach(ref actor, cold);
        else if (result == WalkEnd.Finished) MovementSystem.FinishWalk(world, i);
        else
        {
            bool townWalk = TownWalk(actor, cold);
            if (GoalWalk(actor, cold) && cold.Running!.Row == TaskType.StandAtGuardNodeHometownOutside)
                Ai.TownPlaceClaims.FailedTownPost(world, cold);

            MovementSystem.FailWalk(world, i);
            if (townWalk) ReselectTownGoal(world, cold);
        }

        // FinishWalk can install the next queued chart, even when the next point has the same X/Z.
        if (result != WalkEnd.Finished || (actor.Flags & (ushort)MoveFlags.NeedPath) == 0) cold.SurfaceGoal = null;
        cold.WalkEnd = result;
    }

    /// <summary>
    /// Only the AI's own walk may change the town goal. A player order or a mod's walk keeps its own failure handling.
    /// </summary>
    static bool GoalWalk(in CharacterHot actor, CharacterCold cold) =>
        actor.Task == (byte)CharacterTask.GoTo && !cold.IsPlayer && !cold.OrderMove && cold.Running is { Source: Ai.TaskSource.Goal };

    /// <summary>
    /// Town errands that share corner recovery and retry timing.
    /// </summary>
    static bool TownWalk(in CharacterHot actor, CharacterCold cold) =>
        GoalWalk(actor, cold) && cold.Ai is { } mind && Ai.AiMind.TownWalk(mind.Behaviour);

    /// <summary>
    /// A patrol has many valid destinations. Redraw after the normal blocked-walk delay. A shopper also skips the failed
    /// building for the same interval as an unreachable production site, so another shop can serve the errand.
    /// </summary>
    static void ReselectTownGoal(World world, CharacterCold cold)
    {
        var mind = cold.Ai!;
        mind.TownWalkRetry = cold.GivenUpRetryTick;
        if (!mind.Walking) return;

        if (mind.Behaviour == Ai.AiBehaviour.Shop && mind.ShopAt is { } shop)
        {
            cold.NoteUnreachable(world, shop.Key);
            mind.ShopAt = null;
            mind.ShopCounter = null;
        }
        else if (mind.Behaviour != Ai.AiBehaviour.PatrolTown) return;

        mind.Target = null;
        mind.Walking = false;
        mind.FailedWalks = 0;
        mind.CommitUntil = 0;
    }

    /// <summary>
    /// Follow a live character across seams using the same target resolution as the ordinary order and job handlers.
    /// </summary>
    void Follow(World world, int i, CharacterCold cold, ref CharacterHot actor)
    {
        actor.Velocity = default;
        if (!CharacterFacts.Conscious(cold)) return;

        var table = world.Characters;
        var leader = MovementSystem.Followed(world, world.Squads.Find(cold.SquadId), cold);
        int slot = leader.Slot;
        if (!table.IsAlive(leader) || slot == i)
        {
            Ai.TaskStart.Stand(table, i);
            return;
        }

        var target = table.Previous[slot].Surface;
        double distance = PlanetSurface.Distance(actor.Surface, target) - MovementSystem.FollowSlack;
        if (distance <= 0)
        {
            cold.SurfaceRoute = null;
            return;
        }

        float speed = Math.Min(actor.MaxSpeed, SpeedMode.Cap(cold.ModeOverride ?? actor.Mode, actor.WalkSpeed));
        if (speed > 0) Step(world, ref actor, cold, target, speed, Math.Min(world.StepSeconds(i), (float)(distance / speed)));
    }

    /// <summary>
    /// Complete the deferred first stride once, with the original time budget.
    /// </summary>
    internal void ResumeFollower(World world, PlanetRoutes.Follower follower, SurfacePosition target, Queue<SurfacePosition>? route)
    {
        var cold = world.Characters.Cold(follower.Slot)!;
        if (route is null)
        {
            RetryLater(world, cold);
            return;
        }

        cold.SurfaceRoute = route;
        Step(world, ref world.Characters.Next[follower.Slot], cold, target, follower.Speed, follower.Seconds, searched: true);
    }

    /// <summary>
    /// A clip moves along its own local offset, carrying the actor's facing through any change of tangent frame.
    /// </summary>
    internal void RootMotion(ref CharacterHot actor, Vector2 root, double radius)
    {
        double angle = StrictMath.Atan2(root.X, root.Y);
        Advance(ref actor, actor.Yaw + angle, root.Length(), radius);
    }

    /// <summary>
    /// Sweep an offset, carrying the actor's facing and returning the travel heading in the destination frame.
    /// </summary>
    internal double Advance(ref CharacterHot actor, double heading, double distance, double radius)
    {
        var motion = new SurfaceMotion(actor.Surface, heading).Advance(distance);
        if (Navigation.Sweep(actor.Surface, motion.Position, radius, out double height) != PlanetNavigation.Passage.Clear) return heading;

        actor.Surface = motion.Position with { Height = height };
        actor.Yaw = (float)(motion.Yaw - (heading - actor.Yaw));
        return motion.Yaw;
    }

    /// <summary>
    /// Move one walking or pursuit step, following any outstanding detour.
    /// </summary>
    internal WalkEnd Step(World world, ref CharacterHot actor, CharacterCold cold, SurfacePosition target, float speed, float seconds,
        bool searched = false, CharacterId? opponent = null)
    {
        double budget = (double)speed * seconds;
        double radius = MovementSystem.Footprint(cold);
        var start = actor.Surface;
        actor.Velocity = Vector3.Zero;
        while (budget > 0)
        {
            if (cold.SurfaceRoute is not { Count: > 0 } && LongMove(actor, cold, target))
            {
                if (searched) return WalkEnd.None;

                var result = TravelLeg(actor, cold, target, radius);
                if (cold.SurfaceRoute is null) return result;
                searched = true;
            }

            var goal = cold.SurfaceRoute is { Count: > 0 } route ? route.Peek() : target;
            var motion = SurfaceMotion.Towards(actor.Surface, goal, actor.Yaw);
            double remaining = PlanetSurface.Distance(actor.Surface, goal);
            double travel = Math.Min(Math.Min(remaining, budget), WorldLayout.ZoneSize);
            var step = motion.Advance(travel);
            var point = travel == remaining ? goal : step.Position;
            var passage = actor.Task == (byte)CharacterTask.GoTo
                ? Navigation.Routes.Stride(Navigation, new(actor.Surface, point, radius), out double height)
                : Navigation.Sweep(actor.Surface, point, radius, out height);
            if (passage == PlanetNavigation.Passage.Pending) return WalkEnd.None;

            // A gate can be close across a cliff. Finish the approach around it instead of heading straight back after the first turn.
            var continuation = cold.Bashing is not null && cold.SurfaceRoute is { Count: 0 } && remaining > PlanetDetour.TurnReach
                ? cold.SurfaceRoute : null;
            if (passage == PlanetNavigation.Passage.Blocked || continuation is not null)
            {
                if (searched)
                {
                    if (actor.Surface == start && passage == PlanetNavigation.Passage.Blocked
                        && TurnAtCorner(ref actor, cold, motion, goal, travel, radius)) break;

                    return BlockedAgain(world, actor, cold, start);
                }

                PlanetRoutes.Follower? follower = actor.Surface == start && actor.Task == (byte)CharacterTask.Follow && !cold.IsPlayer
                    ? new(cold.Id.Slot, speed, seconds)
                    : null;
                var result = Replan(world, actor, cold, target, radius, follower, opponent, out searched);
                if (cold.SurfaceRoute is null)
                {
                    if (result == WalkEnd.None) cold.SurfaceRoute = continuation;
                    return result;
                }

                continue;
            }

            TakeStep(ref actor, cold, point with { Height = height }, step.Yaw);
            actor.Goal = new((float)target.X, (float)target.Z);
            budget -= travel;
            if (travel < remaining) continue;
            if (goal == target) return WalkEnd.Finished;

            cold.SurfaceRoute!.Dequeue();
        }

        actor.Velocity = new Vector3((float)StrictMath.Sin(actor.Yaw), 0, (float)StrictMath.Cos(actor.Yaw)) * speed;
        return WalkEnd.None;
    }

    /// <summary>
    /// Only explicit travel orders may substitute an outdoor waypoint for the next leg. Interactions need their exact arrival rules.
    /// </summary>
    static bool LongMove(in CharacterHot actor, CharacterCold cold, SurfacePosition target) =>
        cold.OrderMove && actor.Task == (byte)CharacterTask.GoTo && PlanetSurface.Distance(actor.Surface, target) > PlanetDetour.MaxLeg;

    /// <summary>
    /// Preserve the ordered chart and destination while the local route turns or waits on streaming.
    /// </summary>
    WalkEnd TravelLeg(in CharacterHot actor, CharacterCold cold, SurfacePosition target, double radius)
    {
        var search = new PlanetDetour(Navigation, actor.Surface, radius);
        var order = cold.OrderQueue.Front;
        var trail = order is null ? null : order.TravelTrail ??= new();
        cold.SurfaceRoute = search.Travel(target, actor.Yaw, trail);
        if (cold.SurfaceRoute is not null && trail is not null)
        {
            if (trail.Count == 32) trail.Dequeue();
            trail.Enqueue(actor.Surface);
        }

        return search.Pending || cold.SurfaceRoute is not null ? WalkEnd.None : WalkEnd.Failed;
    }

    /// <summary>
    /// A successful step invalidates any pending search from the old position.
    /// </summary>
    static void TakeStep(ref CharacterHot actor, CharacterCold cold, SurfacePosition point, double yaw)
    {
        actor.Surface = point;
        actor.Yaw = (float)yaw;
        cold.SurfaceSearchTick = 0;
        cold.SurfacePursuit = null;
    }

    /// <summary>
    /// A lattice edge can clear a corner while the first walking stride clips it. Try a diagonal step to either side
    /// within the same movement budget. Both legs must be clear and the next waypoint must get closer.
    /// </summary>
    bool TurnAtCorner(ref CharacterHot actor, CharacterCold cold, SurfaceMotion motion, SurfacePosition goal, double travel, double radius)
    {
        if (cold.SurfaceRoute is not { Count: > 0 } || !cold.OrderMove && !TownWalk(actor, cold)) return false;

        double remaining = PlanetSurface.Distance(actor.Surface, goal);
        for (int sign = -1; sign <= 1; sign += 2)
        {
            var turn = new SurfaceMotion(actor.Surface, motion.Yaw + sign * Math.PI / 4).Advance(travel);
            if (PlanetSurface.Distance(turn.Position, goal) >= remaining) continue;
            if (Navigation.Sweep(actor.Surface, turn.Position, radius, out double height) != PlanetNavigation.Passage.Clear) continue;

            var point = turn.Position with { Height = height };
            if (Navigation.Sweep(point, goal, radius) != PlanetNavigation.Passage.Clear) continue;

            TakeStep(ref actor, cold, point, turn.Yaw);
            return true;
        }

        return false;
    }

    /// <summary>
    /// A corridor sampled at terrain spacing can fail at the walker's shorter first stride. A failed approach lets
    /// the job chooser try another destination. A follower still tests direct movement while waiting to retry.
    /// </summary>
    static WalkEnd BlockedAgain(World world, in CharacterHot actor, CharacterCold cold, SurfacePosition start)
    {
        if (actor.Surface != start) return WalkEnd.None;

        // A moving leader changes the route key every tick. Retry a blocked first stride at the same cadence as a failed search.
        if (actor.Task is (byte)CharacterTask.Attack or (byte)CharacterTask.Follow)
        {
            cold.SurfaceRoute = null;
            RetryLater(world, cold);
        }

        return WalkEnd.Failed;
    }

    /// <summary>
    /// Space out failed pursuit searches while the direct stride remains blocked. Missing geometry can arrive on the next tick.
    /// </summary>
    WalkEnd Replan(World world, in CharacterHot actor, CharacterCold cold, SurfacePosition target, double radius,
        PlanetRoutes.Follower? follower, CharacterId? opponent, out bool searched)
    {
        searched = true;
        cold.SurfaceRoute = null;
        if (LongMove(actor, cold, target)) return TravelLeg(actor, cold, target, radius);

        bool pursuing = actor.Task is (byte)CharacterTask.Follow or (byte)CharacterTask.Attack;
        if (pursuing && Waiting(world, actor, cold, target)) return WalkEnd.None;

        var request = new PlanetRoutes.Request(actor.Surface, target, radius)
        {
            Shop = GoalWalk(actor, cold) && cold.Running!.Row == TaskType.Shopping,

            // A blocked chase can need a distant turn back through a breached gate. Try the local pursuit first.
            Guide = opponent is not null && cold.SurfaceSearchTick != 0
                || !cold.IsPlayer && (actor.Task == (byte)CharacterTask.GoTo || cold.Bashing is not null)
        };
        var order = actor.Task == (byte)CharacterTask.GoTo && cold.OrderMove ? cold.OrderQueue.Front : null;
        if (order?.SurfaceGroup is { HasRoute: true } group)
        {
            // Consume even a failed join once. A shorter first stride can still require an independent search.
            order.SurfaceGroup = null;
            if (group.Join(Navigation, request) is { } joined)
            {
                cold.SurfaceRoute = joined;
                searched = false;
                return WalkEnd.None;
            }
        }

        var schedule = Schedule(world, actor, cold);
        bool pending;
        if (opponent is { } enemy && schedule != PlanetRoutes.Schedule.Immediate)
            cold.SurfaceRoute = Navigation.Routes.Chase(Navigation, request, cold, enemy, schedule, out pending);
        else
        {
            CharacterId? patient = schedule == PlanetRoutes.Schedule.Combat && actor.Task == (byte)CharacterTask.Treat ? cold.TreatTarget : null;
            cold.SurfaceRoute = Navigation.Routes.Find(Navigation, request, TaskArrival(world, actor, cold), follower, out pending, schedule, patient);
        }

        if (pending && cold.SurfaceRoute is null) return WalkEnd.None;

        // Keep the offer open across worker turns until this member has a result.
        if (order?.SurfaceGroup is { } offer)
        {
            order.SurfaceGroup = null;
            if (cold.SurfaceRoute is { } path) offer.Offer(request, path);
        }

        if (cold.SurfaceRoute is not null) return WalkEnd.None;

        if (pursuing) RetryLater(world, cold);

        return WalkEnd.Failed;
    }

    /// <summary>
    /// Queue inland combat in every mode. Dedicated servers also slice treatment and player movement.
    /// </summary>
    static PlanetRoutes.Schedule Schedule(World world, in CharacterHot actor, CharacterCold cold)
    {
        if (actor.Task == (byte)CharacterTask.GoTo)
        {
            if (!cold.IsPlayer) return PlanetRoutes.Schedule.Npc;

            return world.Settings.Server is null ? PlanetRoutes.Schedule.Immediate : PlanetRoutes.Schedule.Player;
        }

        if (actor.Task == (byte)CharacterTask.Attack || actor.Task == (byte)CharacterTask.Treat && world.Settings.Server is not null)
            return cold.IsPlayer ? PlanetRoutes.Schedule.Player : PlanetRoutes.Schedule.Combat;

        return PlanetRoutes.Schedule.Immediate;
    }

    /// <summary>
    /// Only distant NPC followers outside combat use the longer failed-path interval. Reevaluate proximity every step
    /// so approaching the herd immediately restores the normal pursuit interval. Direct strides never wait.
    /// </summary>
    static bool Waiting(World world, in CharacterHot actor, CharacterCold cold, SurfacePosition target)
    {
        long retry = cold.SurfaceSearchTick;
        if (retry == 0) return false;

        if (world.Tick < retry) return true;
        const float extra = MovementSystem.FailedPathWait - MovementSystem.RepathSeconds;
        return world.Tick < retry + (long)MathF.Ceiling(extra / world.TickSeconds) && DistantFollower(world, actor, cold, target);
    }

    /// <summary>
    /// Keep a herd together around obstacles. Only a distant straggler separated from its leader backs off.
    /// </summary>
    static bool DistantFollower(World world, in CharacterHot actor, CharacterCold cold, SurfacePosition target) =>
        actor.Task == (byte)CharacterTask.Follow && !cold.IsPlayer && !cold.InCombat && cold.Carrying.IsNone
        && world.StepTicks(cold.Id.Slot) > 1 && PlanetSurface.Distance(actor.Surface, target) > World.PlayerNearRadius;

    /// <summary>
    /// A failed pursuit still tests its direct stride every step.
    /// </summary>
    static void RetryLater(World world, CharacterCold cold) =>
        cold.SurfaceSearchTick = world.Tick + (long)MathF.Ceiling(MovementSystem.RepathSeconds / world.TickSeconds);

    /// <summary>
    /// A counter or work spot may block the exact goal. Accept only points at which the task itself stops the moving actor.
    /// </summary>
    static Predicate<SurfacePosition>? TaskArrival(World world, CharacterHot actor, CharacterCold cold)
    {
        if (actor.Task == (byte)CharacterTask.Talk && cold.OrderQueue.Front is { } order
            && world.Characters.TryResolveNext(order.Target, out int t))
        {
            return point =>
            {
                if (point.Face != world.Characters.Next[t].Surface.Face) return false;

                var at = new Vector3((float)point.X, (float)point.Height, (float)point.Z);
                return Dialogue.DialogueSystem.InTalkRange(world, at, t, stopped: false);
            };
        }

        if (actor.Task != (byte)CharacterTask.Haul || cold.HaulSite is not { } site) return null;
        if (world.SystemOf<Production.ProductionSystem>() is not { } production) return null;

        return point =>
        {
            actor.Surface = point;
            return production.AtMachine(world, actor, site);
        };
    }

    /// <summary>
    /// Keep stairs and floor changes for home interactions and solo orders. An existing surface detour stays on its own path.
    /// </summary>
    static bool WalkOnHomeFloor(World world, int slot, CharacterCold cold, in CharacterHot actor)
    {
        if (actor.Task is not ((byte)CharacterTask.GoTo or (byte)CharacterTask.Talk)
            || cold.GoalHeightAt != actor.Goal || !float.IsFinite(cold.GoalHeight) || !KenshiNavigation.Covers(actor.Surface))
            return false;

        bool interaction = actor.Task == (byte)CharacterTask.Talk || cold.OrderMove || cold.DoorWalk is not null;
        if (interaction)
        {
            if (!LocalOrder(world, cold, actor)) return false;
        }
        else if (!FloorDuty(world, slot, cold)) return false;

        return world.SystemOf<MovementSystem>() is { } movement && movement.WalkOnFloor(world, slot, cold, interaction);
    }

    /// <summary>
    /// Indoor duties need a route to their own storey. A surface detour may end directly below the use node.
    /// </summary>
    static bool FloorDuty(World world, int slot, CharacterCold cold)
    {
        if (cold.PickingUpItem is not null) return true;
        if (cold.PickingLock is not null || cold.ForcingLock is not null || Items.ContainerAccess.Walks(world, slot)) return true;
        if (cold.Shackles is not null || cold.Running?.Row is TaskType.UnlockDoor or TaskType.LockDoor) return true;
        if (cold.ArriveWithin > 0 && cold.Ai?.Behaviour is Ai.AiBehaviour.Sit or Ai.AiBehaviour.Relax) return true;

        return CageDestination(world, cold) is { Kind: Locks.FixtureKind.Cage } cage
            && world.Buildings.OnWorkerFace(world, slot, cage.Building);
    }

    /// <summary>
    /// A destination on a different chart may have identical X/Z. Keep server move batches on the surface planner.
    /// </summary>
    static bool LocalOrder(World world, CharacterCold cold, in CharacterHot actor)
    {
        if (!cold.IsPlayer || (actor.Flags & (ushort)MoveFlags.AnyPath) == 0 || cold.OrderQueue.Front is not { } order) return false;
        if (cold.SurfaceGoal is not null && (actor.Flags & (ushort)MoveFlags.NeedPath) == 0) return false;

        if (actor.Task == (byte)CharacterTask.Talk)
            return world.Characters.TryResolveNext(order.Target, out int target) && KenshiNavigation.Covers(world.Characters.Next[target].Surface);

        if (cold.DoorWalk is not null) return true;
        if (world.IsMultiplayer || !order.IsMove || order.Face is not { } face) return false;

        var goal = new SurfacePosition(face, actor.Goal.X, actor.Goal.Y);
        return KenshiNavigation.Covers(goal);
    }

    /// <summary>
    /// Identify the cage for a local delivery or release.
    /// </summary>
    static Locks.Fixture? CageDestination(World world, CharacterCold cold)
    {
        if (cold.Running is { Row: TaskType.ReleasePrisoner, Site: { } site }) return world.Fixtures.Find(site);
        if (cold.Carrying.IsNone) return null;

        var carrier = cold.Id;
        if (world.SystemOf<Crime.ArrestSystem>() is { } police)
        {
            foreach (var arrest in police.Arrests)
            {
                if (arrest.Guard == carrier && arrest.Phase == Crime.ArrestPhase.Walk && arrest.Cage is { } id)
                    return world.Fixtures.Find(id);
            }
        }

        if (world.SystemOf<Kidnap.TownDutySystem>() is { } town)
        {
            foreach (var duty in town.Duties)
            {
                if (duty.Member == carrier && duty.Kind == Kidnap.TownDutyKind.Cage && duty.Target is { } id)
                    return world.Fixtures.Find(id);
            }
        }

        return null;
    }
}
