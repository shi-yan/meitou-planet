using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// Hold nearby mesh casters in the next chart until its normal layout replaces each zone. Grass pages depend on the old height grid and reload.
/// </summary>
internal static class FoliageCrossing
{
    /// <summary>
    /// Only cover the local crossing. Zone jobs, cull buffers and bounding spheres never migrate.
    /// </summary>
    internal static Dictionary<ZoneCoordinate, FoliageZoneState> Carry(IEnumerable<FoliageZoneState> states, PlanetFace from, PlanetFace to, Vector2 target)
    {
        var result = new Dictionary<ZoneCoordinate, FoliageZoneState>();
        if (!PlanetSurface.TryView(from, new(to, target.X, target.Y), WorldLayout.ZoneSize, out var centre, out _)) return result;

        var previous = new Vector2((float)centre.X, (float)centre.Z);
        foreach (var state in states)
        {
            var nearest = Vector2.Clamp(previous, new(state.X0, state.Z0), new(state.X0 + WorldLayout.ZoneSize, state.Z0 + WorldLayout.ZoneSize));
            if (Vector2.DistanceSquared(previous, nearest) > WorldLayout.ZoneSize * WorldLayout.ZoneSize) continue;

            foreach (var group in state.Groups) Transfer(group, previous, from, to, result);
        }

        return result;
    }

    /// <summary>
    /// A rotated source group may touch several destination culling boxes.
    /// </summary>
    static void Transfer(FoliageGroup group, Vector2 previous, PlanetFace from, PlanetFace to, Dictionary<ZoneCoordinate, FoliageZoneState> result)
    {
        var pieces = new Dictionary<ZoneCoordinate, List<FoliageInstanceRecord>>();
        foreach (var source in group.Instances)
        {
            var pos = new Vector2(source.Ground.X, source.Ground.Y);
            if (Vector2.DistanceSquared(previous, pos) > WorldLayout.ZoneSize * WorldLayout.ZoneSize) continue;
            if (Project(source, from, to) is not { } item) continue;

            var zone = WorldLayout.ZoneOf(item.Ground.X, item.Ground.Y);
            if (!pieces.TryGetValue(zone, out var list)) pieces[zone] = list = [];
            list.Add(item);
        }

        foreach (var (zone, instances) in pieces)
        {
            if (!result.TryGetValue(zone, out var state))
            {
                var (x, z) = WorldLayout.ZoneOrigin(zone);
                state = new FoliageZoneState { Zone = zone, X0 = (float)x, Z0 = (float)z, Ready = true, Crossing = true,
                    MinY = float.MaxValue, MaxY = float.MinValue };
                result.Add(zone, state);
            }

            state.MinY = Math.Min(state.MinY, group.Zone.MinY);
            state.MaxY = Math.Max(state.MaxY, group.Zone.MaxY);
            state.Instances += instances.Count;
            state.Groups.Add(new FoliageGroup
            {
                Asset = group.Asset, BaseRange = group.BaseRange, Transition = group.Transition, Far = group.Far, MaxScale = group.MaxScale,
                LaidOut = group.LaidOut, Instances = instances.ToArray(), Zone = state
            });
        }
    }

    /// <summary>
    /// Resolve an overhanging root back to its owner before turning into the new view, including the third face at a corner.
    /// </summary>
    internal static FoliageInstanceRecord? Project(FoliageInstanceRecord item, PlanetFace from, PlanetFace to)
    {
        var p = item.Transform.Translation;
        var owner = PlanetSurface.Resolve(from, p.X, p.Z);
        if (!PlanetSurface.TryView(to, owner, 2 * WorldLayout.ZoneSize, out var at, out double turn)) return null;
        if (owner.Face != from) turn += PlanetSurface.ChartTurn(from, owner);

        item.Transform *= Matrix4x4.CreateRotationY((float)turn);
        item.Transform.Translation = new((float)at.X, p.Y, (float)at.Z);
        item.Ground.X = (float)at.X;
        item.Ground.Y = (float)at.Z;
        item.Sphere = default;
        return item;
    }
}
