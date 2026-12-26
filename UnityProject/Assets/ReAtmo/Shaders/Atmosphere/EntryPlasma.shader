// Detached shock emission and a translucent downstream flow around the active vessel.
Shader "ReAtmo/Atmosphere/EntryPlasma"
{
    SubShader
    {
        CGINCLUDE
        // x is measured skin K, y its display range, z the independent
        // gas heating proxy, w selects natural emission over an artistic look.
        float4 _RP_Thermal;
        float _RP_Fitted;
        float3 _RP_Span, _RP_Lift;
        float4 _RP_Grid;  // dimensions, cell pitch and axial half-extent in km
        sampler2D _RP_WindDepth;

        // Display-referred incandescent colours, not a spectral gas model.
        float3 HotTint(float t)
        {
            t=saturate(t);
            float amber=smoothstep(0.04,0.72,t);
            float white=smoothstep(0.44,1.0,t);
            return float3(1,0.035+0.60*amber+0.29*white,0.006+0.09*amber+0.69*white);
        }
        float EntryRadiance()
        {
            return (0.40+0.60*_RP_Thermal.z)*(0.78+0.63*_RP_Thermal.y);
        }
        float3 ShockTint(float cooling)
        {
            return HotTint((0.81*_RP_Thermal.z+0.19*_RP_Thermal.y)*cooling);
        }

        // Age measures distance in flow-scaled projected hull radii.
        // Light can cool away without collapsing the trail into a point.
        float EntryAgeScale(float4 air, float4 motion)
        {
            return rcp(max(1e-5,air.x*motion.z*(0.82+0.45*air.z+0.12*air.y)));
        }
        float EntryMixSpan(float4 e)
        {
            return 0.92+1.38*e.x+1.22*e.y;
        }
        float EntryRadius(float age, float4 e, float4 air)
        {
            float run=age/EntryMixSpan(e);
            // Detached flow retains the shoulder section for several radii.
            // Delay mixing, then broaden its envelope gently as it cools.
            float delay=0.65+0.38*e.y;
            float drift=max(0,run-delay);
            float spread=drift*drift/(10+drift*drift);
            float shoulder=(0.033+0.038*air.z+0.018*air.y)*(1-exp(-0.94*age));
            // Width scales only positive growth. Never multiply the launch
            // radius by a value below one, even with narrow saved looks.
            float growth=e.w*(0.21+0.20*e.z)*spread;
            return min(1.74,1.02+shoulder+growth);
        }
        ENDCG

        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always
            Blend One OneMinusSrcAlpha, Zero One

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex FullscreenVert
            #pragma fragment Plasma
            #include "UnityCG.cginc"
            #include "../Include/Fullscreen.hlsl"
            #include "../Include/AtmosphereCommon.hlsl"
            #include "../Include/PlanetRay.hlsl"
            #include "../Include/Noise.hlsl"

            float4 _RP_Centre, _RP_Wind, _RP_Radii, _RP_Time, _RP_Flow;
            float4x4 _RP_Frame;
            float4 _RP_Shape, _RP_Envelope, _RP_Motion, _RP_Layers, _RP_Air, _RP_Tone;

            bool HitEllipsoid(float3 origin, float3 ray, float radius, out float2 range)
            {
                float invLength = rcp(max(1e-6, length(ray)));
                float nearT, farT;
                bool hit = RaySphere(origin, ray * invLength, radius, nearT, farT);
                range = float2(nearT, farT) * invLength;
                return hit;
            }

            void Sheath(float2 range, float3 origin, float3 ray, float3 flow, float radius,
                        float footprint, float clock, inout float3 emission, inout float tau)
            {
                if (range.y <= range.x) return;
                float lengthRay = range.y-range.x;
                float projected = footprint * (range.x + 0.5 * lengthRay);
                UNITY_UNROLL for (int k=0; k<3; k++)
                {
                    float3 p = origin + ray * lerp(range.x,range.y,(k+0.5)/3.0);
                    float3 n = normalize(p);
                    float upstream = dot(n,flow);
                    float nose = smoothstep(-0.40,0.83,upstream);
                    float bands = 0.85 + 0.15*Perlin3(p*float3(7.6,4.5,7.6) + flow * (clock*3.8*_RP_Shape.w));
                    float decay = smoothstep(-0.83,-0.18,upstream);
                    float core = exp(-abs(length(p)-radius+0.048) * 24.0);
                    float3 tint = lerp(ShockTint(0.60),ShockTint(1.13),nose*core);
                    float radiated = (lengthRay/3.0) * length(ray) * bands * decay * (0.12 + 1.7*nose*nose) * (0.40+0.60*core);
                    radiated *= _RP_Centre.w * EntryRadiance() * lerp(1.0, 0.74, smoothstep(0.004,0.026,projected));
                    emission += tint * radiated;
                    tau += radiated * 0.31;
                }
            }

            float4 Plasma(FullscreenVaryings input) : SV_Target
            {
                PlanetRay view = BuildPlanetRay(input);
                float sceneLimit = view.surfaceT;
                float sceneStart = 0, cameraEnd = 1e8;
                UNITY_BRANCH if (_RP_Time.z + _RP_Time.w > 0)
                {
                    // Clip the shell and the wake in eye depth, not range.
                    float cosine = max(1e-4, -mul(view.worldDir,(float3x3)_RA_CamToWorld).z);
                    sceneStart = _RP_Time.z / cosine;
                    if (_RP_Time.w > 0) cameraEnd = _RP_Time.w / cosine;
                    sceneLimit = min(sceneLimit, cameraEnd);
                    if (sceneStart >= sceneLimit) discard;
                }
                float3 origin = -_RP_Centre.xyz;
                float3 halfSize = max(_RP_Radii.xyz, 0.0005);
                float3 inverse = rcp(halfSize);
                float3 localFlow = _RP_Flow.xyz;
                float3 localDirection = mul((float3x3)_RP_Frame,view.worldDir)*inverse;
                float clock = _RP_Time.x;
                // The shocked air sits outside the obstacle. Hot emission has
                // a finite inner gap and a broader, cooler secondary layer.
                float standOff = lerp(0.26,0.14,smoothstep(5,24,_RP_Wind.w)) *
                    _RP_Shape.x*(0.82+0.35*_RP_Air.y);
                float3 localOrigin = mul((float3x3)_RP_Frame,origin)*inverse - localFlow*standOff*0.37;
                float outerRadius = 1.0 + standOff + 0.13;
                float innerRadius = 1.0 + standOff*0.45;
                float2 shell, clear;
                float3 emission = 0;
                float tau = 0;
                UNITY_BRANCH if (_RP_Fitted<0.5 && _RP_Layers.x>0 && HitEllipsoid(localOrigin,localDirection,outerRadius,shell))
                {
                    shell = float2(max(shell.x,sceneStart), min(shell.y,sceneLimit));
                    if (HitEllipsoid(localOrigin,localDirection,innerRadius,clear))
                    {
                        Sheath(float2(shell.x,min(shell.y,clear.x)),localOrigin,localDirection,localFlow,
                            outerRadius,_RA_March.z,clock,emission,tau);
                        Sheath(float2(max(shell.x,clear.y),shell.y),localOrigin,localDirection,localFlow,
                            outerRadius,_RA_March.z,clock,emission,tau);
                    }
                    else Sheath(shell,localOrigin,localDirection,localFlow,outerRadius,_RA_March.z,clock,emission,tau);
                }

                // Approximate only the diffuse inner layer by an ellipsoid.
                // The sharp leading surfaces are fitted in the contour pass.
                emission *= _RP_Layers.x * (0.82-0.37*_RP_Air.w);
                tau *= _RP_Layers.x * (0.82-0.37*_RP_Air.w);

                // In unit-hull space the wind-parallel tangents touch a unit
                // circle. Projecting here preserves the full oblique ellipse,
                // including the different launch depths on opposite flanks.
                float3 hullO = localOrigin + localFlow*(standOff*0.37);
                float axialO = -dot(hullO,localFlow);
                float axialD = -dot(localDirection,localFlow);
                float3 radialO = hullO + localFlow*axialO;
                float3 radialD = localDirection + localFlow*axialD;

                // Clip against both caps and the cylindrical wall before
                // sampling. Treat parallel rays without dividing by zero.
                float start = 0;
                float stop = 1e8;
                float endCap = _RP_Flow.w;
                if (abs(axialD) > 1e-5)
                {
                    float2 caps = (float2(-0.32,endCap)-axialO)/axialD;
                    start = max(start,min(caps.x,caps.y));
                    stop = min(stop,max(caps.x,caps.y));
                }
                else if (axialO < -0.32 || axialO > endCap) stop = 0;
                float wall = 3.12;
                float slope2 = dot(radialD,radialD);
                if (slope2 > 1e-9)
                {
                    float closest = -dot(radialO,radialD)/slope2;
                    float3 offset = radialO + closest*radialD;
                    float gap = wall*wall-dot(offset,offset);
                    float extent = sqrt(max(0,gap)/slope2);
                    start = max(start,closest-extent);
                    stop = min(stop,closest+extent);
                }
                else if (dot(radialO,radialO) > wall*wall) stop = 0;

                float ageScale=EntryAgeScale(_RP_Air,_RP_Motion);
                float perChord=length(localFlow*halfSize)*ageScale;
                float span=EntryMixSpan(_RP_Envelope);
                // Bound the integration window by the largest possible
                // section, including downstream diffusion for grazing rays.
                UNITY_BRANCH if (stop>start && slope2>1e-9)
                {
                    float approach=-dot(radialO,radialD)/slope2;
                    float last=max(0,axialO+axialD*(axialD>0 ? stop:start))*perChord;
                    float limit=min(wall,1.79*EntryRadius(last,_RP_Envelope,_RP_Air));
                    float3 perp=radialO+approach*radialD;
                    float reach=sqrt(max(0,limit*limit-dot(perp,perp))/slope2);
                    start=max(start,approach-reach);
                    stop=min(stop,approach+reach);
                }
                float share=1;
                if(stop>start && (sceneStart>start || cameraEnd<stop))
                    share=clamp((min(stop,cameraEnd)-max(start,sceneStart))/(stop-start),0.02,1);
                start=max(start,sceneStart);
                stop=min(stop,sceneLimit);
                UNITY_BRANCH if (_RP_Layers.y>0 && stop>start)
                {
                    float farWake=saturate((axialO+0.5*(start+stop)*axialD)/endCap);
                    int samples=(int)lerp(lerp(12,19,saturate(_RP_Time.y)),10,smoothstep(0.18,0.84,farWake));
                    float dt=(stop-start)/samples;
                    float projectedStep=dt*length(float2(sqrt(slope2),2.5*axialD/endCap));
                    float tick=clock*_RP_Motion.x;
                    float3 fresh=ShockTint(0.90);
                    float3 mixed=lerp(_RP_Tone.rgb,ShockTint(0.58),_RP_Thermal.w);
                    float3 spent=lerp(0.58*_RP_Tone.rgb,ShockTint(0.27),_RP_Thermal.w);
                    float3 across=cross(localFlow,abs(localFlow.x)<0.90 ? float3(1,0,0) : float3(0,1,0));
                    across=normalize(across);
                    float3 lift=cross(localFlow,across);
                    UNITY_LOOP for (int j=0;j<samples;j++)
                    {
                        float t=start+(j+0.5)*dt;
                        float back=axialO+axialD*t;
                        float life=saturate(back/endCap);
                        float age=max(0,back)*perChord;
                        float run=age/span;
                        float mixRate=run*run/(1+run*run);
                        float radius=EntryRadius(age,_RP_Envelope,_RP_Air);
                        float3 radial=radialO+radialD*t;
                        float r0=length(radial);
                        if (r0>=min(1.79*radius,wall)) continue;

                        // Carry texture downstream with a smooth shear. Long
                        // wavelengths move all the strands together, while
                        // fine scales exchange energy across the envelope.
                        float advance=log2(1+age)*2.33;
                        float bend=advance-tick*1.3;
                        float wobble=_RP_Motion.y*mixRate;
                        float3 shift=(across*sin(0.86*bend)+lift*sin(1.22*bend+1.7))*(wobble*0.22);
                        float3 parcel=radial/radius-shift;
                        float3 grain=parcel*3.6-localFlow*(advance-tick*2.8);
                        float swirl=Perlin3(grain);
                        float thread=sin(dot(grain,float3(2.12,1.73,2.41))+swirl*2.1);
                        float variation=_RP_Motion.y*(swirl+0.23*thread);
                        float r=length(parcel);
                        float pixel=t*_RA_March.z/max(_RP_Air.x*radius,1e-6);
                        // Keep the emitting band at the expanding shell.
                        // Do not pull it back towards the flow axis.
                        float band=1.0;
                        float softness=0.16+0.085*(1-exp(-age*0.95))+0.15*mixRate;
                        float filtered=sqrt(softness*softness+0.36*pixel*pixel);
                        float edge=(r-band-0.40*variation)/filtered;
                        float strand=saturate(0.60+2.7*variation);
                        float rimDensity=exp(-edge*edge)*strand*(softness/filtered)*(1-0.29*mixRate);
                        float interior=(0.18+0.12*mixRate)*(1-exp(-age*0.79))*
                            exp(-1.45*r*r)*_RP_Layers.z*(0.90+0.42*variation);
                        float profile=(rimDensity+interior)*(1-smoothstep(1.48,1.79,r0/radius));
                        // Conserve a soft outline while the hot strands lose
                        // contrast and the spreading wake dilutes.
                        float cooling=rsqrt(1+age*0.26)*exp(-1.65*life)/max(1,radius);
                        float farLight=lerp(1.0,_RP_Motion.w,mixRate);
                        float weight=projectedStep/max(0.10,radius);
                        float light=0.111*_RP_Centre.w*profile*weight*farLight*cooling;
                        light*=smoothstep(-0.32,0.47,back)*(1-smoothstep(0.54,1.0,life));
                        // Do not start a wing's wake in empty space ahead of it.
                        // The field is sampled at the unexpanded launch section.
                        // Downstream the same monotonically spreading wake takes over.
                        UNITY_BRANCH if (_RP_Fitted>0.5 && back<1.65)
                        {
                            float3 delta=origin+view.worldDir*t;
                            float2 xy=float2(dot(delta,_RP_Span),dot(delta,_RP_Lift));
                            float2 uv=0.5+xy/(_RP_Grid.xy*_RP_Grid.z*radius);
                            float first=tex2Dlod(_RP_WindDepth,float4(saturate(uv),0,0)).r;
                            float gap=(first-0.5)*2.2*_RP_Grid.w-dot(delta,_RP_Wind.xyz);
                            float launch=smoothstep(0,_RP_Air.x*0.72,gap)*smoothstep(0.01,0.12,first);
                            launch*=1.0-smoothstep(0.66,1.16,r0/radius);
                            light*=lerp(launch,1.0,smoothstep(0.54,1.65,back));
                        }
                        float tint=saturate(0.07+0.76*mixRate+0.05*age/(1+age)+0.28*variation);
                        float3 gas=lerp(fresh,lerp(mixed,spent,life),tint);
                        emission+=light*gas*EntryRadiance();
                        tau+=light*0.33;
                    }
                }
                tau*=_RP_Layers.w;
                emission*=_RP_Layers.w;
                if (tau < 0.000025) discard;
                emission /= share;
                float3 color = _RA_Flags.w > 0.5 ? emission*1.6 : 1-exp(-emission*1.10);
                // Keep gamma encoding from turning the last faint samples
                // into a visible cutoff on the edge of the wake envelope.
                float edgeFade = smoothstep(0.000025,0.0006,tau/share);
                return float4(LinearToTarget(color)*(edgeFade*share),min(0.58,1.0-exp(-tau))*edgeFade);
            }
            ENDCG
        }
        Pass
        {
            Name "BowShock"
            Cull Off
            ZWrite Off
            ZTest Always
            ColorMask RGB
            Blend SrcAlpha OneMinusSrcAlpha

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex FullscreenVert
            #pragma fragment BowShock
            #include "UnityCG.cginc"
            #include "../Include/Fullscreen.hlsl"
            #include "../Include/AtmosphereCommon.hlsl"
            #include "../Include/PlanetRay.hlsl"

            sampler2D _RB_Scene, _RV_Buffer0, _RV_Buffer1;
            float4 _RB_Clip; // split near/far eye depths (km), cloud weight

            float FrontVisibility(float2 raster, float distanceKm)
            {
                float2 moments = tex2Dlod(_RV_Buffer1,float4(raster,0,0)).rg;
                if (moments.y <= 1e-4) return 1;
                float cloudKm = moments.x / moments.y;
                float transmission = tex2Dlod(_RV_Buffer0,float4(raster,0,0)).a;
                float width = max(0.001, distanceKm * _RA_March.z);
                return 1 - _RB_Clip.z * (1 - saturate(transmission)) *
                    smoothstep(-width, width, distanceKm - cloudKm);
            }

            float4 _RB_Tip, _RB_Axis, _RB_Crop, _RB_Pixel, _RB_Heat;

            float4 BowShock(FullscreenVaryings i) : SV_Target
            {
                float3 axis = _RB_Axis.xyz;
                float radius = _RB_Axis.w;
                float3 viewDir = ViewDirection(ScreenNdc(i));
                float3 d = ViewToWorldDirection(viewDir);
                bool pulse = _RB_Pixel.w > 0;
                float3 n;
                float t, pixel, edge, gain;
                UNITY_BRANCH if (pulse)
                {
                    // A spherical pressure front refracts most strongly at
                    // tangency. There is no visible ring once the eye is inside.
                    t=dot(d,_RB_Tip.xyz);
                    if(t<=0) discard;
                    float3 radial=d*t-_RB_Tip.xyz;
                    float r=length(radial);
                    float gap=r-_RB_Tip.w;
                    float width=max(0.001+0.038*_RB_Tip.w,1.05*_RA_March.z*t);
                    edge=gap/width;
                    if(abs(edge)>2.6) discard;
                    n=radial/max(1e-6,r);
                    pixel=max(1e-6,_RA_March.z*t/_RB_Tip.w);
                    gain=_RB_Pixel.w*saturate(0.21/pixel);
                }
                else
                {
                // In hull radii the bow satisfies r^2 = 7.4*s + slope^2*s^2.
                // Minimise its implicit equation along this ray. Only the
                // tangent produces a thin refracting edge, never a filled cone.
                float dz = -dot(d, axis);
                float k = 1 + _RB_Pixel.z * _RB_Pixel.z;
                float curvature = 1 - k * dz * dz;
                if (curvature < 0.035) discard;
                float baseT = dot(d, _RB_Tip.xyz);
                float3 q = (d * baseT - _RB_Tip.xyz) / radius;
                float s0 = -dot(q, axis);
                float dt = ((k * s0 + 3.7) * dz - dot(q, d)) / curvature;
                t = baseT + dt * radius;
                float s = s0 + dz * dt;
                if (t <= 0 || s < -0.35 || s > 9) discard;
                q += d * dt;
                float3 grad = q + (k * s + 3.7) * axis;
                float inv = rsqrt(max(1e-6, dot(grad, grad)));
                float gap = (dot(q, q) - s * (7.4 + k * s)) * (0.5 * inv);
                pixel = max(1e-6, _RA_March.z * t / radius);
                float width = max(0.17 + 0.07*_RB_Heat.x, pixel * 1.20);
                edge = gap / width;
                if (abs(edge) > 2.3) discard;
                gain = _RB_Tip.w * smoothstep(0.035, 0.35, curvature)
                    * (1 - smoothstep(1.1, 8.5, s)) * saturate(0.21 / pixel);
                n=grad*inv;
                if (_RB_Heat.x>0)
                    gain*=1+0.15*_RB_Heat.x*sin(dot(q,float3(2.7,5.8,4.1))-_RB_Heat.y*11);
                }
                // The depth textures of a split pair do not contain each other's
                // geometry. Give the tangent to exactly one camera in eye space.
                float eyeKm = t * (-viewDir.z);
                if (gain < 0.003 || eyeKm < _RB_Clip.x || (_RB_Clip.y > 0 && eyeKm >= _RB_Clip.y)) discard;

                // Project the surface normal into the camera texture. Both
                // endpoints must be behind the refractor to avoid dragging a
                // foreground antenna or terrain edge into the background.
                float3 normal = mul(n, (float3x3)_RA_CamToWorld);
                // Opposite deflections at the compression front and expansion
                // fan. Pure refraction: a uniform backdrop must stay uniform.
                float bend=exp(-1.55*edge*edge)-0.48*exp(-1.85*(edge+1.17)*(edge+1.17));
                float excursion=min(10.0,(pulse ? 0.065 : 0.29)/pixel);
                float2 shift=normal.xy*_RB_Pixel.xy*(gain*bend*excursion);
                float2 uv = ScreenUV(i);
                float raw0 = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0, 0));
                float raw1 = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv + shift, 0, 0));
                float eye = eyeKm / _RA_Radii.w;
                if (min(SceneEyeDepth(raw0), SceneEyeDepth(raw1)) <= eye) discard;
                shift.y *= _ProjectionParams.x * _RA_Flip.x;
                #if UNITY_UV_STARTS_AT_TOP
                    shift.y = -shift.y;
                #endif
                float visibility = 1;
                UNITY_BRANCH if (_RB_Clip.z > 0)
                {
                    // Cloud buffers follow raster coordinates, independently of
                    // the scene-copy flip. Protect both sides of a cloud edge.
                    visibility = min(FrontVisibility(i.uv,t),FrontVisibility(saturate(i.uv+shift),t));
                    if (visibility <= 0.001) discard;
                }
                shift.y *= 1 - 2 * _RA_Flip.y;
                float2 sampleUV = (SceneCopyUV(i) + shift - _RB_Crop.xy) * _RB_Crop.zw;
                float3 scene = tex2Dlod(_RB_Scene, float4(saturate(sampleUV), 0, 0)).rgb;
                return float4(scene, visibility);
            }
            ENDCG
        }
        // Projected contour elements. All fragments stay relative to this
        // camera and use the same near/far ownership as the volume pass.
        Pass
        {
            Name "EntryRim"
            Cull Off ZWrite Off ZTest Always
            Blend One One
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex RimVertex
            #pragma fragment RimPixel
            #include "UnityCG.cginc"
            #include "../Include/Fullscreen.hlsl"

            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4 _RP_Outline[16], _RP_Centre, _RP_Wind, _RP_Time, _RP_Edge;
            float4 _RP_Shape, _RP_Envelope, _RP_Motion, _RP_Layers, _RP_Air, _RP_Tone;
            float _RP_Unit;

            struct EmberVertex
            {
                float4 pos : SV_POSITION;
                float4 uv : TEXCOORD0;
                float4 color : TEXCOORD1;
                float3 shape : TEXCOORD2;
            };

            float Seed(float seed)
            {
                float x=frac(seed*0.1099);
                return frac(x*(x+17.71)*(x+5.47));
            }

            float3 Front(float3 rim, float u)
            {
                float3 axis=_RP_Wind.xyz;
                float3 spread=rim-axis*dot(rim,axis);
                float gap=_RP_Shape.x*_RP_Air.x*(0.078+0.11*_RP_Air.y);
                float curve=pow(u,1+1.3*_RP_Shape.y);
                float front=lerp(_RP_Edge.z,dot(rim,axis),curve)+gap*(1-0.64*u*u);
                return spread*(u*(1.0+0.036*_RP_Shape.x))+axis*front;
            }

            float3 Shoulder(float3 rim, float offsetKm, float age)
            {
                float3 axis=_RP_Wind.xyz;
                float3 contact=Front(rim,1);
                float lead=dot(contact,axis);
                float3 edge=contact-lead*axis;
                float radius=EntryRadius(age,_RP_Envelope,_RP_Air);
                return axis*(lead-offsetKm)+edge*(radius/1.02);
            }

            EmberVertex RimVertex(uint id:SV_VertexID)
            {
                uint itemId=id/6+(_RP_Fitted>0.5 ? 208u : 0u), v=id%6;
                uint j=itemId%16;
                float4 rim=_RP_Outline[j], next=_RP_Outline[(j+1)%16];
                float3 wind=_RP_Wind.xyz;
                float3 normal=rim.xyz-dot(rim.xyz,wind)*wind;
                float scale=_RP_Air.x;
                float3 radial=normal*rsqrt(max(dot(normal,normal),1e-12));
                float tick=_RP_Time.x;
                float heat=_RP_Centre.w;
                float flicker=0.82+0.18*sin(tick*_RP_Shape.w*5.4+float(j)*3.53);
                float3 a,b;
                float3 shade=ShockTint(0.78);
                float width=scale*0.046;
                float strength=0;
                if (itemId<64)
                {
                    // Four sections from the detached nose to each shoulder.
                    float t=float(itemId/16)*0.25;
                    a=Front(rim.xyz,t);
                    b=Front(rim.xyz,t+0.25);
                    strength=(0.042+0.11*t)*_RP_Edge.x*flicker;
                    width*=1.35+t;
                    shade=lerp(ShockTint(1.12),shade,t);
                }
                else if (itemId<80)
                {
                    a=Front(rim.xyz,1);
                    b=Front(next.xyz,1);
                    strength=_RP_Layers.x*(0.30+0.26*rim.w)*flicker;
                    shade=lerp(shade,ShockTint(1.03),heat);
                }
                else if (itemId<208)
                {
                    // Join each contour point to its own curved streamline.
                    // Interpolate end widths and energy across segment joins.
                    float along0=float((itemId-80)/16)/8;
                    float along1=along0+0.125;
                    float sampleU=(v==1 || v==2 || v==4) ? along1 : along0;
                    float rate=EntryAgeScale(_RP_Air,_RP_Motion);
                    float fibre=Seed(float(j)+3);
                    float arc=min((2.2+4.8*fibre)*EntryMixSpan(_RP_Envelope)/rate,_RP_Edge.w);
                    a=Shoulder(rim.xyz,arc*along0,arc*along0*rate);
                    b=Shoulder(rim.xyz,arc*along1,arc*along1*rate);
                    float hotter=fibre*fibre*fibre*heat*heat;
                    float pulse=0.84+0.16*sin(13*sampleU-tick*_RP_Motion.x*6+float(j));
                    shade=lerp(ShockTint(1.04),lerp(_RP_Tone.rgb,ShockTint(0.51),_RP_Thermal.w),
                        0.07+0.82*sampleU);
                    strength=(0.032+0.74*hotter)*_RP_Layers.y*flicker*pulse*
                        (1-smoothstep(0.01,0.99,sampleU))*lerp(1,saturate(_RP_Motion.w),sampleU);
                    width*=(0.47+0.64*fibre)*(1+0.36*sampleU);
                }
                else
                {
                    // Deterministic ballistic fragments start on the sampled
                    // shoulder. Their scattered lifetimes avoid visible resets.
                    float seed=float(itemId-208);
                    float phase=tick*_RP_Edge.y*(0.97+1.22*Seed(seed+13))+Seed(seed);
                    float age=frac(phase);
                    float birth=seed+17*floor(phase);
                    float mass=Seed(birth+3);
                    mass*=mass;
                    float lengthKm=min(_RP_Edge.w,scale*_RP_Motion.z*(3.2+29*mass));
                    float3 base=lerp(rim.xyz,next.xyz,Seed(birth+8));
                    float3 drift=radial*(0.45+1.85*Seed(birth+5)) +
                        cross(wind,radial)*(Seed(birth+9)-0.5)*1.7;
                    float3 start=base+radial*(scale*0.033);
                    float3 travel=scale*drift;
                    float endAge=min(1,age+0.012+0.025*Seed(birth+16)+0.095*mass*mass);
                    a=start+travel*age-wind*(lengthKm*age*(0.37+0.63*age));
                    b=start+travel*endAge-wind*(lengthKm*endAge*(0.37+0.63*endAge));
                    width=scale*(0.004+0.009*Seed(birth+11)+0.013*mass);
                    strength=(0.34+1.29*Seed(birth+14)+2.3*mass)*smoothstep(0,0.06,age)*(1-smoothstep(0.12,0.98,age));
                    // Larger fragments cool more slowly. Evaluate both ends
                    // so the trail behind a hot speck also reddens and fades.
                    float u=(v==1 || v==2 || v==4) ? endAge : age;
                    float kelvin=300+max(0,_RP_Thermal.x-300)*exp(-u*(0.79-0.47*mass));
                    float t=saturate((kelvin-750)/2150);
                    shade=HotTint(t);
                    strength*=t*(0.55+2.86*t);
                }
                if (itemId<208) strength*=EntryRadiance();
                float3 p=mul(a+_RP_Centre.xyz,(float3x3)_RA_CamToWorld)/_RP_Unit;
                float3 q=mul(b+_RP_Centre.xyz,(float3x3)_RA_CamToWorld)/_RP_Unit;
                float4 pa=mul(UNITY_MATRIX_P,float4(p,1));
                float4 pb=mul(UNITY_MATRIX_P,float4(q,1));
                float2 lineDir=(pb.xy/max(pb.w,0.001)-pa.xy/max(pa.w,0.001))*_ScreenParams.xy;
                lineDir*=rsqrt(max(1e-8,dot(lineDir,lineDir)));
                float along=(v==1 || v==2 || v==4) ? 1 : 0;
                float side=(v==2 || v==4 || v==5) ? 1 : -1;
                float4 pos=lerp(pa,pb,along);
                float depth=-lerp(p.z,q.z,along);
                float radius=0.5*_ScreenParams.y*abs(UNITY_MATRIX_P._m11)*width/(_RP_Unit*max(depth,0.001));
                float px=clamp(radius,itemId>=208 ? 0.88 : 0.65,itemId>=208 ? 3.0 : 36.0);
                pos.xy+=float2(-lineDir.y,lineDir.x)*side*px*5.4*pos.w/_ScreenParams.xy;
                EmberVertex o;
                o.pos=pos;
                o.uv=ComputeScreenPos(pos);
                // Preserve the integrated energy of unresolved sparks as
                // the camera recedes, using the same minimum filter width.
                float coverage=saturate(radius/0.48);
                if (itemId>=208) coverage=sqrt(coverage);
                o.color=float4(shade,strength*heat*_RP_Layers.w*coverage);
                o.shape=float3(side*2.7,depth,itemId>=208 ? along : 0);
                return o;
            }

            float4 RimPixel(EmberVertex i):SV_Target
            {
                float z=i.shape.y*_RP_Unit;
                if(z<_RP_Time.z || (_RP_Time.w>0 && z>=_RP_Time.w)) discard;
                float ground=SceneEyeDepth(SAMPLE_DEPTH_TEXTURE_PROJ(_CameraDepthTexture,UNITY_PROJ_COORD(i.uv)));
                if(i.shape.y>ground) discard;
                float r2=i.shape.x*i.shape.x;
                // A hot leading speck and a much dimmer, constant-width afterglow.
                float luminosity=(1-i.shape.z)*(0.30+0.70*exp(-18*i.shape.z));
                float light=(exp(-2.85*r2)+0.21*exp(-0.59*r2))*luminosity*i.color.w;
                return float4(i.color.rgb*light,0);
            }
            ENDCG
        }

        // An orthographic projection into the airflow. Max blending selects
        // the first exposed triangle regardless of winding or submission order.
        Pass
        {
            Name "WindwardDepth"
            Cull Off ZWrite Off ZTest Always
            Blend One One
            BlendOp Max
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex WindVertex
            #pragma fragment WindPixel
            #include "UnityCG.cginc"
            float4 _RP_Wind;
            struct Contact
            {
                float4 pos : SV_POSITION;
                float height : TEXCOORD0;
            };
            Contact WindVertex(float4 vertex : POSITION)
            {
                float3 offset=mul(unity_ObjectToWorld,vertex).xyz*0.001;
                float2 xy=float2(dot(offset,_RP_Span),dot(offset,_RP_Lift));
                #if UNITY_UV_STARTS_AT_TOP
                    xy.y=-xy.y;
                #endif
                Contact o;
                o.pos=float4(xy*2.0/(_RP_Grid.xy*_RP_Grid.z),0.5,1);
                o.height=0.5+dot(offset,_RP_Wind.xyz)/(2.2*_RP_Grid.w);
                return o;
            }
            float4 WindPixel(Contact i) : SV_Target { return saturate(i.height).xxxx; }
            ENDCG
        }

        // Integrate a small luminous patch at each independent wind contact.
        // No triangle is drawn between the wing and a distant fuselage point.
        Pass
        {
            Name "EntryFront"
            Cull Off ZWrite Off ZTest Always
            Blend One One
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex FrontVertex
            #pragma fragment FrontPixel
            #include "UnityCG.cginc"
            #include "../Include/Fullscreen.hlsl"
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4 _RP_Centre, _RP_Wind, _RP_Time, _RP_Edge, _RP_Shape, _RP_Layers, _RP_Air;
            float _RP_Unit;
            struct Patch
            {
                float4 pos : SV_POSITION;
                float4 uv : TEXCOORD0;
                float4 shape : TEXCOORD1;
                float2 strength : TEXCOORD2;
            };
            Patch FrontVertex(uint id : SV_VertexID)
            {
                uint index=id/6, v=id%6, w=(uint)_RP_Grid.x;
                float2 cell=float2(index%w,index/w)+0.5;
                float depth=tex2Dlod(_RP_WindDepth,float4(cell/_RP_Grid.xy,0,0)).r;
                Patch o=(Patch)0;
                if(depth<0.01) { o.pos=float4(2,2,0,1); return o; }
                float pitch=_RP_Grid.z;
                float2 offset=(cell-0.5*_RP_Grid.xy)*pitch;
                float3 radial=offset.x*_RP_Span+offset.y*_RP_Lift;
                float axial=(depth-0.5)*2.2*_RP_Grid.w;
                float scale=_RP_Air.x;
                float gap=scale*_RP_Shape.x*(0.120+0.10*_RP_Air.y);
                float3 contact=radial+_RP_Wind.xyz*(axial+gap);
                float3 eye=mul(contact+_RP_Centre.xyz,(float3x3)_RA_CamToWorld)/_RP_Unit;
                if(eye.z>=-0.001) { o.pos=float4(2,2,0,1); return o; }
                float4 pos=mul(UNITY_MATRIX_P,float4(eye,1));
                float sigma=max(1.03*pitch,scale*(0.042+0.017*_RP_Shape.y));
                float pp=0.5*_ScreenParams.y*abs(UNITY_MATRIX_P._m11)/(-eye.z*_RP_Unit);
                float radius=max(0.85,sigma*pp);
                float2 corner=float2((v==1 || v==2 || v==4) ? 1 : -1,(v==2 || v>=4) ? 1 : -1);
                // A swept surface covers more than one axial cell per
                // transverse sample. Filter along the projected stream,
                // retaining the narrow width of the leading edge.
                float3 axis=mul(_RP_Wind.xyz,(float3x3)_RA_CamToWorld);
                float4 delta=mul(UNITY_MATRIX_P,float4(axis,0));
                float2 screen=(delta.xy-pos.xy*(delta.w/pos.w))*_ScreenParams.xy;
                float2 along=dot(screen,screen)>1e-6 ? normalize(screen) : float2(1,0);
                float stretch=1+1.95*length(axis.xy);
                float2 quad=along*(stretch*corner.x)+float2(-along.y,along.x)*corner.y;
                pos.xy+=quad*6.0*radius*pos.w/_ScreenParams.xy;
                float flux=pitch*pp/radius;
                float flicker=0.95+0.05*sin(_RP_Time.x*_RP_Shape.w*6+offset.x/max(scale,1e-6)*2.1);
                o.pos=pos;
                o.uv=ComputeScreenPos(pos);
                o.shape=float4(corner*3,-eye.z,flux*flux*flicker*rsqrt(stretch));
                o.strength=float2(_RP_Edge.x,_RP_Layers.x)*_RP_Centre.w*EntryRadiance()*_RP_Layers.w;
                return o;
            }
            float4 FrontPixel(Patch i) : SV_Target
            {
                float z=i.shape.z*_RP_Unit;
                if(z<_RP_Time.z || (_RP_Time.w>0 && z>=_RP_Time.w)) discard;
                float r2=dot(i.shape.xy,i.shape.xy);
                if(r2>9) discard;
                float ground=SceneEyeDepth(SAMPLE_DEPTH_TEXTURE_PROJ(_CameraDepthTexture,UNITY_PROJ_COORD(i.uv)));
                if(i.shape.z>ground) discard;
                float3 core=ShockTint(0.99)*(0.129*exp(-1.04*r2)*i.strength.x);
                float3 diffuse=ShockTint(0.69)*(0.032*exp(-0.42*r2)*i.strength.y);
                return float4((core+diffuse)*i.shape.w,0);
            }
            ENDCG
        }
    }
    Fallback Off
}
