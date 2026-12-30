Shader "ReAtmo/Lighting/CanopyLight"
{
    SubShader
    {
        Pass
        {
            Cull Off ZWrite Off ZTest Always ColorMask RGB
            Blend DstColor Zero
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex FullscreenVert
            #pragma fragment CanopyPixel
            #include "UnityCG.cginc"
            #include "../Include/Fullscreen.hlsl"
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _RCL_Shadow;
            float _RCL_Ready;
            float4 _RCL_Crowns[3]; // eye-relative centre and inverse radius squared
            float4 _RCL_Sun;       // direction and contrast
            float4 _RCL_Info;      // mask pixel size, count, range

            // Only a point downstream of the crown can receive its shadow.
            float Beam(float3 toTree, float3 sun, float inverseRadius2)
            {
                float along = dot(toTree,sun);
                float3 lateral = toTree - sun*along;
                return saturate(1-dot(lateral,lateral)*inverseRadius2)
                     * saturate(along*0.5) * saturate((40-along)*0.125);
            }

            // Keep full shade and uniform lighting unchanged. In particular a
            // bright neighbour cannot add a sun fleck to an occluded pixel.
            float Fleck(float centre, float mean, float coverage)
            {
                return coverage * centre * max(0,centre-mean);
            }

            float4 CanopyPixel(FullscreenVaryings i) : SV_Target
            {
                UNITY_BRANCH if (_RCL_Ready < 0.5) discard;
                float2 uv = ScreenUV(i);
                float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(uv,0,0));
                float z = SceneEyeDepth(raw);
                UNITY_BRANCH if (z >= _RCL_Info.w || z <= 0) discard;
                float3 ray = ViewDirection(ScreenNdc(i));
                float distanceToSurface = z / max(0.001,-ray.z);
                float3 p = ViewToWorldDirection(ray)*distanceToSurface;
                float weight = 0;
                UNITY_UNROLL for (int j=0; j<3; ++j)
                    if (j < _RCL_Info.z)
                        weight = max(weight,Beam(_RCL_Crowns[j].xyz-p,_RCL_Sun.xyz,_RCL_Crowns[j].w));
                weight *= saturate((_RCL_Info.w-distanceToSurface)*0.1);
                UNITY_BRANCH if (weight <= 0) discard;

                float2 dx = float2(_RCL_Info.x,0);
                float2 dy = float2(0,_RCL_Info.y);
                float centre = tex2Dlod(_RCL_Shadow,float4(uv,0,0)).r;
                float mean = tex2Dlod(_RCL_Shadow,float4(uv-dx,0,0)).r
                           + tex2Dlod(_RCL_Shadow,float4(uv+dx,0,0)).r
                           + tex2Dlod(_RCL_Shadow,float4(uv-dy,0,0)).r
                           + tex2Dlod(_RCL_Shadow,float4(uv+dy,0,0)).r;
                float gain = Fleck(centre,0.25*mean,weight)*_RCL_Sun.w;
                return float4(1 + gain*float3(1.0,0.96,0.83),1);
            }
            ENDCG
        }
    }
    Fallback Off
}
