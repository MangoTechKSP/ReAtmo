using UnityEngine;

namespace ReAtmo.RenderCore
{
    // Each travelling component retains its own phase across wind changes.
    public static class WindSwell
    {
        public const int Count=5;
        static readonly float[] Direction={0.13f,-0.35f,0.61f,-0.88f,0.93f};
        static readonly float[] Frequency={1f,1.46f,0.68f,2.25f,3.61f};
        static readonly float[] Strength={0.58f,0.35f,0.55f,0.18f,0.09f};
        public static void Advance(Vector4[] waves,Vector2 wind,float gravity,Vector2 moved,float dt)
        {
            float speed=wind.magnitude;
            if(speed<0.025f) { System.Array.Clear(waves,0,Count); return; }
            float wavelength=Mathf.Clamp(0.78f*speed*speed*9.81f/gravity,5,235);
            float k=2*Mathf.PI/wavelength;
            // A more pronounced swell in moderate winds, still bounded by
            // steepness and by an absolute cap in storms.
            float height=Mathf.Min(4.8f,Mathf.Min(0.0105f*speed*speed,0.134f/k));
            var side=new Vector2(-wind.y,wind.x);
            for(int i=0;i<Count;i++)
            {
                float frequency=k*Frequency[i];
                Vector2 wave=(wind*Mathf.Cos(Direction[i])+side*Mathf.Sin(Direction[i]))*(frequency/speed);
                float phase=waves[i].w>0 ? waves[i].z : i*2.374f;
                phase+=Vector2.Dot(wave,moved)-Mathf.Sqrt(gravity*frequency)*dt;
                waves[i]=new Vector4(wave.x,wave.y,Mathf.Repeat(phase,2*Mathf.PI),height*Strength[i]);
            }
        }
        // Unfiltered displacement in metres, including SeaHeight's bound harmonic.
        public static float Height(Vector4[] waves,Vector2 at)
        {
            float height=0;
            foreach(var w in waves)
            {
                float sn=Mathf.Sin(w.z+w.x*at.x+w.y*at.y);
                float steepness=Mathf.Min(0.18f,Mathf.Sqrt(w.x*w.x+w.y*w.y)*w.w);
                height+=w.w*(sn+steepness*(sn*sn-0.5f));
            }
            return height;
        }

        // Bilinear sample of the CPU upload buffer at the camera. Match the
        // signed height channel, grid centres and border fade used by the shader.
        internal static float LocalHeight(Color32[] map,int side,Vector4 origin,Vector3 east,Vector3 north,bool trail)
        {
            Vector3 p=-(Vector3)origin*origin.w;
            float u=Vector3.Dot(p,east),v=Vector3.Dot(p,north);
            float edge=Mathf.Max(Mathf.Abs(u),Mathf.Abs(v));
            float outer=trail ? 0.50f : 0.48f;
            if(edge>=outer) return 0;
            float x=Mathf.Clamp((u+0.5f)*side-0.5f,0,side-1);
            float y=Mathf.Clamp((v+0.5f)*side-0.5f,0,side-1);
            int ix=Mathf.Min(side-2,(int)x),iy=Mathf.Min(side-2,(int)y);
            int a=iy*side+ix,b=a+side;
            float lo=trail ? Mathf.Lerp(map[a].a,map[a+1].a,x-ix) : Mathf.Lerp(map[a].r,map[a+1].r,x-ix);
            float hi=trail ? Mathf.Lerp(map[b].a,map[b+1].a,x-ix) : Mathf.Lerp(map[b].r,map[b+1].r,x-ix);
            float fade=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(trail ? 0.445f : 0.35f,outer,edge));
            return (Mathf.Lerp(lo,hi,y-iy)-128)*(trail ? 1f/2.2f : 0.55f)*fade/127;
        }

        public static float VerticalAcceleration(Vector4[] waves,Vector2 at,float gravity)
        {
            float acceleration=0;
            foreach(var wave in waves)
            {
                float k=Mathf.Sqrt(wave.x*wave.x+wave.y*wave.y);
                // Match the rendered bound harmonic, travelling at twice
                // the phase frequency of its parent wave.
                float crest = Mathf.Sin(wave.z + at.x * wave.x + at.y * wave.y);
                float steepness = Mathf.Min(0.18f, k * wave.w);
                acceleration -= gravity * k * wave.w *
                    (crest + 4f * steepness * (crest * crest - 0.5f));
            }
            return acceleration;
        }
    }
}
