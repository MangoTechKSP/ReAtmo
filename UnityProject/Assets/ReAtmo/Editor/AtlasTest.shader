Shader "Hidden/ReAtmo/Test/Atlas"
{
    SubShader
    {
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex FullscreenVert
            #pragma fragment Chart
            #include "UnityCG.cginc"
            #include "../Shaders/Include/Fullscreen.hlsl"
            #include "../Shaders/Include/AtmosphereCommon.hlsl"
            #include "../Shaders/Include/PlanetRay.hlsl"
            #include "../Shaders/Include/Noise.hlsl"
            #include "../Shaders/Include/CloudCoverage.hlsl"
            float _Poles;
            float _Zoom;
            float4 Chart(FullscreenVaryings i) : SV_Target
            {
                float2 uv = i.uv;
                if (_Zoom > 0)
                {
                    float2 d = (uv-0.5)*float2(2,1)*_Zoom;
                    float3 dir = mul((float3x3)_RC_WorldToLayer, normalize(float3(d.x,1,d.y)));
                    float density = CloudField(dir, _Zoom/768, true);
                    return float4(density,density,density,1);
                }
                if (_Poles > 0)
                {
                    // Paired azimuthal views, north on the left and south on the right.
                    float2 d = float2(frac(uv.x*2)-0.5,uv.y-0.5)*2;
                    float r = length(d);
                    if (r > 1) return float4(0.035,0.035,0.035,1);
                    float2 geo = float2(atan2(d.y,d.x)/(2*RA_PI)+0.5,uv.x<0.5 ? 1-r/6 : r/6);
                    float ice = tex2Dlod(_RC_CoverageMap,float4(geo,0,1.5)).g;
                    return float4(ice,ice,ice,1);
                }
                float2 angles = (uv - 0.5) * float2(2*RA_PI, RA_PI);
                float3 p = float3(cos(angles.x)*cos(angles.y),sin(angles.y),sin(angles.x)*cos(angles.y));
                p = mul((float3x3)_RC_WorldToLayer,p);
                float2 raw = tex2Dlod(_RC_CoverageMap,float4(uv,0,3.4)).rg;
                return float4(raw,CloudField(p,0.00004,true),1);
            }
            ENDCG
        }
    }
}
