using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Ragdolls;

/// <summary>
/// Collision sources and frame changes for local rigid bodies. Terrain reaches across the edge of a tile's chart.
/// </summary>
sealed class RagdollCharts(IRagdollEnvironment home, Planet.PlanetSpace? planet)
{
    /// <summary>
    /// One stable collision source per face. Original level geometry belongs to home.
    /// </summary>
    readonly Dictionary<PlanetFace, IRagdollEnvironment> _sources = [];

    /// <summary>
    /// The planar scene keeps the host's collision source unchanged.
    /// </summary>
    public IRagdollEnvironment For(PlanetFace face)
    {
        if (planet is null) return home;
        if (!_sources.TryGetValue(face, out var source))
        {
            source = new Ground(planet, face, face == PlanetFace.PositiveY ? home : null);
            _sources.Add(face, source);
        }

        return source;
    }

    /// <summary>
    /// A root that has left its current chart must change frame before publication.
    /// </summary>
    public static bool Outside(World world, Vector3 root) =>
        world.Planet is not null && MathF.Max(MathF.Abs(root.X), MathF.Abs(root.Z)) > WorldLayout.HalfWorldSize;

    /// <summary>
    /// Move an escaping root into its next chart. The same turn applies to all body offsets and velocities.
    /// </summary>
    public static bool Cross(World world, ref CharacterHot hot, Vector3 root, out float turn)
    {
        turn = 0;
        if (!Outside(world, root)) return false;

        var target = PlanetSurface.Resolve(hot.Surface.Face, root.X, root.Z);
        turn = (float)PlanetSurface.ChartTurn(hot.Surface.Face, target);
        hot.Surface = target with { Height = root.Y };
        hot.Yaw += turn;

        return true;
    }

    /// <summary>
    /// Terrain including the coast taper, with the host's buildings and map features on the original chart.
    /// </summary>
    sealed class Ground(Planet.PlanetSpace space, PlanetFace face, IRagdollEnvironment? level) : IRagdollEnvironment
    {
        /// <summary>
        /// Collision tiles can extend over a seam.
        /// </summary>
        public int GroundGeneration => space.Terrain.GroundGeneration;

        /// <summary>
        /// Level geometry revision.
        /// </summary>
        public int Generation => level?.Generation ?? (space.Navigation.Buildings(face)?.Generation ?? -1) + 1;

        /// <summary>
        /// Physical terrain under the water.
        /// </summary>
        public float GroundHeight(float x, float z, float nearY) => (float)space.Terrain.RayHeight(PlanetSurface.Resolve(face, x, z));

        /// <summary>
        /// Rooms that cut the terrain.
        /// </summary>
        public bool IsInsideCutInterior(Vector3 point) => level?.IsInsideCutInterior(point) ?? false;

        /// <summary>
        /// Placed level collision.
        /// </summary>
        public bool Buildings(Vector3 min, Vector3 max, List<Vector3> triangles)
            => (level ?? space.Navigation.Buildings(face))?.Buildings(min, max, triangles) ?? true;

        /// <summary>
        /// Static exterior collision.
        /// </summary>
        public bool Features(Vector3 min, Vector3 max, List<Vector3> triangles) => level?.Features(min, max, triangles) ?? true;
    }
}
