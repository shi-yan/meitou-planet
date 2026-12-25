using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Planet;

/// <summary>
/// Host-owned maps and a dedicated Kenshi level service for one planetary session. Dispose the service and maps after the session.
/// </summary>
public sealed class PlanetWorldSource
{
    /// <summary>
    /// Face-addressed ground and edit layers.
    /// </summary>
    readonly PlanetTerrain _terrain;

    /// <summary>
    /// The home map's builder, including runtime buildings and door state.
    /// </summary>
    readonly NavSystem _kenshi;

    /// <summary>
    /// When true the client population streamer owns the service's load and unload requests.
    /// </summary>
    public bool HostStreamsLevels { get; init; }

    /// <summary>
    /// Optional native Mars vegetation, shared with the renderer.
    /// </summary>
    public MarsLandscape? Mars { get; init; }

    /// <summary>
    /// Generated relief and vegetation keyed by chart, when using a coordinated atlas.
    /// </summary>
    public IReadOnlyDictionary<PlanetFace, MarsLandscape>? Landscapes { get; init; }

    /// <summary>
    /// Home-chart queries and fixture door callbacks for the host.
    /// </summary>
    public IWalkability Walkability { get; }

    /// <summary>
    /// Positive Y must be the original heightmap the service builds over.
    /// </summary>
    public PlanetWorldSource(PlanetTerrain terrain, NavSystem kenshi)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentNullException.ThrowIfNull(kenshi);
        if (!terrain.HasTerrain(PlanetFace.PositiveY)) throw new ArgumentException(nameof(terrain));

        _terrain = terrain;
        _kenshi = kenshi;
        Walkability = new NavAdapter(kenshi.Walkability);
    }

    /// <summary>
    /// Create a world with a fresh movement state. Only one world may tick on the source at a time.
    /// </summary>
    public World Create(WorldSettings settings, IEnumerable<ITickSystem>? systems = null)
    {
        return Create(settings, systems, _terrain);
    }

    /// <summary>
    /// Failed loads must leave the running world's patches unchanged.
    /// </summary>
    internal World Replacement(WorldSettings settings, IEnumerable<ITickSystem> systems) => Create(settings, systems, _terrain.Fresh());

    /// <summary>
    /// Bind the correct terrain instance to the shared installation.
    /// </summary>
    World Create(WorldSettings settings, IEnumerable<ITickSystem>? systems, PlanetTerrain terrain)
    {
        var world = new World(settings, Walkability, systems, null, terrain);
        if (Landscapes is not null) world.Planet!.Landscapes = Landscapes;
        else if (Mars is not null) world.Planet!.Landscapes = new Dictionary<PlanetFace, MarsLandscape> { [Mars.Face] = Mars };

        world.Planet!.Navigation.AttachKenshi(_kenshi, HostStreamsLevels);
        world.Planet.Navigation.Canopy = _kenshi.CreateCanopy(Mars, Landscapes);
        return world;
    }
}
