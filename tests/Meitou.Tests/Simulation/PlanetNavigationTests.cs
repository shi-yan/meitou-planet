using Meitou.Content;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Planet;
using SimWorld = Meitou.Simulation.World;
using static Meitou.Simulation.Planet.PlanetNavigation;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Exercise the live planetary movement phase and its surface queries.
/// </summary>
public class PlanetNavigationTests
{
    /// <summary>
    /// Eastern seam of the home chart.
    /// </summary>
    const int Edge = WorldLayout.HalfWorldSize;

    /// <summary>
    /// One simulation, with a deliberately unrelated flat ground provider.
    /// </summary>
    static SimWorld Make(PlanetTerrain terrain) =>
        new(new WorldSettings(), new OpenGroundWalkability((_, _) => 900), null, null, terrain);

    /// <summary>
    /// Enter an ordinary surface move on the current tick.
    /// </summary>
    static CharacterId Walk(SimWorld world, SurfacePosition start, SurfacePosition end, float speed = 30)
    {
        var id = world.Characters.Spawn(new CharacterHot { Surface = start, WalkSpeed = speed, MaxSpeed = speed }, new CharacterCold(), world.Tick);
        world.Commands.Enqueue(new MoveOrder([id], new((float)end.X, 0, (float)end.Z)) { Tick = world.Tick, TargetFace = end.Face });
        return id;
    }

    /// <summary>
    /// Both ends of a fast step are clear. The middle intersects a wall on the receiving face.
    /// </summary>
    [Fact]
    public void Swept_wall_blocks_a_fast_crossing_but_not_the_opposite_face()
    {
        using var world = Make(new(_ => null));
        var start = new SurfacePosition(PlanetFace.PositiveY, Edge - 10, 0);
        var end = new SurfacePosition(PlanetFace.PositiveX, -Edge + 16, 0);
        var wall = new PlanetWall(end with { X = -Edge + 2, Z = -8 }, end with { X = -Edge + 2, Z = 8 });
        var nav = world.Planet!.Navigation;
        nav.SetWalls([wall]);
        Assert.Equal(Passage.Blocked, nav.Sweep(start, end, 4));
        Assert.Equal(Passage.Clear, nav.Sweep(start, start, 4));
        Assert.Equal(Passage.Clear, nav.Sweep(end, end, 4));
        var other = end with { Face = PlanetFace.NegativeX };
        Assert.Equal(Passage.Clear, nav.Sweep(other with { X = -Edge }, other, 4));

        var id = Walk(world, start, end, 900);
        world.RunTick();
        var midway = world.Characters.Previous[id.Slot].Surface;
        Assert.True(Math.Abs(midway.Z) > 4);
        Assert.True(PlanetSurface.Distance(start, midway) <= 30.001);
        for (int i = 0; i < 4; i++) world.RunTick();

        Assert.Equal(end, world.Characters.Previous[id.Slot].Surface);
        Assert.Equal(WalkEnd.Finished, world.Characters.Cold(id.Slot)!.WalkEnd);
    }

    /// <summary>
    /// A wall on one chart can touch a body on the other. A new obstruction invalidates an already planned leg.
    /// </summary>
    [Fact]
    public void Cached_detour_cannot_enter_a_newly_blocked_destination()
    {
        using var world = Make(new(_ => null));
        var start = new SurfacePosition(PlanetFace.PositiveY, Edge - 5, 0);
        var end = new SurfacePosition(PlanetFace.PositiveX, -Edge + 16, 0);
        var point = end with { X = -Edge + 1 };
        var obstacle = new PlanetWall(point, point, 2);
        var nav = world.Planet!.Navigation;
        nav.SetWalls([obstacle]);
        Assert.Equal(Passage.Blocked, nav.Sweep(start, start with { X = Edge - 1 }, 4));
        var id = Walk(world, start with { X = Edge - 6 }, end);
        world.RunTick();
        world.RunTick();
        var cold = world.Characters.Cold(id.Slot)!;
        Assert.NotNull(cold.SurfaceRoute);
        nav.SetWalls([obstacle, new(end, end)]);

        for (int i = 0; i < 60; i++) world.RunTick();

        Assert.Equal(WalkEnd.Failed, cold.WalkEnd);
        Assert.Null(cold.SurfaceRoute);
        Assert.True(PlanetSurface.Distance(end, world.Characters.Previous[id.Slot].Surface) >= 4);
    }

    /// <summary>
    /// The direct step hits a wall before the seam. Its detour needs terrain across the seam.
    /// </summary>
    [Fact]
    public void Detour_waits_for_the_receiving_face()
    {
        using var world = Make(new(_ => null));
        var start = new SurfacePosition(PlanetFace.PositiveY, Edge - 10, 64);
        var end = new SurfacePosition(PlanetFace.PositiveX, -Edge + 16, 64);
        var wall = start with { X = Edge - 5 };
        world.Planet!.Navigation.SetWalls([new(wall, wall)]);
        var loaded = new HashSet<PlanetZone> { start.Zone };
        world.Planet.LoadedZones = loaded;
        var id = Walk(world, start, end, 60);
        world.RunTick();
        Assert.Equal(start, world.Characters.Previous[id.Slot].Surface);
        Assert.NotNull(world.Characters.Cold(id.Slot)!.SurfaceGoal);
        loaded.Add(end.Zone);
        for (int i = 0; i < 30; i++) world.RunTick();

        Assert.Equal(end, world.Characters.Previous[id.Slot].Surface);
    }

    /// <summary>
    /// A diagonal can clip a third zone in a fraction of a step even when both endpoints are resident.
    /// </summary>
    [Fact]
    public void Missing_intermediate_zone_suspends_the_order()
    {
        using var world = Make(new(_ => null));
        var start = new SurfacePosition(PlanetFace.PositiveY, -9, -10);
        var end = start with { X = 10, Z = 9 };
        var id = Walk(world, start, end, 900);
        var loaded = new HashSet<PlanetZone> { start.Zone, end.Zone };
        world.Planet!.LoadedZones = loaded;
        world.RunTick();
        Assert.Equal(start, world.Characters.Previous[id.Slot].Surface);
        loaded.Add((start with { X = 1 }).Zone);
        world.RunTick();
        Assert.Equal(end, world.Characters.Previous[id.Slot].Surface);
    }

    /// <summary>
    /// Stationary actors retain their own source tiles under cache pressure. A release returns the cache to its normal bound.
    /// </summary>
    [Fact]
    [Slow]
    public void Occupied_tiles_survive_more_than_one_camera_block()
    {
        using var map = Open();
        var terrain = new PlanetTerrain(map);
        using var world = Make(terrain);
        const int count = PlanetTerrain.TileLimit + 3;
        for (int i = 0; i < count; i++)
        {
            var start = new SurfacePosition((PlanetFace)(i % 6), (i / 6) * WorldLayout.ZoneSize + 20, 40);
            world.Characters.Spawn(new CharacterHot { Surface = start }, new CharacterCold(), world.Tick);
        }

        world.RunTick();
        for (int i = 1; i <= count; i++) terrain.Ground(new(PlanetFace.PositiveY, 0, -i * WorldLayout.ZoneSize));
        world.RunTick();
        foreach (var c in world.Characters.Previous)
        {
            if (c.Alive) terrain.Ground(c.Surface);
        }

        Assert.Equal(count * 2, terrain.TileReads);
        world.Planet!.LoadedZones = new HashSet<PlanetZone>();
        world.RunTick();
        Assert.Equal(PlanetTerrain.TileLimit, terrain.ResidentTiles);
    }

    /// <summary>
    /// A steep dry triangle introduced by a face-local edit must not leak to its twin.
    /// </summary>
    [Fact]
    [Slow]
    public void Terrain_edits_change_walkability_on_only_one_chart()
    {
        using var map = Open();
        var terrain = new PlanetTerrain(map);
        var nav = new PlanetNavigation(terrain);
        var a = new SurfacePosition(PlanetFace.PositiveY, 4, 2);
        var b = a with { Face = PlanetFace.PositiveX };
        const int mid = WorldLayout.HeightmapSize / 2;
        var floor = Enumerable.Repeat((ushort)2000, 9).ToArray();
        var flat = TerrainPatches.Empty.With(new TerrainPatch("floor", mid, mid, 3, 3, floor));
        terrain.SetPatches(a.Face, flat);
        terrain.SetPatches(b.Face, flat);
        Assert.Equal(Passage.Clear, nav.Sweep(a, a, 4));
        terrain.SetPatches(a.Face, flat.With(new TerrainPatch("peak", mid + 2, mid, 1, 1, [ushort.MaxValue])));
        Assert.Equal(Passage.Blocked, nav.Sweep(a, a, 4));
        Assert.Equal(Passage.Clear, nav.Sweep(b, b, 4));
    }

    /// <summary>
    /// Read the installed base without shared edits.
    /// </summary>
    static TerrainHeightmap Open()
    {
        var install = GameInstall.Locate();
        Assert.SkipWhen(install is null, "No Kenshi install configured.");
        return TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(install!));
    }
}
