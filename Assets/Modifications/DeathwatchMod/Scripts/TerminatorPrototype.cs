// The Terminator suit uses a dedicated rig loaded from its own Unity bundle.
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Code.Visual.Animation;
using HarmonyLib;
using UnityEngine;
using Kingmaker.Blueprints;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.View.Animation;
using Kingmaker.Visual.CharacterSystem;
using Kingmaker.Visual.Animation;
using Kingmaker.Visual.Animation.Actions;
using Kingmaker.Visual.Animation.Events;
using Kingmaker.Visual.Animation.Kingmaker;
using Kingmaker.Visual.Animation.Kingmaker.Actions;
using Kingmaker.View.Equipment;
using Kingmaker.Items;
using Kingmaker.Visual.Particles;
using Kingmaker.Visual.Particles.Blueprints;

namespace DeathwatchMod
{
    // Only created for the Terminator rig. RT uses Run for an ordinary click in
    // exploration. The layer sets navigation speed. Match the active playable
    // to the resulting motion after RT resets its speed each update.
    internal sealed class TerminatorLocomotion : WarhammerUnitAnimationActionLocoMotion
    {
        internal AnimationClipWrapper Step, Advance, Rush;
        public override IEnumerable<AnimationClipWrapper> ClipWrappers => base.ClipWrappers.Concat(new[]{Rush}).Where(x=>x!=null);
        public override void OnUpdate(UnitAnimationActionHandle handle,float deltaTime)
        {
            float previousSpeed=handle.Manager.NewSpeed;
            base.OnUpdate(handle,deltaTime);
            var playback=handle.ActiveAnimation;
            if(playback==null || handle.Manager.NewSpeed<=0f)return;
            var clip=playback.GetActiveClip();
            // Mid-stance boot velocities measured on the finished 0.98 scale rig.
            float strideSpeed;
            if(clip==Rush.AnimationClip)
            {
                // Direct movement overrides the agent's speed after preparing
                // the cast. Movable.CurrentSpeedMps still reports the normal run.
                var speedOverride=(handle.Unit as Kingmaker.View.UnitEntityView)?.AgentASP?.MaxSpeedOverride;
                if(speedOverride>0f)playback.SetSpeed(Mathf.Clamp(speedOverride.Value/7.41f,.45f,1.65f));
                return;
            }
            if(clip==Step.AnimationClip)strideSpeed=1.88f;
            else if(clip==NonCombatWalk.Walking.AnimationClip)strideSpeed=2.42f;
            else if(clip==Advance.AnimationClip)strideSpeed=4.32f;
            else return;
            float maxRate=1.65f;
            var agent=handle.Unit?.AgentASP;
            bool exploring=!handle.Manager.IsInCombat && agent?.Path!=null && !agent.IsCharging;
            if(exploring && clip==Advance.AnimationClip)
            {
                // RT's companions have separate acceleration and braking clips.
                // Ease our continuous stride on the individual actor instead.
                float cruise=handle.Manager.WalkSpeedType==WalkSpeedType.Sprint
                    ? NonCombatWalk.SprintSpeed : NonCombatWalk.RunSpeed;
                float walk=NonCombatWalk.WalkingSpeed;
                float accelerating=Mathf.MoveTowards(Mathf.Max(walk,previousSpeed),cruise,16f*deltaTime);
                float braking=Mathf.Lerp(walk,cruise,agent.RemainingDistance/3f);
                handle.Manager.NewSpeed=Mathf.Min(accelerating,braking);
                maxRate=NonCombatWalk.SprintSpeed/strideSpeed;
            }
            // The agent can slow for corners even with the same run command.
            float speed=exploring && agent.Speed>.01f ? agent.Speed
                : handle.Unit?.Data?.Movable?.CurrentSpeedMps ?? handle.Manager.NewSpeed;
            if(speed>.01f)playback.SetSpeed(Mathf.Clamp(speed/strideSpeed,.45f,maxRate));
        }
    }

    // Select the rush only on an actual charge. Never change the shared style
    // table, the movement speed used for pathfinding or another actor's clip.
    [HarmonyPatch(typeof(WarhammerUnitAnimationActionLocoMotion),"SelectClip")]
    internal static class TerminatorRush
    {
        static void Postfix(WarhammerUnitAnimationActionLocoMotion __instance, UnitAnimationActionHandle __0, ref AnimationClipWrapper __result)
        {
            if (!(__instance is TerminatorLocomotion loco) || (__result!=loco.Advance && __result!=loco.Step)) return;
            // The animation can be selected before MoveAlongPath sets IsCharging.
            var view=__0.Unit as Kingmaker.View.UnitEntityView;
            var unit=view?.EntityData as BaseUnitEntity;
            var ability=(unit?.Commands?.Current as Kingmaker.UnitLogic.Commands.UnitUseAbility)?.Ability?.Blueprint ?? __0.Spell;
            if (view?.AgentASP?.IsCharging == true ||
                ability?.GetComponent<Kingmaker.UnitLogic.Abilities.Components.AbilityCustomDirectMovement>()?.IsCharge == true)
                __result=loco.Rush;
        }
    }

    internal static class TerminatorPrototype
    {
        internal static Animator Rig;
        internal static Skeleton NativeSkeleton;
        internal static AnimationSet NativeSet;
        internal const float SuitScale=.98f;
        internal static BakedCharacter Baked;
        internal static AssetBundle Bundle;
        static Mesh body, helmet;
        static Material material;
        static string[] names;
        static bool failed; static Character donor;
        [Serializable] class RigData { public string[] names; }
        internal static bool IsNative(Character c) => c != null && Rig != null && (c.AnimatorPrefab == Rig || (NativeSkeleton != null && c.Skeleton == NativeSkeleton));
        internal static T Asset<T>(string filename) where T:UnityEngine.Object
        {
            var a=Bundle.LoadAsset<T>("assets/native/"+filename);
            if(a==null)throw new InvalidOperationException("Missing Terminator asset: "+filename);
            return a;
        }
        internal static Character CreateDonor(Character original)
        {
            if(donor!=null)return donor; if(failed)return original;
            string path=Path.Combine(DeathwatchModMain.Modification.Path,"TerminatorPrototype","terminator-native.bundle");
            if(!File.Exists(path))return original;
            try
            {
                Bundle=AssetBundle.LoadFromFile(path);if(!Bundle)throw new InvalidOperationException("Could not load native bundle");
                Rig=Asset<GameObject>("native-rig.prefab").GetComponent<Animator>();
                names=Newtonsoft.Json.JsonConvert.DeserializeObject<RigData>(Asset<TextAsset>("rig.json").text).names;
                body=Asset<Mesh>("native-body.asset");helmet=Asset<Mesh>("native-helmet.asset");
                var setup=CharacterBonesSetup.Instance;
                foreach(var n in Rig.GetComponentsInChildren<Transform>(true).Select(t=>t.name))
                    if(!setup.KnownTransformNames.Contains(n))setup.KnownTransformNames.Add(n);
                AccessTools.Field(typeof(CharacterBonesSetup),"m_NameToIndex").SetValue(setup,null);
                NativeSet=BuildAnimations();
                NativeSkeleton=UnityEngine.Object.Instantiate(original.Skeleton);
                NativeSkeleton.name="DW_Terminator_NativeSkeleton";
                NativeSkeleton.Bones=Rig.GetComponentsInChildren<Transform>(true).Select(t=>new Skeleton.Bone{Name=t.name,Scale=Vector3.one,IgnoreIfCharacterContainsEE=new List<EquipmentEntity>()}).ToList();
                NativeSkeleton.AnimationSetOverride=NativeSet;
                AccessTools.Field(typeof(Skeleton),"m_BonesByName").SetValue(NativeSkeleton,null);
                Baked=ScriptableObject.CreateInstance<BakedCharacter>();Baked.name="DW_Terminator_BakedSentinel";
                // Geometry is attached after OnStart, which otherwise destroys prefab renderers.
                Baked.RendererDescriptions=new List<BakedCharacter.RendererDescription>();
                var go=new GameObject("DW_Terminator_Donor");go.SetActive(false);UnityEngine.Object.DontDestroyOnLoad(go);
                var result=go.AddComponent<Character>();result.AnimatorPrefab=Rig;result.Skeleton=NativeSkeleton;
                result.AnimationSet=NativeSet;result.OverrideAnimationSet=NativeSet;result.AtlasData=original.AtlasData;
                DeathwatchModMain.Log("[TerminatorPrototype] Native assets ready; display scale "+SuitScale+"; "+names.Length+" bones; custom attack, action and gait curves.");
                donor=result;return result;
            }
            catch(Exception e){failed=true;Rig=null;DeathwatchModMain.LogError("[TerminatorPrototype] Asset setup failed",e);return original;}
        }
        static AnimationClipWrapper Wrap(string clip,float act=-1)
        {
            var w=ScriptableObject.CreateInstance<AnimationClipWrapper>();w.name="DW_Terminator_"+clip;
            w.AnimationClip=Asset<AnimationClip>(clip+".anim");
            w.EventTracks=new List<AnimationClipEventTrack>();
            if(act>=0)
            {
                var t=ScriptableObject.CreateInstance<AnimationClipEventTrack>();t.Events=new List<AnimationClipEvent>();
                if((clip=="dw_cut" || clip=="dw_cleave") || clip=="dw_attack_hammer" || clip=="default_attack_L")
                {
                    // The off-hand ability callback posts no swing for these imported
                    // actions. Attach the game's one-shot melee layer to our new wrapper.
                    // Leave the item-specific hit and impact effects to the game.
                    string swing=(clip=="dw_cut" || clip=="dw_cleave")?"WP_M_SharpLayer_Attack_Play":"WP_M_BluntLayer_Attack_Play";
                    t.Events.Add(new AnimationClipEventSound(act-.13f,false,swing,null,1f));
                }
                t.Events.Add(new AnimationClipEventAct(act));w.EventTracks.Add(t);
            }
            return w;
        }
        static T Action<T>() where T:UnitAnimationAction
        {
            var a=ScriptableObject.CreateInstance<T>();a.name="DW_Terminator_"+typeof(T).Name;
            a.AvatarMasks=new List<AvatarMask>();a.UseEmptyAvatarMask=true;a.TransitionIn=.12f;a.TransitionOut=.15f;
            return a;
        }
        static WarhammerUnitAnimationActionLocoMotion.WalkingStyleLayer CombatGait(AnimationClipWrapper walk,AnimationClipWrapper run) => new WarhammerUnitAnimationActionLocoMotion.WalkingStyleLayer{Walking=walk,WalkingSpeed=1.5f,Run=run,RunSpeed=3f,Sprint=run,SprintSpeed=4.5f,Crouch=walk,CrouchSpeed=1.2f};
        static AnimationSet BuildAnimations()
        {
            var s=ScriptableObject.CreateInstance<AnimationSet>();s.name="DW_Terminator_NativeAnimations";
            var idle=Wrap("default_idle");var combat=Wrap("hostile_idle");var charge=Wrap("default_charge_F");
            var loco=Action<TerminatorLocomotion>();
            loco.Step=Wrap("dw_step"); loco.Advance=Wrap("dw_advance"); loco.Rush=charge;
            loco.NonCombatIdle=idle;
            // Match the party's long-distance pace. Start the longer stride
            // with both boots down and keep its wrapper separate from Charge.
            var walk=Wrap("default_combat_F");
            var run=Wrap("dw_advance");
            loco.NonCombatWalk=new WarhammerUnitAnimationActionLocoMotion.WalkingStyleLayer{
                Walking=walk,WalkingSpeed=2f,Crouch=walk,CrouchSpeed=2f,
                Run=run,RunSpeed=7f,Sprint=run,SprintSpeed=9f};
            loco.CombatIdle=new List<WarhammerUnitAnimationActionLocoMotion.WeaponStyleIdleLayer>();
            loco.CombatWalk=new List<WarhammerUnitAnimationActionLocoMotion.WeaponStyleWalkingLayer>();
            foreach(WeaponAnimationStyle st in Enum.GetValues(typeof(WeaponAnimationStyle)))
            {
                loco.CombatIdle.Add(new WarhammerUnitAnimationActionLocoMotion.WeaponStyleIdleLayer{Style=st,Wrapper=combat});
                // Start at double support and let the game's crossfade plant the last step.
                // The second composition must be phase-identical on mixed loadouts.
                foreach (var off in new[]{false,true})
                    loco.CombatWalk.Add(new WarhammerUnitAnimationActionLocoMotion.WeaponStyleWalkingLayer{
                        Style=st,IsOffHand=off,WalkingStyleLayer=CombatGait(loco.Step,loco.Advance)});
            }
            s.AddAction(loco);s.StartupAction=loco;
            foreach(bool main in new[]{true,false})
            {
                var a=Action<WarhammerUnitAnimationActionHandAttack>();a.IsMainHand=main;a.ExecutionMode=ExecutionMode.Sequenced;
                // These style keys are private to this set and this handle.
                WarhammerUnitAnimationActionHandAttack.ClipSettings Slot(string name,float cue=-1f)
                    => new WarhammerUnitAnimationActionHandAttack.ClipSettings{ClipWrapper=Wrap(name,cue)};
                var hit=main?Slot("dw_bolt",.09f):Slot("default_attack_L",.36f);
                var burst=main?Slot("dw_salvo",.09f):null;
                var stream=main?Slot("dw_stream",.30f):null;
                var spray=main?Slot("dw_spray",.30f):null;
                var sword=main?null:Slot("dw_cut",.458f);
                var cleave=main?null:Slot("dw_cleave",.458f);
                var hammer=main?null:Slot("dw_attack_hammer",.69f);
                var raise=Slot(main?"dw_ready":"dw_draw");
                var lower=Slot(main?"dw_recover":"dw_stow");
                var hold=Slot("dw_draw");
                foreach(WeaponAnimationStyle st in Enum.GetValues(typeof(WeaponAnimationStyle)))
                {
                    var settings=new WarhammerUnitAnimationActionHandAttack.WeaponStyleSettings{Style=st};
                    foreach(var v in new[]{settings.Single,settings.Burst})
                    {
                        var strike=main ? (st==WeaponAnimationStyle.BrutalOneHanded?stream:
                            st==WeaponAnimationStyle.TwoHandedHammer?spray:
                            st==WeaponAnimationStyle.OneHandedHammer||v==settings.Burst?burst:hit)
                            : (st==WeaponAnimationStyle.BrutalOneHanded?sword:st==WeaponAnimationStyle.Fist?cleave:
                               st==WeaponAnimationStyle.TwoHandedHammer||st==WeaponAnimationStyle.Shield?hammer:hit);
                        var continuous=strike==stream || strike==spray;
                        var ready=continuous?hold:raise;
                        var unready=continuous?hold:lower;
                        v.Ready.Add(ready);v.Unready.Add(unready);
                        foreach(var field in typeof(WarhammerUnitAnimationActionHandAttack.AttackVariantSettings).GetFields())
                            if(field.FieldType==typeof(List<WarhammerUnitAnimationActionHandAttack.ClipSettings>)&&field.Name!="Ready"&&field.Name!="Unready")
                                ((List<WarhammerUnitAnimationActionHandAttack.ClipSettings>)field.GetValue(v)).Add(strike);
                    }
                    a.Settings.Add(settings);
                }
                s.AddAction(a);
            }
            // The exported stagger starts mid-stride. A late walk or charge
            // interrupt can put a boot below the IK limit. Brace on hit instead.
            var hitAction=Action<UnitAnimationActionSimple>();hitAction.ClipWrapper=Wrap("dw_brace");s.AddAction(hitAction);
            // A distinct planted reload keeps the game-owned ammo/AP callback.
            var reload=Action<UnitAnimationActionReload>();AccessTools.Field(typeof(UnitAnimationActionReload),"m_DefaultClip").SetValue(reload,Wrap("dw_reload",.48f));s.AddAction(reload);
            var death=Action<UnitAnimationActionDeath>();
            foreach(var field in typeof(UnitAnimationActionDeath).GetFields())
                if(field.FieldType==typeof(UnitAnimationActionDeath.AnimationContainer))field.SetValue(death,new UnitAnimationActionDeath.AnimationContainer{DeathAnimation=Wrap("reaction_F_00_00_pt1_KD"),LyingAnimation=Wrap("reaction_KDb_idle")});
            s.AddAction(death);
            var prone=Action<UnitAnimationActionProne>();
            foreach(var pair in new[]{new[]{"m_Falling","reaction_F_00_00_pt1_KD"},new[]{"m_DyingWhileProne","reaction_KDb_idle"},new[]{"m_Dead","reaction_KDb_idle"},new[]{"m_Unconscious","reaction_KDb_idle"},new[]{"m_StandUpInIdle","reaction_KDb_TOidle"}})
                AccessTools.Field(typeof(UnitAnimationActionProne),pair[0]).SetValue(prone,Wrap(pair[1]));
            s.AddAction(prone);
            foreach(var type in new[]{UnitAnimationType.MainHandEquip,UnitAnimationType.MainHandUnequip,UnitAnimationType.OffHandEquip,UnitAnimationType.OffHandUnequip})
            {var a=Action<TerminatorEquipAction>();a.Kind=type;a.Clip=Wrap(type==UnitAnimationType.MainHandEquip||type==UnitAnimationType.OffHandEquip?"dw_draw":"dw_stow",.25f);s.AddAction(a);}
            foreach(var type in new[]{UnitAnimationType.Interact,UnitAnimationType.CastSpell,UnitAnimationType.PsyAttack,UnitAnimationType.Parry,UnitAnimationType.Dodge})
            { var a=Action<UnitAnimationActionSimple>();a.OverrideUnitAnimationType(type);a.ClipWrapper=Wrap(type==UnitAnimationType.Parry?"dw_parry":
                type==UnitAnimationType.Dodge?"dw_evade":type==UnitAnimationType.Interact?"dw_interact":"dw_invoke",.3f);s.AddAction(a); }
            return s;
        }
        static Material MakeMaterial()
        {
            // Reuse the game's character shader so lights, selection and shadows follow RT.
            var original=ResourcesLibrary.TryGetResource<GameObject>(MarineDoll.MarineAvatar_Guid,true,true).GetComponentInChildren<Character>(true);
            Material source=original.BakedCharacter?.RendererDescriptions?.FirstOrDefault()?.Material;
            if(source==null)source=original.GetComponentsInChildren<Renderer>(true).Select(r=>r.sharedMaterial).FirstOrDefault(m=>m!=null);
            if(source==null)throw new InvalidOperationException("Marine material donor unavailable");
            var m=new Material(source){name="DW_Terminator_Deathwatch"};
            foreach(var key in new[]{"_BaseMap","_BaseColorMap","_MainTex"})if(m.HasProperty(key))m.SetTexture(key,Asset<Texture2D>("deathwatch-base.png"));
            foreach(var key in new[]{"_BumpMap","_NormalMap"})if(m.HasProperty(key))m.SetTexture(key,Asset<Texture2D>("deathwatch-normal.png"));
            m.EnableKeyword("_NORMALMAP");m.EnableKeyword("_MASKSMAP");
            foreach(var key in new[]{"_BaseColor","_Color"})if(m.HasProperty(key))m.SetColor(key,Color.white);
            if(m.HasProperty("_Metallic"))m.SetFloat("_Metallic",1f);
            if(m.HasProperty("_Smoothness"))m.SetFloat("_Smoothness",.4f);
            if(m.HasProperty("_Roughness"))m.SetFloat("_Roughness",1f);
            if(m.HasProperty("_MasksMap"))m.SetTexture("_MasksMap",Asset<Texture2D>("deathwatch-rt-masks.png"));
            foreach(var key in new[]{"_AdditionalAlbedoMap","_EmissionMap"})if(m.HasProperty(key))m.SetTexture(key,null);
            if(m.HasProperty("_BumpScale"))m.SetFloat("_BumpScale",1f);
            m.EnableKeyword("_EMISSION");m.DisableKeyword("_EMISSIONMAP");
            if(m.HasProperty("_Emission"))m.SetFloat("_Emission",1f);
            if(m.HasProperty("_EmissionColorFactor"))m.SetFloat("_EmissionColorFactor",0f);
            if(m.HasProperty("_EmissionColorScale"))m.SetFloat("_EmissionColorScale",3f);
            DeathwatchModMain.Log("[TerminatorPrototype] Material shader="+m.shader.name+" textures="+string.Join(",",m.GetTexturePropertyNames()));
            return m;
        }
        internal static void Attach(Character c)
        {
            if(!IsNative(c)||c.Animator==null)return;
            if(c.Renderers.Any(r=>r!=null&&r.name=="DW_TerminatorBody"))return;
            try
            {
                // Scale only the instantiated suit skeleton, about its floor origin.
                // Never scale the unit view, shared prefab, or inventory camera.
                var rig=c.Animator.transform;
                var sign=rig.localScale.x<0 ? -1f : 1f;
                rig.localScale=new Vector3(sign,1f,1f)*SuitScale;
                if(material==null)material=MakeMaterial();
                var map=c.Animator.GetComponentsInChildren<Transform>(true).GroupBy(t=>t.name).ToDictionary(g=>g.Key,g=>g.First());
                var bones=names.Select(n=>map[n]).ToArray();
                foreach(var entry in new[]{new KeyValuePair<string,Mesh>("DW_TerminatorBody",body),new KeyValuePair<string,Mesh>("DW_TerminatorHelmet",helmet)})
                {
                    var go=new GameObject(entry.Key);go.layer=c.gameObject.layer;go.transform.SetParent(c.transform,false);
                    var r=go.AddComponent<SkinnedMeshRenderer>();r.sharedMesh=entry.Value;r.sharedMaterial=material;r.bones=bones;r.rootBone=map["root_JNT"];r.updateWhenOffscreen=true;r.quality=SkinQuality.Bone4;
                    r.localBounds=new Bounds(new Vector3(0,1.4f,0),new Vector3(4.5f,4,4.5f));c.Renderers.Add(r);
                }
                var wardrobe=c.GetComponent<TerminatorWardrobe>()??c.gameObject.AddComponent<TerminatorWardrobe>();
                wardrobe.Bind(c,bones,map["root_JNT"],material);
                try
                {
                    var contact=c.GetComponent<TerminatorFootContact>()??c.gameObject.AddComponent<TerminatorFootContact>();
                    contact.Bind(c,c.Renderers.First(r=>r!=null && r.name=="DW_TerminatorBody"));
                }
                catch(Exception ex){DeathwatchModMain.LogError("[Terminator] Foot contact unavailable",ex);}
                c.AnimationManager.AnimationSet=NativeSet;
                c.SetUpCharacterRenderingLayerMask();
                DeathwatchModMain.Log("[TerminatorPrototype] Attached native body and equipment to "+c.name);
            }
            catch(Exception e){DeathwatchModMain.LogError("[TerminatorPrototype] Attach failed",e);}
        }
    }
    // Reuse the armour skeleton for the currently active set. Each renderer lives
    // on the actual character or its inventory doll. The two share only materials.
    public sealed class TerminatorWardrobe : MonoBehaviour
    {
        static readonly System.Reflection.FieldInfo Source = AccessTools.Field(typeof(Character),"m_SourceUnit");
        static readonly Dictionary<string,Material> Finishes = new Dictionary<string,Material>();
        readonly Dictionary<string,SkinnedMeshRenderer> pieces = new Dictionary<string,SkinnedMeshRenderer>();
        Character avatar;
        BaseUnitEntity owner;
        Material bodyMaterial;
        Transform[] bones;
        Transform root;
        object primary,secondary,suit;
        bool dirty;
        internal static void SetOwner(Character avatar, BaseUnitEntity unit)
        {
            var w=avatar.GetComponent<TerminatorWardrobe>()??avatar.gameObject.AddComponent<TerminatorWardrobe>();
            w.owner=unit;w.dirty=true;
        }
        internal void Bind(Character c, Transform[] skeleton, Transform rootBone, Material mat)
        {
            avatar=c;bones=skeleton;root=rootBone;bodyMaterial=mat;dirty=true;
            if(owner==null)owner=Source?.GetValue(c) as BaseUnitEntity;
            if(owner==null)owner=c.GetComponentInParent<Kingmaker.View.UnitEntityView>()?.EntityData;
            if(owner==null)DeathwatchModMain.Log("[Terminator] Waiting for character owner on "+c.name);
            try { PrepareGrip(skeleton); }
            catch(Exception ex){ digits=null;DeathwatchModMain.LogError("[Terminator] Finger pose unavailable",ex); }
            LateUpdate();
        }
        static Texture2D BloodAngelsAlbedo()
        {
            // Same base pauldron as Deathwatch power armour. Keep the texture in the
            // game and sample its UV area directly. Other chapters use badge overrides.
            var entity=ResourcesLibrary.TryGetResource<EquipmentEntity>("a6b3fde39450d1045896d92fe76fc489",true,true);
            if(entity==null)return null;
            foreach(var part in entity.BodyParts)
            {
                if(part.Textures==null)continue;
                foreach(var desc in part.Textures)
                {
                    var t=desc?.DiffuseTexture;
                    if(t==null && desc!=null && desc.Channel==CharacterTextureChannel.Diffuse)t=desc.ActiveTexture;
                    if(t==null)continue;
                    DeathwatchModMain.Log("[Terminator] Blood Angels base material "+part.Type+" "+t.name+" "+t.width+"x"+t.height);
                    return t;
                }
            }
            return null;
        }
        // The native hull is shared. Only the paint field, placement of the
        // crest and direction of the shallow relief are chapter-specific.
        static void BadgeSettings(string chapter,out Vector4 placement,out Color field)
        {
            Color32 tint;
            switch(chapter)
            {
                case "Deathwatch": placement=new Vector4(205,235,330,1);tint=new Color32(38,40,43,255);break;
                case "BlackTemplars": placement=new Vector4(204,234,304,-1);tint=new Color32(164,160,151,255);break;
                case "BloodAngels": placement=new Vector4(205,235,350,-1);tint=new Color32(158,25,27,255);break;
                case "DarkAngels": placement=new Vector4(205,235,354,1);tint=new Color32(27,89,44,255);break;
                case "ImperialFists": placement=new Vector4(205,235,302,1);tint=new Color32(223,175,14,255);break;
                case "IronHands": placement=new Vector4(205,235,315,1);tint=new Color32(34,34,37,255);break;
                case "RavenGuard": placement=new Vector4(205,235,320,1);tint=new Color32(31,32,35,255);break;
                case "Salamanders": placement=new Vector4(207,235,346,1);tint=new Color32(28,31,30,255);break;
                case "SpaceWolves": placement=new Vector4(196,235,333,-1);tint=new Color32(161,25,27,255);break;
                case "Ultramarines": placement=new Vector4(205,233,313,1);tint=new Color32(29,62,130,255);break;
                case "WhiteScars": placement=new Vector4(205,235,352,-1);tint=new Color32(178,176,168,255);break;
                default:throw new ArgumentException("No heraldry for "+chapter);
            }
            field=QualitySettings.activeColorSpace==ColorSpace.Linear?((Color)tint).linear:(Color)tint;
        }
        static Texture2D BakeLayer(Material pass,Texture source,bool normal)
        {
            const int width=1024,height=640;
            var previous=RenderTexture.active;
            var destination=RenderTexture.GetTemporary(width,height,0,RenderTextureFormat.ARGB32,normal?RenderTextureReadWrite.Linear:RenderTextureReadWrite.sRGB);
            bool oldWrite=GL.sRGBWrite;
            try
            {
                pass.SetFloat("_Bump",normal?1:0);
                GL.sRGBWrite=!normal && QualitySettings.activeColorSpace==ColorSpace.Linear;
                Graphics.Blit(source,destination,pass,0);
                RenderTexture.active=destination;
                var result=new Texture2D(width,height,TextureFormat.RGBA32,true,normal);
                result.ReadPixels(new Rect(0,0,width,height),0,0,false);
                result.wrapMode=TextureWrapMode.Clamp;result.filterMode=FilterMode.Trilinear;result.anisoLevel=4;
                result.Apply(true,true);
                return result;
            }
            finally
            {
                GL.sRGBWrite=oldWrite;
                RenderTexture.active=previous;
                RenderTexture.ReleaseTemporary(destination);
            }
        }
        static void PaintPlate(Material coat,string chapter,Texture2D source)
        {
            var shader=TerminatorPrototype.Asset<Shader>("terminatorheraldry.shader");
            if(!shader.isSupported)throw new InvalidOperationException("Unsupported Terminator heraldry shader");
            var pass=new Material(shader);
            try
            {
                BadgeSettings(chapter,out var placement,out var field);
                float palette=chapter=="Deathwatch"?5:chapter=="SpaceWolves"?3:chapter=="WhiteScars"?4:chapter=="ImperialFists"?2:
                    chapter=="BlackTemplars"||chapter=="BloodAngels"?1:0;
                pass.SetFloat("_Palette",palette);
                pass.SetTexture("_Boundary",TerminatorPrototype.Asset<Texture2D>("chapter-boundary-data.png"));
                // Shrink the original badge into the laurel ring without
                // shifting its horizontal datum or changing the pad geometry.
                placement.z*=1.34f;
                pass.SetVector("_Badge",placement);
                pass.SetVector("_Field",field);
                Vector4 tile=new Vector4(0,0,1,1);
                if(chapter=="BloodAngels")
                {
                    tile=new Vector4(.33769774f,.34400010f,.30619901f,.20488256f);
                    if(source.width*460==source.height*780)
                        tile=new Vector4((tile.x*2048-685)/780,(tile.y*2048-673)/460,tile.z*2048/780,tile.w*2048/460);
                }
                pass.SetVector("_Atlas",tile);
                var enamel=BakeLayer(pass,source,false);var relief=BakeLayer(pass,source,true);
                enamel.name="DW_"+chapter+"_paint";relief.name="DW_"+chapter+"_relief";
                foreach(var k in new[]{"_BaseMap","_BaseColorMap","_MainTex"})if(coat.HasProperty(k))coat.SetTexture(k,enamel);
                foreach(var k in new[]{"_BumpMap","_NormalMap"})if(coat.HasProperty(k))coat.SetTexture(k,relief);
                coat.EnableKeyword("_NORMALMAP");
                if(coat.HasProperty("_Metallic"))coat.SetFloat("_Metallic",.34f);
                if(coat.HasProperty("_Smoothness"))coat.SetFloat("_Smoothness",.37f);
                DeathwatchModMain.Log("[Terminator] Painted native shoulder for "+chapter);
            }
            finally { UnityEngine.Object.Destroy(pass); }
        }
        Material Finish(string texture)
        {
            if(texture==null)return bodyMaterial;
            if(Finishes.TryGetValue(texture,out var existing) && existing!=null)return existing;
            var m=new Material(bodyMaterial){name="DW_Terminator_"+texture};
            // The unmarked suit gets the Watch seal, with no borrowed chapter badge.
            var albedo=texture=="Deathwatch"?Texture2D.whiteTexture:texture=="BloodAngels"?BloodAngelsAlbedo():TerminatorPrototype.Asset<Texture2D>("chapter-"+texture.ToLowerInvariant()+"-base.png");
            if(albedo==null){UnityEngine.Object.Destroy(m);return bodyMaterial;}
            foreach(var key in new[]{"_BaseMap","_BaseColorMap","_MainTex"})if(m.HasProperty(key))m.SetTexture(key,albedo);
            // These atlases use independent UVs. The body maps would project the
            // chest details and lens emission onto the shoulder and weapons.
            foreach(var key in new[]{"_BumpMap","_NormalMap","_MasksMap","_EmissionMap"})if(m.HasProperty(key))m.SetTexture(key,null);
            foreach(var key in new[]{"_NORMALMAP","_MASKSMAP","_EMISSION","_EMISSIONMAP"})m.DisableKeyword(key);
            if(m.HasProperty("_Emission"))m.SetFloat("_Emission",0);
            if(m.HasProperty("_Metallic"))m.SetFloat("_Metallic",.48f);
            if(texture!="Captain")
            {
                try { PaintPlate(m,texture,albedo); }
                catch(Exception error)
                {
                    UnityEngine.Object.Destroy(m);
                    DeathwatchModMain.LogError("[Terminator] Cannot draw heraldry for "+texture,error);
                    return bodyMaterial;
                }
            }
            Finishes[texture]=m;
            return m;
        }
        void Enable(string name,string mesh,string texture=null)
        {
            if(!pieces.TryGetValue(name,out var r)||r==null)
            {
                var model=TerminatorPrototype.Asset<Mesh>("native-"+mesh+".asset");
                var go=new GameObject("DW_Terminator"+name);go.layer=avatar.gameObject.layer;go.transform.SetParent(avatar.transform,false);
                r=go.AddComponent<SkinnedMeshRenderer>();r.sharedMesh=model;r.bones=bones;r.rootBone=root;r.updateWhenOffscreen=true;r.quality=SkinQuality.Bone4;
                r.localBounds=new Bounds(new Vector3(0,1.4f,0),new Vector3(5,5,5));avatar.Renderers.Add(r);
                pieces[name]=r;
            }
            r.sharedMaterial=Finish(texture);
            // The inventory camera culls the world layers. Later weapon swaps
            // occur after UpdateAvatarRenderers assigned the doll's layer.
            var torso=avatar.Renderers.FirstOrDefault(x=>x!=null&&x.name=="DW_TerminatorBody");
            if(torso!=null){r.gameObject.layer=torso.gameObject.layer;r.renderingLayerMask=torso.renderingLayerMask;}
            r.gameObject.SetActive(true);r.enabled=true;
        }
        void Weapon(Kingmaker.Blueprints.BlueprintScriptableObject item)
        {
            if(!TerminatorUpgrade.Data.weapons.TryGetValue(TerminatorUpgrade.Id(item),out var def))return;
            // Native left hand already includes the moving power gauntlet.
            if(def.key!="PowerFist")Enable(def.key,def.mesh,def.hand=="secondary"?"Captain":null);
        }
        // Lock just the fingers around the shared left-hand socket. Animations
        // still drive both the wrist and the forearm. Save the last animated
        // values so the gauntlet can open cleanly even when time is paused.
        Transform[] digits;
        Quaternion[] held, released;
        bool gripping;
        void PrepareGrip(Transform[] all)
        {
            var pose=Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string,float[]>>(
                File.ReadAllText(Path.Combine(TerminatorUpgrade.Root,"grasp.json")));
            var map=all.GroupBy(b=>b.name).ToDictionary(g=>g.Key,g=>g.First());
            digits=new Transform[pose.Count];held=new Quaternion[pose.Count];released=new Quaternion[pose.Count];
            int n=0;
            foreach(var pair in pose)
            {
                digits[n]=map[pair.Key];
                var q=pair.Value;
                held[n]=new Quaternion(q[0],q[1],q[2],q[3]);
                n++;
            }
        }
        void ApplyGrip(bool close)
        {
            if(digits==null || (!close&&!gripping))return;
            for(int i=0;i<digits.Length;i++)
            {
                var bone=digits[i];if(bone==null)continue;
                var now=bone.localRotation;
                bool applied=gripping && Mathf.Abs(Quaternion.Dot(now,held[i]))>.999999f;
                if(close)
                {
                    if(!applied)released[i]=now;
                    bone.localRotation=held[i];
                }
                else if(applied)bone.localRotation=released[i];
            }
            gripping=close;
        }
        TerminatorHead head;
        bool melee;
        void LateUpdate()
        {
            if(avatar==null||root==null)return;
            if(owner==null)owner=Source?.GetValue(avatar) as BaseUnitEntity;
            var body=owner?.Body;
            if(body==null)return;
            if(head==null)head=avatar.GetComponent<TerminatorHead>()??avatar.gameObject.AddComponent<TerminatorHead>();
            head.Sync(avatar,owner,bones);
            var a=body.Armor?.MaybeItem?.Blueprint;var p=body.PrimaryHand?.MaybeItem?.Blueprint;var s=body.SecondaryHand?.MaybeItem?.Blueprint;
            bool refresh=dirty||!ReferenceEquals(a,suit)||!ReferenceEquals(primary,p)||!ReferenceEquals(secondary,s);
            if(refresh)
                melee=TerminatorUpgrade.Data.armour.ContainsKey(TerminatorUpgrade.Id(a)) &&
                    TerminatorUpgrade.Data.weapons.TryGetValue(TerminatorUpgrade.Id(s),out var off) &&
                    (off.key=="PowerSword"||off.key=="ThunderHammer");
            ApplyGrip(melee);
            if(!refresh)return;
            dirty=false;suit=a;primary=p;secondary=s;
            try
            {
                foreach(var r in pieces.Values)if(r!=null){r.gameObject.SetActive(false);r.enabled=false;}
                if(!TerminatorUpgrade.Data.armour.TryGetValue(TerminatorUpgrade.Id(a),out var chapter))return;
                if(Finish(chapter)==bodyMaterial)Enable("RightPauldron","right-pauldron");
                else
                {
                    Enable("ChapterPauldron","chapter-pauldron",chapter);
                    Enable("PauldronUnderplate","pauldron-underplate");
                }
                Weapon(p);Weapon(s);avatar.SetUpCharacterRenderingLayerMask();
            }
            catch(Exception ex){DeathwatchModMain.LogError("[Terminator] Gear update failed",ex);}
        }
    }

    public sealed class TerminatorEquipAction:UnitAnimationAction,IUnitAnimationActionHandEquip
    {
        public UnitAnimationType Kind;public AnimationClipWrapper Clip;
        public override UnitAnimationType Type=>Kind;
        public override IEnumerable<AnimationClipWrapper> ClipWrappers{get{yield return Clip;}}
        public float GetDuration(UnitAnimationActionHandle handle)=>Clip.Length;
        public override void OnStart(UnitAnimationActionHandle handle){handle.Manager.CurrentEquipHandle=handle;handle.StartClip(Clip,ClipDurationType.Oneshot);}
        public override void OnFinish(UnitAnimationActionHandle handle){if(handle.Manager.CurrentEquipHandle==handle)handle.Manager.CurrentEquipHandle=null;}
    }
    [HarmonyPatch(typeof(Character),"OnStart")]
    internal static class TerminatorStart
    {
        static void Prefix(Character __instance)
        {
            if(!TerminatorPrototype.IsNative(__instance))return;
            var old=__instance.GetComponentInChildren<Animator>(true);
            if(old!=null&&!old.GetComponentsInChildren<Transform>(true).Any(t=>t.name=="root_JNT"))
            {old.transform.SetParent(null);UnityEngine.Object.Destroy(old.gameObject);}
            __instance.BakedCharacter=TerminatorPrototype.Baked;__instance.OverrideAnimationSet=TerminatorPrototype.NativeSet;__instance.Skeleton=TerminatorPrototype.NativeSkeleton;
        }
        static void Postfix(Character __instance)=>TerminatorPrototype.Attach(__instance);
    }
    // The human FullBodyBipedIK chain is not the native DoW hierarchy. Preserve
    // its authored arm/leg motion rather than initializing a solver with null roots.
    [HarmonyPatch(typeof(IKController),"SetupIkSystem")]
    internal static class TerminatorNativeIK
    {
        static bool Prefix(IKController __instance,Character character)
        {
            if(!TerminatorPrototype.IsNative(character))return true;
            __instance.EnableIK=false;__instance.enabled=false;return false;
        }
    }
    [HarmonyPatch(typeof(Kingmaker.UI.DollRoom.DollCamera),"LookAt")]
    internal static class TerminatorDollFraming
    {
        static void Postfix(Kingmaker.UI.DollRoom.DollCamera __instance,Transform targetTransform,Kingmaker.UI.DollRoom.DollRoomCameraZoomPreset zoomPreset)
        {
            if(targetTransform==null||!TerminatorPrototype.IsNative(targetTransform.GetComponentInParent<Character>()))return;
            __instance.ApplyCameraOffset((zoomPreset?.CameraOffset??Vector3.zero)+__instance.transform.up*.18f-__instance.transform.forward*1.40f);
        }
    }
    [HarmonyPatch(typeof(Character),"BindBakedCharacter")]
    internal static class TerminatorRebind { static void Postfix(Character __instance)=>TerminatorPrototype.Attach(__instance); }
    [HarmonyPatch(typeof(Character),"set_Skeleton")]
    internal static class TerminatorSkeleton {static void Prefix(Character __instance,ref Skeleton value){if(TerminatorPrototype.IsNative(__instance))value=TerminatorPrototype.NativeSkeleton;}}
    [HarmonyPatch(typeof(Character),"RebuildOutfit")]
    internal static class TerminatorOutfit {static bool Prefix(Character __instance)=>!TerminatorPrototype.IsNative(__instance);}
    [HarmonyPatch(typeof(UnitViewHandSlotData),"RecreateModel")]
    internal static class TerminatorWeaponModel
    {
        internal static WeaponParticlesSnapMap NativeFx(Character character, ItemEntityWeapon weapon,
            BlueprintFxLocatorGroup requestedGroup = null, GameObject stockModel = null)
        {
            if (!TerminatorPrototype.IsNative(character) || character.Animator == null || weapon == null) return null;
            var id = weapon.Blueprint.AssetGuid.ToString().Replace("-", "");
            if(!TerminatorUpgrade.Data.weapons.TryGetValue(id,out var definition))return null;
            bool gun=definition.kind=="ranged";
            bool heavy=gun && definition.key!="StormBolter";
            var anchor = character.Animator.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(t => t.name == (heavy ? "R_elbow_JNT" : gun ? "att_R_hand" : "L_powerfist_hand_JNT"));
            if (anchor == null) return null;
            // Own these locators on the animated native bone. The stock weapon can
            // disappear during doll-room/load transitions without invalidating them.
            string name = "DW_Native"+definition.key+"FX";
            var holder = anchor.Find(name);
            bool changed = holder == null;
            if (holder == null)
            {
                var go = new GameObject(name); go.layer = character.gameObject.layer;
                holder = go.transform; holder.SetParent(anchor, false);
                holder.gameObject.AddComponent<WeaponParticlesSnapMap>();
            }
            var map = holder.GetComponent<WeaponParticlesSnapMap>();
            map.Slot = gun ? WeaponParticlesSnapMap.WeaponSlot.PrimaryHand : WeaponParticlesSnapMap.WeaponSlot.SecondaryHand;
            var groups = new HashSet<BlueprintFxLocatorGroup>();
            foreach (var a in weapon.Abilities)
            {
                var g = a.Data.FXSettings?.VisualFXSettings?.ProjectileOrigin;
                if (g != null) groups.Add(g);
            }
            if (requestedGroup != null) groups.Add(requestedGroup);
            if (stockModel != null)
                foreach (var locator in stockModel.GetComponentsInChildren<FxLocator>(true))
                    if (locator.Group != null) groups.Add(locator.Group);
            foreach (var group in groups)
            {
                if (holder.GetComponentsInChildren<FxLocator>(true).Any(l => l.Group == group)) continue;
                bool shell = group.name.IndexOf("shell", StringComparison.OrdinalIgnoreCase) >= 0;
                int count = gun && !heavy && !shell ? 2 : 1;
                for (int i = 0; i < count; i++)
                {
                    var go = new GameObject(group.name + "_" + i); go.layer = character.gameObject.layer;
                    go.transform.SetParent(holder, false);
                    // The elbow's local forward axis points down when the arm rises.
                    // Carry the authored FX transform, including rotation, onto the
                    // private snap map. The hidden stock model is never a parent.
                    string point = !gun ? null : definition.key=="HeavyFlamer" ? "eff_U_hvyflamer"
                        : definition.key=="AssaultCannon" ? (shell ? "eff_assaultcannon/eff_casing_assaultcannon" : "eff_assaultcannon")
                        : shell ? "eff_R_stormbolter/eff_casing_R_stormbolter" : i==0 ? "eff_L_stormbolter" : "eff_R_stormbolter";
                    var emitter = point==null ? null : anchor.Find(point);
                    if (emitter!=null)
                    {
                        var origin=emitter.position;
                        if (definition.key=="HeavyFlamer")
                        {
                            var lower=anchor.Find("eff_D_hvyflamer");
                            if(lower!=null)origin=(origin+lower.position)*.5f;
                        }
                        go.transform.SetPositionAndRotation(origin,emitter.rotation);
                    }
                    else go.transform.localPosition = heavy
                        ? (definition.key=="AssaultCannon" ? new Vector3(-1.994f,-.204f,.166f) : new Vector3(-1.802f,-.181f,-.087f))
                        : !gun ? new Vector3(0, 0, .08f) : shell
                        ? new Vector3(.18f, .23f, .35f) : new Vector3(i == 0 ? -.075f : .07f, .248f, .603f);
                    var locator = go.AddComponent<FxLocator>();
                    AccessTools.Field(typeof(FxLocator), "m_Group").SetValue(locator, group.ToReference<BlueprintFxLocatorGroup.Reference>());
                    locator.Data = new FxBone { Name = go.name, Aliases = new string[0], Rotate = true };
                    locator.particleMap = map;
                }
                changed = true;
            }
            if (changed || !map.Initialized)
            {
                map.Init();
                DeathwatchModMain.Log("[TerminatorPrototype] Native FX map: " + name + "; locators=" + map.Bones.Count);
            }
            return map;
        }
        internal static void PrepareFx(UnitViewHandSlotData hand)
        {
            if (!TerminatorPrototype.IsNative(hand.Character)) return;
            var map = NativeFx(hand.Character, hand.Slot.MaybeWeapon, null, hand.VisualModel);
            if (map != null) hand.Slot.FxSnapMap = map;
        }
        internal static void Postfix(UnitViewHandSlotData __instance)
        {
            if(!TerminatorPrototype.IsNative(__instance.Character))
            {
                MarineShield.Bind(__instance);
                return;
            }
            if(!TerminatorUpgrade.Data.weapons.ContainsKey(TerminatorUpgrade.Id(__instance.Slot?.MaybeItem?.Blueprint)))return;
            foreach(var go in new[]{__instance.VisualModel,__instance.SheathVisualModel})
                if(go!=null)foreach(var r in go.GetComponentsInChildren<Renderer>(true))
                    if(r is MeshRenderer||r is SkinnedMeshRenderer)r.enabled=false;
            PrepareFx(__instance);
        }
    }
    [HarmonyPatch(typeof(UnitViewHandSlotData),"UpdateWeaponEnchantmentFx")]
    internal static class TerminatorWeaponFx
    {static void Postfix(UnitViewHandSlotData __instance)=>TerminatorWeaponModel.PrepareFx(__instance);}
    // Supplement the stock flash and impact with a short, continuous plume.
    // This component is scoped to one private emitter on a Terminator avatar.
    // The ability still owns hit resolution, projectile travel and sound.
    internal sealed class TerminatorPlume : MonoBehaviour
    {
        static Material fire;
        ParticleSystem particles;
        readonly ParticleSystem.Particle[] clouds = new ParticleSystem.Particle[196];
        float age, extent;
        Vector3 aim;
        bool broad;

        internal static void StartOn(Transform emitter, Vector3 destination, bool sweep)
        {
            if(emitter==null || emitter.parent==null || emitter.parent.name!="DW_NativeHeavyFlamerFX") return;
            var old=emitter.GetComponentInChildren<TerminatorPlume>();
            if(old!=null && old.age<.5f) return;
            var delta=destination-emitter.position;
            if(delta.y < -.7f)delta.y+=1.05f;
            if(delta.magnitude<.65f || Vector3.Dot(delta.normalized,emitter.forward)<.23f) return;
            if(fire==null)
            {
                var shader=Shader.Find("Sprites/Default")??Shader.Find("UI/Default");
                if(shader==null)return;
                var tex=new Texture2D(64,64,TextureFormat.RGBA32,true){name="DW_Ember",wrapMode=TextureWrapMode.Clamp};
                for(int i=0;i<64;i++)for(int j=0;j<64;j++)
                {
                    float x=(i-31.5f)/32f, y=(j-31.5f)/32f, r=Mathf.Sqrt(x*x+y*y);
                    float n=Mathf.PerlinNoise(i*.071f,j*.071f)*.65f+Mathf.PerlinNoise(i*.179f,j*.179f)*.35f;
                    float falloff=Mathf.SmoothStep(0f,1f,Mathf.Clamp01((.82f-r+.42f*(n-.5f))*2.5f));
                    tex.SetPixel(i,j,new Color(1,1,1,falloff*(.26f+.74f*n)));
                }
                tex.Apply(true,true);
                fire=new Material(shader){name="DW_Heat",mainTexture=tex,renderQueue=3020};
            }
            var go=new GameObject("DW_Embers"){layer=emitter.gameObject.layer};
            go.transform.SetParent(emitter,false);
            var plume=go.AddComponent<TerminatorPlume>();
            plume.aim=delta.normalized;
            plume.extent=Mathf.Min(delta.magnitude,11f);
            plume.broad=sweep;
            var ps=go.AddComponent<ParticleSystem>();
            ps.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
            var main=ps.main;
            main.simulationSpace=ParticleSystemSimulationSpace.World;
            main.startSpeed=0;main.playOnAwake=false;main.maxParticles=plume.clouds.Length;
            var emission=ps.emission;emission.enabled=false;
            var shape=ps.shape;shape.enabled=false;
            var renderer=go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial=fire;renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows=false;
            plume.particles=ps;
            ps.Play();
            DeathwatchModMain.LogDebug("[Terminator] Flamer trail at "+emitter.name+" span="+plume.extent);
        }
        void LateUpdate()
        {
            age+=Time.deltaTime;
            if(age>1.0f || particles==null){Destroy(gameObject);return;}
            var origin=transform.position;
            var direction=Vector3.Slerp(aim,transform.forward,broad?.68f:.14f).normalized;
            var side=Vector3.Cross(Vector3.up,direction).normalized;
            float front=Mathf.Clamp01(age/.21f), tail=Mathf.Clamp01((age-.69f)/.31f);
            int count=0;
            for(int i=0;i<clouds.Length;i++)
            {
                int layer=i%3;
                float u=Mathf.Repeat(i*.618034f+age*(layer==0?2.4f:3.4f),1f);
                if(u>front||u<tail)continue;
                float wave=i*3.73f+u*12+age*5;
                float heat=Mathf.Min(1f,Mathf.Min((front-u)*12f,(u-tail)*18f+.18f))*(1f-.34f*u);
                float wobble=.74f+.17f*Mathf.Sin(20*u-age*43)+.14f*Mathf.Sin(47*u-age*33);
                float radius=(.07f+(broad?.65f:.33f)*u)*wobble;
                float width=layer==0?1.4f:layer==1?.76f:.28f;
                var pos=origin+direction*(extent*u)+
                    side*(radius*width*Mathf.Sin(wave))+
                    Vector3.up*(radius*width*Mathf.Cos(1.7f*wave)+.19f*u*u+.06f*Mathf.Sin(16*u-age*18));
                float size=(.16f+radius*2.4f)*(layer==0?1.28f:layer==1?.98f:.63f);
                var color=layer==0?new Color(1,.13f,.018f,.32f*heat):
                          layer==1?new Color(1,.43f+.17f*wobble,.05f,.69f*heat):new Color(1,.94f,.55f,.86f*heat);
                clouds[count++]=new ParticleSystem.Particle{position=pos,rotation=wave*40f,startColor=color,startSize=size,
                    startLifetime=1f,remainingLifetime=1f,randomSeed=(uint)(i+1)};
            }
            particles.SetParticles(clouds,count);
        }
        void OnDisable(){if(gameObject!=null)Destroy(gameObject);}
    }

    [HarmonyPatch(typeof(Kingmaker.Controllers.Projectiles.ProjectileController),"FindSourceTransform")]
    internal static class TerminatorProjectileSource
    {
        static int diagnosticCount;
        static void Postfix(Kingmaker.Controllers.Projectiles.Projectile projectile, Transform __result)
        {
            if(__result==null || __result.parent==null || __result.parent.name!="DW_NativeHeavyFlamerFX")return;
            try
            {
                if(projectile.Target!=null)TerminatorPlume.StartOn(__result,projectile.Target.Point,
                    projectile.Ability?.Blueprint?.name=="HeavyFlamer_WideTemplate_Ability");
            }
            catch(Exception error){DeathwatchModMain.LogError("[Terminator] Flamer effect",error);}
        }
        static void Prefix(Kingmaker.Controllers.Projectiles.Projectile projectile, Kingmaker.View.Mechanics.MechanicEntityView launcherView)
        {
            var view = launcherView as Kingmaker.View.UnitEntityView;
            if (view == null || !TerminatorPrototype.IsNative(view.CharacterAvatar)) return;
            var weapon = projectile.Ability?.Weapon;
            var slot = weapon?.HoldingSlot ?? view.EntityData.GetFirstWeapon()?.HoldingSlot;
            var weaponSlot = slot as Kingmaker.Items.Slots.WeaponSlot;
            var group = projectile.Ability?.FXSettings?.VisualFXSettings?.ProjectileOrigin;
            if (weaponSlot != null)
            {
                var map = TerminatorWeaponModel.NativeFx(view.CharacterAvatar, weaponSlot.MaybeWeapon ?? weapon, group);
                if (map != null) weaponSlot.FxSnapMap = map;
            }
            if (diagnosticCount++ < 6)
                DeathwatchModMain.Log("[TerminatorPrototype] Projectile source: weapon=" + weapon?.Blueprint.name
                    + "; slot=" + slot?.GetType().Name + "; map=" + weaponSlot?.FxSnapMap?.name + "; group=" + group?.name);
        }
    }
    [HarmonyPatch(typeof(UnitViewHandSlotData),"ShowItem")]
    internal static class TerminatorWeaponVisibility
    {static void Postfix(UnitViewHandSlotData __instance)=>TerminatorWeaponModel.Postfix(__instance);}
}
