using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// Keeps Mars paint and biome generation off the render thread. Home edits remain independent even at matching local coordinates.
/// </summary>
internal sealed class MarsMaterialWindow
{
    /// <summary>
    /// An in-flight result belongs to the landscape that requested it.
    /// </summary>
    MarsLandscape? _owner;

    /// <summary>
    /// Last generated window, kept across crossings to avoid rebuilding on a round trip.
    /// </summary>
    GroundMaps _maps = GroundMaps.Empty;

    /// <summary>
    /// Zone the current or pending window is centred on.
    /// </summary>
    ZoneCoordinate? _centre;

    /// <summary>
    /// One job at a time. The worker owns its own terrain reader.
    /// </summary>
    Task<GroundMaps>? _pending;

    /// <summary>
    /// No unfinished material reads.
    /// </summary>
    internal bool Idle => _pending is null;

    /// <summary>
    /// Null selects the live home maps. Ocean charts have no edits. Rebuild before the eye reaches the outer two rings.
    /// </summary>
    internal GroundMaps? Update(PlanetFace face, MarsLandscape? landscape, Vector3 eye)
    {
        if (_pending is { IsCompleted: true } ready)
        {
            _pending = null;
            _maps = ready.GetAwaiter().GetResult();
        }

        if (face == PlanetFace.PositiveY) return null;
        if (landscape is null || landscape.Face != face) return GroundMaps.Empty;
        if (!ReferenceEquals(_owner, landscape))
        {
            if (_pending is not null) return GroundMaps.Empty;

            _owner = landscape;
            _maps = GroundMaps.Empty;
            _centre = null;
        }

        // The chased pilot can be across a seam while the camera boom still ends on the previous chart.
        const int edge = WorldLayout.HalfWorldSize;
        var zone = new SurfacePosition(face, Math.Clamp(eye.X, -edge, edge), Math.Clamp(eye.Z, -edge, edge)).Zone.Local;
        if (_pending is not null) return _maps;
        if (_centre is { } c && Math.Abs(c.X - zone.X) < 2 && Math.Abs(c.Y - zone.Y) < 2) return _maps;

        _centre = zone;
        var before = _maps;
        _pending = BackgroundWork.Run(() => landscape.Window(zone, before));
        return _maps;
    }
}
