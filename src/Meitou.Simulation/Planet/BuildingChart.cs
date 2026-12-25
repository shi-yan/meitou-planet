using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Saving;

namespace Meitou.Simulation.Planet;

/// <summary>
/// Runtime buildings on a chart without authored levels. Both physics paths and the mesh worker read the same placement overlay.
/// </summary>
internal sealed class BuildingChart : IDisposable
{
    /// <summary>
    /// Installed building definitions.
    /// </summary>
    readonly GameDatabase _db;

    /// <summary>
    /// Membership rules by building record.
    /// </summary>
    readonly Dictionary<string, BuildingBuildData?> _builds = new(StringComparer.Ordinal);

    /// <summary>
    /// Current placements and terrain edits.
    /// </summary>
    readonly NavRuntimeBuildings _runtime;

    /// <summary>
    /// Only zones in reach of a site need polygon meshes.
    /// </summary>
    readonly HashSet<ZoneCoordinate> _coverage = [];

    /// <summary>
    /// Mesh publication belongs to this chart alone.
    /// </summary>
    readonly NavMeshService _builder;

    /// <summary>
    /// Tick-local walker queries.
    /// </summary>
    internal KenshiNavigation Navigation { get; }

    /// <summary>
    /// Buildings only. RagdollCharts supplies ground and excludes home map features.
    /// </summary>
    internal RagdollGeometry Geometry { get; }

    /// <summary>
    /// Door keys use globally unique building ids, so the host can change a door through its usual table.
    /// </summary>
    internal BuildingChart(GameInstall install, GameDatabase db, PlanetTerrain terrain, PlanetFace face, NavSystem home)
    {
        _db = db;
        _runtime = new() { Chart = (terrain, face) };
        var levels = new WorldLevelData();
        float Ground(float x, float z) => (float)terrain.RayHeight(PlanetSurface.Resolve(face, x, z));

        var walk = new NavmeshWalkability(home.Walkability, Ground);
        _builder = new(install, db, levels, walk, home.Builder.Settings, runtime: _runtime) { Covered = false };
        walk.KeepStanding = _builder.KeepAt;
        Navigation = new(_builder, _runtime, face, false, _coverage);
        Geometry = new(install, db, levels, Ground, _runtime, synchronous: true);
    }

    /// <summary>
    /// Project a nearby rigid placement onto the chart whose tiles it can touch. The owner and door key stay on the original site.
    /// </summary>
    internal static bool Project(PlanetFace view, PlanetFace owner, Vector3 point, Quaternion rotation, float margin,
        out Vector3 position, out Quaternion facing)
    {
        position = point;
        facing = rotation;
        if (view == owner) return true;
        if (Math.Max(Math.Abs(point.X), Math.Abs(point.Z)) < WorldLayout.HalfWorldSize - margin) return false;

        var address = new SurfacePosition(owner, point.X, point.Z, point.Y);
        if (!PlanetSurface.TryView(view, address, margin, out var at, out double turn)) return false;

        position = new((float)at.X, point.Y, (float)at.Z);
        facing = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)turn) * rotation;
        return true;
    }

    /// <summary>
    /// Drop affected meshes before the next sweep. An old build in progress cannot publish over the new request.
    /// </summary>
    internal void Refresh(World world, PlanetFace face)
    {
        var placements = new List<BuildingPlacement>();
        foreach (var site in world.Buildings.All)
        {
            if (site.Stowed) continue;
            if (!Project(face, site.Face, site.Position, site.Rotation, NavRuntimeBuildings.Reach, out var at, out var rotation)) continue;
            if (SaveNavSeed.PlayerPlacement(_db, site, _builds) is not { } placement) continue;

            placements.Add(placement with { Zone = WorldLayout.ZoneOf(at.X, at.Z), Position = at, Rotation = rotation });
        }

        var affected = _runtime.ReplaceAll(placements, out bool changed);
        if (!changed) return;

        Navigation.Invalidate(affected);
        _coverage.Clear();
        foreach (var placement in placements) _coverage.UnionWith(NavRuntimeBuildings.ZonesReached(placement.Position));
    }

    /// <summary>
    /// Stop all reads before the host closes the maps.
    /// </summary>
    public void Dispose()
    {
        _builder.Dispose();
        Geometry.Dispose();
    }
}
