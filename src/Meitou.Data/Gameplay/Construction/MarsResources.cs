using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Data.Gameplay.Construction;

/// <summary>
/// Generated continent rules. Moisture and altitude follow the vegetation map. Deposits are stable in planet coordinates across saves and chart turns.
/// </summary>
static class MarsResources
{
    /// <summary>
    /// Dry soil favours arid crops, temperate soil green crops and the wettest ground swamp crops.
    /// </summary>
    internal static (float Green, float Arid, float Swamp) Coverage(MarsClimate climate, float x, float z)
    {
        var (kind, wet) = climate.Sample(x, z);
        if (kind == 0) return default;

        float arid = Math.Clamp((.55f - wet) / .4f, 0, 1);
        float swamp = Math.Clamp((wet - .7f) / .3f, 0, 1);
        return (1 - arid - swamp, arid, swamp);
    }

    /// <summary>
    /// Field values are fractions. Submerged samples, including the tapered ocean margin, cannot support a mine, well or crop.
    /// </summary>
    internal static float Yield(MarsLandscape land, int resource, Vector3 at)
    {
        if (at.Y <= WorldWater.Height || Math.Max(Math.Abs(at.X), Math.Abs(at.Z)) > WorldLayout.HalfWorldSize) return 0;

        var (kind, wet) = land.Climate.Sample(at.X, at.Z);
        if (kind == 0) return 0;

        float altitude = MarsClimate.AltitudeFactor(at.Y);
        if (resource == MachineData.GroundResource) return Math.Min(1, wet * 1.28f) * altitude;
        if (resource == MachineData.WaterResource) return wet * (.3f + .7f * altitude);

        var p = PlanetSurface.Direction(new(land.Face, at.X, at.Z)) * PlanetSurface.Radius;
        double x = p.X + .57 * p.Y, z = p.Z - .83 * p.Y;
        return resource switch
        {
            ResourceField.StoneResource => FoliageNoise.Coverage(x, z, 1600, .18f, 1.8f),
            ResourceField.IronResource => FoliageNoise.Coverage(x + 7123, z, 2900, .47f, 2.4f),
            ResourceField.CopperResource => FoliageNoise.Coverage(x, z - 18511, 2100, .53f, 2.4f),
            ResourceField.CarbonResource => FoliageNoise.Coverage(x - 3923, z, 3600, .56f, 2.2f),
            _ => 0
        };
    }
}
