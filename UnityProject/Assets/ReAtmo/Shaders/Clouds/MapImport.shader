Shader "ReAtmo/Clouds/MapImport"
{
    SubShader
    {
        Pass
        {
            ZTest Always ZWrite Off Cull Off
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex FullscreenVert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "../Include/Fullscreen.hlsl"
            sampler2D _InputMap;
            float4 _InputMap_TexelSize;
            float4 _Channel;
            float _Face;

            // D3D face order +X,-X,+Y,-Y,+Z,-Z. UV.y increases northwards.
            float4 Frag(FullscreenVaryings i) : SV_Target
            {
                float2 uv = i.uv;
                if (_Face >= 0.0)
                {
                    float2 angle = (uv - 0.5) * float2(6.28318531, 3.14159265);
                    float3 p = float3(cos(angle.x) * cos(angle.y), sin(angle.y), sin(angle.x) * cos(angle.y));
                    float3 m = abs(p);
                    float face;
                    if (m.x >= m.z && m.x >= m.y)
                    {
                        face = p.x > 0 ? 0 : 1;
                        uv = float2(-sign(p.x) * p.z, p.y) / m.x;
                    }
                    else if (m.y >= m.z)
                    {
                        face = p.y > 0 ? 2 : 3;
                        uv = float2(p.x, -sign(p.y) * p.z) / m.y;
                    }
                    else
                    {
                        face = p.z > 0 ? 4 : 5;
                        uv = float2(sign(p.z) * p.x, p.y) / m.z;
                    }
                    clip(0.25 - abs(face - _Face));
                    uv = uv * 0.5 + 0.5;
                }
                float2 pad = 0.5 * abs(_InputMap_TexelSize.xy);
                uv = clamp(uv, pad, 1.0 - pad);
                float value = dot(tex2Dlod(_InputMap, float4(uv, 0, 0)), _Channel);
                return float4(value, value, value, 1);
            }
            ENDCG
        }
    }
    Fallback Off
}
