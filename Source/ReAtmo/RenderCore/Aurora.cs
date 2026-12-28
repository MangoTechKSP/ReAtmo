using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    // Approximate tilted dipoles, not an ephemeris or a live space-weather
    // feed. Heights in km above the reference sphere, angles in degrees.
    public struct Aurora
    {
        public float Bottom, Top;
        float tilt, longitude, colatitude, width, power;
        bool hydrogen;

        Aurora(float bottom, float top, float tilt, float longitude, float colatitude,
            float width, float power, bool hydrogen)
        {
            Bottom=bottom; Top=top; this.tilt=tilt; this.longitude=longitude;
            this.colatitude=colatitude; this.width=width; this.power=power; this.hydrogen=hydrogen;
        }

        public static Aurora For(string name)
        {
            switch (name)
            {
                case "Kerbin":  return new Aurora(47,105, 11, -68, 19, 2.5f, 1, false);
                case "Earth":   return new Aurora(91,320, 9.4f, -73, 19, 2.2f, 1, false);
                case "Jool":    return new Aurora(145,390, 13, 151, 16, 2, 1.35f, true);
                case "Jupiter": return new Aurora(240,1300, 10, 160, 15, 1.65f, 1.55f, true);
                case "Saturn":  return new Aurora(500,1550, 0.05f, 0, 14, 1.32f, 1.05f, true);
                case "Uranus":  return new Aurora(350,1120, 59, 48, 20, 2, 0.70f, true);
                case "Neptune": return new Aurora(330,1100, 47, -71, 19, 2, 0.78f, true);
                default: return default(Aurora);
            }
        }

        public Vector3 Pole => Quaternion.AngleAxis(-longitude,Vector3.up) *
            (Quaternion.AngleAxis(-tilt,Vector3.forward)*Vector3.up);

        internal bool SkipDraw(PlanetView view, Camera cam, PassSettings s, out float distance)
        {
            distance = 0;
            if (Top<=0 || s.AuroraGain<=0 || view.BelowWater) return true;
            distance = Mathf.Max(view.RadiusKm, view.CameraPosKm.magnitude);
            return view.RadiusKm / distance < 9 * PlanetPasses.PixelAngle(cam);
        }

        public void Draw(CommandBuffer cb, Material material, PlanetView view, Camera cam, PassSettings s)
        {
            float distance;
            if (SkipDraw(view, cam, s, out distance)) return;
            float radius = view.RadiusKm;
            var frame=MagneticFrame(view);
            var eye=frame.MultiplyVector(view.CameraPosKm.normalized);
            // A camera cannot see beyond the tangent to the solid planet.
            float reach=Mathf.Acos(radius/distance)+Mathf.Acos(radius/(radius+Top));
            if (Mathf.Acos(Mathf.Clamp01(Mathf.Abs(eye.y))) > reach+(colatitude+width*5+7)*Mathf.Deg2Rad) return;
            Activity(view.Time,out float oval,out float intensity);
            float brightness=intensity*s.AuroraGain;
            var block=PlanetPasses.block;
            block.SetMatrix(ShaderIds.AU_Frame,frame);
            block.SetVector(ShaderIds.AU_Shell,new Vector4(radius+Bottom,radius+Top,oval,width*Mathf.Deg2Rad));
            block.SetVector(ShaderIds.AU_Control,new Vector4(brightness,hydrogen?1:0,view.CloudBuffer?1:0,
                distance>radius*1.45f ? 12 : Mathf.Clamp(s.Steps,14,28)));
            block.SetVector(ShaderIds.AU_Phase,Phases(view.Time));
            cb.DrawProcedural(Matrix4x4.identity,material,8,MeshTopology.Triangles,3,1,block);
        }

        Matrix4x4 MagneticFrame(PlanetView view) =>
            Matrix4x4.Rotate(Quaternion.FromToRotation(Pole,Vector3.up))*view.WorldToBody;

        static Vector4 Phases(double t) => new Vector4(Phase(t,920),Phase(t,274),Phase(t,114),Phase(t,68));

        void Activity(double t,out float oval,out float intensity)
        {
            float pressure=(float)(0.5+0.24*Math.Sin(t/37800)+0.16*Math.Sin(t/1297)+0.10*Math.Cos(t/413));
            float burst=Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.56f,0.89f,pressure));
            oval=(colatitude+burst*(hydrogen?1.4f:5.5f))*Mathf.Deg2Rad;
            intensity=power*(0.27f+0.65f*pressure+0.76f*burst);
        }

        static float Smooth(float a,float b,float x) => Mathf.SmoothStep(0,1,Mathf.InverseLerp(a,b,x));
        static float Frac(float x) => x-Mathf.Floor(x);
        static float StrandCell(float n)
        {
            n=Frac((n+17.37f)*0.1031f);
            n*=n+33.33f;
            return Frac(n*(n+n));
        }
        static float Strands(float turns,int cells)
        {
            float x=Frac(turns)*cells;
            int n=Mathf.FloorToInt(x);
            return Mathf.Lerp(StrandCell(n),StrandCell((n+1)%cells),Smooth(0,1,x-n))-0.5f;
        }
        static float Band(float x) => Mathf.Exp(-x*x);

        // Point limit of Include/Aurora.hlsl at the craft. The ray step and
        // pixel footprint vanish here. Camera distance and exposure must not
        // move the magnetic curtains or trigger a crossing.
        public float EmissionAt(PlanetView view, Vector3 bodyRelativeKm)
        {
            float r=bodyRelativeKm.magnitude, baseR=view.RadiusKm+Bottom;
            if (Top<=Bottom || r<=baseR || r>=view.RadiusKm+Top) return 0;
            float night=1-Smooth(-0.19f,0.07f,Vector3.Dot(bodyRelativeKm,view.SunDir)/r);
            if (night<=0) return 0;
            Matrix4x4 frame=MagneticFrame(view);
            Vector3 p=frame.MultiplyVector(bodyRelativeKm), sun=frame.MultiplyVector(view.SunDir);
            Activity(view.Time,out float oval,out float intensity);
            float horizontal=Mathf.Sqrt(p.x*p.x+p.z*p.z);
            float foot=horizontal/r*Mathf.Sqrt(baseR/r);
            float offset=(foot-Mathf.Sin(oval))/(width*Mathf.Deg2Rad);
            if (Mathf.Abs(offset)>4) return 0;
            float az=Mathf.Atan2(p.z,p.x)*Mathf.Sign(p.y);
            Vector4 f=Phases(view.Time);
            float arc=az+0.044f*Mathf.Sin(5*az+f.x)+0.013f*Mathf.Sin(14*az-f.y);
            float midnight=-(p.x*sun.x+p.z*sun.z)/Mathf.Max(1,horizontal);
            float fold=0.49f*Mathf.Sin(4*arc+f.x)+0.26f*Mathf.Sin(11*arc-f.y)+
                0.13f*Mathf.Sin(25*arc+f.z)+0.68f*midnight;
            float d=offset-fold;
            const float w=0.116f;
            float split=Smooth(-0.3f,0.7f,Mathf.Sin(6*az+f.x+fold*2));
            float curtain=Band(d/w)+0.39f*split*Band((d-0.78f-0.48f*Mathf.Sin(9*arc+f.y))/(w*1.62f));
            if (curtain<0.0001f) return 0;
            float turns=(arc+0.006f*Mathf.Sin(37*az+f.y)+0.003f*Mathf.Sin(93*az-f.w))*0.15915494f;
            float beam=0.61f+0.55f*Strands(turns+0.003f*Mathf.Sin(f.y),153)+
                0.16f*Mathf.Sin(27*arc+f.z+3*fold)+0.46f*Strands(turns+0.001f*Mathf.Sin(f.z),653);
            float active=Mathf.Clamp01(0.46f+0.26f*midnight+0.37f*Mathf.Sin(3*arc-f.x)+0.26f*Mathf.Sin(7*arc+f.y));
            float h=(r-baseR)/(Top-Bottom);
            float low=Band((h-0.058f)*15), middle=Band((h-0.17f)*6.7f), high=Band((h-0.52f)*3.6f);
            // Peak channel of each spectral band, including the H2 false colour.
            float bands=(hydrogen ? 0.38f : 0.27f)*low+middle+(hydrogen ? 0.72f : 0.19f)*high;
            return intensity*night*active*curtain*(0.23f/w)*Mathf.Max(0.01f,beam)*bands*
                Smooth(0,0.045f,h)*(1-Smooth(0.78f,1,h));
        }

        static float Phase(double time,double seconds)
        {
            return (float)(time%seconds/seconds*2*Math.PI);
        }
    }
}
