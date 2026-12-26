using Meitou.Data.World;
using Meitou.Simulation.Planet;
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Text.Json;
using Meitou.Modding;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Ragdolls;
using Meitou.Simulation.Session;

namespace Zeppelin;

/// <summary>
/// A local console instruction, applied only on the simulation thread.
/// </summary>
internal sealed record ScoutOrder(string Action, IReadOnlyList<CharacterId> Crew, int Damage, SurfacePosition? Destination = null) : SimCommand;

/// <summary>
/// The render pose and console readout published alongside the crew.
/// </summary>
internal sealed record ScoutState(Vector3 Position, float Yaw, float Open, float Spin, float Hp, float GlideSeconds, CharacterId Pilot,
    CharacterId Gunner, string Phase, string? Weapon, string Result, int CargoStacks, PlanetFace Face)
    : PlanetCarrierSnapshot(Position, Yaw, Face)
{
    /// <summary>
    /// Draw and pick the hull in the same frame as the occupied stations.
    /// </summary>
    internal static ScoutState? Visible(WorldSnapshot snapshot, PlanetFace? view = null)
    {
        var face = view ?? snapshot.ViewFace;
        var state = snapshot.Extra<ScoutState>();
        if (state is null || face == state.Face) return state;
        if (!state.TryPose(face, out var position, out var yaw)) return null;

        return state with { Position = position, Yaw = yaw, Face = face };
    }
}

/// <summary>
/// One experimental single-player scout. Turns in place before advancing.
/// </summary>
internal sealed class Flight(IRagdollEnvironment? environment, CarrierId carrier, Dictionary<string, float[]> pivots, BowMount mount, PopulationData data)
    : IOrderTaker, ISnapshotSource, IStateHashed, IContainerSource, IModSaveData, IWorldReady
{
    #region Storage

    /// <summary>
    /// A shared grid for all four bags, owned by this simulation.
    /// </summary>
    readonly Inventory _cargo = new(12, 10);

    /// <summary>
    /// Hash the full grid, including nested inventory, as the host does.
    /// </summary>
    delegate void GridHash(Inventory grid, ref StateHasher hash);

    /// <summary>
    /// Native inventory hashing is internal to Simulation.
    /// </summary>
    static readonly GridHash HashInventory = HarmonyLib.AccessTools.Method(typeof(Inventory), "Hash").CreateDelegate<GridHash>();

    /// <summary>
    /// A transient fixture carries the live inventory at the scout's current position.
    /// </summary>
    public Fixture? Container(World world, string site)
    {
        if (site != Cargo.Key || _stage == Stage.Waiting) return null;

        return new Fixture
        {
            Id = site,
            Building = site,
            RecordId = Cargo.Name,
            Kind = FixtureKind.Container,
            Owner = data.PlayerFactionOf(world),
            Position = _at,
            ContainerFace = Sites.Face,
            Contents = _cargo
        };
    }

    /// <summary>
    /// Crew reach the bags from their stations. Ground access uses the trading radius at the parked craft or wreck.
    /// </summary>
    public bool Reaches(World world, int slot, string site)
    {
        if (site != Cargo.Key) return false;
        if (_crew.Contains(world.Characters.IdOf(slot))) return true;
        if (_stage is not (Stage.Parked or Stage.Wrecked)) return false;

        if (world.Characters.Next[slot].Surface.Face != Sites.Face) return false;

        var delta = world.Characters.Next[slot].Position - _at;
        return Math.Abs(delta.Y) <= 20 && delta.LengthSquared() <= ContainerAccess.TradingRange * ContainerAccess.TradingRange;
    }

    /// <summary>
    /// A container window can remain open during takeoff. Check the actor again on each transfer.
    /// </summary>
    public string? Refuses(World world, in ContainerSectionAsk ask)
    {
        if (ask.Site != Cargo.Key || ask.Refusal is not null) return ask.Refusal;
        if (world.Characters.TryResolveNext(ask.Actor, out int slot) && Reaches(world, slot, ask.Site)) return null;

        return "Out of trading range.";
    }

    /// <summary>
    /// Version one stores the motion controller with the hold. Collision probes are rebuilt against the loaded world.
    /// </summary>
    sealed record Checkpoint(int Version, string Cargo, Stage Phase, PlanetFace Face, Vector3 At, float Yaw, Vector3 Goal,
        PlanetFace LaunchFace, Vector3 Launch, SurfacePosition? Destination, float Hp, float Glide, bool Mounted,
        LastingId Pilot, LastingId Gunner, float Open, float Spin, float Revs, float VerticalSpeed, float AboveSeconds, float Reverse);

    /// <summary>
    /// Vector3 exposes fields. Omit computed properties such as SurfacePosition.Zone.
    /// </summary>
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, IgnoreReadOnlyProperties = true };

    /// <summary>
    /// Bind the occupants only after the loader has restored lasting ids.
    /// </summary>
    Checkpoint? _pending;

    /// <summary>
    /// Capture the active flight without allocating ids during save capture.
    /// </summary>
    public void Write(Stream stream)
    {
        var saved = new Checkpoint(1, ContainerSave.Write(_cargo) ?? "[]", _stage, Sites.Face, _at, _yaw, _goal,
            _launchFace, _launch, _destination, _hull.Hp, _glide, mount.Mounted, _crew.PilotKey, _crew.GunnerKey,
            _open, _spin, _revsPerSecond, _verticalSpeed, _aboveSeconds, _reverse);
        JsonSerializer.Serialize(stream, saved, Json);
    }

    /// <summary>
    /// Original cargo-only saves contain a bare inventory array and still spawn normally.
    /// </summary>
    public void Read(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        string text = reader.ReadToEnd();
        if (!text.TrimStart().StartsWith("[", StringComparison.Ordinal))
        {
            var saved = JsonSerializer.Deserialize<Checkpoint>(text, Json);
            if (saved is not { Version: 1 } || !Enum.IsDefined(saved.Phase) || !Enum.IsDefined(saved.LaunchFace)
                || saved.Hp is < 0 or > 300 || saved.Cargo is null) throw new InvalidDataException("Invalid scout save.");

            _ = new SurfacePosition(saved.Face, saved.At.X, saved.At.Z, saved.At.Y).Zone;
            _ = saved.Destination?.Zone;
            text = saved.Cargo;
            _pending = saved;
        }

        ContainerSave.Read(text, _cargo, data.Items, data.FactionIndex);
    }

    /// <summary>
    /// Resume the saved leg with fresh clearance checks. An unoccupied helm cannot continue a powered leg.
    /// </summary>
    public void Ready(World world, bool fromSave)
    {
        if (_pending is not { } saved) return;
        _pending = null;
        if (saved.Phase == Stage.Waiting) return;

        Sites.Face = saved.Face;
        (_stage, _at, _yaw, _goal) = (saved.Phase, saved.At, saved.Yaw, saved.Goal);
        (_launchFace, _launch, _destination) = (saved.LaunchFace, saved.Launch, saved.Destination);
        (_glide, _open, _spin, _revsPerSecond) = (saved.Glide, saved.Open, saved.Spin, saved.Revs);
        (_verticalSpeed, _aboveSeconds, _reverse) = (saved.VerticalSpeed, saved.AboveSeconds, saved.Reverse);
        _hull.Damage(_hull.Hp - saved.Hp);
        _crew.Restore(world, saved.Pilot, saved.Gunner);
        mount.Equip(world, saved.Mounted);
        _result = "Restored";
        _crew.Carry(world, _at, _yaw);
        _hull.Sync(world, _at, _yaw, Sites.Face);
    }

    #endregion

    #region Flight controls

    /// <summary>
    /// Order and flight phases.
    /// </summary>
    enum Stage { Waiting, Parked, Closing, Rising, Flying, Descending, Falling, Wrecked }

    /// <summary>
    /// Collision scratch shared by all movement and touchdown decisions.
    /// </summary>
    ScoutPlacement Sites => _crew.Sites;

    /// <summary>
    /// Crew and shared hold.
    /// </summary>
    readonly Crew _crew = new(carrier, pivots, environment);

    /// <summary>
    /// Damage from the projectile phase or console.
    /// </summary>
    readonly Hull _hull = new();

    /// <summary>
    /// Launch site retained for emergency recovery.
    /// </summary>
    Vector3 _launch;

    /// <summary>
    /// Never recover passengers at a launch site in another chart.
    /// </summary>
    PlanetFace _launchFace;

    /// <summary>
    /// Planetary leg. The vertical phases continue to use the local goal.
    /// </summary>
    SurfacePosition? _destination;

    /// <summary>
    /// Reuse a short stretch of the lookahead between samples.
    /// </summary>
    float _clearance, _probeRemaining;

    /// <summary>
    /// Signed cruise lift rate and the time spent continuously above the planned altitude.
    /// </summary>
    float _verticalSpeed, _aboveSeconds;

    /// <summary>
    /// Remaining pilot control after critical damage, in simulation seconds.
    /// </summary>
    float _glide = 10;

    /// <summary>
    /// Propeller angle in radians, frozen while parked.
    /// </summary>
    float _spin;

    /// <summary>
    /// Remaining rotation rate in revolutions per second.
    /// </summary>
    float _revsPerSecond;

    /// <summary>
    /// Lift below this threshold cannot sustain flight.
    /// </summary>
    bool Critical => _hull.Hp <= 90;

    /// <summary>
    /// Current phase.
    /// </summary>
    Stage _stage;

    /// <summary>
    /// Current skid origin.
    /// </summary>
    Vector3 _at;

    /// <summary>
    /// Heading in radians.
    /// </summary>
    float _yaw;

    /// <summary>
    /// Gate opening fraction.
    /// </summary>
    float _open;

    /// <summary>
    /// Destination of a horizontal leg or vertical manoeuvre.
    /// </summary>
    Vector3 _goal;

    /// <summary>
    /// Distance left to back clear of an obstruction before retrying the turn.
    /// </summary>
    float _reverse;

    /// <summary>
    /// Maximum turn rate in radians per game second.
    /// </summary>
    const float TurnRate = MathF.PI / 4;

    /// <summary>
    /// Most recent console action or automatic stop.
    /// </summary>
    string _result = "Ready";

    /// <summary>
    /// Check the ground beneath the craft and the full descent, including other characters.
    /// </summary>
    bool CanLand(World world, out Vector3 pad)
    {
        if (!Sites.Landing(world, _at, _yaw, out pad) || pad.Y > _at.Y) return false;

        var table = world.Characters;
        var inverse = Matrix4x4.CreateRotationY(-_yaw);
        for (int i = 0; i < table.HighWater; i++)
        {
            ref var person = ref table.Next[i];
            if (!person.Alive || person.Surface.Face != Sites.Face || _crew.Contains(new CharacterId(i, person.Generation))) continue;

            var local = Vector3.TransformNormal(person.Position - pad, inverse);
            if (local.Y < -20 || person.Position.Y > _at.Y + 37) continue;
            if (Math.Abs(local.X) < 56 && Math.Abs(local.Z) < 19) return false;
        }

        return true;
    }

    /// <summary>
    /// Take the pilot's destination and leave all other selected walkers in the original order.
    /// </summary>
    public IReadOnlyList<SimCommand> Take(World world, IReadOnlyList<SimCommand> commands)
    {
        if (commands.Count == 0) return commands;

        var rest = new List<SimCommand>();
        foreach (var command in commands)
        {
            if (command is ScoutOrder order)
            {
                _result = ApplyOrder(world, order);
                continue;
            }

            if (command is not MoveOrder move)
            {
                rest.Add(command);
                continue;
            }

            var ordered = world.Ordered(move, move.Characters);
            if (!ordered.Any(_crew.Contains))
            {
                rest.Add(move);
                continue;
            }

            if (_stage == Stage.Flying && ordered.Contains(_crew.Pilot) && _crew.CanFly(world))
            {
                _reverse = 0;
                if (world.Planet is null) _goal = move.Target with { Y = _at.Y };
                else Course(PlanetSurface.Resolve(move.TargetFace ?? Sites.Face, move.Target.X, move.Target.Z));
                _result = "Course set";
            }

            var others = ordered.Where(id => !_crew.Contains(id)).ToArray();
            if (others.Length > 0) rest.Add(move with { Characters = others });
        }

        return rest;
    }

    /// <summary>
    /// Only a parked craft can exchange passengers or equipment.
    /// </summary>
    string ApplyOrder(World world, ScoutOrder order)
    {
        if (_stage is Stage.Waiting or Stage.Wrecked) return "Scout unavailable";
        if (order.Action == "damage")
        {
            _hull.Damage(order.Damage);
            return "Hull damaged";
        }

        if (order.Destination is { } target)
        {
            if (world.Planet is null) return "Requires planetary mode";
            if (_stage != Stage.Flying || !_crew.CanFly(world) || !order.Crew.Contains(_crew.Pilot)) return "Select the airborne pilot";

            Course(target);
            return "Course set";
        }

        if (order.Action == "stop" && _stage == Stage.Flying)
        {
            _destination = null;
            _goal = _at;
            return "Hovering";
        }

        if (order.Action == "land" && _stage == Stage.Flying)
        {
            if (!CanLand(world, out var pad)) return "Landing area blocked";

            _destination = null;
            _goal = pad;
            _stage = Stage.Descending;
            return "Descending";
        }

        if (_stage != Stage.Parked) return "Unavailable in this phase";

        switch (order.Action)
        {
            case "board":
                return _crew.Board(world, order, _at, _yaw);
            case "leave":
                var result = _crew.Leave(world, _at, _yaw);
                if (_crew.Gunner.IsNone) mount.Release(world.Characters);
                return result;
            case "mount":
            case "remove":
                return mount.Equip(world, order.Action == "mount");
            case "repair":
                if (!_crew.Near(world, _at, _yaw) && _crew.Pilot.IsNone) return "Approach the hatch first";

                _hull.Repair();
                _glide = 10;
                return "Hull repaired";
            case "up":
                if (Critical) return "Repair before launching";
                if (!_crew.CanFly(world)) return "Board a pilot first";

                _launchFace = Sites.Face;
                _launch = _at;
                _goal = _at + Vector3.UnitY * 140;
                _stage = Stage.Closing;
                return "Launching";
            default:
                return "Already parked";
        }
    }

    /// <summary>
    /// Move the craft and held characters together after character movement.
    /// </summary>
    public void SlowWorld(World world)
    {
        if (_stage == Stage.Waiting)
        {
            if (world.Tick % 30 != 0 || !Spawn(world)) return;
            _stage = Stage.Parked;
            _launch = _at;
            _goal = _at;
        }

        bool near = _stage == Stage.Parked && _crew.Near(world, _at, _yaw);
        _open = Math.Clamp(_open + (near ? world.TickSeconds : -world.TickSeconds), 0, 1);
        Fly(world);
        Spin(world.TickSeconds);
        _hull.Sync(world, _at, _yaw, Sites.Face);
        if (_stage == Stage.Wrecked)
        {
            if ((!_crew.Pilot.IsNone || !_crew.Gunner.IsNone) && world.Tick % 30 == 0) Recover(world);
            return;
        }

        _crew.Carry(world, _at, _yaw);
        mount.Sync(world, _crew.Gunner, _at, _yaw);
    }

    /// <summary>
    /// Slow the shaft on loss of power without snapping the blades back to the initial angle.
    /// </summary>
    void Spin(float dt)
    {
        bool running = _stage is Stage.Closing or Stage.Rising or Stage.Flying or Stage.Descending;
        float target = running ? (Critical ? 1 : 3) : 0;
        _revsPerSecond += Math.Clamp(target - _revsPerSecond, -4 * dt, 4 * dt);
        _spin = Interp.WrapAngle(_spin + _revsPerSecond * MathF.Tau * dt);
    }

    /// <summary>
    /// Abort a damaged launch. A critical craft can steer briefly while losing altitude.
    /// </summary>
    void Fly(World world)
    {
        if (_stage == Stage.Wrecked) return;
        if (_stage is Stage.Closing or Stage.Parked)
        {
            if (_hull.Hp == 0) Crash(world, 0);
            else if (Critical) _stage = Stage.Parked;
            else if (_stage == Stage.Closing && _open == 0) _stage = Stage.Rising;
            return;
        }

        if (Critical && _stage == Stage.Rising)
        {
            _stage = Stage.Flying;
            _goal = _at;
        }

        if (Critical) _glide = Math.Max(0, _glide - world.TickSeconds);
        if (_hull.Hp == 0 || _glide <= 0) _stage = Stage.Falling;
        if (_stage == Stage.Falling)
        {
            Sink(world, 55);
            return;
        }

        Advance(world);
        if (_stage == Stage.Flying && _hull.Hp <= 150) Sink(world, Critical ? 7 : 2);
    }

    /// <summary>
    /// Stop at a validated pad or the first blocked sweep. Pending tiles suspend descent.
    /// </summary>
    void Sink(World world, float speed)
    {
        var next = _at - Vector3.UnitY * (world.TickSeconds * speed);
        bool landing = CanLand(world, out var pad) && next.Y <= pad.Y;
        if (landing) next = pad;

        if (!Sites.Clear(world, _at, next, _yaw))
        {
            if (Sites.Unloaded) _result = "Waiting for collision";
            else Crash(world, 85);
            return;
        }

        _at = next;
        _goal.Y = _at.Y;
        if (!landing)
        {
            if (_stage == Stage.Falling) _result = "Forced descent";
            else if (_result is "Hovering" or "Cruising" or "Hull damaged") _result = "Losing lift";
            return;
        }

        if (_hull.Hp == 0)
        {
            Crash(world, 65);
            return;
        }

        if (_stage == Stage.Falling) HurtCrew(world, 25);
        _stage = Stage.Parked;
        _destination = null;
        _goal = _at;
        _result = "Emergency landing";
    }

    /// <summary>
    /// Impact damage applies exactly once, independently of recovery retries.
    /// </summary>
    void HurtCrew(World world, float force)
    {
        Impact.Injure(world, data, _crew.Pilot, force);
        Impact.Injure(world, data, _crew.Gunner, force);
    }

    /// <summary>
    /// Disable the weapon and release passengers after loss of the airframe.
    /// </summary>
    void Crash(World world, float force)
    {
        _stage = Stage.Wrecked;
        _hull.Damage(300);
        _goal = _at;
        mount.Equip(world, false);
        if (force > 0) HurtCrew(world, force);
        Recover(world);
    }

    /// <summary>
    /// Retry if streamed geometry prevented both exits.
    /// </summary>
    void Recover(World world)
    {
        var launch = Sites.Face == _launchFace ? _launch : _at;
        _result = Impact.Recover(world, _crew, _at, launch, _yaw) ? "Wrecked" : "Awaiting crew recovery";
    }

    /// <summary>
    /// Search near the first player once the world has populated.
    /// </summary>
    bool Spawn(World world)
    {
        var table = world.Characters;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (!table.Next[i].Alive || table.Cold(i)?.IsPlayer != true) continue;

            Sites.Face = table.Next[i].Surface.Face;
            return Sites.Find(world, table.Next[i].Position, out _at, out _yaw);
        }

        return false;
    }

    /// <summary>
    /// Select the shortest turn, checking the swept corners before changing orientation.
    /// </summary>
    bool Turn(World world, Vector3 delta)
    {
        if (_reverse > 0 && BackAway(world, delta)) return true;

        float desired = MathF.Atan2(delta.X, delta.Z) - BowMount.Forward;
        float error = Interp.WrapAngle(desired - _yaw);

        // Allow small course changes from rounding translated world coordinates.
        if (Math.Abs(error) < .003f) return false;

        float limit = TurnRate * world.TickSeconds * (Critical ? .6f : 1);
        float turn = Math.Clamp(error, -limit, limit);
        if (!Sites.Clear(world, _at, _at, _yaw, turn))
        {
            if (Sites.Unloaded)
            {
                _result = "Waiting for collision";
                return true;
            }

            _reverse = 30;
            if (BackAway(world, delta)) return true;

            _goal = _at;
            _destination = null;
            _result = "Turn blocked";
            return true;
        }

        _yaw = Interp.WrapAngle(_yaw + turn);
        _result = "Turning";
        return true;
    }

    /// <summary>
    /// With no room to swing the bow, a destination aft lets the pilot reverse until the turn clears.
    /// </summary>
    bool BackAway(World world, Vector3 delta)
    {
        var stern = Vector3.TransformNormal(Vector3.UnitX, Matrix4x4.CreateRotationY(_yaw));
        float distance = Vector3.Dot(delta, stern);
        if (distance <= .01f)
        {
            _reverse = 0;
            return false;
        }

        float step = Math.Min(_reverse, Math.Min(distance, 24 * world.TickSeconds));
        var next = _at + stern * step;
        if (!Sites.Clear(world, _at, next, _yaw)) return false;

        _reverse -= step;
        _at = _destination is null && delta.Length() <= step + .003f ? _goal : next;
        _result = _at == _goal ? "Hovering" : "Reversing";
        return true;
    }

    /// <summary>
    /// Horizontal speed follows remaining hull health.
    /// </summary>
    float Cruise => 32 + 33 * (_hull.Hp / 300);

    /// <summary>
    /// Invalidate the old lookahead whenever the pilot changes course.
    /// </summary>
    void Course(SurfacePosition target)
    {
        if (_destination is null) _verticalSpeed = 0;
        _aboveSeconds = 0;
        _destination = target;
        _reverse = 0;
        _probeRemaining = 0;
    }

    /// <summary>
    /// Follow a great circle. Never interpolate the local coordinates of different charts.
    /// </summary>
    void Navigate(World world, SurfacePosition target)
    {
        var start = new SurfacePosition(Sites.Face, _at.X, _at.Z, _at.Y);
        double distance = PlanetSurface.Distance(start, target);
        if (distance < .03)
        {
            _destination = null;
            _goal = _at;
            _result = "Hovering";
            return;
        }

        var course = SurfaceMotion.Towards(start, target);
        float heading = (float)course.Yaw;
        var direction = new Vector3(MathF.Sin(heading), 0, MathF.Cos(heading));
        if (Turn(world, direction * (float)distance)) return;

        float altitude = Altitude(world, course, (float)distance);

        // Give lift time to catch up to a cliff beyond the normal climb gradient without snapping to a higher vertical speed.
        float deficit = _hull.Hp > 150 ? _clearance - _at.Y : 0;
        float speed = Cruise * (80 / Math.Max(80, deficit));
        float step = Math.Min((float)distance, speed * world.TickSeconds);
        var motion = course.Advance(step);
        var point = motion.Position;
        var next = new Vector3((float)point.X, altitude, (float)point.Z);
        float yaw = Interp.WrapAngle((float)motion.Yaw - BowMount.Forward);
        if (!Sweep(world, point.Face, next, yaw))
        {
            if (Sites.Unloaded) _result = "Waiting for collision";
            else ClimbOrStop(world);
            return;
        }

        _probeRemaining -= step;
        _at = _goal = next;
        _yaw = yaw;
        _result = "Cruising";
    }

    /// <summary>
    /// Ease toward the planned climb rate. Wait out short dips and take longer to settle over sustained lower ground.
    /// </summary>
    float Altitude(World world, SurfaceMotion course, float distance)
    {
        if (_hull.Hp <= 150) return _at.Y;

        if (_probeRemaining <= 0)
        {
            _clearance = Sites.CruiseHeight(world, course, distance);
            _probeRemaining = 18;
        }

        float dt = world.TickSeconds;
        float error = _clearance - _at.Y;
        _aboveSeconds = error < 0 ? Math.Min(3, _aboveSeconds + dt) : 0;

        float desired = error >= 0 ? Math.Min(16, error * 0.22f) : 0;
        if (_aboveSeconds >= 3) desired = Math.Max(-6, error * 0.08f);

        // A first-order lag on velocity avoids a step in lift at each new terrain sample.
        _verticalSpeed += (desired - _verticalSpeed) * (dt / (1 + dt));
        return _at.Y + _verticalSpeed * dt;
    }

    /// <summary>
    /// The step is shorter than either hull half-width. Overlapping endpoint volumes cover both sides of a seam.
    /// </summary>
    bool Sweep(World world, PlanetFace face, Vector3 next, float yaw)
    {
        var before = Sites.Face;
        if (before == face) return Sites.Clear(world, _at, next, _yaw, Interp.WrapAngle(yaw - _yaw));
        if (!Sites.Clear(world, _at, _at, _yaw)) return false;

        Sites.Face = face;
        if (Sites.Clear(world, next, next, yaw))
        {
            _probeRemaining = 0;
            return true;
        }

        Sites.Face = before;
        return false;
    }

    /// <summary>
    /// A cliff or a building can outrun the preview. Ascend vertically while keeping the course if the overhead sweep permits.
    /// </summary>
    void ClimbOrStop(World world)
    {
        var up = _at + Vector3.UnitY * (35 * world.TickSeconds);
        if (_hull.Hp > 150 && Sites.Clear(world, _at, up, _yaw))
        {
            _at = up;
            _clearance = Math.Max(_clearance, up.Y + 8);
            _probeRemaining = 12;
            _result = "Climbing";
            return;
        }

        if (Sites.Unloaded)
        {
            _result = "Waiting for collision";
            return;
        }

        _destination = null;
        _goal = _at;
        _result = "Blocked";
    }

    /// <summary>
    /// Recheck each descent and prevent the craft advancing into unloaded geometry.
    /// </summary>
    void Advance(World world)
    {
        if (_stage == Stage.Flying && !_crew.CanFly(world))
        {
            _destination = null;
            _goal = _at;
        }

        if (_stage == Stage.Flying && _destination is { } target)
        {
            Navigate(world, target);
            return;
        }

        if (_stage == Stage.Flying && Vector3.DistanceSquared(_at, _goal) < .0001f) return;

        var delta = _goal - _at;
        if (_stage == Stage.Flying && Turn(world, delta)) return;
        if (_stage == Stage.Flying) _result = "Cruising";

        float step = world.TickSeconds * (_stage == Stage.Flying ? Cruise : 35);
        var next = delta.Length() <= step ? _goal : _at + Vector3.Normalize(delta) * step;
        if (!Sites.Clear(world, _at, next, _yaw)
            || (_stage == Stage.Descending && (!CanLand(world, out var pad) || pad != _goal)))
        {
            if (_stage == Stage.Rising && _goal.Y - _at.Y >= 140) _stage = Stage.Parked;
            else _stage = Stage.Flying;
            _goal = _at;
            _result = "Blocked";
            return;
        }

        _at = next;
        if (_at != _goal) return;

        _stage = _stage == Stage.Descending ? Stage.Parked : Stage.Flying;
        _result = _stage == Stage.Parked ? "Landed" : "Hovering";
    }

    /// <summary>
    /// Publish only after the first safe placement.
    /// </summary>
    public object? Publish(World world) => _stage == Stage.Waiting ? null :
        new ScoutState(_at, _yaw, _open, _spin, _hull.Hp, Critical && _stage is (Stage.Flying or Stage.Descending) ? _glide : 0,
            _crew.Pilot, _crew.Gunner, _stage.ToString(), mount.Building, _result, _cargo.Items.Count, Sites.Face)
        {
            Carrier = carrier,
            Stations = _crew.Stations
        };

    /// <summary>
    /// Include the controls and crew that determine future motion.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        hasher.Add((int)_stage);
        hasher.Add(_at);
        hasher.Add(_yaw);
        hasher.Add(_open);
        hasher.Add(_goal);
        hasher.Add(_launch);
        hasher.Add((int)_launchFace);
        hasher.Add((int)Sites.Face);
        hasher.Add(_destination is not null);
        if (_destination is { } point)
        {
            hasher.Add((int)point.Face);
            hasher.Add(point.X);
            hasher.Add(point.Z);
        }

        hasher.Add(_clearance);
        hasher.Add(_probeRemaining);
        hasher.Add(_verticalSpeed);
        hasher.Add(_aboveSeconds);
        hasher.Add(_reverse);
        hasher.Add(_hull.Hp);
        hasher.Add(_glide);
        hasher.Add(_spin);
        hasher.Add(_revsPerSecond);
        hasher.Add(mount.Mounted);
        hasher.Add(_crew.Pilot);
        hasher.Add(_crew.Gunner);
        HashInventory(_cargo, ref hasher);
    }

    #endregion
}
