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
            float wavelength=Mathf.Clamp(0.65f*speed*speed*9.81f/gravity,5,120);
            float k=2*Mathf.PI/wavelength;
            // A more pronounced swell in moderate winds, still bounded by
            // steepness and by an absolute cap in storms.
            float height=Mathf.Min(1.8f,Mathf.Min(0.0076f*speed*speed,0.105f/k));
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
