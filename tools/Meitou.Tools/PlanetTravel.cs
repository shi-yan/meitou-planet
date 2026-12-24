using System.Globalization;
using System.Numerics;
using Meitou.Content;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Planet;

/// <summary>
/// Trace a great-circle journey over the installed map, starting on the home face.
/// </summary>
static class PlanetTravel
{
    /// <summary>
    /// Place a traveller at each continent's matching location and follow the first one's course.
    /// </summary>
    public static int Run(GameInstall install, string[] args)
    {
        if (args.Length != 5 || !Coordinate(args[0], out float x) || !Coordinate(args[1], out float z)
            || !double.TryParse(args[2], CultureInfo.InvariantCulture, out double yaw) || !double.IsFinite(yaw)
            || !double.TryParse(args[3], CultureInfo.InvariantCulture, out double step) || !double.IsFinite(step)
            || !int.TryParse(args[4], out int count) || count < 0)
        {
            Console.Error.WriteLine("Usage: meitou-tools planet <x> <z> <yaw-degrees> <step-units> <steps>");
            return 2;
        }

        using var map = TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(install));
        var terrain = new PlanetTerrain(map);
        var population = new PlanetPopulation(terrain, new WorldSettings());
        var id = new PlanetCharacter(PlanetFace.PositiveY, new CharacterId(0, 0));
        var height = terrain.TravelHeight(new(id.Origin, x, z));
        var position = new Vector3(x, (float)height, z);
        var source = new CharacterSnapshot(id.Source, null, position, 0, []);
        population.Seed(new WorldSnapshot(0, [source]));

        population.Move(id, 0, double.DegreesToRadians(yaw % 360));

        Console.WriteLine("step face zone x z height yaw-degrees nearby-origins-within-25");
        Print(0, population, id);
        for (int i = 0; i < count; i++)
        {
            population.Move(id, step);
            Print(i + 1, population, id);
        }

        return 0;
    }

    /// <summary>
    /// Parse a point on the closed source map.
    /// </summary>
    static bool Coordinate(string text, out float value) =>
        float.TryParse(text, CultureInfo.InvariantCulture, out value) && Math.Abs(value) <= WorldLayout.HalfWorldSize;

    /// <summary>
    /// Print the local address, heading and other residents in reach.
    /// </summary>
    static void Print(int index, PlanetPopulation population, PlanetCharacter id)
    {
        var motion = population[id];
        var p = motion.Position;
        var others = population.Nearby(p, 25)
            .Where(other => other != id)
            .Select(other => other.Origin);
        var yaw = double.RadiansToDegrees(motion.Yaw);

        Console.WriteLine(FormattableString.Invariant(
            $"{index} {p.Face} {p.Zone.Local} {p.X:F3} {p.Z:F3} {p.Height:F3} {yaw:F4} [{string.Join(',', others)}]"));
    }
}
