// Fills the two repeating 3D noise textures the volumetric clouds are carved from, one slice per draw.
// Done once at start-up; after that a cloud sample costs texture lookups instead of noise evaluations.
//
// Pass 0 "Shape":  large billows. Gradient noise gives the connected, lumpy masses; cellular noise rounds
//                  them into the cauliflower forms of convective cloud (the combination described in the
//                  published real-time cloud rendering literature).
// Pass 1 "Detail": small cellular noise used to erode the edges.
Shader "ReAtmo/Clouds/NoiseBake"
{
    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        CGINCLUDE
        #pragma target 3.5
        #include "UnityCG.cginc"
        #include "../Include/Fullscreen.hlsl"
        #include "../Include/Noise.hlsl"

        float4 _RV_Slice;   // x depth coordinate of the slice being drawn, 0..1
        ENDCG

        Pass
        {
            Name "Shape"
            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment Frag

            float4 Frag(FullscreenVaryings i) : SV_Target
            {
                float3 uvw = float3(i.uv, _RV_Slice.x);
                float perlin = saturate(0.5 + 1.1 * PerlinFbmTile(uvw, 4.0, 4));
                float cells = WorleyFbmTile(uvw, 4.0);
                // Gradient noise lifted by cellular noise: keeps the large connected shapes, fills them with rounded lumps.
                float body = Remap(perlin, 0.0, 1.0, cells, 1.0);
                float finer = WorleyFbmTile(uvw, 8.0);
                float shape = saturate(Remap(body, finer - 1.0, 1.0, 0.0, 1.0));
                // The combination sits high in its range; stretch it so the texture uses all of 0..1.
                shape = saturate((shape - 0.5) * 2.0);
                return float4(shape, shape, shape, 1.0);
            }
            ENDCG
        }

        Pass
        {
            Name "Detail"
            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment Frag

            float4 Frag(FullscreenVaryings i) : SV_Target
            {
                float3 uvw = float3(i.uv, _RV_Slice.x);
                float detail = WorleyFbmTile(uvw, 2.0);
                // Store one squared distance field in the spare channel. Unlike
                // the fractal warp, its level sets are round and have no cusps
                // at the centres. Baked once, with the same wrap and mip chain.
                float radius = 1.0 - WorleyTile(uvw * 5.0, 5.0);
                // Pack the three periodic offsets used for the billow warp.
                // The red channel retains the original erosion field.
                return float4(detail, WorleyFbmTile(uvw + 2.4, 2.0),
                    WorleyFbmTile(uvw + 5.9, 2.0), 1.0 - radius*radius);
            }
            ENDCG
        }

        Pass
        {
            Name "Ice"
            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment Frag

            // One seamless brick, shared by every high layer. Keep the
            // round cell field separate from the three displacement fields.
            float4 Frag(FullscreenVaryings i) : SV_Target
            {
                float3 p = float3(i.uv, _RV_Slice.x);
                float3 drift = float3(PerlinFbmTile(p,4,3),
                    PerlinFbmTile(p.yzx + 0.41,4,3), PerlinFbmTile(p.zxy + 0.79,4,3));
                return float4(0.5 + drift, WorleyFbmTile(p,6));
            }
            ENDCG
        }
    }
    Fallback Off
}
