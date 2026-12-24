Shader "Hidden/ReAtmo/Test/SolarPenumbra"
{
    SubShader
    {
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex FullscreenVert
            #pragma fragment TestHorizon
            #include "UnityCG.cginc"
            #include "../Shaders/Include/Fullscreen.hlsl"
            #include "../Shaders/Include/AtmosphereCommon.hlsl"
            float4 _TestSun;
            float4 TestHorizon(FullscreenVaryings i) : SV_Target
            {
                float mu = _TestSun.y + (i.uv.x * 2 - 1) * _TestSun.z;
                return float4(PlanetShadow(_TestSun.x, mu), mu, _RA_SkyExposure.w, 1);
            }
            ENDCG
        }
    }
    Fallback Off
}
