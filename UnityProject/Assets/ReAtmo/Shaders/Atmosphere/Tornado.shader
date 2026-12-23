Shader "ReAtmo/Atmosphere/Tornado"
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
            #pragma fragment Funnel
            #include "UnityCG.cginc"
            #include "../Include/Fullscreen.hlsl"
            #include "../Include/AtmosphereCommon.hlsl"
            #include "../Include/PlanetRay.hlsl"

            float4 _RE_Tornado, _RE_TornadoMotion;
            float4 _RE_TornadoTime;

            float4 Funnel(FullscreenVaryings i) : SV_Target
            {
                PlanetRay ray = BuildPlanetRay(i);
                float3 foot = _RE_Tornado.xyz;
                float height = _RE_Tornado.w;
                float3 up = normalize(ray.origin + foot);
                float3 axis = up;
                float3 stem = axis * height + _RE_TornadoMotion.xyz;
                float lengthStem = length(stem);
                axis = stem / lengthStem;
                float3 fromFoot = -foot;
                float alignedRay = dot(ray.dir, axis);
                float alignedOrigin = dot(fromFoot, axis);
                float3 viewAcross = ray.dir - axis * alignedRay;
                float3 across = fromFoot - axis * alignedOrigin;
                float a = dot(viewAcross, viewAcross);
                float b = dot(viewAcross, across);
                float bound = height * 0.19 + 0.08;
                float discriminant = b*b-a*(dot(across,across)-bound*bound);
                if (discriminant <= 0 || a < 1e-5 || abs(alignedRay) < 1e-5 && (alignedOrigin < 0 || alignedOrigin > lengthStem)) discard;

                float acrossSpan = sqrt(discriminant);
                float minT = max(0, (-b-acrossSpan)/a);
                float maxT = min(ray.surfaceT, (-b+acrossSpan)/a);
                if (abs(alignedRay) >= 1e-5)
                {
                    float s0 = -alignedOrigin / alignedRay;
                    float s1 = (lengthStem-alignedOrigin) / alignedRay;
                    minT = max(minT, min(s0,s1));
                    maxT = min(maxT, max(s0,s1));
                }
                if (maxT <= minT) discard;

                float spin = _RE_TornadoTime.y;
                float3 acrossX = normalize(cross(axis, abs(axis.y) < 0.93 ? float3(0,1,0) : float3(0,0,1)));
                float3 acrossY = cross(axis, acrossX);
                float stepLen = (maxT - minT) / 10.0;
                float fog = 0;
                UNITY_LOOP for (int j = 0; j < 10; j++)
                {
                    float t = minT + (j + 0.5) * stepLen;
                    float h = saturate((alignedOrigin + alignedRay*t) / lengthStem);
                    float2 radial = float2(dot(across + viewAcross*t, acrossX), dot(across + viewAcross*t, acrossY));
                    radial -= 0.04 * float2(sin(h*9+_RE_TornadoTime.x*0.3),cos(h*9+_RE_TornadoTime.x*0.3)) * sin(h*RA_PI);
                    float envelope = lerp(0.035, bound*0.92, h*h) + 0.045*exp(-h*18);
                    float azimuth = atan2(radial.y, radial.x);
                    float roll = 0.72 + 0.18*sin(3*azimuth + h*26 - spin*_RE_TornadoTime.x*0.88)
                        + 0.10*sin(7*azimuth - h*42 - spin*_RE_TornadoTime.x*1.46);
                    float radius = length(radial);
                    float edge = 1.0 - smoothstep(envelope*0.38, envelope*max(0.57,roll), radius);
                    float wisps = (1.0-smoothstep(envelope*0.7,envelope*1.13,radius)) * 0.12;
                    fog += (edge + wisps) * (0.46 + 0.54*roll) * (1 - smoothstep(0.81,1.0,h));
                }
                float opacity = (1.0 - exp(-fog*stepLen*26.0)) * _RE_TornadoMotion.w;
                float day = smoothstep(-0.11,0.23,dot(up,_RA_SunDir.xyz));
                float3 funnel = lerp(float3(0.002,0.003,0.005),float3(0.032,0.035,0.041),day);
                float3 air = exp(-(_RA_MieExt.rgb+_RA_Rayleigh.rgb)*max(0, minT));
                float3 radiance = funnel * air * _RA_Sun.rgb;
                float3 color = _RA_Flags.w > 0.5 ? radiance * _RA_Sun.a * 0.10 : Tonemap(radiance);
                return float4(LinearToTarget(color)*opacity, opacity);
            }

            ENDCG
        }
    }
    Fallback Off
}
