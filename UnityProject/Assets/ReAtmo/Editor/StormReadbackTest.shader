Shader "Hidden/ReAtmo/Test/StormReadback"
{
    SubShader
    {
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex FullscreenVert
            #pragma fragment Pattern
            #include "UnityCG.cginc"
            #include "../Shaders/Include/Fullscreen.hlsl"

            float4 Pattern(FullscreenVaryings i) : SV_Target
            {
                uint2 pixel = (uint2)floor(i.uv * 64.0);
                uint x = pixel.x, y = pixel.y;
                return float4(x < 8 ? 0 : 3*x, 3*y + 1, (x + 2*y) % 67 + 50, 249 - y) / 255.0;
            }
            ENDCG
        }
    }
    Fallback Off
}
