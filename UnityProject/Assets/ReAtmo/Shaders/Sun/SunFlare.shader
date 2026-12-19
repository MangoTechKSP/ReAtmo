// The glare a bright star produces in an eye or a lens: glow, diffraction spikes, fine rays, a halo ring,
// lens ghosts and a horizontal streak. Everything is generated per pixel from the star's position on
// screen; no textures and no extra passes over the image.
//
// How much of the star can be seen, and what colour its light has after crossing the air, is worked out
// once per frame in the vertex shader (three vertices), not per pixel:
//   - the camera depth texture is tested at a handful of points across the star's disc,
//   - the script supplies what it knows analytically (planets and moons in front of the star),
//   - clouds in front of the star come from a tiny texture the cloud passes render,
//   - the transmittance table of the planet the camera is at gives the sunset reddening.
Shader "ReAtmo/Sun/Flare"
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
        #include "../Include/AtmosphereCommon.hlsl"
        #include "../Include/PlanetRay.hlsl"

        // Positions on screen are measured in screen heights from the centre, y up.
        float4 _RS_Dir;     // xyz direction from the camera to the star, w its angular radius
        float4 _RS_Screen;  // xy star position, z radius of its disc, w aspect ratio
        float4 _RS_DiscProjection; // xy radial direction, z perspective stretch
        float4 _RS_Ndc;     // xy star position in clip space (camera up), z radius of the depth test (clip-space y), w number of depth taps (0 = no depth test)
        float4 _RS_Color;   // rgb light colour times brightness, a fraction of the star the script knows to be visible
        float4 _RS_Glow;    // x glow strength, y overall size, z fine ray strength, w HDR gain
        float4 _RS_Spikes;  // x count, y strength, z length, w rotation in radians
        float4 _RS_Ghosts;  // x count, y strength, z size, w aperture blades (0 = round)
        float4 _RS_Extra;   // x halo strength, y halo radius, z streak strength, w streak length
        float4 _RS_Atmo;    // x 1 = the light crosses the air of the planet described by the _RA_ values, y 1 = clouds may be in front
        sampler2D _RS_CloudVis;

        struct FlareVaryings
        {
            float4 positionCS : SV_POSITION;
            float2 screen : TEXCOORD0;
            nointerpolation float4 light : TEXCOORD1;   // rgb light arriving at the camera, a visible fraction of the star
        };

        // _RS_Ndc is already in camera-up coordinates, like ScreenNdc after
        // the fullscreen raster flip. Depth taps use that same convention.
        float PointOpen(float2 cameraNdc)
        {
            float2 uv = cameraNdc * 0.5 + 0.5;
            float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv, 0.0, 0.0));
            return SceneEyeDepth(raw) >= 1e19;
        }

        float DepthVisibility()
        {
            int taps = (int)_RS_Ndc.w;
            float open = 0.0;
            float known = 0.0;
            UNITY_LOOP for (int k = 0; k < taps; k++)
            {
                // Golden-angle spiral: even coverage of the disc for any number of taps.
                float rad = sqrt((k + 0.5) / taps);
                float ang = k * 2.39996323;
                float2 offset = float2(cos(ang), sin(ang)) * rad * _RS_Ndc.z;
                float2 axis = _RS_DiscProjection.xy;
                offset += axis * dot(offset, axis) * (_RS_DiscProjection.z - 1.0);
                float2 p = _RS_Ndc.xy + offset / float2(_RS_Screen.w, 1.0);
                if (abs(p.x) < 1.0 && abs(p.y) < 1.0)
                {
                    open += PointOpen(p);
                    known += 1.0;
                }
            }
            // Points outside the screen cannot be tested; the script fades the flare out there instead.
            return known > 0.0 ? open / known : 1.0;
        }

        float3 AirTint()
        {
            float3 o = _RA_CamPos.xyz;
            float3 d = normalize(mul((float3x3)_RA_AtmosphereFrame, _RS_Dir.xyz));
            float r = max(length(o), _RA_Radii.x + 0.0005);
            float mu = dot(o, d) / max(length(o), 1e-6);
            if (r > _RA_Radii.y)
            {
                // Outside the air: the light may still graze the planet on its way to the camera.
                float t0, t1;
                if (!RaySphere(o, d, _RA_Radii.y, t0, t1) || t1 <= 0.0) return 1.0;
                float3 e = o + d * max(t0, 0.0);
                r = _RA_Radii.y;
                mu = dot(e, d) / r;
            }
            return TransmittanceToTop(r, mu);
        }

        FlareVaryings Vert(uint vertexID : SV_VertexID)
        {
            FullscreenVaryings f = FullscreenVert(vertexID);
            FlareVaryings o;
            o.positionCS = f.positionCS;
            o.screen = ScreenNdc(f) * float2(_RS_Screen.w, 1.0) * 0.5;

            float visible = _RS_Color.a;
            if (visible > 0.0 && _RS_Ndc.w > 0.5) visible *= DepthVisibility();
            if (visible > 0.0 && _RS_Atmo.y > 0.5) visible *= tex2Dlod(_RS_CloudVis, float4(0.5, 0.5, 0.0, 0.0)).r;

            float3 light = _RS_Color.rgb;
            if (_RS_Atmo.x > 0.5) light *= AirTint();
            o.light = float4(light, visible);

            // Nothing to see: collapse the triangle so no pixel is shaded at all.
            if (visible <= 0.002 || max(light.r, max(light.g, light.b)) <= 1e-4) o.positionCS = float4(-2.0, -2.0, 0.0, 1.0);
            return o;
        }

        float Hash11(float n)
        {
            return frac(sin(n * 127.1 + 31.7) * 43758.5453);
        }

        // Smooth random value around the circle, with "cells" lobes per turn.
        float AngularNoise(float turn, float cells)
        {
            float t = turn * cells;
            float c = floor(t);
            float f = t - c;
            f = f * f * (3.0 - 2.0 * f);
            float a = Hash11(fmod(c + cells, cells));
            float b = Hash11(fmod(c + 1.0 + cells, cells));
            return lerp(a, b, f);
        }

        static const int MaxGhosts = 8;
        // Where each ghost sits on the line from the star through the screen centre (1 = at the star,
        // 0 = centre, negative = opposite side), then its radius, brightness and how hollow it is.
        static const float4 GhostShape[MaxGhosts] =
        {
            float4(-0.42, 0.030, 0.55, 0.0),
            float4(0.48, 0.016, 0.50, 0.0),
            float4(-0.95, 0.075, 0.26, 0.7),
            float4(0.18, 0.045, 0.30, 0.3),
            float4(-0.68, 0.014, 0.60, 0.0),
            float4(-1.35, 0.120, 0.16, 0.9),
            float4(-0.20, 0.060, 0.20, 0.5),
            float4(-1.75, 0.050, 0.22, 0.2)
        };
        static const float3 GhostTint[MaxGhosts] =
        {
            float3(0.45, 0.85, 1.00),
            float3(1.00, 0.75, 0.40),
            float3(0.55, 1.00, 0.70),
            float3(0.80, 0.60, 1.00),
            float3(1.00, 0.90, 0.60),
            float3(0.40, 0.60, 1.00),
            float3(1.00, 0.55, 0.45),
            float3(0.60, 1.00, 0.95)
        };

        // Linear light the flare adds at a point on screen, for a fully visible star of unit brightness.
        float3 FlareLight(float2 q)
        {
            float2 s = _RS_Screen.xy;
            float2 d = q - s;
            float r = length(d);
            float size = max(_RS_Glow.y, 1e-3);
            float3 sum = 0.0;

            // Glow: a hot centre the size of the disc, a tight bloom and a wide, faint veil.
            float centre = _RS_Screen.z * 1.3 + 0.0035;
            float x = r / centre;
            float glow = 7.0 / (1.0 + x * x * x);
            glow += 1.3 * exp(-r / (0.040 * size));
            float w = r / (0.20 * size);
            glow += 0.03 / pow(1.0 + w * w, 1.5);
            sum += glow * _RS_Glow.x;

            float turn = atan2(d.y, d.x) / (2.0 * RA_PI);

            // Fine rays: uneven streaks radiating from the star.
            if (_RS_Glow.z > 0.0)
            {
                float n = AngularNoise(turn + 0.5, 48.0) * 0.6 + AngularNoise(turn + 0.5, 131.0) * 0.4;
                sum += n * n * n * _RS_Glow.z * 1.6 * exp(-r / (0.085 * size));
            }

            // Diffraction spikes: thin lines of constant width, fading with distance.
            if (_RS_Spikes.x > 0.5 && _RS_Spikes.y > 0.0)
            {
                float seg = 1.0 / _RS_Spikes.x;
                float a = abs(frac((turn + _RS_Spikes.w / (2.0 * RA_PI)) / seg + 0.5) - 0.5) * seg * 2.0 * RA_PI;
                float perp = r * sin(min(a, 0.5 * RA_PI));
                float along = r * cos(min(a, 0.5 * RA_PI));
                float len = max(_RS_Spikes.z * size, 1e-3);
                float width = 0.0012 + along * 0.010;
                sum += _RS_Spikes.y * 1.4 * exp(-perp / width) * exp(-2.6 * along / len);
            }

            // Halo: a thin rainbow ring, brightest on the side facing the screen centre.
            if (_RS_Extra.x > 0.0)
            {
                float3 radius = _RS_Extra.y * size * float3(1.035, 1.0, 0.965);
                float3 t = (r - radius) / (0.011 * size);
                float sl = length(s);
                float facing = sl > 1e-4 && r > 1e-4 ? 0.5 - 0.5 * dot(d, s) / (r * sl) : 0.5;
                sum += exp(-t * t) * _RS_Extra.x * 0.07 * (0.25 + 0.75 * facing);
            }

            // Streak: the horizontal smear of an anamorphic lens.
            if (_RS_Extra.z > 0.0)
            {
                float len = max(_RS_Extra.w * size, 1e-3);
                float sx = d.x / len;
                sum += float3(0.55, 0.75, 1.0) * _RS_Extra.z * 0.9 * exp(-abs(d.y) / 0.0035) / (1.0 + sx * sx * 6.0);
            }

            // Ghosts: images of the aperture strung along the line through the screen centre.
            int count = min((int)_RS_Ghosts.x, MaxGhosts);
            if (count > 0 && _RS_Ghosts.y > 0.0)
            {
                float blades = _RS_Ghosts.w;
                float seg = 2.0 * RA_PI / max(blades, 3.0);
                UNITY_LOOP for (int k = 0; k < count; k++)
                {
                    float4 g = GhostShape[k];
                    float radius = g.y * _RS_Ghosts.z;
                    float2 p = q - s * g.x;
                    float dist = length(p);
                    if (dist > radius * 1.25) continue;

                    if (blades > 2.5)
                    {
                        float a = atan2(p.y, p.x) + 0.4;
                        dist *= cos(floor(0.5 + a / seg) * seg - a) / cos(seg * 0.5);
                    }
                    // Each colour focuses at a slightly different size, which gives the fringed edge.
                    float3 e = dist / radius * float3(0.95, 1.0, 1.05);
                    float3 fill = 1.0 - smoothstep(0.82, 1.0, e);
                    fill *= lerp(1.0, e * e, g.w);
                    sum += fill * GhostTint[k] * g.z * _RS_Ghosts.y * 0.105;
                }
            }

            return sum;
        }

        float3 FlareRadiance(FlareVaryings i)
        {
            // Lens elements can overlap foreground surfaces when the source
            // is visible; depth is tested on the star's disc in Vert.
            return FlareLight(i.screen) * i.light.rgb * i.light.a;
        }
        ENDCG

        Pass
        {
            Name "Screen"
            // For a display-range target: result = 1 - (1 - scene) * (1 - flare). Bright areas saturate
            // gently instead of clipping, and the scene is never darkened.
            Blend One OneMinusSrcColor, Zero One

            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            float4 Frag(FlareVaryings i) : SV_Target
            {
                float3 c = LinearToTarget(1.0 - exp(-FlareRadiance(i)));
                // Half a step of noise hides banding in the wide, faint parts on an 8-bit target.
                c += (InterleavedGradientNoise(i.positionCS.xy) - 0.5) / 255.0;
                return float4(max(c, 0.0), 1.0);
            }
            ENDCG
        }

        Pass
        {
            Name "Additive"
            // For an HDR target: plain addition; tone mapping and bloom happen later in the frame.
            Blend One One, Zero One

            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            float4 Frag(FlareVaryings i) : SV_Target
            {
                return float4(FlareRadiance(i) * _RS_Glow.w, 1.0);
            }
            ENDCG
        }
    }
    Fallback Off
}
