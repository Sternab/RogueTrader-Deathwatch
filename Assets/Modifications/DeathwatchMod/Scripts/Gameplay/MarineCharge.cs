using System;
using System.Collections.Generic;
using System.Reflection;
using Kingmaker.UnitLogic;
using Kingmaker.Utility;
using HarmonyLib;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Enums;
using Kingmaker.Blueprints;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.Pathfinding;
using Kingmaker.UnitLogic.Abilities.Components;
using Kingmaker.UnitLogic.Abilities.Components.Base;
using Kingmaker.View;
using Pathfinding;

namespace DeathwatchMod
{
    // A Marine can target a charge before JoinCombat. At that point the real
    // blocker is deliberately still one tile wide for ordinary exploration.
    // Supply combat geometry to the charge query only. Never add a buff,
    // snap the unit, or replace the exploration agent's cached provider.
    [HarmonyPatch]
    internal static class MarineOpeningCharge
    {
        [ThreadStatic] internal static BaseUnitEntity Querying;
        [ThreadStatic] internal static BaseUnitEntity Selected;

        internal struct Scope
        {
            internal BaseUnitEntity Owner, Target;
            internal void Restore()
            {
                Querying = Owner;
                Selected = Target;
            }
        }
        internal static Scope Enter(BaseUnitEntity owner, BaseUnitEntity target)
        {
            var old = new Scope { Owner = Querying, Target = Selected };
            if (owner != null && !owner.IsInCombat && owner.Size == Size.Medium && DeathwatchModMain.IsMarineUnit(owner))
            {
                if (target != null || !ReferenceEquals(Querying, owner)) Selected = target;
                Querying = owner;
            }
            return old;
        }

        private static IEnumerable<MethodBase> TargetMethods()
        {
            var type = typeof(AbilityCustomDirectMovement);
            foreach (var name in new[] { "CheckTargetRestriction", "CalculatePathAndTargets", "GetOrientedPatternAndPath" })
                yield return AccessTools.Method(type, name);
        }

        private static void Prefix(AbilityCustomDirectMovement __instance, IAbilityDataProviderForPattern __0,
            object __1, object __2, out Scope __state)
        {
            __state = new Scope { Owner = Querying, Target = Selected };
            if (!__instance.IsCharge) return;
            // CheckTargetRestriction receives a wrapper. CalculatePathAndTargets
            // supplies the selected entity separately. Pattern lookups nest inside.
            var target = __2 as BaseUnitEntity;
            if (__1 is TargetWrapper wrapper) target = wrapper.Entity as BaseUnitEntity;
            __state = Enter(__0?.Caster as BaseUnitEntity, target);
        }

        private static void Finalizer(Scope __state) => __state.Restore();
    }

    // CanTargetFromNode also checks melee sight and range outside the path
    // calculation. Those checks must see the same rectangle as the path.
    [HarmonyPatch]
    internal static class MarineOpeningChargeTarget
    {
        private static MethodBase TargetMethod() => AccessTools.FirstMethod(typeof(AbilityData),
            m => m.Name == "CanTargetFromNode" && m.GetParameters().Length == 7);

        private static void Prefix(AbilityData __instance, TargetWrapper __2, out MarineOpeningCharge.Scope __state)
        {
            __state = new MarineOpeningCharge.Scope { Owner = MarineOpeningCharge.Querying, Target = MarineOpeningCharge.Selected };
            if (__instance.Blueprint?.GetComponent<AbilityCustomDirectMovement>()?.IsCharge != true) return;
            __state = MarineOpeningCharge.Enter(__instance.Caster as BaseUnitEntity, __2?.Entity as BaseUnitEntity);
        }

        private static void Finalizer(MarineOpeningCharge.Scope __state) => __state.Restore();
    }

    // A target opposite the second square of a straight edge is in lane.
    // The exploration solver can try to step sideways toward it before
    // advancing. Ask the native solver for the adjacent anchor instead.
    // Preserve the original target and all ability and hit checks.
    [HarmonyPatch(typeof(AbilityCustomDirectMovement), "GetPathToTarget")]
    internal static class MarineOpeningChargeLane
    {
        private static void Postfix(AbilityCustomDirectMovement __instance, AbilityData __0,
            CustomGridNodeBase __1, CustomGridNodeBase __2, ref List<CustomGridNodeBase> __result)
        {
            var unit = MarineOpeningCharge.Querying;
            if (unit == null || !ReferenceEquals(unit, __0.Caster) || !__instance.IsCharge ||
                !__instance.StopOnFirstEncounter || __instance.StepThroughTarget ||
                __instance.IgnoreEnemies || __instance.IgnoreAllies || __1 == null || __2 == null) return;
            int dx = __2.XCoordinateInGrid - __1.XCoordinateInGrid;
            int dz = __2.ZCoordinateInGrid - __1.ZCoordinateInGrid;
            if (dz == 1 && (dx >= 3 || dx <= -2)) { dx += dx > 0 ? -2 : 1; dz = 0; }
            else if (dx == 1 && (dz >= 3 || dz <= -2)) { dz += dz > 0 ? -2 : 1; dx = 0; }
            else return;
            // An opener can select the enemy before its grid occupancy is
            // registered. Only use the selected enemy at the exact clicked node.
            if (!__2.TryGetUnit(out BaseUnitEntity enemy) || enemy == null)
            {
                enemy = MarineOpeningCharge.Selected;
                if (enemy == null || !ReferenceEquals(enemy.CurrentNode.node, __2)) return;
            }
            if (enemy.IsDeadOrUnconscious || !unit.IsEnemy(enemy)) return;
            var grid = __1.Graph as CustomGridGraph;
            if (grid == null || !ReferenceEquals(grid, __2.Graph)) return;
            var end = grid.GetNode(__1.XCoordinateInGrid + dx, __1.ZCoordinateInGrid + dz);
            if (end == null || !end.Walkable || end.Area != __1.Area ||
                (__result != null && __result.Count > 0 && __result[__result.Count - 1] == end)) return;
            var agent = unit.MaybeMovementAgent;
            if (agent == null) return;
            var path = TurnBasedPathfindingService.Instance.FindPathChargeTB_Blocking(
                agent, __1.Vector3Position, end.Vector3Position, false, null)?.path;
            int length = Math.Abs(dx) + Math.Abs(dz);
            if (path == null || path.Count != length + 1 || path[0] != __1 || path[length] != end) return;
            var straight = new List<CustomGridNodeBase>(path.Count) { __1 };
            for (int i = 1; i <= length; ++i)
            {
                var n = path[i] as CustomGridNodeBase;
                if (n == null || n.XCoordinateInGrid != __1.XCoordinateInGrid + i * Math.Sign(dx) ||
                    n.ZCoordinateInGrid != __1.ZCoordinateInGrid + i * Math.Sign(dz) ||
                    !unit.CanStandHere(n, null)) return;
                straight.Add(n);
            }
            __result = straight;
        }
    }


    [HarmonyPatch(typeof(MechanicEntity), "SizeRect", MethodType.Getter)]
    internal static class MarineOpeningChargeRect
    {
        private static void Postfix(MechanicEntity __instance, ref IntRect __result)
        {
            if (ReferenceEquals(__instance, MarineOpeningCharge.Querying))
                __result = new IntRect(0, 0, 1, 1);
        }
    }

    [HarmonyPatch(typeof(TurnBasedPathfindingService), "ConstructWhChargePath")]
    internal static class MarineOpeningChargeTraversal
    {
        private static void Postfix(UnitMovementAgentBase __0, WarhammerPathCharge __result)
        {
            var owner = MarineOpeningCharge.Querying;
            if (owner == null || __result == null || !ReferenceEquals(owner.MaybeMovementAgent, __0)) return;
            __result.traversalProvider = new WarhammerTraversalProvider(__0.Blocker, new IntRect(0, 0, 1, 1), owner.IsPlayerEnemy, false);
        }
    }
}
