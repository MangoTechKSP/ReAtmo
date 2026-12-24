using System;
using UnityEngine;

namespace ReAtmo.RenderCore
{
    // D2Q9 lattice Boltzmann, BGK collision and halfway bounce-back.
    // Units are cells per iteration, not the speed of a KSP vessel.
    public sealed class TunnelGrid
    {
        public const int Width = 80, Height = 40;
        public int Columns { get; }
        public int Rows { get; }
        private int CellCount => Columns * Rows;
        private bool cpuFlow;

        public TunnelGrid(int precision = 1)
        {
            Columns = precision <= 0 ? 48 : precision >= 2 ? 128 : Width;
            Rows = Columns / 2;
            pressure = new float[CellCount];
            flow = new Vector2[CellCount];
            solid = new int[CellCount];
            speed = new float[CellCount];
            Pixels = new Color32[CellCount];
        }
        internal float Inlet { get; private set; } = 0.065f;
        private readonly float[] pressure;
        private readonly Vector2[] flow;
        private static readonly int[] X = { 0,1,0,-1,0,1,-1,-1,1 };
        private static readonly int[] Y = { 0,0,1,0,-1,1,1,-1,-1 };
        private static readonly int[] Reverse = { 0,3,4,1,2,7,8,5,6 };
        private static readonly float[] W = { 4f/9,1f/9,1f/9,1f/9,1f/9,1f/36,1f/36,1f/36,1f/36 };
        private float[] now, next;
        private int[] offset;
        internal readonly int[] solid;
        private readonly float[] speed;
        public readonly Color32[] Pixels;

        public void Clear(float speedMetres=55, bool cpu=true)
        {
            cpuFlow = cpu;
            Inlet = Mathf.Clamp(0.045f+speedMetres*0.00032f,0.045f,0.095f);
            Array.Clear(solid, 0, CellCount);
            if (!cpu) return;
            if(now==null)
            {
                now=new float[CellCount*9]; next=new float[CellCount*9];
                offset=new int[9];
                for (int k=0; k<9; ++k) offset[k]=X[k]+Y[k]*Columns;
            }
            Array.Clear(pressure,0,CellCount);
            Array.Clear(flow,0,CellCount);
            Array.Clear(speed,0,CellCount);
            for (int i=0; i<CellCount; ++i)
                for (int k=0; k<9; ++k)
                    now[i*9+k] = Equilibrium(k, 1, Inlet, 0);
        }

        public void Obstacle(float cx, float cy, float width, float height, float angle)
        {
            float sn = Mathf.Sin(angle), cs = Mathf.Cos(angle);
            bool covered = false;
            float reach = (width + height) * 0.5f + 1;
            for (int y=Mathf.Max(2, (int)(cy-reach)); y<Rows-2 && y<=cy+reach; ++y)
                for (int x=Mathf.Max(2, (int)(cx-reach)); x<Columns-2 && x<=cx+reach; ++x)
                    if (Mathf.Abs(cs*(x-cx)+sn*(y-cy)) <= Mathf.Max(0.6f, width*0.5f) &&
                        Mathf.Abs(cs*(y-cy)-sn*(x-cx)) <= Mathf.Max(0.6f, height*0.5f))
                    {
                        solid[x+y*Columns] = 1;
                        covered = true;
                    }

            // A rotated sub-cell part can miss all four surrounding cell centres.
            // Keep its nearest interior cell in the shared CPU/GPU obstacle mask.
            if (!covered)
            {
                int x = Mathf.RoundToInt(cx), y = Mathf.RoundToInt(cy);
                if (x >= 2 && x < Columns-2 && y >= 2 && y < Rows-2)
                    solid[x+y*Columns] = 1;
            }
        }

        private static float Equilibrium(int k, float rho, float u, float v)
        {
            float e = X[k]*u + Y[k]*v;
            return W[k]*rho*(1 + 3*e + 4.5f*e*e - 1.5f*(u*u+v*v));
        }

        public void Step(bool capture = true)
        {
            for (int y=0; y<Rows; ++y)
            for (int x=0; x<Columns; ++x)
            {
                int i=x+y*Columns;
                if (solid[i]!=0) continue;
                int first=9*i;
                float rho=0, u=0, v=0;
                for (int k=0; k<9; ++k)
                {
                    float q=now[first+k];
                    rho+=q; u+=q*X[k]; v+=q*Y[k];
                }
                if (!(rho>0.65f && rho<1.4f) || x==0 || y==0 || y==Rows-1)
                { rho=1; u=Inlet; v=0; }
                else { u=Mathf.Clamp(u/rho,-0.18f,0.18f); v=Mathf.Clamp(v/rho,-0.18f,0.18f); }
                if (capture)
                {
                    flow[i] = new Vector2(u/Inlet,v/Inlet);
                    pressure[i] = (rho-1f)*(2f/3f)/(Inlet*Inlet);
                }
                float kinetic = 1 - 1.5f*(u*u+v*v);
                bool edge=x==0 || x==Columns-1 || y==0 || y==Rows-1;
                for (int k=0; k<9; ++k)
                {
                    if (edge)
                    {
                        int xx=x+X[k], yy=y+Y[k];
                        if (xx<0 || yy<0 || yy>=Rows)
                        {
                            next[first+Reverse[k]]=Equilibrium(Reverse[k],1,Inlet,0);
                            continue;
                        }
                        if (xx>=Columns)
                        {
                            next[first+Reverse[k]]=Equilibrium(Reverse[k],1,u,v);
                            continue;
                        }
                    }
                    int j=i+offset[k];
                    float dot=X[k]*u+Y[k]*v;
                    float e=W[k]*rho*(kinetic+3*dot+4.5f*dot*dot);
                    float post=e + 0.20f*(e-now[first+k]);
                    if (solid[j]!=0) next[first+Reverse[k]]=post;
                    else next[9*j+k]=post;
                }
            }
            var swap=now; now=next; next=swap;
        }

        public float SpeedAt(int x, int y)
        {
            int i = Mathf.Clamp(x,0,Columns-1) + Columns*Mathf.Clamp(y,0,Rows-1);
            return solid[i] != 0 ? 0 : cpuFlow ? flow[i].magnitude : speed[i];
        }

        // Quadratic B-spline transfer from the fluid to each pressure probe.
        // Renormalise at solid boundaries so wall cells do not dilute the flow.
        public static Vector3 Weights(float d)
        {
            return new Vector3(0.5f*(0.5f-d)*(0.5f-d),0.75f-d*d,0.5f*(0.5f+d)*(0.5f+d));
        }

        public Vector3 Probe(float x,float y)
        {
            x=Mathf.Clamp(x,1,Columns-2);
            y=Mathf.Clamp(y,1,Rows-2);
            int cx=Mathf.RoundToInt(x), cy=Mathf.RoundToInt(y);
            Vector3 wx=Weights(x-cx), wy=Weights(y-cy);
            Vector3 result=Vector3.zero;
            float weight=0;
            for(int v=0;v<3;v++)
            for(int u=0;u<3;u++)
            {
                int i=(cy+v-1)*Columns+cx+u-1;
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
            for (int i=0; i<CellCount; ++i)
            {
                float s=cpuFlow ? flow[i].magnitude : speed[i];
                Pixels[i]=solid[i]!=0 ? Color.white : new Color(Mathf.Clamp01(1.65f*s-1.36f),
                    Mathf.Clamp01(1-Mathf.Abs(1.13f-s)),Mathf.Clamp01(1.15f-0.64f*s));
            }
        }
    }
}
