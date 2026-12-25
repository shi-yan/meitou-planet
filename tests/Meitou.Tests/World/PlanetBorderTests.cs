using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Terrain;

namespace Meitou.Tests.World;

/// <summary>
/// The same camera window feeds terrain colour, reflection and cascade selection.
/// </summary>
public sealed class PlanetBorderTests
{
    /// <summary>
    /// Face edge in camera units.
    /// </summary>
    const int Edge = WorldLayout.HalfWorldSize;

    /// <summary>
    /// A sloped plane with distinct chart offsets makes a reflected or transposed neighbour observable.
    /// </summary>
    static HeightWindow Tile(PlanetZone zone)
    {
        const int n = WorldLayout.SamplesPerZone;
        int x = zone.Local.X * n, z = zone.Local.Y * n;
        var raw = new ushort[(n + 1) * (n + 1)];
        for (int j = 0; j <= n; j++)
        for (int i = 0; i <= n; i++)
            raw[j * (n + 1) + i] = (ushort)(2000 * (int)zone.Face + x + i + 2 * (z + j));

        return new(x, z, 1, n + 1, n + 1, raw);
    }

    /// <summary>
    /// Every directed edge preloads the topological neighbour, retains its own edge and samples the adjacent chart by the same ray as a pick.
    /// </summary>
    [Fact]
    public void All_edges_use_the_adjacent_surface_and_leave_the_interior_intact()
    {
        foreach (var face in Enum.GetValues<PlanetFace>())
        foreach (var (dx, dz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
        {
            var eye = new Vector3(dx == 0 ? 32094 : dx * Edge, 600, dz == 0 ? -32094 : dz * Edge);
            var adjacent = new SurfacePosition(face, eye.X, eye.Z).Zone.Neighbour(dx, dz);
            Assert.Equal(adjacent.Face, PlanetWindows.Destination(face, eye)!.Value.Face);

            var (cx, cz) = WorldLayout.ToSample(eye.X, eye.Z);
            var window = new HeightWindow((int)cx - 2, (int)cz - 2, 1, 5, 5, Enumerable.Repeat((ushort)1234, 25).ToArray());
            new PlanetWindowBorder(Tile, true).Fill(face, window);
            Assert.Equal(1234, window.Raw[12]);
            Assert.Equal(1234, window.Raw[12 - dx - 5 * dz]);

            var p = PlanetSurface.Resolve(face, eye.X + 36 * dx, eye.Z + 36 * dz);
            var (x, z) = WorldLayout.ToSample(p.X, p.Z);
            double expected = 2000 * (int)adjacent.Face + x + 2 * z;
            if (adjacent.Face == PlanetFace.PositiveY) expected *= PlanetTerrain.CoastWeight(p.X, p.Z);
            Assert.InRange(Math.Abs(expected - window.Raw[12 + 2 * dx + 10 * dz]), 0, .51);
        }
    }

    /// <summary>
    /// A corner uses just two other charts. The window never acquires an entire face and draws each corner square only once.
    /// </summary>
    [Fact]
    public void Corner_uses_two_neighbours_and_releases_the_border_inland()
    {
        var eye = new Vector3(Edge, 300, Edge);
        const int cells = 128;
        var (x, z) = PlanetWindows.Origin(eye, cells, 1);
        var window = new HeightWindow(x, z, 1, cells + 1, cells + 1, new ushort[(cells + 1) * (cells + 1)]);
        var reads = new HashSet<PlanetZone>();
        HeightWindow Read(PlanetZone zone)
        {
            Assert.True(reads.Add(zone));
            return Tile(zone);
        }

        new PlanetWindowBorder(Read, true).Fill(PlanetFace.PositiveY, window);
        Assert.Equal(2, reads.Count);
        Assert.Contains(reads, r => r.Face == PlanetFace.PositiveX);
        Assert.Contains(reads, r => r.Face == PlanetFace.PositiveZ);
        Assert.NotEqual(0, window.Raw[^1]);

        var bounds = new TerrainHeightBounds(new ushort[9], 3, window);
        bounds.SetPlanetWindow(window);
        var tree = new TerrainQuadtree(18, 64);
        var nodes = new List<TerrainNode>();
        tree.Select(eye, bounds, null, nodes);
        Assert.Single(nodes, n => n.X0 == Edge && n.Z0 == Edge);
        Assert.Contains(nodes, n => n.X0 == Edge && n.Z0 < Edge);
        Assert.Contains(nodes, n => n.Z0 == Edge && n.X0 < Edge);
        Assert.All(nodes, n => Assert.True(n.X0 < Edge + WorldLayout.ZoneSize && n.Z0 < Edge + WorldLayout.ZoneSize));

        bounds.SetPlanetWindow(new HeightWindow(500, 500, 1, 2, 2, new ushort[4]));
        tree.Select(eye, bounds, null, nodes);
        Assert.DoesNotContain(nodes, n => n.X0 >= Edge || n.Z0 >= Edge);
    }

    /// <summary>
    /// Shared land stays level before and after a rebase, while an ocean source replaces the repeated edge texels with the seabed.
    /// </summary>
    [Fact]
    public void Land_is_continuous_and_missing_neighbours_are_sea()
    {
        const ushort level = 13759;
        static HeightWindow Flat(PlanetZone zone)
        {
            var window = Tile(zone);
            Array.Fill(window.Raw, level);
            return window;
        }

        foreach (int side in new[] { -1, 1 })
        {
            int start = side > 0 ? WorldLayout.HeightmapSize - 9 : -8;
            var window = new HeightWindow(start, 8184, 1, 17, 17, Enumerable.Repeat(level, 289).ToArray());
            var face = side > 0 ? PlanetFace.PositiveX : PlanetFace.NegativeY;
            new PlanetWindowBorder(Flat, true).Fill(face, window);
            Assert.All(window.Raw, v => Assert.Equal(level, v));
            var snapshot = new HeightSnapshot(new ushort[9], 3, window, 36);
            Assert.Equal(WorldLayout.RawToHeight(level), snapshot.HeightAt(side * (Edge + 18), 0), .01f);

            new PlanetWindowBorder(_ => null, true).Fill(face, window);
            Assert.Equal(0, snapshot.HeightAt(side * (Edge + 18), 0));
            Assert.Equal(level, window.Raw[144]);
        }
    }

    /// <summary>
    /// Outside the fine window the CPU samples the exact translated horizon used by colour and depth passes, including the downhill slope.
    /// </summary>
    [Fact]
    public void Distant_land_uses_the_translated_grid_beyond_the_fine_window()
    {
        const int last = WorldLayout.HeightmapSize - 1;
        var coarse = new HeightWindow(last - 16, 8176, 8, 5, 5, Enumerable.Range(0, 25).Select(i => (ushort)(20000 - 1000 * (i % 5))).ToArray());
        var fine = new HeightWindow(last - 2, 8190, 1, 5, 5, new ushort[25]) { Surroundings = coarse };
        var snapshot = new HeightSnapshot(new ushort[9], 3, fine, 18);
        float x = Edge + 8 * WorldLayout.SampleSpacing;
        float expected = WorldLayout.RawToHeight(17000);

        Assert.Equal(expected, snapshot.HeightAt(x, 0), .01f);
        Assert.Equal(expected, snapshot.SmoothHeightAt(x, 0), .01f);
        snapshot.HeightAndNormalAt(x, 0, out float height, out var normal);
        Assert.Equal(expected, height, .01f);
        Assert.True(normal.X > 0);
    }
}
