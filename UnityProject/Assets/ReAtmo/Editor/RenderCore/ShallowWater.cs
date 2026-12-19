using UnityEngine;

namespace ReAtmo.RenderCore
{
    // Shallow water on a staggered grid. Velocities live at
    // the east/north faces of each cell. A sponge band absorbs outgoing waves.
    public sealed class ShallowWater
    {
        public const int Side=48;
        public const double Tick=1.0/20;
        public int Quality { get; }
        public int Size => N;
        public float Span => Side;
        public float Cell { get; }
        public double StepSeconds { get; }
        readonly int N;
        readonly float drag;
        readonly float[] sponge;
        Vector3[] state, scratch;

        public ShallowWater(int quality=0)
        {
            Quality=Mathf.Clamp(quality,0,2);
            N=Side+24*Quality;
            Cell=Span/N;
            StepSeconds=Tick*Side/N;
            state=new Vector3[N*N];
            scratch=new Vector3[N*N];
            // The simulation spans the same 48 m at 20/30/40 Hz. Scale
            // dissipation with time so finer grids don't kill the wake.
            drag=Mathf.Pow(0.9915f,Cell);
            sponge=new float[N*N];
            for(int j=1;j<N-1;j++)
            for(int i=1;i<N-1;i++)
            {
                float edge=Cell*Mathf.Min(Mathf.Min(i,N-1-i),Mathf.Min(j,N-1-j));
                float band=Mathf.Max(0,6-edge);
                sponge[j*N+i]=Mathf.Pow(0.997f-0.011f*band*band,Cell);
            }
        }

        public float Height(int x,int y) => state[y*N+x].x;

        public void Shift(int x,int y)
        {
            if(x==0 && y==0) return;
            for(int j=0;j<N;j++)
            for(int i=0;i<N;i++)
            {
                int a=i+x,b=j+y;
                scratch[j*N+i]=(a>0 && b>0 && a<N-1 && b<N-1 && i*j>0 && i<N-1 && j<N-1)
                    ? state[b*N+a] : Vector3.zero;
            }
            var swap=state;state=scratch;scratch=swap;
        }

        public void Displace(int x,int y,float metres)
        {
            int k=y*N+x;
            state[k].x=Mathf.Min(state[k].x,Mathf.Max(-0.54f,-metres));
        }

        // Centres are in grid indices; all lengths and heights are metres.
        public void Downwash(Vector2 centre,Vector2 forward,float width,float strength)
        {
            Footprint(centre,forward,Mathf.Clamp(width,2.5f,14),1.36f,0.44f*strength);
        }

        // A depressed core with an elevated rim. Integral of (4q-1)(1-q)^2
        // over an ellipse is zero. Impose a target, never add once per part
        // or per tick: overlap must not amplify pressure at higher quality.
        public void Footprint(Vector2 centre,Vector2 forward,float radius,float aspect,float depth)
        {
            if(depth<=0 || radius<=0 || aspect<1) return;
            depth=Mathf.Min(depth,0.54f);
            forward=forward.sqrMagnitude>0.0001f ? forward.normalized : Vector2.up;
            float cells=radius/Cell;
            float length=cells*aspect;
            float invR2=1/(cells*cells),invL2=1/(length*length);
            for(int j=Mathf.Max(1,Mathf.CeilToInt(centre.y-length));j<N-1 && j<=centre.y+length;j++)
            for(int i=Mathf.Max(1,Mathf.CeilToInt(centre.x-length));i<N-1 && i<=centre.x+length;i++)
            {
                float dx=i-centre.x,dy=j-centre.y;
                float along=dx*forward.x+dy*forward.y,side=dx*forward.y-dy*forward.x;
                float q=along*along*invL2+side*side*invR2;
                if(q>=1) continue;
                float target=depth*(4*q-1)*(1-q)*(1-q);
                int k=j*N+i;
                if(target<0) Displace(i,j,-target);
                else if(state[k].x>=0) state[k].x=Mathf.Max(state[k].x,target);
            }
        }

        public void Step(float gravity)
        {
            // Limit c*dt/dx below 1/sqrt(2) even on dense planets.
            float dtDx=(float)StepSeconds/Cell,gdt=Mathf.Clamp(gravity,0.1f,32f)*dtDx;
            const float depth=3.6f;
            for(int j=1;j<N-1;j++)
            for(int i=1;i<N-1;i++)
            {
                int k=j*N+i;
                var q=state[k];
                state[k].y=(q.y+gdt*(q.x-state[k+1].x))*drag;
                state[k].z=(q.z+gdt*(q.x-state[k+N].x))*drag;
            }
            for(int j=1;j<N-1;j++)
            for(int i=1;i<N-1;i++)
            {
                int k=j*N+i;
                var q=state[k];
                // Share each face flux between its two cells. Crests carry
                // more water than troughs, without changing the fixed timestep.
                float east = q.y * (depth + 0.5f * (q.x + state[k+1].x));
                float west = state[k-1].y * (depth + 0.5f * (state[k-1].x + q.x));
                float north = q.z * (depth + 0.5f * (q.x + state[k+N].x));
                float south = state[k-N].z * (depth + 0.5f * (state[k-N].x + q.x));
                q.x=Mathf.Clamp(q.x-dtDx*(east-west+north-south),-0.55f,0.55f);
                scratch[k]=q*sponge[k];
            }
            var swap=state;state=scratch;scratch=swap;
        }

        public void Encode(Color32[] pixels)
        {
            float slope=127/(2*Cell*0.8f);
            for(int j=1;j<N-1;j++)
            for(int i=1;i<N-1;i++)
            {
                int k=j*N+i;
                // Exact neutral byte, signed elevation and negative slopes;
                // converging faces leave a foam signal at a rising front.
                float compression=(state[k-1].y-state[k].y+state[k-N].z-state[k].z)/Cell;
                pixels[k]=new Color32((byte)(128.5f+state[k].x*(127/0.55f)),
                    (byte)Mathf.Clamp(128.5f+slope*(state[k-1].x-state[k+1].x),1,255),
                    (byte)Mathf.Clamp(128.5f+slope*(state[k-N].x-state[k+N].x),1,255),
                    (byte)(255*Mathf.Clamp01(1.9f*compression)));
            }
        }
    }
}
