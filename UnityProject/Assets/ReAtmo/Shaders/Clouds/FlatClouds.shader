// A cloud layer drawn as a thin spherical shell around a planet, without geometry: each pixel intersects
// its view ray with the shell. Used for 2D layers everywhere and for every layer at the main menu.
//
// Where the clouds are comes from a low-frequency field: either a coverage map or generated noise. The map
// only says how much cloud there is; edges and small-scale structure are always generated here.
// The same pass also darkens the surface under the clouds (their shadow), so both stay in step.
Shader "ReAtmo/Clouds/Flat"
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
            #include "../Include/Noise.hlsl"
            #include "../Include/CloudCoverage.hlsl"
            #include "../Include/CloudOptics.hlsl"
            #include "../Include/CloudLightning.hlsl"

            float _RC_Weight;
            float _RC_Foreground;
            float _RC_WeatherSize;
            sampler2D _RC_WeatherCache;

            // At the mean ice altitude a zero-thickness shell loses one
            // hemisphere to a root at t=0. Use the first visible interval
            // of a finite shell for both the image and the sun mask.
            bool VisibleShell(float3 o,float3 d,float ro,float rc,float limit,out float tc,out float path)
            {
                float a,b;
                path=1; tc=0;
                if (_RC_Map.x<1.5 || _RC_Climate.y<0.5)
                {
                    if (!RaySphere(o,d,rc,a,b)) return false;
                    tc=ro<rc ? b:a;
                    return tc>0 && tc<limit;
                }
                float halfDepth=0.5*_RC_Shell.y;
                if (!RaySphere(o,d,rc+halfDepth,a,b)) return false;
                float start=max(0,a), end=min(b,limit);
                float nearInner,farInner;
                if (RaySphere(o,d,rc-halfDepth,nearInner,farInner) && farInner>0)
                {
                    if (nearInner>0) end=min(end,nearInner);
                    else start=max(start,farInner);
                }
                if (end<=start) return false;
                tc=0.5*(start+end);
                path=saturate((end-start)*max(0.2,abs(dot(normalize(o+d*tc),d)))/max(_RC_Shell.y,0.001));
                return true;
            }

            float2 ShellWeather(float3 n, float footprint)
            {
                UNITY_BRANCH if (_RC_WeatherSize > 0)
                {
                    n /= abs(n.x) + abs(n.y) + abs(n.z);
                    float2 uv = n.xz;
                    if (n.y < 0)
                        uv = (1.0 - abs(uv.yx)) * float2(uv.x >= 0 ? 1.0 : -1.0, uv.y >= 0 ? 1.0 : -1.0);
                    float inset = 0.5 / _RC_WeatherSize;
                    uv = clamp(uv * 0.5 + 0.5, inset, 1.0-inset);
                    float lod = log2(max(1.0, footprint * _RC_WeatherSize / 2.2));
                    return tex2Dlod(_RC_WeatherCache, float4(uv, 0, lod)).rg;
                }
                return CloudWeather(n, footprint);
            }

            float ShellField(float3 n, float footprint, bool detail)
            {
                return CloudOpacity(n, footprint, detail, ShellWeather(n, footprint).x);
            }

            // Opacity of cloud amount a when the view crosses the shell at a slant: a slanted view
            // passes through more cloud.
            float SlantAlpha(float a, float cosView)
            {
                return _RC_Weight * (1.0 - pow(saturate(1.0 - a * _RC_Shell.w), 1.0 / max(cosView, 0.2)));
            }

            // Match the far-field column in the volume marcher. Development
            // sets the top: shallow sheets cast shorter shadows than towers.
            float CloudTop(float2 weather)
            {
                float cover = smoothstep(0.23,1,smoothstep(0.78-_RC_Shell.z,1.55-_RC_Shell.z,weather.x));
                return _RC_Climate.y > 0 ? 0.78 : 0.28 + 0.43*smoothstep(0.14,0.87,weather.y) + 0.28*cover;
            }

            float SunColumn(float3 s, float3 sun, float radius, float footprint, float h)
            {
                float a,b;
                if (!RaySphere(s,sun,radius,a,b) || b<=0) return 0;
                float3 dir = mul((float3x3)_RC_WorldToLayer,(s+sun*b)/radius);
                float2 weather = ShellWeather(dir,footprint);
                float depth = smoothstep(0.83-_RC_Shell.z,1.43-_RC_Shell.z,weather.x);
                return depth*smoothstep(h-0.14,h+0.14,CloudTop(weather));
            }
        ENDCG

        Pass
        {
            Name "Shell"
            // result = cloud * alpha + scene * (1 - alpha) * shadow; the fragment outputs premultiplied
            // cloud colour and the scene factor.
            Blend One SrcAlpha, Zero One

            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment Frag
            #include "../Include/FlatCloudDetail.hlsl"

            float4 Frag(FullscreenVaryings i) : SV_Target
            {
                PlanetRay ray = BuildPlanetRay(i);
                if (BehindBody(ray.worldDir)) discard;
                bool background = _RA_Flags.y > 0.5;
                if (!ray.geometry && !background) discard;

                float rc = _RC_Shell.x;
                float3 sunDir = _RA_SunDir.xyz;
                float3x3 toLayer = (float3x3)_RC_WorldToLayer;

                float alpha = 0.0;
                float3 color = 0.0;

                float tc, path;
                if (VisibleShell(ray.origin,ray.dir,ray.originRadius,rc,ray.surfaceT,tc,path))
                {
                    bool below = ray.originRadius < rc;
                    if (tc > 0.0 && tc < ray.surfaceT)
                    {
                        float3 n = normalize(ray.origin + ray.dir * tc);
                        float cosView = abs(dot(n, ray.dir));
                        float footprint = tc * _RA_March.z / (rc * max(cosView, 0.08));
                        float3 dir = mul(toLayer,n);
                        float2 weather = FlatWeather(dir,footprint,true);
                        bool highIce = _RC_Map.x > 1.5 && _RC_Climate.y > 0.5;
                        float detailRelief;
                        float a = FlatOpacity(dir,footprint,weather,detailRelief);

                        if (a > 0.002)
                        {
                            float muSun = dot(n, sunDir);
                            float3 sunLight = SunTransmittance(rc, muSun);

                            // Relief: look a short way towards the sun; thicker cloud there shades this spot.
                            float3 tangent = sunDir - n * muSun;
                            float tl = length(tangent);
                            float relief = 1.0;
                            if (highIce)
                            {
                                relief = lerp(0.41, 1.69, weather.y);
                            }
                            else if (tl > 1e-3 && muSun > -0.15)
                            {
                                if (_RC_Climate.x>0)
                                {
                                    float h=CloudTop(weather);
                                    float reach = _RC_Shell.y / rc * 0.51 / max(muSun,0.14);
                                    float3 n2 = normalize(n + tangent * reach);
                                    float2 neighbour = FlatWeather(mul(toLayer,n2),footprint);
                                    float rise = CloudTop(neighbour)-h + 0.54*(neighbour.x-weather.x);
                                    float tau = smoothstep(-0.04,0.47,rise)*saturate(tl*1.7);
                                    // A taller windward neighbour masks direct light;
                                    // the same gradient lifts the exposed sunward slope.
                                    float sunwardSlope = smoothstep(0.02, 0.41, -rise);
                                    relief = exp(-tau*1.52) * lerp(1.0, 1.16, sunwardSlope);
                                }
                                else
                                {
                                    float reach = _RC_Shell.y / rc * 2.5 / max(muSun + 0.2, 0.25);
                                    float3 n2 = normalize(n + tangent * reach);
                                    float a2 = ShellField(mul(toLayer, n2), footprint, false);
                                    relief = 1.0 - 0.6 * saturate(a2 * 1.4 - a * 0.5) * saturate(tl * 1.5);
                                }
                            }

                            float wrap = saturate((muSun + 0.3) / 1.3);
                            float3 direct = sunLight * wrap * relief;

                            float topView = highIce ? smoothstep(-0.5,0.5,(ray.originRadius-rc)/_RC_Shell.y) : (below ? 0 : 1);
                            direct *= 1 + detailRelief * lerp(0.22,0.68,topView);

                            // From underneath, thick cloud lets little sunlight through; from above it is bright.
                            // Thin native ice transmits sunlight according to optical
                            // depth. A bright crest is still mostly transparent.
                            float optical = highIce ? a * _RC_Shell.w : a;
                            float through = exp(-optical * (highIce ? 1.16 : 2.2)) * 0.9 + 0.1;
                            float slant = rcp(max(0.18, cosView));
                            float core = 1.0 - exp(-2.8*a*slant);
                            float forward = pow(saturate(dot(ray.dir, sunDir)), 12.0);
                            float silver = forward * (exp(-1.3*a*slant) - exp(-5.2*a*slant));
                            direct *= lerp(through,lerp(0.54, 0.92, core),topView);
                            direct += sunLight * silver * 0.27;
                            float limb = highIce ? path : FlatLimb(rc,tc,cosView,ray.originRadius);
                            alpha = SlantAlpha(a, cosView) * limb;
                            // Limb haze follows the eye through the ice shell.
                            // Pass order changes at the base and the far proxy
                            // can take over at altitude without changing opacity.
                            if (highIce)
                                alpha *= lerp(1.0,lerp(0.23,0.98,smoothstep(0.015,0.29,cosView)),topView);
                            bool corona = _RA_SunDir.w > 0 && _RC_Climate.x > 0 && _RC_Climate.y < 0.5 && _RC_Jets < 0.5;
                            bool sunCorona = corona && dot(ray.dir, sunDir) > 0.99;
                            float thin = saturate(1 - alpha / max(_RC_Weight, 1e-4));
                            UNITY_BRANCH if (sunCorona)
                                direct += sunLight * (silver * 0.27 * saturate(relief) * thin)
                                    * CloudCorona(dot(ray.dir, sunDir), _RA_SunDir.w, _RA_March.z);

                            float rayleighMax = max(max(_RA_Rayleigh.r, _RA_Rayleigh.g), max(_RA_Rayleigh.b, 1e-9));
                            float3 skyTint = lerp(float3(1.0, 1.0, 1.0), _RA_Rayleigh.rgb / rayleighMax, 0.55);
                            float hasAir = step(1e-8, rayleighMax);
                            float3 ambient = skyTint * 0.14 * hasAir * smoothstep(-0.15, 0.25, muSun) * CloudTwilight(rc, muSun);

                            UNITY_BRANCH if (_RA_CloudGloryBlur > 0 && !below && _RC_Climate.x > 0 && _RC_Climate.y < 0.5 && _RC_Jets < 0.5)
                                direct += direct * DropletGlory(dot(ray.dir,sunDir)) *
                                    (0.32*smoothstep(0.07,0.31,muSun)*core);
                            float3 radiance = (_RC_Color.rgb * (0.9 / RA_PI) * (direct + ambient)) * _RA_Sun.rgb;
                            UNITY_BRANCH if (_RA_IcePillars > 0.5 && _RC_Climate.y > 0.5 && _RC_Jets < 0.5)
                            {
                                float pillar = IcePillarProfile(ray.dir, sunDir, n, _RA_March.z, 0.00465);
                                radiance += (sunLight * (_RA_Sun.rgb * pillar * relief) +
                                    LunarPillar(ray.dir, n, rc, _RA_March.z)) * (0.50 * through);
                            }
                            UNITY_BRANCH if (_RA_IceHalo > 0.5 && _RC_Climate.y > 0.5 && _RC_Jets < 0.5)
                            {
                                float cosine = dot(ray.dir, sunDir);
                                UNITY_BRANCH if (InIceHalo(cosine))
                                    radiance += sunLight * _RA_Sun.rgb * IceHaloProfile(cosine, _RA_March.z, 0.00465)
                                        * (0.15 * through * relief);
                                radiance += (0.21 * through) * LunarIceHalo(ray.dir, n, rc, _RA_March.z);
                            }
                            if (_RA_Reflected.w > 0)
                            {
                                float moonUp = dot(n,_RA_Reflector.xyz);
                                float rim = 0.34 + 0.68*saturate(dot(ray.dir,_RA_Reflector.xyz));
                                float3 moonLight = _RC_Color.rgb * _RA_Reflected.rgb *
                                    smoothstep(-0.08,0.48,moonUp) * lerp(0.24,0.78,1-a) * rim;
                                radiance += moonLight;
                                UNITY_BRANCH if (corona && !sunCorona && dot(ray.dir,_RA_Reflector.xyz) > 0.99)
                                    radiance += moonLight * (0.42 * thin) *
                                        CloudCorona(dot(ray.dir,_RA_Reflector.xyz), _RA_Reflector.w, _RA_March.z);
                            }
                            UNITY_BRANCH if (_RL_Cells.x>0)
                            {
                                float pulse=LightningPulse(dir,footprint);
                                float cover=smoothstep(0.78-_RC_Shell.z,1.55-_RC_Shell.z,weather.x);
                                radiance+=LightningRadiance(pulse,float2(cover,weather.y),muSun);
                            }
                            if (_RC_Jets>0.5)
                            {
                                float lat=asin(clamp(mul(toLayer,n).y,-1,1));
                                float band=saturate(0.17+0.55*a+0.2*sin(lat*29)+0.115*sin(lat*74));
                                radiance *= lerp(float3(0.035,0.16,0.043),float3(0.56,0.99,0.32),band);
                            }
                            color = _RA_Flags.w > 0.5 ? radiance * _RA_Sun.a * 0.1 : Tonemap(radiance);
                        }
                    }
                }

                float shadow = 1.0;
                if (ray.hasSurface && _RC_Shape.w > 0.0 && alpha < 0.995 && _RC_Foreground<0.5)
                {
                    float3 s = ray.origin + ray.dir * ray.surfaceT;
                    float rs = length(s);
                    float muSurf = dot(s, sunDir) / rs;
                    if (rs < rc && muSurf > 0.02)
                    {
                        float s0, s1;
                        RaySphere(s, sunDir, rc, s0, s1);
                        float3 q = normalize(s + sunDir * s1);
                        float footprint = ray.surfaceT * _RA_March.z / rc;
                        float opacity;
                        if (_RC_Climate.x>0)
                        {
                            // Trace the sun through two radial slices. Merge
                            // them if the projected separation is subpixel.
                            float dh = _RC_Shell.y;
                            float penumbra = max(footprint,0.005*s1/rc);
                            float shift = dh*sqrt(saturate(1-muSurf*muSurf))/max(0.08,muSurf);
                            float split = smoothstep(0.8,2.4,shift/max(0.01,footprint*rc));
                            float tau = SunColumn(s,sunDir,rc-dh*(0.12+0.15*split),penumbra,0.25);
                            if (split>0)
                                tau = lerp(tau,SunColumn(s,sunDir,rc+0.17*dh,penumbra,0.67),0.39*split);
                            opacity = 1-exp(-tau*(_RC_Climate.y>0 ? 0.55 : 2.55)/max(0.16,muSurf));
                        }
                        else opacity = ShellField(mul(toLayer, q), footprint, true);
                        shadow = 1.0 - _RC_Weight * _RC_Shape.w * opacity * _RC_Shell.w * smoothstep(0.02, 0.2, muSurf);
                    }
                }

                if (alpha <= 0.0 && shadow >= 0.999) discard;

                float keep = (1.0 - alpha) * (_RA_Flags.z > 0.5 ? pow(shadow, 1.0 / 2.2) : shadow);
                return float4(LinearToTarget(color) * alpha, keep);
            }
            ENDCG
        }

        Pass
        {
            Name "SunOcclusion"
            // Drawn into a tiny target that starts out white: each layer multiplies in how much of the star
            // it lets through, as seen from the camera. Every pixel of the target looks at a different
            // point of the star's disc, so reading the target with filtering gives the average.
            Blend Zero SrcColor, Zero One

            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment FragOcclusion

            float _RS_RangeKm;
            float4 _RS_Dir;     // xyz direction from the camera to the star, w its angular radius

            float4 FragOcclusion(FullscreenVaryings i) : SV_Target
            {
                float rg = _RA_Radii.x;
                float3 o = _RA_CamPos.xyz;
                float ro = length(o);
                float minR = rg + 0.0005;
                if (ro < minR)
                {
                    o = ro > 1e-6 ? o * (minR / ro) : float3(0.0, minR, 0.0);
                    ro = minR;
                }

                float3 sd = normalize(mul((float3x3)_RA_AtmosphereFrame, _RS_Dir.xyz));
                float3 right = normalize(cross(sd, abs(sd.y) < 0.99 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0)));
                float3 up = cross(right, sd);
                // The target is 2 x 2 pixels; their centres map to four points inside the disc.
                float2 j = (i.positionCS.xy * 0.5 - 0.5) * 2.4;
                float3 dir = normalize(sd + (right * j.x + up * j.y) * _RS_Dir.w);

                float rc = _RC_Shell.x;
                float through = 1.0;
                float tc,path;
                if (VisibleShell(o,dir,ro,rc,_RS_RangeKm>0 ? _RS_RangeKm : 1e20,tc,path))
                {
                    float g0, g1;
                    bool ground = RaySphere(o, dir, rg, g0, g1) && g0 > 0.0;
                    if (tc > 0.0 && (!ground || tc < g0) && (_RS_RangeKm <= 0 || tc < _RS_RangeKm))
                    {
                        float3 n = normalize(o + dir * tc);
                        float cosView = abs(dot(n, dir));
                        // Judge the cloud at the scale of the star's disc, not of a screen pixel.
                        float footprint = tc * max(_RS_Dir.w, _RA_March.z) / (rc * max(cosView, 0.08));
                        float3 iceDir = mul((float3x3)_RC_WorldToLayer, n);
                        float a = _RC_Map.x > 1.5 && _RC_Climate.y > 0.5
                            ? CloudField(iceDir, footprint, true) : ShellField(iceDir, footprint, true);
                        through = 1.0 - path*SlantAlpha(a, cosView);
                    }
                }
                return float4(through, through, through, 1.0);
            }
            ENDCG
        }
    }
    Fallback Off
}
