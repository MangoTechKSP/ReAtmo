using UnityEngine;

namespace ReAtmo.RenderCore
{
    // Wave packets are deposited in the rotating body frame. The small
    // texture stores foam, two slopes, and height in separate channels.
    public sealed class WaterTrail
    {
        const int Capacity=80;
        public float Span => 256 * (1 << Range);
        int Side;
        float Cell;
        public int Quality { get; private set; }
        public int Range { get; private set; }
        public int Size => Side;
        public int RefreshHz => Quality==0 ? 12 : 20+4*Quality;
        // Absolute positions can be millions of metres from the centre.
        // Keep them in double until a local separation has been formed.
        struct BodyPoint
        {
            readonly double x,y,z;
            public BodyPoint(double x,double y,double z) { this.x=x; this.y=y; this.z=z; }
            public Vector3 Approximate => new Vector3((float)x,(float)y,(float)z);
            public static Vector3 operator -(BodyPoint a,BodyPoint b)
                => new Vector3((float)(a.x-b.x),(float)(a.y-b.y),(float)(a.z-b.z));
            public static BodyPoint operator +(BodyPoint a,Vector3 shift)
                => new BodyPoint(a.x+shift.x,a.y+shift.y,a.z+shift.z);
            public float Snap(Vector3 axis,float cell)
            {
                double d=x*axis.x+y*axis.y+z*axis.z;
                return (float)(System.Math.Round(d/cell)*cell-d);
            }
        }

        struct Knot
        {
            public BodyPoint Point;
            public Vector3 Forward, Drift;
            public float Gravity;
            public double Time;
            public float Width, Speed, Strength;
            public bool Ship;
        }
        readonly Knot[] trail=new Knot[Capacity];
        Vector4[] field;
        Color32[] pixels;
        Texture2D texture;
        int head,count;
        double lastEmit=double.NaN;
        double nextPaint=double.NaN,expires;
        BodyPoint anchor;
        Vector3 tangent,binormal;
        Knot previous;
        bool connected;
        bool keepDownwash=true, keepFoam=true;

        public WaterTrail(int quality=0) { Configure(quality); }

        public void Configure(int quality,int range=0)
        {
            quality=Mathf.Clamp(quality,0,4);
            range=Mathf.Clamp(range,0,2);
            if(Side!=0 && Quality==quality && Range==range) return;
            Quality=quality;
            Range=range;
            Side=ShallowWater.ExpandedGrid(quality==0 ? 128 : 224+32*quality,Range);
            Cell=Span/Side;
            // Keep the body-space packets alive across a quality change.
            ReleaseMap();
        }

        void ReleaseMap()
        {
            if(texture!=null)
            {
                if(Application.isPlaying) Object.Destroy(texture);
                else Object.DestroyImmediate(texture);
            }
            texture=null;
            field=null;
            pixels=null;
            nextPaint=double.NaN;
        }

        public void Clear()
        {
            ReleaseMap();
            head=count=0;
            lastEmit=double.NaN;
            expires=0;
            connected=false;
            tangent=Vector3.zero;
        }

        void Push(Knot packet)
        {
            trail[head]=packet;
            head=(head+1)%Capacity;
            count=Mathf.Min(count+1,Capacity);
        }

        public void Emit(Vector3 bodyMetres,Vector3 forward,double time,float width,float speed,float strength,bool ship,Vector3 drift=default(Vector3),float gravity=9.81f)
        {
            Emit(bodyMetres.x,bodyMetres.y,bodyMetres.z,forward,time,width,speed,strength,ship,drift,gravity);
        }

        public void Emit(double x,double y,double z,Vector3 forward,double time,float width,float speed,float strength,bool ship,Vector3 drift,float gravity)
        {
            if(!double.IsNaN(lastEmit) && time<lastEmit) Clear();
            // Limit oversampling on slow ships, but keep up with flybys.
            float interval=Mathf.Clamp(width*0.56f/Mathf.Max(1,speed),1f/RefreshHz,0.26f);
            if(connected && previous.Ship==ship && time-lastEmit<interval) return;
            lastEmit=time;
            expires=System.Math.Max(expires,time+(ship ? 12 : 6));
            var sample=new Knot { Point=new BodyPoint(x,y,z),Forward=forward,Time=time,Width=width,
                Speed=speed,Strength=strength,Ship=ship,Drift=drift,Gravity=gravity };
            float travelled=connected ? (sample.Point-previous.Point).magnitude : 0;
            if(connected && ship==previous.Ship && travelled<65 && time-previous.Time<0.65)
            {
                int segments=Mathf.Clamp(Mathf.CeilToInt(travelled/(width*0.70f+2)),1,8);
                for(int index=1;index<segments;index++)
                {
                    float s=(float)index/segments;
                    var between=sample;
                    between.Point=previous.Point+(sample.Point-previous.Point)*s;
                    between.Time=previous.Time+(time-previous.Time)*s;
                    Push(between);
                }
            }
            Push(sample);
            previous=sample;
            connected=true;
        }

        public void Retain(bool downwash,bool foam)
        {
            if(downwash==keepDownwash && foam==keepFoam) return;
            keepDownwash=downwash;
            keepFoam=foam;
            if(downwash && foam) return;
            if(!downwash && !foam) { if(count>0 || texture!=null) Clear(); return; }
            int kept=0;
            expires=0;
            int start=head-count+Capacity;
            for(int read=0;read<count;read++)
            {
                var packet=trail[(start+read)%Capacity];
                if(packet.Ship ? foam : downwash)
                {
                    trail[(start+kept)%Capacity]=packet;
                    expires=System.Math.Max(expires,packet.Time+(packet.Ship ? 12 : 6));
                    kept++;
                }
            }
            if(kept<count)
            {
                count=kept;
                head=(start+kept)%Capacity;
                connected=false;
                if(count>0) previous=trail[(head+Capacity-1)%Capacity];
                nextPaint=double.NaN;
            }
            if(count==0 && texture!=null) Clear();
        }

        public void Populate(PlanetView view)
        {
            Populate(view,null);
        }

        public void Populate(PlanetView view,double cameraX,double cameraY,double cameraZ)
        {
            Populate(view,new BodyPoint(cameraX,cameraY,cameraZ));
        }

        void Populate(PlanetView view,BodyPoint? bodyCamera)
        {
            if(count==0) return;
            double now=view.Time;
            if(now<lastEmit || now>=expires) { Clear(); return; }
            if(texture==null)
            {
                texture=new Texture2D(Side,Side,TextureFormat.RGBA32,false,true)
                {
                    name="ReAtmo aircraft and ship wakes",
                    wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Bilinear,
                    hideFlags=HideFlags.HideAndDontSave
                };
            }
            if(double.IsNaN(nextPaint) || now>=nextPaint-1e-6 || now<nextPaint-1.0/RefreshHz-1e-6)
            {
                // Carry fractional frames forward at non-divisible frame rates.
                double period=1.0/RefreshHz;
                nextPaint=(System.Math.Abs(now-nextPaint)<period ? nextPaint : now)+period;
                Bake(now);
                texture.SetPixels32(pixels);
                texture.Apply(false,false);
            }
            var bodyToWorld=view.WorldToBody.transpose;
            Vector3 rel=bodyCamera.HasValue
                ? bodyToWorld.MultiplyVector(anchor-bodyCamera.Value)*0.001f
                : bodyToWorld.MultiplyVector(anchor.Approximate)*0.001f-view.CameraPosKm;
            view.TrailOrigin=new Vector4(rel.x,rel.y,rel.z,1000/Span);
            view.TrailEast=bodyToWorld.MultiplyVector(tangent);
            view.TrailNorth=bodyToWorld.MultiplyVector(binormal);
            view.WaterTrail=texture;
            view.TrailSamples=pixels;
            view.TrailAtEye=WindSwell.LocalHeight(pixels,Side,view.TrailOrigin,view.TrailEast,view.TrailNorth,true);
        }

        void Bake(double now)
        {
            if(field==null)
            {
                field=new Vector4[Side*Side];
                pixels=new Color32[Side*Side];
                for(int i=0;i<Side;i++)
                    pixels[i]=pixels[pixels.Length-i-1]=new Color32(0,128,128,128);
            }
            // Rebuilding the basis every frame makes the quantized grid
            // follow the emitter. Keep a local body-fixed frame instead.
            if(tangent.sqrMagnitude<0.5f || (anchor-previous.Point).sqrMagnitude>400*400)
            {
                Vector3 up=previous.Point.Approximate.normalized;
                tangent=Vector3.Cross(Mathf.Abs(up.y)>0.98f ? Vector3.right : Vector3.up,up).normalized;
                binormal=Vector3.Cross(up,tangent);
            }
            BodyPoint desired=previous.Point+previous.Forward*(-Mathf.Min(72,previous.Speed*1.6f));
            anchor=desired+tangent*desired.Snap(tangent,Cell)+binormal*desired.Snap(binormal,Cell);
            System.Array.Clear(field,0,field.Length);
            for(int index=0;index<count;index++)
            {
                Knot k=trail[(head-count+Capacity+index)%Capacity];
                float age=(float)(now-k.Time);
                float life=k.Ship ? 12 : 6;
                if(age<0 || age>=life) continue;
                Vector3 offset=k.Point-anchor+k.Drift*age;
                Vector2 point=new Vector2(Vector3.Dot(tangent,offset),Vector3.Dot(binormal,offset));
                Vector2 forward=new Vector2(Vector3.Dot(tangent,k.Forward),Vector3.Dot(binormal,k.Forward)).normalized;
                Paint(k,point,forward,age,1-age/life);
            }
            // Overlapping emitters must not amplify a wake at low speeds.
            for(int i=0;i<field.Length;i++)
                if(field[i].y>1) field[i].w/=field[i].y;
            for(int i=Side;i<field.Length-Side;i++)
            {
                Vector4 value=field[i];
                if(value.y==0 && field[i+1].y+field[i-1].y+field[i+Side].y+field[i-Side].y==0)
                {
                    pixels[i]=new Color32(0,128,128,128);
                    continue;
                }
                value.y=(field[i+1].w-field[i-1].w)/(2*Cell);
                value.z=(field[i+Side].w-field[i-Side].w)/(2*Cell);
                pixels[i]=new Color32((byte)(255*Mathf.Clamp01(value.x)+0.5f),
                    Pack(value.y*2.25f),Pack(value.z*2.25f),Pack(value.w*2.2f));
            }
        }

        void Paint(Knot k,Vector2 at,Vector2 forward,float age,float fade)
        {
            Vector2 side=new Vector2(-forward.y,forward.x);
            // Deep-water dispersion. The envelope moves at half the phase speed.
            float frequency=2*Mathf.PI/Mathf.Clamp(1.8f*k.Width+0.17f*k.Speed,9,32);
            float omega=Mathf.Sqrt(k.Gravity*frequency);
            float start=k.Width*(k.Ship ? 0.53f : 0.85f);
            float spread=start+0.5f*omega/frequency*age;
            float halfLength=3+k.Width*0.75f;
            float bandWidth=Mathf.Max(4,spread*0.52f);
            float radius=spread+bandWidth;
            Vector2 pixel=at/Cell+Vector2.one*(Side-1)*0.5f;
            float rx=(Mathf.Abs(side.x)*radius+Mathf.Abs(forward.x)*halfLength)/Cell;
            float ry=(Mathf.Abs(side.y)*radius+Mathf.Abs(forward.y)*halfLength)/Cell;
            int lowX=Mathf.Max(0,Mathf.CeilToInt(pixel.x-rx));
            int highX=Mathf.Min(Side-1,Mathf.FloorToInt(pixel.x+rx));
            int lowY=Mathf.Max(0,Mathf.CeilToInt(pixel.y-ry));
            int highY=Mathf.Min(Side-1,Mathf.FloorToInt(pixel.y+ry));
            float strength=k.Strength*fade*(0.6f+0.4f*fade);
            float invChurn=1/(k.Width*0.84f+age*0.52f);
            float invPocket=1/(start+age*0.85f);
            for(int y=lowY;y<=highY;y++)
            for(int x=lowX;x<=highX;x++)
            {
                float dx=(x-pixel.x)*Cell,dy=(y-pixel.y)*Cell;
                float longitudinal=dx*forward.x+dy*forward.y;
                float window=1-Mathf.Abs(longitudinal)/halfLength;
                if(window<=0) continue;
                float lateral=dx*side.x+dy*side.y;
                float cross=Mathf.Abs(lateral);
                float band=Mathf.Max(0,1-Mathf.Abs(cross-spread)/bandWidth);
                float foam=0;
                if(k.Ship)
                {
                    float churn=Mathf.Max(0,1-cross*invChurn);
                    foam=strength*window*Mathf.Max(churn*1.14f,band*band*0.91f);
                }
                window=window*window*(3-2*window);
                float pocket=Mathf.Max(0,1-cross*invPocket);
                if(pocket+band<=0 && foam<=0) continue;
                float phase=(cross-start)*frequency-age*omega;
                float wave=band>0 ? band*(0.33f*Mathf.Cos(phase)+0.085f*Mathf.Sin(1.8f*phase+age*omega*0.46f)) : 0;
                float trough=(k.Ship ? 0.25f : 0.37f)*pocket*pocket;
                int index=y*Side+x;
                field[index].x=Mathf.Max(field[index].x,foam);
                field[index].y+=window;
                field[index].w+=strength*window*(wave-trough);
            }
        }

        static byte Pack(float value)
        {
            return (byte)Mathf.Clamp(128.5f+127*value,1,255);
        }
    }
}
