Shader "ReAtmo/Lighting/CabinSun"
{
    SubShader
    {
        CGINCLUDE
        #pragma target 3.5
        #include "UnityCG.cginc"
        float4 _RCS_Centre; // cabin centreline and inverse depth span
        float4 _RCS_Right;  // scaled light-space axes and texel size
        float4 _RCS_Up;
        float4 _RCS_Sun;    // world direction and daylight
        float4 _RCS_Axis;   // fuselage axis and colour-space gain
        float4 _RCS_Tint;   // sun colour and scattering strength
        sampler2D _RCS_Map;

        float3 Chart(float3 p)
        {
            return 0.5 + float3(dot(p, _RCS_Right.xyz), dot(p, _RCS_Up.xyz),
                -dot(p, _RCS_Sun.xyz) * _RCS_Centre.w);
        }

        struct Caster { float4 pos : SV_POSITION; float depth : TEXCOORD0; };
        Caster CastVert(float4 vertex : POSITION)
        {
            Caster o;
            float3 p = Chart(mul(unity_ObjectToWorld, vertex).xyz - _RCS_Centre.xyz);
            o.depth = p.z;
            o.pos = float4(2*p.xy-1, p.z, 1);
            #if UNITY_UV_STARTS_AT_TOP
                o.pos.y = -o.pos.y;
            #endif
            #if defined(UNITY_REVERSED_Z)
                o.pos.z = 1-p.z;
            #else
                o.pos.z = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, p.z);
            #endif
            return o;
        }
        float4 CastFrag(Caster i) : SV_Target { return i.depth.xxxx; }
        ENDCG

        Pass
        {
            Name "Blockers"
            Cull Off ZWrite On ZTest LEqual ColorMask R
            CGPROGRAM
            #pragma vertex CastVert
            #pragma fragment CastFrag
            ENDCG
        }
        // Preserve R. Hardware depth rejects panes hidden by a wing or the roof.
        Pass
        {
            Name "Panes"
            Cull Off ZWrite On ZTest LEqual ColorMask G
            CGPROGRAM
            #pragma vertex CastVert
            #pragma fragment CastFrag
            ENDCG
        }
        Pass
        {
            Name "Cabin"
            Cull Back ZTest Equal ZWrite Off ColorMask RGB
            Blend DstColor SrcAlpha
            CGPROGRAM
            #pragma vertex ReceiveVert
            #pragma fragment ReceiveFrag

            struct Receiver
            {
                float4 pos : SV_POSITION;
                float3 p : TEXCOORD0;
                float3 normal : TEXCOORD1;
            };
            Receiver ReceiveVert(appdata_base v)
            {
                Receiver o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.p = mul(unity_ObjectToWorld, v.vertex).xyz - _RCS_Centre.xyz;
                o.normal = UnityObjectToWorldNormal(v.normal);
                return o;
            }

            // Depth increases away from the sun. Only the interval after
            // the first real pane and before the first solid can be lit.
            float ThroughPane(float2 depths, float z, float bias)
            {
                return step(depths.y + 0.00004, z) * step(z, depths.x + bias);
            }

            float SunPatch(float3 p, float3 n, float facing)
            {
                float2 texel = float2(_RCS_Right.w, _RCS_Up.w);
                float2 pixel = p.xy / texel - 0.5;
                float2 f = frac(pixel);
                float2 slope = float2(dot(n, _RCS_Right.xyz)*16, dot(n, _RCS_Up.xyz)*8)
                    * (16 * texel.x * _RCS_Centre.w / max(facing, 0.15));
                float sum = 0;
                UNITY_UNROLL for (int i=0; i<4; ++i)
                {
                    float2 delta = float2(i%2, i/2) - f;
                    float2 w = 1 - abs(delta);
                    float2 depths = tex2Dlod(_RCS_Map, float4(p.xy + delta*texel, 0, 0)).rg;
                    sum += w.x*w.y*ThroughPane(depths, p.z + dot(slope,delta), 0.004*_RCS_Centre.w);
                }
                return sum;
            }

            float4 ReceiveFrag(Receiver i) : SV_Target
            {
                float3 p = Chart(i.p);
                float3 radial = i.p - _RCS_Axis.xyz*dot(i.p,_RCS_Axis.xyz);
                float fade = saturate((0.495-max(abs(p.x-0.5),abs(p.y-0.5)))*12)
                           * saturate((4.45-dot(radial,radial))*3);
                UNITY_BRANCH if (fade <= 0) return float4(0,0,0,1);
                float3 n = i.normal * rsqrt(max(dot(i.normal,i.normal),1e-8));
                float facing = saturate(dot(n,_RCS_Sun.xyz));
                float lit = 0;
                UNITY_BRANCH if (facing > 0.035) lit = SunPatch(p,n,facing);

                float air = 0;
                UNITY_BRANCH if (_RCS_Tint.w > 0)
                {
                    // The actual visible surface terminates the sightline.
                    float3 eye = _WorldSpaceCameraPos - _RCS_Centre.xyz;
                    float3 ray = i.p - eye;
                    float distanceToSurface = max(0.001,length(ray));
                    float travel = min(distanceToSurface,4.0);
                    float3 start = Chart(eye);
                    float3 stride = (p-start)*(travel/(8*distanceToSurface));
                    UNITY_UNROLL for (int j=0; j<8; ++j)
                    {
                        float3 q = start + (j+0.5)*stride;
                        float2 depths = tex2Dlod(_RCS_Map,float4(q.xy,0,0)).rg;
                        air += ThroughPane(depths,q.z,0);
                    }
                    float forward = saturate(dot(ray,_RCS_Sun.xyz)/distanceToSurface);
                    air *= travel * (0.012 + 0.024*forward*forward) * _RCS_Tint.w / 8;
                }
                float gain = fade * _RCS_Sun.w * _RCS_Axis.w;
                return float4(_RCS_Tint.rgb * gain * (0.44*lit*facing + air),
                    1 - 0.14*gain*facing*(1-lit));
            }
            ENDCG
        }
    }
    Fallback Off
}
