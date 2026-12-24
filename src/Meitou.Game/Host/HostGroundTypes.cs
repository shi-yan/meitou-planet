using System.Numerics;
using Meitou.Data;
using Meitou.Data.World;
using Meitou.Simulation.Ground;

namespace Meitou.Game.Host;

/// <summary>
/// The ground types the mods' systems ask for (docs/modding.md "Ground types"), from what the footsteps read: the biome and overlay maps (<see
/// cref="Game.Audio.GroundSurfaces"/>, safe on any thread) and the buildings' floor materials (<see cref="Game.Rendering.Objects.BuildingFloors"/>,
/// which locks). Asked on the simulation's thread.
/// </summary>
sealed class HostGroundTypes(GameHost host, GameDatabase db) : IGroundTypes
{
    /// <summary>
    /// The planar mod API always refers to Kenshi. A planetary camera can leave its chart independently of these simulation calls.
    /// </summary>
    readonly Lazy<Audio.GroundSurfaces> _ground = new(() => host.BootHost.Planetary
        ? new Audio.GroundSurfaces(host.Install, db)
        : host.Sound.GroundSurfacesOf(db));

    /// <summary>
    /// The terrain's type, or null while its maps load (or with no install to read them from).
    /// </summary>
    public GroundType? Terrain(float x, float z) =>
        _ground.Value.At(x, z) is >= 0 and <= (int)GroundType.Dirt and var type ? (GroundType)type : null;

    /// <summary>
    /// The terrain's type where it is <paramref name="steepness"/> steep (its slope layer where drawn), or null while its maps load.
    /// </summary>
    public GroundType? Terrain(float x, float z, float steepness) =>
        _ground.Value.At(x, z, steepness) is >= 0 and <= (int)GroundType.Dirt and var type ? (GroundType)type : null;

    /// <summary>
    /// The building floor's material at the point, or null when no building's floor is known there yet.
    /// </summary>
    public GroundType? Building(Vector3 point, bool inside) =>
        host.ObjectSpace?.FloorMaterialUnder(point, inside) is >= 0 and <= (int)GroundType.Dirt and var type ? (GroundType)type : null;
}
