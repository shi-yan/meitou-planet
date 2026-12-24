using Meitou.Content;
using Meitou.Data.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Exercise the native 257-sample tiles against the installed heightmap.
/// </summary>
public class PlanetTileTests
{
    /// <summary>
    /// Crossing and recrossing the same seam keeps both sides resident, including the final column.
    /// </summary>
    [Fact]
    [Slow]
    public void Seam_keeps_both_sides()
    {
        using var map = Open();
        var terrain = new PlanetTerrain(map);
        const int edge = WorldLayout.HalfWorldSize;
        var west = new SurfacePosition(PlanetFace.PositiveY, edge - 1, 125);
        var east = new SurfacePosition(PlanetFace.PositiveX, -edge + 1, 125);

        for (int i = 0; i < 3; i++)
        {
            terrain.Ground(west);
            terrain.Ground(east);
        }

        Assert.Equal(0, terrain.Ground(west with { X = edge }));
        Assert.Equal(2, terrain.TileReads);
        Assert.Equal(2, terrain.ResidentTiles);
    }

    /// <summary>
    /// The same local coordinates on six faces have independent tile identities.
    /// </summary>
    [Fact]
    [Slow]
    public void All_faces_share_the_grid_but_have_distinct_tiles()
    {
        using var map = Open();
        var terrain = new PlanetTerrain(map);
        foreach (var face in Enum.GetValues<PlanetFace>())
        {
            var point = new SurfacePosition(face, 315.5, -714.25);
            Assert.InRange(Math.Abs(map.HeightAt(point.X, point.Z) - terrain.Ground(point)), 0, .001);
        }

        Assert.Equal(6, terrain.ResidentTiles);
        Assert.Equal(6, terrain.TileReads);
    }

    /// <summary>
    /// Filling one extra tile evicts the least recently read tile, even if the oldest tile was hit again.
    /// </summary>
    [Fact]
    [Slow]
    public void Tile_limit_tracks_recent_use()
    {
        using var map = Open();
        var terrain = new PlanetTerrain(map);
        var start = new SurfacePosition(PlanetFace.PositiveY, 17.25, 238.5);
        for (int i = 0; i < PlanetTerrain.TileLimit; i++)
        {
            var point = start with { X = start.X + i * WorldLayout.ZoneSize };
            Assert.InRange(Math.Abs(map.HeightAt(point.X, point.Z) - terrain.Ground(point)), 0, .001);
        }

        terrain.Ground(start);
        terrain.Ground(start with { Face = PlanetFace.NegativeY });
        terrain.Ground(start);
        Assert.Equal(PlanetTerrain.TileLimit + 1, terrain.TileReads);
        terrain.Ground(start with { X = start.X + WorldLayout.ZoneSize });
        Assert.Equal(PlanetTerrain.TileLimit + 2, terrain.TileReads);
        Assert.Equal(PlanetTerrain.TileLimit, terrain.ResidentTiles);
    }

    /// <summary>
    /// Changing a face invalidates both copies of an edited shared sample without displacing the other face.
    /// </summary>
    [Fact]
    [Slow]
    public void Patch_changes_are_local_to_one_face()
    {
        using var map = Open();
        var terrain = new PlanetTerrain(map);
        var centre = new SurfacePosition(PlanetFace.PositiveY, 0, 0);
        var left = centre with { X = -9 };
        var other = centre with { Face = PlanetFace.PositiveX };
        var original = terrain.Ground(other);
        terrain.Ground(centre);
        terrain.Ground(left);

        const int mid = WorldLayout.HeightmapSize / 2;
        var patch = new TerrainPatch("seam", mid - 1, mid, 2, 1, [0, ushort.MaxValue]);
        terrain.SetPatches(centre.Face, TerrainPatches.Empty.With(patch));
        Assert.Equal(original, terrain.Ground(other));
        Assert.Equal(3, terrain.TileReads);
        Assert.Equal(WorldLayout.MaxHeight, terrain.Ground(centre));
        Assert.Equal(WorldLayout.MaxHeight / 2, terrain.Ground(left));
        terrain.SetPatches(centre.Face, TerrainPatches.Empty);
        Assert.Equal(original, terrain.Ground(centre));
    }

    /// <summary>
    /// The real map supplies the complete grid without allocating a full world in the test.
    /// </summary>
    static TerrainHeightmap Open()
    {
        var install = GameInstall.Locate();
        Assert.SkipWhen(install is null, $"No Kenshi install configured ({GameInstall.EnvironmentVariable}).");

        return TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(install!));
    }
}
