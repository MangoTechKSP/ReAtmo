// Precomputes the two atmosphere lookup tables for one body.
// Pass 0: transmittance to the top of the atmosphere, indexed by (radius, zenith cosine).
// Pass 1: multiple scattering, indexed by (sun zenith cosine, altitude). Needs the table from pass 0.
Shader "ReAtmo/Atmosphere/Lut"
{
    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            Name "Transmittance"

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex FullscreenVert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "../Include/Fullscreen.hlsl"
            #include "../Include/AtmosphereCommon.hlsl"

            #define STEPS 48

            float4 Frag(FullscreenVaryings i) : SV_Target
            {
                float r, mu;
                TransmittanceParams(i.uv, r, mu);

                float rt = _RA_Radii.y;
                float disc = r * r * (mu * mu - 1.0) + rt * rt;
                float dist = max(-r * mu + sqrt(max(disc, 0.0)), 0.0);
                float dt = dist / STEPS;

                float3 od = 0.0;
                UNITY_LOOP for (int s = 0; s < STEPS; s++)
                {
                    float t = (s + 0.5) * dt;
                    float pr = sqrt(max(r * r + t * t + 2.0 * r * mu * t, 0.0));
                    od += SampleMedium(pr - _RA_Radii.x).ext * dt;
                }
                return float4(exp(-od), 1.0);
            }
            ENDCG
        }

        Pass
        {
            Name "MultiScatter"

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex FullscreenVert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "../Include/Fullscreen.hlsl"
            #include "../Include/AtmosphereCommon.hlsl"

            #define DIRS 8
            #define STEPS 20

            float4 Frag(FullscreenVaryings i) : SV_Target
            {
                float rg = _RA_Radii.x, rt = _RA_Radii.y;
                float muSun = TexelToUnit(i.uv.x, _RA_LutSize.z) * 2.0 - 1.0;
                float alt = TexelToUnit(i.uv.y, _RA_LutSize.w) * _RA_Radii.z;
                float r = clamp(rg + alt, rg + 0.001 * _RA_Radii.z, rt - 0.001 * _RA_Radii.z);

                float3 pos = float3(0.0, r, 0.0);
                float3 sunDir = float3(sqrt(saturate(1.0 - muSun * muSun)), muSun, 0.0);

                float3 lumSum = 0.0;
                float3 fmsSum = 0.0;

                UNITY_LOOP for (int a = 0; a < DIRS; a++)
                {
                    UNITY_LOOP for (int b = 0; b < DIRS; b++)
                    {
                        float u = (a + 0.5) / DIRS;
                        float v = (b + 0.5) / DIRS;
                        float phi = 2.0 * RA_PI * u;
                        float cosT = 1.0 - 2.0 * v;
                        float sinT = sqrt(saturate(1.0 - cosT * cosT));
                        float3 dir = float3(sinT * cos(phi), cosT, sinT * sin(phi));

                        float t0, t1;
                        RaySphere(pos, dir, rt, t0, t1);
                        float tMax = max(t1, 0.0);
                        float g0, g1;
                        bool ground = RaySphere(pos, dir, rg, g0, g1) && g0 > 0.0;
                        if (ground) tMax = g0;

                        float dt = tMax / STEPS;
                        float3 trans = 1.0;
                        float3 lum = 0.0;
                        float3 fms = 0.0;

                        UNITY_LOOP for (int s = 0; s < STEPS; s++)
                        {
                            float t = (s + 0.5) * dt;
                            float3 p = pos + dir * t;
                            float pr = length(p);
                            MediumSample m = SampleMedium(pr - rg);
                            float3 scat = m.scatR + m.scatM;
                            float3 ext = max(m.ext, 1e-9);
                            float3 stepT = exp(-ext * dt);

                            // Sunlight scattered once with an isotropic phase function.
                            float3 src = SunTransmittance(pr, dot(p, sunDir) / pr) * scat * (1.0 / (4.0 * RA_PI));
                            lum += trans * (src - src * stepT) / ext;
                            // Same integral for a unit of light arriving from every direction.
                            fms += trans * (scat - scat * stepT) / ext;
                            trans *= stepT;
                        }

                        if (ground)
                        {
                            float3 n = normalize(pos + dir * tMax);
                            float muG = dot(n, sunDir);
                            lum += trans * TransmittanceToTop(rg, muG) * saturate(muG) * _RA_Ground.rgb / RA_PI;
                        }

                        lumSum += lum;
                        fmsSum += fms;
                    }
                }

                float inv = 1.0 / (DIRS * DIRS);
                float3 second = lumSum * inv;
                float3 fmsAvg = fmsSum * inv;
                // Sum of the geometric series over all further scattering orders.
                float3 psi = second / max(1.0 - fmsAvg, 1e-3);
                return float4(psi, 1.0);
            }
            ENDCG
        }
    }
    Fallback Off
}
