using System;
using System.Numerics;
using Meitou.Content;
using Meitou.Data.World;

namespace PlanetCircuit;

/// <summary>
/// A tangent plane through the +Y / +X edge. Its origin occupies an empty offshore zone in Meitou's local physics space.
/// </summary>
internal static class Crossing
{
    /// <summary>
    /// The playable mode is independent of frame capture.
    /// </summary>
    internal static bool Enabled => Environment.GetEnvironmentVariable("MEITOU_CROSSING") == "1";

    /// <summary>
    /// Local physics origin, aligned to the height grid.
    /// </summary>
    internal static readonly Vector2 Origin = Hybrid.Enabled
        ? Hybrid.Atlas.Regions[0].Origin
        : new(27.5f * WorldLayout.ZoneSize, 20.5f * WorldLayout.ZoneSize);

    /// <summary>
    /// The radial direction on the shared boundary.
    /// </summary>
    internal static readonly Vector3d Up = PlanetSurface.Direction(new(PlanetFace.PositiveY, WorldLayout.HalfWorldSize, WorldLayout.HalfWorldSize / 2));

    /// <summary>
    /// Perpendicular to the edge towards +X.
    /// </summary>
    internal static readonly Vector3d Across = new Vector3d(1, -1, 0).Normalized();

    /// <summary>
    /// Along the edge towards increasing chart Z.
    /// </summary>
    internal static readonly Vector3d Along = Vector3d.Cross(Across, Up);

    /// <summary>
    /// The start used by both the loader and the simulation.
    /// </summary>
    internal static readonly Vector2 Start = Hybrid.Enabled
        ? Origin - new Vector2(108, 0)
        : Local(new SurfacePosition(PlanetFace.PositiveY, 147362, 73695));

    /// <summary>
    /// One native zone at the centre, with a one-zone margin for streamed coastal terrain.
    /// </summary>
    internal static readonly ZoneCoordinate Centre = WorldLayout.ZoneOf(Origin.X, Origin.Y);

    /// <summary>
    /// Half the width of a local zone.
    /// </summary>
    internal const int Radius = WorldLayout.ZoneSize / 2;

    /// <summary>
    /// Height of the dry path.
    /// </summary>
    internal const float Deck = WorldWater.Height + 24;

    /// <summary>
    /// Project a physics position onto the sphere, preserving the character's physical elevation above the water datum.
    /// </summary>
    internal static SurfacePosition Address(Vector3 p)
    {
        var delta = Across * (p.X - Origin.X) + Along * (p.Z - Origin.Y);
        var point = PlanetSurface.FromCartesian(Up * PlanetSurface.Radius + delta);

        return point with { Height = p.Y };
    }

    /// <summary>
    /// Convert a face-owned location into the local navigation grid.
    /// </summary>
    internal static Vector2 Local(SurfacePosition point)
    {
        var ray = PlanetSurface.Direction(point);
        double facing = Vector3d.Dot(ray, Up);
        if (facing <= 0) throw new ArgumentOutOfRangeException(nameof(point));

        var tangent = ray * (PlanetSurface.Radius / facing);

        return Origin + new Vector2((float)Vector3d.Dot(tangent, Across), (float)Vector3d.Dot(tangent, Along));
    }

    /// <summary>
    /// Rasterize both coastal strips onto one grid for drawing, mouse picking, pathfinding and collision.
    /// </summary>
    internal static TerrainPatch Build(ZoneCoordinate zone, string id, MarsBlock? block = null)
    {
        using var map = TerrainHeightmap.Open(GameInstall.Locate() ?? throw new InvalidOperationException("Kenshi installation missing"));
        using var mars = Continents.OpenMars();
        var terrain = Continents.Create(map, mars);
        var region = block?.Region;
        int radius = block?.Radius ?? Radius;
        int side = 2 * radius / WorldLayout.SampleSpacing + 1;
        var raw = new ushort[side * side];
        var (left, top) = WorldLayout.ZoneOrigin(zone);
        var centre = new Vector2((float)left + Radius, (float)top + Radius);
        var (column, row) = WorldLayout.ToSample(centre.X - radius, centre.Y - radius);

        for (int j = 0; j < side; j++)
        for (int i = 0; i < side; i++)
        {
            var position = centre + new Vector2(i, j) * WorldLayout.SampleSpacing - new Vector2(radius);
            var point = region?.Address(position) ?? Address(new(position.X, 0, position.Y));
            double shore = terrain.Ground(point);
            if (region is null)
            {
                int x = (int)(position.X - Origin.X);
                int z = (int)(position.Y - Origin.Y);
                double fade = Math.Clamp((3 * Radius - Math.Max(Math.Abs(x), Math.Abs(z))) / 450.0, 0, 1);

                shore = Math.Max(shore, Causeway(x, z)) * fade;
            }

            raw[j * side + i] = WorldLayout.HeightToRaw(shore);
        }

        Console.WriteLine($"Crossing {zone} built from {terrain.TileReads} source tiles, {terrain.ResidentTiles} resident");
        return new TerrainPatch(id, (int)column, (int)row, side, side, raw);
    }

    /// <summary>
    /// A narrow raised path with wider landings, since the source chart edges meet in open water.
    /// </summary>
    static double Causeway(int x, int z)
    {
        double width = 54 + Math.Clamp((Math.Abs(x) - 54) * .65, 0, 210);
        double drop = Math.Max(Math.Abs(z) - width, Math.Abs(x) - 1300);

        return Deck - .28 * Math.Max(0, drop);
    }
}
