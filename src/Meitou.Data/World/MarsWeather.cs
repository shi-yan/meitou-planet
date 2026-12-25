using System.Numerics;

namespace Meitou.Data.World;

/// <summary>
/// Weather over generated land. Moving fronts depend only on planet position and game hours so an unattended farm sees the same rain as the camera.
/// </summary>
public readonly record struct MarsWeather(float WindSpeed, Vector2 Direction, float Clouds, float Rain)
{
    /// <summary>
    /// Ocean and positions outside this chart contribute no local weather. Project the prevailing wind into each chart's tangent plane.
    /// </summary>
    public static MarsWeather At(MarsLandscape land, float x, float z, double hours)
    {
        if (Math.Max(Math.Abs(x), Math.Abs(z)) > WorldLayout.HalfWorldSize) return default;

        var (kind, wet) = land.Climate.Sample(x, z);
        if (kind == 0) return default;

        var frame = PlanetSurface.Frame(new(land.Face, x, z));
        var p = frame.Up * PlanetSurface.Radius;
        double along = p.X - .8 * p.Y + hours * 4600;
        double across = p.Z + .45 * p.Y;
        float front = FoliageNoise.Coverage(along, across, 32000, 0, 1);
        float gust = FoliageNoise.Coverage(along + 8317, across, 16000, 0, 1);
        float clouds = Math.Clamp(front + .55f * wet - .29f, 0, 1);

        // Wet woodland needs showers above one third strength to put more water into an ordinary farm than it consumes.
        float rain = Math.Clamp((clouds - .57f) * 5, 0, 1) * wet;

        var local = frame.Local(new(-1, .8, gust - .5));
        var direction = new Vector2((float)local.X, (float)local.Z);
        if (direction.LengthSquared() < 1e-8f) direction = Vector2.UnitX;

        return new(8 + 55 * gust, Vector2.Normalize(direction), clouds, rain);
    }

    /// <summary>
    /// Drive cloud cover, surface wetness, water ripples and the installed rain particles with the same strength the farm receives.
    /// </summary>
    public WeatherState Sky(WeatherDef rain) => new()
    {
        Weather = Rain > 0 ? rain : WeatherDef.Clear,
        Strength = Rain,
        WindDirection = Direction,
        WindSpeed = WindSpeed,
        CloudDrift = Direction * WindSpeed,
        CloudDensity = Clouds,
        SkyColourMultiplier = Vector3.One * (1 - Clouds * .25f),
        Rain = Rain * 100,
        Wetness = Rain
    };
}
