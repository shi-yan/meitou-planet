using System;
using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;

namespace PlanetCircuit;

/// <summary>
/// One native world per active face. Native X/Z and character handles stay local to that world.
/// </summary>
internal sealed class FaceGrid
{
    /// <summary>
    /// Stable face tag used in manifests, saves and diagnostics.
    /// </summary>
    internal PlanetFace Face { get; }

    /// <summary>
    /// Validate the face before creating any native addresses.
    /// </summary>
    internal FaceGrid(PlanetFace face)
    {
        if (!Enum.IsDefined(face)) throw new ArgumentOutOfRangeException(nameof(face));

        Face = face;
    }

    /// <summary>
    /// A character handle is unique only inside its own world.
    /// </summary>
    internal (PlanetFace Face, CharacterId Id) Character(CharacterId id) => (Face, id);

    /// <summary>
    /// A position goes directly to this chart, without an ocean reservation or a tangent transform.
    /// </summary>
    internal SurfacePosition Address(Vector3 position) => new(Face, position.X, position.Z, position.Y);

    /// <summary>
    /// Native zone lookup for actors and the camera, including the last sample at the positive map boundary.
    /// </summary>
    internal PlanetZone Zone(Vector3 position) => Address(position).Zone;

    /// <summary>
    /// Stable, face-qualified id for a streamed zone's layers.
    /// </summary>
    internal string Prefix(PlanetZone zone)
    {
        if (zone.Face != Face || !zone.Local.IsInsideGrid) throw new ArgumentOutOfRangeException(nameof(zone));

        return $"PlanetCircuit/face/{Face}/{zone.Local.X}/{zone.Local.Y}/";
    }
}
