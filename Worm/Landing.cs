using System;
using System.Collections.Generic;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Planet;
using Meitou.Simulation.Population;

namespace Gallowmaw;

/// <summary>
/// Local flight demonstration. The ordinary Great Desert mod has no code component.
/// </summary>
public sealed class Landing : IMod
{
    /// <inheritdoc/>
    public void Initialize(ModContext context)
    {
        context.AddSystem("landing", ctx => new Encounter(ctx.Find<PopulationSystem>(), ctx.Data), SystemAnchor.End);
    }
}

/// <summary>
/// Spawn once on approach, on the same chart as the landing pad. The home ranges leave the landing and dismount corridor open.
/// </summary>
internal sealed class Encounter(PopulationSystem? population, PopulationData data) : ITickSystem, IStateHashed
{
    /// <summary>
    /// Centre of the surveyed clearing on the Mars crop.
    /// </summary>
    static readonly Vector2 Pad = new(-80100, 57024);

    /// <summary>
    /// Non-overlapping ranges in the grassland west of the wood.
    /// </summary>
    readonly List<Roamer> _animals = Ranges(data);

    /// <summary>
    /// The mixed demo loads a separate data mod. Keep the original patrols and their variants stable.
    /// </summary>
    static List<Roamer> Ranges(PopulationData data)
    {
        var animals = new List<Roamer>();
        var worms = data.FactionIndex("7-Gallowmaw.mod");
        if (worms >= 0)
        {
            const string worm = "6-Gallowmaw.mod";
            animals.Add(new(worm, worms, Pad + new Vector2(-275, -90), 1, 1f));
            animals.Add(new(worm, worms, Pad + new Vector2(-40, -310), 2, 1.5f));
            animals.Add(new(worm, worms, Pad + new Vector2(-275, -325), 3, 0.25f));
        }

        var herd = data.FactionIndex("7-Stegodigrade.mod");
        if (herd >= 0)
        {
            const string stego = "6-Stegodigrade.mod";
            animals.Add(new(stego, herd, Pad + new Vector2(-245, 210), 4, 1f));
            animals.Add(new(stego, herd, Pad + new Vector2(-10, 275), 5, 0.55f));
        }

        return animals;
    }

    /// <inheritdoc/>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        if (world.Planet is not { } planet || population is null || world.Tick % 30 != 0) return;
        if (!Near(world.Characters)) return;

        foreach (var animal in _animals) animal.Step(world, planet, population);
    }

    /// <summary>
    /// Camera motion alone never creates actors. Ignore the same coordinates on Kenshi.
    /// </summary>
    static bool Near(CharacterTable table)
    {
        for (int i = 0; i < table.HighWater; i++)
        {
            ref readonly var actor = ref table.Next[i];
            if (!actor.Alive || actor.Surface.Face != PlanetFace.PositiveX || table.Cold(i)?.IsPlayer != true) continue;

            var at = new Vector2(actor.Position.X, actor.Position.Z);
            if (Vector2.DistanceSquared(at, Pad) < 3000 * 3000) return true;
        }

        return false;
    }

    /// <inheritdoc/>
    public void Hash(ref StateHasher hasher)
    {
        foreach (var animal in _animals) animal.Hash(ref hasher);
    }
}

/// <summary>
/// Each animal chooses short walking legs. Only idle, conscious animals take a new destination.
/// </summary>
internal sealed class Roamer(string recordId, int faction, Vector2 centre, int variant, float age)
{
    /// <summary>
    /// Keep the original generation even after death to avoid replacement spawns.
    /// </summary>
    CharacterId _id = CharacterId.None;

    /// <summary>
    /// Independent sequence of candidates for this range.
    /// </summary>
    int _choice;

    /// <summary>
    /// Native movement handles pathfinding, body speed and animation.
    /// </summary>
    internal void Step(World world, PlanetSpace planet, PopulationSystem population)
    {
        var table = world.Characters;
        if (_id.IsNone) Spawn(world, planet, population);
        if (!table.TryResolveNext(_id, out int slot) || table.Cold(slot) is not { } cold) return;

        ref readonly var actor = ref table.Next[slot];
        if (actor.Task != (byte)CharacterTask.Idle || actor.Surface.Face != PlanetFace.PositiveX || !CharacterFacts.Conscious(cold)) return;
        if (!cold.CarriedBy.IsNone || cold.ModHold is not null || cold.InCombat || cold.IsImprisoned) return;

        var current = new Vector2(actor.Position.X, actor.Position.Z);
        if (!Choose(planet, current, out var goal)) return;

        MovementSystem.GoTo(table, slot, new((float)goal.X, (float)goal.Z), SpeedMode.Walk);
    }

    /// <summary>
    /// Sandbox animals start as adults. Apply growth once, before the first frame, then let the animal age normally.
    /// </summary>
    void Spawn(World world, PlanetSpace planet, PopulationSystem population)
    {
        if (!Choose(planet, null, out var start)) return;

        var table = world.Characters;
        var at = new Vector2((float)start.X, (float)start.Z);
        _id = population.SpawnSandbox(world, recordId, at, false, variant: variant, faction: faction);
        if (!table.TryResolveNext(_id, out int index) || table.Cold(index) is not { } body) return;

        // Changing age changes capacity but leaves the adult's current health and blood in place.
        if (BodySystem.SetAnimalAge(body, age, refreshLook: true) && body.Race is { } race)
        {
            var bodies = population.Data.Bodies;
            body.Medical!.Heal(new MedicalContext(bodies.Constants, bodies.Options, race));
        }

        table.Next[index].Surface = start;
        table.Place(index, table.Next[index].Position, 0);
    }

    /// <summary>
    /// Use dry points with room for the animal's footprint. Reject short shuffles and legs through trunks or water.
    /// </summary>
    bool Choose(PlanetSpace planet, Vector2? origin, out SurfacePosition goal)
    {
        for (int i = 0; i < 24; i++)
        {
            int n = _choice++;
            float angle = variant * 2 + n * 2.3999632f;
            var point = centre + new Vector2(MathF.Sin(angle), MathF.Cos(angle)) * (50 + n % 5 * 15);
            var from = origin ?? point;
            if (origin.HasValue && Vector2.DistanceSquared(from, point) < 90 * 90) continue;

            if (Clear(planet, from, point, out goal)) return true;
        }

        goal = default;
        return false;
    }

    /// <summary>
    /// Check intermediate samples against the same terrain and trunk cutters used by walkers.
    /// </summary>
    bool Clear(PlanetSpace planet, Vector2 from, Vector2 to, out SurfacePosition goal)
    {
        goal = default;
        int count = (int)MathF.Ceiling(Vector2.Distance(from, to) / WorldLayout.SampleSpacing);
        for (int i = 0; i <= count; i++)
        {
            var at = count == 0 ? to : Vector2.Lerp(from, to, (float)i / count);
            var point = new SurfacePosition(PlanetFace.PositiveX, at.X, at.Y);
            goal = point with { Height = planet.Terrain.Ground(point) };
            if (goal.Height <= WorldWater.Height || planet.Navigation.Canopy?.BlocksFoot(goal, age > 1 ? 40 : 30) == true) return false;
        }

        return true;
    }

    /// <summary>
    /// The actor identity and next destination both affect simulation state.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        hasher.Add(_id);
        hasher.Add(_choice);
    }
}
