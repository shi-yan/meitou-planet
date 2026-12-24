using Meitou.Data.World;

namespace Meitou.Simulation.Planet;

/// <summary>
/// A character's birthplace and source identity. The birthplace stays fixed during travel.
/// </summary>
public readonly record struct PlanetCharacter(PlanetFace Origin, CharacterId Source);

/// <summary>
/// Independent surface travellers seeded from one map snapshot. Mutate serially between neighbour query rounds.
/// </summary>
public sealed class PlanetPopulation
{
    #region Residents

    /// <summary>
    /// Current pose by stable identity, independent of which face owns the ground.
    /// </summary>
    readonly Dictionary<PlanetCharacter, SurfaceMotion> _residents = [];

    /// <summary>
    /// Shared height source with continent-specific terrain patches.
    /// </summary>
    readonly PlanetTerrain _terrain;

    /// <summary>
    /// Shared spherical neighbour index.
    /// </summary>
    readonly SurfaceIndex<PlanetCharacter> _index;

    /// <summary>
    /// Empty population using the world's neighbour cell scale.
    /// </summary>
    public PlanetPopulation(PlanetTerrain terrain, WorldSettings settings)
    {
        if (!(settings.GridCellSize >= 1) || !float.IsFinite(settings.GridCellSize))
            throw new ArgumentOutOfRangeException(nameof(settings));

        _terrain = terrain;
        _index = new(settings.GridCellSize);
    }

    /// <summary>
    /// The resident's current address and local heading.
    /// </summary>
    public SurfaceMotion this[PlanetCharacter id] => _residents[id];

    /// <summary>
    /// Seed one independent copy of each source character per face, retaining its source elevation.
    /// </summary>
    public void Seed(WorldSnapshot snapshot)
    {
        if (_residents.Count != 0) throw new InvalidOperationException("Population already seeded.");

        foreach (var face in Enum.GetValues<PlanetFace>())
        {
            foreach (var character in snapshot.Characters)
            {
                var p = character.Position;
                var point = new SurfacePosition(face, p.X, p.Z, p.Y);
                var id = new PlanetCharacter(face, character.Id);
                _residents.Add(id, new(point, character.Yaw));
                _index.Set(id, point);
            }
        }
    }

    /// <summary>
    /// Advance by the caller's integrated travel distance, optionally steering to a local yaw before moving.
    /// This is surface integration only. The caller chooses a traversable step.
    /// </summary>
    public SurfaceMotion Move(PlanetCharacter id, double distance, double? yaw = null)
    {
        var old = _residents[id];
        var step = old with { Yaw = yaw ?? old.Yaw };
        if (!double.IsFinite(step.Yaw)) throw new ArgumentOutOfRangeException(nameof(yaw));

        var next = step.Advance(distance);
        if (distance != 0)
        {
            var position = next.Position with { Height = _terrain.TravelHeight(next.Position) };
            next = next with { Position = position };
            _index.Set(id, position);
        }

        _residents[id] = next;
        return next;
    }

    #endregion

    #region Neighbours

    /// <summary>
    /// Residents within a surface arc, including the centre. Stable order by birth face, slot and generation.
    /// </summary>
    public List<PlanetCharacter> Nearby(SurfacePosition centre, double radius)
    {
        var result = _index.Nearby(centre, radius);
        result.Sort(Compare);
        return result;
    }

    /// <summary>
    /// Deterministic order independent of bucket insertion and movement history.
    /// </summary>
    static int Compare(PlanetCharacter a, PlanetCharacter b) =>
        (a.Origin, a.Source.Slot, a.Source.Generation).CompareTo((b.Origin, b.Source.Slot, b.Source.Generation));

    #endregion
}
