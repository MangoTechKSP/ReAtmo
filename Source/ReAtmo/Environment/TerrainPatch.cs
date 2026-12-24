using ReAtmo.RenderCore;
using UnityEngine;
using System.Diagnostics;

namespace ReAtmo
{
    // Anchored in body space so floating-origin changes do not invalidate the cache.
    internal sealed class TerrainPatch
    {
        const int N=24, Inner=8, Inset=(N-Inner)/2;
        // First publish the centre of a cold survey. Never extrapolate a
        // peak into an unsampled valley or spend an extra PQS query.
        bool centreFirst, centreReady;
        Texture2D centreTexture;
        Color32[] centreMask;
        Vector4 centreRelief;
        const float Cell=1.25f, Span=Cell*N;
        float[] heights=new float[N*N], spareHeights=new float[N*N];
        byte[] depths=new byte[N*N], spareDepths=new byte[N*N];
        readonly int[] missing=new int[N*N];
        int remaining;
        bool published, directionalReady, liftReady;
        float lastSpeed;
        Vector3 shownCenter,shownEast,shownNorth,groundCenter,shownGround;
        readonly Color32[] mask=new Color32[N*N];
        CelestialBody owner;
        Texture2D texture,fogTexture;
        bool fogDirty;
        Color32[] fogMask;
        Vector3 center, east, north;
        int frame=-1;
        float refresh;
        Vector3 oldSun,oldWind;
        Vector4 relief;
        readonly float[] shelter=new float[N*N];

        public void Clear()
        {
            if(centreTexture!=null) Object.Destroy(centreTexture);
            centreTexture=null;
            centreFirst=centreReady=false;
            if(texture!=null) Object.Destroy(texture);
            if(fogTexture!=null) Object.Destroy(fogTexture);
            texture=fogTexture=null; owner=null; remaining=0; published=false;
        }

        // Keep the same tangent lattice across small moves. A five-column shift
        // needs 120 new PQS queries instead of all 576. Rebase periodically so
        // the plane remains close to the sphere, especially on smaller bodies.
        void Begin(Vector3 anchor,float radius,bool canReuse,bool clearance)
        {
            int dx=0,dy=0;
            if(canReuse)
            {
                Vector3 d=anchor-center;
                dx=Mathf.RoundToInt(Vector3.Dot(d,east)/Cell);
                dy=Mathf.RoundToInt(Vector3.Dot(d,north)/Cell);
                canReuse=Mathf.Abs(dx)<N && Mathf.Abs(dy)<N &&
                    Vector3.Dot(anchor,Vector3.Cross(east,north))>0.9992f*radius;
            }
            if(canReuse)
            {
                center+=Cell*(dx*east+dy*north);
                var h=spareHeights; spareHeights=heights; heights=h;
                var b=spareDepths; spareDepths=depths; depths=b;
            }
            else
            {
                dx=dy=0;
                center=anchor;
                east=Vector3.Cross(Mathf.Abs(center.y)<0.98f*radius?Vector3.up:Vector3.right,center).normalized;
                north=Vector3.Cross(center,east).normalized;
            }
            groundCenter=center.normalized*radius;
            remaining=0; refresh=0;
            centreReady=false;
            centreFirst=clearance && !published && !canReuse;
            for(int i=0;i<N*N;i++)
            {
                int x=i%N+dx,y=i/N+dy;
                if(canReuse && (uint)x<N && (uint)y<N)
                {
                    heights[i]=spareHeights[x+y*N];
                    depths[i]=spareDepths[x+y*N];
                }
                else if(!centreFirst || (uint)(x-Inset)>=Inner || (uint)(y-Inset)>=Inner)
                    missing[remaining++]=i;
            }
            if(centreFirst)
            {
                for(int y=Inset;y<Inset+Inner;y++)
                    for(int x=Inset;x<Inset+Inner;x++) missing[remaining++]=y*N+x;
            }
        }

        public void Sample(PlanetView pv,CelestialBody body,Vector3 wind)
        {
            if(body.pqsController==null || pv.CameraPosKm.magnitude-pv.RadiusKm>32f) return;
            // Water, snow and basin fog need static relief even with shadows off.
            // A pending patch may still bind the previous, unshaded texture.
            // B may contain a lee deficit instead of ascent after a toggle.
            if(!pv.TerrainShadows && directionalReady) directionalReady=liftReady=false;
            if(!pv.TerrainLift) liftReady=false;
            var local=pv.WorldToBody;
            Vector3 pos=local.MultiplyVector(pv.CameraPosKm);
            Vector3 anchor=pos.normalized*pv.RadiusKm;
            float moved=(anchor-groundCenter).sqrMagnitude;
            if(owner!=body || moved>(remaining==0 ? 36 : 225))
            {
                if(owner!=body || (anchor-shownGround).sqrMagnitude>225) published=false;
                Begin(anchor,pv.RadiusKm,owner==body && remaining==0,pv.CloudClearance);
                owner=body;
            }
            var inv=local.transpose;
            if(remaining>0 && frame!=Time.frameCount)
            {
                frame=Time.frameCount;
                long end=Stopwatch.GetTimestamp()+Stopwatch.Frequency/4000;
                for(int i=0;i<8 && remaining>0;i++)
                {
                    int cursor=missing[--remaining];
                    Vector3 p=center+Cell*((cursor%N-11.5f)*east+(cursor/N-11.5f)*north);
                    Vector3d world=body.position+(Vector3d)inv.MultiplyVector(p)*1000;
                    double h=body.TerrainAltitude(body.GetLatitude(world),body.GetLongitude(world),true);
                    depths[cursor]=(byte)Mathf.RoundToInt(255*Mathf.Sqrt(Mathf.Clamp01(-(float)h/310f)));
                    heights[cursor]=double.IsNaN(h) || double.IsInfinity(h) ? 0 : Mathf.Max(0,(float)h*0.001f);
                    if(Stopwatch.GetTimestamp()>=end) break;
                }
            }
            if(remaining>0)
            {
                if(centreFirst && pv.CloudClearance && remaining<=N*N-Inner*Inner)
                    BindCentre(pv,pos,inv,anchor);
                else Bind(pv,pos,inv,anchor);
                return;
            }
            if(texture==null) texture=new Texture2D(N,N,TextureFormat.RGBA32,false,true)
                {filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
            bool directional=pv.TerrainShadows || pv.TerrainLift;
            if(refresh==0 || (directional && (pv.TerrainShadows!=directionalReady || pv.TerrainLift!=liftReady ||
                Time.realtimeSinceStartup>=refresh)))
            {
                if(refresh==0) PrepareRelief();
                var sun=local.MultiplyVector(pv.SunDir);
                var air=local.MultiplyVector(wind).normalized;
                float speed=pv.TerrainLift ? Mathf.Min(wind.magnitude,35) : 0;
                bool shadeChanged=refresh==0 || (pv.TerrainShadows &&
                    (!directionalReady || (sun-oldSun).sqrMagnitude>0.0001f));
                bool flowChanged=refresh==0 || pv.TerrainShadows!=directionalReady ||
                    pv.TerrainLift!=liftReady || (air-oldWind).sqrMagnitude>0.005f ||
                    Mathf.Abs(speed-lastSpeed)>.75f;
                if(shadeChanged || flowChanged)
                {
                    directionalReady=pv.TerrainShadows;
                    liftReady=pv.TerrainLift;
                    // Measure cumulative motion from the last actual update
                    // of each channel, even during a sequence of gusts.
                    if(shadeChanged) oldSun=sun;
                    if(flowChanged) { oldWind=air; lastSpeed=speed; }
                    Vector2 light=new Vector2(Vector3.Dot(east,sun),Vector3.Dot(north,sun));
                    Vector2 lee=new Vector2(-Vector3.Dot(east,air),-Vector3.Dot(north,air));
                    float slope=Cell*Mathf.Max(0,Vector3.Dot(sun,center.normalized))/Mathf.Max(0.01f,light.magnitude);
                    light.Normalize();
                    for(int k=0;k<N*N;k++)
                    {
                        float h=heights[k];
                        if(shadeChanged)
                        {
                            float shade=directionalReady ? Ridge(k,light,slope,Cell*Cell/(2*pv.RadiusKm)) : 0;
                            Color32 value=new Color((h-relief.y)/relief.x,Mathf.Clamp01((shade-relief.y)/relief.x),0,1);
                            value.a=depths[k];
                            value.b=mask[k].b;
                            mask[k]=value;
                        }
                        if(!flowChanged) continue;
                        float barrier=directionalReady ? Ridge(k,lee,0.09f) : 0;
                        float deficit=Mathf.Clamp01((barrier-h-0.4f)*0.45f);
                        // Approximate w = horizontal wind dot terrain gradient.
                        // Use the other half of B for ascent, retaining the
                        // existing leeward shading and separate fog mask.
                        if(liftReady && deficit<=0)
                        {
                            int x=k%N, y=k/N;
                            float dx=heights[x<N-1?k+1:k]-heights[x>0?k-1:k];
                            float dy=heights[y<N-1?k+N:k]-heights[y>0?k-N:k];
                            float climb=-speed*(lee.x*dx+lee.y*dy)/(2*Cell);
                            deficit=-Mathf.SmoothStep(0,1,Mathf.InverseLerp(.24f,4.5f,climb));
                        }
                        mask[k].b=(byte)Mathf.RoundToInt(128+deficit*127);
                    }
                    texture.SetPixels32(mask); texture.Apply(false,false);
                    fogDirty|=shadeChanged;
                    shownGround=groundCenter; shownCenter=center; shownEast=east; shownNorth=north; published=true;
                }
                refresh=Time.realtimeSinceStartup+1;
            }
            Bind(pv,pos,inv,anchor);
        }

        void BindCentre(PlanetView pv,Vector3 pos,Matrix4x4 inv,Vector3 anchor)
        {
            const float width=Inner*Cell;
            if((anchor-groundCenter).sqrMagnitude>width*width*.25f) return;
            if(!centreReady)
            {
                centreReady=true;
                float low=float.MaxValue,high=0;
                for(int i=0;i<Inner*Inner;i++)
                {
                    float h=heights[(i/Inner+Inset)*N+(i%Inner+Inset)];
                    low=Mathf.Min(low,h); high=Mathf.Max(high,h);
                }
                centreRelief=new Vector4(Mathf.Max(.25f,high-low),low,0,0);
                // A flat sea cannot intersect a positive cloud base.
                if(high<=0) { centreFirst=false; return; }
                if(centreTexture==null)
                {
                    centreTexture=new Texture2D(Inner,Inner,TextureFormat.RGBA32,false,true)
                        {filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
                    centreMask=new Color32[Inner*Inner];
                }
                for(int i=0;i<Inner*Inner;i++)
                {
                    int k=(i/Inner+Inset)*N+(i%Inner+Inset);
                    byte elevation=(byte)Mathf.RoundToInt(255*(heights[k]-low)/centreRelief.x);
                    centreMask[i]=new Color32(elevation,0,128,depths[k]);
                }
                centreTexture.SetPixels32(centreMask);
                centreTexture.Apply(false,false);
            }
            Vector4 e=inv.MultiplyVector(east)/width,n=inv.MultiplyVector(north)/width;
            e.w=.5f+Vector3.Dot(pos-center,east)/width;
            n.w=.5f+Vector3.Dot(pos-center,north)/width;
            pv.TerrainEast=e; pv.TerrainNorth=n; pv.Terrain=centreTexture;
            pv.TerrainRelief=centreRelief;
            pv.TerrainShadows=pv.TerrainLift=false;
        }

        void Bind(PlanetView pv,Vector3 pos,Matrix4x4 inv,Vector3 anchor)
        {
            if(!published || (anchor-shownGround).sqrMagnitude>225) return;
            Vector4 e=inv.MultiplyVector(shownEast)/Span,n=inv.MultiplyVector(shownNorth)/Span;
            e.w=0.5f+Vector3.Dot(pos-shownCenter,shownEast)/Span;
            n.w=0.5f+Vector3.Dot(pos-shownCenter,shownNorth)/Span;
            pv.TerrainEast=e; pv.TerrainNorth=n; pv.Terrain=texture;
            pv.TerrainRelief=relief;
            pv.TerrainShadows &= directionalReady;
            pv.TerrainLift &= liftReady;
        }

        // Only the atmospheric pass needs the shelter channel. Supply a
        // second 2.25 KiB map on demand and use the existing terrain sampler.
        // The cloud pass always reads its independent lee-side moisture deficit.
        public void BindFog(PlanetView pv)
        {
            if(!published || pv.Terrain!=texture || pv.Terrain==null || relief.z<=0) return;
            if(fogTexture==null)
            {
                fogTexture=new Texture2D(N,N,TextureFormat.RGBA32,false,true)
                    {filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
                fogDirty=true;
            }
            if(fogDirty)
            {
                // Preserve cloud B for sun-only updates. Fog needs the same
                // shadow in G but its shelter depends only on static terrain.
                if(fogMask==null) fogMask=new Color32[N*N];
                for(int k=0;k<N*N;k++)
                {
                    fogMask[k]=mask[k];
                    fogMask[k].b=(byte)Mathf.RoundToInt(128-127*shelter[k]);
                }
                fogTexture.SetPixels32(fogMask); fogTexture.Apply(false,false);
                fogDirty=false;
            }
            pv.FogTerrain=fogTexture;
            pv.TerrainRelief.w=1;
        }

        void PrepareRelief()
        {
            float low=heights[0],high=low,ceiling=0;
            for(int k=0;k<N*N;k++)
            {
                float h=heights[k];
                low=Mathf.Min(low,h); high=Mathf.Max(high,h);
                int x=k%N,y=k/N;
                // Require raised terrain on opposite sides. A single mountain
                // flank, the open sea and a flat plateau cannot trap cold air.
                float sill=0;
                if(x>=3 && x<N-3) sill=Mathf.Min(heights[k-3],heights[k+3]);
                if(y>=3 && y<N-3) sill=Mathf.Max(sill,Mathf.Min(heights[k-3*N],heights[k+3*N]));
                if(x>=6 && x<N-6) sill=Mathf.Max(sill,Mathf.Min(heights[k-6],heights[k+6]));
                if(y>=6 && y<N-6) sill=Mathf.Max(sill,Mathf.Min(heights[k-6*N],heights[k+6*N]));
                shelter[k]=h>0 && depths[k]==0 ? Mathf.InverseLerp(0.055f,0.48f,sill-h) : 0;
                if(shelter[k]>0) ceiling=Mathf.Max(ceiling,h);
            }
            // Local encoding retains metre-scale relief on a high plateau.
            relief=new Vector4(Mathf.Max(0.25f,high-low),low,ceiling,0);
        }

        float Ridge(int k,Vector2 dir,float drop,float curvature=0)
        {
            float high=0;
            int column=k%N, row=k/N;
            for(int j=1;j<=10;j++)
            {
                float px=column+dir.x*j,py=row+dir.y*j;
                if(px<0 || px>N-1 || py<0 || py>N-1) break;
                int x=Mathf.Min(N-2,(int)px), y=Mathf.Min(N-2,(int)py);
                int a=y*N+x;
                // The in-bounds ray and the final cell clamp keep both weights in [0, 1].
                float wx=px-x, wy=py-y;
                float near=heights[a], far=heights[a+N];
                near+=(heights[a+1]-near)*wx;
                far+=(heights[a+N+1]-far)*wx;
                float h=near+(far-near)*wy;
                high=Mathf.Max(high,h-(drop+curvature*j)*j);
            }
            return high;
        }
    }
}
