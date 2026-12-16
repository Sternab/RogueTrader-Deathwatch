using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Items;
using Kingmaker.Items.Slots;

namespace DeathwatchMod
{
    // Use the same rule for slot previews, real insertions and gear already in
    // the hands. MaybeWeapon and HasShield can hide items in the inactive set.
    internal static class TerminatorHands
    {
        internal static bool Fits(HandSlot slot, ItemEntity item, bool suited)
        {
            if (!(item is ItemEntityWeapon) && !(item is ItemEntityShield)) return true;
            if (!TerminatorUpgrade.Data.weapons.TryGetValue(TerminatorUpgrade.Id(item.Blueprint), out var gear))
                return !suited;
            return suited && gear.hand == (slot.IsPrimaryHand ? "primary" : "secondary");
        }

        internal static IEnumerable<HandSlot> Incompatible(BaseUnitEntity unit, bool suited)
        {
            foreach (var set in unit.Body.HandsEquipmentSets)
            {
                var main = set.PrimaryHand;
                var off = set.SecondaryHand;
                if (!Fits(main, main.MaybeItem, suited)) yield return main;
                if (!Fits(off, off.MaybeItem, suited)) yield return off;
            }
        }

        internal static bool CanChange(BaseUnitEntity unit, bool suited)
        {
            if (!suited && TerminatorUpgrade.IsHelmet(unit.Body.Head.MaybeItem) && !unit.Body.Head.CanRemoveItem())
                return false;
            return !Incompatible(unit, suited).Any(slot => !slot.CanRemoveItem());
        }

        internal static void UnequipIncompatible(BaseUnitEntity unit, bool suited)
        {
            foreach (var slot in Incompatible(unit, suited))
            {
                // Preserve the actual item, including enchantments, ammo and inventory ownership.
                if (!slot.RemoveItem())
                    DeathwatchModMain.Log("[Terminator] Kept a locked item in its hand slot.");
            }
        }
    }

    // Dragging a suit off the body bypasses the destination slot check.
    [HarmonyPatch(typeof(ArmorSlot), nameof(ArmorSlot.CanRemoveItem))]
    internal static class TerminatorSuitRemoval
    {
        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        static void Postfix(ArmorSlot __instance, ref bool __result)
        {
            if (__result && __instance.Owner is BaseUnitEntity unit && TerminatorUpgrade.Wearing(unit))
                __result = TerminatorHands.CanChange(unit, false);
        }
    }

    // Refuse a suit change if a quest or other rule locks an incompatible
    // weapon in place. Never force removal or turn a rejected equip into a pass.
    [HarmonyPatch(typeof(ArmorSlot), nameof(ArmorSlot.IsItemSupported))]
    internal static class TerminatorArmourHandCheck
    {
        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        static void Postfix(ArmorSlot __instance, ItemEntity item, ref bool __result)
        {
            if (!__result || item == null || !(__instance.Owner is BaseUnitEntity unit)) return;
            bool next = TerminatorUpgrade.Data.armour.ContainsKey(TerminatorUpgrade.Id(item.Blueprint));
            if (next == TerminatorUpgrade.Wearing(unit)) return;
            __result = TerminatorHands.CanChange(unit, next);
        }
    }
}
