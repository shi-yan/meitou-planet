using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// Build an overhanging display zone from the original placements. Projecting the source instances preserves the same trees as simulation
/// collision. Re-running the placer on the camera grid would give a different seed and differently spaced roots.
/// </summary>
internal sealed class PlanetFoliage(PlanetFace face, ZoneCoordinate zone, Func<PlanetZone, GroupedFoliageZone?> load)
{
    /// <summary>
    /// Ground and density samples per display zone.
    /// </summary>
    const int Size = FoliageGround.Size;

    /// <summary>
    /// Layouts intersected by this display zone, private to one worker job.
    /// </summary>
    readonly Dictionary<PlanetZone, GroupedFoliageZone?> _sources = [];

    /// <summary>
    /// Each source patch contributes only the density samples that project into this output zone.
    /// </summary>
    readonly Dictionary<FoliageGrassPatch, FoliageGrassPatch> _grass = [];

    /// <summary>
    /// Include only complete zones within the fine window, before its transition to coarse terrain.
    /// </summary>
    internal static bool Covered(ZoneCoordinate zone, HeightWindow window)
    {
        var (x, z) = WorldLayout.ZoneOrigin(zone);
        var (left, top) = window.WorldOf(0, 0);
        var (right, bottom) = window.WorldOf(window.Columns - 1, window.Rows - 1);
        float band = Terrain.TerrainRenderer.BandOf(window);

        return x >= left + band && z >= top + band && x + WorldLayout.ZoneSize <= right - band && z + WorldLayout.ZoneSize <= bottom - band;
    }

    /// <summary>
    /// Resolve both sides of a corner on the same lattice as the ground and grass.
    /// </summary>
    internal GroupedFoliageZone Build(bool farOnly)
    {
        var (x, z) = WorldLayout.ZoneOrigin(zone);
        var output = new FoliageZone { Zone = zone, Complete = !farOnly };
        var heights = new float[Size * Size];
        for (int j = 0; j < Size; j++)
        for (int i = 0; i < Size; i++)
        {
            double px = x + i * FoliageGround.Spacing, pz = z + j * FoliageGround.Spacing;
            // Take shared edge samples just inside this zone. Otherwise the boundary row belongs to the centre chart and reads zero.
            double sx = Math.Clamp(px, x + .001, x + WorldLayout.ZoneSize - .001);
            double sz = Math.Clamp(pz, z + .001, z + WorldLayout.ZoneSize - .001);
            var point = PlanetSurface.Resolve(face, sx, sz);

            if (!_sources.TryGetValue(point.Zone, out var source)) _sources.Add(point.Zone, source = load(point.Zone));
            if (source?.Ground is not { } ground || farOnly) continue;

            int index = j * Size + i;
            heights[index] = ground.Height((float)point.X, (float)point.Z);
            if (point.Face == PlanetFace.PositiveY) heights[index] *= (float)PlanetTerrain.CoastWeight(point.X, point.Z);
            SampleGrass(source.Zone, point, index, (float)x, (float)z);
        }

        foreach (var (address, source) in _sources)
        {
            if (source is null) continue;
            foreach (var group in source.Groups) Project(output, address.Face, group);
        }

        output.Grass.AddRange(_grass.Values);
        return FoliageGrouping.Group(output, farOnly ? null : new FoliageGround((float)x, (float)z, heights));
    }

    /// <summary>
    /// Match the existing grass sampler. Never reuse a chart-local density array at unrelated coordinates.
    /// </summary>
    void SampleGrass(FoliageZone source, SurfacePosition point, int index, float x, float z)
    {
        foreach (var patch in source.Grass)
        {
            float density = FoliageGrassField.DensityAt(patch, (float)point.X, (float)point.Z);
            if (density <= 0) continue;

            if (!_grass.TryGetValue(patch, out var projected))
            {
                projected = patch with { Density = new byte[Size * Size], X0 = x, Z0 = z, X1 = x + WorldLayout.ZoneSize, Z1 = z + WorldLayout.ZoneSize };
                _grass.Add(patch, projected);
            }

            projected.Density[index] = (byte)MathF.Round(255 * density);
        }
    }

    /// <summary>
    /// A source zone may contribute to several display zones. Assign each projected root to just one of them.
    /// </summary>
    void Project(FoliageZone output, PlanetFace owner, FoliageInstanceGroup group)
    {
        foreach (ref readonly var record in group.Instances.AsSpan())
        {
            var at = record.Transform.Translation;
            if (Math.Max(Math.Abs(at.X), Math.Abs(at.Z)) > WorldLayout.HalfWorldSize) continue;

            if (owner == PlanetFace.PositiveY) at.Y *= (float)PlanetTerrain.CoastWeight(at.X, at.Z);
            if (at.Y <= WorldWater.Height) continue;

            var address = new SurfacePosition(owner, at.X, at.Z, at.Y);
            if (!PlanetSurface.TryView(face, address, WorldLayout.HalfWorldSize, out var local, out double turn)) continue;

            var position = new Vector3((float)local.X, at.Y, (float)local.Z);
            if (WorldLayout.ZoneOf(position.X, position.Z) != zone) continue;
            if (!Matrix4x4.Decompose(record.Transform, out _, out var orientation, out _)) continue;

            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)turn) * orientation;
            output.Instances.Add(new(group.Mesh, group.Layer, position, record.Ground.Z, 0, rotation));
        }
    }
}
