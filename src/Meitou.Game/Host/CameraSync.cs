using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Host.Cameras;
using Meitou.Game.Settings;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;

namespace Meitou.Game.Host;

/// <summary>
/// Keeps the drawn camera, the player interface's picking view and the simulation's camera focus, view cone, loading pause and camera leash in sync.
/// </summary>
sealed class CameraSync(GameHost host)
{
    /// <summary>
    /// The free camera's eye this far above the ground under it keeps the last focus: the zones load again once it comes down.
    /// </summary>
    const float FocusCeiling = KenshiCamera.FlightHeight;

    /// <summary>
    /// The settings' <c>npc range</c>, read once (reading settings.cfg every frame cost 0.09 ms), while no character renderer holds the slider's.
    /// </summary>
    float? _npcRange;

    /// <summary>
    /// The camera focus last sent to the world.
    /// </summary>
    Vector3 _lastFocus;

    /// <summary>
    /// A camera focus was sent to the world.
    /// </summary>
    bool _sentFocus;

    /// <summary>
    /// The window's aspect ratio, kept by the frame loop for <see cref="SendView"/>.
    /// </summary>
    internal float ViewAspect = 16f / 9;

    /// <summary>
    /// Reused buffer for <see cref="LeashAnchors"/> so per-frame and per-row range checks do not allocate.
    /// </summary>
    readonly List<Vector3> _leashAnchors = [];

    /// <summary>
    /// The character draw distance: the renderer's slider, else the settings' <c>npc range</c> (read once).
    /// </summary>
    float NpcRange => host.ActiveCharacters?.DrawDistance ?? (_npcRange ??= GameplaySettings.NpcRange(host.Install));


    /// <summary>
    /// Terrain and foliage caches accept local coordinates. Only characters in the displayed snapshot supply positions.
    /// </summary>
    internal IReadOnlyList<Vector3> KeptPositions(PlayerInterface ui)
    {
        if (!host.Config.KeepTexturesAtCharacters) return [];

        var snapshot = host.Session.CurrentSnapshot;
        IEnumerable<CharacterId> members = host.Config.KeepTexturesAtAllSquads
            ? snapshot.PlayerSquads.SelectMany(s => s.Members)
            : ui.PortraitBar.SquadBarMembers().Select(c => c.Id);
        return [.. members.Select(TourPosition).OfType<Vector3>()];
    }

    /// <summary>
    /// The position of a member represented in the current camera frame.
    /// </summary>
    internal Vector3? TourPosition(CharacterId id) =>
        host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == id) is { } c ? host.Characters.TrackedPosition(c) : null;

    /// <summary>
    /// A selected walker crossing the edge changes the camera's chart. Keep the rig distance and avoid interpolating across the map.
    /// </summary>
    internal void FollowPlanet(bool afterCamera = false)
    {
        if (host.Session is not WorldSession { World.Planet: not null } local) return;

        if (!local.FollowPlanet()) return;

        // A control step can cross after the normal camera pass. Restore the tracked character's actual height as well as
        // the rig, whose strategy pivot rests on the ground even when the pilot is airborne.
        if (afterCamera)
        {
            ApplyCamera(local.Camera.Current);
            host.Sandbox.FollowCamera();
        }

        if (host.ActiveWeather is { } weather) weather.World.CameraOnMap = host.OnHomeChart;

        if (host.Gpu?.Streamer is { } streamer)
        {
            // The cached shadow boxes and mover histories refer to the previous chart, even for a stationary sun.
            host.Gpu.Shadow?.ForgetCascades();
            streamer.ViewFace = local.ViewFace;
            streamer.LightFrame = local.LightFrame;
            host.ActiveObjects?.ShowLevel(local.ViewFace);
            // A late step has already passed the ordinary building diff. Publish the new poses before the first zone layout.
            if (afterCamera) host.BuildingSync.UpdateBuildings();

            var target = local.Camera.Current.Target;
            host.Gpu.Foliage?.ChangeLandscape(streamer, new(target.X, target.Z));
        }

        ResetFocusSent();
        SendFocus();
        Console.WriteLine("planet    camera " + local.ViewFace + " at " + local.Camera.Current.Target);
    }

    /// <summary>
    /// The drawn camera from a rig state.
    /// </summary>
    internal void ApplyCamera(CameraState s)
    {
        host.Camera.Target = s.Target;
        host.Camera.Yaw = s.Yaw;
        host.Camera.Pitch = s.Pitch;
        host.Camera.Distance = s.Distance;
        // The free camera is placed by its eye, in double precision (after the pose, which clears it).
        if (s.IsFree)
            host.Camera.PreciseEye = (s.Eye.X + (double)s.EyeResidual.X, s.Eye.Y + (double)s.EyeResidual.Y, s.Eye.Z + (double)s.EyeResidual.Z);

        // A cinema key's lens goes with the camera it held; the roll is photo mode's, which sets it again after this.
        (host.Camera.FocusDistance, host.Camera.Aperture, host.Camera.Roll) = (null, null, 0);
    }

    /// <summary>
    /// Gives the player interface the camera it picks with.
    /// </summary>
    internal void UpdateView(int width, int height)
    {
        host.Player.ViewProjection = host.Camera.View * host.Camera.Projection(width / (float)Math.Max(height, 1), host.Camera.Near,
            host.Camera.ViewDistance);
        host.Player.Eye = host.Camera.Eye;
        host.Player.Width = width;
        host.Player.Height = height;
    }

    /// <summary>
    /// Tells the world the camera it is looked at through, every frame once the frame has placed the drawn camera (the update flag of
    /// <see cref="MedicalTimeBudget"/>, the off-screen time and the sensing hooks, <see cref="MedicalClock"/>): the follow camera's target on the
    /// character and the eye's ground clearance come after the rig's camera, whose pivot sits on the terrain, so a character on a bridge high above
    /// it fell outside the rig's view while drawn mid-screen and moved on twice the time (#1384).
    /// </summary>
    internal void SendView()
    {
        if (host.Battle.IsBattle || host.Duel.IsDuel) return;
        var (fieldOfView, aspect) = host.Camera.CullCone(ViewAspect);
        host.Session.Enqueue(new CameraViewCommand(host.Camera.Eye, host.Camera.Forward, fieldOfView, aspect,
            NpcRange) { Tick = host.Session.CommandTick, FarClip = host.Camera.ViewDistance });
    }

    /// <summary>
    /// Tells the world where the camera looks, when it has moved enough to matter (the zones follow it).
    /// </summary>
    internal void SendFocus(Vector3? at = null)
    {
        if (host.Duel.IsDuel) return;   // the duel's worlds keep the focus on its spot (DuelSetup), wherever the camera flies
        var current = host.Session.Camera.Current;
        if (at is null && _sentFocus && current.IsFree
                && current.Eye.Y - host.Session.Camera.EyeGroundAt(current.Eye.X, current.Eye.Z, current.Eye.Y) > FocusCeiling)
            return;
        var target = at ?? current.Target;   // the cinema's camera while it holds the view
        if (_sentFocus && Vector3.DistanceSquared(target, _lastFocus) < 50 * 50) return;
        host.Session.Enqueue(new FocusCommand(target) { Tick = host.Session.CommandTick });
        _lastFocus = target;
        _sentFocus = true;
    }

    /// <summary>
    /// Clears the focus-sent latch so the next <see cref="SendFocus"/> pushes the new world's camera target.
    /// </summary>
    internal void ResetFocusSent() => _sentFocus = false;

    /// <summary>
    /// Switches the loading pause for the frame (<see cref="WorldSession.LoadingPause"/>): on with its setting, except on the title and in the play
    /// benchmark, which have no original counterpart to hold, and on a <c>--server</c>, whose world one camera's load must not hold.
    /// </summary>
    internal void UpdateLoadingPause() =>
        host.Session.LoadingPause = host.Config.LoadingPause && !host.TitleScreen.TitleVisible && host.GameOptions.PlayBench is null
            && !host.GameOptions.Server;

    /// <summary>
    /// Switches the camera leash for the frame: always while the server forces it (<see cref="ClientSession.LeashForced"/>), else on with its setting, except while
    /// <paramref name="held"/> (a flight or the cinematic camera has the view), on the title, in photo mode and in the play benchmark (its script pans
    /// far from the squad).
    /// </summary>
    internal void UpdateCameraLeash(bool held)
    {
        var leash = host.Session.Camera.Leash;
        leash.Anchors ??= LeashAnchors;
        bool restricted = host.Session.LeashForced
            || host.Config.CameraLeash && !host.TitleScreen.TitleVisible && host.Session.Camera.Free.Photo is null
            && host.GameOptions.PlayBench is null;
        leash.Restricted = restricted;
        leash.Enabled = host.Session.LeashForced || restricted && !held;
    }

    /// <summary>
    /// The camera leash's anchors: every one of the player's characters where the camera would track it (a carried one at its carrier); only the
    /// viewer's own while the server forces the leash.
    /// </summary>
    IReadOnlyList<Vector3> LeashAnchors()
    {
        bool forced = host.Session.LeashForced;
        _leashAnchors.Clear();
        foreach (var c in host.Session.CurrentSnapshot.Characters)
            if (c.IsPlayer && (!forced || host.Player.IsViewers(c)))
                _leashAnchors.Add(host.Characters.TrackedPosition(c));

        return _leashAnchors;
    }
}
