using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Sky;

namespace Meitou.Tests.World;

/// <summary>
/// A change of chart should be invisible to a camera looking at an open-water highlight.
/// </summary>
public sealed class PlanetLightFrameTests
{
    /// <summary>
    /// Compare world-space directions in the shared tangent plane, including the flight route's off-centre turn.
    /// </summary>
    [Fact]
    public void Sun_glint_and_waves_follow_the_camera_on_every_edge()
    {
        const float edge = WorldLayout.HalfWorldSize;
        var clock = new SkyClock(54, 5, 23) { SunTurn = .34f };
        foreach (var face in Enum.GetValues<PlanetFace>())
        foreach (var (dx, dz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
        {
            var at = new SurfacePosition(face, dx == 0 ? -59560 : dx * edge, dz == 0 ? 59560 : dz * edge);
            var next = PlanetSurface.Resolve(face, at.X + dx, at.Z + dz);
            var frame = default(PlanetLightFrame).Cross(face, next, out float turn);
            Assert.Equal((float)PlanetSurface.ChartTurn(face, next), turn);

            var sun = clock.SunDirection(11);
            var heading = Vector3.Normalize(new Vector3(.4f, .2f, .8f));
            var view = Vector3.Transform(heading, Matrix4x4.CreateRotationY(turn));
            var glint = Vector3.Reflect(Vector3.Transform(sun, frame.Rotation), Vector3.UnitY);
            float expected = Vector3.Dot(heading, Vector3.Reflect(sun, Vector3.UnitY));
            Assert.InRange(Math.Abs(expected - Vector3.Dot(view, glint)), 0, 1e-6f);

            var pivot = new Vector2((float)next.X, (float)next.Z);
            var point = new Vector2((float)at.X + dx, (float)at.Z + dz);
            var offset = new Vector2(87, -145);
            var local = frame.ToView(offset);
            Assert.InRange(Vector2.Distance(new(view.X, view.Z), frame.ToView(new(heading.X, heading.Z))), 0, 1e-6f);
            Assert.InRange(Vector2.Distance(frame.WavePoint(pivot + local), point + offset), 0, .04f);
        }
    }

    /// <summary>
    /// The off-centre east coast turn changes the SkyX +Z sample if the camera yaw leaks into the light calculation.
    /// </summary>
    [Theory]
    [InlineData(8)]
    [InlineData(14)]
    [InlineData(23)]
    [InlineData(2)]
    public void Rebase_preserves_light_strength_on_land_water_and_clouds(float hour)
    {
        var sun = new SkyClock(54, 5, 23).SunDirection(hour);
        var mars = new SurfacePosition(PlanetFace.PositiveX, -WorldLayout.HalfWorldSize, 59560);
        var frame = default(PlanetLightFrame).Cross(PlanetFace.PositiveY, mars, out _);
        SkyRenderer.State At(PlanetLightFrame view) =>
            SkyRenderer.PhysicalState(sun, view, 10000, Vector3.One, ExposureConstants.Default, 1, true, new(.5f), 60, true);

        var before = At(default);
        var after = At(frame);

        Assert.Equal(Vector3.Transform(before.Sun, frame.Rotation), after.Sun);
        Assert.Equal(Vector3.Transform(before.Light.Glint.Direction, frame.Rotation), after.Light.Glint.Direction);
        Assert.Equal(before.SunLight, after.SunLight);
        Assert.Equal(before.Light.Glint.Colour, after.Light.Glint.Colour);
        Assert.Equal(before.CloudKey, after.CloudKey);
        Assert.Equal(before.CloudZenith, after.CloudZenith);
        Assert.Equal(before.Colours.Horizon, after.Colours.Horizon);
        Assert.Equal(before.MinLuminance, after.MinLuminance);
    }

    /// <summary>
    /// Generated charts must never borrow the home biome's sun multiplier. Both home modes preserve the night floor.
    /// </summary>
    [Fact]
    public void Only_home_uses_the_biome_light_map_and_only_planetary_home_tapers_it()
    {
        const float floor = SkyRenderer.NightAmbientFloor;
        Assert.Equal(1 + floor, SkyRenderer.AmbientMapMode(null, floor));
        Assert.Equal(3 + floor, SkyRenderer.AmbientMapMode(PlanetFace.PositiveY, floor));

        foreach (var face in Enum.GetValues<PlanetFace>())
        {
            if (face == PlanetFace.PositiveY) continue;

            Assert.Equal(0, SkyRenderer.AmbientMapMode(face, floor));
        }
    }

    /// <summary>
    /// A reverse traversal at the same point cancels the first rotation and translation. A remote jump starts a new local frame.
    /// </summary>
    [Fact]
    public void Returning_to_home_restores_the_original_wave_and_sun_axes()
    {
        const int edge = WorldLayout.HalfWorldSize;
        var home = new SurfacePosition(PlanetFace.PositiveY, edge, 59560);
        var mars = new SurfacePosition(PlanetFace.PositiveX, -edge, 59560);
        var away = default(PlanetLightFrame).Cross(home.Face, mars, out var turn);
        Assert.InRange(turn, .44f, .45f);

        var back = away.Cross(mars.Face, home, out var reverse);
        Assert.Equal(-turn, reverse, 5);
        Assert.Equal(0, back.Yaw, 5);
        var sample = new Vector2(edge - 100, 59580);
        Assert.Equal(sample, back.WavePoint(sample));
        var retained = back.RelativeTo(away);
        Assert.InRange(Vector2.Distance(away.WavePoint(retained.WavePoint(sample)), sample), 0, .04f);
        Assert.Equal(sample, back.RelativeTo(back).WavePoint(sample));
        Assert.Equal(default, away.Cross(mars.Face, new(PlanetFace.NegativeX, 0, 0), out _));
    }
}
