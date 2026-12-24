using ReAtmo.RenderCore;
using UnityEngine;
using System.Diagnostics;

namespace ReAtmo
{
    // Anchored in body space so floating-origin changes do not invalidate the cache.
    internal sealed class TerrainPatch
    {
        const int N=24;
        const float Cell=1.25f, Span=Cell*N;
        readonly float[] heights=new float[N*N];
        readonly byte[] depths=new byte[N*N];
        readonly Color32[] mask=new Color32[N*N];
        CelestialBody owner;
        Texture2D texture;
        Vector3 center, east, north;
        int cursor, frame=-1;
        float refresh;
        Vector3 oldSun,oldWind;

        public void Clear()
        {
            if(texture!=null) Object.Destroy(texture);
            texture=null; owner=null; cursor=0;
        }

        public void Sample(PlanetView pv,CelestialBody body,Vector3 wind)
        {
            if(body.pqsController==null || pv.CameraPosKm.magnitude-pv.RadiusKm>18f) return;
            var local=pv.WorldToBody;
            Vector3 pos=local.MultiplyVector(pv.CameraPosKm);
            Vector3 anchor=pos.normalized*pv.RadiusKm;
            if(owner!=body || (anchor-center).sqrMagnitude>36)
            {
                owner=body; center=anchor; cursor=0; refresh=0;
                east=Vector3.Cross(Mathf.Abs(center.y)<0.98f*pv.RadiusKm?Vector3.up:Vector3.right,center).normalized;
                north=Vector3.Cross(center,east).normalized;
            }
            var inv=local.transpose;
            if(cursor<N*N && frame!=Time.frameCount)
            {
                frame=Time.frameCount;
                long end=Stopwatch.GetTimestamp()+Stopwatch.Frequency/4000;
                for(int i=0;i<8 && cursor<N*N;i++)
                {
                    Vector3 p=center+Cell*((cursor%N-11.5f)*east+(cursor/N-11.5f)*north);
                    Vector3d world=body.position+(Vector3d)inv.MultiplyVector(p)*1000;
                    double h=body.TerrainAltitude(body.GetLatitude(world),body.GetLongitude(world),true);
                    depths[cursor]=(byte)Mathf.RoundToInt(255*Mathf.Sqrt(Mathf.Clamp01(-(float)h/310f)));
                    heights[cursor++]=Mathf.Clamp((float)h*0.001f,0,16);
                    if(Stopwatch.GetTimestamp()>=end) break;
                }
            }
            if(cursor<N*N) return;
            if(texture==null) texture=new Texture2D(N,N,TextureFormat.RGBA32,false,true)
                {filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
            if(Time.realtimeSinceStartup>=refresh)
            {
                var sun=local.MultiplyVector(pv.SunDir);
                var air=local.MultiplyVector(wind).normalized;
                if(refresh==0 || (sun-oldSun).sqrMagnitude>0.0001f || (air-oldWind).sqrMagnitude>0.005f)
                {
                    oldSun=sun;oldWind=air;
                    Vector2 light=new Vector2(Vector3.Dot(east,sun),Vector3.Dot(north,sun));
                    Vector2 lee=new Vector2(-Vector3.Dot(east,air),-Vector3.Dot(north,air));
                    float slope=Cell*Mathf.Max(0,Vector3.Dot(sun,center.normalized))/Mathf.Max(0.01f,light.magnitude);
                    light.Normalize();
                    for(int k=0;k<N*N;k++)
                    {
                        float h=heights[k];
                        float shade=Ridge(k,light,slope,Cell*Cell/(2*pv.RadiusKm));
                        float barrier=Ridge(k,lee,0.09f);
                        Color32 value=new Color(h/16,shade/16,Mathf.Clamp01((barrier-h-0.4f)*0.45f)*0.63f,1);
                        value.a=depths[k];
                        mask[k]=value;
                    }
                    texture.SetPixels32(mask); texture.Apply(false,false);
                }
                refresh=Time.realtimeSinceStartup+1;
            }
            Vector4 e=inv.MultiplyVector(east)/Span,n=inv.MultiplyVector(north)/Span;
            e.w=0.5f+Vector3.Dot(pos-center,east)/Span;
            n.w=0.5f+Vector3.Dot(pos-center,north)/Span;
            pv.TerrainEast=e; pv.TerrainNorth=n; pv.Terrain=texture;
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
