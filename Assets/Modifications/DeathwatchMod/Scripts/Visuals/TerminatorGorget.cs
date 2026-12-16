using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.Visual.CharacterSystem;
using UnityEngine;

namespace DeathwatchMod
{
    // Recessed ribbing follows the breastplate. The jaw stays completely exposed.
    // Coordinates use the native suit's bind pose, before its display scale.
    internal static class TerminatorGorget
    {
        static Mesh mesh;
        static Material finish;

        internal static SkinnedMeshRenderer Attach(Character avatar, SkinnedMeshRenderer helmet, Transform[] bones)
        {
            var body=avatar.Renderers.First(x=>x!=null && x.name=="DW_TerminatorBody");
            int spine=Array.FindIndex(bones,b=>b.name=="spline03_JNT");
            if(spine<0 || body.bones[spine]!=bones[spine])throw new InvalidOperationException("Missing breastplate joint");
            if(mesh==null)mesh=new Builder().Build(body.sharedMesh.bindposes[spine]);
            if(finish==null)finish=CreateFinish(body.sharedMaterial);
            var go=new GameObject("DW_TerminatorGorget"){layer=helmet.gameObject.layer};
            go.transform.SetParent(avatar.transform,false);
            var part=go.AddComponent<SkinnedMeshRenderer>();
            part.sharedMesh=mesh;
            part.bones=new[]{bones[spine]};
            part.rootBone=bones[spine];
            part.sharedMaterial=finish;
            part.localBounds=body.localBounds;
            part.updateWhenOffscreen=true;
            part.renderingLayerMask=body.renderingLayerMask;
            avatar.Renderers.Add(part);
            return part;
        }

        // Keep the character lighting and selection pass, but give this mesh
        // its own small set of swatches. No emission from the helmet lenses.
        enum Swatch { Seal, Rib, Iron, Vent, Dark }
        static Texture2D Strip(string name,bool linear,params Color32[] values)
        {
            var t=new Texture2D(values.Length,1,TextureFormat.RGBA32,false,linear) {
                name=name,filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp
            };
            t.SetPixels32(values);t.Apply(false,true);
            return t;
        }
        static Material CreateFinish(Material armour)
        {
            var m=new Material(armour){name="DW_Terminator_Gorget"};
            var paint=Strip("DW_CollarCoat",false,
                new Color32(29,31,33,255),new Color32(57,60,63,255),
                new Color32(62,65,68,255),
                new Color32(14,15,16,255),new Color32(43,45,47,255));
            // Rogue Trader masks are roughness, emission, metalness, opacity.
            var masks=Strip("DW_CollarMasks",true,
                new Color32(192,0,14,255),new Color32(157,0,48,255),
                new Color32(152,0,126,255),
                new Color32(222,0,8,255),new Color32(135,0,160,255));
            foreach(var key in new[]{"_BaseMap","_BaseColorMap","_MainTex"})if(m.HasProperty(key))m.SetTexture(key,paint);
            if(m.HasProperty("_MasksMap"))m.SetTexture("_MasksMap",masks);
            foreach(var key in new[]{"_BumpMap","_NormalMap"})if(m.HasProperty(key))m.SetTexture(key,null);
            m.DisableKeyword("_NORMALMAP");
            m.DisableKeyword("_EMISSION");
            if(m.HasProperty("_Emission"))m.SetFloat("_Emission",0);
            return m;
        }

        sealed class Builder
        {
            readonly List<Vector3> vertices=new List<Vector3>();
            readonly List<Vector2> uv=new List<Vector2>();
            readonly List<int> indices=new List<int>();

            // Separate strips keep the bevels sharp while sharing normals along each arc.
            void Band(Func<float,Vector3> a,Func<float,Vector3> b,Swatch colour,
                float start,float end,int steps)
            {
                var tint=new Vector2(((int)colour+.5f)/5f,.5f);
                for(int j=0;j<=steps;j++)
                {
                    float u=Mathf.Lerp(start,end,j/(float)steps);
                    int k=vertices.Count;
                    vertices.Add(a(u));vertices.Add(b(u));uv.Add(tint);uv.Add(tint);
                    if(j==0)continue;
                    indices.Add(k-2);indices.Add(k);indices.Add(k-1);
                    indices.Add(k-1);indices.Add(k);indices.Add(k+1);
                }
            }
            // A recessed horseshoe gasket behind the temples follows the
            // arch of the cowl. Recessed ribs leave room for head rotation.
            static Vector3 Liner(float a,float radius,float depth)
            {
                return new Vector3(Mathf.Sin(a)*radius,2.406f+Mathf.Cos(a)*radius,depth);
            }
            void Arc(float r,float z,float rr,float zz,Swatch colour)
            {
                Band(a=>Liner(a,rr,zz),a=>Liner(a,r,z),colour,-2.16f,2.16f,48);
            }
            public Mesh Build(Matrix4x4 bind)
            {
                Arc(.222f,-.044f,.196f,-.010f,Swatch.Dark);
                Arc(.196f,-.010f,.188f,-.003f,Swatch.Iron);
                Arc(.188f,-.003f,.181f,-.009f,Swatch.Rib);
                Arc(.181f,-.009f,.176f,-.006f,Swatch.Dark);
                Arc(.176f,-.006f,.169f,-.014f,Swatch.Rib);
                Arc(.169f,-.014f,.164f,-.012f,Swatch.Dark);
                Arc(.164f,-.012f,.157f,-.020f,Swatch.Rib);
                Arc(.157f,-.020f,.153f,-.058f,Swatch.Seal);
                Arc(.153f,-.058f,.168f,-.104f,Swatch.Vent);
                // Soft concertina around the neck. Its inner edge sinks behind
                // the skin, and the outside overlaps the existing breastplate.
                // Drop towards the centre to keep the point of the chin clear.
                Vector3 Neck(float a,float radius,float drop)
                {
                    float z=Mathf.Cos(a);
                    // Close the rear seam beneath the ears without raising the front.
                    float back=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.64f,.10f,z));
                    float y=2.278f+.035f*back-.059f*Mathf.Pow(Mathf.Max(0,z),2.2f);
                    return new Vector3(Mathf.Sin(a)*radius,y-drop,.025f+z*(radius+.021f));
                }
                void Ring(float r,float y,float r2,float y2,Swatch colour)
                {
                    Band(a=>Neck(a,r2,y2),a=>Neck(a,r,y),colour,-2.37f,2.37f,64);
                }
                Ring(.076f,.006f,.121f,0,Swatch.Seal);
                Ring(.121f,0,.139f,.006f,Swatch.Dark);
                for(int i=0;i<5;i++)
                {
                    float h=.006f+.012f*i,r=.139f+.009f*i;
                    Ring(r,h,r+.012f,h+.004f,Swatch.Rib);
                    Ring(r+.012f,h+.004f,r+.013f,h+.008f,Swatch.Dark);
                    Ring(r+.013f,h+.008f,r+.009f,h+.012f,Swatch.Seal);
                }
                var m=new Mesh{name="DW_RecessedNeckSeal"};
                m.SetVertices(vertices);m.SetUVs(0,uv);m.SetTriangles(indices,0);
                m.bindposes=new[]{bind};
                m.boneWeights=Enumerable.Repeat(new BoneWeight{weight0=1f},vertices.Count).ToArray();
                m.RecalculateNormals();m.RecalculateBounds();
                return m;
            }
        }
    }
}
