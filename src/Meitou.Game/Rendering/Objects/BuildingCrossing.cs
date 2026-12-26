using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Objects;

/// <summary>
/// Keep already drawn runtime parts in view for the first frames of a chart switch. Only the renderer uses these poses.
/// The normal zone layout supplies the new interiors, door hulls and collision data.
/// </summary>
sealed class BuildingCrossing
{
    /// <summary>
    /// Resident parts grouped by the runtime key before the host replaces each placement with its new chart coordinates.
    /// </summary>
    readonly Dictionary<string, (BuildingPlacement Site, List<(PlacedMesh Part, long Since)> Parts)> _sites = new(StringComparer.Ordinal);

    /// <summary>
    /// Save no GPU references or pending loads. A building can have many parts with different arrival times.
    /// </summary>
    internal BuildingCrossing(WorldObjects objects, IEnumerable<ObjectStreamer.Zone> zones)
    {
        foreach (var zone in zones)
        {
            var placements = objects.RuntimeIn(zone.Coordinate);
            if (placements.Count == 0) continue;

            foreach (var site in placements)
                if (site.WorldY.HasValue && site.InstanceId == site.Key) _sites[site.Key] = (site, []);

            foreach (var instance in zone.Real)
            {
                if (instance.Gpu is null || instance.TexturesPending || instance.Appeared == 0) continue;

                var part = instance.Placed;
                if (_sites.TryGetValue(part.PlacementId, out var entry)) entry.Parts.Add((part, instance.Appeared));
            }
        }
    }

    /// <summary>
    /// Preserve each part's offset from its placement, including the chart turn. Changed or removed buildings follow ordinary streaming.
    /// </summary>
    internal ZoneObjects? Project(WorldObjects objects, ZoneCoordinate zone, out Dictionary<string, long> ages)
    {
        ZoneObjects? result = null;
        ages = new(StringComparer.Ordinal);
        foreach (var site in objects.RuntimeIn(zone))
        {
            if (!_sites.TryGetValue(site.Key, out var entry) || entry.Parts.Count == 0) continue;

            var old = entry.Site;
            if (old.BuildingId != site.BuildingId || old.DestroyedOverride != site.DestroyedOverride || !site.WorldY.HasValue) continue;
            if (!Matrix4x4.Invert(Pose(old), out var inverse)) continue;

            var shift = inverse * Pose(site);
            result ??= new ZoneObjects { Zone = zone };
            foreach (var (part, since) in entry.Parts)
            {
                result.Items.Add(part with { Transform = part.Transform * shift });
                ages[part.PlacementId] = Math.Max(ages.GetValueOrDefault(part.PlacementId), since);
            }
        }
        return result;
    }

    /// <summary>
    /// Runtime placements store absolute altitude separately.
    /// </summary>
    static Matrix4x4 Pose(BuildingPlacement site) =>
        WorldObjectLayout.InstanceTransform(site.Position with { Y = site.WorldY!.Value }, site.Rotation, Vector3.One);
}
