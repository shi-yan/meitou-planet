using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// Read-only chart sources owned by one renderer. All file reads run on its single window worker.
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
    /// The global low resolution grid and just the window under the new camera.
    /// </summary>
    internal Chart Read(PlanetFace face, int column, int row, int cells, int step)
    {
        const int stride = WorldFrame.CoarseStep;
        const int side = WorldLayout.WorldSize / (stride * WorldLayout.SampleSpacing) + 1;
        var coarse = Window(face, 0, 0, side, stride).Raw;
        var fine = Window(face, column, row, cells + 1, step);
        return new(face, coarse, fine, new(coarse, side, fine));
    }

    /// <summary>
    /// Use the same coast as the simulation. Open water requires no heightmap reads.
    /// </summary>
    internal HeightWindow Window(PlanetFace face, int column, int row, int side, int step)
    {
        var source = face switch
        {
            PlanetFace.PositiveY => home,
            PlanetFace.PositiveX => _mars ??= TerrainHeightmap.OpenUnrepaired(marsPath),
            _ => null
        };
        if (source is null) return new(column, row, step, side, side, new ushort[side * side]);

        var window = source.ReadWindow(column, row, side, side, step);
        Taper(window);
        return window;
    }

    /// <summary>
    /// Leave inland samples untouched so the native map stays bit-identical.
    /// </summary>
    internal static void Taper(HeightWindow window)
    {
        const int margin = PlanetTerrain.CoastWidth / WorldLayout.SampleSpacing;
        const int last = WorldLayout.HeightmapSize - 1 - margin;
        if (window.Column0 >= margin && window.Row0 >= margin && window.Column0 + (window.Columns - 1) * window.Step <= last
            && window.Row0 + (window.Rows - 1) * window.Step <= last) return;

        for (int j = 0; j < window.Rows; j++)
        for (int i = 0; i < window.Columns; i++)
        {
            var (x, z) = window.WorldOf(i, j);
            int index = j * window.Columns + i;
            window.Raw[index] = (ushort)Math.Round(window.Raw[index] * PlanetTerrain.CoastWeight(x, z));
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _mars?.Dispose();
}
