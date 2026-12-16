using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Kingmaker.Blueprints;
using Kingmaker.Code.UnitLogic.Parts;
using Kingmaker.ElementsSystem.ContextData;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Enums;
using Kingmaker.Items;
using Kingmaker.PubSubSystem;
using Kingmaker.PubSubSystem.Core;
using Kingmaker.PubSubSystem.Core.Interfaces;
using Kingmaker.RuleSystem;
using Kingmaker.RuleSystem.Rules;
using Kingmaker.RuleSystem.Rules.Damage;
using Kingmaker.RuleSystem.Rules.Modifiers;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Buffs;
using Kingmaker.UnitLogic.Buffs.Blueprints;
using Kingmaker.Utility;

namespace DeathwatchMod
{
    // Each burst owns its hit history. A missed shot or a shot into another target
    // leaves a gap in BurstIndex. A second calculation for one shot must not stack.
    internal sealed class RendingBurst
    {
        readonly Dictionary<BaseUnitEntity, (int shot, int penalty)> hits =
            new Dictionary<BaseUnitEntity, (int, int)>();

        internal int Hit(BaseUnitEntity target, int shot)
        {
            int penalty = 0;
            if (hits.TryGetValue(target, out var last))
            {
                if (shot == last.shot) return last.penalty;
                if (shot < last.shot) return 0;
                if (shot == last.shot + 1) penalty = Math.Min(25, last.penalty + 5);
            }
            hits[target] = (shot, penalty);
            return penalty;
        }
    }

    // Only the attacking weapon counts, including when another relic is in the other hand.
    internal sealed class TerminatorRelics :
        IGlobalRulebookHandler<RuleCalculateScatterShotHitDirectionProbability>,
        IGlobalRulebookHandler<RuleCalculateDamage>, IGlobalRulebookHandler<RulePerformAttack>
    {
        static readonly TerminatorRelics Instance = new TerminatorRelics();
        static bool registered;
        readonly ConditionalWeakTable<AbilityExecutionContext, RendingBurst> bursts =
            new ConditionalWeakTable<AbilityExecutionContext, RendingBurst>();

        internal static void Register()
        {
            if (registered) return;
            EventBus.Subscribe(Instance);
            registered = true;
        }

        static string Key(BaseUnitEntity owner, ItemEntityWeapon weapon)
        {
            if (owner == null || weapon?.Blueprint == null ||
                !TerminatorUpgrade.Data.weapons.TryGetValue(TerminatorUpgrade.Id(weapon.Blueprint), out var item))
                return null;
            return TerminatorUpgrade.Wearing(owner) ? item.key : null;
        }

        public void OnEventAboutToTrigger(RuleCalculateScatterShotHitDirectionProbability evt)
        {
            var weapon = evt.Ability?.Weapon;
            if (Key(evt.InitiatorUnit, weapon) == "StormBolter" && evt.Ability.IsScatter)
                evt.EffectiveBSModifiers.Add(10, weapon, ModifierDescriptor.Weapon);
        }

        public void OnEventDidTrigger(RuleCalculateDamage evt)
        {
            var roll = evt.RollPerformAttackRule;
            if (evt.FakeRule || evt.Unmodifiable || evt.IgnoreDamageTypeArmorReduction ||
                roll == null || !roll.ResultIsHit || roll.Ability != evt.Ability ||
                !(evt.MaybeTarget is BaseUnitEntity target) || target != roll.TargetUnit ||
                evt.ResultDamage == null) return;
            var owner = evt.InitiatorUnit;
            var weapon = evt.Ability?.Weapon;
            var key = Key(owner, weapon);
            if (key != "AssaultCannon" && key != "PowerFist") return;
            if (!owner.IsEnemy(target)) return;

            // Armor stats are populated during OnTrigger. DamageData evaluates
            // modifiers when the subsequent RuleRollDamage reads the result.
            if (key == "PowerFist")
            {
                if (evt.Ability.IsMelee && (evt.TargetArmorStatsRule?.ResultAbsorption >= 60 || Machine(target)))
                    evt.ResultDamage.Modifiers.Add(ModifierType.PctAdd, 25, weapon, ModifierDescriptor.Weapon);
                return;
            }
            // Projectile damage can be rolled before RulePerformAttack. Restrict the
            // reduction to this calculation so no debuff persists or affects allies.
            var cast = ContextData<AbilityData.ExecutingCast>.Current?.Context;
            // RT sets ResultIsHit before testing cover. A shot stopped by
            // cover must leave a gap in this enemy's consecutive hits.
            if (roll.ResultIsCoverHit || !evt.Ability.IsScatter || cast == null || cast.Ability != evt.Ability ||
                cast.MaybeCaster != owner || roll.BurstIndex < 0) return;
            int penalty = bursts.GetOrCreateValue(cast).Hit(target, roll.BurstIndex);
            if (penalty > 0)
                evt.ResultDamage.Absorption.Add(ModifierType.ValAdd, -penalty, weapon, ModifierDescriptor.Weapon);
        }

        static bool Machine(BaseUnitEntity target)
        {
            var part = target.Parts.GetOptional<PartMachineTrait>();
            return part != null ? part.MachineTrait > 0 : PartMachineTrait.GetBaseStatValue(target) > 0;
        }

        public void OnEventDidTrigger(RulePerformAttack evt)
        {
            if (!evt.ResultIsHit || evt.ResultDamageRule == null || evt.TargetUnit == null ||
                Key(evt.InitiatorUnit, evt.Ability?.Weapon) != "ThunderHammer" ||
                !evt.Ability.IsAOE || !evt.Ability.IsMelee) return;
            var target = evt.TargetUnit;
            var owner = evt.InitiatorUnit;
            if (target.IsDeadOrUnconscious || !owner.IsEnemy(target)) return;

            // Native area attack dispatches one attack per target. No new radius
            // scan or second damage event. BuffCollection enforces immunities.
            var duration = new BuffDuration(new Rounds(1), BuffEndCondition.CombatEnd);
            var stagger = ResourcesLibrary.TryGetBlueprint<BlueprintBuff>("866cb491aeda45869e40a9165447a7cc");
            if (stagger != null) target.Buffs.Add(stagger, owner, duration);
            if (Rulebook.Trigger(new RuleRollChance(owner, 20)).Success)
            {
                var prone = ResourcesLibrary.TryGetBlueprint<BlueprintBuff>("8de915da52f24d9bb925d13fb2c8cf98");
                if (prone != null) target.Buffs.Add(prone, owner, duration);
            }
        }

        public void OnEventDidTrigger(RuleCalculateScatterShotHitDirectionProbability evt) { }
        public void OnEventAboutToTrigger(RuleCalculateDamage evt) { }
        public void OnEventAboutToTrigger(RulePerformAttack evt) { }
    }
}
