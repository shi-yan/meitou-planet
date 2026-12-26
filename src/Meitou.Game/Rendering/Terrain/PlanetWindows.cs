using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// Read-only chart sources owned by one renderer. Speculative reads use an independent handle.
/// </summary>
internal sealed class PlanetWindows(TerrainHeightmap home, string marsPath) : IDisposable
{
    /// <summary>
    /// Open the active generated charts on demand.
    /// </summary>
    readonly PlanetChartFiles _atlas = new(home, marsPath);

    /// <summary>
    /// Hold a single projected horizon across nearby detail reads. The worker replaces it on a chart or terrain revision change.
    /// </summary>
    (PlanetFace Face, HeightWindow? Grid, TerrainPatches? Revision) _horizon;

    /// <summary>
    /// One complete change of chart, published together when the fine texture is ready.
    /// </summary>
    internal sealed record Chart(PlanetFace Face, ushort[] Coarse, HeightWindow Fine, TerrainHeightBounds Bounds, TerrainPatches? Revision);

    /// <summary>
    /// One likely landing window, including its coarse heights and culling pyramid. Never share a stream with the main window worker.
    /// </summary>
    (PlanetFace Face, Vector3 Centre, TerrainPatches? Revision, Task<Chart>? Read) _ahead;

    /// <summary>
    /// Reuse the speculative slot for the previous settlement. The GPU textures stay with the renderer.
    /// </summary>
    internal void Remember(Chart chart)
    {
        if (_ahead.Read is { IsCompleted: false } || !ReferenceEquals(home.Edits?.Current, chart.Revision)) return;

        var fine = chart.Fine;
        var (x, z) = fine.WorldOf(fine.Columns / 2, fine.Rows / 2);
        _ahead = (chart.Face, new((float)x, 0, (float)z), chart.Revision, Task.FromResult(chart));
    }

    /// <summary>
    /// Release the spare CPU grids on memory pressure without starting a second speculative job.
    /// </summary>
    internal void Trim()
    {
        if (_ahead.Read is { IsCompleted: true }) _ahead = default;
    }

    /// <summary>
    /// Predict the nearest edge in either axis. At a corner the actual crossing can still choose the other chart.
    /// </summary>
    internal static SurfacePosition? Destination(PlanetFace face, Vector3 eye)
    {
        const int edge = WorldLayout.HalfWorldSize;
        float ax = Math.Abs(eye.X), az = Math.Abs(eye.Z);
        if (Math.Max(ax, az) < edge - WorldLayout.ZoneSize) return null;

        double x = Math.Clamp(eye.X, -edge, edge), z = Math.Clamp(eye.Z, -edge, edge);
        if (ax >= az) x = Math.CopySign(edge + 1, x);
        else z = Math.CopySign(edge + 1, z);

        return PlanetSurface.Resolve(face, x, z);
    }

    /// <summary>
    /// Keep at most one speculative job, replacing a completed read when travelling along the edge.
    /// </summary>
    internal void Prepare(PlanetFace face, Vector3 eye, int cells, int step)
    {
        if (_ahead.Read is { IsCompleted: false } || home.FilePath is not { } path) return;
        if (Destination(face, eye) is not { } target) return;

        var centre = new Vector3((float)target.X, 0, (float)target.Z);
        var edits = home.Edits;
        if (Prepared(target.Face, centre, edits?.Current)) return;

        var (column, row) = Origin(centre, cells, step);
        _ahead = (target.Face, centre, edits?.Current, BackgroundWork.Run(() =>
        {
            using var map = TerrainHeightmap.Open(path, edits);
            using var reader = new PlanetWindows(map, marsPath);
            return reader.Read(target.Face, column, row, cells, step);
        }));
    }

    /// <summary>
    /// Reject stale edits even when home is visible only in the overhang.
    /// </summary>
    bool Prepared(PlanetFace face, Vector3 eye, TerrainPatches? revision) =>
        _ahead.Read is { IsFaulted: false, IsCanceled: false } && _ahead.Face == face && ReferenceEquals(revision, _ahead.Revision)
        && Math.Max(Math.Abs(_ahead.Centre.X - eye.X), Math.Abs(_ahead.Centre.Z - eye.Z)) <= WorldLayout.ZoneSize;

    /// <summary>
    /// Reuse an in-flight read at the same edge. A teleport to another location needs a different window.
    /// </summary>
    internal Task<Chart> Request(PlanetFace face, Vector3 eye, int cells, int step)
    {
        if (Prepared(face, eye, home.Edits?.Current))
        {
            var read = _ahead.Read!;
            _ahead = default;
            return read;
        }

        var (column, row) = Origin(eye, cells, step);
        return BackgroundWork.RunUrgent(() => Read(face, column, row, cells, step));
    }

    /// <summary>
    /// Centre the texture across the edge. Cap free camera excursions so all rays stay in the chart's forward hemisphere.
    /// </summary>
    internal static (int Column, int Row) Origin(Vector3 eye, int cells, int step)
    {
        int align = step * 64;
        var (x, z) = WorldLayout.ToSample(eye.X, eye.Z);
        int Axis(double s) => (int)Math.Round((Math.Clamp(s, 0, WorldLayout.HeightmapSize - 1) - cells * step * .5) / align) * align;

        return (Axis(x), Axis(z));
    }

    /// <summary>
    /// The coarse grid for a loaded face or an open ocean.
    /// </summary>
    ushort[] Coarse(PlanetFace face, TerrainHeightmap? map)
    {
        const int stride = WorldFrame.CoarseStep;
        const int side = WorldLayout.WorldSize / (stride * WorldLayout.SampleSpacing) + 1;
        if (map is null) return new ushort[side * side];

        var window = map.ReadWindow(0, 0, side, side, stride);
        if (PlanetTerrain.NeedsTaper(face, _atlas.Coordinated)) Taper(window);
        return window.Raw;
    }

    /// <summary>
    /// Project the distant landscape as well as the detailed ground. The tangent plane can reach beyond the 16-zone half-width on oblique rays.
    /// At most two neighbours contribute to the view, each downsampled once instead of opening hundreds of source tiles per window.
    /// </summary>
    HeightWindow? Surroundings(PlanetFace face, HeightWindow fine)
    {
        const int stride = WorldFrame.CoarseStep;
        const int faceCells = (WorldLayout.HeightmapSize - 1) / stride;
        const int cells = 3 * faceCells / 4;
        const int side = cells + 1;
        var (x, z) = fine.WorldOf(fine.Columns / 2, fine.Rows / 2);
        var eye = new Vector3((float)x, 0, (float)z);
        var (column, row) = Origin(eye, cells, stride);
        const int lastOrigin = (faceCells - cells) * stride;
        if (column >= 0 && row >= 0 && column <= lastOrigin && row <= lastOrigin) return null;

        var revision = home.Edits?.Current;
        if (_horizon.Face == face && _horizon.Grid is { } grid && ReferenceEquals(_horizon.Revision, revision)
            && TerrainStreamer.Within(grid, eye, .0625)) return grid;

        var raw = _atlas.Source(face)?.ReadWindow(column, row, side, side, stride);
        var coarse = raw ?? new HeightWindow(column, row, stride, side, side, new ushort[side * side]);
        if (raw is not null && PlanetTerrain.NeedsTaper(face, _atlas.Coordinated)) Taper(coarse);

        var sources = new Dictionary<PlanetFace, HeightWindow?>();
        HeightWindow? Neighbour(PlanetZone zone)
        {
            if (sources.TryGetValue(zone.Face, out var known)) return known;

            const int extent = faceCells + 1;
            return sources[zone.Face] = _atlas.Source(zone.Face)?.ReadWindow(0, 0, extent, extent, stride);
        }

        new PlanetWindowBorder(Neighbour, _atlas.Coordinated).Fill(face, coarse);
        _horizon = (face, coarse, revision);
        return coarse;
    }

    /// <summary>
    /// The global low resolution grid and just the window under the new camera.
    /// </summary>
    internal Chart Read(PlanetFace face, int column, int row, int cells, int step)
    {
        const int stride = WorldFrame.CoarseStep;
        const int side = WorldLayout.WorldSize / (stride * WorldLayout.SampleSpacing) + 1;
        var revision = home.Edits?.Current;
        var coarse = Coarse(face, _atlas.Source(face));
        var fine = Window(face, column, row, cells + 1, step);
        return new(face, coarse, fine, new(coarse, side, fine), revision);
    }

    /// <summary>
    /// Use the same coast as the simulation. Open water requires no heightmap reads.
    /// </summary>
    internal HeightWindow Window(PlanetFace face, int column, int row, int side, int step)
    {
        var source = _atlas.Source(face);
        var window = source?.ReadWindow(column, row, side, side, step) ?? new HeightWindow(column, row, step, side, side, new ushort[side * side]);
        if (source is not null && PlanetTerrain.NeedsTaper(face, _atlas.Coordinated)) Taper(window);

        var border = new PlanetWindowBorder(zone => PlanetWindowBorder.Read(zone, _atlas.Source(zone.Face)), _atlas.Coordinated);
        border.Fill(face, window);
        if (Surroundings(face, window) is not { } context) return window;

        return new HeightWindow(column, row, step, side, side, window.Raw) { Surroundings = context };
    }

    /// <summary>
    /// Leave inland samples untouched so the native map stays bit-identical.
    /// </summary>
    internal static void Taper(HeightWindow window) => PlanetTerrain.Taper(window);

    /// <inheritdoc/>
    public void Dispose() => _atlas.Dispose();
}
