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

            float4 _RP_Centre, _RP_Wind, _RP_Radii, _RP_Time;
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
                    float radiated = lengthRay * length(ray) * bands * decay * (0.12 + 1.7*nose*nose) * (0.40+0.60*core);
                    radiated *= _RP_Centre.w * lerp(1.0, 0.74, smoothstep(0.004,0.026,projected));
                    emission += tint * radiated;
                    tau += radiated * 0.31;
                }
            }

            float4 Plasma(FullscreenVaryings input) : SV_Target
            {
                PlanetRay view = BuildPlanetRay(input);
                float sceneLimit = view.surfaceT;
                float3 origin = -_RP_Centre.xyz;
                float3 wind = normalize(_RP_Wind.xyz);
                float3 halfSize = max(_RP_Radii.xyz, 0.0005);
                float3 inverse = rcp(halfSize);
                float3 localFlow = normalize(mul((float3x3)_RP_Frame,wind)*inverse);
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
                    shell = float2(max(shell.x,0), min(shell.y,sceneLimit));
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
                float3 localWind = mul((float3x3)_RP_Frame,wind);
                float chord = rcp(length(localWind*inverse));
                float support = length(halfSize*localWind);
                // Projected area is pi*rx*ry*rz/chord.
                float width = sqrt(halfSize.x*halfSize.y*halfSize.z/chord);
                float tailLength = (2.0*support + 6.2*width)*lerp(0.85,1.35,_RP_Centre.w);
                float axialO = -dot(hullO,localFlow);
                float axialD = -dot(localDirection,localFlow);
                float3 radialO = hullO + localFlow*axialO;
                float3 radialD = localDirection + localFlow*axialD;

                // Clip against both caps and the cylindrical wall before
                // sampling. Treat parallel rays without dividing by zero.
                float start = 0;
                float stop = sceneLimit;
                float endCap = tailLength/chord;
                if (abs(axialD) > 1e-5)
                {
                    float2 caps = (float2(-0.32,endCap)-axialO)/axialD;
                    start = max(start,min(caps.x,caps.y));
                    stop = min(stop,max(caps.x,caps.y));
                }
                else if (axialO < -0.32 || axialO > endCap) stop = 0;
                float wall = 2.42;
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

                UNITY_BRANCH if (stop > start)
                {
                    int samples = (int)lerp(11,18,saturate(_RP_Time.y));
                    float dt = (stop-start)/samples;
                    float weight = dt*length(float2(sqrt(slope2),2.5*axialD/endCap));
                    UNITY_LOOP for (int j=0; j<samples; j++)
                    {
                        float t = start+(j+0.5)*dt;
                        float back = axialO + axialD*t;
                        float life = saturate(back/endCap);
                        float3 radial = radialO + radialD*t;
                        float r = length(radial);
                        float spread = 1-exp(-2.8*life);
                        float band = 1.09 + 0.74*spread;
                        float softness = 0.18 + 0.28*spread;
                        float edge = (r-band)/softness;
                        if (abs(edge) > 3.2 || r >= wall) continue;

                        // Advect hull-relative strands through the expanding
                        // annulus. Keep the core clear near the silhouette.
                        float3 grain = radial*(5.3/band) + localFlow*(clock*2.5-life*4.0);
                        float curl = Perlin3(grain);
                        float braid = sin(dot(grain,float3(1.7,2.6,1.2)) + curl*2.4);
                        float strand = saturate(0.72 + 0.62*curl + 0.13*braid);
                        edge -= curl*(0.42+0.78*spread);
                        float plume = exp(-edge*edge) * strand;
                        plume *= smoothstep(0.89,1.07,r)*(1-smoothstep(2.06,wall,r));
                        plume *= smoothstep(-0.32,0.48,back)*exp(-2.35*life)*(1-smoothstep(0.66,1.0,life));
                        float light = _RP_Centre.w * plume * weight * 0.38;
                        emission += light*lerp(float3(1,0.24,0.37),float3(0.68,0.044,0.24),saturate(life*2));
                        tau += light*0.31;
                    }
                }
                if (tau < 0.001) discard;
                float3 color = _RA_Flags.w > 0.5 ? emission*2.3 : 1-exp(-emission*1.72);
                // Keep gamma encoding from turning the last faint samples
                // into a visible cutoff on the edge of the wake envelope.
                float edgeFade = smoothstep(0.001,0.041,tau);
                return float4(LinearToTarget(color)*edgeFade,min(0.58,1.0-exp(-tau))*edgeFade);
            }
            ENDCG
        }
    }
    Fallback Off
}
