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
            var frame=Matrix4x4.Rotate(Quaternion.FromToRotation(Pole,Vector3.up))*view.WorldToBody;
            var eye=frame.MultiplyVector(view.CameraPosKm.normalized);
            // A camera cannot see beyond the tangent to the solid planet.
            float reach=Mathf.Acos(radius/distance)+Mathf.Acos(radius/(radius+Top));
            if (Mathf.Acos(Mathf.Clamp01(Mathf.Abs(eye.y))) > reach+(colatitude+width*5+7)*Mathf.Deg2Rad) return;
            double t=view.Time;
            float pressure=(float)(0.5+0.24*Math.Sin(t/37800)+0.16*Math.Sin(t/1297)+0.10*Math.Cos(t/413));
            float burst=Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.56f,0.89f,pressure));
            float oval=(colatitude+burst*(hydrogen?1.4f:5.5f))*Mathf.Deg2Rad;
            float brightness=power*s.AuroraGain*(0.27f+0.65f*pressure+0.76f*burst);
            var block=PlanetPasses.block;
            block.SetMatrix("_AU_Frame",frame);
            block.SetVector("_AU_Shell",new Vector4(radius+Bottom,radius+Top,oval,width*Mathf.Deg2Rad));
            block.SetVector("_AU_Control",new Vector4(brightness,hydrogen?1:0,view.CloudBuffer?1:0,
                distance>radius*1.45f ? 12 : Mathf.Clamp(s.Steps,14,28)));
            block.SetVector("_AU_Phase",new Vector4(Phase(t,920),Phase(t,274),Phase(t,114),Phase(t,68)));
            cb.DrawProcedural(Matrix4x4.identity,material,8,MeshTopology.Triangles,3,1,block);
        }

        static float Phase(double time,double seconds)
        {
            return (float)(time%seconds/seconds*2*Math.PI);
        }
    }
}
