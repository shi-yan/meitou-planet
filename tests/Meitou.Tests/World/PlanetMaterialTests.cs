using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Tests.World;

/// <summary>
/// Check the coordinates used to stream each material layer, independently of the height reader.
/// </summary>
public sealed class PlanetMaterialTests
{
    /// <summary>
    /// The return flight must already have the east coast in the home colour window before the view changes.
    /// </summary>
    [Fact]
    public void Westbound_view_keeps_home_paint_and_both_corner_neighbours()
    {
        const int edge = WorldLayout.HalfWorldSize;
        Dictionary<PlanetFace, Vector3> eyes = [];
        PlanetMaterials.Locate(PlanetFace.PositiveX, new(-edge + 10, 90, 59560), eyes);
        Assert.Equal(2, eyes.Count);
        var home = eyes[PlanetFace.PositiveY];
        Assert.InRange(home.X, edge - 2, edge);
        Assert.InRange(home.Z, 59558, 59561);

        PlanetMaterials.Locate(PlanetFace.PositiveX, new(-edge, 90, -edge), eyes);
        Assert.Equal(3, eyes.Count);
        Assert.Contains(PlanetFace.PositiveY, eyes.Keys);
        Assert.Contains(PlanetFace.NegativeZ, eyes.Keys);

        PlanetMaterials.Locate(PlanetFace.PositiveX, Vector3.Zero, eyes);
        Assert.Single(eyes);
        Assert.Contains(PlanetFace.PositiveX, eyes.Keys);
    }

    /// <summary>
    /// Identical source origins and layer IDs must not alias. Paint and biome coordinates address the same ground, preserving sparse ownership.
    /// </summary>
    [Fact]
    public void Coincident_windows_have_distinct_aligned_paint_and_biomes()
    {
        var home = MapPatches.Empty(MapKind.Biome).With(new(MapKind.Biome, "home", 0, 0, 1, 1, [255], biome: "shore"));
        var sources = new Dictionary<PlanetFace, GroundMaps>();
        foreach (var face in new[] { PlanetFace.PositiveX, PlanetFace.NegativeX, PlanetFace.NegativeY, PlanetFace.NegativeZ })
        {
            var paint = new MapPatch(MapKind.Paint, "tile", 0, 0, 1, 1, [(uint)face]);
            var biome = new MapPatch(MapKind.Biome, "climate", 0, 0, 2, 1, [255, 255], [true, false], face.ToString());
            sources[face] = GroundMaps.Empty.With(GroundMaps.Empty.Paint.With(paint)).With(GroundMaps.Empty.Biome.With(biome));
        }

        var atlas = new PlanetMaterials.Atlas(home, sources);
        var regions = new HashSet<(int, int)>();
        var layers = atlas.Biomes();
        Assert.Same(home.Find("home"), layers.Find("home"));
        foreach (var (face, maps) in sources)
        {
            var (x, z) = atlas.PaintOrigin(face, maps.Paint.All[0]);
            int slot = PlanetMaterials.PaintSide / 2;
            Assert.True(regions.Add((x / slot, z / slot)));
            Assert.InRange(x, 0, slot);
            Assert.InRange(z, 0, slot);

            var layer = Assert.Single(layers.All, patch => patch.Biome == face.ToString());
            float unit = MapPatch.SampleSize(MapKind.Paint);
            var origin = MapPatch.ToSample(MapKind.Biome, (x - slot) * unit, (z - slot) * unit);
            Assert.Equal(origin, (layer.Column0, layer.Row0));
            Assert.True(layer.Owns(0, 0));
            Assert.False(layer.Owns(1, 0));
        }
    }
}
