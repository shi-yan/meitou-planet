using System.Numerics;
using Meitou.Simulation.Population;

namespace Meitou.Simulation;

/// <summary>
/// The world's loading step: the nearby population prepared without a tick.
/// </summary>
public sealed partial class World
{
    /// <summary>
    /// Prepares nearby population at a frame boundary and publishes it without running AI, movement, combat or game time.
    /// </summary>
    public bool PreparePopulation(Vector3 cameraFocus) => PreparePopulation(cameraFocus, Data.World.PlanetFace.PositiveY);

    /// <summary>
    /// A camera on Mars cannot activate an original town at matching coordinates. Players on the home chart still request their own zones.
    /// </summary>
    internal bool PreparePopulation(Vector3 cameraFocus, Data.World.PlanetFace face)
    {
        if (Characters.Phase != TablePhase.Outside)
            throw new InvalidOperationException("population loading requires a tick boundary");

        var population = _systems.OfType<PopulationSystem>().FirstOrDefault();
        if (population is null)
        {
            StateObservers.Loaded?.TellPending(this);
            return true;
        }

        bool ready;
        Characters.BeginTick();
        Characters.Phase = TablePhase.SlowWorld;
        try
        {
            ready = population.PrepareLoading(this, Planet is null || face == Data.World.PlanetFace.PositiveY ? cameraFocus : null);
        }
        finally
        {
            Characters.Phase = TablePhase.Outside;
            Characters.EndTick();
        }

        StateObservers.Loaded?.TellPending(this);
        if (Settings.PublishSnapshots)
        {
            Publish();
            KeepPrevious(Snapshot, _shownBuffer);
        }

        return ready;
    }

    /// <summary>
    /// One frame of the loading pause at a tick boundary (<see cref="LoadingPause"/>), with the camera focus last sent (a queued
    /// <see cref="FocusCommand"/>, else the population's): whether the world is held after it, given whether it was and whether it is paused
    /// otherwise, and whether the camera's load is under way (<see cref="PopulationSystem.CameraLoading"/>). Without a population or a focus, neither.
    /// </summary>
    public (bool Held, bool Loading) StepLoadingPause(bool held, bool paused)
    {
        if (Characters.Phase != TablePhase.Outside)
            throw new InvalidOperationException("the loading pause requires a tick boundary");

        var population = _systems.OfType<PopulationSystem>().FirstOrDefault();
        var pending = Commands.LastDue<FocusCommand>(Tick);
        if (Planet is not null && pending is { Face: not Data.World.PlanetFace.PositiveY }) return (false, false);
        if (population is null || (pending?.Position ?? population.Focus) is not { } focus) return (false, false);

        held = LoadingPause.Step(this, population, focus, held, paused);
        return (held, population.CameraLoading);
    }
}