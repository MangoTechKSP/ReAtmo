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
                    float bands = 0.85 + 0.15*Perlin3(p*float3(7.6,4.5,7.6) + flow * (clock*3.8));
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
                float standOff = lerp(0.26,0.14,smoothstep(5,24,_RP_Wind.w));
                float3 localOrigin = mul((float3x3)_RP_Frame,origin)*inverse - localFlow*standOff*0.37;
                float outerRadius = 1.0 + standOff + 0.13;
                float innerRadius = 1.0 + standOff*0.45;
                float2 shell, clear;
                float3 emission = 0;
                float tau = 0;
                UNITY_BRANCH if (HitEllipsoid(localOrigin,localDirection,outerRadius,shell))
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
                float wall = 2.72;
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
                UNITY_BRANCH if (stop > start)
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
                        float spread = 1-exp(-10*life);
                        float band = 1.075 + 0.69*spread;
                        float softness = 0.16 + 0.27*spread + 0.29*life;
                        float edge = (r-band)/softness;
                        if (abs(edge) > 3.2 || r >= wall) continue;

                        // Advect hull-relative strands through the expanding
                        // annulus. Keep the core clear near the silhouette.
                        float3 grain = radial*(5.3/band) + localFlow*(clock*2.5-life*10.0);
                        float curl = Perlin3(grain)*(1-0.72*life);
                        float braid = sin(dot(grain,float3(1.7,2.6,1.2)) + curl*2.4);
                        float strand = saturate(0.72 + 0.62*curl + 0.13*braid);
                        edge -= curl*(0.42+0.78*spread);
                        float plume = exp(-edge*edge) * strand;
                        plume *= smoothstep(0.89-0.75*spread,1.07-0.55*spread,r)*(1-smoothstep(2.10,wall,r));
                        plume *= smoothstep(-0.32,0.48,back)*exp(-2.10*life)*(1-smoothstep(0.54,1.0,life));
                        float light = _RP_Centre.w * plume * weight * 0.27;
                        emission += light*lerp(float3(1,0.24,0.37),float3(0.68,0.044,0.24),saturate(life*2));
                        tau += light*0.31;
                    }
                }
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
    }
    Fallback Off
}
