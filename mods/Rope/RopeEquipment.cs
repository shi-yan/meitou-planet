using HarmonyLib;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;

namespace Rope;

/// <summary>
/// A body-slot item that can only be removed by undoing the knot. A rope has no slave shackle lock.
/// </summary>
internal static class RopeEquipment
{
    /// <summary>
    /// Only deliberate placement in the armour cell or the Tie up command should tie someone.
    /// </summary>
    internal static void Install(Harmony harmony)
    {
        harmony.Patch(typeof(InventoryCommands).GetMethod(nameof(InventoryCommands.TryEquip)),
            prefix: new HarmonyMethod(typeof(RopeEquipment), nameof(AutomaticEquip)));
        harmony.Patch(typeof(ItemInstance).GetProperty(nameof(ItemInstance.LockedOn))!.GetMethod,
            postfix: new HarmonyMethod(typeof(RopeEquipment), nameof(KeepTied)));
        harmony.Patch(typeof(LockSystem).GetMethod(nameof(LockSystem.WornShackles)),
            postfix: new HarmonyMethod(typeof(RopeEquipment), nameof(ActualCuffs)));
    }

    /// <summary>
    /// Picking up or quick-moving a coil must not tie the recipient.
    /// </summary>
    static bool AutomaticEquip(ItemInstance item) => item.Record != RopeMod.Item;

    /// <summary>
    /// Inventory drag, swap, sale and looting all check LockedOn.
    /// </summary>
    static void KeepTied(ItemInstance __instance, ref bool __result)
    {
        if (Worn(__instance)) __result = true;
    }

    /// <summary>
    /// WornShackles normally assumes that any immovable equipment is a set of cuffs.
    /// </summary>
    static void ActualCuffs(CharacterCold? c, ref ItemInstance? __result)
    {
        if (__result is not null && Worn(__result))
            __result = c?.Inventory?.Items.Find(i => i.Lock is not null && i.LockedOn);
    }

    /// <summary>
    /// The same coil may be carried loose in either grid.
    /// </summary>
    static bool Worn(ItemInstance item) => item is { Section: "armour", Record: RopeMod.Item };

    /// <summary>
    /// Locate the actual restraint, preserving tags and ownership on release.
    /// </summary>
    internal static ItemInstance? On(CharacterCold? c) => c?.Inventory?.Items.Find(Worn);

    /// <summary>
    /// The shortcut never swaps out clothing.
    /// </summary>
    internal static bool Empty(CharacterCold c) => c.Inventory is { } bag && !bag.Items.Exists(i => i.Section == "armour");

    /// <summary>
    /// Apply the same section and wear checks as a manual transfer.
    /// </summary>
    internal static void Equip(Inventory from, CharacterCold wearer, ItemInstance rope)
    {
        if (wearer.Inventory is not { } into) return;

        var token = InventoryItemToken.Of(InventoryItemView.Of(-1, rope));
        InventoryCommands.Transfer(from, token, into, "armour", 0, 0, wearer: wearer);
    }
}
