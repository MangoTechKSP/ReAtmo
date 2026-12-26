using System;
using System.Diagnostics;
using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo
{
    // PQS exposes sea-level water and terrain, not a hydrology network.
    // Classify small enclosed basins and narrow crossings conservatively.
    internal sealed class InlandIce
    {
        internal const int Side=48;
        const int Count=Side*Side, Half=Side/2;
        const float Cell=.125f, Span=Side*Cell;
        readonly int[] missing=new int[Count];
        readonly BasinMask mask=new BasinMask();
        float[] heights=new float[Count], spare=new float[Count];
        Vector3 centre, east, north, publishedCentre, publishedEast, publishedNorth;
        CelestialBody owner;
        Texture2D texture;
        bool published, classifying, preview;
        int remaining, frame=-1;
        double solarTime=double.NaN;
        float pastDeclination;

        public void Clear()
        {
            if(texture!=null) UnityEngine.Object.Destroy(texture);
            texture=null;
            owner=null;
            centre=Vector3.zero;
            solarTime=double.NaN;
            published=classifying=preview=false;
            remaining=0;
        }

        static float Ramp(float x)
        {
            x=Math.Min(1,Math.Max(0,x));
            return x*x*(3-2*x);
        }

        // Compare the present with an earlier point on this body's orbit.
        // For identical spring and autumn temperatures only warming water
        // with an earlier freeze can release broken ice.
        internal static void Phase(float kelvin,float previous,out float pack,out float thaw)
        {
            float lagged=0.65f*kelvin+0.35f*previous;
            pack=Ramp((274-lagged)/5.5f)*Ramp((277-kelvin)/4);
            thaw=Ramp((kelvin-previous-0.3f)/2.7f)*Ramp((273.5f-previous)/4)*
                Ramp((kelvin-269.5f)/3.5f)*Ramp((278-kelvin)/4);
        }

        float PreviousSun(PlanetView view,CelestialBody body,float current)
        {
            var orbit=body.orbit;
            var sun=Sun.Instance;
            if(orbit==null || sun==null || sun.sun==null || orbit.referenceBody!=sun.sun ||
                !(orbit.period>0) || double.IsInfinity(orbit.period)) return current;
            if(double.IsNaN(solarTime) || view.Time<solarTime || view.Time-solarTime>orbit.period/16384)
            {
                solarTime=view.Time;
                // Orbit reports a Z-up relative position. Convert it into
                // today's world frame before projecting onto the spin axis.
                Vector3 past=(Vector3)(-orbit.getRelativePositionAtUT(view.Time-orbit.period/16).xzy).normalized;
                pastDeclination=past.sqrMagnitude>.9f ? view.WorldToBody.MultiplyVector(past).y : current;
            }
            return pastDeclination;
        }

        public void Populate(PlanetView view,CelestialBody body,float altitude)
        {
            if(owner!=body) { Clear(); owner=body; }
            if(altitude>6 || altitude<-.01f || (body.bodyName!="Kerbin" && body.bodyName!="Earth")) return;
            Vector3 eye=view.WorldToBody.MultiplyVector(view.CameraPosKm);
            Vector3 radial=eye.normalized;
            float sun=view.WorldToBody.MultiplyVector(view.SunDir.normalized).y;
            float kelvin=SeasonalClimate.SeaLevelKelvin(radial.y,sun);
            if(kelvin>=278) return;
            float before=SeasonalClimate.SeaLevelKelvin(radial.y,PreviousSun(view,body,sun));
            Phase(kelvin,before,out float pack,out float thaw);
            if(pack+thaw<.001f) return;

            Vector3 anchor=radial*view.RadiusKm;
            Matrix4x4 inv=view.WorldToBody.transpose;
            if(frame!=Time.frameCount)
            {
                frame=Time.frameCount;
                long end=Stopwatch.GetTimestamp()+Stopwatch.Frequency/5000;
                bool active=remaining>0 || classifying;
                if(centre==Vector3.zero || (anchor-centre).sqrMagnitude>(active ? 4f : .64f))
                {
                    Begin(anchor,!active);
                }
                Advance(body,inv,end);
            }
            if(!published || (anchor-publishedCentre).sqrMagnitude>9) return;
            Vector4 e=inv.MultiplyVector(publishedEast)/Span, n=inv.MultiplyVector(publishedNorth)/Span;
            e.w=.5f+Vector3.Dot(eye-publishedCentre,publishedEast)/Span;
            n.w=.5f+Vector3.Dot(eye-publishedCentre,publishedNorth)/Span;
            float fade=Ramp((6-altitude)/2);
            view.InlandEast=e;
            view.InlandNorth=n;
            view.InlandMask=texture;
            view.InlandState=new Vector4(pack*fade,thaw*fade,(float)(view.Time%4096),1);
        }

        void Begin(Vector3 anchor,bool reuse)
        {
            int dx=Mathf.RoundToInt(Vector3.Dot(anchor-centre,east)/Cell);
            int dy=Mathf.RoundToInt(Vector3.Dot(anchor-centre,north)/Cell);
            reuse&=Math.Abs(dx)<Half && Math.Abs(dy)<Half && (anchor-centre).sqrMagnitude<9 &&
                Vector3.Dot(anchor.normalized,Vector3.Cross(east,north))>.9998f;
            if(reuse)
            {
                centre+=Cell*(dx*east+dy*north);
                var old=spare; spare=heights; heights=old;
            }
            else
            {
                centre=anchor;
                east=Vector3.Cross(Math.Abs(anchor.normalized.y)<.98f ? Vector3.up : Vector3.right,anchor).normalized;
                north=Vector3.Cross(centre,east).normalized;
            }
            if((anchor-publishedCentre).sqrMagnitude>9) published=false;
            classifying=false;
            preview=!published && !reuse;
            remaining=0;
            for(int k=0;k<Count;k++)
            {
                int x=k%Side,y=k/Side;
                if(reuse && (uint)(x+dx)<Side && (uint)(y+dy)<Side)
                    heights[k]=spare[x+dx+(y+dy)*Side];
                else if(!preview || !Inside(x,y,Side/4)) missing[remaining++]=k;
            }
            // Publish the central 3 km first on a cold survey.
            if(preview)
                for(int y=Side/4;y<3*Side/4;y++)
                    for(int x=Side/4;x<3*Side/4;x++) missing[remaining++]=x+y*Side;
        }

        static bool Inside(int x,int y,int inset) =>
            x>=inset && x<Side-inset && y>=inset && y<Side-inset;

        void Advance(CelestialBody body,Matrix4x4 inv,long end)
        {
            for(int i=0;i<16 && remaining>0 && !classifying;i++)
            {
                if(Stopwatch.GetTimestamp()>=end) return;
                int k=missing[--remaining];
                Vector3 p=centre+Cell*((k%Side-Half+.5f)*east+(k/Side-Half+.5f)*north);
                Vector3d world=body.position+(Vector3d)inv.MultiplyVector(p)*1000;
                double h=body.TerrainAltitude(body.GetLatitude(world),body.GetLongitude(world),true);
                heights[k]=(float)h;
                if(remaining==0 || (preview && remaining==Count-Half*Half))
                {
                    mask.Begin(heights,preview ? Side/4 : 0);
                    classifying=true;
                }
            }
            while(classifying && Stopwatch.GetTimestamp()<end)
            {
                if(!mask.Step()) continue;
                classifying=preview=false;
                published=mask.HasIce;
                if(!published) return;
                if(texture==null) texture=new Texture2D(Side,Side,TextureFormat.RGBA32,false,true)
                    {name="ReAtmo inland water",filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp,
                     hideFlags=HideFlags.HideAndDontSave};
                texture.SetPixels32(mask.Pixels);
                texture.Apply(false,false);
                publishedCentre=centre;
                publishedEast=east;
                publishedNorth=north;
            }
        }

        // Each component must close within the survey or have two separated
        // narrow outlets. A single beach and open ocean fail both tests.
        // Split flood fill and encoding across frames just like PQS sampling.
        internal sealed class BasinMask
        {
            internal readonly Color32[] Pixels=new Color32[Count];
            internal bool HasIce { get; private set; }
            readonly bool[] seen=new bool[Count];
            readonly int[] queue=new int[Count];
            float[] heights;
            bool invalid;
            int inset, scan, head, tail, paint, edges, contacts;
            double sx,sy,sxx,syy,sxy,sd,sdx,sdy;
            Color32 colour;

            internal void Begin(float[] samples,int border=0)
            {
                heights=samples;
                inset=border;
                scan=head=tail=paint=0;
                HasIce=invalid=false;
                Array.Clear(seen,0,Count);
                Array.Clear(Pixels,0,Count);
            }

            void Visit(int k)
            {
                if(seen[k]) return;
                seen[k]=true;
                if(float.IsNaN(heights[k]) || float.IsInfinity(heights[k])) { invalid=true; return; }
                if(heights[k]<-.05f) queue[tail++]=k;
            }

            void Flood(int k)
            {
                int x=k%Side,y=k/Side;
                double depth=-heights[k];
                sx+=x; sy+=y; sxx+=x*x; sxy+=x*y; syy+=y*y;
                sd+=depth; sdx+=x*depth; sdy+=y*depth;
                if(x>inset) Visit(k-1); else { edges|=1; contacts++; }
                if(x<Side-1-inset) Visit(k+1); else { edges|=2; contacts++; }
                if(y>inset) Visit(k-Side); else { edges|=4; contacts++; }
                if(y<Side-1-inset) Visit(k+Side); else { edges|=8; contacts++; }
            }

            bool Classify()
            {
                if(tail<4 || contacts>24 || double.IsInfinity(sd)) return false;
                // Principal axes of the surveyed water footprint, in cells.
                double xx=sxx/tail-sx*sx/(tail*tail), yy=syy/tail-sy*sy/(tail*tail);
                double xy=sxy/tail-sx*sy/(tail*tail);
                double delta=Math.Sqrt((xx-yy)*(xx-yy)+4*xy*xy);
                double width=Math.Sqrt(Math.Max(1,1+6*(xx+yy-delta)));
                double length=Math.Sqrt(1+6*(xx+yy+delta));
                bool channel=width<=11 && length>2.6*width && length>=9;
                if(edges!=0 && (!channel || ((edges&3)!=3 && (edges&12)!=12))) return false;
                // Orient the long axis towards deeper water. The result is a
                // visual drift estimate, not a measurement of discharge.
                double angle=.5*Math.Atan2(2*xy,xx-yy);
                double u=Math.Cos(angle),v=Math.Sin(angle);
                if(u*(sdx-sx*sd/tail)+v*(sdy-sy*sd/tail)<-0.001) { u=-u; v=-v; }
                colour=new Color32(255,(byte)(channel ? 255 : 0),
                    (byte)Math.Round(127.5*(1+u)),(byte)Math.Round(127.5*(1+v)));
                return true;
            }

            internal bool Step()
            {
                for(int i=0;i<64;i++)
                {
                    if(invalid) { HasIce=false; return true; }
                    if(head<tail)
                    {
                        Flood(queue[head++]);
                        if(head==tail && !Classify()) paint=tail;
                    }
                    else if(paint<tail)
                    {
                        Pixels[queue[paint++]]=colour;
                        HasIce=true;
                    }
                    else
                    {
                        if(scan>=Count) return true;
                        int k=scan++;
                        if(seen[k] || !Inside(k%Side,k/Side,inset)) continue;
                        head=tail=paint=edges=contacts=0;
                        sx=sy=sxx=syy=sxy=sd=sdx=sdy=0;
                        Visit(k);
                    }
                }
                return false;
            }
        }
    }
}
