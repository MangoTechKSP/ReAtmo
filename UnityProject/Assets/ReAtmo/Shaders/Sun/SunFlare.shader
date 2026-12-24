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
        float4 _RL_Image[8], _RL_Tint[8];
        float4 _RL_Disc, _RL_Limbs[8];
        float4 _RL_DiscMap, _RL_DiscInverse, _RL_Perspective;
        float _RL_Shaped;
        float4 _RL_Curves[8], _RL_Fronts[8];

        // The sensor and far tile are indexed by the same stellar tangent
        // coordinates as the eclipse masks. Depth is sampled in camera UV.
        float2 DiscScreenUV(float2 disc)
        {
            float2 offset = disc;
            if (_RL_Perspective.w > 0)
                offset = float2(dot(_RL_DiscMap.xy,disc),dot(_RL_DiscMap.zw,disc)) /
                    max(1e-5, 1 + dot(_RL_Perspective.xy,disc));
            return 0.5 + 0.5 * _RL_Source.xy + offset * _RL_Source.z / float2(_RL_Source.w,1);
        }

        float2 DiscCoordinates(float2 offset)
        {
            if (_RL_Perspective.w <= 0) return offset;
            float2 q = float2(dot(_RL_DiscInverse.xy,offset),dot(_RL_DiscInverse.zw,offset));
            float z = 1 - dot(_RL_Perspective.xy,q);
            return z > 1e-5 ? q / z : float2(2,2);
        }

        float DiscClearance(float2 p)
        {
            float nearest = 2;
            UNITY_LOOP for (int n = 0; n < (int)_RL_Disc.x; n++)
            {
                float4 limb = _RL_Limbs[n];
                float gap = dot(p, limb.xy) + limb.z + dot(p,p) * limb.w;
                UNITY_BRANCH if (_RL_Shaped > 0)
                {
                    if (dot(float3(p,1), _RL_Fronts[n].xyz) < 0) continue;
                    gap += p.y * dot(p, _RL_Curves[n].xy);
                }
                nearest = min(nearest, gap);
            }
            return nearest;
        }

        float LocalDepth(float2 uv)
        {
            float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv,0,0));
            float cutoff = _RL_Ray.w > 0 ? max(0, _RL_Ray.w - max(0.04, _RL_Ray.w * 0.004)) : 1e19;
            return step(cutoff, SceneEyeDepth(raw));
        }
        sampler2D _RL_FarMask;
        float4 _RL_FarTile;

        float CaptureFar(FullscreenVaryings i) : SV_Target
        {
            float2 uv = DiscScreenUV((i.uv - 0.5) * 2.4);
            if (any(uv < 0) || any(uv > 1)) return 1;
            return LocalDepth(uv);
        }

        float OpenDepth(float2 uv, float2 disc)
        {
            float open = LocalDepth(uv);
            UNITY_BRANCH if (_RL_FarTile.x > 0)
            {
                float2 coord = disc / 2.4 + 0.5;
                coord.x = coord.x * _RL_FarTile.x + _RL_FarTile.y;
                open *= tex2Dlod(_RL_FarMask, float4(coord,0,0)).r;
            }
            return open;
        }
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
                // Opposite samples at equal-area radii. Every even budget
                // bisects a straight edge through the centre symmetrically.
                int pair = (k - (taps & 1)) / 2;
                bool centre = (taps & 1) != 0 && k == 0;
                float ring = centre ? 0 : sqrt((pair * 2.0 + 1.0 + (taps & 1)) / taps);
                float phase = pair * 2.3999632 + ((k & 1) != 0 ? 3.14159265 : 0);
                float2 disc = float2(cos(phase), sin(phase)) * ring;
                float2 uv = DiscScreenUV(disc);
                if (any(uv < 0) || any(uv > 1)) continue;
                // The CPU already integrates celestial masks. Condition depth
                // probes on the exposed part to avoid counting the limb twice.
                if (_RL_Disc.x > 0 && DiscClearance(disc) <= 0) continue;
                // Classify the depth taps before averaging. A bilinear fringe
                // between complementary near and far blockers is not open sky.
                visible += smoothstep(0.502, 0.92, OpenDepth(uv, disc));
                count++;
            }
            float clouds = _RL_Transmission.z > 0.5 ? tex2D(_RL_CloudMask, float2(0.5,0.5)).r : 1;
            float visibleFraction = count > 0 ? visible / count : (taps > 0 && _RL_Ray.w > 0 ? 0 : 1);
            float resolved = visibleFraction * (_RL_Disc.x > 0 ? _RL_Transmission.w : 1);
            return float4(_RL_Emission.rgb * PathTransmission() * visibleFraction * clouds * _RL_Transmission.w, resolved);
        }

        struct LensVertex
        {
            float4 position : SV_POSITION;
            float2 lensOffset : TEXCOORD0;
            nointerpolation float4 lighting : TEXCOORD1;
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
            float2 extent = 0;
            float3 gain = 1;
            float2 axis = float2(1, 0);
            uint arms = (uint)_RL_Diffraction.x;
            if (_RL_SensorBloom.w > 0.5)
            {
                // A lens streak stays horizontal in sensor space. Keep the
                // real source radius for depth, air and cloud visibility.
                float halfHeight = clamp(0.80 * _RL_Source.z, 0.004, 0.023);
                extent = float2(max(0.18 * _RL_Lens.x, 8.0 * halfHeight), halfHeight);
                element = 5;
            }
            else if (element == 0)
            {
                extent = max(4 * _RL_Source.z, 0.14 * _RL_Lens.x);
            }
            else if (element == 1)
            {
                extent = max(0.01, _RL_Internal.w * 0.72) * 1.18;
                gain = _RL_Internal.z;
            }
            else if (element == 2)
            {
                extent = float2(_RL_SensorBloom.y, max(0.0007, _RL_Source.z * 0.35) * 8);
                gain = _RL_SensorBloom.x;
            }
            else if (element < 3 + arms)
            {
                // One thin, oriented rectangle per ray. At the source the
                // angular sectors meet without adding their cores together.
                float angle = _RL_Diffraction.w + (element - 3) * (6.2831853 / max(1.0, _RL_Diffraction.x));
                sincos(angle, axis.y, axis.x);
                extent = float2(_RL_Diffraction.z, max(0.00018, 0.085 * _RL_Source.z) * 9);
                corner.x = corner.x * 0.5 + 0.5;
                gain = _RL_Diffraction.y;
                element = 3;
            }
            else
            {
                uint index = min(element - 3 - arms, 7u);
                float3 path = _RL_Image[index].xyz;
                center *= path.x;
                float disc = path.x * _RL_Source.z;
                float radius2 = path.y * path.y + disc * disc;
                extent = _RL_Internal.x * sqrt(radius2);
                gain = _RL_Internal.y * path.z * _RL_Tint[index].xyz * (path.y * path.y / radius2);
                element = 4;
            }
            extent = max(extent, 0.001);
            // A wide-angle photosphere may extend past the normal glow quad.
            // Preserve the optical falloff radius independently of raster bounds.
            float2 offset = corner * (element == 0 ? max(extent, _RL_Perspective.z) : extent);
            float2 p = center + 2 * (axis * offset.x + float2(-axis.y,axis.x) * offset.y) / float2(_RL_Source.w, 1);
            float4 sensor = tex2Dlod(_RL_Sensor, float4(0.5,0.5,0,0));
            float3 light = sensor.rgb * gain;
            if (max(light.r,max(light.g,light.b)) < 0.00002) p = 3;
            p.y *= _ProjectionParams.x * _RA_Flip.x;
            o.position = float4(p, 0, 1);
            o.lensOffset = offset;
            o.lighting = float4(light, sensor.a);
            o.optics = float4(extent, _RL_Source.z, _RL_SensorBloom.z);
            o.element = element;
            return o;
        }

        float4 LensFrag(LensVertex i) : SV_Target
        {
            float r = length(i.lensOffset);
            float3 response = 0;
            if (i.element == 5)
            {
                // Both the bright centre and the soft wings are elongated.
                // The sensor has already integrated occlusion at the nozzle.
                float2 p = abs(i.lensOffset) / i.optics.xy;
                float hot = exp2(-16 * p.x * p.x - 12 * p.y * p.y);
                float wings = exp2(-3.8 * p.x - 5 * p.y * p.y);
                float streak = exp2(-2.8 * p.x - 32 * p.y * p.y);
                response = (1.35 * hot + 0.46 * _RL_Lens.y * wings + _RL_SensorBloom.x * streak)
                    * (1 - smoothstep(0.72, 1, max(p.x, p.y)));
            }
            else if (i.element == 0)
            {
                float2 discUV = DiscCoordinates(i.lensOffset / i.optics.z);
                float core = 1 - smoothstep(0.84, 1.12, length(discUV));
                // Occlusion clips the source image, while the integrated
                // sensor response still drives every reflection and halo.
                UNITY_BRANCH if (_RL_Disc.y > 0 && core > 0)
                {
                    float clear = 1;
                    if (_RL_Disc.x > 0)
                        clear = smoothstep(-_RL_Disc.z, _RL_Disc.z, DiscClearance(discUV));
                    if (_RL_Transmission.x > 0)
                    {
                        float2 uv = 0.5 + _RL_Source.xy * 0.5 + i.lensOffset / float2(_RL_Source.w, 1);
                        clear *= OpenDepth(uv, discUV);
                    }
                    core *= clear / max(i.lighting.a, 0.0001);
                    // Normalized linear limb darkening, u=0.6. Local bulbs
                    // and exhaust do not have a stellar photosphere.
                    if (_RL_Disc.w > 0)
                        core *= 0.5 + 0.75 * sqrt(saturate(1 - dot(discUV,discUV)));
                }
                float width = max(i.optics.z, 0.006 * _RL_Lens.x);
                float q = r / (width * 2.2);
                float wing = pow(1 + q * q, -1.62) * _RL_Lens.y;
                float ring = r / max(0.0005, width);
                float diffract = abs(sin(ring * 3.8317)) / (1 + ring * ring);
                response = core * 1.7 + (wing * 0.52 + diffract * _RL_Lens.z * 0.065) *
                    (1 - smoothstep(0.73, 1, r / i.optics.x));
            }
            else if (i.element == 1)
            {
                float radius = max(_RL_Internal.w * 0.72, 0.01);
                response = 0.010 * exp(-abs(r / radius - float3(1.012,1.0,0.987)) * 62);
            }
            else if (i.element == 2)
            {
                float strip = exp(-abs(i.lensOffset.y) / max(0.0007, i.optics.z * 0.35));
                response = 0.055 * strip * (1 - smoothstep(0, i.optics.x, abs(i.lensOffset.x)));
            }
            else if (i.element == 3)
            {
                float along = i.lensOffset.x, across = abs(i.lensOffset.y);
                if (along < r * cos(3.14159265 / max(1.0, _RL_Diffraction.x))) return 0;
                float decay = 1 - smoothstep(0, i.optics.x, r);
                response = exp(-across / max(0.00018, 0.085 * i.optics.z)) * decay * decay *
                    0.18 / (1 + r / max(2 * i.optics.z, 0.008));
            }
            else
            {
                float blades = max(3, _RL_Lens.w);
                float period = 6.2831853 / blades;
                float localAngle = (frac((atan2(i.lensOffset.y,i.lensOffset.x) - _RL_Diffraction.w) / period + 0.5) - 0.5) * period;
                float iris = _RL_Lens.w >= 3 ? cos(localAngle) / cos(3.14159265 / blades) : 1;
                float p = r * iris / max(0.001,i.optics.x);
                float disk = (1 - smoothstep(0.76, 1.0, p)) * (0.36 + 0.64 * p * p);
                response = disk;
            }
            float3 color = response * i.lighting.rgb * i.optics.w;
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

        Pass
        {
            Name "FarDepth"
            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment CaptureFar
            ENDCG
        }
    }
    Fallback Off
}
