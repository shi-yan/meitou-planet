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
    /// Drop affected meshes before the next sweep. An old build in progress cannot publish over the new request.
    /// </summary>
    internal void Refresh(World world, PlanetFace face)
    {
        var placements = new List<BuildingPlacement>();
        foreach (var site in world.Buildings.All)
        {
            if (site.Face != face || site.Stowed) continue;
            if (SaveNavSeed.PlayerPlacement(_db, site, _builds) is { } placement) placements.Add(placement);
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
