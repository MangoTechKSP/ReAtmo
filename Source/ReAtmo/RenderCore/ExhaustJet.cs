using UnityEngine;

namespace ReAtmo.RenderCore
{
    // A round turbulent jet entrains ambient air. The effective width grows
    // linearly, so axial speed scales as 1/width for constant momentum flux.
    // This is the entrained air only, not the hot exhaust exit velocity.
    public struct ExhaustJet
    {
        public Vector3 Origin, Axis, Ground;
        public float Width, Momentum, Reach, Impact, GroundSpeed;
        public ExhaustJet(Vector3 origin,Vector3 axis,float kN,float density,Vector3 up,float altitude)
        {
            Origin=origin;
            Axis=axis.normalized;
            Width=Mathf.Clamp(Mathf.Sqrt(kN)*0.046f,0.23f,2.4f);
            Momentum=Mathf.Sqrt(0.07f*1000*kN/(Mathf.PI*Mathf.Max(0.10f,density)));
            Reach=Mathf.Clamp(Momentum*0.84f,6,85);
            float down=-Vector3.Dot(Axis,up);
            Impact=down>0.08f && altitude>=0 ? altitude/down : float.MaxValue;
            Ground=origin+Axis*Mathf.Min(Impact,Reach);
            GroundSpeed=0;
            if(Impact<Reach) GroundSpeed=down*Speed(Impact);
        }

        public float Speed(float z)
        {
            return Mathf.Min(115,Momentum/(Width+0.16f*z))*Mathf.Clamp01(3*(1-z/Reach));
        }

        public Vector3 Sample(Vector3 position,Vector3 up)
        {
            Vector3 d=position-Origin;
            float z=Vector3.Dot(d,Axis);
            Vector3 wind=Vector3.zero;
            if(z>0 && z<Reach && z<=Impact)
            {
                float w=Width+0.16f*z;
                Vector3 radial=d-Axis*z;
                float r2=radial.sqrMagnitude/(w*w);
                if(r2<6.25f)
                {
                    float falloff=Mathf.Max(0,1-0.16f*r2);
                    float s=Speed(z)*falloff*falloff/(1+r2);
                    wind=(Axis+radial*(0.09f/w))*s;
                }
            }
            if(GroundSpeed>0)
            {
                Vector3 r=position-Ground;
                float h=Vector3.Dot(r,up);
                r-=up*h;
                float w=Width+0.16f*Impact, radius=4*w+6;
                if(h>=-0.1f && h<2+w && r.sqrMagnitude<radius*radius)
                {
                    float fade=Mathf.Clamp01(1-h/(2+w))*Mathf.Clamp01(1-r.sqrMagnitude/(radius*radius));
                    wind+=r*(GroundSpeed*0.85f*w*fade/(w*w+r.sqrMagnitude));
                }
            }
            return wind;
        }
    }
}
