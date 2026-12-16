using System;
using System.Linq;
using HarmonyLib;
using Kingmaker;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Items;
using Kingmaker.View;
using Kingmaker.View.Animation;
using Kingmaker.View.Equipment;
using Kingmaker.Visual.Animation;
using Kingmaker.Visual.Animation.Kingmaker;
using Kingmaker.Visual.Animation.Kingmaker.Actions;
using UnityEngine;

namespace DeathwatchMod
{
    internal static class MarineShield
    {
        internal const float Scale = 1.5f;
        // Renegade Astartes keeps the Marine body and replaces only the facial
        // hierarchy. Require the Marine fact separately in every dispatch path.
        internal static bool MarineRig(string name) =>
            name=="MaleSpaceMarine" || name=="MaleSpaceMarine+HumanFace";

        internal static bool Regular(BaseUnitEntity unit)
        {
            return unit != null && TerminatorUpgrade.Astartes(unit) && !TerminatorUpgrade.Wearing(unit) &&
                (DeathwatchModMain.IsMarineUnit(unit) || Game.Instance?.Player?.AllCharacters.Any(c=>ReferenceEquals(c,unit)) == true);
        }
        internal static void Bind(UnitViewHandSlotData slot)
        {
            var model=slot.VisualModel;
            if(model==null || !(slot.VisibleItem is ItemEntityShield) || !Regular(slot.Owner) ||
                slot.Character==null || !MarineShield.MarineRig(slot.Character.Skeleton?.name))return;
            var pose=model.GetComponent<MarineShieldPose>()??model.AddComponent<MarineShieldPose>();
            pose.Slot=slot;
        }
    }

    // Match draw and stow to an actual off-hand clip for the same slot on the Marine.
    // Preserve the original equipment callbacks, animation markers and shared animation sets.
    [HarmonyPatch(typeof(WarhammerUnitAnimationActionHandEquipHuman),"GetClip")]
    internal static class MarineShieldEquip
    {
        static bool Prefix(WarhammerUnitAnimationActionHandEquipHuman __instance,UnitAnimationActionHandle handle,ref AnimationClipWrapper __result)
        {
            if(handle.AttackWeaponStyle!=WeaponAnimationStyle.Shield || __instance.IsMainHand ||
                !__instance.name.StartsWith("SpaceMarine_AnimationSet_",StringComparison.Ordinal))return true;
            var marine=(handle.Unit as UnitEntityView)?.EntityData as BaseUnitEntity;
            if(!MarineShield.Regular(marine) || !MarineShield.MarineRig(marine.View?.CharacterAvatar?.Skeleton?.name))return true;
            if(__instance.Styles.Any(s=>s.Style==WeaponAnimationStyle.Shield && s.Slots.Any(i=>i.Slot==handle.EquipmentSlot)))return true;
            var set=__instance.Styles.FirstOrDefault(s=>s.Style==WeaponAnimationStyle.BrutalOneHanded);
            var slot=set?.Slots.FirstOrDefault(i=>i.Slot==handle.EquipmentSlot);
            if(slot==null)return true;
            var manager=handle.Manager;
            var clip=manager.IsInCombat ? (manager.PreviousInCombat ?
                slot.HalfAnimationClipWrapper??slot.InCombatClipWrapper : slot.IdleToCombatClipWrapper)
                : (manager.PreviousInCombat ? slot.CombatToIdleClipWrapper : null);
            __result=clip??slot.ClipWrapper??slot.InCombatClipWrapper;
            return __result==null;
        }
    }

    // Use the equipped item to disambiguate styles that the engine maps onto a common
    // one-handed category. Each handle belongs to one attack, including reaction attacks.
    [HarmonyPatch(typeof(WarhammerUnitAnimationActionHandAttack),"OnStart")]
    internal static class MarineAttackSelection
    {
        static void Prefix(WarhammerUnitAnimationActionHandAttack __instance, UnitAnimationActionHandle handle)
        {
            var unit=(handle.Unit as UnitEntityView)?.EntityData as BaseUnitEntity;
            if(unit==null)return;
            if(__instance.name.StartsWith("DW_Terminator_",StringComparison.Ordinal))
            {
                var hand=__instance.IsMainHand?unit.Body.PrimaryHand:unit.Body.SecondaryHand;
                if(!TerminatorUpgrade.Data.weapons.TryGetValue(TerminatorUpgrade.Id(hand.MaybeItem?.Blueprint),out var item))return;
                var ability=(unit.Commands?.Current as Kingmaker.UnitLogic.Commands.UnitUseAbility)?.Ability?.Blueprint ?? handle.Spell;
                // These are set-local lookup keys. No item or shared action is edited.
                if(__instance.IsMainHand)
                {
                    bool wide=ability?.name=="HeavyFlamer_WideTemplate_Ability";
                    handle.AttackWeaponStyle=item.key=="HeavyFlamer"?
                        (wide?WeaponAnimationStyle.TwoHandedHammer:WeaponAnimationStyle.BrutalOneHanded):
                        item.key=="AssaultCannon"?WeaponAnimationStyle.OneHandedHammer:WeaponAnimationStyle.Fist;
                }
                else
                {
                    bool cleave=ability?.name=="OneHandedSword_AoEAbility";
                    handle.AttackWeaponStyle=item.key=="PowerSword"?(cleave?WeaponAnimationStyle.Fist:WeaponAnimationStyle.BrutalOneHanded) :
                        item.key=="StormShield"?WeaponAnimationStyle.Shield :
                        item.key=="ThunderHammer"?WeaponAnimationStyle.TwoHandedHammer:WeaponAnimationStyle.OneHandedHammer;
                }
                DeathwatchModMain.LogDebug("[Terminator] Animation selection "+item.key+" "+ability?.name+" "+handle.AttackWeaponStyle);
                return;
            }
            if(__instance.IsMainHand || !unit.Body.SecondaryHand.HasShield ||
                !__instance.name.StartsWith("SpaceMarine_AnimationSet_",StringComparison.Ordinal) ||
                !MarineShield.Regular(unit) || !MarineShield.MarineRig(unit.View?.CharacterAvatar?.Skeleton?.name))return;
            if(handle.AttackWeaponStyle==WeaponAnimationStyle.Shield && !__instance.Settings.Any(x=>x.Style==WeaponAnimationStyle.Shield))
                handle.AttackWeaponStyle=WeaponAnimationStyle.Fist;
            var pose=unit.View?.CharacterAvatar?.GetComponentInChildren<MarineShieldPose>();
            if(pose!=null)pose.Bash();
        }
    }

    // Layer a two-link guard over the ordinary Marine locomotion. Solve only the left
    // arm. The character's weapon bone remains the origin of every shield prefab.
    [DefaultExecutionOrder(4100)]
    public sealed class MarineShieldPose:MonoBehaviour
    {
        internal UnitViewHandSlotData Slot;
        Transform root,upper,elbow,wrist,mount;
        Quaternion upperLocal,elbowLocal,wristLocal,upperApplied,elbowApplied,wristApplied;
        bool applied;
        float blend,bashStart=-10f;
        internal void Bash(){bashStart=Time.time; DeathwatchModMain.Log("[MarineShield] Shield bash animation started");}
        void Restore()
        {
            if(!applied)return;
            if(upper!=null && Mathf.Abs(Quaternion.Dot(upper.localRotation,upperApplied))>.999999f)upper.localRotation=upperLocal;
            if(elbow!=null && Mathf.Abs(Quaternion.Dot(elbow.localRotation,elbowApplied))>.999999f)elbow.localRotation=elbowLocal;
            if(wrist!=null && Mathf.Abs(Quaternion.Dot(wrist.localRotation,wristApplied))>.999999f)wrist.localRotation=wristLocal;
            applied=false;
        }
        // Measure the actual skinned boots. The standard rig uses several armour
        // meshes and the renderer axes need not be aligned with world Y.
        sealed class Boot
        {
            readonly Transform thigh,knee,foot;
            Quaternion a,b,c;
            Vector3 kneeBase;
            bool applied;
            public Boot(Transform foot){this.foot=foot;knee=foot.parent;thigh=knee.parent;}
            public void Restore()
            {
                if(!applied)return;
                if(foot!=null){thigh.localRotation=a;knee.localRotation=b;foot.localRotation=c;knee.localPosition=kneeBase;}
                applied=false;
            }
            public void Correct(float delta,bool residual)
            {
                if(delta<=0 || delta>.16f || foot==null)return;
                if(!applied){a=thigh.localRotation;b=knee.localRotation;c=foot.localRotation;kneeBase=knee.localPosition;}
                // FromToRotation can round a sub-degree adjustment to identity.
                // Settle the rigid greave and sole together for small contacts.
                if(delta<=.012f || (residual && delta<=.03f))
                {
                    knee.position+=Vector3.up*delta;
                    applied=true;
                    return;
                }
                Vector3 u=knee.position-thigh.position,v=foot.position-knee.position;
                float l=u.magnitude,m=v.magnitude;
                Vector3 dir=u+v+Vector3.up*delta;
                if(dir.sqrMagnitude<.001f || l<.05f || m<.05f)return;
                float reach=Mathf.Clamp(dir.magnitude,Mathf.Abs(l-m)+.001f,l+m-.0001f);
                dir.Normalize();
                var pole=Vector3.ProjectOnPlane(Vector3.ProjectOnPlane(u,u+v),dir);
                if(pole.sqrMagnitude<.000001f)return;
                float along=(l*l-m*m+reach*reach)/(2*reach);
                var bend=dir*along+pole.normalized*Mathf.Sqrt(Mathf.Max(0,l*l-along*along));
                var shin=Quaternion.FromToRotation(v,dir*reach-bend)*knee.rotation;
                var ankle=foot.rotation;
                thigh.rotation=Quaternion.FromToRotation(u,bend)*thigh.rotation;
                knee.rotation=shin;foot.rotation=ankle;
                applied=true;
            }
        }
        Boot left,right;
        Mesh contactMesh,sourceMesh;
        SkinnedMeshRenderer body;
        int[] leftSole,rightSole;
        // A backward dodge can sweep the trailing edge through the ground.
        // Measure actual skin influence once on each suit, as for the boots.
        sealed class Hem
        {
            readonly Transform joint;
            readonly int[] indices;
            readonly float[] weights;
            Vector3 original,applied;
            bool moved;
            public Hem(MarineShieldPose pose, Transform bone, int[] ids, Matrix4x4 world)
            {
                joint=bone;
                indices=pose.Follow(joint,ids,world);
                if(indices.Length==0)return;
                var shifted=pose.contactMesh.vertices;
                weights=indices.Select(i=>world.MultiplyVector(shifted[i]-pose.points[i]).y/.04f).ToArray();
            }
            public void Restore()
            {
                if(moved && joint!=null && (joint.localPosition-applied).sqrMagnitude<.00000001f)
                    joint.localPosition=original;
                moved=false;
            }
            public void ClearFloor(System.Collections.Generic.List<Vector3> xyz,Matrix4x4 world,float floor)
            {
                if(joint==null)return;
                float lift=0;
                for(int i=0;i<indices.Length;i++)
                {
                    if(indices[i]>=xyz.Count)return;
                    float y=world.MultiplyPoint3x4(xyz[indices[i]]).y;
                    lift=Mathf.Max(lift,(floor+.001f-y)/weights[i]);
                }
                if(lift<=0)return;
                original=joint.localPosition;
                joint.position+=Vector3.up*Mathf.Min(lift,.22f);
                applied=joint.localPosition;
                moved=true;
            }
        }
        Hem front,back;
        readonly System.Collections.Generic.List<Vector3> points=new System.Collections.Generic.List<Vector3>();
        void RestoreFeet()
        {
            left?.Restore();right?.Restore();
            front?.Restore();back?.Restore();
        }
        // The runtime avatar discards CPU weights. Determine which vertices follow
        // each joint from a small local deformation during initialisation. Restore
        // the joint synchronously before the render pass, even on a failed bake.
        int[] Follow(Transform joint,int[] ids,Matrix4x4 world)
        {
            if(joint==null)return Array.Empty<int>();
            var saved=joint.localPosition;
            try
            {
                joint.position+=Vector3.up*.04f;
                body.BakeMesh(contactMesh);
                var shifted=contactMesh.vertices;
                return ids.Where(i=>world.MultiplyVector(shifted[i]-points[i]).y>.02f).ToArray();
            }
            finally{joint.localPosition=saved;}
        }
        void Update(){RestoreFeet();}
        void OnDestroy(){if(contactMesh!=null)Destroy(contactMesh);}
        // The shield idle dips the boots as well, including the first wind-up
        // and final recovery frames. Correct only the visible Marine's pose.
        void GroundShield()
        {
            if(Slot.Owner?.View==null || Slot.Owner.LifeState.IsDead || !(Slot.VisibleItem is ItemEntityShield))return;
            var actor=Slot.Character;
            if(actor.IsInDollRoom || !MarineShield.MarineRig(actor.Skeleton?.name) || actor.Animator==null)return;
            if(body==null || !body.enabled)
                body=actor.Renderers.FirstOrDefault(r=>r!=null && r.enabled && r.name=="Renderer_Character_Diffuse_Cutout");
            if(body==null || body.sharedMesh==null)return;
            if(contactMesh==null){contactMesh=new Mesh{name="DW_ShieldContact"};contactMesh.MarkDynamic();}
            body.BakeMesh(contactMesh);
            contactMesh.GetVertices(points);
            var world=body.localToWorldMatrix;
            if(sourceMesh!=body.sharedMesh || left==null)
            {
                var joints=actor.Animator.GetComponentsInChildren<Transform>(true);
                var l=joints.FirstOrDefault(j=>j.name=="L_foot" && j.parent?.name=="L_leg" && j.parent.parent?.name=="L_Up_leg");
                var r=joints.FirstOrDefault(j=>j.name=="R_foot" && j.parent?.name=="R_leg" && j.parent.parent?.name=="R_Up_leg");
                if(l==null || r==null)return;
                left=new Boot(l);right=new Boot(r);
                int[] ids=contactMesh.triangles.Distinct().ToArray();
                leftSole=Follow(l.parent,ids,world);
                rightSole=Follow(r.parent,ids,world);
                front=new Hem(this,joints.FirstOrDefault(j=>j.name=="skirtFrontCentreC"),ids,world);
                back=new Hem(this,joints.FirstOrDefault(j=>j.name=="skirtBackCentreC"),ids,world);
                sourceMesh=body.sharedMesh;
            }
            float floor=Slot.Owner.View.transform.position.y;
            float Low(int[] sole)
            {
                float y=100f;
                foreach(int index in sole)
                {
                    if(index>=points.Count){sourceMesh=null;return 100f;}
                    var p=points[index];
                    y=Mathf.Min(y,world.m10*p.x+world.m11*p.y+world.m12*p.z+world.m13-floor);
                }
                return y;
            }
            // Adjust a long tabard independently of both legs. Never move the
            // pelvis, navigation anchor or arm that carries the shield.
            front.ClearFloor(points,world,floor);
            back.ClearFloor(points,world,floor);
            // Only re-evaluate on hard contacts. Some toe vertices share
            // weights with the shin and need a small second correction.
            for(int pass=0;pass<3;pass++)
            {
                // Leave a 3.5 mm contact margin for the late hit-reaction blend.
                const float clearance=.0035f;
                float dl=clearance-Low(leftSole),dr=clearance-Low(rightSole);
                if(Mathf.Max(dl,dr)<.0004f)break;
                left.Correct(dl,pass>0);right.Correct(dr,pass>0);
                if(pass==2 || Mathf.Max(dl,dr)<=(pass>0?.03f:.012f))break;
                body.BakeMesh(contactMesh);contactMesh.GetVertices(points);
            }
        }
        void OnDisable(){Restore();RestoreFeet();blend=0f;bashStart=-10f;}
        void LateUpdate()
        {
            Restore();
            if(Slot==null || Slot.Character==null || Slot.VisualModel!=gameObject)return;
            GroundShield();
            if(transform.parent==null || transform.parent.name!="L_WeaponBone" || !(Slot.VisibleItem is ItemEntityShield))return;
            if(mount!=transform.parent || root==null)
            {
                root=Slot.Character.transform;mount=transform.parent;
                wrist=mount.parent;elbow=wrist?.parent;upper=elbow?.parent;
            }
            if(upper==null || upper.name!="L_Up_arm" || elbow.name!="L_ForeArm" || wrist.name!="L_Hand")return;
            bool doll=Slot.Character.IsInDollRoom;
            var manager=Slot.Character.AnimationManager;
            if(!doll && (Slot.Owner==null || Slot.Owner.LifeState.IsDead || manager==null))return;

            blend=doll?1f:Mathf.MoveTowards(blend,1f,Time.deltaTime*6f);
            float t=(Time.time-bashStart)/.64f;
            float bash=t<=0||t>=1?0f:Mathf.Pow(Mathf.Sin(t*Mathf.PI),2);
            float guard=doll?.60f:manager.IsInCombat?1f:.28f;
            // Stay attached to the moving clavicle and retain a little of the
            // motion from the underlying walk and turn without disturbing the gun.
            Vector3 shoulder=upper.position;
            Vector3 a=elbow.position-shoulder,b=wrist.position-elbow.position;
            float l=a.magnitude,m=b.magnitude;
            if(l<.001f || m<.001f)return;
            Vector3 offset=new Vector3(-.21f+.138f*guard+.16f*bash,-.38f+.20f*guard+.14f*bash,.36f+.13f*guard+.22f*bash);
            Vector3 v=root.TransformDirection(offset)*(l+m)/.64f+(wrist.position-shoulder)*.047f;
            float reach=Mathf.Clamp(v.magnitude,Mathf.Abs(l-m)+.005f,l+m-.009f);
            Vector3 dir=v.normalized;
            float mid=(l*l+reach*reach-m*m)/(2f*reach);
            Vector3 normal=Vector3.ProjectOnPlane(root.TransformDirection(-1f,-.75f,-.2f),dir).normalized;
            Vector3 bend=dir*mid+normal*Mathf.Sqrt(Mathf.Max(0,l*l-mid*mid));
            upperLocal=upper.localRotation;elbowLocal=elbow.localRotation;wristLocal=wrist.localRotation;
            var up=Quaternion.FromToRotation(a,bend)*upper.rotation;
            var fore=Quaternion.FromToRotation(b,dir*reach-bend)*elbow.rotation;
            var target=root.rotation*Quaternion.LookRotation(new Vector3(.6f+.28f*guard+.1f*bash,.025f,.71f-.24f*guard-.28f*bash),new Vector3(-.06f,1f,-.10f));
            var hand=target*Quaternion.Inverse(mount.rotation)*wrist.rotation;
            upper.rotation=up;elbow.rotation=fore;wrist.rotation=hand;
            upper.localRotation=Quaternion.Slerp(upperLocal,upper.localRotation,blend);
            elbow.localRotation=Quaternion.Slerp(elbowLocal,elbow.localRotation,blend);
            wrist.localRotation=Quaternion.Slerp(wristLocal,wrist.localRotation,blend);
            upperApplied=upper.localRotation;elbowApplied=elbow.localRotation;wristApplied=wrist.localRotation;
            applied=true;
        }
    }
}
