using Meitou.Data.World;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// Fill the overhang of the existing camera window in its own coordinate system. Each output sample has exactly one owner, including the
/// diagonal where the two neighbours meet at a corner. Source tiles live only for the duration of the worker read.
/// </summary>
internal sealed class PlanetWindowBorder(Func<PlanetZone, HeightWindow?> read, bool coordinated)
{
    /// <summary>
    /// Include both endpoints so interpolation never needs a second tile or samples an unrelated chart's edge.
    /// </summary>
    readonly Dictionary<PlanetZone, HeightWindow?> _tiles = [];

    /// <summary>
    /// Work only on the rows and columns outside the view chart. The ordinary inland read remains a direct copy.
    /// </summary>
    internal void Fill(PlanetFace face, HeightWindow window)
    {
        const int last = WorldLayout.HeightmapSize - 1;
        int left = Math.Clamp((-window.Column0 + window.Step - 1) / window.Step, 0, window.Columns);
        int right = Math.Clamp((int)Math.Floor((last - window.Column0) / (double)window.Step) + 1, 0, window.Columns);
        for (int j = 0; j < window.Rows; j++)
        {
            int row = window.Row0 + j * window.Step;
            if (row < 0 || row > last)
            {
                FillRow(face, window, j, 0, window.Columns);
                continue;
            }

            FillRow(face, window, j, 0, left);
            FillRow(face, window, j, right, window.Columns);
        }
    }

    /// <summary>
    /// Use the same inverse projection as movement and picking. Ocean uses the common zero-height seabed.
    /// </summary>
    void FillRow(PlanetFace face, HeightWindow window, int j, int first, int end)
    {
        for (int i = first; i < end; i++)
        {
            var (x, z) = window.WorldOf(i, j);
            var point = PlanetSurface.Resolve(face, x, z);
            var zone = point.Zone;
            if (!_tiles.TryGetValue(zone, out var tile)) _tiles.Add(zone, tile = read(zone));

            double height = 0;
            if (tile is not null && tile.TryHeightAt(point.X, point.Z, out float h))
                height = PlanetTerrain.NeedsTaper(point.Face, coordinated) ? h * PlanetTerrain.CoastWeight(point.X, point.Z) : h;

            window.Raw[j * window.Columns + i] = WorldLayout.HeightToRaw(height);
        }
    }

    /// <summary>
    /// Read one native zone at full resolution. The extra sample around it absorbs rounding at exact zone boundaries.
    /// </summary>
    internal static HeightWindow? Read(PlanetZone zone, TerrainHeightmap? source)
    {
        const int n = WorldLayout.SamplesPerZone;
        return source?.ReadWindow(zone.Local.X * n - 1, zone.Local.Y * n - 1, n + 3, n + 3);
    }
}
