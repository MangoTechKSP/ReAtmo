Shader "ReAtmo/Environment/Cryogenic"
{
    SubShader
    {
        CGINCLUDE
        #pragma target 3.5
        #include "UnityCG.cginc"

        float4 _RY_Anchor, _RY_Up, _RY_Axis, _RY_Wind, _RY_Field;
        float3 _RY_Sun;

        float Hash(float3 p)
        {
            p = frac(p * float3(0.1031,0.11369,0.13787));
            p += dot(p,p.yzx + 19.19);
            return frac((p.x + p.y) * p.z);
        }

        float Crystals(float3 p)
        {
            float3 corner = floor(p);
            float3 uv = frac(p);
            uv *= uv * (3 - 2*uv);
            float4 bottom = float4(Hash(corner),Hash(corner+float3(1,0,0)),
                Hash(corner+float3(0,0,1)),Hash(corner+float3(1,0,1)));
            corner.y += 1;
            float4 top = float4(Hash(corner),Hash(corner+float3(1,0,0)),
                Hash(corner+float3(0,0,1)),Hash(corner+float3(1,0,1)));
            float4 layers = lerp(bottom,top,uv.y);
            return lerp(lerp(layers.x,layers.y,uv.x),lerp(layers.z,layers.w,uv.x),uv.z);
        }

        struct FrostVaryings
        {
            float4 position : SV_POSITION;
            float3 local : TEXCOORD0;
            float3 normal : TEXCOORD1;
        };

        FrostVaryings FrostVert(appdata_base a)
        {
            FrostVaryings o;
            o.position = UnityObjectToClipPos(a.vertex);
            o.local = mul(unity_ObjectToWorld,a.vertex).xyz - _RY_Anchor.xyz;
            o.normal = UnityObjectToWorldNormal(a.normal);
            return o;
        }

        float4 FrostPixel(FrostVaryings i) : SV_Target
        {
            float u = dot(i.local,_RY_Up.xyz) / max(_RY_Up.w,0.1);
            clip(min(u + 0.026,_RY_Field.x - u + 0.036));
            float coarse = Crystals(i.local * float3(3.2,2.1,3.2));
            float vein = Crystals(i.local * float3(5.2,0.93,6.0));
            float edge = _RY_Field.x - u + (coarse - 0.5) * 0.026;
            float front = smoothstep(-0.015,0.031,edge);
            float cutoff = min(1.0,smoothstep(-0.025,0.012,u));
            float fine = lerp(Hash(floor(i.local * 34)),0.5,saturate(length(fwidth(i.local))*12));
            float flake = smoothstep(0.12,0.81,0.54*coarse+0.17*fine+0.29*vein);
            float brightness = 0.10 + 0.82 * saturate(dot(normalize(i.normal),_RY_Sun));
            float3 tint = lerp(float3(0.60,0.72,0.81),float3(0.91,0.95,0.97),flake) * brightness;
            float alpha = _RY_Field.y * front * cutoff * (0.52 + 0.48*flake);
            return float4(tint * alpha,alpha);
        }

        struct IceVaryings
        {
            float4 position : SV_POSITION;
            float2 uv : TEXCOORD0;
            nointerpolation float opacity : TEXCOORD1;
            nointerpolation float brightness : TEXCOORD2;
        };

        IceVaryings IceVert(uint vertex : SV_VertexID)
        {
            IceVaryings o;
            float id = floor(vertex / 6);
            uint v = vertex % 6;
            float2 corner = float2((v == 1 || v == 2 || v == 4) ? 1 : -1,
                                   (v == 2 || v == 4 || v == 5) ? 1 : -1);
            float a = Hash(float3(id,5.8,13.1));
            float b = Hash(float3(id,9.1,17.4));
            float c = Hash(float3(id,31.3,2.9));
            float t = _RY_Axis.w - a * 1.45;
            float angle = b * 6.2831853;
            float3 right = normalize(_RY_Axis.xyz);
            float3 forward = cross(right,_RY_Up.xyz);
            float3 normal = sin(angle)*right + cos(angle)*forward;
            float3 at = _RY_Anchor.xyz + normal * (_RY_Anchor.w * (0.88 + 0.19*a) + (0.3+2.6*a)*t)
                + _RY_Up.xyz * (_RY_Up.w*c - _RY_Field.z*t*t + 0.17*t) + _RY_Wind.xyz * (0.19*t*t);
            float2x2 rotation = float2x2(cos(angle+t),-sin(angle+t),sin(angle+t),cos(angle+t));
            float2 quad = mul(rotation,corner) * float2(0.045+0.135*b,0.03+0.073*a);
            float3 cameraRight = UNITY_MATRIX_V._m00_m01_m02;
            float3 cameraUp = UNITY_MATRIX_V._m10_m11_m12;
            o.position = UnityWorldToClipPos(at + quad.x * cameraRight + quad.y * cameraUp);
            if (t < 0) o.position = float4(3,3,0,1);
            o.uv = corner;
            o.opacity = _RY_Wind.w * (1 - smoothstep(2.0,5.5,t));
            o.brightness = 0.28 + 0.61 * saturate(dot(normal,_RY_Sun)) + 0.11 * abs(cos(angle+t*5.0));
            return o;
        }

        float4 IcePixel(IceVaryings i) : SV_Target
        {
            float edge = abs(i.uv.x) * 0.8 + abs(i.uv.y) + 0.18 * i.uv.x;
            float alpha = (1 - smoothstep(0.44,1.0,edge)) * i.opacity;
            return float4(float3(0.76,0.88,0.97) * (i.brightness * alpha),alpha);
        }
        ENDCG

        Pass
        {
            Cull Back ZWrite Off ZTest LEqual
            Offset -1, -1
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma vertex FrostVert
            #pragma fragment FrostPixel
            ENDCG
        }

        Pass
        {
            Cull Off ZWrite Off ZTest LEqual
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma vertex IceVert
            #pragma fragment IcePixel
            ENDCG
        }
    }
    Fallback Off
}
