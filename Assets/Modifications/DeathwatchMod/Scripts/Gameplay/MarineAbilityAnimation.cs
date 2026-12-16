using System;
using System.Linq;
using HarmonyLib;
using Kingmaker.Designers.Mechanics.Buffs;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic.Commands;
using Kingmaker.UnitLogic.Mechanics;
using Kingmaker.UnitLogic.Mechanics.Actions;
using Kingmaker.View;
using Kingmaker.View.Animation;
using Kingmaker.Visual.Animation.Kingmaker;
using Kingmaker.Visual.Animation.Kingmaker.Actions;

namespace DeathwatchMod
{
    // Some commands select a full-body action outside the avatar's animation
    // set. Replace only known incompatible requests before playback starts.
    [HarmonyPatch(typeof(UnitUseAbility),"StartAnimation",new[]{typeof(UnitAnimationActionHandle)})]
    internal static class MarineAbilityAnimation
    {
        const string ChainingSweep = "bf7ae08a8fdf4132ada27388339fcf89";
        const string ShieldBash = "1c5f4edca9f64fe0911bc946e0b4ea4a";
        const string ShieldOpportunity = "22fb38fc07f948d383774862347e5cfe";
        const string ShieldItem = "b7113e32083d4344ad172d296119d40c";
        static readonly System.Reflection.MethodInfo SetParameters =
            AccessTools.Method(typeof(UnitUseAbility), "SetHandlesParameters");

        internal static bool Native(UnitAnimationManager manager) =>
            manager != null && TerminatorPrototype.NativeSet != null &&
            manager.AnimationSet == TerminatorPrototype.NativeSet;

        static void Prefix(UnitUseAbility __instance, ref UnitAnimationActionHandle handle)
        {
            if (SetParameters != null) Redirect(__instance, ref handle);
        }

        internal static void Redirect(UnitUseAbility command, ref UnitAnimationActionHandle handle)
        {
            var bp = command == null ? handle?.Spell : command.Ability?.Blueprint;
            if (handle?.Manager == null || bp == null) return;
            bool sweep = command != null && bp.AssetGuid == ChainingSweep;
            if (!sweep && bp.AssetGuid != ShieldBash && bp.AssetGuid != ShieldOpportunity && bp.AssetGuid != ShieldItem) return;
            var unit = (handle.Unit as UnitEntityView)?.EntityData as BaseUnitEntity;
            if (unit == null) return;
            var manager = handle.Manager;
            bool suited = Native(manager);
            WeaponAnimationStyle style;
            if (suited)
            {
                if (!TerminatorUpgrade.Wearing(unit) || !TerminatorPrototype.IsNative(unit.View?.CharacterAvatar)) return;
                var off = unit.Body.SecondaryHand;
                if (!TerminatorUpgrade.Data.weapons.TryGetValue(TerminatorUpgrade.Id(off.MaybeItem?.Blueprint), out var gear)) return;
                if (sweep && gear.key == "ThunderHammer") style = WeaponAnimationStyle.TwoHandedHammer;
                else if (sweep && gear.key == "PowerFist") style = WeaponAnimationStyle.OneHandedHammer;
                // The retired shield still occurs in development saves.
                else if (!sweep && gear.key == "StormShield" && off.HasShield) style = WeaponAnimationStyle.Shield;
                else return;
            }
            else
            {
                if (sweep || !MarineShield.Regular(unit) || !unit.Body.SecondaryHand.HasShield ||
                    !MarineShield.MarineRig(unit.View?.CharacterAvatar?.Skeleton?.name)) return;
                style = WeaponAnimationStyle.Fist;
            }
            var attack = manager.GetAction(UnitAnimationType.OffHandAttack) as WarhammerUnitAnimationActionHandAttack;
            if (attack == null || attack == handle.Action || attack.IsMainHand ||
                !attack.name.StartsWith(suited ? "DW_Terminator_" : "SpaceMarine_AnimationSet_", StringComparison.Ordinal) ||
                !attack.Settings.Any(x => x.Style == style)) return;
            var next = manager.CreateHandle(attack) as UnitAnimationActionHandle;
            if (next == null) return;
            if (command != null) SetParameters.Invoke(command, new object[]{ next });
            else
            {
                // UnitAttackOfOpportunity initialises its custom handle inline.
                // Preserve those values and let the engine schedule the hit.
                next.Spell = handle.Spell;
                next.CastingTime = handle.CastingTime;
                next.SpecialCastBehaviour = handle.SpecialCastBehaviour;
                next.AttackTargetDistance = handle.AttackTargetDistance;
                next.IsBurst = handle.IsBurst;
                next.BurstCount = handle.BurstCount;
                DeathwatchModMain.Log("[MarineShield] Off-turn shield action " + bp.name);
            }
            next.IsCornerAttack = handle.IsCornerAttack;
            next.AttackWeaponStyle = style;
            string label = sweep ? "Chaining Sweep" : bp.AssetGuid == ShieldBash ? "Shield Bash" : bp.name;
            DeathwatchModMain.Log((suited ? "[Terminator] " : "[MarineShield] ") + label + " " + handle.Action?.name + " -> " + attack.name);
            handle = next;
        }
    }

    // In a reaction the game can reuse ShieldAttackAbility, but never enters
    // UnitUseAbility.StartAnimation. Only replace the shield's custom handle.
    [HarmonyPatch(typeof(UnitAttackOfOpportunity),"StartAnimation",new[]{typeof(UnitAnimationActionHandle)})]
    internal static class MarineShieldReaction
    {
        static void Prefix(ref UnitAnimationActionHandle handle)
        {
            MarineAbilityAnimation.Redirect(null, ref handle);
        }
    }

    // Slice plays a second cosmetic clip on the caster during the dash. The
    // attack, path and applied buffs are separate game actions. Keep the suit's
    // movement and attack playing instead of interrupting them with that clip.
    [HarmonyPatch(typeof(ContextActionRunAnimationClip), "RunAction")]
    internal static class TerminatorSliceMotion
    {
        static bool Prefix(ContextActionRunAnimationClip __instance)
        {
            if (__instance.ClipWrapperLink?.AssetId != "87aebec1be0cb914b90d5771037869f1") return true;
            var unit = MechanicsContext.Data.Current?.CurrentTarget?.Entity as BaseUnitEntity;
            return !TerminatorUpgrade.Wearing(unit) || !MarineAbilityAnimation.Native(unit.MaybeAnimationManager);
        }
    }

    // These buffs start independent full-body loops, even when the ability
    // used the suit's own casting action. Keep ordinary Terminator idle/movement.
    // Only the visual loop is skipped. Effects and buff lifetime are untouched.
    [HarmonyPatch(typeof(PlayLoopAnimationByBuff), "TrySetAction")]
    internal static class TerminatorBuffMotion
    {
        static bool Prefix(PlayLoopAnimationByBuff __instance, UnitAnimationManager animationManager)
        {
            switch (TerminatorUpgrade.Id(__instance.OwnerBlueprint))
            {
                case "e1de3be060ee4cc1a0ec8dc73e21662b": // Reaper Blade Shroud
                case "d8061098276c4896b81d16049933eb26": // Ulfar Wolfen
                    return !MarineAbilityAnimation.Native(animationManager);
                case "7fde3beb6ffd4183b9765ab403200ed6": // Shield Get Ready
                case "64e45762830e4e59aff402f76304b703":
                case "e4294e861680428e9149f9d05efdae75": // Stalwart Defence
                    // The stock shield loop contains human root and leg motion.
                    // Keep the Marine's own stance and its left-arm guard overlay.
                    if (MarineAbilityAnimation.Native(animationManager)) return false;
                    var view = animationManager?.View as UnitEntityView;
                    var unit = view?.EntityData as BaseUnitEntity;
                    return unit == null || !MarineShield.MarineRig(view.CharacterAvatar?.Skeleton?.name) ||
                        !unit.Body.SecondaryHand.HasShield || !MarineShield.Regular(unit);
                default:
                    return true;
            }
        }
    }
}
