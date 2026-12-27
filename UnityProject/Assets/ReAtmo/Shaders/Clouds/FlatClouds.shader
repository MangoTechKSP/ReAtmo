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
            #include "../Include/CityGlow.hlsl"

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
                            UNITY_BRANCH if (_CityMode.x+_CityMode.y>0)
                                radiance += CityBounce(n,rc-_RA_Radii.x,ray.dir,tc*_RA_March.z,alpha);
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
                            radiance = CloudHighlights(radiance);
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

        // Native high ice only. Separate from the liquid proxy so the old
        // compiler never has to inline two cloud renderers in one program.
        Pass
        {
            Name "IceVolume"
            Blend One SrcAlpha, Zero One

            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment FragIceVolume

            // First connected span in front of the camera, clipped against
            // terrain and aircraft even while the eye is inside the layer.
            bool IceSpan(PlanetRay ray, out float2 span)
            {
                float r = _RC_Shell.x, halfD = 0.5 * _RC_Shell.y;
                float a, b;
                span = 0;
                if (!RaySphere(ray.origin,ray.dir,r+halfD,a,b)) return false;
                span = float2(max(0,a),min(b,ray.surfaceT));
                if (RaySphere(ray.origin,ray.dir,r-halfD,a,b) && b > 0)
                {
                    if (a > 0) span.y = min(span.y,a);
                    else span.x = max(span.x,b);
                }
                return span.y > span.x;
            }

            // The 16K chart and wind are slow compared with the depth of
            // the layer. Share their lookup across the samples on this ray.
            // Suppress the sparse cirrus cull only inside a cyclone's
            // influence. No extra wind or noise lookup on ordinary clear sky.
            bool NearCyclone(float3 p)
            {
                UNITY_BRANCH if (_RC_Climate.w<0.5) return false;
                UNITY_LOOP for (int i=0; i<(int)_RW_CycloneCount; i++)
                {
                    float3 offset = p - _RW_Cyclones[i].xyz;
                    if (dot(offset,offset)<0.0256) return true;
                }
                return false;
            }

            // Match CloudWeather's ice backtraces, including the annual seam.
            float2 IceChartAt(float3 p, float footprint, out float3 wind, out float4 storm)
            {
                storm = 0;
                wind = 0;
                float lod = log2(max(footprint*_RC_Map.y/(2*RA_PI),1.0));
                UNITY_BRANCH if (_RC_Climate.w < 0.5) return EarthChart(p,lod);
                wind = EarthFlow(p,footprint,storm);
                float3 delta = wind * (64844.0/6371000.0);
                float t = frac(_RW_Season.x*730);
                lod = max(lod,0.67807);
                float2 a = EarthChart(normalize(p-delta*(frac(t+0.5)-0.5)),lod);
                float2 b = EarthChart(normalize(p-delta*(t-0.5)),lod);
                return lerp(a,b,1-abs(2*t-1));
            }

            // A compact parabolic lobe integrates to one in vertical
            // coordinates. Its antiderivative also gives the optical column
            // still above a sample as the sun tracks across the sky.
            float IceLobe(float x, float extent)
            {
                return (0.75/extent)*saturate(1-x*x);
            }

            float IceOverhead(float x)
            {
                x = clamp(x,-1.0,1.0);
                return 0.5-x*(0.75-0.25*x*x);
            }

            // x = opacity, y = local penetration of sunlight weighted by
            // visibility, z = equivalent normal-incidence coverage.
            float3 IntegrateIce(float3 start, float3 d, float lengthKm, float t0,
                                float2 chart, float3 wind, float3 sun)
            {
                float radius = _RC_Shell.x, depth = _RC_Shell.y;
                float frequency = _RC_Noise.y;
                float3 n0 = normalize(start);
                // Stock drift is already in the layer transform. Apply only
                // a differential displacement about the centre of the deck.
                float3 tangent = _RC_Climate.w > 0.5
                    ? wind*rsqrt(64+dot(wind,wind)) : float3(-n0.z,0,n0.x);
                float3 shear = tangent * (0.031 + 0.004*_RC_Shape.z);
                int steps = _RC_Shape.y > 0 ? 6 : 4;
                float ds = lengthKm / steps;
                float stepH = ds/depth;
                float trans = 1, lit = 0, column = 0;

                // A fixed quadrature in the visible span keeps stationary
                // wind fields stable under camera motion. Filter both the
                // angular footprint and the distance between samples.
                UNITY_LOOP for (int j=0; j<steps; ++j)
                {
                    float offset = (j+0.5)*ds;
                    float3 pos = start + d*offset;
                    float r = length(pos);
                    float3 up = pos/r;
                    float h = saturate(0.5+(r-radius)/depth);
                    float pixel = max((t0+offset)*_RA_March.z,0.040*ds)/radius;
                    // Keep the radial component. Normalising the parcel
                    // here would extrude a flat map through the entire shell.
                    float3 parcel = pos/radius - shear*((h-0.5)/frequency);
                    float2 local = IceWeather(parcel,pixel,chart,wind,true);
                    float a = saturate(local.x - (1-_RC_Shell.z));
                    float veil = min(a,0.014 + 0.018*chart.y);
                    float3 uv = (parcel*frequency+_RC_Noise.w)*1.43 + 0.071*_RC_Shape.z;
                    float pitch = pixel*frequency*1.24;
                    float4 crystal = IceSample(uv,pitch);
                    // Narrow fall streaks have a raised core. Dense packets
                    // spread farther vertically and develop rounded heads.
                    float centre = 0.52 + 0.21*crystal.x + 0.13*crystal.z;
                    float extent = clamp(0.24+0.14*smoothstep(0.02,0.48,a)
                        + 0.16*crystal.y,0.17,min(centre,1-centre));
                    float x = (h-centre)/extent;
                    float fraction = veil/max(a,1e-5);
                    float profile = lerp(IceLobe(x,extent),6*h*(1-h),fraction);
                    // Break up the centres along the same advected 3D
                    // coordinates. Filter to the mean at the pixel limit.
                    float4 flakes = IceSample(uv.yzx*3.2+0.37*crystal.xyz,pitch*3.6);
                    float billow = smoothstep(-0.155,0.155,crystal.w*0.64+flakes.w*0.48);
                    profile *= lerp(0.30,1.70,billow);
                    float tau = -log(max(1e-4,1-a*_RC_Shell.w));
                    float hit = trans * (1-exp(-tau*profile*stepH));

                    // Probe the same 3D crystal field towards the sun, then
                    // integrate the remaining vertical lobe analytically.
                    float mu = dot(up,sun);
                    float reach = min(0.42,(mu>=0 ? 1-h : h)/max(0.2,abs(mu)));
                    float3 delta = (sun*(depth*frequency/radius)-shear*mu)*reach;
                    float4 blocker = IceSample(uv+1.43*delta,max(pitch,0.015));
                    float shoulder = saturate(0.5 + 1.8*(crystal.w-blocker.w));
                    float over = lerp(IceOverhead(x),IceOverhead(2*h-1),fraction);
                    float path = (mu>=0 ? over : 1-over)/max(0.20,abs(mu));
                    float direct = exp(-tau*path*clamp(1+1.8*blocker.w,0.45,1.8));
                    float relief = lerp(0.44,1.64,lerp(local.y,shoulder,0.35));
                    lit += hit*relief*(0.26+0.74*direct);
                    trans -= hit;
                    column += a/steps;
                }
                return float3(1-trans,lit,column);
            }

            float3 IceRadiance(float3 d, float3 n, float a, float face, float transmission,
                               float slant, float through)
            {
                float rc = _RC_Shell.x;
                float3 sun = _RA_SunDir.xyz;
                float mu = dot(n,sun);
                float3 sunlight = SunTransmittance(rc,mu);
                float cosine = dot(d,sun);
                float silver = pow(saturate(cosine),12.0)*(exp(-1.3*a*slant)-exp(-5.2*a*slant));
                float3 direct = sunlight*(saturate((mu+0.3)/1.3)*transmission + 0.27*silver);
                float peak = max(max(_RA_Rayleigh.r,_RA_Rayleigh.g),max(_RA_Rayleigh.b,1e-9));
                float3 sky = lerp(float3(1,1,1),_RA_Rayleigh.rgb/peak,0.55);
                float3 ambient = sky*0.14*step(1e-8,peak)*smoothstep(-0.15,0.25,mu)*CloudTwilight(rc,mu);
                float3 radiance = _RC_Color.rgb*(0.9/RA_PI)*(direct+ambient)*_RA_Sun.rgb;
                UNITY_BRANCH if (_CityMode.x+_CityMode.y>0)
                    radiance += CityBounce(n,rc-_RA_Radii.x,d,length(n*rc-_RA_CamPos.xyz)*_RA_March.z,a);
                UNITY_BRANCH if (_RA_IcePillars > 0.5)
                {
                    float pillar = IcePillarProfile(d,sun,n,_RA_March.z,0.00465);
                    radiance += (sunlight*_RA_Sun.rgb*pillar*face +
                        LunarPillar(d,n,rc,_RA_March.z))*(0.50*through);
                }
                UNITY_BRANCH if (_RA_IceHalo > 0.5)
                {
                    UNITY_BRANCH if (InIceHalo(cosine))
                        radiance += sunlight*_RA_Sun.rgb*IceHaloProfile(cosine,_RA_March.z,0.00465)
                            *(0.15*through*face);
                    radiance += (0.21*through)*LunarIceHalo(d,n,rc,_RA_March.z);
                }
                if (_RA_Reflected.w > 0)
                {
                    float moonUp = dot(n,_RA_Reflector.xyz);
                    float rim = 0.34+0.68*saturate(dot(d,_RA_Reflector.xyz));
                    radiance += _RC_Color.rgb*_RA_Reflected.rgb*smoothstep(-0.08,0.48,moonUp)
                        *lerp(0.24,0.78,1-a)*rim;
                }
                radiance = CloudHighlights(radiance);
                return _RA_Flags.w > 0.5 ? radiance*_RA_Sun.a*0.1 : Tonemap(radiance);
            }

            // The liquid pass already receives the broad upper shadow. Do
            // not darken that composite a second time on the foreground draw.
            float IceGroundShadow(PlanetRay ray)
            {
                if (!ray.hasSurface || _RC_Shape.w<=0 || _RC_Foreground>0.5) return 1;
                float3 surface = ray.origin+ray.dir*ray.surfaceT;
                float3 sun = _RA_SunDir.xyz;
                float radius = length(surface), rc = _RC_Shell.x;
                float mu = dot(surface,sun)/radius;
                if (radius>=rc || mu<=0.02) return 1;
                float nearT, farT;
                if (!RaySphere(surface,sun,rc,nearT,farT)) return 1;
                float footprint = max(ray.surfaceT*_RA_March.z,0.005*farT)/rc;
                float3 p = mul((float3x3)_RC_WorldToLayer,normalize(surface+sun*farT));
                float3 wind;
                float bank = CirrusLayout(p,footprint);
                UNITY_BRANCH if (bank<=0 && !NearCyclone(p)) return 1;
                float4 storm;
                float2 chart = IceChartAt(p,footprint,wind,storm);
                float mean = 0.118+0.178*chart.y;
                float depth = smoothstep(0.83-_RC_Shell.z,1.43-_RC_Shell.z,mean);
                float nearWeight = 1-smoothstep(22,76,ray.surfaceT/_RC_Shell.y);
                UNITY_BRANCH if (nearWeight>0)
                {
                    float amount = IceWeather(p,footprint,chart,wind,true).x;
                    float field = saturate(amount-(1-_RC_Shell.z));
                    depth = lerp(depth,field,nearWeight*0.80);
                }
                if (storm.x>0 || storm.y>0)
                {
                    depth = max(depth*bank,storm.x)*(1-storm.y);
                    bank = 1;
                }
                float opacity = 1-exp(-depth*0.55/max(0.16,mu));
                return 1-bank*_RC_Weight*_RC_Shape.w*opacity*_RC_Shell.w*smoothstep(0.02,0.2,mu);
            }

            float4 FragIceVolume(FullscreenVaryings i) : SV_Target
            {
                PlanetRay ray = BuildPlanetRay(i);
                if (BehindBody(ray.worldDir) || (!ray.geometry && _RA_Flags.y<=0.5)) discard;
                float alpha = 0;
                float3 color = 0;
                float shadow = IceGroundShadow(ray);
                float2 span;
                UNITY_BRANCH if (IceSpan(ray,span))
                {
                    float rc = _RC_Shell.x, depth = _RC_Shell.y;
                    float tc = 0.5*(span.x+span.y);
                    float full = span.y-span.x;
                    float3 centre = normalize(ray.origin+ray.dir*tc);
                    float cosine = abs(dot(centre,ray.dir));
                    float footprint = tc*_RA_March.z/(rc*max(cosine,0.08));
                    // Slant rays can stay in the layer for hundreds of km.
                    // Resolve the first several depths and keep a filtered
                    // column behind them rather than undersampling the limb.
                    float marchKm = min(full,6.5*depth);
                    float tNear = span.x+0.5*marchKm;
                    float pitch = tNear*_RA_March.z*_RC_Noise.y/rc;
                    float mix3D = (1-smoothstep(22,76,span.x/depth))
                        *(1-smoothstep(0.016,0.085,pitch));
                    float3x3 frame = (float3x3)_RC_WorldToLayer;
                    float3 n = normalize(ray.origin+ray.dir*lerp(tc,tNear,mix3D));
                    float3 direction = mul(frame,n);
                    float cone = lerp(footprint,tNear*_RA_March.z/rc,mix3D);
                    float bank = CirrusLayout(direction,cone);
                    // Empty regions still receive shadows from up-sun banks.
                    UNITY_BRANCH if (bank<=0 && !NearCyclone(direction))
                    {
                        if (shadow>=0.999) discard;
                        return float4(0,0,0,_RA_Flags.z>0.5 ? pow(shadow,1.0/2.2) : shadow);
                    }
                    float3 wind;
                    float4 storm;
                    float2 chart = IceChartAt(direction,cone,wind,storm);
                    float eyeH = (ray.originRadius-rc)/depth;
                    float top = smoothstep(-0.5,0.5,eyeH);
                    float limb = lerp(1.0,lerp(0.23,0.98,smoothstep(0.015,0.29,cosine)),top);
                    float slant = rcp(max(0.18,cosine));
                    // At the tangent to the inner sphere the far endpoint
                    // jumps to the other side of the shell. Fade the remote
                    // column with local density at the end of the near span.
                    float3 last = ray.origin + ray.dir*(span.x+marchKm);
                    float lastH = 0.5+(length(last)-rc)/depth;
                    float tail = 0.46*smoothstep(6.5,15,full/depth)
                        * smoothstep(0,0.14,min(lastH,1-lastH));
                    float a = 0, face = 1, transmission = 1;
                    UNITY_BRANCH if (mix3D<1)
                    {
                        float2 old = IceWeather(mul(frame,centre),footprint,chart,wind,true);
                        a = saturate(old.x-(1-_RC_Shell.z));
                        face = lerp(0.41,1.69,old.y);
                        float path = saturate(full*max(0.2,cosine)/depth);
                        alpha = SlantAlpha(a,cosine)*limb*path;
                        float core = 1-exp(-2.8*a*slant);
                        float through = exp(-1.16*a*_RC_Shell.w)*0.9+0.1;
                        transmission = face*lerp(through,lerp(0.54,0.92,core),top);
                    }
                    UNITY_BRANCH if (mix3D>0)
                    {
                        float3 start = mul(frame,ray.origin+ray.dir*span.x);
                        float3 fog = IntegrateIce(start,mul(frame,ray.dir),marchKm,span.x,
                            chart,wind,mul(frame,_RA_SunDir.xyz));
                        float front = _RC_Weight*fog.x*lerp(1,limb,smoothstep(0.5,8,eyeH));
                        // A tangent ray crosses many cloudlets behind the
                        // resolved span. Sampling just its distant midpoint
                        // stretches each tuft into a bright horizontal line.
                        // Use the local chart mean for that remaining path.
                        float mean = saturate(0.118+0.178*chart.y-(1-_RC_Shell.z));
                        float back = tail*SlantAlpha(mean,cosine)*limb*(1-front);
                        float lit = fog.y/max(fog.x,1e-5);
                        float total = lerp(alpha,front+back,mix3D);
                        float weight = mix3D*front/max(total,1e-5);
                        transmission = lerp(transmission,lit,weight);
                        face = lerp(face,lit,weight);
                        a = lerp(a,fog.z,weight);
                        alpha = total;
                    }
                    alpha *= bank;
                    UNITY_BRANCH if (storm.x>0)
                    {
                        // The unresolved upper column has finite thickness.
                        // Fade with the remaining path when crossing its base.
                        float path = saturate(full*max(0.2,cosine)/depth);
                        float cap = SlantAlpha(storm.x,cosine)*limb*path;
                        float weight = saturate(cap/max(0.001,alpha+cap));
                        float facing = lerp(0.41,1.69,storm.z);
                        float through = exp(-1.16*storm.x*_RC_Shell.w)*0.9+0.1;
                        float core = 1-exp(-2.8*storm.x*slant);
                        transmission = lerp(transmission,facing*lerp(through,lerp(0.54,0.92,core),top),weight);
                        face = lerp(face,facing,weight);
                        a = max(a*bank,storm.x);
                        alpha = max(alpha,cap);
                    }
                    alpha *= 1-storm.y;
                    UNITY_BRANCH if (alpha>1e-5)
                    {
                        float through = exp(-1.16*a*_RC_Shell.w)*0.9+0.1;
                        color = IceRadiance(ray.dir,n,a,face,transmission,slant,through);
                    }
                }
                if (alpha<=0 && shadow>=0.999) discard;
                float keep = (1-alpha)*(_RA_Flags.z>0.5 ? pow(shadow,1.0/2.2) : shadow);
                return float4(LinearToTarget(color)*alpha,keep);
            }
            ENDCG
        }
    }
    Fallback Off
}
