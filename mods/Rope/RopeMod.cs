using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Locks;

namespace Rope;

/// <summary>
/// A rope is a body-slot restraint independent of slave cuffs.
/// </summary>
public sealed class RopeMod : IMod, IModDataPhase, IUiExtension
{
    /// <summary>
    /// The loose item, also returned when a knot opens.
    /// </summary>
    internal const string Item = "1-Rope.mod";

    /// <summary>
    /// Saved on the wearer's stats even when the character leaves the loaded area.
    /// </summary>
    internal static readonly StatusEffect Tied = new("rope.tied", "Tied up")
    {
        Description = "Unable to move. Untie yourself or have someone nearby help.",
        Tone = StatusEffectTone.Bad,
        Tags = ["no-cure"],
        Priority = 10
    };

    /// <summary>
    /// Published once per tick. Character snapshots omit effects on distant or undetailed targets.
    /// </summary>
    internal volatile Dictionary<CharacterId, RopeView> Views = [];

    /// <summary>
    /// UI registration prefix.
    /// </summary>
    public string Id => "Rope";

    /// <summary>
    /// The loose coil uses a static inventory icon and a textured ground mesh.
    /// </summary>
    public void EditData(ModDataContext context)
    {
        var rope = context.Add(Item, FcsRecordType.Item, "Rope");
        rope.Strings["description"] = "Place in the armour slot to tie someone. Untie to remove.";
        rope.Floats["weight kg"] = 0.5f;
        rope.Ints["inventory footprint width"] = 4;
        rope.Ints["inventory footprint height"] = 4;
        rope.Ints["value"] = 50;
        rope.Ints["slot"] = (int)AttachSlot.Body;
        rope.Ints["item function"] = context.Data.Find(Meitou.Data.Gameplay.Construction.CraftBench.Fabrics)!.GetInt("item function");
        rope.Filenames["ground mesh"] = "RopeCoil.mesh";
        rope.Filenames["icon"] = "RopeCoil.png";
        rope.Bools["auto icon image"] = false;
        var hemp = context.Add("2-Rope.mod", FcsRecordType.MaterialSpec, "Rope hemp");
        hemp.Filenames["texture map"] = "RopeHemp.png";
        rope.References["material"] = [new(hemp.StringId, 100, 0, 0)];
    }

    /// <summary>
    /// Keep vanilla pickup, including its approach, lift and drop sequence, available after a captive wakes.
    /// </summary>
    public void Initialize(ModContext context)
    {
        context.AddStatusEffect(Tied);
        context.AddUi(this);
        context.AddPoseModifier(new BoundPose(this));
        RopeEquipment.Install(context.Harmony);
        context.AddSystem("knots", ctx => new RopeSystem(this, ctx.Data.Items, context.RngPurpose), SystemAnchor.End);

        context.Harmony.Patch(typeof(Repertoire).GetMethod(nameof(Repertoire.CanLeaveBed)),
            postfix: new HarmonyMethod(typeof(RopeMod), nameof(StayInBed)));
        var lift = typeof(CarrySystem).GetMethod(nameof(CarrySystem.CanBeLifted), [typeof(CharacterCold)]);
        context.Harmony.Patch(lift, postfix: new HarmonyMethod(typeof(RopeMod), nameof(Lift)));
        context.Harmony.Patch(typeof(TaskStart).GetMethod(nameof(TaskStart.Start)),
            prefix: new HarmonyMethod(typeof(RopeMod), nameof(AllowTask)));
        context.Harmony.Patch(typeof(TaskStart).GetMethod(nameof(TaskStart.StartOwn)),
            prefix: new HarmonyMethod(typeof(RopeMod), nameof(AllowAiTask)));
    }

    /// <summary>
    /// Keep the sleeper on the mattress even after waking. Another character can still lift them out.
    /// </summary>
    static void StayInBed(CharacterCold cold, ref bool __result)
    {
        if (cold.InSomething == HeldState.Bed && Bound(cold)) __result = false;
    }

    /// <summary>
    /// Parallel AI starts bypass the serial task entry point.
    /// </summary>
    static bool AllowAiTask(World world, int slot) => !Bound(world.Characters.Cold(slot));

    /// <summary>
    /// Other people can still act on a bound character.
    /// </summary>
    static bool AllowTask(World world, int slot, ref StartResult __result)
    {
        if (AllowAiTask(world, slot)) return true;

        __result = StartResult.NotEligible;
        return false;
    }

    /// <summary>
    /// Only relax the unconsciousness requirement for an otherwise liftable body.
    /// </summary>
    static void Lift(CharacterCold cold, ref bool __result)
    {
        if (!__result && cold is { Race.Carriable: true, IsImprisoned: false, CarriedBy.IsNone: true, Carrying.IsNone: true } && Bound(cold))
            __result = true;
    }

    /// <summary>
    /// Only equipped rope restrains the wearer.
    /// </summary>
    internal static bool Bound(CharacterCold? cold) => RopeEquipment.On(cold) is not null;

    /// <summary>
    /// Offer actions in the existing character menu.
    /// </summary>
    public void Register(UiRegistration registration) => registration.AddCharacterMenuVerbs(Rows);

    /// <summary>
    /// Choose one worker, preferring assistance to self-release on a group selection.
    /// </summary>
    IEnumerable<UiMenuVerb> Rows(UiMenuContext menu)
    {
        var views = Views;
        var target = menu.Target.Id;
        if (!views.TryGetValue(target, out var person)) yield break;

        if (person.Fabric && menu.Selected.Contains(target))
            yield return Row(menu, target, RopeAction.Make, "Make rope (1 Fabrics)", !person.Space);

        foreach (var id in menu.Selected)
        {
            if (id == target || !views.TryGetValue(id, out var worker) || !worker.Ready) continue;

            if (person.Bound)
            {
                if (!menu.Target.Down && !menu.Target.IsPlayer && person.Held != HeldState.Imprisoned)
                    yield return new("Carry tied person", () => menu.Enqueue(new PickUpOrder([id], target) { Tick = menu.Tick }));

                yield return Row(menu, id, RopeAction.Untie, "Untie", !worker.Near(person));
                break;
            }

            if (!person.CanTie || !worker.Rope) continue;

            yield return Row(menu, id, RopeAction.Tie, "Tie up", !worker.Near(person));
            break;
        }

        if (person.Bound && person.Awake && menu.Selected.Contains(target))
            yield return Row(menu, target, RopeAction.Untie, "Untie yourself", false);
    }

    /// <summary>
    /// The simulation checks the worker, target and inventory again when the command arrives.
    /// </summary>
    static UiMenuVerb Row(UiMenuContext menu, CharacterId worker, RopeAction action, string label, bool blocked) =>
        new(label, () => menu.Enqueue(new RopeCommand(worker, menu.Target.Id, action) { Tick = menu.Tick })) { Unavailable = blocked };
}
