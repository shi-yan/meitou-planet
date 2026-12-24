using Meitou.Data.World;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Tests.World;

/// <summary>
/// Use a flat alternate continent so a read from the original landscape cannot pass as a Mars height.
/// </summary>
public sealed class MarsLandscapeTests : IDisposable
{
    /// <summary>
    /// Each test owns its climate grids and heightmap.
    /// </summary>
    readonly string _dir = Directory.CreateTempSubdirectory().FullName;

    /// <summary>
    /// Write wet woodland everywhere except the first two cells.
    /// </summary>
    MarsClimate Climate()
    {
        string path = Path.Combine(_dir, "biomes.raw");
        int side = MapPatch.GridSize(MapKind.Biome);
        var bytes = new byte[side * side];
        Array.Fill(bytes, (byte)4);
        bytes[0] = 0;
        bytes[1] = 3;
        File.WriteAllBytes(path, bytes);
        Array.Fill(bytes, byte.MaxValue);
        File.WriteAllBytes(path + ".wet", bytes);
        return new MarsClimate(path);
    }

    /// <summary>
    /// The grid starts at negative X and Z. Its cells are wider than the paint pixels.
    /// </summary>
    [Fact]
    public void Climate_and_cover_use_chart_coordinates()
    {
        var climate = Climate();
        Assert.Empty(climate.Biome(-147455, -147455));
        Assert.Equal("5611-Newwworld.mod", climate.Biome(-147167, -147455));
        Assert.Equal("4442-Newwworld.mod", climate.Biome(0, 0));

        var samples = new ushort[257 * 257];
        var sea = climate.Paint(null, default, "sea", samples, 257);
        Assert.All(sea.Samples.ToArray(), pixel => Assert.Equal(0u, pixel & 65535));
        Array.Fill(samples, WorldLayout.HeightToRaw(300));
        var land = climate.Paint(null, default, "land", samples, 257);
        Assert.Contains(land.Samples.ToArray(), pixel => (pixel & 65535) > 0);
    }

    /// <summary>
    /// Real woodland layers grow on Mars relief, survive a revisit and stay out of the ocean.
    /// </summary>
    [Fact, Slow]
    public void Woodland_uses_alternate_heights_and_home_restores_its_maps()
    {
        var db = InstallData.BaseGame;
        Assert.SkipWhen(db is null, "Requires Kenshi");
        var catalog = FoliageCatalog.Load(db);
        string path = Path.Combine(_dir, "terrain.tif");
        File.WriteAllBytes(path, TerrainTests.Tiff(3, 3, (_, _) => WorldLayout.HeightToRaw(300)));
        var mars = new MarsLandscape(path, Climate(), db);
        var zone = WorldLayout.ZoneOf(0, 0);
        var trees = mars.Layout(zone, catalog, false, []);
        Assert.True(trees.InstanceCount > 0);
        Assert.InRange(trees.Ground!.Height(0, 0), 299f, 301f);
        var again = mars.Layout(zone, catalog, false, []);
        Assert.Equal(trees.Zone.Instances.Select(i => i.Position), again.Zone.Instances.Select(i => i.Position));

        var window = new MarsMaterialWindow();
        Assert.True(SpinWait.SpinUntil(() => window.Update(PlanetFace.PositiveX, mars, default)!.Paint.Count > 0, TimeSpan.FromSeconds(30)));
        Assert.Null(window.Update(PlanetFace.PositiveY, mars, default));
        Assert.Equal(0, window.Update(PlanetFace.NegativeX, mars, default)!.Paint.Count);

        File.WriteAllBytes(path, TerrainTests.Tiff(3, 3, (_, _) => 0));
        Assert.Equal(0, mars.Layout(zone, catalog, false, []).InstanceCount);
    }

    /// <summary>
    /// Remove generated inputs.
    /// </summary>
    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
