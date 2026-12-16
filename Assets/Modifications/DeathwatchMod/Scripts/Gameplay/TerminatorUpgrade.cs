using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using HarmonyLib;
using Newtonsoft.Json;
using UnityEngine;
using Kingmaker;
using Kingmaker.Blueprints;
using Kingmaker.Blueprints.Root;
using Kingmaker.Blueprints.Items;
using Kingmaker.Blueprints.Items.Components;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Items;
using Kingmaker.Items.Slots;
using Kingmaker.PubSubSystem;
using Kingmaker.PubSubSystem.Core;
using Kingmaker.UnitLogic;
using Kingmaker.UnitLogic.Mechanics;
using Kingmaker.UnitLogic.Mechanics.Blueprints;
using Kingmaker.UnitLogic.Progression.Features;
using Kingmaker.UnitLogic.Levelup.Selections;
using Kingmaker.UnitLogic.Levelup.Selections.Feature;
using Kingmaker.UnitLogic.Parts;
using Kingmaker.UI.DollRoom;
using Kingmaker.View;
using Kingmaker.Visual.CharacterSystem;

namespace DeathwatchMod
{
    internal sealed class TerminatorWeaponDefinition
    {
        public string key, mesh, kind, hand, sourceRules;
    }
    internal sealed class TerminatorManifest
    {
        public int schema, minimumLevel;
        public string honours, protection, defaultArmour, helmet, teleport;
        public Dictionary<string,string> armour, icons, chapters, receipts;
        public Dictionary<string,TerminatorWeaponDefinition> weapons;
    }
    internal static class TerminatorUpgrade
    {
        static TerminatorManifest manifest;
        internal static string Root => Path.Combine(DeathwatchModMain.Modification.Path,"TerminatorPrototype");
        internal static TerminatorManifest Data
        {
            get
            {
                if(manifest!=null)return manifest;
                // Missing optional content must not break vanilla icon or level-up UI.
                manifest=new TerminatorManifest { armour=new Dictionary<string,string>(),icons=new Dictionary<string,string>(),chapters=new Dictionary<string,string>(),weapons=new Dictionary<string,TerminatorWeaponDefinition>() };
                try
                {
                    var loaded=JsonConvert.DeserializeObject<TerminatorManifest>(File.ReadAllText(Path.Combine(Root,"upgrade-manifest.json")));
                    if(loaded==null || loaded.schema!=1 || loaded.armour==null || loaded.weapons==null || loaded.icons==null || loaded.chapters==null || loaded.receipts==null)throw new InvalidDataException("Invalid Terminator manifest");
                    manifest=loaded;
                }
                catch(Exception e){DeathwatchModMain.LogError("[Terminator] Optional content unavailable",e);}
                return manifest;
            }
        }
        internal static string Id(BlueprintScriptableObject bp) => bp == null ? "" : bp.AssetGuid.ToString().Replace("-", "");
        internal static string ArmourId(BaseUnitEntity unit) => Id(unit?.Body?.Armor?.MaybeItem?.Blueprint);
        internal static bool Wearing(BaseUnitEntity unit) => unit?.Body?.Armor?.MaybeItem != null && Data.armour.ContainsKey(ArmourId(unit));
        internal static bool IsHelmet(ItemEntity item) => item!=null && Id(item.Blueprint)==Data.helmet;
        internal static bool Astartes(BaseUnitEntity unit)
        {
            if(unit==null)return false;
            var fact=BlueprintWarhammerRoot.Instance.CommonSpaceMarineFact;
            // A compatibility mod can temporarily clear the shared hand-rule reference.
            return fact!=null && unit.Facts.Contains(fact);
        }
        internal static bool HasHonours(BaseUnitEntity unit) { if(unit==null)return false; foreach(var f in unit.Progression.Features)if(Id(f.Blueprint)==Data.honours)return true; return false; }
        internal static void Configure(Character character, BaseUnitEntity unit)
        {
            if(character==null || !Wearing(unit))return;
            var donor=TerminatorPrototype.CreateDonor(character);
            if(donor==character || !TerminatorPrototype.IsNative(donor))throw new InvalidOperationException("Terminator assets could not be initialized");
            character.AnimatorPrefab=donor.AnimatorPrefab;
            character.Skeleton=donor.Skeleton;
            character.AnimationSet=donor.AnimationSet;
            character.OverrideAnimationSet=donor.AnimationSet;
            character.BakedCharacter=TerminatorPrototype.Baked;
            character.transform.localScale=Vector3.one;
            TerminatorWardrobe.SetOwner(character,unit);
            DeathwatchModMain.Log("[Terminator] Assigned suit rig before character startup: "+character.name);
        }
        static readonly HashSet<BaseUnitEntity> Pending=new HashSet<BaseUnitEntity>();
        internal static void QueueViewRefresh(BaseUnitEntity unit)
        {
            if(unit==null || unit.IsDisposed || unit.IsDisposingNow || !Pending.Add(unit))return;
            // Never destroy a view from inside its equipment notification. Let every
            // subscriber finish before using the engine's normal detach/attach path.
            Owlcat.Runtime.UniRx.DelayedInvoker.InvokeAtTheEndOfFrameOnlyOnes(()=>
            {
                Pending.Remove(unit);
                // A same-frame reload can dispose the old entity after the slot
                // notification. Only the new entity can access its equipment.
                if(unit.IsDisposed || unit.IsDisposingNow)return;
                try
                {
                    bool suited = Wearing(unit);
                    if(!suited && IsHelmet(unit.Body.Head.MaybeItem) && !unit.Body.Head.RemoveItem())
                        DeathwatchModMain.LogError("[Terminator] Locked helmet could not be removed");
                    TerminatorHands.UnequipIncompatible(unit, suited);
                    if(unit.View==null)return;
                    if(Wearing(unit)==TerminatorPrototype.IsNative(unit.View.CharacterAvatar))return;
                    var replacement=unit.ViewSettings.Instantiate();
                    if(replacement==null)throw new InvalidOperationException("Could not create replacement unit view");
                    if(Wearing(unit))
                    {
                        var avatar=replacement.GetComponentInChildren<Character>(true);
                        if(avatar==null)throw new InvalidOperationException("Replacement view is missing its Character");
                        if(!TerminatorPrototype.IsNative(avatar))Configure(avatar,unit);
                    }
                    unit.ReplaceView(replacement);
                    DeathwatchModMain.Log("[Terminator] Equipment view changed: "+(Wearing(unit)?"Terminator":"power armour"));
                    foreach(var doll in UnityEngine.Object.FindObjectsOfType<CharacterDollRoom>(true))
                        if(AccessTools.Field(typeof(CharacterDollRoom),"m_Unit").GetValue(doll)==unit)
                        {
                            AccessTools.Method(typeof(CharacterDollRoom),"Cleanup").Invoke(doll,null);
                            doll.SetupUnit(unit);
                        }
                }
                catch(Exception e){DeathwatchModMain.LogError("[Terminator] Equipment view refresh failed",e);}
            });
        }
    }
    // A reserve companion has no UnitEntityView to receive the visual patch.
    // Only respond to the real player's roster. Inventory previews and unit
    // initialization may create a second copy with the same character ID.
    internal sealed class ReserveSuitChanges : IUnitEquipmentHandler
    {
        static readonly ReserveSuitChanges Instance = new ReserveSuitChanges();
        static bool registered;
        internal static void Register()
        {
            if (registered) return;
            EventBus.Subscribe(Instance);
            registered = true;
        }
        public void HandleEquipmentSlotUpdated(ItemSlot slot, ItemEntity previousItem)
        {
            if (!(slot is ArmorSlot) || !(slot.Owner is BaseUnitEntity unit) || unit.View != null ||
                slot.IsBodyInitializing || slot != unit.Body.Armor) return;
            if (!TerminatorUpgrade.Wearing(unit) &&
                !TerminatorUpgrade.Data.armour.ContainsKey(TerminatorUpgrade.Id(previousItem?.Blueprint))) return;
            var game = Game.Instance;
            if (game?.Player == null || game.TurnController?.TurnBasedModeActive != false ||
                !game.Player.AllCharacters.Any(x => ReferenceEquals(x, unit))) return;
            TerminatorUpgrade.QueueViewRefresh(unit);
        }
    }

    // A retrain removes the selected talent but leaves its hidden receipts intact.
    // Return the now-invalid suit via the ordinary equipment event chain.
    [HarmonyPatch(typeof(PartUnitProgression),nameof(PartUnitProgression.Respec))]
    internal static class TerminatorRetraining
    {
        static void Postfix(PartUnitProgression __instance)
        {
            var unit=__instance.Owner;
            if(!TerminatorUpgrade.Wearing(unit) || TerminatorUpgrade.HasHonours(unit))return;
            if(!unit.Body.Armor.RemoveItem())
                DeathwatchModMain.LogError("[Terminator] Locked suit could not be removed after retraining");
            else TerminatorUpgrade.QueueViewRefresh(unit);
        }
    }
    // Injection is per selection result, not a mutation of the shared vanilla
    // career lists. Native Astartes facts include Ulfar and compatible mod races.
    [HarmonyPatch(typeof(BlueprintSelectionFeature),nameof(BlueprintSelectionFeature.GetSelectionItems))]
    internal static class TerminatorHonoursSelection
    {
        static void Postfix(BlueprintSelectionFeature __instance,BaseUnitEntity unit,ref IEnumerable<FeatureSelectionItem> __result)
        {
            if(__instance.Group!=FeatureGroup.CommonTalent || !TerminatorUpgrade.Astartes(unit) || !__instance.MeetPrerequisites(unit))return;
            if(string.IsNullOrEmpty(TerminatorUpgrade.Data.honours))return;
            var feature=ResourcesLibrary.BlueprintsCache.Load(TerminatorUpgrade.Data.honours) as BlueprintFeature;
            if(feature==null)return;
            var source=feature.GetComponent<AddFeaturesToLevelUp>();
            if(source==null)throw new InvalidOperationException("Terminator Honours selection source is missing");
            var items=__result.ToList();
            if(!items.Any(i=>i.Feature==feature))items.Add(new FeatureSelectionItem(feature,source,1));
            __result=items;
        }
    }
    [HarmonyPatch(typeof(EquipmentRestrictionHasFacts),nameof(EquipmentRestrictionHasFacts.CanBeEquippedBy))]
    internal static class TerminatorWeaponSuitRequirement
    {
        [HarmonyPostfix,HarmonyPriority(Priority.Last)]
        static void Postfix(EquipmentRestrictionHasFacts __instance,MechanicEntity unit,ref bool __result)
        {
            var id=TerminatorUpgrade.Id(__instance.OwnerBlueprint);
            if(TerminatorUpgrade.Data.weapons.ContainsKey(id) || id==TerminatorUpgrade.Data.helmet)
                __result=__result && TerminatorUpgrade.Wearing(unit as BaseUnitEntity);
        }
    }
    [HarmonyPatch(typeof(PartUnitViewSettings),nameof(PartUnitViewSettings.Instantiate))]
    internal static class TerminatorEquippedView
    {
        static void Postfix(PartUnitViewSettings __instance,UnitEntityView __result)
        {
            var unit=__instance.Owner as BaseUnitEntity;
            // CharacterAvatar is populated on attachment. At Instantiate time only
            // the child component is guaranteed to exist.
            if(__result!=null && TerminatorUpgrade.Wearing(unit))TerminatorUpgrade.Configure(__result.GetComponentInChildren<Character>(true),unit);
        }
    }
    [HarmonyPatch(typeof(UnitEntityView),nameof(UnitEntityView.HandleEquipmentSlotUpdated))]
    internal static class TerminatorArmourChanged
    {
        static void Postfix(UnitEntityView __instance,ItemSlot slot)
        {
            var unit=__instance.EntityData;
            if(unit!=null && slot==unit.Body.Armor && slot.Owner==unit && (TerminatorUpgrade.Wearing(unit) || TerminatorPrototype.IsNative(__instance.CharacterAvatar) ||
                unit.Body.HandsEquipmentSets.Any(set=>TerminatorUpgrade.Data.weapons.ContainsKey(TerminatorUpgrade.Id(set.PrimaryHand.MaybeItem?.Blueprint)) ||
                TerminatorUpgrade.Data.weapons.ContainsKey(TerminatorUpgrade.Id(set.SecondaryHand.MaybeItem?.Blueprint)))))TerminatorUpgrade.QueueViewRefresh(unit);
        }
    }
    [HarmonyPatch(typeof(BlueprintMechanicEntityFact),"get_Icon")]
    internal static class TerminatorInventoryIcons
    {
        static readonly Dictionary<string,Sprite> Cache=new Dictionary<string,Sprite>();
        static bool Prefix(BlueprintMechanicEntityFact __instance,ref Sprite __result)
        {
            string filename;
            if(!TerminatorUpgrade.Data.icons.TryGetValue(TerminatorUpgrade.Id(__instance),out filename))return true;
            Sprite icon;
            if(!Cache.TryGetValue(filename,out icon))
            {
                string path=Path.Combine(TerminatorUpgrade.Root,"Icons",filename);
                if(!File.Exists(path))return true;
                var texture=new Texture2D(2,2,TextureFormat.RGBA32,false);
                if(!ImageConversion.LoadImage(texture,File.ReadAllBytes(path),true)){UnityEngine.Object.Destroy(texture);return true;}
                texture.name="DW_TerminatorIcon_"+filename;
                icon=Sprite.Create(texture,new Rect(0,0,texture.width,texture.height),new Vector2(.5f,.5f),100f);
                icon.name=texture.name;
                UnityEngine.Object.DontDestroyOnLoad(texture);UnityEngine.Object.DontDestroyOnLoad(icon);Cache[filename]=icon;
            }
            __result=icon;return false;
        }
    }
    // The game adds a selection to both the preview and the committed character.
    // Only a real roster member may change the shared inventory.
    [HarmonyPatch(typeof(FeatureCollection), nameof(FeatureCollection.Add))]
    internal static class TerminatorRequisition
    {
        static void Postfix(FeatureCollection __instance, BlueprintFeature blueprint, Feature __result)
        {
            if (__result == null || blueprint == null || blueprint.AssetGuid != "8678df18a10659a591064dae11a1b86a") return;
            try { IssueKit(__instance.Owner); }
            catch (Exception error) { DeathwatchModMain.LogError("[Terminator] Could not issue equipment", error); }
        }

        internal static void IssueKit(BaseUnitEntity unit,bool helmetOnly=false)
        {
            var player = Game.Instance?.Player;
            if (player == null || unit == null || !player.AllCharacters.Any(member => ReferenceEquals(member, unit))) return;
            var data = TerminatorUpgrade.Data;
            if (data.receipts == null || !TerminatorUpgrade.Astartes(unit) ||
                unit.Progression.CharacterLevel < data.minimumLevel || !TerminatorUpgrade.HasHonours(unit)) return;
            // On a pre-Strike save the equipped item still references its older
            // list of granted facts. Reapply through the owner item so changing
            // armour removes the ability normally. Never award an extra suit.
            if (helmetOnly && TerminatorUpgrade.Wearing(unit) && !string.IsNullOrEmpty(data.teleport) &&
                !unit.Abilities.RawFacts.Any(a => a.Blueprint.AssetGuid == data.teleport))
            {
                var worn = unit.Body.Armor.MaybeItem;
                if (worn?.Wielder == unit)
                {
                    worn.ReapplyFactsForWielder();
                    DeathwatchModMain.Log("[Terminator] Refreshed equipped suit for Teleport Strike.");
                }
            }
            string suit = data.defaultArmour; // new awards use the chosen chapter
            foreach (var feature in unit.Progression.Features)
            {
                if (data.chapters.TryGetValue(TerminatorUpgrade.Id(feature.Blueprint), out var match))
                {
                    suit = match;
                    break;
                }
            }
            // Keep the old shield and its receipt resolvable for existing saves.
            // Only ranged and melee items belong in the Honours reward.
            var weapons = data.weapons.Where(pair => pair.Value.kind == "ranged" || pair.Value.kind == "melee");
            var ids = helmetOnly ? new[] {data.helmet} : new[] { suit, data.helmet }.Concat(weapons.Select(pair => pair.Key));
            foreach (var id in ids.Where(i=>!string.IsNullOrEmpty(i)))
            {
                var receiptKey = id == suit ? "armour" : id;
                var receipt = ResourcesLibrary.BlueprintsCache.Load(data.receipts[receiptKey]) as BlueprintFeature;
                if (receipt == null) throw new InvalidDataException("Missing equipment receipt " + receiptKey);
                if (unit.Facts.Contains(receipt)) continue;
                var item = ResourcesLibrary.BlueprintsCache.Load(id) as BlueprintItem;
                if (item == null) throw new InvalidDataException("Missing equipment " + id);
                if (unit.Inventory.Add(item) == null) throw new InvalidOperationException("Inventory rejected " + item.name);
                unit.Progression.Features.Add(receipt);
                DeathwatchModMain.Log("[Terminator] Issued " + item.name + " to " + unit.CharacterName);
            }
        }
    }
}
