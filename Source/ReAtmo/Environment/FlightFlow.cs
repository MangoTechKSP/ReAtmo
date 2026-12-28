using System;
using System.Threading;
using UnityEngine;

namespace ReAtmo
{
    // Craft-fixed D3Q19 lattice. Each moving direction is immediately followed
    // by its opposite. The outer cell on all six faces is a free-stream reservoir.
    // Only value types and managed arrays are touched by the worker.
    internal sealed class FlightFlow
    {
        const float Speed = 0.07f;
        const int Q = 19;
        internal readonly int Width, Height, Depth;
        readonly int plane;
        readonly bool[] solid;
        readonly int[] stride;
        readonly Vector4[] field;
        float[] current, next;
        readonly float[] free = new float[Q];
        readonly WaitCallback run;
        readonly Vector3[] centres, sizes;
        internal readonly Vector4[] Results;
        internal Vector3 Direction { get; private set; }
        internal int Steps { get; private set; }
        internal Exception Failure { get; private set; }
        int batch;
        volatile bool busy;
        internal bool Busy => busy;

        internal FlightFlow(int quality, int parts)
        {
            Width = quality <= 0 ? 24 : quality == 1 ? 32 : 44;
            Height = Width / 2;
            Depth = Width * 3 / 4;
            plane = Width * Height;
            int n = plane * Depth;
            current = new float[Q*n];
            next = new float[Q*n];
            solid = new bool[n];
            field = new Vector4[n];
            stride = new[] { 1, Width, plane, 1+Width, 1-Width, 1+plane, 1-plane, Width+plane, Width-plane };
            centres = new Vector3[parts];
            sizes = new Vector3[parts];
            Results = new Vector4[parts];
            run = Run;
        }

        internal void Clear()
        {
            Array.Clear(solid, 0, solid.Length);
            Array.Clear(sizes, 0, sizes.Length);
            Steps = 0;
        }

        internal void Obstacle(int part, Vector3 centre, Vector3 size)
        {
            centres[part] = centre;
            Vector3 half = sizes[part] = Vector3.Max(size * 0.5f, Vector3.one * 0.501f);
            Vector3 a = centre - half, b = centre + half;
            int x0 = Math.Max(2, (int)Math.Ceiling(a.x)), x1 = Math.Min(Width-3, (int)b.x);
            int y0 = Math.Max(2, (int)Math.Ceiling(a.y)), y1 = Math.Min(Height-3, (int)b.y);
            int z0 = Math.Max(2, (int)Math.Ceiling(a.z)), z1 = Math.Min(Depth-3, (int)b.z);
            for (int z=z0; z<=z1; z++)
            for (int y=y0; y<=y1; y++)
            for (int x=x0; x<=x1; x++) solid[x+y*Width+z*plane] = true;
        }

        // BGK relaxation time of one lattice step. Write both populations
        // together so the quadratic terms are evaluated just once per pair.
        static void Pair(float[] output, int k, float weight, float kinetic, float e)
        {
            float even = weight*(kinetic+4.5f*e*e), odd = weight*3*e;
            output[k] = even+odd;
            output[k+1] = even-odd;
        }

        static void Collide(float[] output, int k, float rho, float u, float v, float w)
        {
            float kinetic = 1-1.5f*(u*u+v*v+w*w);
            output[k] = (rho/3)*kinetic;
            float axis = rho/18, diagonal = rho/36;
            Pair(output,k+1,axis,kinetic,u);
            Pair(output,k+3,axis,kinetic,v);
            Pair(output,k+5,axis,kinetic,w);
            Pair(output,k+7,diagonal,kinetic,u+v);
            Pair(output,k+9,diagonal,kinetic,u-v);
            Pair(output,k+11,diagonal,kinetic,u+w);
            Pair(output,k+13,diagonal,kinetic,u-w);
            Pair(output,k+15,diagonal,kinetic,v+w);
            Pair(output,k+17,diagonal,kinetic,v-w);
        }

        // Pull streaming with halfway bounce-back on every solid link.
        float Stream(int cell, int first, int axis, ref float rho)
        {
            int a = cell-stride[axis], b = cell+stride[axis], k = 1+axis*2;
            float pos = current[solid[a] ? first+k+1 : Q*a+k];
            float neg = current[solid[b] ? first+k : Q*b+k+1];
            rho += pos+neg;
            return pos-neg;
        }

        void Step(bool capture)
        {
            for (int z=1; z<Depth-1; z++)
            for (int y=1; y<Height-1; y++)
            for (int x=1; x<Width-1; x++)
            {
                int i = x+y*Width+z*plane;
                if (solid[i]) continue;
                int k = Q*i;
                float rho = current[k];
                float u = Stream(i,k,0,ref rho), v = Stream(i,k,1,ref rho), w = Stream(i,k,2,ref rho);
                float xy = Stream(i,k,3,ref rho), yx = Stream(i,k,4,ref rho);
                float xz = Stream(i,k,5,ref rho), zx = Stream(i,k,6,ref rho);
                float yz = Stream(i,k,7,ref rho), zy = Stream(i,k,8,ref rho);
                u = (u+xy+yx+xz+zx)/rho;
                v = (v+xy-yx+yz+zy)/rho;
                w = (w+xz-zx+yz-zy)/rho;
                if (!(rho>0.65f && rho<1.4f && u*u+v*v+w*w<0.08f))
                {
                    rho=1; u=Direction.x*Speed; v=Direction.y*Speed; w=Direction.z*Speed;
                }
                Collide(next,k,rho,u,v,w);
                if (capture) field[i] = new Vector4(u/Speed,v/Speed,w/Speed,(rho-1)*(2f/3)/(Speed*Speed));
            }
            var swap = current; current = next; next = swap;
            Steps++;
        }

        internal Vector4 Probe(Vector3 point)
        {
            float x=Mathf.Clamp(point.x,0,Width-1.001f), y=Mathf.Clamp(point.y,0,Height-1.001f);
            float z=Mathf.Clamp(point.z,0,Depth-1.001f);
            int origin=(int)x+Width*(int)y+plane*(int)z;
            x-=(int)x; y-=(int)y; z-=(int)z;
            Vector4 sum=Vector4.zero;
            float weight=0;
            for (int k=0;k<8;k++)
            {
                int a=k&1, b=(k>>1)&1, c=k>>2, i=origin+a+Width*b+plane*c;
                if (solid[i]) continue;
                float f=(a==0 ? 1-x : x)*(b==0 ? 1-y : y)*(c==0 ? 1-z : z);
                sum+=field[i]*f;
                weight+=f;
            }
            if (weight<0.01f) return (Vector4)(Direction*0.35f);
            sum/=weight;
            sum.w=Mathf.Clamp(sum.w,-1,1.5f);
            return sum;
        }

        internal void Advance(Vector3 direction, int count)
        {
            if (Steps==0 || Vector3.Dot(Direction,direction)<0.90f) Steps=0;
            bool refresh=Steps==0 || !Direction.Equals(direction);
            Direction=direction;
            if (refresh) UpdateReservoir(direction);
            for (int n=0;n<count;n++) Step(n==count-1);
            SampleParts(direction);
        }

        void UpdateReservoir(Vector3 direction)
        {
            Collide(free,0,1,direction.x*Speed,direction.y*Speed,direction.z*Speed);
            for (int z=0;z<Depth;z++)
            for (int y=0;y<Height;y++)
            for (int x=0;x<Width;x++)
            {
                if (Steps!=0 && x>0 && x<Width-1 && y>0 && y<Height-1 && z>0 && z<Depth-1) continue;
                int i=x+y*Width+z*plane;
                Array.Copy(free,0,current,Q*i,Q);
                Array.Copy(free,0,next,Q*i,Q);
                field[i]=direction;
            }
        }

        void SampleParts(Vector3 direction)
        {
            for (int i=0;i<Results.Length;i++)
            {
                Vector3 h=sizes[i];
                if (h.x==0) continue;
                // Intersect the incoming streamline with the part box; a
                // projected radius would place swept-wing probes too far away.
                float reach=Math.Min(h.x/Math.Max(0.0001f,Math.Abs(direction.x)),
                    Math.Min(h.y/Math.Max(0.0001f,Math.Abs(direction.y)),h.z/Math.Max(0.0001f,Math.Abs(direction.z))));
                Results[i]=Probe(centres[i]-direction*(reach+1.15f));
            }
        }

        Vector3 pending;
        internal void Queue(Vector3 direction, int count)
        {
            pending=direction;
            batch=count;
            busy=true;
            if (!ThreadPool.QueueUserWorkItem(run)) busy=false;
        }

        void Run(object unused)
        {
            try { Advance(pending,batch); }
            catch (Exception e) { Failure=e; }
            finally { busy=false; }
        }
    }
}
