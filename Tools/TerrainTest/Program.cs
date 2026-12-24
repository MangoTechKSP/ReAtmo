using System;
using UnityEngine;
using ReAtmo.RenderCore;

// Offline regression. Compile this file together with TerrainPatch.cs against
// UnityEngine.CoreModule.dll. The synthetic body uses a fixed identity frame.
namespace ReAtmo.RenderCore
{
    sealed class PlanetView
    {
        public Vector3 CameraPosKm, SunDir;
        public float RadiusKm;
        public Matrix4x4 WorldToBody = Matrix4x4.identity;
        public bool TerrainShadows, TerrainLift, CloudClearance;
        public Texture2D Terrain, FogTerrain;
        public Vector4 TerrainEast, TerrainNorth, TerrainRelief;
    }
}

namespace ReAtmo
{
    struct Matrix4x4
    {
        public static Matrix4x4 identity => default(Matrix4x4);
        public Matrix4x4 transpose => this;
        public Vector3 MultiplyVector(Vector3 p) => p;
    }
    static class Time { public static int frameCount; public static float realtimeSinceStartup; }
    static class Object { public static void Destroy(Texture2D t) {} }
    sealed class Texture2D
    {
        public FilterMode filterMode;
        public TextureWrapMode wrapMode;
        public int uploads;
        public Color32[] pixels;
        public Texture2D(int w, int h, TextureFormat format, bool mip, bool linear) {}
        public void SetPixels32(Color32[] data) { pixels = (Color32[])data.Clone(); }
        public void Apply(bool mip, bool discard) { uploads++; }
    }
    struct Vector3d
    {
        public Vector3 p;
        public static explicit operator Vector3d(Vector3 p) => new Vector3d { p=p };
        public static Vector3d operator *(Vector3d p, float scale) => (Vector3d)(p.p*scale);
        public static Vector3d operator +(Vector3d a, Vector3d b) => (Vector3d)(a.p+b.p);
    }
    sealed class CelestialBody
    {
        public object pqsController = new object();
        public Vector3d position = default(Vector3d);
        public int samples;
        public double GetLatitude(Vector3d p) => p.p.y;
        public double GetLongitude(Vector3d p) => p.p.x;
        public double TerrainAltitude(double y, double x, bool ocean)
        {
            samples++;
            return x < -10000 ? -140 : Math.Abs(x) > 3200 ? 6900 : 4200;
        }
    }
    static class Program
    {
        static void Main()
        {
            foreach (float radius in new[] { 600f, 6371f })
            {
                var patch = new TerrainPatch();
                var body = new CelestialBody();
                var pv = new PlanetView { RadiusKm=radius, CameraPosKm=Vector3.forward*(radius+5) };
                Vector3? forcedWind=null;
                Action<bool, Vector3, float> Tick = (shadows, sun, seconds) =>
                {
                    Time.frameCount++;
                    Time.realtimeSinceStartup+=seconds;
                    pv.TerrainShadows=shadows;
                    pv.SunDir=sun;
                    pv.Terrain=pv.FogTerrain=null;
                    patch.Sample(pv,body,forcedWind ?? -sun);
                    patch.BindFog(pv);
                };
                for(int i=0;i<600 && pv.Terrain==null;i++) Tick(false,Vector3.right,0.02f);
                if(body.samples!=576 || pv.FogTerrain==null || pv.TerrainRelief.z<4.1f ||
                   pv.FogTerrain.pixels[12*24+12].b>=128 || pv.Terrain.pixels[0].a==0)
                    throw new Exception("Missing relief, shelter or seabed");
                for(int i=0;i<20;i++) Tick(false,i%2==0 ? Vector3.left : Vector3.right,1.05f);
                Console.WriteLine("Radius {0} km, PQS {1}, terrain/fog uploads {2}/{3}",
                    radius,body.samples,pv.Terrain.uploads,pv.FogTerrain.uploads);
                if(pv.Terrain.uploads!=1 || pv.FogTerrain.uploads!=1 || body.samples!=576)
                    throw new Exception("Unused directional updates");
                Tick(true,Vector3.right,0.01f);
                if(pv.Terrain.uploads!=2 || pv.Terrain.pixels[12*24+12].g<200 || !pv.TerrainShadows)
                    throw new Exception("Missing ridge after enabling shadows");
                Tick(false,Vector3.forward,0.01f);
                Tick(true,Vector3.forward,0.01f);
                if(pv.Terrain.uploads!=3 || pv.Terrain.pixels[12*24+12].g!=0 || body.samples!=576)
                    throw new Exception("Stale ridge after quick toggle");
                // Five columns shift while static data is still needed. The old
                // page must remain usable for fog but cannot cast stale shadows.
                pv.CameraPosKm+=Vector3.right*6.25f;
                Tick(false,Vector3.right,0.01f);
                Tick(true,Vector3.right,0.01f);
                if(pv.FogTerrain==null || pv.TerrainShadows)
                    throw new Exception("Invalid pending-patch binding");
                for(int i=0;i<150 && !pv.TerrainShadows;i++) Tick(true,Vector3.right,0.01f);
                if(!pv.TerrainShadows || body.samples!=576+120 || pv.Terrain.uploads!=4)
                    throw new Exception("Lost sliding cache or failed to refresh shadows");
                // Changing wind reuses the sampled gradient and never
                // changes the static fog/shelter map or the ocean mask.
                int before=body.samples;
                pv.TerrainLift=true;
                Tick(false,Vector3.left*15,1.1f);
                var a=pv.Terrain.pixels;
                var fog=pv.FogTerrain.pixels;
                pv.TerrainLift=true;
                Tick(false,Vector3.right*15,1.1f);
                int upslope=0, reverse=0;
                for(int k=0;k<a.Length;k++)
                {
                    byte b=pv.Terrain.pixels[k].b;
                    if(a[k].b<100 && b>=128) upslope++;
                    if(a[k].b>=128 && b<100) reverse++;
                    if(a[k].a!=pv.Terrain.pixels[k].a || fog[k].b!=pv.FogTerrain.pixels[k].b)
                        throw new Exception("Wind changed bathymetry or fog");
                }
                if(upslope==0 || reverse==0 || body.samples!=before)
                    throw new Exception("Missing windward response or extra surveys");
                Console.WriteLine("Windward cells {0}/{1}, extra terrain probes {2}",upslope,reverse,body.samples-before);
                // Changing wind must not upload the shelter texture. Updating
                // only the sun must preserve the independent ascent channel.
                forcedWind=Vector3.left*15;
                pv.TerrainLift=true;
                Tick(true,Vector3.right,1.1f);
                int uploads=pv.FogTerrain.uploads;
                var reference=pv.Terrain.pixels;
                for(int i=0;i<16;i++)
                {
                    forcedWind=(i%2==0 ? Vector3.right : Vector3.left)*15;
                    Tick(true,Vector3.right,1.1f);
                    for(int k=0;k<reference.Length;k++)
                        if(reference[k].g!=pv.Terrain.pixels[k].g ||
                           reference[k].r!=pv.Terrain.pixels[k].r ||
                           reference[k].a!=pv.Terrain.pixels[k].a)
                            throw new Exception("Wind changed a fixed channel");
                }
                Console.WriteLine("16 gusts, extra shelter uploads {0}",pv.FogTerrain.uploads-uploads);
                if(pv.FogTerrain.uploads!=uploads) throw new Exception("Redundant shelter upload");
                for(int i=0;i<16;i++)
                {
                    Tick(true,i%2==0 ? Vector3.forward : Vector3.right,1.1f);
                    for(int k=0;k<reference.Length;k++)
                        if(reference[k].b!=pv.Terrain.pixels[k].b ||
                           pv.FogTerrain.pixels[k].g!=pv.Terrain.pixels[k].g ||
                           pv.FogTerrain.pixels[k].b!=fog[k].b)
                            throw new Exception("Sun changed wind or shelter");
                }
                if(pv.FogTerrain.uploads!=uploads+16 || before!=body.samples)
                    throw new Exception("Missing solar shadow update or new terrain queries");
                // A small sun change should not be lost to a faster wind update.
                for(int i=1;i<=4;i++)
                {
                    forcedWind=(i%2==0 ? Vector3.left : Vector3.right)*15;
                    Tick(true,(Vector3.right+Vector3.forward*(i*.003f)).normalized,1.1f);
                }
                if(pv.FogTerrain.uploads!=uploads+17) throw new Exception("Lost cumulative solar drift");
                patch.Clear();

                // New flight, two cameras and a high valley at the centre.
                // Query the eight-by-eight inner lattice once, without lending
                // its undecided outer channels to fog or horizon shadows.
                pv.CloudClearance=true;
                pv.CameraPosKm=Vector3.forward*(radius+5);
                body.samples=0;
                int frames=0;
                for(;frames<600 && body.samples<64;frames++)
                {
                    int probes=body.samples;
                    Tick(true,Vector3.right,.02f);
                    patch.Sample(pv,body,Vector3.left);
                    if(body.samples-probes>8) throw new Exception("Survey exceeded frame budget");
                    if(body.samples<64 && pv.Terrain!=null) throw new Exception("Incomplete inner lattice");
                }
                if(pv.Terrain==null || pv.Terrain.pixels.Length!=64 || pv.Terrain.uploads!=1 ||
                    pv.FogTerrain!=null || pv.TerrainShadows || pv.TerrainLift ||
                    Mathf.Abs(pv.TerrainEast.x-.1f)>.00001f || Mathf.Abs(pv.TerrainEast.w-.5f)>.0001f)
                    throw new Exception("Missing cold clearance or stale fog");
                int first=body.samples;
                var inner=pv.Terrain;
                var range=pv.TerrainRelief;
                for(int i=0;i<600 && body.samples<576;i++) Tick(true,Vector3.right,.02f);
                if(pv.Terrain==inner || pv.Terrain==null || body.samples!=576 || inner.uploads!=1 ||
                    pv.FogTerrain==null || !pv.TerrainShadows) throw new Exception("Full survey handoff");
                for(int i=0;i<64;i++)
                {
                    var small=inner.pixels[i];
                    var full=pv.Terrain.pixels[(8+i/8)*24+8+i%8];
                    float h=small.r*range.x/255+range.y;
                    float other=full.r*pv.TerrainRelief.x/255+pv.TerrainRelief.y;
                    if(Mathf.Abs(h-other)>(range.x+pv.TerrainRelief.x)/510+.00001f ||
                        small.a!=full.a || small.b!=128) throw new Exception("Inner handoff mismatch");
                }
                Console.WriteLine("Inner clearance after {0} samples in {1} frames, full after {2}",first,frames,body.samples);
                // Reject reuse after a large jump and do not borrow the
                // previous body's heights or its shelter during a cold start.
                pv.CameraPosKm=Vector3.right*(radius+5);
                Tick(true,Vector3.right,.02f);
                if(pv.Terrain!=null || pv.FogTerrain!=null) throw new Exception("Stale relief on jump");
                body=new CelestialBody();
                pv.CameraPosKm=Vector3.forward*(radius+5);
                Tick(true,Vector3.right,.02f);
                if(pv.Terrain!=null || pv.FogTerrain!=null) throw new Exception("Stale relief on body switch");
                patch.Clear();
            }
        }
    }
}
