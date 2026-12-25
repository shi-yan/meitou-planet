using Meitou.Simulation.Ai;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Kidnap;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Planet;

/// <summary>
/// Expose only the food goal to the chooser. Registering the whole town system would enable flat-map fixture searches in unrelated jobs.
/// </summary>
internal sealed class PlanetMeals(PopulationData data, PopulationSystem population, CarrySystem carry) : ITickSystem, IStateHashed, IDutyGoalOwner
{
    /// <summary>
    /// The normal food finder, plan and walk. Goal interruption belongs to the AI's duty registry.
    /// </summary>
    readonly TownDutySystem _meals = new(data, population, carry) { FoodOnly = true };

    /// <inheritdoc/>
    void IDutyGoalOwner.RegisterGoals(DutyGoals goals) => ((IDutyGoalOwner)_meals).RegisterGoals(goals);

    /// <inheritdoc/>
    public void SlowWorld(World world) => _meals.SlowWorld(world);

    /// <inheritdoc/>
    public void Hash(ref StateHasher hasher) => _meals.Hash(ref hasher);
}
