// Diagnostic shader: reads the camera depth texture.
// Pass 0 writes raw / linear01 / eye depth into a float target for CPU readback.
// Pass 1 draws a log-scaled grey visualisation for on-screen overlays.
Shader "ReAtmo/Debug/DepthProbe"
{
    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            Name "Readback"

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex FullscreenVert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "../Include/Fullscreen.hlsl"

            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);

            float4 Frag(FullscreenVaryings i) : SV_Target
            {
                float raw = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, ScreenUV(i));
                float eye = SceneEyeDepth(raw);
                return float4(raw, saturate(eye / _ProjectionParams.z), eye, 1.0);
            }
            ENDCG
        }

        Pass
        {
            Name "Overlay"

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex FullscreenVert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "../Include/Fullscreen.hlsl"

            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);

            float4 Frag(FullscreenVaryings i) : SV_Target
            {
                float2 suv = ScreenUV(i);
                float raw = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, suv);
            #if defined(UNITY_REVERSED_Z)
                bool isFar = raw <= 0.0;
            #else
                bool isFar = raw >= 1.0;
            #endif
                float eye = SceneEyeDepth(raw);
                // 0.1 m .. 100,000 km mapped to black .. white
                float g = saturate((log10(max(eye, 1e-3)) + 1.0) / 9.0);
                // A red wedge in the top-left corner makes the image orientation obvious in screenshots.
                if (suv.x < 0.08 && suv.y > 0.86) return float4(1.0, 0.0, 0.0, 1.0);
                return isFar ? float4(0.0, 0.0, 0.3, 1.0) : float4(g, g, g, 1.0);
            }
            ENDCG
        }
    }
    Fallback Off
}
