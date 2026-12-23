Shader "ReAtmo/Optics/Lens"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        CGINCLUDE
        #pragma target 3.5
        #include "UnityCG.cginc"
        #include "../Include/Fullscreen.hlsl"
        #include "../Include/AtmosphereCommon.hlsl"
        #include "../Include/PlanetRay.hlsl"

        float4 _RL_Source, _RL_Ray, _RL_Transmission, _RL_Emission;
        float4 _RL_Lens, _RL_Diffraction, _RL_Internal, _RL_SensorBloom;
        float _RL_DistanceKm;
        sampler2D _RL_Sensor, _RL_CloudMask;

        float3 PathTransmission()
        {
            if (_RL_Transmission.y < 0.5) return 1;
            float3 airRay = mul((float3x3)_RA_AtmosphereFrame, _RL_Ray.xyz);
            float3 direction = normalize(airRay);
            float3 position = _RA_CamPos.xyz;
            float start, finish;
            if (!RaySphere(position, direction, _RA_Radii.y, start, finish) || finish <= 0) return 1;
            start = max(start,0);
            float3 entry = position + direction * start;
            float radius = max(length(entry), _RA_Radii.x + 0.001);
            float cosine = dot(entry,direction)/radius;
            if (_RL_DistanceKm <= 0) return TransmittanceToTop(radius, cosine);

            finish = min(finish, _RL_DistanceKm * length(airRay));
            if (finish <= start) return 1;
            float3 endpoint = position + direction * finish;
            float endRadius = max(length(endpoint),_RA_Radii.x+0.001);
            // Sample along the outward half of a ray that points into the
            // surface. The table is parameterized by paths that clear it.
            float horizon = -sqrt(saturate(1 - pow(_RA_Radii.x/radius,2)));
            if (cosine < horizon)
            {
                float3 fromSource = TransmittanceToTop(endRadius, -dot(endpoint,direction)/endRadius);
                return saturate(fromSource / max(TransmittanceToTop(radius,-cosine),0.001));
            }
            float3 onward = TransmittanceToTop(endRadius,dot(endpoint,direction)/endRadius);
            return saturate(TransmittanceToTop(radius, cosine) / max(onward, 0.001));
        }

        float4 ReadSensor(FullscreenVaryings i) : SV_Target
        {
            float count = 0;
            float visible = 0;
            int taps = min(16, (int)_RL_Transmission.x);
            UNITY_LOOP for (int k = 0; k < taps; k++)
            {
                // Concentric rings distribute the depth probes over the resolved emitter.
                float ring = k == 0 ? 0 : (k < 7 ? 0.47 : 0.91);
                float phase = k < 7 ? k * 1.0471976 : (k - 6.5) * 0.6981317;
                float2 delta = float2(cos(phase), sin(phase)) * (ring * _RL_Source.z);
                float2 uv = 0.5 + _RL_Source.xy * 0.5 + delta / float2(_RL_Source.w, 1);
                if (any(uv < 0) || any(uv > 1)) continue;
                float raw = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv);
                float cutoff = _RL_Ray.w > 0 ? max(0, _RL_Ray.w - max(0.04, _RL_Ray.w * 0.004)) : 1e19;
                visible += step(cutoff, SceneEyeDepth(raw));
                count++;
            }
            float clouds = _RL_Transmission.z > 0.5 ? tex2D(_RL_CloudMask, float2(0.5,0.5)).r : 1;
            float visibleFraction = count > 0 ? visible / count : 1;
            return float4(_RL_Emission.rgb * PathTransmission() * visibleFraction * clouds * _RL_Transmission.w, 1);
        }

        struct LensVertex
        {
            float4 position : SV_POSITION;
            float2 lensOffset : TEXCOORD0;
            nointerpolation float3 lighting : TEXCOORD1;
            nointerpolation float4 optics : TEXCOORD2;
            nointerpolation uint element : TEXCOORD3;
        };

        LensVertex LensVert(uint id : SV_VertexID)
        {
            LensVertex o;
            uint element = id / 6;
            uint v = id % 6;
            float2 corner = float2((v == 1 || v == 2 || v == 4) ? 1 : -1,
                                   (v == 2 || v == 4 || v == 5) ? 1 : -1);
            float2 center = _RL_Source.xy;
            float2 extent;
            float gain = 1;
            if (element == 0)
            {
                extent = max(4 * _RL_Source.z, 0.14 * _RL_Lens.x);
            }
            else if (element == 1)
            {
                extent = max(_RL_Source.z * 2, _RL_Diffraction.z);
                gain = _RL_Diffraction.x > 0 ? _RL_Diffraction.y : 0;
            }
            else if (element == 2)
            {
                extent = float2(max(_RL_SensorBloom.y, _RL_Internal.w), max(_RL_Internal.w, _RL_Source.z * 2));
                gain = max(_RL_SensorBloom.x, _RL_Internal.z);
            }
            else
            {
                // Consecutive pairs of optical surfaces form secondary virtual
                // images. Their conjugate planes cross the optical axis.
                float index = (float)(element - 3);
                float glassA = index * 0.16 + 0.38;
                float glassB = 1.25 + 0.29 * floor(index * 0.5);
                float magnification = 1 - 2 * glassA * glassB;
                center *= magnification;
                extent = _RL_Internal.x * (0.014 + 0.028 * abs(magnification));
                gain = _RL_Internal.y * 0.025 / (1 + 0.48 * index);
            }
            extent = max(extent, 0.001);
            float2 p = center + 2 * corner * extent / float2(_RL_Source.w, 1);
            float3 light = tex2Dlod(_RL_Sensor, float4(0.5,0.5,0,0)).rgb;
            if (gain <= 0 || max(light.r,max(light.g,light.b)) < 0.00002) p = 3;
            p.y *= _ProjectionParams.x * _RA_Flip.x;
            o.position = float4(p, 0, 1);
            o.lensOffset = corner * extent;
            o.lighting = light * gain;
            o.optics = float4(extent, _RL_Source.z, _RL_SensorBloom.z);
            o.element = element;
            return o;
        }

        float4 LensFrag(LensVertex i) : SV_Target
        {
            float r = length(i.lensOffset);
            float3 response = 0;
            if (i.element == 0)
            {
                float core = 1 - smoothstep(i.optics.z * 0.84, i.optics.z * 1.12, r);
                float width = max(i.optics.z, 0.006 * _RL_Lens.x);
                float q = r / (width * 2.2);
                float wing = pow(1 + q * q, -1.62) * _RL_Lens.y;
                float ring = r / max(0.0005, width);
                float diffract = abs(sin(ring * 3.8317)) / (1 + ring * ring);
                response = core * 1.7 + wing * 0.52 + diffract * _RL_Lens.z * 0.065;
                response *= 1 - smoothstep(0.73, 1, r / i.optics.x);
            }
            else if (i.element == 1)
            {
                float angle = atan2(i.lensOffset.y, i.lensOffset.x) - _RL_Diffraction.w;
                float folding = abs(sin(angle * _RL_Diffraction.x * 0.5));
                float perpendicular = r * folding / max(_RL_Diffraction.x * 0.5, 1);
                float decay = 1 - smoothstep(0, max(_RL_Diffraction.z, 0.001), r);
                response = exp(-perpendicular / max(0.00018, 0.085 * i.optics.z)) * decay * decay *
                    0.18 / (1 + r / max(2 * i.optics.z, 0.008));
            }
            else if (i.element == 2)
            {
                float radius = max(_RL_Internal.w * 0.72, 0.01);
                float3 chromatic = exp(-abs(r / radius - float3(1.012,1.0,0.987)) * 62);
                float strip = exp(-abs(i.lensOffset.y) / max(0.0007, i.optics.z * 0.35));
                strip *= 1 - smoothstep(0, max(0.001, _RL_SensorBloom.y), abs(i.lensOffset.x));
                float normalization = max(_RL_SensorBloom.x, _RL_Internal.z);
                response = (0.010 * _RL_Internal.z * chromatic + 0.055 * _RL_SensorBloom.x * strip) / max(0.001, normalization);
            }
            else
            {
                float blades = max(3, _RL_Lens.w);
                float period = 6.2831853 / blades;
                float localAngle = (frac((atan2(i.lensOffset.y,i.lensOffset.x) + 0.13) / period + 0.5) - 0.5) * period;
                float iris = _RL_Lens.w >= 3 ? cos(localAngle) / cos(3.14159265 / blades) : 1;
                float p = r * iris / max(0.001,i.optics.x);
                float disk = (1 - smoothstep(0.76, 1.0, p)) * (0.36 + 0.64 * p * p);
                float coating = frac((float)i.element * 0.618034);
                response = disk * lerp(float3(0.95,0.43,0.24), float3(0.26,0.71,1.0), coating);
            }
            float3 color = response * i.lighting * i.optics.w;
            if (_RL_Emission.w > 0.5) color = sqrt(max(color, 0)) * 0.55;
            return float4(color, 0);
        }
        ENDCG

        Pass
        {
            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment ReadSensor
            ENDCG
        }

        Pass
        {
            Blend One One
            ColorMask RGB
            CGPROGRAM
            #pragma vertex LensVert
            #pragma fragment LensFrag
            ENDCG
        }
    }
    Fallback Off
}
