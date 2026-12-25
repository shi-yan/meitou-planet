using System.Numerics;

namespace Meitou.Data.World;

/// <summary>
/// Immutable climate and runoff inputs for the Mars chart and the legacy projected landings. No edits to the home maps.
/// </summary>
public sealed class MarsClimate
{
    /// <summary>
    /// Zero is water. The remaining classes are desert, steppe, grassland, woodland, highland and summit.
    /// </summary>
    static readonly string[] Biomes = ["", "14399-Newwworld.mod", "2743-Newwworld.mod", "5611-Newwworld.mod",
        "4442-Newwworld.mod", "5663-Newwworld.mod", "2730-Newwworld.mod"];

    /// <summary>
    /// Biome classes, row-major from the negative Z edge.
    /// </summary>
    readonly byte[] _grid;

    /// <summary>
    /// Moisture before classification, in the same byte grid.
    /// </summary>
    readonly byte[] _moisture;

    /// <summary>
    /// Read the two grids written by tools/MarsTerrain/landing.cjs.
    /// </summary>
    public MarsClimate(string path)
    {
        int side = MapPatch.GridSize(MapKind.Biome);
        _grid = File.ReadAllBytes(path);
        _moisture = File.ReadAllBytes(path + ".wet");
        if (_grid.Length != side * side || _moisture.Length != _grid.Length || Array.Exists(_grid, b => b >= Biomes.Length))
            throw new InvalidDataException("Invalid Mars climate grid.");
    }

    /// <summary>
    /// Class bytes for the orbital view.
    /// </summary>
    public ReadOnlySpan<byte> Classes => _grid;

    /// <summary>
    /// The biome record to use for placement at an address on Mars. Water has no vegetation.
    /// </summary>
    public string Biome(float x, float z) => Biomes[ClassAt(null, new(x, z))];

    /// <summary>
    /// Productivity fades above the woodland band and vanishes at the summit threshold in both ground cover and farming.
    /// </summary>
    internal static float AltitudeFactor(float height) => Math.Clamp((4350 - height) / 2500, 0, 1);

    /// <summary>
    /// The same land mask and moisture used to paint this chart. Ocean cells contribute no freshwater or local weather.
    /// </summary>
    internal (byte Class, float Moisture) Sample(float x, float z)
    {
        int index = CellAt(null, new(x, z));
        return (_grid[index], _moisture[index] / 255f);
    }

    /// <summary>
    /// A square of solid and blended biome patches. Native zones use their own coordinates.
    /// </summary>
    public IEnumerable<MapPatch> Materials(PlanetRegion? region, Vector2 corner, int width, string prefix)
    {
        float cell = MapPatch.SampleSize(MapKind.Biome);
        int side = (int)(width / cell);
        var (col, row) = MapPatch.ToSample(MapKind.Biome, corner.X, corner.Y);
        var classes = new byte[side * side];
        var edges = new byte[classes.Length];
        var weights = new uint[classes.Length];

        for (int j = 0; j < side; j++)
        for (int i = 0; i < side; i++)
        {
            var position = corner + new Vector2(i + .5f, j + .5f) * cell;
            int index = j * side + i;
            classes[index] = ClassAt(region, position);
            (edges[index], weights[index]) = Edge(region, position, cell, classes[index]);
        }

        var solid = new uint[classes.Length];
        Array.Fill(solid, 255u);
        foreach (var patch in PaintLayer(prefix, col, row, side, classes, solid, "climate")) yield return patch;
        foreach (var patch in PaintLayer(prefix, col, row, side, edges, weights, "edge")) yield return patch;
    }

    /// <summary>
    /// Project each sample into the same climate grid used in orbit, including at zone boundaries.
    /// </summary>
    byte ClassAt(PlanetRegion? region, Vector2 position) => _grid[CellAt(region, position)];

    /// <summary>
    /// Index shared by the moisture and biome fields.
    /// </summary>
    static int CellAt(PlanetRegion? region, Vector2 position)
    {
        var point = region?.Address(position) ?? new SurfacePosition(PlanetFace.PositiveX, position.X, position.Y);
        var (x, z) = MapPatch.ToSample(MapKind.Biome, (float)point.X, (float)point.Z);
        return z * MapPatch.GridSize(MapKind.Biome) + x;
    }

    /// <summary>
    /// Blend the most common neighbouring material into the border. Keep the centre class dominant for foliage and surface queries.
    /// </summary>
    (byte Class, uint Weight) Edge(PlanetRegion? region, Vector2 centre, float cell, byte primary)
    {
        if (primary == 0) return default;

        Span<int> votes = stackalloc int[Biomes.Length];
        votes.Clear();
        byte other = 0;
        for (int j = -2; j <= 2; j++)
        for (int i = -2; i <= 2; i++)
        {
            byte biome = ClassAt(region, centre + new Vector2(i, j) * (cell * .42f));
            if (biome == 0 || biome == primary) continue;

            votes[biome] += (3 - Math.Abs(i)) * (3 - Math.Abs(j));
            if (votes[biome] > votes[other]) other = biome;
        }

        // The separable 1,2,3,2,1 kernel has a total weight of 81.
        return (other, (uint)Math.Min(110, votes[other] * 255 / 81));
    }

    /// <summary>
    /// Each paint operation takes its share of the current pixel. Submit every solid class before applying the edge layer.
    /// </summary>
    static IEnumerable<MapPatch> PaintLayer(string prefix, int col, int row, int side, byte[] classes, uint[] weights, string layer)
    {
        for (int k = 1; k < Biomes.Length; k++)
        {
            if (!Array.Exists(classes, b => b == k)) continue;

            var mask = Array.ConvertAll(classes, b => b == k);
            yield return new MapPatch(MapKind.Biome, prefix + layer + "-" + k, col, row, side, side, weights, mask, Biomes[k]);
        }
    }

    /// <summary>
    /// One paint pixel per two terrain intervals, sampled at its centre.
    /// </summary>
    public MapPatch Paint(PlanetRegion? region, Vector2 corner, string id, ReadOnlySpan<ushort> samples, int columns)
    {
        if (columns < 3 || columns % 2 == 0 || samples.Length != checked(columns * columns))
            throw new ArgumentException("Expected an odd square height window.", nameof(samples));

        int side = (columns - 1) / 2;
        var (column, row) = MapPatch.ToSample(MapKind.Paint, corner.X, corner.Y);
        var elevation = new float[side * side];
        var wetness = new float[elevation.Length];
        for (int i = 0; i < elevation.Length; i++)
        {
            int x = i % side, z = i / side;
            int sample = (z * 2 + 1) * columns + x * 2 + 1;
            elevation[i] = WorldLayout.RawToHeight(samples[sample]);
            var centre = corner + new Vector2(x + .5f, z + .5f) * FoliageOverlay.PixelSize;
            wetness[i] = _moisture[CellAt(region, centre)] / 255f;
        }

        var runoff = Drain(elevation, wetness, side);
        var paint = new uint[elevation.Length];
        for (int i = 0; i < paint.Length; i++)
        {
            var point = corner + new Vector2(i % side + .5f, i / side + .5f) * FoliageOverlay.PixelSize;
            paint[i] = Cover(point, elevation[i], Slope(elevation, i, side), wetness[i], runoff[i]);
        }

        return new MapPatch(MapKind.Paint, id, column, row, side, side, paint);
    }

    /// <summary>
    /// Route rainfall to the steepest downhill neighbour, retaining some at each step. Equal heights cannot form cycles.
    /// </summary>
    static float[] Drain(float[] heights, float[] wetness, int side)
    {
        var flow = (float[])wetness.Clone();
        var order = new int[flow.Length];
        for (int i = 0; i < order.Length; i++) order[i] = i;
        Array.Sort(order, (a, b) => heights[b].CompareTo(heights[a]));

        foreach (int i in order)
        {
            if (heights[i] <= WorldWater.Height) continue;

            float best = 0;
            int target = i;
            for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int x = i % side + dx, z = i / side + dz;
                if ((uint)x >= side || (uint)z >= side) continue;

                int next = z * side + x;
                float fall = (heights[i] - heights[next]) * (dx * dz == 0 ? 1 : .70710678f);
                if (fall <= best) continue;

                best = fall;
                target = next;
            }

            if (target != i) flow[target] += .84f * flow[i];
        }

        return flow;
    }

    /// <summary>
    /// Gradient magnitude in world units per horizontal unit.
    /// </summary>
    static float Slope(float[] heights, int i, int side)
    {
        int left = i % side == 0 ? i : i - 1;
        int right = i % side == side - 1 ? i : i + 1;
        float dx = heights[right] - heights[left];
        float dz = heights[Math.Min(i + side, heights.Length - side + i % side)] - heights[Math.Max(i - side, i % side)];
        return MathF.Sqrt(dx * dx + dz * dz) / (2 * FoliageOverlay.PixelSize);
    }

    /// <summary>
    /// Fade out the shore, cliffs and peaks. Broad clearings break the grass cover, with a second smaller pattern for taller tufts.
    /// Blue is exposed soil and alpha stays clear because this landing has no roads.
    /// </summary>
    static uint Cover(Vector2 point, float height, float slope, float moisture, float runoff)
    {
        if (height <= WorldWater.Height) return 0;

        float shore = Math.Clamp((height - WorldWater.Height) / 24, 0, 1);
        float altitude = AltitudeFactor(height);
        float gentle = Math.Clamp((.64f - slope) / .52f, 0, 1);
        float valley = Math.Clamp((runoff - moisture) * .17f, 0, 1);
        float fertility = Math.Clamp(moisture * 1.28f + valley * .26f, 0, 1) * shore * altitude * gentle;
        float clearing = FoliageNoise.Coverage(point.X, point.Y, 630, .24f, 2.25f);
        float detail = FoliageNoise.Coverage(point.X, point.Y, 136, .18f, 2);
        float tufts = FoliageNoise.Coverage(point.X + 50007, point.Y + 50007, 225, .51f, 3);
        float cover = fertility * (.14f + .86f * clearing) * (.4f + .6f * detail);
        uint grass = (uint)MathF.Round(255 * cover);
        uint spots = (uint)MathF.Round(96 * tufts * cover);
        uint dirt = (uint)MathF.Round(155 * (1 - cover) * (1 - cover));

        return grass | (spots << 8) | (dirt << 16);
    }

}
