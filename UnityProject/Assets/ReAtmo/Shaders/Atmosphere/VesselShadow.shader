Shader "ReAtmo/Lighting/VesselShadow"
{
    SubShader
    {
        CGINCLUDE
        #pragma target 3.5
        #include "UnityCG.cginc"
        float4 _RVS_Origin; // centre, inverse span
        float4 _RVS_Sun;    // direction to source, attenuation
        float4 _RVS_Right;  // map tangent, texel size
        float4 _RVS_Up;
        sampler2D _RVS_Depth;

        float3 SunSpace(float4 vertex)
        {
            float3 p = (mul(unity_ObjectToWorld,vertex).xyz - _RVS_Origin.xyz) * _RVS_Origin.w;
            return 0.5 + float3(dot(p,_RVS_Right.xyz),dot(p,_RVS_Up.xyz),-dot(p,_RVS_Sun.xyz));
        }
        ENDCG

        // Only the vessel's solid submeshes enter this light-space depth map.
        Pass
        {
            Name "Cast"
            Cull Off ZWrite On ZTest LEqual ColorMask R
            CGPROGRAM
            #pragma vertex CastVert
            #pragma fragment CastFrag
            struct Caster { float4 pos : SV_POSITION; float depth : TEXCOORD0; };
            Caster CastVert(float4 vertex : POSITION)
            {
                Caster o;
                float3 p = SunSpace(vertex);
                o.depth = p.z;
                o.pos = float4(2*p.xy-1,p.z,1);
                #if UNITY_UV_STARTS_AT_TOP
                    o.pos.y = -o.pos.y;
                #endif
                #if defined(UNITY_REVERSED_Z)
                    o.pos.z = 1-p.z;
                #else
                    o.pos.z = lerp(UNITY_NEAR_CLIP_VALUE,1.0,p.z);
                #endif
                return o;
            }
            float CastFrag(Caster i) : SV_Target { return i.depth; }
            ENDCG
        }

        Pass
        {
            Name "Receive"
            Cull Back ZWrite Off ZTest Equal
            Blend DstColor Zero
            ColorMask RGB
            CGPROGRAM
            #pragma vertex ReceiveVert
            #pragma fragment ReceiveFrag
            struct Receiver
            {
                float4 pos : SV_POSITION;
                float3 chart : TEXCOORD0;
                float3 normal : TEXCOORD1;
            };
            Receiver ReceiveVert(appdata_base v)
            {
                Receiver o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.chart = SunSpace(v.vertex);
                o.normal = UnityObjectToWorldNormal(v.normal);
                return o;
            }

            float4 ReceiveFrag(Receiver i) : SV_Target
            {
                float3 normal = i.normal * rsqrt(max(dot(i.normal,i.normal),1e-8));
                float facing = dot(normal,_RVS_Sun.xyz);
                float loss = 0;
                UNITY_BRANCH if (facing > 0.04)
                {
                    float texel = _RVS_Right.w;
                    float2 xy = i.chart.xy / texel;
                    float2 centre = floor(xy) + 0.5;
                    // Evaluate the receiving plane at each tap. This keeps a
                    // sloping wing from shadowing itself along its leading edge.
                    float2 slope = float2(dot(normal,_RVS_Right.xyz),dot(normal,_RVS_Up.xyz)) / max(facing,0.15);
                    float occlusion = 0;
                    UNITY_UNROLL for (int y = -1; y <= 1; ++y)
                    UNITY_UNROLL for (int x = -1; x <= 1; ++x)
                    {
                        float2 tap = centre + float2(x,y);
                        float2 delta = tap - xy;
                        float2 w = saturate(1.5 - abs(delta));
                        float depth = tex2Dlod(_RVS_Depth,float4(tap*texel,0,0)).r;
                        float gap = (i.chart.z - depth) / texel + dot(slope,delta);
                        occlusion += w.x*w.y*smoothstep(0.55,1.35,gap);
                    }
                    // Each separable kernel sums to two for every subpixel offset.
                    loss = 0.25*occlusion*smoothstep(0.04,0.42,facing)*_RVS_Sun.w;
                }
                return float4(1-loss,1-loss,1-loss,1);
            }
            ENDCG
        }
    }
    Fallback Off
}
