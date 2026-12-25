using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Planet;
using Zeppelin;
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
    internal MarsClimate TestClimate(byte moisture = byte.MaxValue)
    {
        string path = Path.Combine(_dir, "biomes.raw");
        int side = MapPatch.GridSize(MapKind.Biome);
        var bytes = new byte[side * side];
        Array.Fill(bytes, (byte)4);
        bytes[0] = 0;
        bytes[1] = 3;
        File.WriteAllBytes(path, bytes);
        Array.Fill(bytes, moisture);
        File.WriteAllBytes(path + ".wet", bytes);
        return new MarsClimate(path);
    }

    /// <summary>
    /// Rebuilding a chart at the same clock time keeps the mineral map and weather. The same point along a shared edge agrees in both charts.
    /// </summary>
    [Fact]
    public void Generated_fields_follow_the_globe_and_leave_water_empty()
    {
        var db = new GameDatabase();
        var a = new MarsLandscape("", TestClimate(), db);
        var b = new MarsLandscape("", TestClimate(), db) { Face = PlanetFace.NegativeY };
        var rock = new Vector3(WorldLayout.HalfWorldSize, 500, 13000);
        var next = PlanetSurface.Resolve(a.Face, rock.X + .01, rock.Z);
        Assert.Equal(b.Face, next.Face);
        var across = new Vector3((float)next.X, rock.Y, (float)next.Z);
        const int iron = ResourceField.IronResource;
        Assert.Equal(a.Resources.Yield(iron, rock), b.Resources.Yield(iron, across), 3);
        Assert.Equal(MarsWeather.At(a, rock.X, rock.Z, 37).Rain, MarsWeather.At(b, across.X, across.Z, 37).Rain, 3);

        var copy = new MarsLandscape("", TestClimate(), db);
        var samples = Enumerable.Range(0, 64).Select(i => new Vector3(i * 600, 500, 2000)).ToArray();
        var yields = samples.Select(p => a.Resources.Yield(iron, p)).ToArray();
        Assert.Equal(yields, samples.Select(p => copy.Resources.Yield(iron, p)));
        Assert.True(yields.Max() > yields.Min());

        var mine = new MachineData { Id = "iron", Name = "Test Mine", Resource = iron, Function = MachineData.MineFunction };
        var richest = samples.MaxBy(p => a.Resources.Yield(iron, p));
        Assert.Equal(yields.Max(), PlacementRules.Readout(mine, a.Resources, richest)!.Value);

        Assert.Equal(MarsWeather.At(a, 100, 200, 48), MarsWeather.At(copy, 100, 200, 48));
        Assert.NotEqual(MarsWeather.At(a, 100, 200, 48), MarsWeather.At(a, 100, 200, 54));
        Assert.Equal(default, MarsWeather.At(a, -147455, -147455, 48));
        Assert.Equal(0, a.Resources.Yield(iron, new(-147455, 500, -147455)));
        Assert.Equal(0, a.Resources.Yield(MachineData.WaterResource, new(100, WorldWater.Height, 200)));
    }

    /// <summary>
    /// The grid starts at negative X and Z. Its cells are wider than the paint pixels.
    /// </summary>
    [Fact]
    public void Climate_and_cover_use_chart_coordinates()
    {
        var climate = TestClimate();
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
        var mars = new MarsLandscape(path, TestClimate(), db);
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
    /// A real placed tree blocks both the skids and a dismount at the trunk. Its crown determines the minimum flight height.
    /// </summary>
    [Fact, Slow]
    public void Scout_clears_the_placed_crown_and_cannot_land_in_it()
    {
        var install = InstallData.Install;
        Assert.SkipWhen(install is null, "Requires Kenshi");
        var db = InstallData.BaseGame!;
        string path = Path.Combine(_dir, "terrain.tif");
        File.WriteAllBytes(path, TerrainTests.Tiff(3, 3, (_, _) => WorldLayout.HeightToRaw(300)));
        var mars = new MarsLandscape(path, TestClimate(), db);
        var zone = WorldLayout.ZoneOf(0, 0);
        var layout = mars.Layout(zone, FoliageCatalog.Load(db), false, []);
        using var map = TerrainHeightmap.OpenUnrepaired(path);
        using var world = new Meitou.Simulation.World(new WorldSettings(), new OpenGroundWalkability((_, _) => 300), [], null, new PlanetTerrain(map));
        var canopy = world.Planet!.Navigation.Canopy = new PlanetCanopy(install, db, new(), mars);
        const PlanetFace face = PlanetFace.PositiveX;
        var site = new ScoutPlacement(null) { Face = face };
        var tree = layout.Zone.Instances.First(i => i.Mesh.Record.GetFloat("navmesh cutter") > 0);
        var root = tree.Position with { Y = 300 };
        var box = new Vector3(100, 10000, 100);
        float top = canopy.Top(face, root - box, root + box);
        Assert.True(top > 310);
        Assert.True(canopy.BlocksFoot(new(face, root.X, root.Z, 300), 2));
        Assert.False(site.Clear(world, root + Vector3.UnitY * 2, root + Vector3.UnitY * 3, 0));
        Assert.False(site.Landing(world, root with { Y = top + 10 }, 0, out _));
        Assert.True(site.CruiseHeight(world, root, Vector3.UnitX, 500) >= top + 89);
        var above = root with { Y = top + 5 };
        Assert.True(site.Clear(world, above, above, 0));
        Assert.Equal(float.NegativeInfinity, canopy.Top(PlanetFace.NegativeX, root - box, root + box));
    }

    /// <summary>
    /// Remove generated inputs.
    /// </summary>
    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
