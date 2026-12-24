using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Meitou.Data.World;
using Meitou.Modding;
using Meitou.Simulation.Population;

namespace PlanetCircuit;

/// <summary>
/// The central crossing is pinned. Build neighbouring patches one at a time off the frame thread, keeping both sides of a border warm.
/// </summary>
internal sealed class CrossingView(ModTerrain terrain)
{
    /// <summary>
    /// Fixed local footprint shared by all frames.
    /// </summary>
    static readonly ZoneCoordinate[] Margin = Neighbours().ToArray();

    /// <summary>
    /// Native patches queued or installed in this world.
    /// </summary>
    readonly HashSet<ZoneCoordinate> _resident = [];

    /// <summary>
    /// Nearby projected zones for all current party members and the camera.
    /// </summary>
    readonly HashSet<ZoneCoordinate> _wanted = [];

    /// <summary>
    /// Only the game thread publishes a worker's immutable result.
    /// </summary>
    Task<TerrainPatch>? _job;

    /// <summary>
    /// Destination of the pending job.
    /// </summary>
    ZoneCoordinate _target;

    /// <summary>
    /// World generation that owns the requests.
    /// </summary>
    int _epoch = -1;

    /// <summary>
    /// Last reported player side.
    /// </summary>
    PlanetFace? _shown;

    /// <summary>
    /// Nothing is rebuilt on a change of face alone.
    /// </summary>
    internal void Update(ModFrame frame)
    {
        if (frame.TitleOpen) return;
        if (_epoch != frame.WorldNumber)
        {
            _epoch = frame.WorldNumber;
            _job = null;
            _shown = null;
            _resident.Clear();
            foreach (var zone in Margin)
            {
                if (terrain.Find(Key(zone)) != null) _resident.Add(zone);
            }
        }

        _wanted.Clear();
        bool found = false;
        foreach (var actor in frame.Snapshot.Characters)
        {
            if (!actor.IsPlayer) continue;
            Request(actor.Position);
            if (!found) Report(frame, actor.Position);
            found = true;
        }

        if (!found) return;
        Request(frame.CameraTarget);
        Publish();
    }

    /// <summary>
    /// Eight neighbours in native physics space, each sampling whichever face owns each vertex.
    /// </summary>
    static IEnumerable<ZoneCoordinate> Neighbours()
    {
        var centre = Crossing.Centre;
        for (int x = -1; x <= 1; x++)
        for (int z = -1; z <= 1; z++)
            if (x != 0 || z != 0) yield return new(centre.X + x, centre.Y + z);
    }

    /// <summary>
    /// Keep previously loaded ground for a wider margin to avoid churn on backtracking.
    /// </summary>
    void Request(Vector3 point)
    {
        foreach (var zone in Margin)
        {
            var (x, z) = WorldLayout.ZoneOrigin(zone);
            double reach = _resident.Contains(zone) ? Crossing.Radius : ZoneActivation.LoadingPauseReach;
            if (point.X < x - reach || point.X > x + WorldLayout.ZoneSize + reach) continue;
            if (point.Z < z - reach || point.Z > z + WorldLayout.ZoneSize + reach) continue;

            _wanted.Add(zone);
        }
    }

    /// <summary>
    /// Discard stale results. Only queued terrain commands change physics, navigation and rendering.
    /// </summary>
    void Publish()
    {
        if (_job is { IsCompleted: true } finished)
        {
            _job = null;
            var patch = finished.GetAwaiter().GetResult();
            if (_wanted.Contains(_target) && terrain.Set(patch))
            {
                _resident.Add(_target);
                Console.WriteLine($"Crossing queued {_target}");
            }
        }

        foreach (var zone in Margin)
        {
            if (_resident.Contains(zone) && !_wanted.Contains(zone) && terrain.Remove(Key(zone)))
            {
                _resident.Remove(zone);
                Console.WriteLine($"Crossing released {zone}");
            }
        }

        if (_job != null) return;
        foreach (var zone in _wanted)
        {
            if (_resident.Contains(zone)) continue;

            _target = zone;
            _job = Task.Run(() => Crossing.Build(zone, Key(zone)));
            break;
        }
    }

    /// <summary>
    /// Stable identifier within the mod's patch namespace.
    /// </summary>
    static string Key(ZoneCoordinate zone) => "shore-" + zone;

    /// <summary>
    /// The sign of the tangent coordinate distinguishes the two sides of this particular seam.
    /// </summary>
    void Report(ModFrame frame, Vector3 point)
    {
        var face = point.X > Crossing.Origin.X ? PlanetFace.PositiveX : PlanetFace.PositiveY;
        if (_shown == face) return;

        _shown = face;
        Console.WriteLine($"Crossing player {face} tick {frame.Tick} at {point}");
        frame.Notify(face == PlanetFace.PositiveY ? "+Y  |  +X →" : "← +Y  |  +X");
    }
}
