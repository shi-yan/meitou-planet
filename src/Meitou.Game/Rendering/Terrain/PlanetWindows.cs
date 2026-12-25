using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// Read-only chart sources owned by one renderer. Speculative reads use an independent handle.
/// </summary>
internal sealed class PlanetWindows(TerrainHeightmap home, string marsPath) : IDisposable
{
    /// <summary>
    /// Open the second continent only on first use.
    /// </summary>
    TerrainHeightmap? _mars;

    /// <summary>
    /// One complete change of chart, published together when the fine texture is ready.
    /// </summary>
    internal sealed record Chart(PlanetFace Face, ushort[] Coarse, HeightWindow Fine, TerrainHeightBounds Bounds);

    /// <summary>
    /// A single speculative coarse grid. The home revision prevents publishing terrain from before an edit.
    /// </summary>
    (PlanetFace Face, TerrainPatches? Revision, Task<ushort[]>? Read) _ahead;

    /// <summary>
    /// Start the continent-wide read a zone before the shared ocean edge. The worker owns its source even if the camera turns back.
    /// </summary>
    internal void Prepare(PlanetFace face, float x)
    {
        const float approach = WorldLayout.HalfWorldSize - WorldLayout.ZoneSize;
        PlanetFace target;
        if (face == PlanetFace.PositiveY && x >= approach) target = PlanetFace.PositiveX;
        else if (face == PlanetFace.PositiveX && x <= -approach) target = PlanetFace.PositiveY;
        else return;

        if (_ahead.Read is not null || home.FilePath is not { } path) return;

        var edits = home.Edits;
        var revision = target == PlanetFace.PositiveY ? edits?.Current : null;
        _ahead = (target, revision, BackgroundWork.Run(() =>
        {
            using var map = target == PlanetFace.PositiveY ? TerrainHeightmap.Open(path, edits) : TerrainHeightmap.OpenUnrepaired(marsPath);
            return Coarse(map);
        }));
    }

    /// <summary>
    /// Reuse a finished read for the requested chart only. Never wait on another worker from the window thread.
    /// </summary>
    internal ushort[]? TakePrepared(PlanetFace face)
    {
        var ready = _ahead;
        _ahead = default;
        if (ready.Face != face || ready.Read is not { IsCompletedSuccessfully: true }) return null;
        if (face == PlanetFace.PositiveY && !ReferenceEquals(ready.Revision, home.Edits?.Current)) return null;

        return ready.Read.Result;
    }

    /// <summary>
    /// The coarse grid for a loaded face or an open ocean.
    /// </summary>
    static ushort[] Coarse(TerrainHeightmap? map)
    {
        const int stride = WorldFrame.CoarseStep;
        const int side = WorldLayout.WorldSize / (stride * WorldLayout.SampleSpacing) + 1;
        if (map is null) return new ushort[side * side];

        var window = map.ReadWindow(0, 0, side, side, stride);
        Taper(window);
        return window.Raw;
    }

    /// <summary>
    /// The global low resolution grid and just the window under the new camera.
    /// </summary>
    internal Chart Read(PlanetFace face, int column, int row, int cells, int step, ushort[]? prepared = null)
    {
        const int stride = WorldFrame.CoarseStep;
        const int side = WorldLayout.WorldSize / (stride * WorldLayout.SampleSpacing) + 1;
        var coarse = prepared ?? Coarse(Source(face));
        var fine = Window(face, column, row, cells + 1, step);
        return new(face, coarse, fine, new(coarse, side, fine));
    }

    /// <summary>
    /// The active window worker owns both regular handles.
    /// </summary>
    TerrainHeightmap? Source(PlanetFace face) => face switch
    {
        PlanetFace.PositiveY => home,
        PlanetFace.PositiveX => _mars ??= TerrainHeightmap.OpenUnrepaired(marsPath),
        _ => null
    };

    /// <summary>
    /// Use the same coast as the simulation. Open water requires no heightmap reads.
    /// </summary>
    internal HeightWindow Window(PlanetFace face, int column, int row, int side, int step)
    {
        var source = Source(face);
        if (source is null) return new(column, row, step, side, side, new ushort[side * side]);

        var window = source.ReadWindow(column, row, side, side, step);
        Taper(window);
        return window;
    }

    /// <summary>
    /// Leave inland samples untouched so the native map stays bit-identical.
    /// </summary>
    internal static void Taper(HeightWindow window) => PlanetTerrain.Taper(window);

    /// <inheritdoc/>
    public void Dispose() => _mars?.Dispose();
}
