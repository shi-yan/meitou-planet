using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Meitou.Data.Gameplay.Construction;
using Meitou.Game.Rendering.Objects;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Player;

namespace Rope;

/// <summary>
/// Available character interactions.
/// </summary>
internal enum RopeAction
{
    /// <summary>
    /// Twist Fabrics into a coil.
    /// </summary>
    Make,
    /// <summary>
    /// Secure a person.
    /// </summary>
    Tie,
    /// <summary>
    /// Work the knot loose.
    /// </summary>
    Untie
}

/// <summary>
/// A single player action with generation-checked character handles.
/// </summary>
internal sealed record RopeCommand(CharacterId Worker, CharacterId Target, RopeAction Action) : SimCommand;

/// <summary>
/// Immutable menu state and shared action conditions.
/// </summary>
internal readonly record struct RopeView(Vector3 Position, bool Awake, bool Bound, bool CanTie, bool Fabric, bool Space, bool Rope,
    HeldState Held, bool FloorBed)
{
    /// <summary>
    /// Only a free, conscious person can help another.
    /// </summary>
    internal bool Ready => Awake && !Bound;

    /// <summary>
    /// Use shackle reach in three dimensions to exclude adjacent floors.
    /// </summary>
    internal bool Near(RopeView other) => Vector3.DistanceSquared(Position, other.Position) <= LockSystem.ShackleReach * LockSystem.ShackleReach;
}

/// <summary>
/// Serial rope interactions. Only the binding persists. Attempt timers restart on load.
/// </summary>
internal sealed class RopeSystem(RopeMod mod, ItemFactory items, RngPurpose purpose) : ITickSystem, IStateHashed, IWorldReady
{
    /// <summary>
    /// Shared identity lets release distinguish this hold from another mod's.
    /// </summary>
    static readonly CharacterHold Hold = new(CarrierId.None);

    /// <summary>
    /// Freeze the neutral base layer. BoundPose replaces its skeleton without changing health or sleep.
    /// </summary>
    static readonly ModClip Lying = new("idle_stand_normal", long.MaxValue) { Rate = 0 };

    /// <summary>
    /// Centre each wrap on the distal forearm, with the coil axis along local X.
    /// </summary>
    static readonly BoneMesh[] Wraps = [Wrap("L"), Wrap("R")];

    /// <summary>
    /// Body bands follow the root in the prone pose. Rotate local X (forward) onto model Z.
    /// </summary>
    static readonly BoneMesh Bands = new("Rope.Body", "RopeBody.mesh" + DebrisPiece.TextureMark + "RopeHemp.png",
        "Bip01", Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2));

    /// <summary>
    /// Use wider turns for high-muscle body shapes, keeping the same attachment key.
    /// </summary>
    static readonly BoneMesh Broad = Bands with { Mesh = "RopeBroad.mesh" + DebrisPiece.TextureMark + "RopeHemp.png" };

    /// <summary>
    /// The thigh and ankle bands follow the folded legs in a cage.
    /// </summary>
    static readonly BoneMesh Kneeling = Bands with { Mesh = "KneelBody.mesh" + DebrisPiece.TextureMark + "RopeHemp.png" };

    /// <summary>
    /// Wider version of the kneeling wraps.
    /// </summary>
    static readonly BoneMesh BroadKneeling = Bands with { Mesh = "KneelBroad.mesh" + DebrisPiece.TextureMark + "RopeHemp.png" };

    /// <summary>
    /// Follow the bent spine and each leg separately during the shoulder carry.
    /// </summary>
    static readonly BoneMesh Chest = new("Rope.Chest", "CarryBody.mesh" + DebrisPiece.TextureMark + "RopeHemp.png",
        "Bip01 Spine2", new Vector3(-1.99f, 0, -.10f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2));

    /// <summary>
    /// Wider shoulder carry wraps.
    /// </summary>
    static readonly BoneMesh WideChest = Chest with { Mesh = "CarryBroad.mesh" + DebrisPiece.TextureMark + "RopeHemp.png" };

    /// <summary>
    /// Ankle turns move with each calf.
    /// </summary>
    static readonly BoneMesh[] Ankles = [Ankle("L"), Ankle("R")];

    /// <summary>
    /// One knot per worker. A helper and a captive can attempt the same knot independently.
    /// </summary>
    readonly Dictionary<CharacterId, (CharacterId Target, long Start)> _work = [];

    /// <summary>
    /// Read-only footprint for the craft menu.
    /// </summary>
    readonly ItemInstance _sample = items.Create(RopeMod.Item)!;

    /// <summary>
    /// The loose mesh renderer accepts an explicit diffuse texture after the mesh name.
    /// </summary>
    static BoneMesh Wrap(string side) => new("Rope." + side, "RopeWrap.mesh" + DebrisPiece.TextureMark + "RopeHemp.png",
        "Bip01 " + side + " Forearm", new Vector3(2.8f, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2));

    /// <summary>
    /// Place a coil just above the foot.
    /// </summary>
    static BoneMesh Ankle(string side) => Wrap(side) with { Key = "Rope.Leg" + side, Bone = "Bip01 " + side + " Calf",
        Offset = new Vector3(3.7f, 0, 0) };

    /// <summary>
    /// Earlier saves kept the restraint only as an effect. Restore that coil without replacing existing armour.
    /// </summary>
    public void Ready(World world, bool fromSave)
    {
        if (!fromSave) return;

        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Cold(slot) is not { Stats: { } stats, Inventory: { } bag } c || RopeMod.Tied.On(stats) is null || RopeMod.Bound(c)) continue;

            var coil = items.Create(RopeMod.Item)!;
            var source = new Inventory();
            source.Add(coil);
            RopeEquipment.Equip(source, c, coil);
            if (RopeMod.Bound(c)) continue;

            RopeMod.Tied.Remove(world, table.IdOf(slot));
            if (!bag.Add(coil)) world.GroundItems.Drop(coil, table.Previous[slot].Position, 0);
        }
    }

    /// <summary>
    /// Include restrained furniture occupants for pose selection and untying. A carrier controls the pose during transport.
    /// </summary>
    RopeView? View(World world, CharacterId id)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not
            { Animal: null, Stats: not null, Medical: { } body, CarriedBy.IsNone: true, Carrying.IsNone: true, Aboard: null } c)
            return null;
        if (c.ModHold is not null && c.ModHold != Hold) return null;

        bool bound = RopeMod.Bound(c);
        if (body.Dead || !bound && c.InSomething != HeldState.None) return null;

        bool awake = !body.Incapacitated;
        bool canTie = (body.Unconscious || c.IsPlayer) && RopeEquipment.Empty(c);
        var bag = c.IsPlayer && awake && !bound ? c.Inventory : null;
        bool fabric = Find(bag, CraftBench.Fabrics) is not null;

        return new(table.Next[slot].Position, awake, bound, canTie, fabric, fabric && bag!.HasRoomFor(_sample), Find(bag, RopeMod.Item) is not null,
            c.InSomething, c.OperateClip == "sleeponfloor");
    }

    /// <summary>
    /// Include backpack contents.
    /// </summary>
    static ItemInstance? Find(Inventory? bag, string record) => bag?.All().FirstOrDefault(i => i.Record == record);

    /// <summary>
    /// Recheck selection ownership and proximity at execution time.
    /// </summary>
    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
        {
            if (command is not RopeCommand cmd || !world.Ordered(cmd, [cmd.Worker]).Contains(cmd.Worker)) continue;
            if (View(world, cmd.Worker) is not { Awake: true } worker || View(world, cmd.Target) is not { } target || !worker.Near(target)) continue;

            bool self = cmd.Worker == cmd.Target;
            var actor = world.Characters.Cold(cmd.Worker.Slot)!;
            if (cmd.Action == RopeAction.Untie && target.Bound && (self || worker.Ready))
            {
                if (!self) PlayerOrders.Stop(world, cmd.Worker.Slot, actor);
                _work[cmd.Worker] = (cmd.Target, world.Tick);
                continue;
            }

            if (!worker.Ready || actor.Inventory is not { } bag) continue;

            if (cmd.Action == RopeAction.Make && self && worker.Space && Find(bag, CraftBench.Fabrics) is { } fabric)
            {
                if (bag.Add(items.Create(RopeMod.Item)!)) bag.RemoveOne(fabric);
            }
            else if (cmd.Action == RopeAction.Tie && !self && target.CanTie && Find(bag, RopeMod.Item) is { } rope)
            {
                RopeEquipment.Equip(bag, world.Characters.Cold(cmd.Target.Slot)!, rope);
            }
        }
    }

    /// <summary>
    /// Restore holds before movement and start NPC escape attempts on waking or being put down.
    /// </summary>
    public void Schedule(World world)
    {
        var table = world.Characters;
        var views = new Dictionary<CharacterId, RopeView>();
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (!table.Next[slot].Alive || table.Cold(slot) is not { } c) continue;

            var id = new CharacterId(slot, table.Next[slot].Generation);
            bool tied = RopeMod.Bound(c);
            bool marked = c.Stats is { EffectsOrNull.Count: > 0 } stats && RopeMod.Tied.On(stats) is not null;
            if (tied) RestoreBed(world, id, c);
            if (tied && !marked)
            {
                RopeMod.Tied.Apply(world, id, double.PositiveInfinity);
                PlayerOrders.Stop(world, slot, c);
            }
            if (!tied && marked) RopeMod.Tied.Remove(world, id);
            if (tied || marked || c.ModHold == Hold) Restrain(world, slot, c, tied);
            if (!tied && !c.IsPlayer && c.Medical is not { Unconscious: true }) continue;
            if (View(world, id) is not { } view) continue;

            views[id] = view;
            if (tied && view.Awake && !c.IsPlayer) _work.TryAdd(id, (id, world.Tick));
        }

        mod.Views = views;
        foreach (var worker in _work.Keys.ToArray()) Attempt(world, worker);
    }

    /// <summary>
    /// Quickload can replace a level bed after admitting its sleeper. Reclaim only that same free bed while its sleep task is still active.
    /// </summary>
    static void RestoreBed(World world, CharacterId id, CharacterCold c)
    {
        if (c.InSomething != HeldState.None || !c.CarriedBy.IsNone || c.Medical is { Dead: true }) return;
        if (world.Characters.Next[id.Slot].Task != (byte)CharacterTask.Sleep) return;
        if (c.Save is not { InSomething: HeldState.Bed, InWhat: { } key } || world.Fixtures.Find(key) is not { } bed) return;

        var at = world.Characters.Next[id.Slot].Position;
        var spot = FixtureRegistry.LieSpot(bed, at, world.GameHours, world.Fixtures.BorrowBedNodes);
        if (Vector3.DistanceSquared(at, spot.At) < 1) world.Fixtures.EnterBed(world, id, bed);
    }

    /// <summary>
    /// Only update attachments on transitions.
    /// </summary>
    static void Show(CharacterCold c, BoneMesh mesh, bool visible)
    {
        var meshes = c.BoneMeshes;
        for (int i = 0; i < meshes.Count; i++)
        {
            if (meshes[i].Key != mesh.Key) continue;
            if (!visible) c.RemoveBoneMesh(mesh.Key);
            else if (meshes[i] != mesh) c.SetBoneMesh(mesh);
            return;
        }

        if (visible) c.SetBoneMesh(mesh);
    }

    /// <summary>
    /// Native holds temporarily take precedence. Never clear a different mod's hold or clip.
    /// </summary>
    static void Restrain(World world, int slot, CharacterCold c, bool tied)
    {
        bool carried = tied && !c.CarriedBy.IsNone;
        bool broad = c.ShapedBuild is { ShapeMuscle: > .5f };
        foreach (var wrap in Wraps) Show(c, wrap, tied);
        foreach (var ankle in Ankles) Show(c, ankle, carried);
        Show(c, broad ? WideChest : Chest, carried);

        bool posed = tied && !carried && c.Aboard is null && c.Medical is not { Dead: true } && (c.ModHold is null || c.ModHold == Hold);
        var bands = broad ? Broad : Bands;
        if (c.InSomething == HeldState.Imprisoned) bands = broad ? BroadKneeling : Kneeling;
        Show(c, bands, posed);

        if (!posed || c.InSomething != HeldState.None)
        {
            if (posed && c.InSomething == HeldState.Bed && world.Characters.Next[slot].Task != (byte)CharacterTask.Sleep)
                TaskStart.Step(world.Characters, slot, CharacterTask.Sleep);

            if (c.ModHold == Hold) c.ModHold = null;
            if (c.ModClip is { } clip && clip with { Drawn = null } == Lying) c.ModClip = null;
            return;
        }

        HoldOnGround(world, slot, c);
    }

    /// <summary>
    /// Only the ground needs a movement hold and a slope-aligned visual root.
    /// </summary>
    static void HoldOnGround(World world, int slot, CharacterCold c)
    {
        if (c.Running is not null || c.OrderQueue.Count > 0) PlayerOrders.Stop(world, slot, c);
        c.ModHold ??= Hold;

        ref var state = ref world.Characters.Next[slot];
        c.ModClip = Lying with { Drawn = BoundPose.OnGround(world, state.Position, state.Yaw) };

        // A wake or recovery normally queues a full-body get-up over the mod clip.
        if (c.Animation is { } pose)
        {
            pose.WasDown = false;
            pose.WasCrawling = false;
            pose.Action = -1;
        }
    }

    /// <summary>
    /// Repeat failed rolls while the worker stays awake and in reach.
    /// </summary>
    void Attempt(World world, CharacterId worker)
    {
        var (target, start) = _work[worker];
        bool self = target == worker;
        var table = world.Characters;
        var actor = table.TryResolveNext(worker, out int slot) ? table.Cold(slot) : null;
        if (actor?.ModTaskBar is { Text: "Untying rope" }) actor.ModTaskBar = null;

        if (actor is null || View(world, worker) is not { Awake: true } from || View(world, target) is not { Bound: true } to
            || !from.Near(to) || !self && (!from.Ready || actor.InCombat || actor.Running is not null))
        {
            _work.Remove(worker);
            return;
        }

        float progress = (world.Tick - start) * world.TickSeconds / (self ? 10 : 5);
        if (progress < 1)
        {
            actor.ModTaskBar = new TaskBar("Untying rope", progress);
            return;
        }

        var roll = Rng.Hash(world.Seed, Rng.Key(worker), purpose, (ulong)world.Tick);
        if (Rng.Float(roll) >= Lockpicking.Chance(self ? 50 : 20, Lockpicking.Skill(actor)))
        {
            _work[worker] = (target, world.Tick);
            return;
        }

        _work.Remove(worker);
        var wearer = table.Cold(target.Slot)!;
        if (RopeEquipment.On(wearer) is not { } rope || !wearer.Inventory!.Remove(rope)) return;

        RopeMod.Tied.Remove(world, target);
        rope.Section = "main";

        Restrain(world, target.Slot, wearer, false);
        if (actor.Inventory?.Add(rope) != true) world.GroundItems.Drop(rope, to.Position, 0);
    }

    /// <summary>
    /// Include attempt timing in deterministic simulation hashes.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        foreach (var (worker, attempt) in _work)
        {
            hasher.Add(worker);
            hasher.Add(attempt.Target);
            hasher.Add(attempt.Start);
        }
    }
}
