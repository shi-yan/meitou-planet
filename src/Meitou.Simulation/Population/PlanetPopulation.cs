using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Factions;

namespace Meitou.Simulation.Population;

/// <summary>
/// A home-only squad normally follows the original activation grid. A traveller follows players on the sphere, including across an edge.
/// </summary>
internal enum SurfaceInterest
{
    /// <summary>
    /// Use the home grid.
    /// </summary>
    Home,

    /// <summary>
    /// No player nearby.
    /// </summary>
    Away,

    /// <summary>
    /// Nearby but waiting for terrain.
    /// </summary>
    Waiting,

    /// <summary>
    /// At least one nearby member has resident terrain.
    /// </summary>
    Ready
}

/// <summary>
/// Query current members without materializing a list or searching the entire character table for each squad.
/// </summary>
internal struct PlanetPopulation
{
    /// <summary>
    /// Best match so far. A loaded but distant zone cannot satisfy a different member's proximity check.
    /// </summary>
    SurfaceInterest _interest;

    /// <summary>
    /// Whether home members were checked only against players across an edge.
    /// </summary>
    bool _skippedHome;

    /// <summary>
    /// Stop at the first off-home member for rules that only apply to the original map.
    /// </summary>
    bool _detectOnly;

    /// <summary>
    /// Whether any member lives outside the planar simulation.
    /// </summary>
    internal static bool Travelling(World world, Platoon p)
    {
        if (world.Planet is null) return false;

        var query = new PlanetPopulation { _detectOnly = true };
        query.Visit(world, p, null);
        return query._interest == SurfaceInterest.Away;
    }

    /// <summary>
    /// Resolve the squad as a unit. Only mixed squads need another look at home members preceding the first traveller.
    /// </summary>
    internal static SurfaceInterest Interest(World world, Platoon p) => Resolve(world, p, null);

    /// <summary>
    /// Town squads can leave town before acquiring a platoon.
    /// </summary>
    internal static SurfaceInterest Interest(World world, Squad squad) => Resolve(world, null, squad);

    /// <summary>
    /// The first pass skips inland home members until a remote member establishes that this squad uses planetary proximity.
    /// </summary>
    static SurfaceInterest Resolve(World world, Platoon? p, Squad? squad)
    {
        if (world.Planet is null) return SurfaceInterest.Home;

        // On the home map a moving stand-in has left the saved member positions behind.
        if (p is { State: PlatoonState.Unloaded } && (p.Stored?.Anchor ?? p.Saved?.Anchor) is { } anchor
            && Vector2.DistanceSquared(p.Position, anchor) > 1 && !Travelling(world, p))
        {
            var point = new SurfacePosition(PlanetFace.PositiveY, p.Position.X, p.Position.Y);
            if (!NearEdge(point, WorldLayout.ZoneSize) || !Nearby(world, point, edgeOnly: true)) return SurfaceInterest.Home;
            return Readiness(world, point);
        }

        var query = new PlanetPopulation();
        query.Visit(world, p, squad);
        if (query._skippedHome && query._interest is SurfaceInterest.Away or SurfaceInterest.Waiting)
            query.Visit(world, p, squad);

        return query._interest;
    }

    /// <summary>
    /// Read only the current representation, including bodies that will reappear with the survivors.
    /// </summary>
    void Visit(World world, Platoon? p, Squad? live)
    {
        if (live is not null) Visit(world, live);
        else if (p is null) return;
        else if (p.State == PlatoonState.Loaded)
        {
            if (world.Squads.Find(p.SquadId) is { } squad) Visit(world, squad);
        }
        else if (p.Stored is { } stored)
        {
            foreach (var member in stored.Members)
                if (member.Surface is { } at && Check(world, at)) return;

            foreach (var member in stored.Dead)
                if (member.Surface is { } at && Check(world, at)) return;
        }
        else if (p.Saved is { } saved)
        {
            foreach (var member in saved.Members)
                if (!member.Gone && member.Surface is { } at && Check(world, at)) return;
        }
    }

    /// <summary>
    /// Live members can have crossed a seam since the last save.
    /// </summary>
    void Visit(World world, Squad squad)
    {
        var table = world.Characters;
        foreach (var id in squad.Members)
            if (table.TryResolveNext(id, out int slot) && Check(world, table.Next[slot].Surface)) return;
    }

    /// <summary>
    /// Keep inland home actors on the cheap grid path. Two zone widths conservatively cover chart distortion along the edges.
    /// </summary>
    bool Check(World world, SurfacePosition at)
    {
        if (at.Face != PlanetFace.PositiveY && _interest == SurfaceInterest.Home) _interest = SurfaceInterest.Away;
        if (_detectOnly) return _interest == SurfaceInterest.Away;

        bool edgeOnly = _interest == SurfaceInterest.Home;
        if (edgeOnly)
        {
            _skippedHome = true;
            if (!NearEdge(at, WorldLayout.ZoneSize)) return false;
        }

        if (!Nearby(world, at, edgeOnly: edgeOnly)) return false;

        _interest = Readiness(world, at);
        return _interest == SurfaceInterest.Ready;
    }

    /// <summary>
    /// Check the zone of the member that supplied the match.
    /// </summary>
    static SurfaceInterest Readiness(World world, SurfacePosition at) =>
        world.Planet!.LoadedZones?.Contains(at.Zone) == false ? SurfaceInterest.Waiting : SurfaceInterest.Ready;

    /// <summary>
    /// A conservative bound before computing an arc across charts.
    /// </summary>
    static bool NearEdge(SurfacePosition at, double range) =>
        Math.Max(Math.Abs(at.X), Math.Abs(at.Z)) >= WorldLayout.HalfWorldSize - 2 * range;

    /// <summary>
    /// Player range is measured on the surface even when two charts have identical local coordinates.
    /// </summary>
    internal static bool Nearby(World world, SurfacePosition at, double range = WorldLayout.ZoneSize, bool edgeOnly = false)
    {
        var table = world.Characters;
        foreach (int slot in table.Slots(ColdColumn.Player))
        {
            ref readonly var actor = ref table.Next[slot];
            if (!actor.Alive || edgeOnly && actor.Surface.Face == PlanetFace.PositiveY) continue;
            if (actor.Surface.Face == at.Face)
            {
                if (Math.Abs(actor.Surface.X - at.X) > 2 * range || Math.Abs(actor.Surface.Z - at.Z) > 2 * range) continue;
            }
            else if (!NearEdge(at, range)) continue;

            if (PlanetSurface.Distance(actor.Surface, at) <= range) return true;
        }

        return false;
    }
}
