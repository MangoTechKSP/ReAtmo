Shader "Hidden/ReAtmo/Test/WindContinuity"
{
    SubShader
    {
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex FullscreenVert
            #pragma fragment CheckStreet
            #include "UnityCG.cginc"
            #include "../Shaders/Include/Fullscreen.hlsl"
            #include "../Shaders/Include/AtmosphereCommon.hlsl"
            #include "../Shaders/Include/PlanetRay.hlsl"
            #include "../Shaders/Include/Noise.hlsl"
            #include "../Shaders/Include/CloudCoverage.hlsl"
            #include "../Shaders/Include/CloudOptics.hlsl"
            #include "../Shaders/Include/VolumeCloudCommon.hlsl"
            float4 CheckStreet(FullscreenVaryings i) : SV_Target
            {
                float angle = (i.uv.x - 0.5) * RA_PI;
                float3 p = _RV_Shell.x * float3(-cos(angle), sin(angle), 0);
                float3 arc = float3(0,0,0.00001);
                float a = WindStreet(p + arc, 0);
                float b = WindStreet(p - arc, 0);
                float c = WindStreet(p + float3(0,0,1.4), 0);
                float3 pole = float3(cos(2*angle)*0.001, _RV_Shell.x, sin(2*angle)*0.001);
                return float4(abs(a-b), abs(a-c), length(WindWarp(pole)), length(WindWarp(-pole)));
            }
            ENDCG
        }
    }
    Fallback Off
}
