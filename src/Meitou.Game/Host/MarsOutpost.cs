using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Game.Building;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Production;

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
    /// The use markers at the front of the oven must face the approach from the well.
    /// </summary>
    const string Oven = "5368-furniture_otto.mod";

    /// <summary>
    /// Keep the arrival court open between the industrial row, the house and the fields.
    /// </summary>
    static readonly (string Record, int X, int Z, TaskType Job)[] Layout =
    [
        ("4092-TwoStorey.mod", 0, -144, 0),          // Small shack
        ("2098-gamedata.base", -180, -144, 0),     // Automatic ore drill
        ("1509-gamedata.base", -180, 0, 0),        // Stone mine
        ("42188-rebirth.mod", -180, 162, 0),       // Wind generators
        ("42188-rebirth.mod", 0, 162, 0),
        ("1924-gamedata.base", 108, -108, 0),      // Automatic well
        ("56899-farm.mod", 180, 72, TaskType.OperateMachinery),            // Greenfruit
        ("40548-small_changes_otto.mod", 180, 180, TaskType.OperateMachinery), // Wheat
        ("1533314-rebirth.mod", 72, 288, TaskType.OperateAutomaticMachinery), // Grain silo
        (Oven, 288, 270, TaskType.OperateAutomaticMachinery), // Bread oven
        ("868-gamedata.base", 342, 180, TaskType.OperateStorage), // Bread basket
        ("12840-nodes_otto.mod", 288, -108, 0), // Reserve tank. The farmer takes water directly from the well.
        ("43911-rebirth.mod", 306, 72, TaskType.OperateStorage) // Greenfruit storage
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
        foreach (var (record, x, z, _) in Layout)
        {
            var position = Ground(planet.Terrain, x, z);
            var rotation = record == Oven ? Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI) : Quaternion.Identity;
            plans.Add(new PlannedBuilding(record, position, rotation) { Face = Centre.Face });
        }

        plans.AddRange(Entrance(planet.Terrain, construction.Data));
        var sites = construction.PlaceSites(world, plans, complete: true);
        if (sites.Any(site => site is null)) throw new InvalidOperationException("Cannot place the Mars outpost with these building records.");

        for (int i = 0; i < members.Count; i++)
        {
            int slot = members[i].Slot;
            var position = Ground(planet.Terrain, i * 10, 0);
            world.Characters.Next[slot].Surface = Centre;
            world.Characters.Place(slot, position, 0);
            if (i == 0) AssignJobs(world.Characters.Cold(slot)!, sites);
        }
    }

    /// <summary>
    /// One shared endpoint per joint. Use the installed scaled link lengths, including the gate's own span.
    /// </summary>
    internal static IEnumerable<PlannedBuilding> Entrance(PlanetTerrain terrain, Func<string, BuildingBuildData?> definition)
    {
        var start = Ground(terrain, 432, -162);
        const string wall = "3005-Walls.mod";
        foreach (string record in new[] { wall, "3007-Walls.mod", wall })
        {
            var data = definition(record) ?? throw new InvalidOperationException("Missing outpost entrance piece.");
            var target = Ground(terrain, 432, start.Z - (float)Centre.Z + data.LinkLength);
            var piece = WallLine.Facing(data, start, target);
            yield return new PlannedBuilding(record, start, piece.Rotation) { Face = Centre.Face };
            start = WallLine.Ends(data, start, piece.Rotation).End;
        }
    }

    /// <summary>
    /// Ordinary removable jobs. The automatic machine order also gives its input hauling companion.
    /// </summary>
    static void AssignJobs(CharacterCold worker, BuildSite?[] sites)
    {
        for (int i = 0; i < Layout.Length; i++)
        {
            var job = Layout[i].Job;
            if (job != 0) PermaJobs.Give(worker, job, new PermaJob(job, sites[i]!.Id));
        }
    }

    /// <summary>
    /// Use the chart's exact height, rejecting a replacement map that would submerge this start.
    /// </summary>
    static Vector3 Ground(PlanetTerrain terrain, float x, float z)
    {
        var point = Centre with { X = Centre.X + x, Z = Centre.Z + z };
        double height = terrain.Ground(point);
        if (height <= WorldWater.Height) throw new InvalidOperationException("The outpost site is underwater on this atlas.");

        return new((float)point.X, (float)height, (float)point.Z);
    }
}
