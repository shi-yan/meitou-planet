using Meitou.Data.World;
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;
using Meitou.Modding;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Combat;
using System.Linq;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Session;

namespace Zeppelin;

/// <summary>
/// One scout per single-player world.
/// </summary>
public sealed class ScoutMod : IMod
{
    /// <summary>
    /// Bind the preview to this mod's moving mesh registration.
    /// </summary>
    public void Initialize(ModContext context)
    {
        var json = File.ReadAllText(Path.Combine(context.Folder, "pivots.json"));
        var pivots = JsonSerializer.Deserialize<Dictionary<string, float[]>>(json)!;
        var turret = context.Data.OfType(FcsRecordType.Building)
            .Where(b => b.BaseName.Contains("Mounted Crossbow", StringComparison.OrdinalIgnoreCase))
            .Select(b => TurretGun.From(context.Data, b))
            .FirstOrDefault(g => g is { IsConsumer: false });
        context.Log("Bow mount available turret " + (turret?.BuildingId ?? "none"));
        var carrier = context.Carrier(1);
        Hull.Install(context.Harmony, carrier);
        var socket = new Vector3(pivots["BowMount"]);
        context.AddSystem("scout", ctx =>
        {
            var mount = new BowMount(ctx.Find<CombatSystem>(), turret, socket);
            return new Flight(ctx.Options.RagdollEnvironment, carrier, pivots, mount, context.Population);
        }, SystemAnchor.End);
        var cargo = new Cargo(context, pivots);
        context.AddWorldObjects(cargo.Pick);
        context.AddFrame(new ScoutView(context, pivots).Draw);
        context.AddConsoleCommand("zeppelin", "zeppelin [board|up|fly home/mars X Z|land|leave|stop|mount|remove|damage N|repair|cargo]", "Scout controls", Control);
    }

    /// <summary>
    /// Inspect native gunner and projectile state without reading live simulation data on the host thread.
    /// </summary>
    static string GunStatus(WorldSnapshot snapshot, ScoutState state)
    {
        if (state.Weapon is null) return "";
        var gunner = snapshot.Characters.FirstOrDefault(c => c.Id == state.Gunner);
        if (gunner?.Turret is not { Key: BowMount.Key } turret) return " Unmanned";

        int bolts = snapshot.Projectiles.Count(p => p.Shooter == state.Gunner && !p.Stuck);
        string load = gunner.RangedLine switch
        {
            { Reloading: true } line => $"Reloading {1 - line.ReloadLeft:P0}",
            { } line => $"Loaded {line.Loaded}/{line.Shots}",
            _ => "Manned"
        };

        return $" {load}, last aim {turret.Aim?.ToString() ?? "none"}, bolts in flight {bolts}";
    }

    /// <summary>
    /// Read status from the published tick and enqueue changes for the serial inputs phase.
    /// </summary>
    static string Control(ConsoleCommandContext command)
    {
        var state = command.Snapshot.Extra<ScoutState>();
        if (state is null) return "Waiting for a clear spawn site.";

        if (command.Arguments.Count == 0) return state + GunStatus(command.Snapshot, state);
        string action = command.Arguments[0].ToLowerInvariant();
        if (action == "fly")
        {
            const string usage = "zeppelin fly home|mars X Z";
            if (command.Arguments.Count != 4 || command.Arguments[1] is not ("home" or "mars")) return usage;
            if (!int.TryParse(command.Arguments[2], out int x) || !int.TryParse(command.Arguments[3], out int z)
                || Math.Max(Math.Abs((long)x), Math.Abs((long)z)) > WorldLayout.HalfWorldSize) return usage;

            var face = command.Arguments[1] == "home" ? PlanetFace.PositiveY : PlanetFace.PositiveX;
            command.Enqueue(new ScoutOrder(action, command.Selected, 0, new(face, x, z)) { Tick = command.Tick });
            return "Queued " + face;
        }

        if (action == "cargo")
        {
            command.Enqueue(new Meitou.Simulation.Items.OpenContainerOrder(command.Selected, Cargo.Key) { Tick = command.Tick });
            return Cargo.Name;
        }

        int damage = 0;
        if (action == "damage")
        {
            if (command.Arguments.Count != 2 || !int.TryParse(command.Arguments[1], out damage) || damage is < 1 or > 300)
                return "zeppelin damage 1..300";
        }
        else if (action is not ("board" or "up" or "land" or "leave" or "stop" or "mount" or "remove" or "repair"))
            return "zeppelin [board|up|fly home/mars X Z|land|leave|stop|mount|remove|damage N|repair|cargo]";

        command.Enqueue(new ScoutOrder(action, command.Selected, damage) { Tick = command.Tick });
        return "Queued " + action;
    }
}

/// <summary>
/// The displayed scout and its two moving parts.
/// </summary>
internal sealed class ScoutView
{
    /// <summary>
    /// Render and terrain access for this mod.
    /// </summary>
    readonly ModContext _context;

    /// <summary>
    /// Offsets in game units, relative to the skids.
    /// </summary>
    readonly Vector3[] _offsets;

    /// <summary>
    /// Local building pose on the forward deck.
    /// </summary>
    readonly Matrix4x4 _socket;

    /// <summary>
    /// Suppress repeated warnings for the same hull and countdown.
    /// </summary>
    (int Hp, int Seconds, string Phase) _notice = (300, 0, "Parked");

    /// <summary>
    /// Stable mesh order for the renderer.
    /// </summary>
    readonly ModMesh[] _parts;

    /// <summary>
    /// Read the same pivots Blender exported with the rigid meshes.
    /// </summary>
    internal ScoutView(ModContext context, Dictionary<string, float[]> pivots)
    {
        _context = context;
        _socket = BowMount.Local(new Vector3(pivots["BowMount"]));
        string[] names = ["Envelope", "Gondola", "Hatch", "Propeller"];
        _offsets = new Vector3[names.Length];
        _parts = new ModMesh[names.Length];

        for (int i = 0; i < names.Length; i++)
        {
            _offsets[i] = new Vector3(pivots[names[i]]);
            _parts[i] = new ModMesh("Scout_" + names[i] + ".mesh", Matrix4x4.Identity);
        }
    }

    /// <summary>
    /// Interpolate the same two snapshots the crew uses.
    /// </summary>
    internal void Draw(ModFrame frame)
    {
        if (frame.TitleOpen || ScoutState.Visible(frame.Snapshot) is not { } state) return;

        Warn(frame, state);
        var before = ScoutState.Visible(frame.PreviousSnapshot, state.Face) ?? state;
        float alpha = frame.Alpha;
        var pose = Matrix4x4.CreateRotationY(Interp.LerpAngle(before.Yaw, state.Yaw, alpha));
        pose.Translation = Interp.Lerp(before.Position, state.Position, alpha);
        float open = float.Lerp(before.Open, state.Open, alpha);
        float spin = Interp.LerpAngle(before.Spin, state.Spin, alpha);

        for (int i = 0; i < _parts.Length; i++)
        {
            var transform = Joint(i, open, spin) * Matrix4x4.CreateTranslation(_offsets[i]) * pose;
            _parts[i] = _parts[i] with { Transform = transform };
        }

        _context.Meshes.Draw("scout", _parts);
        if (state.Weapon is { } record) _context.Meshes.DrawBuilding("bow", record, _socket * pose, BowMount.Key);
    }

    /// <summary>
    /// Give the pilot a countdown without requiring the console during a glide.
    /// </summary>
    void Warn(ModFrame frame, ScoutState state)
    {
        int hp = (int)MathF.Ceiling(state.Hp);
        int seconds = (int)MathF.Ceiling(state.GlideSeconds);
        var next = (hp, seconds, state.Phase);
        if (next == _notice) return;

        _notice = next;
        if (frame.PhotoModeActive || hp == 300) return;

        string suffix = seconds > 0 ? $"  ↓ {seconds} s   [zeppelin land]" : "  " + state.Phase;
        frame.Notify($"Zeppelin  {hp}/300 HP" + suffix, hp <= 150);
    }

    /// <summary>
    /// Swing outwards about the forward hinge. The propeller shaft runs along X.
    /// </summary>
    Matrix4x4 Joint(int index, float open, float spin)
    {
        if (index == _parts.Length - 1) return Matrix4x4.CreateRotationX(spin);
        if (index != _parts.Length - 2) return Matrix4x4.Identity;

        float eased = open * open * (3 - 2 * open);
        return Matrix4x4.CreateRotationY(-1.5f * eased);
    }
}
