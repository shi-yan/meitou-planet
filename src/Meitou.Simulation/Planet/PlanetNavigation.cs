using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Planet;

/// <summary>
/// Local queries in one planetary world. Never consult the flat world's unqualified X/Z navigation data.
/// </summary>
public sealed class PlanetNavigation(PlanetTerrain terrain)
{
    /// <summary>
    /// Flight obstacles and local foot clearance share the same deterministic layouts.
    /// </summary>
    public PlanetCanopy? Canopy { get; internal set; }

    /// <summary>
    /// Building floors at a prospective dismount. Bare charts have terrain only.
    /// </summary>
    public IWalkability? Floors(SurfacePosition point) => Mesh(point)?.Walk;

    /// <summary>
    /// Inland detours against this tick's navigation snapshot.
    /// </summary>
    internal PlanetRoutes Routes { get; private set; } = new();

    #region Streaming

    /// <summary>
    /// Dedicated home-face level service. Ownership and disposal stay with the host.
    /// </summary>
    internal KenshiNavigation? Kenshi { get; private set; }

    /// <summary>
    /// Asset source for charts created on the first placement.
    /// </summary>
    NavSystem? _home;

    /// <summary>
    /// Keep geometry stable across removals so cached body tiles see the revision change.
    /// </summary>
    readonly Dictionary<PlanetFace, BuildingChart> _charts = [];

    /// <summary>
    /// Last structural and carrier changes applied to the overlays.
    /// </summary>
    (long Revision, int Moves) _seen = (-1, 0);

    /// <summary>
    /// Synchronize all charts independently of camera selection.
    /// </summary>
    internal void Stream(World world, PlanetSpace space)
    {
        if (_home is null) return;

        Kenshi!.Stream(world, space);
        Canopy?.Refresh(world);
        var current = (world.Buildings.Revision, world.Buildings.Moves);
        if (_seen != current)
        {
            foreach (var face in Enum.GetValues<PlanetFace>())
            {
                if (face == PlanetFace.PositiveY || _charts.ContainsKey(face)) continue;
                if (!world.Buildings.All.Any(site => !site.Stowed
                    && BuildingChart.Project(face, site.Face, site.Position, site.Rotation, NavRuntimeBuildings.Reach, out _, out _))) continue;

                _charts.Add(face, _home.BuildingChart(terrain, face));
            }

            foreach (var (face, chart) in _charts) chart.Refresh(world, face);
            _seen = current;
        }

        foreach (var chart in _charts.Values) chart.Navigation.Stream(world, space);
        Routes.Refresh(this);
    }

    /// <summary>
    /// Stop the world's own builders and release standalone requests on the host service.
    /// </summary>
    internal void Release()
    {
        Canopy?.Dispose();
        Kenshi?.Release();
        foreach (var chart in _charts.Values) chart.Dispose();
        _charts.Clear();
        Routes = new();
    }

    /// <summary>
    /// Physics also queries charts whose first building appeared after a body was created.
    /// </summary>
    public RagdollGeometry? Buildings(PlanetFace face) => _charts.GetValueOrDefault(face)?.Geometry;

    /// <summary>
    /// The native mesh responsible for this address, if any.
    /// </summary>
    internal KenshiNavigation? Mesh(SurfacePosition point)
    {
        var mesh = point.Face == PlanetFace.PositiveY ? Kenshi : _charts.GetValueOrDefault(point.Face)?.Navigation;
        return mesh?.Contains(point) == true ? mesh : null;
    }

    /// <summary>
    /// Bind once before the first tick. The service must use this world's original Kenshi map and be exclusive to this planet.
    /// </summary>
    public void AttachKenshi(NavSystem service) => AttachKenshi(service, false);

    /// <summary>
    /// The interactive client already streams the level tiles for the population.
    /// </summary>
    internal void AttachKenshi(NavSystem service, bool hostStreams)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (Kenshi is not null || !terrain.HasTerrain(PlanetFace.PositiveY)) throw new InvalidOperationException(nameof(AttachKenshi));

        _home = service;
        Kenshi = new(service.Builder, service.Runtime, PlanetFace.PositiveY, hostStreams);
    }

    /// <summary>
    /// External streaming gate. Null allows on-demand terrain reads everywhere.
    /// </summary>
    internal IReadOnlySet<PlanetZone>? Loaded { get; set; }

    #endregion

    #region Collision

    /// <summary>
    /// Static geometry supplied by the host at tick boundaries.
    /// </summary>
    PlanetWall[] _walls = [];

    /// <summary>
    /// Publish an immutable snapshot. Walkers sweep their next step again even on a cached route.
    /// </summary>
    public void SetWalls(IEnumerable<PlanetWall> walls)
    {
        _walls = walls.ToArray();
        Routes = new();
    }

    /// <summary>
    /// Missing data suspends the order. Only a known obstruction initiates a detour.
    /// </summary>
    internal enum Passage { Clear, Pending, Blocked }

    /// <summary>
    /// Horizontal collision shared by walking and airborne segments.
    /// </summary>
    internal bool WallBetween(SurfacePosition from, SurfacePosition to, double radius)
    {
        if (_walls.Length == 0) return false;

        var arc = new PlanetWall.Arc(PlanetSurface.Direction(from), PlanetSurface.Direction(to));
        foreach (var wall in _walls)
        {
            if (wall.Blocks(arc, radius)) return true;
        }

        return false;
    }

    /// <summary>
    /// Test the complete short leg. A zone is an intersection of great-circle half-spaces, so an arc with both ends inside cannot leave it.
    /// </summary>
    internal Passage Sweep(SurfacePosition from, SurfacePosition to, double radius) => Sweep(from, to, radius, out _);

    /// <summary>
    /// Return the floor reached by this leg, including an elevated floor in a building.
    /// </summary>
    internal Passage Sweep(SurfacePosition from, SurfacePosition to, double radius, out double height, double? length = null)
    {
        height = WorldWater.Height;
        if (Loaded is not null && !Resident(from, to)) return Passage.Pending;
        if (WallBetween(from, to, radius)) return Passage.Blocked;

        if (from.Face == to.Face && !terrain.HasTerrain(from.Face) && !_charts.ContainsKey(from.Face)) return Passage.Clear;
        double distance = length ?? PlanetSurface.Distance(from, to);
        const double spacing = WorldLayout.SampleSpacing / 4.0;
        var previous = from;
        if (distance > spacing)
        {
            var frame = PlanetSurface.Frame(from);
            var motion = SurfaceMotion.Towards(from, frame, to);
            for (double d = spacing; d < distance; d += spacing)
            {
                var sample = motion.Sample(frame, d);
                var result = Segment(previous, sample, radius, out height);
                if (result != Passage.Clear) return result;

                previous = sample with { Height = height };
            }
        }

        return Segment(previous, to, radius, out height);
    }

    /// <summary>
    /// Apply polygon layers where available, otherwise sample the local terrain.
    /// </summary>
    Passage Segment(SurfacePosition from, SurfacePosition to, double radius, out double height)
    {
        if (to.Face != PlanetFace.PositiveY && Canopy?.BlocksFoot(to, radius) == true)
        {
            height = from.Height;
            return Passage.Blocked;
        }

        if (from.Face == to.Face && Mesh(to) is { } mesh && mesh.Contains(from))
            return mesh.Step(from, to, radius, out height);

        if (from.Face != to.Face)
        {
            height = from.Height;
            if (Mesh(from) is { } leaving && Boundary(from, to) is { } exit)
            {
                var result = leaving.Step(from, exit, radius, out height);
                if (result != Passage.Clear) return result;
            }

            if (Mesh(to) is { } arriving && Boundary(to, from) is { } entry)
                return arriving.Step(entry with { Height = height }, to, radius, out height);
        }

        height = terrain.TravelHeight(to);
        return Steep(to) ? Passage.Blocked : Passage.Clear;
    }

    /// <summary>
    /// Clip a short sweep to the closed chart. Each side checks its own building polygons up to the crossing.
    /// </summary>
    static SurfacePosition? Boundary(SurfacePosition inside, SurfacePosition outside)
    {
        if (!PlanetSurface.TryView(inside.Face, outside, WorldLayout.SampleSpacing, out var end, out _)) return null;

        const double edge = WorldLayout.HalfWorldSize;
        double dx = end.X - inside.X;
        double dz = end.Z - inside.Z;
        double Limit(double x, double d) => d == 0 ? 1 : (Math.CopySign(edge, d) - x) / d;
        double t = Math.Clamp(Math.Min(Limit(inside.X, dx), Limit(inside.Z, dz)), 0, 1);

        return inside with { X = inside.X + dx * t, Z = inside.Z + dz * t };
    }

    /// <summary>
    /// Seed a prospective destination with a floor near the walker when both are inside the native mesh.
    /// </summary>
    internal SurfacePosition Destination(SurfacePosition from, SurfacePosition to)
    {
        if (Mesh(to) is not { } mesh) return to;

        return to with { Height = mesh.Floor(to, from.Height) ?? terrain.TravelHeight(to) };
    }

    /// <summary>
    /// Bisect only at changes of address. Stop at the precision used to snap zone lines.
    /// </summary>
    bool Resident(SurfacePosition from, SurfacePosition to)
    {
        if (!Loaded!.Contains(from.Zone) || !Loaded.Contains(to.Zone)) return false;
        if (from.Zone == to.Zone) return true;

        var a = PlanetSurface.Direction(from);
        var b = PlanetSurface.Direction(to);
        if ((a - b).Length * PlanetSurface.Radius <= 1e-8) return true;

        var middle = PlanetSurface.FromCartesian((a + b).Normalized() * PlanetSurface.Radius);
        return Resident(from, middle) && Resident(middle, to);
    }

    /// <summary>
    /// Use the navigation terrain's even-sample diagonal, sea floor clamp and dry triangle slope threshold.
    /// Heights include edits and the coastal taper of the addressed face.
    /// </summary>
    bool Steep(SurfacePosition point)
    {
        if (!terrain.HasTerrain(point.Face)) return false;

        const int size = WorldLayout.SampleSpacing * NavTerrainTriangles.SampleStep;
        const int last = WorldLayout.HalfWorldSize - size;
        double x = Math.Min(last, Math.Floor(point.X / size) * size);
        double z = Math.Min(last, Math.Floor(point.Z / size) * size);
        double a = terrain.TravelHeight(new(point.Face, x, z));
        double b = point.X - x > point.Z - z
            ? terrain.TravelHeight(new(point.Face, x + size, z))
            : terrain.TravelHeight(new(point.Face, x, z + size));
        double c = terrain.TravelHeight(new(point.Face, x + size, z + size));
        if (NavTerrainTriangles.Water(a <= WorldWater.Height, b <= WorldWater.Height, c <= WorldWater.Height)) return false;

        double limit = size * ZoneGeometryGatherer.TerrainSlopeRise;
        return (a - b) * (a - b) + (c - b) * (c - b) > limit * limit;
    }

    #endregion
}
