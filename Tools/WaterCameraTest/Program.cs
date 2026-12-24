using System;
using UnityEngine;
using ReAtmo.RenderCore;

// Offline regression. Compile with SurfacePatch, ShallowWater, WindSwell and
// WaterTrail against UnityEngine.CoreModule.dll. No game or graphics context.
namespace ReAtmo
{
    static class Object
    {
        public static void Destroy(Texture2D t) {}
        public static void DestroyImmediate(Texture2D t) {}
    }
    static class Application { public static bool isPlaying => false; }
    public sealed class Texture2D
    {
        public string name;
        public FilterMode filterMode;
        public TextureWrapMode wrapMode;
        public HideFlags hideFlags;
        public int uploads;
        public Texture2D(int w,int h,TextureFormat format,bool mip,bool linear) {}
        public void SetPixels32(Color32[] data) {}
        public void Apply(bool mip,bool discard) { uploads++; }
    }
    public struct Matrix4x4
    {
        public static Matrix4x4 identity => default(Matrix4x4);
        public Matrix4x4 transpose => this;
        public Vector3 MultiplyVector(Vector3 p) => p;
    }
    public sealed class PlanetView
    {
        public double Time;
        public Matrix4x4 WorldToBody=Matrix4x4.identity;
        public Vector3 WaterEast=Vector3.right,TrailEast,TrailNorth,CameraPosKm=Vector3.zero;
        public Vector4 WaterOrigin,TrailOrigin;
        public Texture2D Ripples,WaterTrail;
        public Color32[] PatchSamples,TrailSamples;
        public float PatchAtEye,TrailAtEye;
    }
    sealed class Vessel
    {
        public bool Splashed=true;
        public Vector3 srf_velocity=Vector3.right*7;
        public Vector3 GetWorldPos3D() => Vector3.zero;
        public readonly System.Collections.Generic.List<Part> parts=new System.Collections.Generic.List<Part>();
        public Vessel mainBody => this;
        public double Radius=600000;
        public double gravParameter => 9.81*Radius*Radius;
    }
    sealed class Part
    {
        public bool GroundContact => false;
        public double submergedPortion => 0;
        public Part transform => this;
        public Vector3 position => Vector3.zero;
    }
    sealed class EngineWind
    {
        public int Count => 0;
        public ExhaustJet[] Jets => null;
    }
    sealed class ExhaustJet
    {
        public float GroundSpeed => 0;
        public float Width => 0;
        public float Impact => 0;
        public Vector3 Ground => Vector3.zero;
    }

    static class WaterCameraTest
    {
        static void Main()
        {
            var patch=new SurfacePatch();
            var trail=new WaterTrail();
            var vessel=new Vessel();
            Func<double,float,PlanetView> draw=(time,cameraX)=>
            {
                var v=new PlanetView { Time=time };
                patch.Update(v,vessel,Vector3.left*(cameraX*.001f),Vector3.up,null,new Vector4(0,0,4,.81f),4,0,0);
                trail.Emit(new Vector3(0,600000,0),Vector3.right,time,4,7,.81f,true);
                trail.Populate(v,cameraX,600000,0);
                return v;
            };
            draw(50,0);
            // 14 ticks at the finest resolution, with a budget of 8.
            PlanetView far=draw(50.2,0);
            var initial=(Color32[])far.PatchSamples.Clone();
            int uploads=far.Ripples.uploads;
            int paints=far.WaterTrail.uploads;
            for(int i=0;i<8;i++)
            {
                float dx=i<2 ? 0 : i;
                PlanetView near=draw(50.2,dx);
                int changed=0;
                for(int j=0;j<initial.Length;j++)
                    if(!initial[j].Equals(near.PatchSamples[j])) changed++;
                if(changed!=0 || near.Ripples!=far.Ripples || near.Ripples.uploads!=uploads ||
                   near.WaterTrail!=far.WaterTrail || near.WaterTrail.uploads!=paints)
                    throw new Exception("Repeated UT changed "+changed+" pixels, uploads "+uploads+" -> "+near.Ripples.uploads);
                if(Mathf.Abs(near.WaterOrigin.x-far.WaterOrigin.x+dx*.001f)>1e-6f ||
                   Mathf.Abs(near.TrailOrigin.x-far.TrailOrigin.x+dx*.001f)>1e-6f)
                    throw new Exception("Stale camera-relative origin");
                if(dx==7 && Mathf.Abs(near.PatchAtEye-far.PatchAtEye)<.05f)
                    throw new Exception("Stale local eye height");
            }
            if(draw(50.22,0).Ripples.uploads!=uploads+1) throw new Exception("Did not resume");
            Console.WriteLine("Water cameras passed: one upload per UT, moving eye, shared maps, resume.");
        }
    }
}
