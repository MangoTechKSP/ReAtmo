using UnityEngine;

namespace ReAtmo
{
    // Generated mono loops, created only during precipitation. One listener-
    // independent source for the rain bed and one for delayed thunder.
    internal sealed class WeatherAudio
    {
        GameObject node;
        AudioSource rain, thunder;
        int updated=-1;
        double played=double.NaN;
        float quietSince;

        static AudioClip Synthesize(bool storm)
        {
            const int rate=16000;
            var samples=new float[rate*(storm?5:4)];
            uint seed=storm?617333u:17579u;
            float low=0, mid=0, high=0, pulse=0, drop=0;
            for(int i=0;i<samples.Length;i++)
            {
                seed=unchecked(seed*1664525u+1013904223u);
                float white=(seed>>8)*(2f/16777216)-1;
                low+=0.041f*(white-low);
                mid+=0.18f*(white-mid);
                high+=0.76f*(white-high);
                if(storm)
                {
                    float time=i/(float)rate;
                    if(i==0||i==1970||i==5810||i==12800||i==23940) pulse=1;
                    pulse*=0.99945f;
                    float tail=1-time/5;
                    samples[i]=Mathf.Clamp(((low*2.7f+mid*0.35f)*(0.53f+pulse*0.54f)+
                        (white-high)*pulse*0.48f)*tail*tail,-0.95f,0.95f);
                }
                else
                {
                    if(white>0.994f) drop=0.52f;
                    drop*=0.966f;
                    samples[i]=(high-mid)*(0.11f+drop)+0.12f*mid+0.18f*low;
                }
            }
            var clip=AudioClip.Create(storm?"ReAtmo thunder":"ReAtmo rain",samples.Length,1,rate,false);
            clip.SetData(samples,0);
            return clip;
        }
        public void Tick(float amount,double strike,float age,float distanceKm,float strikeStrength)
        {
            updated=Time.frameCount;
            if((amount<=0.005f && strikeStrength<=0.52f) || Time.timeScale==0)
            {
                if(node!=null)
                {
                    rain.volume=0;
                    if(Time.timeScale==0) thunder.Stop();
                    if(Time.realtimeSinceStartup-quietSince>6) Clear();
                }
                return;
            }
            quietSince=Time.realtimeSinceStartup;
            if(node==null)
            {
                node=new GameObject("ReAtmo weather sound"){hideFlags=HideFlags.HideAndDontSave};
                rain=node.AddComponent<AudioSource>(); thunder=node.AddComponent<AudioSource>();
                rain.spatialBlend=thunder.spatialBlend=0;
                rain.clip=Synthesize(false); rain.volume=0; rain.loop=true;rain.Play();
            }
            float gain=Mathf.Clamp01(GameSettings.SHIP_VOLUME);
            rain.volume=amount*0.52f*gain;
            float delay=distanceKm/0.343f;
            if(strikeStrength>0.52f && played!=strike && age>=delay && age<delay+0.55f)
            {
                played=strike;
                if(thunder.clip==null) thunder.clip=Synthesize(true);
                thunder.volume=0.84f*gain/(1+distanceKm*0.26f);
                thunder.Play();
            }
        }

        public void Trim(bool active)
        {
            if(node!=null && (!active || Time.frameCount-updated>2)) Clear();
        }
        public void Clear()
        {
            if(node==null) return;
            rain.Stop(); thunder.Stop();
            Object.Destroy(rain.clip);
            if(thunder.clip!=null) Object.Destroy(thunder.clip);
            Object.Destroy(node);
            node=null; rain=null; thunder=null;
        }
    }
}
