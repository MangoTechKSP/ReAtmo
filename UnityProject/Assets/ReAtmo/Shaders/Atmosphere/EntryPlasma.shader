// Detached shock emission and a translucent downstream flow around the active vessel.
Shader "ReAtmo/Atmosphere/EntryPlasma"
{
    SubShader
    {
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
                    float3 tint = lerp(float3(1,0.103,0.30),float3(1,0.80,0.86),nose*core*_RP_Centre.w);
                    float radiated = (lengthRay/3.0) * length(ray) * bands * decay * (0.12 + 1.7*nose*nose) * (0.40+0.60*core);
                    radiated *= _RP_Centre.w * lerp(1.0, 0.74, smoothstep(0.004,0.026,projected));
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
                UNITY_BRANCH if (_RP_Layers.x>0 && HitEllipsoid(localOrigin,localDirection,outerRadius,shell))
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

                // Estimate the full column before encoding portions into the
                // gamma target. Otherwise two half columns add up brighter
                // than the same wake seen by one camera at the split.
                float share = 1;
                if (stop > start && (sceneStart > start || cameraEnd < stop))
                    share = clamp((min(stop,cameraEnd)-max(start,sceneStart))/(stop-start),0.02,1);
                start = max(start,sceneStart);
                stop = min(stop,sceneLimit);
                UNITY_BRANCH if (_RP_Layers.y>0 && stop > start)
                {
                    float farWake=saturate((axialO+0.5*(start+stop)*axialD)/endCap);
                    int samples = (int)lerp(lerp(11,18,saturate(_RP_Time.y)),8,smoothstep(0.18,0.84,farWake));
                    float dt = (stop-start)/samples;
                    float weight = dt*length(float2(sqrt(slope2),2.5*axialD/endCap));
                    UNITY_LOOP for (int j=0; j<samples; j++)
                    {
                        float t = start+(j+0.5)*dt;
                        float back = axialO + axialD*t;
                        float life = saturate(back/endCap);
                        float3 radial = radialO + radialD*t;
                        float r = length(radial);
                        // The detached shoulder expands over a few hull
                        // widths. The distant streak narrows independently
                        // of the length and pitch of the bright envelope.
                        // Measure expansion in projected hull radii. The
                        // requested far length must not inflate the hot part
                        // when watching a wide craft from the side.
                        float downstream=max(0,back)*length(localFlow*halfSize)/max(_RP_Air.x,1e-6);
                        float age=downstream/max(0.2,_RP_Motion.z*(0.68+0.59*_RP_Air.z));
                        float neck=(0.89+0.42*_RP_Air.y)*_RP_Envelope.x;
                        float flare=1-exp(-1.82*age);
                        float x=max(0,age-neck)/(1.12+1.65*_RP_Envelope.y);
                        float close=1-rcp(1+x*x);
                        float band=lerp(1.01+flare*_RP_Envelope.w*(0.13+0.27*_RP_Air.z+0.13*_RP_Air.y),
                                          0.11*_RP_Envelope.z,close);
                        float softness=lerp(0.14+0.16*flare,0.16*_RP_Envelope.z,close);
                        // Integrate a minimum angular width for a remote trail.
                        float span = max(softness,0.48*_RA_March.z*t/max(_RP_Air.x,1e-6));
                        float edge = (r-band)/span;
                        if ((edge>3.2 || (edge< -3.2 && _RP_Layers.z<=0)) || r>=wall) continue;
                        float3 grain=radial*4.7+localFlow*(clock*2.5*_RP_Motion.x-2.25*log2(1+age)-life*13.0);
                        float curl=Perlin3(grain)*(1-0.65*life);
                        float braid=sin(dot(grain,float3(1.7,2.6,1.2))+curl*2.4);
                        float strand=saturate(0.68+_RP_Motion.y*(2.25*curl+0.72*braid));
                        edge-=curl*(0.23+0.83*flare);
                        float plume=exp(-edge*edge)*strand*softness/span;
                        float inside=1-smoothstep(0.0,band+span,r);
                        plume+=0.36*_RP_Layers.z*flare*inside*lerp(0.61,1.0,strand);
                        plume*=smoothstep(-0.32,0.55,back)*(1-smoothstep(2.56,wall,r));
                        plume*=lerp(1.0,_RP_Motion.w,close)*exp(-1.42*life)*(1-smoothstep(0.57,1.0,life));
                        plume*=0.24+0.76*exp(-0.34*age);
                        float light = _RP_Centre.w * plume * weight * 0.119;
                        emission += light*lerp(float3(1,0.14,0.036),_RP_Tone.rgb,saturate(0.07+0.21*flare+0.52*close+life));
                        tau += light*0.31;
                    }

                    // The thin core can fit between successive samples of the
                    // wide envelope. Resolve it at the closest approach of
                    // the actual, depth-clipped ray. Broaden subpixel lines
                    // while conserving their energy under camera motion.
                    UNITY_BRANCH if (slope2>1e-8 && _RP_Motion.w>0)
                    {
                        float closestT=clamp(-dot(radialO,radialD)/slope2,start,stop);
                        float backCore=axialO+axialD*closestT;
                        float u=saturate(backCore/endCap);
                        float diameters=backCore*length(localFlow*halfSize)/max(2*_RP_Air.x,1e-6);
                        float coreOn=smoothstep(0.7,2.8,diameters)*(1-smoothstep(0.48,1.0,u));
                        float3 delta=radialO+radialD*closestT;
                        float width=_RP_Envelope.z*lerp(0.19,0.046,sqrt(u));
                        float px=closestT*_RA_March.z/max(_RP_Air.x,1e-6);
                        float radius2=width*width+0.64*px*px;
                        float rr=dot(delta,delta)/max(1e-7,radius2);
                        float advect=log2(1+max(0,diameters))*5.4-clock*_RP_Motion.x*4.2;
                        float flutter=1+0.24*_RP_Motion.y*(sin(advect)+sin(2.51*advect));
                        float energy=_RP_Centre.w*_RP_Motion.w*coreOn*exp(-1.63*u)*flutter;
                        energy*=width*rsqrt(radius2)*(0.137*exp(-1.6*rr)+0.058*exp(-0.14*rr));
                        energy*=saturate((stop-start)*sqrt(slope2)*0.85);
                        emission+=energy*lerp(float3(1.0,0.64,0.38),_RP_Tone.rgb,saturate(0.44+u));
                        tau+=energy*0.44;
                    }
                }
                tau*=_RP_Layers.w;
                emission*=_RP_Layers.w;
                if (tau < 0.001) discard;
                emission /= share;
                float3 color = _RA_Flags.w > 0.5 ? emission*1.6 : 1-exp(-emission*1.10);
                // Keep gamma encoding from turning the last faint samples
                // into a visible cutoff on the edge of the wake envelope.
                float edgeFade = smoothstep(0.001,0.041,tau/share);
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

            EmberVertex RimVertex(uint id:SV_VertexID)
            {
                uint itemId=id/6, v=id%6;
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
                float3 shade=float3(1.0,0.33,0.08);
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
                    shade=lerp(float3(1.0,0.72,0.51),shade,t);
                }
                else if (itemId<80)
                {
                    a=Front(rim.xyz,1);
                    b=Front(next.xyz,1);
                    strength=_RP_Layers.x*(0.30+0.26*rim.w)*flicker;
                    shade=lerp(shade,float3(1,0.76,0.54),heat);
                }
                else if (itemId<96)
                {
                    a=Front(rim.xyz,1);
                    float extent=min(scale*_RP_Motion.z*(1+_RP_Envelope.x*(0.55+_RP_Air.z)),_RP_Edge.w);
                    b=a-wind*extent+radial*(scale*_RP_Envelope.w*(0.36+0.45*_RP_Air.z));
                    shade=lerp(shade,_RP_Tone.rgb,0.52);
                    strength=0.18*_RP_Layers.y*flicker;
                    width*=2.9;
                }
                else
                {
                    // Deterministic ballistic fragments start on the sampled
                    // shoulder. Their scattered lifetimes avoid visible resets.
                    float seed=float(itemId);
                    float phase=tick*_RP_Edge.y*(0.97+1.22*Seed(seed+13))+Seed(seed);
                    float age=frac(phase);
                    float birth=seed+17*floor(phase);
                    float lengthKm=min(_RP_Edge.w,scale*_RP_Motion.z*(3.2+18*Seed(birth+3)));
                    float3 base=lerp(rim.xyz,next.xyz,Seed(birth+8));
                    float3 drift=radial*(0.45+1.85*Seed(birth+5)) +
                        cross(wind,radial)*(Seed(birth+9)-0.5)*1.7;
                    float3 start=base+radial*(scale*0.033);
                    float3 travel=scale*drift;
                    float endAge=min(1,age+0.026+0.031*Seed(birth+16));
                    a=start+travel*age-wind*(lengthKm*age*(0.37+0.63*age));
                    b=start+travel*endAge-wind*(lengthKm*endAge*(0.37+0.63*endAge));
                    width=scale*(0.004+0.012*Seed(birth+11));
                    strength=(0.45+1.45*Seed(birth+14))*smoothstep(0,0.06,age)*(1-smoothstep(0.12,0.98,age));
                    shade=lerp(float3(1,0.83,0.56),float3(1,0.074,0.012),sqrt(age));
                }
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
                float px=clamp(radius,0.65,itemId>=96 ? 3.0 : 36.0);
                pos.xy+=float2(-lineDir.y,lineDir.x)*side*px*5.4*pos.w/_ScreenParams.xy;
                EmberVertex o;
                o.pos=pos;
                o.uv=ComputeScreenPos(pos);
                o.color=float4(shade,strength*heat*_RP_Layers.w*saturate(radius/0.48));
                o.shape=float3(side*2.7,depth,itemId>=80 ? along : 0);
                return o;
            }

            float4 RimPixel(EmberVertex i):SV_Target
            {
                float z=i.shape.y*_RP_Unit;
                if(z<_RP_Time.z || (_RP_Time.w>0 && z>=_RP_Time.w)) discard;
                float ground=SceneEyeDepth(SAMPLE_DEPTH_TEXTURE_PROJ(_CameraDepthTexture,UNITY_PROJ_COORD(i.uv)));
                if(i.shape.y>ground) discard;
                float r2=i.shape.x*i.shape.x;
                float light=(exp(-2.85*r2)+0.21*exp(-0.59*r2))*(1-i.shape.z)*i.color.w;
                return float4(i.color.rgb*light,0);
            }
            ENDCG
        }
    }
    Fallback Off
}
