using System;
using UnityEngine;

namespace ReAtmo.RenderCore
{
    // D2Q9 lattice Boltzmann, BGK collision and halfway bounce-back.
    // Units are cells per iteration, not the speed of a KSP vessel.
    public sealed class TunnelGrid
    {
        public const int Width = 80, Height = 40;
        private const int N = Width * Height;
        internal float Inlet { get; private set; } = 0.065f;
        private readonly float[] pressure = new float[N];
        private readonly Vector2[] flow = new Vector2[N];
        private static readonly int[] X = { 0,1,0,-1,0,1,-1,-1,1 };
        private static readonly int[] Y = { 0,0,1,0,-1,1,1,-1,-1 };
        private static readonly int[] Reverse = { 0,3,4,1,2,7,8,5,6 };
        private static readonly float[] W = { 4f/9,1f/9,1f/9,1f/9,1f/9,1f/36,1f/36,1f/36,1f/36 };
        private float[] now, next;
        internal readonly int[] solid = new int[N];
        private readonly float[] speed = new float[N];
        public readonly Color32[] Pixels = new Color32[N];

        public void Clear(float speedMetres=55, bool cpu=true)
        {
            Inlet = Mathf.Clamp(0.045f+speedMetres*0.00032f,0.045f,0.095f);
            Array.Clear(solid, 0, N);
            if (!cpu) return;
            if(now==null) { now=new float[N*9]; next=new float[N*9]; }
            Array.Clear(pressure,0,N);
            Array.Clear(flow,0,N);
            Array.Clear(speed,0,N);
            for (int i=0; i<N; ++i)
                for (int k=0; k<9; ++k)
                    now[i*9+k] = Equilibrium(k, 1, Inlet, 0);
        }

        public void Obstacle(float cx, float cy, float width, float height, float angle)
        {
            float sn = Mathf.Sin(angle), cs = Mathf.Cos(angle);
            float reach = (width + height) * 0.5f + 1;
            for (int y=Mathf.Max(2, (int)(cy-reach)); y<Height-2 && y<=cy+reach; ++y)
                for (int x=Mathf.Max(2, (int)(cx-reach)); x<Width-2 && x<=cx+reach; ++x)
                    if (Mathf.Abs(cs*(x-cx)+sn*(y-cy)) <= Mathf.Max(0.6f, width*0.5f) &&
                        Mathf.Abs(cs*(y-cy)-sn*(x-cx)) <= Mathf.Max(0.6f, height*0.5f))
                        solid[x+y*Width] = 1;
        }

        private static float Equilibrium(int k, float rho, float u, float v)
        {
            float e = X[k]*u + Y[k]*v;
            return W[k]*rho*(1 + 3*e + 4.5f*e*e - 1.5f*(u*u+v*v));
        }

        public void Step()
        {
            for (int y=0; y<Height; ++y)
            for (int x=0; x<Width; ++x)
            {
                int i=x+y*Width;
                if (solid[i]!=0) { speed[i]=0; continue; }
                float rho=0, u=0, v=0;
                for (int k=0; k<9; ++k)
                {
                    float q=now[9*i+k];
                    rho+=q; u+=q*X[k]; v+=q*Y[k];
                }
                if (!(rho>0.65f && rho<1.4f) || x==0 || y==0 || y==Height-1)
                { rho=1; u=Inlet; v=0; }
                else { u=Mathf.Clamp(u/rho,-0.18f,0.18f); v=Mathf.Clamp(v/rho,-0.18f,0.18f); }
                speed[i] = Mathf.Sqrt(u*u+v*v)/Inlet;
                flow[i] = new Vector2(u/Inlet,v/Inlet);
                pressure[i] = (rho-1f)*(2f/3f)/(Inlet*Inlet);
                for (int k=0; k<9; ++k)
                {
                    int xx=x+X[k], yy=y+Y[k];
                    int j=xx+yy*Width;
                    float e=Equilibrium(k,rho,u,v);
                    float post=e + 0.20f*(e-now[9*i+k]);
                    if (xx<0 || yy<0 || yy>=Height) next[9*i+Reverse[k]]=Equilibrium(Reverse[k],1,Inlet,0);
                    else if (xx>=Width) next[9*i+Reverse[k]]=Equilibrium(Reverse[k],1,u,v);
                    else if (solid[j]!=0) next[9*i+Reverse[k]]=post;
                    else next[9*j+k]=post;
                }
            }
            var swap=now; now=next; next=swap;
        }

        public float SpeedAt(int x, int y)
        {
            return speed[Mathf.Clamp(x,0,Width-1) + Width*Mathf.Clamp(y,0,Height-1)];
        }

        // Quadratic B-spline transfer from the fluid to each pressure probe.
        // Renormalise at solid boundaries so wall cells do not dilute the flow.
        public static Vector3 Weights(float d)
        {
            return new Vector3(0.5f*(0.5f-d)*(0.5f-d),0.75f-d*d,0.5f*(0.5f+d)*(0.5f+d));
        }

        public Vector3 Probe(float x,float y)
        {
            x=Mathf.Clamp(x,1,Width-2);
            y=Mathf.Clamp(y,1,Height-2);
            int cx=Mathf.RoundToInt(x), cy=Mathf.RoundToInt(y);
            Vector3 wx=Weights(x-cx), wy=Weights(y-cy);
            Vector3 result=Vector3.zero;
            float weight=0;
            for(int v=0;v<3;v++)
            for(int u=0;u<3;u++)
            {
                int i=(cy+v-1)*Width+cx+u-1;
                if(solid[i]!=0) continue;
                float w=wx[u]*wy[v];
                weight+=w;
                result.x+=w*flow[i].x;
                result.y+=w*flow[i].y;
                result.z+=w*pressure[i];
            }
            if(weight<0.01f) return new Vector3(0.35f,0,0);
            result/=weight;
            result.z=Mathf.Clamp(result.z,-1,1.5f);
            return result;
        }

        internal void SetSpeed(int i,float value) { speed[i]=value; }

        public void Paint()
        {
            for (int i=0; i<N; ++i)
            {
                float s=speed[i];
                Pixels[i]=solid[i]!=0 ? Color.white : new Color(Mathf.Clamp01(1.65f*s-1.36f),
                    Mathf.Clamp01(1-Mathf.Abs(1.13f-s)),Mathf.Clamp01(1.15f-0.64f*s));
            }
        }
    }
}
