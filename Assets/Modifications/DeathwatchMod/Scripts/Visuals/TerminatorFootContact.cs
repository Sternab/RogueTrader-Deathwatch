using System;
using System.Collections.Generic;
using UnityEngine;
using Kingmaker.Visual.CharacterSystem;

namespace DeathwatchMod
{
    // An animation crossfade blends joint rotations, not planted sole positions.
    // Sample the skinned lower boot on the final pose, without a full BakeMesh.
    [DefaultExecutionOrder(4200)]
    public sealed class TerminatorFootContact : MonoBehaviour
    {
        Leg left,right;
        Transform anchor,hips;
        internal void Bind(Character actor,SkinnedMeshRenderer renderer)
        {
            if(left!=null || !TerminatorPrototype.IsNative(actor))return;
            anchor=actor.transform;
            var bones=renderer.bones;
            hips=bones[8];
            if(hips.name!="Hip_JNT" || bones[12].name!="L_leg_JNT" || bones[22].name!="R_leg_JNT")
                throw new InvalidOperationException("Terminator leg hierarchy changed");
            var mesh=renderer.sharedMesh;
            var vertices=mesh.vertices;var weights=mesh.boneWeights;var bind=mesh.bindposes;
            left=new Leg(bones,12,vertices,weights,bind);
            right=new Leg(bones,22,vertices,weights,bind);
        }
        void Update(){Restore();}
        void OnDisable(){Restore();}
        void Restore(){left?.Restore();right?.Restore();}
        void LateUpdate()
        {
            if(anchor==null || hips==null || left==null || right==null)return;
            float ground=anchor.position.y;
            if(hips.position.y-ground<.85f)return;
            // Opposite phases of walk and charge can move the toe about 30 cm
            // below the floor. Allow the extra knee bend only when upright.
            float limit=hips.position.y-ground>=1.1f ? .34f : .24f;
            left.Plant(ground,limit);right.Plant(ground,limit);
        }
        sealed class Leg
        {
            struct Contribution
            {
                public int index;
                public Vector3 offset;
                public float weight;
                public bool end;
            }
            readonly Transform[] bones;
            readonly Transform thigh,shin,ankle,blend;
            readonly Contribution[] contact;
            readonly int[] used;
            readonly Vector4[] vertical;
            Quaternion thighLocal,shinLocal,ankleLocal,blendLocal;
            bool corrected;
            public Leg(Transform[] bones,int index,Vector3[] vertices,BoneWeight[] weights,Matrix4x4[] bind)
            {
                this.bones=bones;thigh=bones[index];shin=bones[index+1];blend=bones[index+2];ankle=bones[index+3];
                var list=new List<Contribution>();
                var indices=new HashSet<int>();
                for(int j=0;j<vertices.Length;j++)
                {
                    if(vertices[j].y>.36f)continue;
                    var w=weights[j];
                    if(w.boneIndex0<index+1 || w.boneIndex0>index+6)continue;
                    void Add(int id,float weight)
                    {
                        if(weight<=0)return;
                        indices.Add(id);
                        list.Add(new Contribution{index=id,offset=bind[id].MultiplyPoint3x4(vertices[j]),weight=weight});
                    }
                    Add(w.boneIndex0,w.weight0);Add(w.boneIndex1,w.weight1);
                    Add(w.boneIndex2,w.weight2);Add(w.boneIndex3,w.weight3);
                    var last=list[list.Count-1];last.end=true;list[list.Count-1]=last;
                }
                contact=list.ToArray();vertical=new Vector4[bones.Length];used=new int[indices.Count];indices.CopyTo(used);
            }
            float Clearance(float floor)
            {
                foreach(int i in used)vertical[i]=bones[i].localToWorldMatrix.GetRow(1);
                float low=1000f,y=0;
                for(int i=0;i<contact.Length;i++)
                {
                    var a=contact[i];var m=vertical[a.index];
                    y+=(m.x*a.offset.x+m.y*a.offset.y+m.z*a.offset.z+m.w-floor)*a.weight;
                    if(a.end){if(y<low)low=y;y=0;}
                }
                return low;
            }
            internal void Restore()
            {
                if(!corrected || thigh==null || shin==null || ankle==null || blend==null)return;
                thigh.localRotation=thighLocal;shin.localRotation=shinLocal;ankle.localRotation=ankleLocal;blend.localRotation=blendLocal;
                corrected=false;
            }
            internal void Plant(float floor,float limit)
            {
                float delta=.0008f-Clearance(floor);
                if(delta<=0 || delta>limit)return;
                var a=thigh.position;
                var u=shin.position-a;var v=ankle.position-shin.position;
                float l=u.magnitude,m=v.magnitude;
                Vector3 pole=Vector3.ProjectOnPlane(u,u+v);
                if(l<.05f || m<.05f || pole.sqrMagnitude<.000001f)return;
                thighLocal=thigh.localRotation;shinLocal=shin.localRotation;
                ankleLocal=ankle.localRotation;blendLocal=blend.localRotation;
                var tq=thigh.rotation;var sq=shin.rotation;var aq=ankle.rotation;var bq=blend.rotation;
                corrected=true;
                for(int pass=0;pass<3;pass++)
                {
                    var target=u+v+Vector3.up*delta;
                    float reach=Mathf.Clamp(target.magnitude,Mathf.Abs(l-m)+.001f,l+m-.0001f);
                    var dir=target.normalized;
                    float along=(l*l-m*m+reach*reach)/(2*reach);
                    var knee=dir*along+Vector3.ProjectOnPlane(pole,dir).normalized*Mathf.Sqrt(Mathf.Max(0,l*l-along*along));
                    thigh.rotation=Quaternion.FromToRotation(u,knee)*tq;
                    shin.rotation=Quaternion.FromToRotation(v,dir*reach-knee)*sq;
                    ankle.rotation=aq;blend.rotation=bq;
                    float residual=.0008f-Clearance(floor);
                    if(residual<.0004f || delta>=limit)break;
                    delta=Mathf.Min(limit,delta+residual);
                }
            }
        }
    }
}
