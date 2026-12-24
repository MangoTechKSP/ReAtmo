Shader "ReAtmo/Atmosphere/Blast"
{
    SubShader
    {
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            Blend One OneMinusSrcAlpha
            ColorMask RGB

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex BlastVertex
            #pragma fragment BlastPixel
            #include "UnityCG.cginc"
            #include "../Include/Fullscreen.hlsl"
            #include "../Include/AtmosphereCommon.hlsl"
            #include "../Include/PlanetRay.hlsl"
            #include "../Include/Noise.hlsl"

            float4 _RB_Center, _RB_Axis, _RB_Up, _RB_Params, _RB_Motion, _RB_Clip;
            float4x4 _RB_View, _RB_Projection;
            float _RB_Work, _RB_HasNoise;
            sampler3D _RB_Noise;
            sampler2D _RV_Buffer0, _RV_Buffer1;

            struct BlastVaryings
            {
                float4 position : SV_POSITION;
                float2 screen : TEXCOORD0;
                nointerpolation float4 head : TEXCOORD1;
                nointerpolation float4 bound : TEXCOORD2;
                nointerpolation float4 stem : TEXCOORD3;
            };

            BlastVaryings BlastVertex(uint id : SV_VertexID)
            {
                BlastVaryings o;
                float radius=max(_RB_Params.x,0.0001);
                float gas=sqrt(saturate(_RB_Params.y));
                float life=saturate(_RB_Motion.w);
                float expansion=1-exp(-_RB_Center.w*9-6*life);
                float size=radius*(0.16+0.84*expansion+life*(1.35-0.85*gas));
                float impulse=expansion*_RB_Axis.w;
                float3 recoil=_RB_Axis.xyz*radius*impulse*(0.68+life*(1.3-gas));
                float rise=gas*min(2.55,3.3*life*sqrt(max(0,_RB_Up.w))*expansion);
                float3 flow=_RB_Up.xyz*(rise*radius)+_RB_Motion.xyz;
                float3 head=_RB_Center.xyz+recoil+flow;
                // The hot cap rolls away from a thinner, slower column of entrained air.
                float3 stem=-flow*0.68-recoil*0.34;
                o.head=float4(head,size);
                o.stem=float4(stem,impulse);
                float3 centre=head+stem*0.5;
                float bound=size*(1.53+0.40*impulse)+0.5*length(stem);
                o.bound=float4(centre,bound);

                float3 p=mul((float3x3)_RB_View,centre);
                float2 lo=-1,hi=1;
                if(-p.z+bound<=_RB_Clip.x || (_RB_Clip.y>0 && -p.z-bound>=_RB_Clip.y))
                    lo=hi=2;
                else if(-p.z>bound+0.00001)
                {
                    float4 clip=mul(_RB_Projection,float4(p,0));
                    float2 middle=clip.xy/clip.w;
                    float2 scale=abs(float2(_RB_Projection._m00,_RB_Projection._m11));
                    float2 pad=bound*(scale+abs(middle))/(-p.z-bound);
                    lo=clamp(middle-pad,-1,1);
                    hi=clamp(middle+pad,-1,1);
                }
                float2 corner=float2(id==1 || id==2 || id==4,id==2 || id==4 || id==5);
                o.screen=lerp(lo,hi,corner);
                o.position=float4(o.screen.x,o.screen.y*_ProjectionParams.x*_RA_Flip.x,0,1);
                return o;
            }

            // Use the existing three-channel cellular volume when available. Airless
            // scenes also work with no weather textures or cloud passes at all.
            float3 Billows(float3 p,float mip)
            {
                float3 result=0;
                UNITY_BRANCH if(_RB_HasNoise>0.5)
                    result=tex3Dlod(_RB_Noise,float4(p,mip)).rgb-0.46;
                else
                {
                    float3 cell=floor(p*3);
                    float3 f=frac(p*3);
                    f=f*f*(3-2*f);
                    float3 a=lerp(Hash33(cell),Hash33(cell+float3(1,0,0)),f.x);
                    float3 b=lerp(Hash33(cell+float3(0,1,0)),Hash33(cell+float3(1,1,0)),f.x);
                    float3 c=lerp(Hash33(cell+float3(0,0,1)),Hash33(cell+float3(1,0,1)),f.x);
                    float3 d=lerp(Hash33(cell+float3(0,1,1)),Hash33(cell+1),f.x);
                    result=lerp(lerp(a,b,f.y),lerp(c,d,f.y),f.z)-0.5;
                }
                return result;
            }

            float4 BlastPixel(BlastVaryings i) : SV_Target
            {
                float3 eye=ViewDirection(i.screen);
                float3 ray=ViewToWorldDirection(eye);
                float along=dot(i.bound.xyz,ray);
                float3 radial=i.bound.xyz-ray*along;
                float chord2=i.bound.w*i.bound.w-dot(radial,radial);
                if(chord2<=0) discard;
                float halfChord=sqrt(chord2);
                float invZ=rcp(max(-eye.z,0.0001));
                float first=max(along-halfChord,_RB_Clip.x*invZ);
                float last=along+halfChord;
                if(_RB_Clip.y>0) last=min(last,_RB_Clip.y*invZ);
                float2 uv=i.screen*0.5+0.5;
                if(_RA_Flags.x>0.5)
                {
                    float raw=SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(uv,0,0));
                    last=min(last,SceneEyeDepth(raw)*_RA_Radii.w*invZ);
                }
                if(last<=first) discard;

                float cloudT=1e10, cloudLoss=0;
                UNITY_BRANCH if(_RB_Clip.z>0.5)
                {
                    float2 raster=uv;
                    if(_ProjectionParams.x*_RA_Flip.x<0) raster.y=1-raster.y;
                    #if UNITY_UV_STARTS_AT_TOP
                        raster.y=1-raster.y;
                    #endif
                    float2 moments=tex2Dlod(_RV_Buffer1,float4(raster,0,0)).rg;
                    if(moments.y>1e-4)
                    {
                        cloudT=moments.x/moments.y;
                        cloudLoss=_RB_Clip.w*(1-tex2Dlod(_RV_Buffer0,float4(raster,0,0)).a);
                    }
                }

                float age=_RB_Center.w, life=saturate(_RB_Motion.w);
                float gas=sqrt(saturate(_RB_Params.y)), fuel=saturate(_RB_Params.z);
                float heat=exp(-age*gas/(0.24+0.64*fuel)-life*(2.3+gas));
                float ash=gas*smoothstep(0,0.21,age)*(1-smoothstep(0.45,1,life));
                float flash=(1-smoothstep(0.01,0.19,age))*(0.45+fuel);
                float sun=smoothstep(-0.09,0.16,dot(_RB_Up.xyz,_RA_SunDir.xyz));
                float3 seed=frac(_RB_Params.w*float3(0.735,0.513,0.247));
                float3 advection=_RB_Up.xyz*(0.12*age+0.47*life);
                float invSize=rcp(i.head.w);
                float3 stem=i.stem.xyz*invSize;
                float invStem=rcp(max(0.01,dot(stem,stem)));
                float footprint=max(0,along)*_RA_March.z*invSize;
                float mip=max(0,log2(max(1,footprint*32)));
                int steps=_RB_Work>0.75 ? 24 : 16;
                if(footprint>0.075) steps=10;
                float dt=(last-first)/steps;
                float jitter=0.16+0.68*InterleavedGradientNoise(i.position.xy);
                float3 color=0;
                float opacity=0, remaining=1;
                UNITY_LOOP for(int k=0;k<steps;k++)
                {
                    float t=first+(k+jitter)*dt;
                    float3 p=(ray*t-i.head.xyz)*invSize;
                    float u=saturate(dot(p,stem)*invStem);
                    float3 tail=p-stem*u;
                    float3 cap=p-_RB_Axis.xyz*(dot(p,_RB_Axis.xyz)*0.26*i.stem.w);
                    float d=length(cap),column=length(tail);
                    if(d>1.43 && column>0.77) continue;
                    float3 q=seed+p*0.62-advection;
                    float3 warp=Billows(q,mip);
                    float3 fine=Billows(q.yzx*2.61+warp*0.37+0.38*advection,mip+1);
                    float rolls=dot(warp,float3(0.58,0.34,0.23))+dot(fine,float3(0.28,0.15,0.08));
                    float rim=d-rolls;
                    float body=1-smoothstep(0.53,1.09,rim);
                    float plume=(1-smoothstep(0.17,0.52,column+0.12*u-0.45*rolls))*gas;
                    float smoke=max(body,plume)*ash*(1.2+1.75*fuel);
                    float ember=heat*(1-smoothstep(0.28,1.08,rim+life*0.95));
                    float tau=(smoke+ember*3.7+flash*body)*dt*invSize;
                    float alpha=1-exp(-tau);
                    float facing=saturate(0.48+0.48*dot(cap,_RA_SunDir.xyz)+0.7*warp.y);
                    float3 soot=lerp(float3(0.23,0.20,0.18),float3(0.066,0.057,0.052),fuel);
                    float3 lit=soot*(0.085+sun*(0.34+1.4*facing*facing));
                    float temperature=saturate(ember*(1.42+0.68*fuel)+flash*0.67+0.53*rolls);
                    float3 fire=lerp(float3(1,0.065,0.005),float3(1,0.50,0.055),temperature);
                    fire=lerp(fire,float3(1,0.93,0.68),smoothstep(0.68,1,temperature));
                    lit+=fire*(ember*(2.1+4.5*fuel)+flash*body*4+heat*smoke*0.23);
                    float visibility=1-cloudLoss*smoothstep(-i.head.w,i.head.w,t-cloudT);
                    float weight=remaining*alpha;
                    color+=weight*visibility*lit;
                    opacity+=weight*visibility;
                    remaining*=1-alpha;
                    if(remaining<0.008) break;
                }
                if(opacity<0.0005) discard;
                if(_RA_Flags.z>0.5) color=LinearToTarget(color/opacity)*opacity;
                return float4(color,opacity)*(1-smoothstep(0.83,1,life));
            }
            ENDCG
        }
    }
    Fallback Off
}
