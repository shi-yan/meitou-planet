using System.Numerics;
using Meitou.Data.Textures;
using Meitou.Data.World;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Game.Ui;

/// <summary>
/// Painted relief on the simulation's equiangular charts. Only the installed map supplies the home chart.
/// </summary>
internal sealed class GlobeAtlas
{
    /// <summary>
    /// One colour per reduced terrain sample.
    /// </summary>
    const int Side = 1024;

    /// <summary>
    /// Unmapped ocean and the ocean colour in the installed map.
    /// </summary>
    static readonly Vector3 Sea = new(108, 123, 121);

    /// <summary>
    /// Chart frames at their origins are the cube's signed axes.
    /// </summary>
    static readonly SurfaceFrame[] Axes = Enum.GetValues<PlanetFace>().Select(face => PlanetSurface.Frame(new(face, 0, 0))).ToArray();

    /// <summary>
    /// Equiangular texture coordinates indexed by tangent, for the inner raster loop only.
    /// </summary>
    static readonly float[] Coordinates = Enumerable.Range(-8192, 16385).Select(i => .5f + MathF.Atan(i / 8192f) * (2 / MathF.PI)).ToArray();

    /// <summary>
    /// The northern cap is floating sea ice. Give it an uneven edge in planet coordinates so it stays fixed while dragging.
    /// </summary>
    static Vector3 PolarSea(Vector3 ray)
    {
        if (ray.Z < .89f) return Sea;

        float edge = .938f + .014f * MathF.Sin(19 * ray.X + 6 * ray.Y) + .011f * MathF.Cos(35 * ray.Y - 13 * ray.X);
        float crack = MathF.Sin(93 * ray.X + 17 * ray.Y) * MathF.Cos(78 * ray.Y - 53 * ray.X);
        float ice = Math.Clamp((ray.Z - edge + .008f * crack) * 55, 0, 1);
        return Vector3.Lerp(Sea, new Vector3(188, 208, 211) + new Vector3(10 * crack), ice);
    }

    /// <summary>
    /// Omitted charts share the ocean.
    /// </summary>
    readonly RgbaImage[][] _charts = new RgbaImage[Axes.Length][];

    /// <summary>
    /// Read independent files on a worker, without touching either active terrain reader.
    /// </summary>
    internal GlobeAtlas(PlanetChartFiles files, string home)
    {
        _charts[(int)PlanetFace.PositiveY] = Levels(TextureLoader.LoadFile(home, allMips: false).Levels[0]);
        var tharsis = Painting("tharsis");
        foreach (var face in new[] { PlanetFace.PositiveX, PlanetFace.NegativeY, PlanetFace.NegativeX, PlanetFace.NegativeZ })
        {
            if (!files.Coordinated && face != PlanetFace.PositiveX) continue;

            using var map = TerrainHeightmap.OpenUnrepaired(files.FileFor(face));
            var heights = map.ReadWindow(0, 0, Side + 1, Side + 1, (map.Size - 1) / Side);
            var art = face == PlanetFace.NegativeZ ? Painting("elysium") : tharsis;
            _charts[(int)face] = Levels(Paint(heights.Raw, art, face, files.Coordinated));
        }
    }

    /// <summary>
    /// Original illustrations embedded independently of the game installation.
    /// </summary>
    static RgbaImage Painting(string name)
    {
        using var stream = typeof(GlobeAtlas).Assembly.GetManifestResourceStream("globe." + name + ".png")!;
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return TextureLoader.LoadImage(bytes.ToArray());
    }

    /// <summary>
    /// Invert the MarsTerrain strip rotations. The paintings supply pigment, the loaded TIFF decides land, shoreline and relief.
    /// </summary>
    static RgbaImage Paint(ushort[] heights, RgbaImage art, PlanetFace face, bool coordinated)
    {
        var result = new RgbaImage(Side + 1, Side + 1);
        for (int y = 0; y <= Side; y++)
        for (int x = 0; x <= Side; x++)
        {
            float u = (float)x / Side, v = (float)y / Side;
            var uv = face switch
            {
                PlanetFace.PositiveX => new Vector2(u / 3, 1 - v),
                PlanetFace.NegativeY => new Vector2((2 - u) / 3, v),
                PlanetFace.NegativeX => new Vector2((2 + u) / 3, 1 - v),
                _ => new Vector2(u, v)
            };
            int i = y * (Side + 1) + x;
            float h = WorldLayout.RawToHeight(heights[i]);
            var colour = Sea;
            if (h > WorldWater.Height)
            {
                var ink = Pixel(art, uv.X, uv.Y);
                var earth = face == PlanetFace.NegativeZ ? new Vector3(189, 181, 165) : new Vector3(179, 137, 95);
                float weight = coordinated ? Math.Clamp(Vector3.Distance(ink, Sea) / 34, 0, .85f) : 0;
                float slope = heights[x < Side ? i + 1 : i] - heights[x > 0 ? i - 1 : i]
                    + heights[i + (y < Side ? Side + 1 : 0)] - heights[i - (y > 0 ? Side + 1 : 0)];
                colour = Vector3.Lerp(earth, ink, weight) * (1 + Math.Clamp(slope / 11000, -.32f, .32f));
                colour = Vector3.Lerp(new(207, 183, 136), colour, Math.Clamp((h - 100) / 85, 0, 1));
            }

            Write(result.Pixels, i * 4, colour);
        }

        return result;
    }

    /// <summary>
    /// Store opaque sRGB bytes for the UI's regular image sampler.
    /// </summary>
    internal static void Write(byte[] pixels, int offset, Vector3 colour)
    {
        colour = Vector3.Clamp(colour, Vector3.Zero, new(255));
        pixels[offset] = (byte)colour.X;
        pixels[offset + 1] = (byte)colour.Y;
        pixels[offset + 2] = (byte)colour.Z;
        pixels[offset + 3] = 255;
    }

    /// <summary>
    /// Prefilter each chart for the overview so fine lines stay stable when rotating.
    /// </summary>
    static RgbaImage[] Levels(RgbaImage image)
    {
        List<RgbaImage> levels = [image];
        while (image.Width > 256 && image.Height > 256)
        {
            var next = new RgbaImage(image.Width / 2, image.Height / 2);
            int stride = image.Width * 4;
            var pixels = image.Pixels;
            for (int y = 0; y < next.Height; y++)
            for (int x = 0; x < next.Width; x++)
            {
                int source = y * 2 * stride + x * 8;
                int dest = (y * next.Width + x) * 4;
                for (int c = 0; c < 4; c++)
                {
                    int i = source + c;
                    next.Pixels[dest + c] = (byte)((pixels[i] + pixels[i + 4] + pixels[i + stride] + pixels[i + stride + 4] + 2) / 4);
                }
            }

            levels.Add(next);
            image = next;
        }

        return levels.ToArray();
    }

    /// <summary>
    /// Bilinear colour including both endpoints of each chart.
    /// </summary>
    static Vector3 Pixel(RgbaImage image, float u, float v)
    {
        float x = u * (image.Width - 1), y = v * (image.Height - 1);
        int left = (int)x, top = (int)y;
        int right = Math.Min(left + 1, image.Width - 1), bottom = Math.Min(top + 1, image.Height - 1);
        var a = Vector3.Lerp(Read(image, left, top), Read(image, right, top), x - left);
        var b = Vector3.Lerp(Read(image, left, bottom), Read(image, right, bottom), x - left);
        return Vector3.Lerp(a, b, y - top);
    }

    /// <summary>
    /// Colour at a single opaque texel.
    /// </summary>
    static Vector3 Read(RgbaImage image, int x, int y)
    {
        int i = (y * image.Width + x) * 4;
        return new(image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]);
    }

    /// <summary>
    /// Select the dominant normal, breaking ties in PlanetFace order as PlanetSurface.FromCartesian does.
    /// </summary>
    internal Vector3 Sample(Vector3 ray, float radius)
    {
        var a = Vector3.Abs(ray);
        var face = a.Y >= a.X && a.Y >= a.Z ? (ray.Y > 0 ? PlanetFace.PositiveY : PlanetFace.NegativeY)
            : a.X >= a.Z ? (ray.X > 0 ? PlanetFace.PositiveX : PlanetFace.NegativeX)
            : ray.Z > 0 ? PlanetFace.PositiveZ : PlanetFace.NegativeZ;
        if (_charts[(int)face] is not { } levels) return PolarSea(ray);

        int level = 0;
        while (level + 1 < levels.Length && levels[level].Width > 3 * radius) level++;
        var image = levels[level];

        var axes = Axes[(int)face];
        float scale = 8192 / Vector3.Dot(ray, axes.Up.ToVector3());
        int x = (int)(Vector3.Dot(ray, axes.X.ToVector3()) * scale);
        int y = (int)(Vector3.Dot(ray, axes.Z.ToVector3()) * scale);
        return Pixel(image, Coordinates[8192 + x], Coordinates[8192 + y]);
    }
}
