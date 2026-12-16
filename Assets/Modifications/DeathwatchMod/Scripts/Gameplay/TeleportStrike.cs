using HarmonyLib;
using Kingmaker.Pathfinding;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.UnitLogic.Abilities.Components;
using Kingmaker.Utility;

namespace DeathwatchMod
{
    // AbilityTargetEmptyCell checks the block manager. The teleport delivery
    // independently checks TryGetUnit and would divert to a neighbour if it
    // found a unit (even a body on a walkable tile). Reject that branch here.
    // The native checker still owns area, fit and landing footprint validation.
    [HarmonyPatch(typeof(AbilityLandCombatTeleport), nameof(AbilityLandCombatTeleport.IsTargetRestrictionPassed))]
    internal static class TeleportStrikeGroundTarget
    {
        static bool Prefix(AbilityData ability, TargetWrapper target, ref bool __result)
        {
            if (ability == null || TerminatorUpgrade.Id(ability.Blueprint) != TerminatorUpgrade.Data.teleport)
                return true;
            if (target != null && !target.HasEntity && target.NearestNode != null &&
                !target.NearestNode.TryGetUnit(out _))
                return true;
            __result = false;
            return false;
        }
    }
}
