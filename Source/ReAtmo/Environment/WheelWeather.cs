using System.Collections.Generic;
using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo
{
    internal sealed class WheelWeather
    {
        sealed class Wheel
        {
            public readonly ModuleWheelBase Module;
            public float Original, Written;
            public bool Changed;
            public Wheel(ModuleWheelBase module) { Module=module; }

            public void SetGrip(float factor)
            {
                if(Module==null) return;
                if(!Changed || Mathf.Abs(Module.frictionMultiplier-Written)>0.002f)
                    Original=Module.frictionMultiplier;
                float target=Original*factor;
                if(Mathf.Abs(Module.frictionMultiplier-target)>0.008f)
                {
                    Module.frictionMultiplier=target;
                    Module.UpdateFriction();
                }
                Written=Module.frictionMultiplier;
                Changed=factor<0.999f;
            }

            public void Restore()
            {
                if(Changed && Module!=null && Mathf.Abs(Module.frictionMultiplier-Written)<0.002f)
                {
                    Module.frictionMultiplier=Original;
                    Module.UpdateFriction();
                }
                Changed=false;
            }

            public Vector3 Contact(Vector3 up)
            {
                Transform wheel=Module.wheelTransform!=null ? Module.wheelTransform : Module.transform;
                return wheel.position-up*Module.radius;
            }
        }

        readonly List<Wheel> wheels=new List<Wheel>();
        Vessel owner;
        int partCount;
        float nextGrip;

        public void Clear()
        {
            ReleaseGrip();
            owner=null;
            wheels.Clear();
        }

        public void ReleaseGrip()
        {
            foreach(var wheel in wheels) wheel.Restore();
        }

        public void Bind(Vessel craft)
        {
            if(owner==craft && partCount==craft.parts.Count) return;
            Clear();
            owner=craft; partCount=craft.parts.Count;
            foreach(var part in craft.parts)
                if(part!=null)
                    for(int j=0;j<part.Modules.Count;j++)
                        if(part.Modules[j] is ModuleWheelBase wheel) wheels.Add(new Wheel(wheel));
        }

        public void Grip(Vessel craft,StormField field)
        {
            if(Time.unscaledTime<nextGrip) return;
            nextGrip=Time.unscaledTime+0.25f;
            Bind(craft);
            var body=craft.mainBody;
            Quaternion rotation=Quaternion.Inverse(body.scaledBody!=null ? body.scaledBody.transform.rotation : body.transform.rotation);
            Vector3 up=craft.upAxis;
            foreach(var wheel in wheels)
            {
                if(wheel.Module==null || !wheel.Module.isGrounded) { wheel.Restore(); continue; }
                var sample=field.Sample(rotation*(Vector3)(((Vector3d)wheel.Contact(up)-body.position)*0.001));
                wheel.SetGrip(Mathf.Clamp(1-0.21f*sample.y-0.32f*sample.z,0.55f,1));
            }
        }

        public void Dust(PlanetView view,Vessel craft,Vector3 camera,Vector4 surface)
        {
            if(surface.y>0.35f || surface.z>0.10f || view.WashCount>=view.WashCenter.Length) return;
            float speed=(float)craft.srfSpeed;
            if(speed<3 || (craft.GetWorldPos3D()-(Vector3d)camera).sqrMagnitude>210*210) return;
            Bind(craft);
            float gain=Mathf.InverseLerp(3,41,speed)*(1-Mathf.Clamp01(surface.y*2.5f))*0.50f;
            Vector3 up=craft.upAxis;
            Vector3 direction=(Vector3)craft.srf_velocity/speed;
            foreach(var wheel in wheels)
            {
                if(view.WashCount>=view.WashCenter.Length) return;
                if(wheel.Module==null || !wheel.Module.isGrounded) continue;
                Vector3 p=wheel.Contact(up)-camera-direction*1.2f;
                view.WashCenter[view.WashCount++]=new Vector4(p.x,p.y,p.z,gain);
            }
        }
    }
}
