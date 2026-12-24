using System.Numerics;

namespace Meitou.Data.World;

/// <summary>
/// A fixed tangent chart occupying three by three native zones. Its centre is independent of camera and player order.
/// </summary>
public sealed class PlanetRegion
{
    /// <summary>
    /// Half width of the permanent reservation.
    /// </summary>
    public const int Radius = 3 * WorldLayout.ZoneSize / 2;

    /// <summary>
    /// Native zone at the centre of the reservation.
    /// </summary>
    public ZoneCoordinate Centre { get; }

    /// <summary>
    /// Native physics coordinates of the anchor.
    /// </summary>
    public Vector2 Origin { get; }

    /// <summary>
    /// Planet address at the anchor.
    /// </summary>
    public SurfacePosition Site { get; }

    /// <summary>
    /// Tangent axes at the anchor.
    /// </summary>
    public SurfaceFrame Frame { get; }

    /// <summary>
    /// Keep the whole block on one non-home face so its climate and native home addresses are unambiguous.
    /// </summary>
    public PlanetRegion(ZoneCoordinate centre, SurfacePosition site)
    {
        if (centre.X < 1 || centre.Y < 1 || centre.X >= WorldLayout.ZoneCount - 1 || centre.Y >= WorldLayout.ZoneCount - 1)
            throw new ArgumentOutOfRangeException(nameof(centre));

        Centre = centre;
        Site = site;
        Frame = PlanetSurface.Frame(site);
        var (x, z) = WorldLayout.ZoneOrigin(centre);
        Origin = new Vector2((float)x, (float)z) + new Vector2(WorldLayout.ZoneSize / 2);

        if (site.Face == PlanetFace.PositiveY) throw new ArgumentException("Home uses native coordinates.", nameof(site));
        foreach (int dx in new[] { -Radius, Radius })
        foreach (int dz in new[] { -Radius, Radius })
            if (Address(Origin + new Vector2(dx, dz)).Face != site.Face)
                throw new ArgumentException("Region spans a face boundary.", nameof(site));
    }

    /// <summary>
    /// Project native positions, including border samples for height and climate interpolation.
    /// </summary>
    public SurfacePosition Address(Vector2 point, double height = WorldWater.Height)
    {
        var offset = point - Origin;
        var ray = Frame.Up * PlanetSurface.Radius + Frame.X * offset.X + Frame.Z * offset.Y;
        return PlanetSurface.FromCartesian(ray) with { Height = height };
    }

    /// <summary>
    /// Inverse projection onto the tangent plane. The atlas checks ownership after rounding to native physics precision.
    /// </summary>
    internal bool TryLocal(SurfacePosition point, out Vector2 position)
    {
        position = default;
        if (point.Face != Site.Face) return false;

        var ray = PlanetSurface.Direction(point);
        double facing = Vector3d.Dot(ray, Frame.Up);
        if (facing <= 0) return false;

        var tangent = ray * (PlanetSurface.Radius / facing);
        var local = Origin + new Vector2((float)Vector3d.Dot(tangent, Frame.X), (float)Vector3d.Dot(tangent, Frame.Z));
        position = local;
        return true;
    }
}

/// <summary>
/// Bidirectional routing for one native world. No active face or camera-dependent state.
/// </summary>
public sealed class PlanetAtlas
{
    /// <summary>
    /// Direct ownership of each reserved native zone.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, PlanetRegion> _owners = [];

    /// <summary>
    /// Fixed reservations in installation order.
    /// </summary>
    public IReadOnlyList<PlanetRegion> Regions { get; }

    /// <summary>
    /// Leave a buffer zone between native blocks and reject intersecting bounding circles on the planet.
    /// </summary>
    public PlanetAtlas(params PlanetRegion[] regions)
    {
        Regions = Array.AsReadOnly((PlanetRegion[])regions.Clone());
        for (int i = 0; i < Regions.Count; i++)
        {
            var region = Regions[i];
            var centre = region.Centre;
            for (int j = 0; j < i; j++)
            {
                var other = Regions[j];
                if (Math.Abs(centre.X - other.Centre.X) <= 3 && Math.Abs(centre.Y - other.Centre.Y) <= 3)
                    throw new ArgumentException("Native reservations need a buffer zone.", nameof(regions));

                if (PlanetSurface.Distance(region.Site, other.Site) <= 2 * Math.Sqrt(2) * PlanetRegion.Radius)
                    throw new ArgumentException("Planet reservations are too close.", nameof(regions));
            }

            for (int x = centre.X - 1; x <= centre.X + 1; x++)
            for (int z = centre.Y - 1; z <= centre.Y + 1; z++)
                _owners.Add(new ZoneCoordinate(x, z), region);
        }
    }

    /// <summary>
    /// A new immutable view of the reservations and the currently streamed zones.
    /// </summary>
    public PlanetAtlas WithTiles(IEnumerable<PlanetTile> tiles)
    {
        var next = new PlanetAtlas(Regions.ToArray());
        foreach (var tile in tiles)
        {
            if (!next.CanExtend(tile)) throw new ArgumentException("Invalid streamed planet tile.", nameof(tiles));
            next._owners.Add(tile.Zone, tile.Region);
        }

        return next;
    }

    /// <summary>
    /// Keep extensions on their face and inside disjoint spherical caps around each anchor.
    /// </summary>
    public bool CanExtend(PlanetTile tile)
    {
        var (region, zone) = tile;
        if (!zone.IsInsideGrid || Owner(zone) != null || !Regions.Contains(region)) return false;

        var (left, top) = WorldLayout.ZoneOrigin(zone);
        double limit = double.PositiveInfinity;
        foreach (var other in Regions)
            if (region != other) limit = Math.Min(limit, PlanetSurface.Distance(region.Site, other.Site) / 2);

        for (int i = 0; i <= 1; i++)
        for (int j = 0; j <= 1; j++)
        {
            var corner = new Vector2((float)left + i * WorldLayout.ZoneSize, (float)top + j * WorldLayout.ZoneSize);
            var point = region.Address(corner);
            if (point.Face != region.Site.Face || PlanetSurface.Distance(region.Site, point) >= limit) return false;
        }

        return true;
    }

    /// <summary>
    /// Null designates original Kenshi ground.
    /// </summary>
    public PlanetRegion? Owner(ZoneCoordinate zone) => _owners.GetValueOrDefault(zone);

    /// <summary>
    /// Resolve a native character or camera without consulting any other observer.
    /// </summary>
    public SurfacePosition Address(Vector3 position)
    {
        var owner = Owner(WorldLayout.ZoneOf(position.X, position.Z));
        return owner?.Address(new Vector2(position.X, position.Z), position.Y)
            ?? new SurfacePosition(PlanetFace.PositiveY, position.X, position.Z, position.Y);
    }

    /// <summary>
    /// Only resident points are representable. Never alias an unmounted location to a different continent.
    /// </summary>
    public bool TryLocal(SurfacePosition point, out Vector2 position)
    {
        point.Validate();
        if (point.Face == PlanetFace.PositiveY && Owner(point.Zone.Local) is null)
        {
            position = new Vector2((float)point.X, (float)point.Z);
            return true;
        }

        foreach (var region in Regions)
            if (region.TryLocal(point, out position) && Owner(WorldLayout.ZoneOf(position.X, position.Y)) == region) return true;

        position = default;
        return false;
    }
}
