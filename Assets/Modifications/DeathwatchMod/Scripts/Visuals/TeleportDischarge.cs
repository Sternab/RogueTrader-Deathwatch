using System;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.Pathfinding;
using Kingmaker.PubSubSystem;
using Kingmaker.PubSubSystem.Core;
using Kingmaker.UnitLogic.Abilities;
using UnityEngine;
using UnityEngine.Rendering;

namespace DeathwatchMod
{
    // Presentation only. The game's ability delivery owns movement and timing.
    internal sealed class TeleportSignals : IAbilityExecutionProcessHandler
    {
        static readonly TeleportSignals Instance=new TeleportSignals();
        static bool registered;
        internal static void Register()
        {
            if(registered)return;
            EventBus.Subscribe(Instance);
            registered=true;
        }
        public void HandleExecutionProcessStart(AbilityExecutionContext context)=>Show(context,false);
        public void HandleExecutionProcessEnd(AbilityExecutionContext context)=>Show(context,true);
        static void Show(AbilityExecutionContext context,bool arrival)
        {
            try
            {
                if(context?.AbilityBlueprint==null || context.AbilityBlueprint.AssetGuid!=TerminatorUpgrade.Data.teleport ||
                   !(context.Caster is BaseUnitEntity unit) || unit.View==null)return;
                var anchor=unit.Position;
                // The logical position can be the corner of a large unit.
                var cells=unit.GetOccupiedNodes();
                var sum=Vector3.zero;
                int count=0;
                foreach(var cell in cells){sum+=cell.Vector3Position;count++;}
                if(count>0)anchor=sum/count;
                TeleportDischarge.Emit(anchor,arrival);
                if(!arrival) TerminatorVoice.OnDeparture(unit);
            }
            catch(Exception e){DeathwatchModMain.LogError("[Terminator] Teleport effect failed",e);}
        }
    }

    public sealed class TeleportDischarge : MonoBehaviour
    {
        const int Arcs=6,Segments=13;
        const float Tau=2*Mathf.PI;
        readonly LineRenderer[] bolts=new LineRenderer[Arcs*2];
        readonly Vector3[] stroke=new Vector3[Segments];
        LineRenderer ring;
        Material material;
        Light pulse;
        bool arrival;
        float age;
        // Pure local noise, independent of gameplay and Unity's random state.
        static float Jitter(float input)=>Mathf.Sin(input*13.37f+Mathf.Sin(input*2.72f));

        internal static void Emit(Vector3 point,bool arrive)
        {
            var go=new GameObject(arrive?"DW_TeleportArrival":"DW_TeleportDeparture");
            go.transform.position=point;
            Destroy(go,2f);
            var fx=go.AddComponent<TeleportDischarge>();
            fx.arrival=arrive;
            var glow=new GameObject("Discharge light");
            glow.transform.SetParent(go.transform,false);
            glow.transform.localPosition=Vector3.up*1.25f;
            fx.pulse=glow.AddComponent<Light>();
            fx.pulse.type=LightType.Point;
            fx.pulse.color=new Color(.38f,.78f,1);
            fx.pulse.range=4.5f;
            fx.pulse.shadows=LightShadows.None;
            var shader=Shader.Find("Sprites/Default")??Shader.Find("UI/Default")??Shader.Find("Hidden/Internal-Colored");
            if(shader!=null)
            {
                fx.material=new Material(shader){name="DW_TeleportArc"};
                if(fx.material.HasProperty("_ZWrite"))fx.material.SetInt("_ZWrite",0);
                if(fx.material.HasProperty("_SrcBlend"))fx.material.SetInt("_SrcBlend",(int)BlendMode.SrcAlpha);
                if(fx.material.HasProperty("_DstBlend"))fx.material.SetInt("_DstBlend",(int)BlendMode.One);
                fx.material.renderQueue=3030;
                for(int i=0;i<fx.bolts.Length;i++)fx.bolts[i]=fx.Line(Segments);
                fx.ring=fx.Line(52);fx.ring.loop=true;
            }
            fx.Draw();
        }
        LineRenderer Line(int count)
        {
            var g=new GameObject("Arc");
            g.transform.SetParent(transform,false);
            var line=g.AddComponent<LineRenderer>();
            line.useWorldSpace=false;
            line.positionCount=count;line.numCornerVertices=2;
            line.sharedMaterial=material;line.shadowCastingMode=ShadowCastingMode.Off;
            line.receiveShadows=false;line.textureMode=LineTextureMode.Stretch;
            return line;
        }
        void Update()
        {
            age+=Time.deltaTime;
            if(age>=(arrival ? 1.17f : .41f)){Destroy(gameObject);return;}
            Draw();
        }
        void Draw()
        {
            float t=age/(arrival ? 1.17f : .41f);
            float energy=(1-t)*(1-t);
            pulse.intensity=(arrival?5:3)*energy;
            if(ring==null)return;
            float r=arrival ? .56f+1.18f*Mathf.Sqrt(t):1.14f-.78f*t;
            ring.widthMultiplier=.072f*(1-t);
            ring.startColor=ring.endColor=new Color(.45f,.91f,1,1-t);
            for(int k=0;k<ring.positionCount;k++)
            {
                float a=k*Tau/ring.positionCount;
                ring.SetPosition(k,new Vector3(r*Mathf.Cos(a),.115f,r*Mathf.Sin(a)));
            }
            int tick=Mathf.FloorToInt(age*22);
            for(int i=0;i<Arcs;i++)
            {
                float a=Tau*i/Arcs+t*.49f;
                var radial=new Vector3(Mathf.Cos(a),0,Mathf.Sin(a));
                for(int j=0;j<Segments;j++)
                {
                    float h=j/(Segments-1f),seed=73*i+11*tick+j;
                    float width=(1-h)*.97f+.29f+.23f*Jitter(seed);
                    stroke[j]=radial*width+new Vector3(.19f*Jitter(seed+2),.08f+h*(2.76f+.5f*Jitter(i+8)),.2f*Jitter(seed+5));
                }
                for(int pass=0;pass<2;pass++)
                {
                    var line=bolts[i*2+pass];
                    line.SetPositions(stroke);
                    line.widthMultiplier=(pass==0 ? .15f : .055f)*(1-t*t);
                    line.startColor=pass==0?new Color(.1f,.56f,1,.55f*energy):new Color(.82f,.98f,1,1-t*t);
                    line.endColor=new Color(.36f,.78f,1,(pass==0 ? .04f : .56f)*(1-t));
                }
            }
        }
        void OnDestroy(){if(material!=null)Destroy(material);}
    }
}
