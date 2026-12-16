using System;
using System.Linq;
using System.Collections.Generic;
using HarmonyLib;
using Kingmaker.Blueprints;
using Kingmaker.Blueprints.Root;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Visual.CharacterSystem;
using UnityEngine;

namespace DeathwatchMod
{
    // Build the player's selected head from the same equipment and colour ramps as
    // the normal Marine. The hidden atlas owner lives as long as its fitted meshes.
    public sealed class TerminatorHead : MonoBehaviour
    {
        static readonly System.Reflection.FieldInfo Show = AccessTools.Field(typeof(Character),"m_ShowHelmet");
        Character source;
        SkinnedMeshRenderer helmet, gorget;
        internal static readonly Vector3 FaceCentre=new Vector3(-.076f,.125f,0f);
        readonly List<SkinnedMeshRenderer> face=new List<SkinnedMeshRenderer>();
        bool tried,checkedReceipt,checkedHands,sealTried;
        internal void Sync(Character avatar, BaseUnitEntity unit, Transform[] bones)
        {
            if(!checkedReceipt && !avatar.IsInDollRoom && unit.View?.CharacterAvatar==avatar && Kingmaker.Game.Instance?.Player!=null)
            {
                checkedReceipt=true;
                try { TerminatorRequisition.IssueKit(unit,true); }
                catch(Exception e){DeathwatchModMain.LogError("[Terminator] Helmet receipt check failed",e);}
            }
            // Pre-restriction saves may have an ordinary weapon in the second set.
            // A save loaded in combat must wait for normal inventory permissions.
            if(checkedReceipt && !checkedHands && Kingmaker.Game.Instance?.TurnController?.TurnBasedModeActive==false)
            {
                checkedHands=true;
                if(TerminatorUpgrade.Wearing(unit) && TerminatorHands.Incompatible(unit,true).Any())
                    TerminatorUpgrade.QueueViewRefresh(unit);
            }
            if(helmet==null)helmet=avatar.Renderers.FirstOrDefault(r=>r!=null && r.name=="DW_TerminatorHelmet");
            if(helmet==null)return;
            bool hidden=Show!=null && !(bool)Show.GetValue(avatar);
            // Speciality helmets retain their bonuses and use the sealed suit appearance.
            bool covered=unit.Body.Head.MaybeItem!=null && !hidden;
            if(!covered && !tried)
            {
                tried=true;
                try { Fit(avatar,unit,bones.First(b=>b.name=="head_JNT")); }
                catch(Exception e){Clear();DeathwatchModMain.LogError("[Terminator] Head fitting failed",e);}
            }
            bool bare=!covered && face.Count!=0;
            if(bare && gorget==null && !sealTried)
            {
                sealTried=true;
                try
                {
                    gorget=TerminatorGorget.Attach(avatar,helmet,bones);
                    avatar.SetUpCharacterRenderingLayerMask();
                }
                catch(Exception e){DeathwatchModMain.LogError("[Terminator] Neck seal unavailable",e);}
            }
            if(gorget!=null)
            {
                if(gorget.gameObject.layer!=helmet.gameObject.layer)gorget.gameObject.layer=helmet.gameObject.layer;
                if(gorget.gameObject.activeSelf!=bare)gorget.gameObject.SetActive(bare);
            }
            if(helmet.gameObject.activeSelf==bare)helmet.gameObject.SetActive(!bare);
            foreach(var part in face)
                if(part!=null)
                {
                    if(part.gameObject.layer!=helmet.gameObject.layer)part.gameObject.layer=helmet.gameObject.layer;
                    if(part.gameObject.activeSelf!=bare)part.gameObject.SetActive(bare);
                }
        }
        void Fit(Character avatar,BaseUnitEntity unit,Transform head)
        {
            var doll=unit.ViewSettings.Doll;
            if(doll?.RacePreset==null){DeathwatchModMain.Log("[Terminator] No custom doll, keeping sealed helmet");return;}
            // The equipped body is now the Terminator rig. Select the face rig from
            // the saved preset, which also works on a cold load with the suit equipped.
            // A Renegade's human head needs the human eye, brow and jaw bind poses.
            var presetSkeleton=doll.RacePreset.MaleSkeleton;
            bool humanFace=!DeathwatchModMain.IsMarinePreset(doll.RacePreset)
                && presetSkeleton!=null && presetSkeleton.name=="MaleHuman";
            bool nativeMarine=!humanFace;
            if(nativeMarine)MarineDoll.EnsureMarineDoll();
            var donor=nativeMarine ? MarineDoll.MarineDollCharacter : BlueprintCharGenRoot.Instance.MaleDoll;
            if(donor==null || donor.AnimatorPrefab==null || donor.Skeleton==null)
                throw new InvalidOperationException("Missing face rig for "+doll.RacePreset.name);
            var go=new GameObject("DW_HeadAtlas");
            source=go.AddComponent<Character>();
            source.PreventUpdate=false;
            source.AnimatorPrefab=donor.AnimatorPrefab;
            source.Skeleton=humanFace ? presetSkeleton : donor.Skeleton;
            source.AnimationSet=donor.AnimationSet;
            source.AtlasData=donor.AtlasData;
            source.AddEquipmentEntities(doll.RacePreset.Skin.Load(doll.Gender,doll.RacePreset.RaceId),false);
            foreach(var id in doll.EquipmentEntityIds)
            {
                var part=ResourcesLibrary.TryGetResource<EquipmentEntity>(id,false,false);
                if(part!=null)source.AddEquipmentEntity(part,false);
            }
            doll.ApplyRampIndices(source,false);
            source.UpdateHelmetVisibility(false);
            source.OnStart();
            source.DoUpdate();
            foreach(var r in go.GetComponentsInChildren<Renderer>(true))r.forceRenderingOff=true;
            var all=source.Animator.GetComponentsInChildren<Transform>(true);
            var skull=all.First(t=>t.name=="Head");
            var marker=all.FirstOrDefault(t=>t.name=="Locator_HeadCenterFX_00");
            Vector3 centre=marker!=null?marker.position:skull.position+new Vector3(0,.09f,.065f);
            // Preserve the same Marine's head size through the armour switch.
            // Renegade fits its human preset at 1.20 on the regular Marine.
            float fitScale=(nativeMarine ? 1f : 1.20f)/TerminatorPrototype.SuitScale;
            DeathwatchModMain.Log("[Terminator] Head source "+doll.RacePreset.name+" rig="+source.Skeleton.name+" scale="+fitScale);
            var orientation=Quaternion.LookRotation(Vector3.up,Vector3.left);
            if(humanFace)orientation*=Quaternion.Euler(-5f,0f,0f);
            foreach(var part in source.Renderers)
            {
                if(part==null || part.sharedMesh==null)continue;
                Mesh m=new Mesh{name="DW_FaceFit"};
                try
                {
                    part.BakeMesh(m);
                    var vertices=m.vertices;
                    var normals=m.normals;
                    var tangents=m.tangents;
                    var triangles=m.triangles;
                    var keep=new List<int>();
                    var near=new bool[vertices.Length];
                    // A human skin includes the bare torso. Ignore shoulder and
                    // chest vertices even when they fall inside the neck opening.
                    var skin=humanFace ? part.sharedMesh.boneWeights : null;
                    var headBones=humanFace ? part.bones.Select(b=>b!=null &&
                        (b==skull || b.IsChildOf(skull) || b.name.StartsWith("Neck",StringComparison.Ordinal))).ToArray() : null;
                    var weights=new BoneWeight[vertices.Length];
                    for(int i=0;i<vertices.Length;i++)
                    {
                        Vector3 p=part.transform.TransformPoint(vertices[i])-centre;
                        near[i]=p.y>-.244f && p.y<.31f && Mathf.Abs(p.x)<.188f && p.z>-.211f && p.z<.22f;
                        if(humanFace && p.y<-.075f && skin.Length==vertices.Length)
                        {
                            int bone=skin[i].boneIndex0;
                            if(bone>=0 && bone<headBones.Length && !headBones[bone])near[i]=false;
                        }
                        vertices[i]=FaceCentre+orientation*p*fitScale;
                        if(normals.Length!=0)normals[i]=orientation*part.transform.TransformDirection(normals[i]);
                        if(tangents.Length!=0)
                        {
                            Vector3 t=orientation*part.transform.TransformDirection((Vector3)tangents[i]);
                            tangents[i]=new Vector4(t.x,t.y,t.z,tangents[i].w);
                        }
                        weights[i].weight0=1f;
                    }
                    for(int i=0;i<triangles.Length;i+=3)
                        if(near[triangles[i]] && near[triangles[i+1]] && near[triangles[i+2]])
                        {
                            keep.Add(triangles[i]);keep.Add(triangles[i+1]);keep.Add(triangles[i+2]);
                        }
                    if(keep.Count<3)continue;
                    m.vertices=vertices;m.normals=normals;m.tangents=tangents;m.triangles=keep.ToArray();
                    m.bindposes=new[]{Matrix4x4.identity};m.boneWeights=weights;
                    m.bounds=new Bounds(Vector3.zero,Vector3.one);
                    var obj=new GameObject("DW_TerminatorFace_"+face.Count){layer=helmet.gameObject.layer};
                    obj.transform.SetParent(avatar.transform,false);
                    var fitted=obj.AddComponent<SkinnedMeshRenderer>();
                    face.Add(fitted);avatar.Renderers.Add(fitted);
                    fitted.sharedMesh=m;m=null;
                    fitted.bones=new[]{head};fitted.rootBone=head;fitted.sharedMaterial=part.sharedMaterial;
                    fitted.updateWhenOffscreen=true;fitted.localBounds=new Bounds(Vector3.zero,Vector3.one);
                    DeathwatchModMain.Log("[Terminator] Fit "+part.name+" triangles="+keep.Count/3+" centre="+centre);
                }
                finally{if(m!=null)Destroy(m);}
            }
            go.SetActive(false);
            if(face.Count==0)throw new InvalidOperationException("No face triangles");
            avatar.SetUpCharacterRenderingLayerMask();
        }
        void OnDestroy(){Clear();}
        void Clear()
        {
            foreach(var part in face)if(part!=null){Destroy(part.sharedMesh);Destroy(part.gameObject);}
            face.Clear();
            if(gorget!=null)Destroy(gorget.gameObject);
            if(source!=null)Destroy(source.gameObject);
        }
    }
}
