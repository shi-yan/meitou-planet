using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Host;

/// <summary>
/// Optional local Wanderer start on the coordinated atlas. After founding, the settlement belongs to the ordinary player building registry.
/// </summary>
internal static class MarsOutpost
{
    /// <summary>
    /// A grassland terrace above the western canyon with iron, stone and groundwater.
    /// </summary>
    internal static readonly SurfacePosition Centre = new(PlanetFace.PositiveX, -34848, -43200);

    /// <summary>
    /// Keep the arrival court open between the industrial row, the house and the fields.
    /// </summary>
    static readonly (string Record, int X, int Z)[] Layout =
    [
        ("4092-TwoStorey.mod", 0, -144),          // Small shack
        ("2098-gamedata.base", -180, -144),     // Automatic ore drill
        ("1509-gamedata.base", -180, 0),        // Stone mine
        ("42188-rebirth.mod", -180, 162),       // Wind generators
        ("42188-rebirth.mod", 0, 162),
        ("1924-gamedata.base", 108, -108),      // Automatic well
        ("12840-nodes_otto.mod", 234, -108),     // Water tank
        ("56899-farm.mod", 180, 72),            // Greenfruit
        ("40548-small_changes_otto.mod", 180, 180) // Wheat
    ];

    /// <summary>
    /// Found one player town using the game's complete-site path. Do not regenerate a dismantled building on load.
    /// </summary>
    internal static void Found(World world, IReadOnlyList<CharacterId> members)
    {
        if (world.Planet is not { } planet || !planet.Landscapes.ContainsKey(Centre.Face))
            throw new InvalidOperationException("The Mars outpost requires a generated +X climate.");

        var construction = world.SystemOf<ConstructionSystem>() ?? throw new InvalidOperationException("Construction is unavailable.");
        var plans = new List<PlannedBuilding>(Layout.Length);
        foreach (var (record, x, z) in Layout)
        {
            var position = Ground(planet.Terrain, x, z);
            plans.Add(new PlannedBuilding(record, position, Quaternion.Identity) { Face = Centre.Face });
        }

        var sites = construction.PlaceSites(world, plans, complete: true);
        if (sites.Any(site => site is null)) throw new InvalidOperationException("Cannot place the Mars outpost with these building records.");

        for (int i = 0; i < members.Count; i++)
        {
            int slot = members[i].Slot;
            var position = Ground(planet.Terrain, i * 10, 0);
            world.Characters.Next[slot].Surface = Centre;
            world.Characters.Place(slot, position, 0);
        }
    }

    /// <summary>
    /// Use the chart's exact height, rejecting a replacement map that would submerge this start.
    /// </summary>
    static Vector3 Ground(PlanetTerrain terrain, int x, int z)
    {
        var point = Centre with { X = Centre.X + x, Z = Centre.Z + z };
        double height = terrain.Ground(point);
        if (height <= WorldWater.Height) throw new InvalidOperationException("The outpost site is underwater on this atlas.");

        return new((float)point.X, (float)height, (float)point.Z);
    }
}
