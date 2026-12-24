using UnityEngine;
using ReAtmo.RenderCore;

namespace ReAtmo
{
    // Local shallow water. Follow the vessel in whole grid cells, retaining
    // the wake at its surface location. No full-screen interaction texture.
    internal sealed class SurfacePatch
    {
        Texture2D map;
        ShallowWater fluid;
        Color32[] colors;
        double lastStep,lastActive,lastUpdate;
        Vector2 travel;
        Vessel vessel;

        public void Clear()
        {
            if(map!=null) Object.Destroy(map);
            map=null;fluid=null;colors=null;vessel=null;
        }
        public void Update(PlanetView pv,Vessel craft,Vector3 offset,Vector3 up,EngineWind engines,Vector4 pressure,
            int quality,int range,int response)
        {
            Vector3 x=pv.WaterEast,y=Vector3.Cross(up,x);
            if(vessel!=craft || (fluid!=null &&
                (fluid.Quality!=quality || fluid.Range!=range || fluid.Response!=response))) Clear();
            Vector3 v=craft.srf_velocity;
            if(pressure.w>0 || engines!=null || v.sqrMagnitude>0.0025f) lastActive=pv.Time;
            else if(map==null || pv.Time<lastActive || pv.Time-lastActive>5)
            {
                if(map!=null) Clear();
                return;
            }
            bool fresh=map==null;
            if(fresh)
            {
                fluid=new ShallowWater(quality,range,response);
                map=new Texture2D(fluid.Size,fluid.Size,TextureFormat.RGBA32,false,true)
                {
                    name="ReAtmo shallow water",wrapMode=TextureWrapMode.Clamp,
                    filterMode=FilterMode.Bilinear,hideFlags=HideFlags.HideAndDontSave
                };
                colors=new Color32[fluid.Size*fluid.Size];
                lastStep=pv.Time;travel=Vector2.zero;vessel=craft;
            }
            double dt=pv.Time-lastStep;
            var velocity=new Vector2(Vector3.Dot(v,x),Vector3.Dot(v,y));
            float cell=fluid.Cell;
            double tick=fluid.StepSeconds;
            // A hitch may leave more than eight ticks outstanding. Never let
            // the second camera or a paused redraw consume another batch.
            if(fresh || (pv.Time!=lastUpdate && (dt+1e-6>=tick || dt<0)))
            {
                lastUpdate=pv.Time;
                // Bound work on a hitch or warp. Never stretch the solver dt.
                if(dt>=0.25 || dt<0)
                {
                    fluid.Shift(fluid.Size,fluid.Size);
                    dt=0; lastStep=pv.Time;
                    travel=Vector2.zero;
                }
                int steps=Mathf.Min(8,(int)((dt+1e-6)/tick));
                lastStep=System.Math.Min(pv.Time,lastStep+steps*tick);
                float g=(float)(craft.mainBody.gravParameter/(craft.mainBody.Radius*craft.mainBody.Radius));
                var along=velocity.normalized;
                Vector2 centre=Vector2.one*((fluid.Size-1)*0.5f);
                // Reapply the moving bow or downwash at each simulation step,
                // not just once at the end of a slow frame.
                for(int step=steps==0 ? 0 : 1;step<=steps;step++)
                {
                    if(step>0)
                    {
                        travel+=velocity*(float)tick;
                        int dx=Mathf.RoundToInt(travel.x/cell),dy=Mathf.RoundToInt(travel.y/cell);
                        travel-=new Vector2(dx,dy)*cell;
                        fluid.Shift(dx,dy);
                        fluid.Step(g);
                    }
                    if(pressure.w<=0) continue;
                    var at=centre+(travel+new Vector2(pressure.x,pressure.y))/cell;
                    if(craft.Splashed)
                        fluid.Footprint(at,along,pressure.z,1.48f,0.51f*pressure.w);
                    else fluid.Downwash(at,along,pressure.z,pressure.w);
                }
                Vector3 center=craft.GetWorldPos3D();
                centre+=travel/cell;
                float vertical=Mathf.Abs(Vector3.Dot(v,up));
                float impulse=Mathf.Clamp01(velocity.magnitude*0.13f+vertical*0.31f);
                for(int i=0;i<craft.parts.Count && i<96 && impulse>0.001f;++i)
                {
                    Part part=craft.parts[i];
                    if(part==null || (!part.GroundContact && part.submergedPortion<=0)) continue;
                    Vector3 rel=part.transform.position-center;
                    var at=centre+new Vector2(Vector3.Dot(x,rel),Vector3.Dot(y,rel))/cell;
                    bool wet=part.submergedPortion>0;
                    fluid.Footprint(at,Vector2.up,wet ? 2.25f+Mathf.Min(1.5f,vertical*0.32f) : 1.65f,
                        1,impulse*(wet ? 0.46f : 0.24f));
                }
                if(engines!=null)
                for(int j=0;j<engines.Count;j++)
                {
                    ExhaustJet jet=engines.Jets[j];
                    if(jet.GroundSpeed<1) continue;
                    var at=centre+new Vector2(Vector3.Dot(x,jet.Ground),Vector3.Dot(y,jet.Ground))/cell;
                    float radius=Mathf.Clamp(1+jet.Width+0.16f*jet.Impact,1.6f,8);
                    float strength=Mathf.Clamp01(jet.GroundSpeed*0.024f);
                    fluid.Footprint(at,Vector2.up,radius,1,strength*0.49f);
                }
                fluid.Encode(colors);
                map.SetPixels32(colors);map.Apply(false,false);
            }
            var shift=travel+velocity*(float)(pv.Time-lastStep);
            pv.WaterOrigin=offset-(x*shift.x+y*shift.y)*0.001f; pv.WaterOrigin.w=1000f/fluid.Span;
            pv.WaterEast=x; pv.Ripples=map;
            pv.PatchSamples=colors;
            pv.PatchAtEye=WindSwell.LocalHeight(colors,fluid.Size,pv.WaterOrigin,x,y,false);
        }
    }
}
