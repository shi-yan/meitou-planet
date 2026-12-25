using System.Numerics;
using Meitou.Data.World;
using Meitou.Game;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Shadows;
using Meitou.Simulation.Construction;
using Meitou.Game.Rendering.Terrain;
using Meitou.Simulation;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Planet;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The client camera, orders and population share the same chart address.
/// </summary>
public class PlanetClientTests
{
    /// <summary>
    /// Header and last sample of a full chart include the zero-height edge. The middle of the coast tapers to half height.
    /// </summary>
    [Fact]
    public void Render_windows_use_the_planetary_coast()
    {
        const int side = WorldLayout.HeightmapSize;
        var window = new HeightWindow(0, side / 2, 1, side, 1, Enumerable.Repeat((ushort)4000, side).ToArray());
        PlanetWindows.Taper(window);
        Assert.Equal(0, window.Raw[0]);
        Assert.Equal(0, window.Raw[^1]);
        Assert.Equal(2000, window.Raw[64]);
        Assert.Equal(2000, window.Raw[^65]);
        Assert.Equal(4000, window.Raw[128]);
        Assert.Equal(4000, window.Raw[side / 2]);
    }

    /// <summary>
    /// A camera or player on a different continent must not activate the original town at the same coordinates.
    /// </summary>
    [Fact]
    public void Town_activation_only_tracks_home_viewers()
    {
        var data = SyntheticTown.Data(SyntheticTown.Database());
        using var population = new PopulationSystem(data, new PopulationSettings { CheckEveryTicks = 1 });
        using var world = new SimWorld(new WorldSettings(), new OpenGroundWalkability((_, _) => 300), [population], null, new PlanetTerrain(_ => null));
        var town = SyntheticTown.Centre;
        var actor = new CharacterHot { Surface = new(PlanetFace.PositiveX, town.X, town.Z) };
        world.Characters.Spawn(actor, new CharacterCold { IsPlayer = true }, 0);
        world.PreparePopulation(town, PlanetFace.PositiveX);
        Assert.Null(population.Focus);
        Assert.Empty(population.ActiveZones);

        world.Commands.Enqueue(new FocusCommand(town) { Face = PlanetFace.PositiveX, Tick = 0 });
        Assert.False(world.StepLoadingPause(false, true).Held);
        Assert.Null(population.Focus);
        world.RunTicks(2);
        Assert.Empty(population.PlayerZones);
        Assert.Null(population.Focus);
        Assert.Equal(1, world.Characters.Spawns);

        world.Commands.Enqueue(new FocusCommand(town) { Tick = world.Tick });
        world.RunTicks(2);
        Assert.Equal(town, population.Focus);
        Assert.True(world.Characters.Spawns > 1);
    }

    /// <summary>
    /// A run across a turning edge keeps the pose of each link and its nearby trees. Distant buildings never wrap into this chart.
    /// </summary>
    [Fact]
    public void Wall_gate_and_foliage_keep_their_display_poses_on_a_rotated_seam()
    {
        const int edge = WorldLayout.HalfWorldSize;
        const PlanetFace view = PlanetFace.PositiveX;
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .3f);
        foreach (float offset in new[] { -40f, 10f, 160f })
        {
            var p = new Vector3(75, 300, edge + offset);
            var plan = PlanetDisplay.Resolve(view, new PlannedBuilding("wall", p, rotation));
            Assert.Equal(offset < 0, plan.Face == view);
            var site = new BuildingSnapshot("1", plan.Record, plan.Position, plan.Rotation, 0, null, 1, 1, 1, [], true, false) { Face = plan.Face };
            var projected = PlanetDisplay.Project(view, site)!;
            Assert.InRange(Vector3.Distance(p, projected.Position), 0, .02f);
            Assert.InRange(MathF.Abs(Quaternion.Dot(rotation, projected.Rotation)), .99999f, 1.00001f);
            if (offset < 0) continue;

            Assert.Null(PlanetDisplay.Project(view, site with { Position = new(0, 300, 0) }));
            var transform = Matrix4x4.CreateFromQuaternion(plan.Rotation);
            transform.Translation = plan.Position;
            var tree = new FoliageInstanceRecord { Transform = transform, Ground = new(plan.Position.X, plan.Position.Z, 1, 0) };
            var root = FoliageCrossing.Project(tree, plan.Face, view)!.Value;
            Assert.InRange(Vector3.Distance(projected.Position, root.Transform.Translation), 0, .02f);
            Assert.True(FoliageInstanceRecord.Pack(root, new float[17]));
            var back = FoliageCrossing.Project(root, view, plan.Face)!.Value;
            Assert.InRange(Vector3.Distance(plan.Position, back.Transform.Translation), 0, .02f);
        }
    }

    /// <summary>
    /// A ridge beyond the old edge occupies its own texel in the shadow sweep, at the same spacing as the surrounding terrain.
    /// </summary>
    [Fact]
    public void Projected_shadow_grid_preserves_both_sides_of_the_seam()
    {
        var window = new HeightWindow(WorldLayout.HeightmapSize - 9, 8192, 8, 3, 3, [1, 2, 3, 4, 5, 6, 7, 8, 9]);
        var sweep = ShadowPass.ShadowGrid(window, 5, out var origin);
        for (int i = 0; i < 3; i++)
        {
            var (x, z) = window.WorldOf(i, 1);
            var sample = (new Vector2((float)x, (float)z) - origin) / window.Spacing;
            Assert.Equal(window.Raw[3 + i], sweep[(int)sample.Y * 5 + (int)sample.X]);
        }
    }

    /// <summary>
    /// The local order has no explicit face. Crossing switches the camera, filters the prior chart and preserves the zoom.
    /// </summary>
    [Fact]
    [Slow]
    public void Local_pick_across_the_edge_moves_the_lead_and_camera()
    {
        var install = InstallData.Install;
        Assert.SkipWhen(install is null, "Kenshi install not found.");
        using var map = TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(install!));
        using var nav = new NavSystem(install!, InstallData.FullLoadOrder!, InstallData.Levels!, (x, z) => map.HeightAt(x, z));
        var terrain = new PlanetTerrain(face => face == PlanetFace.PositiveY ? map : null);
        const int edge = WorldLayout.HalfWorldSize;
        var spot = new Vector3(edge - 2, 100, 0);
        using var session = new WorldSession(new PlanetWorldSource(terrain, nav), spot, (-edge, -edge, edge, edge), (_, _) => 0);
        session.RequestPause();
        session.Camera.Place(new(spot.X, spot.Z), 0, .6f, 430, 100);
        var distance = session.Camera.Current.Distance;
        var world = session.World;
        var actor = new CharacterHot { Surface = new(PlanetFace.PositiveY, spot.X, 0), MaxSpeed = 30, WalkSpeed = 30 };
        var id = world.Characters.Spawn(actor, new CharacterCold { IsPlayer = true }, 0);
        world.Characters.Spawn(actor, new CharacterCold(), 0);
        var ui = new PlayerInterface(session, (_, _) => 0, c => c.Position);
        var pick = ui.Picking.MoveHit(new(edge + 3, 250, 0), -Vector3.UnitY);
        Assert.Equal(new Vector3(edge + 3, WorldWater.Height, 0), pick);
        world.Player.Selection.Add(id);
        ui.Move(pick!.Value, queued: false);
        session.Step(7);
        Assert.True(session.FollowPlanet());
        Assert.Equal(PlanetFace.PositiveX, session.ViewFace);
        Assert.Equal(distance, session.Camera.Current.Distance);
        Assert.Equal(-edge + 3, session.Camera.Current.Target.X);
        Assert.Equal(id, Assert.Single(session.CurrentSnapshot.Characters).Id);
        Assert.Equal(2, world.Snapshot.Characters.Count);
        var neighbour = Assert.Single(session.DrawSnapshot(false).Characters, c => c.Id != id);
        Assert.Equal(-edge - 2, neighbour.Position.X);
        Assert.Equal(edge - 2, world.Snapshot.Characters.Single(c => c.Id != id).Position.X);
        Assert.Equal(neighbour.Position, session.DrawSnapshot(true).Characters.Single(c => c.Id != id).Position);
        session.Enqueue(new MoveOrder([id], new(-edge + 6, 0, 0)) { Tick = world.Tick });
        session.Step(5);
        Assert.Equal(-edge + 6, world.Characters.Previous[id.Slot].Surface.X);
    }
}
