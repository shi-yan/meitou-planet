using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;
using static Meitou.Simulation.Planet.PlanetNavigation;

namespace Meitou.Simulation.Planet;

/// <summary>
/// Streams Kenshi level geometry on the home face. The host owns the dedicated NavSystem and disposes it after the world.
/// </summary>
internal sealed class KenshiNavigation(NavSystem service, bool hostStreams)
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
    readonly NavmeshWalkability _walk = new(service.Walkability);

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
    internal static bool Covers(SurfacePosition p) =>
        p.Face == Home && Math.Max(Math.Abs(p.X), Math.Abs(p.Z)) <= WorldLayout.HalfWorldSize - PlanetTerrain.CoastWidth;

    /// <summary>
    /// Collect all users before evicting anything. Never let a pending tile answer through the open-ground fallback.
    /// </summary>
    internal void Stream(World world, PlanetSpace space)
    {
        if (!hostStreams) RequestTiles(world, space);

        _walk.SetWorld(service.Walkability.World);
        _walk.TickStarts(world.Tick, world.TickSeconds);
    }

    /// <summary>
    /// Simulation-only hosts request their own tiles.
    /// </summary>
    void RequestTiles(World world, PlanetSpace space)
    {
        _wanted.Clear();
        foreach (ref readonly var actor in world.Characters.Next)
        {
            if (!actor.Alive || actor.Surface.Face != Home) continue;
            if (space.LoadedZones is { } loaded && !loaded.Contains(actor.Surface.Zone)) continue;

            Include(actor.Surface, space.LoadedZones);
        }

        var patches = space.Terrain.Patches(Home);
        bool changed = !ReferenceEquals(service.Runtime.Terrain.Current, patches);
        var dropped = _requests.Keys.Where(z => changed || !_wanted.Contains(z)).ToArray();
        if (dropped.Length > 0) service.UnloadZones(dropped);
        foreach (var zone in dropped) _requests.Remove(zone);
        if (changed) service.Runtime.Terrain.Publish(patches);

        foreach (var zone in _wanted)
        {
            if (!_requests.TryGetValue(zone, out var task) || task.IsCanceled) _requests[zone] = service.LoadZone(zone);
            else if (task.IsFaulted) task.GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Drop the world's tile claims before returning the service to its host.
    /// </summary>
    internal void Release()
    {
        if (_requests.Count > 0) service.UnloadZones(_requests.Keys.ToArray());

        _requests.Clear();
        _walk.SetWorld(NavWorld.Empty);
    }

    /// <summary>
    /// Include a diagonal only when the actor is also close to the second border.
    /// </summary>
    void Include(SurfacePosition p, IReadOnlySet<PlanetZone>? loaded)
    {
        const int edge = WorldLayout.HalfWorldSize - PlanetTerrain.CoastWidth;
        if (Math.Max(Math.Abs(p.X), Math.Abs(p.Z)) > edge + Reach) return;

        var first = WorldLayout.ZoneOf(p.X - Reach, p.Z - Reach);
        var last = WorldLayout.ZoneOf(p.X + Reach, p.Z + Reach);
        for (int x = first.X; x <= last.X; x++)
        for (int z = first.Y; z <= last.Y; z++)
        {
            var zone = new ZoneCoordinate(x, z);
            if (loaded is null || loaded.Contains(new(Home, zone))) _wanted.Add(zone);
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
        if (_walk.AwaitsMesh(a.X, a.Z) || _walk.AwaitsMesh(b.X, b.Z)) return Passage.Pending;
        if (!_walk.TryStand(a.X, a.Z, a.Y, out a.Y) || !_walk.TryStand(b.X, b.Z, a.Y, out b.Y)) return Passage.Blocked;

        var delta = new Vector2(b.X - a.X, b.Z - a.Z);
        if (Vector2.DistanceSquared(_walk.Slide(a, delta, (float)radius), delta) > 1e-8f) return Passage.Blocked;
        if (!_walk.LineOfSight(a, b)) return Passage.Blocked;

        height = b.Y;
        return Passage.Clear;
    }

    /// <summary>
    /// Select the closest reachable layer, falling back to ground for a distant goal.
    /// </summary>
    internal double Floor(SurfacePosition at, double near, double ground)
    {
        var p = Local(at);
        if (_walk.AwaitsMesh(p.X, p.Z)) return ground;

        return _walk.TryStand(p.X, p.Z, (float)near, out float y) ? y : ground;
    }

    /// <summary>
    /// Ask the native polygon pathfinder for a local corridor, excluding provisional or partial results.
    /// </summary>
    internal IEnumerable<SurfacePosition> Corridor(SurfacePosition start, SurfacePosition target)
    {
        if (!Covers(start) || !Covers(target)) yield break;

        var a = Local(start);
        var b = Local(target);
        if (_walk.AwaitsMesh(a.X, a.Z) || _walk.AwaitsMesh(b.X, b.Z)) yield break;

        var path = _walk.FindPath(a, b);
        if (!path.Found || path.IsProvisional || Vector3.DistanceSquared(path.Points[^1], b) > 4) yield break;

        for (int i = 1; i < path.Points.Count - 1; i++)
        {
            var point = path.Points[i];
            yield return new(Home, point.X, point.Z, point.Y);
        }
    }

    /// <summary>
    /// Local coordinates are meaningful only inside the home chart.
    /// </summary>
    static Vector3 Local(SurfacePosition p) => new((float)p.X, (float)p.Height, (float)p.Z);
}
