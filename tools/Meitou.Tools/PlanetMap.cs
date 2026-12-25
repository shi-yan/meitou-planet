using System.Numerics;
using Meitou.Content;
using Meitou.Data.Ogre;
using Meitou.Data.Textures;
using Meitou.Data.World;
using Meitou.Game.Rendering.Terrain;
using Meitou.Game.Ui;

/// <summary>
/// Export the unlit M-key atlas in longitude and latitude, with +Z north and +Y at zero longitude.
/// </summary>
static class PlanetMap
{
    /// <summary>
    /// The default cut follows the ocean between Kenshi and Tharsis. A custom centre shifts the wrap for other crops.
    /// </summary>
    internal static int Run(GameInstall install, string[] args)
    {
        int width = 4096, centre = 127;
        if (args.Length is < 2 or > 4 || args.Length > 2 && !int.TryParse(args[2], out width)
            || args.Length > 3 && !int.TryParse(args[3], out centre) || width is < 2 or > 16384 || width % 2 != 0)
        {
            Console.Error.WriteLine("planet-map <terrain folder> <output.png> [even width 2..16384] [centre degrees]");
            return 2;
        }

        if (!Directory.Exists(args[0])) throw new DirectoryNotFoundException(args[0]);
        var home = new AssetLocator(install).Find("GUI_Map.dds") ?? throw new FileNotFoundException("GUI_Map.dds");
        using var ground = TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(install));
        using var charts = new PlanetChartFiles(ground, args[0]);
        var image = Render(new GlobeAtlas(charts, home), width, centre % 360);
        PngWriter.Write(args[1], image.Width, image.Height, image.Pixels);
        Console.WriteLine($"Wrote {args[1]} ({width} × {width / 2})");
        return 0;
    }

    /// <summary>
    /// Sample four subpixel centres per output pixel. Longitude increases towards screen right on the north-up globe.
    /// </summary>
    static RgbaImage Render(GlobeAtlas atlas, int width, int centre)
    {
        var image = new RgbaImage(width, width / 2);
        float radius = width / MathF.Tau;
        var directions = new Vector3[width * 2];
        for (int x = 0; x < directions.Length; x++)
        {
            double longitude = (centre / 180.0 - 1 + (x + .5) / width) * Math.PI;
            directions[x] = new((float)-Math.Sin(longitude), (float)Math.Cos(longitude), 0);
        }

        Parallel.For(0, image.Height, y =>
        {
            var upper = MathF.SinCos(MathF.PI / 2 - (y + .25f) / radius);
            var lower = MathF.SinCos(MathF.PI / 2 - (y + .75f) / radius);
            for (int x = 0; x < width; x++)
            {
                var left = directions[2 * x];
                var right = directions[2 * x + 1];
                var sum = Pair(left, right, upper) + Pair(left, right, lower);
                GlobeAtlas.Write(image.Pixels, 4 * (y * width + x), sum * .25f + new Vector3(.5f));
            }
        });

        return image;

        Vector3 Pair(Vector3 left, Vector3 right, (float Sin, float Cos) latitude)
        {
            var pole = Vector3.UnitZ * latitude.Sin;
            return atlas.Sample(left * latitude.Cos + pole, radius * 2) + atlas.Sample(right * latitude.Cos + pole, radius * 2);
        }
    }
}
