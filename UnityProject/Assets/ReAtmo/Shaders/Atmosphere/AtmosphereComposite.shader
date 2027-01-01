// Atmospheric scattering for one planet, applied over the rendered scene.
// Every pixel marches its view ray through the atmosphere up to whatever it hits, accumulating in-scattered
// light and transmittance, then combines them with the colour already on screen.
//
// Pass 0 "Exact": reads a copy of the scene (_RA_SceneCopy) and writes the combined colour.
// Pass 1 "Blend": no scene copy; combines through fixed-function blending. Slightly less accurate in dark
//                 areas, kept as a fallback for setups where the scene cannot be copied.
Shader "ReAtmo/Atmosphere/Composite"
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
        #include "../Include/VolumeCloudCommon.hlsl"
        #include "../Include/CloudOptics.hlsl"

        sampler2D _RA_SceneCopy;
        float4x4 _RE_Clip;
        float4 _RE_East;
        float4x4 _RV_SkyFrame;
        float4 _RV_SkyIce;
        float _RA_SurfaceLift, _RA_OrbitalDay, _RA_BlueSky;
        #include "../Include/StormField.hlsl"
        #include "../Include/CirrusLayout.hlsl"
        Texture2D _RE_IceMap;
        float4x4 _RE_IceFrame;
        float4 _RE_Ice; // radius, longitude offset, opacity, atlas width
        float _RE_IceShadows;

        // Correct the relative green deficit, preserving luminance and the
        // red/blue ordering. The same limit works for HDR and display output.
        float3 AirHue(float3 rgb, float limb)
        {
            const float3 y = float3(0.2126,0.7152,0.0722);
            float energy = dot(rgb,y);
            float delta = rgb.b-rgb.r;
            float floorG = min(rgb.r,rgb.b)+max(lerp(0.40,0.56,limb)*delta,-lerp(0.26,0.45,limb)*delta);
            rgb.g = max(rgb.g,floorG);
            return rgb * (energy/max(1e-20,dot(rgb,y)));
        }

        // The sky probe is much coarser than the ice volume. Filter its
        // column like the upper shadow received by the liquid deck.
        float IceThrough(float3 origin, float3 dir)
        {
            float a,b;
            if (_RE_Ice.z<=0 || !RaySphere(origin,dir,_RE_Ice.x,a,b) || b<=0) return 1;
            float3 normal=(origin+dir*b)/_RE_Ice.x;
            float3 p=mul((float3x3)_RE_IceFrame,normal);
            float bank=CirrusLayout(p,b*0.009/_RE_Ice.x);
            UNITY_BRANCH if (bank<=0) return 1;
            bank*=1-CycloneAreaAt(p);
            float2 uv=float2(frac(atan2(p.z,p.x)*(0.5/RA_PI)+0.5+_RE_Ice.y),
                             asin(clamp(p.y,-1,1))/RA_PI+0.5);
            float lod=log2(max(1.4,b*0.009*_RE_Ice.w/(2*RA_PI*_RE_Ice.x)));
            float ice=_RE_IceMap.SampleLevel(re_linear_clamp_sampler,uv,lod).g;
            return exp(-bank*_RE_Ice.z*(0.029+0.31*ice*ice)/max(0.32,dot(normal,dir)));
        }

        // Optically thin ice: one shell intersection per deck. No extra
        // full-screen target, shadow march or history pair on Kerbin.
        void SkyIce(PlanetRay ray, inout float3 lum, inout float3 trans, inout float3 moonIce)
        {
            if (_RV_SkyIce.y < 0.5) return;
            float a,b;
            if (_RV_SkyIce.x > 0 && RaySphere(ray.origin,ray.dir,_RV_SkyIce.z,a,b))
            {
                float t = a > 0 ? a : b;
                if (t>0 && t<ray.surfaceT)
                {
                    float3 normal = (ray.origin+ray.dir*t)/_RV_SkyIce.z;
                    float3 q = mul((float3x3)_RV_SkyFrame,normal);
                    float2 air = ReadWeather(tex2Dlod(_RV_CoverageMap,float4(OctEncode(q),0,2.5)));
                    float cover = smoothstep(0.60,0.92,air.x);
                    if (cover>0)
                    {
                        float lod = log2(max(1,t*_RA_March.z*9));
                        float pattern = IcePattern(q*24,air.y,lod,air.x);
                        float alpha = _RV_Weight*cover*pattern*min(0.31,0.089/max(0.1,abs(dot(normal,ray.dir))));
                        float3 sunlight = SunTransmittance(_RV_SkyIce.z,dot(normal,_RA_SunDir.xyz));
                        float3 lit = sunlight * 0.082;
                        UNITY_BRANCH if (_RA_IcePillars > 0.5)
                        {
                            float pillar = IcePillarProfile(ray.dir, _RA_SunDir.xyz, normal, _RA_March.z, 0.00465);
                            lit += sunlight * (0.40 * pillar);
                            moonIce += trans * alpha * (0.40 * LunarPillar(ray.dir, normal, _RV_SkyIce.z, _RA_March.z));
                        }
                        UNITY_BRANCH if (_RA_IceHalo > 0.5)
                        {
                            float cosine = dot(ray.dir, _RA_SunDir.xyz);
                            UNITY_BRANCH if (InIceHalo(cosine))
                                lit += sunlight * (0.11 * IceHaloProfile(cosine, _RA_March.z, 0.00465));
                            moonIce += trans * alpha * (0.18 * LunarIceHalo(ray.dir, normal, _RV_SkyIce.z, _RA_March.z));
                        }
                        if (a>0) lum = lerp(lum,lit,alpha);
                        else lum += trans*lit*alpha;
                        trans *= 1-alpha;
                    }
                }
            }
        }

        // Two optically thin polar decks. A winter stratosphere and a
        // summer mesopause cannot both supply ice in the same hemisphere.
        // x/y are shell radii, z is signed northern summer, w is annual drift.
        float4 _RV_PolarIce;

        float PolarVisibility(float latitude, float summer, float sunHeight,
                              float lightCosine, float dip, bool mesosphere)
        {
            float season = summer * sign(latitude) * (mesosphere ? 1 : -1);
            float cap = smoothstep(0.30,0.77,season) *
                smoothstep(mesosphere ? 0.72 : 0.79,0.95,abs(latitude));
            float lit = smoothstep(-dip,0.026-dip,lightCosine);
            float twilight = mesosphere
                ? smoothstep(-0.34,-0.245,sunHeight)*(1-smoothstep(-0.12,-0.045,sunHeight))
                : smoothstep(-0.20,-0.115,sunHeight)*(1-smoothstep(-0.025,0.065,sunHeight));
            return cap*lit*twilight;
        }

        float3 PolarPattern(float2 uv, float3 noise, float sunward, float pixel, bool mesosphere)
        {
            // Horizontal coordinates on the polar cap do not fold at the
            // date line. Fade unresolved ripples towards their mean.
            float warp = noise.x-0.46;
            float front = dot(uv,float2(0.61,0.79)) + 0.011*warp;
            float along = dot(uv,float2(-0.79,0.61));
            float bend = sin(along*39+6*noise.z);
            float phase = front*515+4.3*bend+3.9*noise.y;
            float packet = smoothstep(0.32,0.65,noise.x+0.19*(noise.z-0.46));
            float resolved = 1-smoothstep(0.0012,0.005,pixel);
            if (mesosphere)
            {
                float crest = sin(phase + 2.1*sin(phase*0.37+3.3*noise.z));
                float fine = sin(phase*2.72+6*noise.x)*(1-smoothstep(0.0004,0.0018,pixel));
                float ripple = 0.49+resolved*(0.32*crest+0.14*fine);
                float threads = smoothstep(0.23,0.78,noise.y+0.40*(ripple-0.5));
                float3 silver = lerp(float3(0.004,0.013,0.027),float3(0.034,0.046,0.054),threads);
                return silver*packet*(0.19+0.81*ripple)*(0.58+0.42*sunward);
            }
            // Localised lenticular filaments with a viewing-angle-dependent
            // interference tint. The spectral term never grades the sky.
            float ribbon = abs(sin(front*127+1.63*bend+3.2*warp));
            float lens = 1-smoothstep(0.16,0.77,ribbon+0.30*(noise.y-0.46));
            float body = packet*lerp(0.29,lens,1-smoothstep(0.003,0.017,pixel));
            float path = 15*noise.x + 6.7*noise.y + 8*sunward + 1.6*ribbon;
            float3 pearl = 0.73+0.27*cos(path+float3(0,2.0944,4.1888));
            float3 tint = lerp(float3(1,0.76,0.58),pearl,sunward*resolved);
            return tint*(body*(0.013+0.065*sunward));
        }

        float3 PolarCloud(PlanetRay ray, float sunHeight, bool mesosphere)
        {
            float radius = mesosphere ? _RV_PolarIce.y : _RV_PolarIce.x;
            float a,b;
            if (!RaySphere(ray.origin,ray.dir,radius,a,b)) return 0;
            float t = a>0 ? a : b;
            if (t<=0 || t>=ray.surfaceT) return 0;
            float3 n = (ray.origin+ray.dir*t)/radius;
            float3 q = mul((float3x3)_RV_SkyFrame,n);
            float ratio = _RA_Radii.x/radius;
            float dip = sqrt(saturate(1-ratio*ratio));
            float weight = PolarVisibility(q.y,_RV_PolarIce.z,sunHeight,dot(n,_RA_SunDir.xyz),dip,mesosphere);
            UNITY_BRANCH if (weight<=0) return 0;
            float2 drift = float2(cos(_RV_PolarIce.w),sin(_RV_PolarIce.w));
            float2 uv = q.xz*drift.x + float2(q.z,-q.x)*drift.y;
            float pixel = t*_RA_March.z/(radius*max(0.1,abs(dot(n,ray.dir))));
            float lod = log2(max(1.0,pixel*650));
            float3 coord = float3(uv.x*5.3,uv.y*9.8,q.y*3.7);
            float3 noise = tex3Dlod(_RV_DetailTex,float4(coord,lod)).rgb;
            float sunward = smoothstep(0.24,0.97,dot(ray.dir,_RA_SunDir.xyz));
            return weight*PolarPattern(uv,noise,sunward,pixel,mesosphere);
        }

        // Solar shaft-map lookup for the air integral. The ground shadow still
        // uses CloudBeam; this path keeps each sample on the sun-aligned cache,
        // opens the gaps, and holds the beam through the lower deck so a camera
        // under or inside the cloud still sees the column. The cache fades at
        // its rim and the remaining cloud above the sample.
        float AirShaft(float2 q, float radius)
        {
            float border = 1.0 - smoothstep(0.34, 0.49, max(abs(q.x), abs(q.y)));
            float heightFade = 1.0 - smoothstep(lerp(_RV_Shell.x, _RV_Shell.y, 0.43), _RV_Shell.y, radius);
            if (border * heightFade < 0.001) return 1.0;
            float light = tex2Dlod(_RV_ShaftMap, float4(q + 0.5, 0, 0)).r;
            float gap = smoothstep(0.028, 0.74, light);
            return lerp(1.0, gap, _RV_Enable.z * border * heightFade);
        }

        // Returns false when the pixel is not affected by this planet's atmosphere.
        bool MarchAtmosphere(FullscreenVaryings i, bool skyPass, out float3 inscatter, out float3 transmittance, out float shadow, out float beam, out float surfaceLift)
        {
            inscatter = 0.0;
            transmittance = 1.0;
            shadow = 1.0;
            beam = 1.0;
            surfaceLift = 0.0;

            PlanetRay ray = BuildPlanetRay(i,!skyPass);
            float cloudVisibility=1;
            if (skyPass)
            {
                float3 up=normalize(ray.origin);
                float eyeAltitude = ray.originRadius - _RA_Radii.x;
                ray.originRadius = _RA_Radii.x + clamp(eyeAltitude,0.001,0.12);
                ray.origin = up * ray.originRadius;
                float az=(i.uv.x-0.5)*2*RA_PI, h=i.uv.y*i.uv.y;
                ray.dir=up*h+(_RE_East.xyz*sin(az)+cross(up,_RE_East.xyz)*cos(az))*sqrt(saturate(1-h*h));
                // The probe texel is unrelated to the camera pixel. Its
                // upward ray must never inherit the camera ground clamp.
                ray.hitGround=false;
                ray.groundT=1e20;
                ray.surfaceT=1e20;
                ray.hasSurface=false;
                float4 xy=mul(_RE_Clip,float4(ray.dir,0));
                float2 n=xy.xy/max(xy.w,0.001);
                cloudVisibility=step(0.001,xy.w)*saturate((1-max(abs(n.x),abs(n.y)))*9)
                    *(1-smoothstep(0.12,1.2,eyeAltitude));
                n.y*=_ProjectionParams.x*_RA_Flip.x;
                #if UNITY_UV_STARTS_AT_TOP
                    n.y=-n.y;
                #endif
                i.uv=saturate(n*0.5+0.5);
            }
            else if (BehindBody(ray.worldDir)) return false;
            float rg = _RA_Radii.x, rt = _RA_Radii.y;

            float a0, a1;
            if (!RaySphere(ray.origin, ray.dir, rt, a0, a1) || a1 <= 0.0) return false;
            if (!skyPass && !ray.geometry && _RA_Flags.y < 0.5) return false;

            float tStart = max(a0, 0.0);
            float tEnd = min(a1, ray.surfaceT);
            if (tEnd <= tStart) return false;

            float span = tEnd - tStart;
            float3 endPoint = ray.origin + ray.dir * tEnd;
            float hB = length(endPoint) - rg;
            // Only a ground hit can receive the flight exposure. The sun may
            // already be below the horizon here while the aircraft is in sun.
            // Reuse the existing ray so no additional depth read is needed.
            float orbitalDay = 0;
            UNITY_BRANCH if (!skyPass && (_RA_SurfaceLift>0 || _RA_OrbitalDay>0) && ray.hasSurface && ray.surfaceT<=a1)
            {
                float3 up = endPoint / max(rg+hB,1e-4);
                float day = smoothstep(-0.105,0.055,dot(up,_RA_SunDir.xyz));
                float incidence = smoothstep(0.025,0.24,-dot(up,ray.dir));
                float land = 1-smoothstep(0.0016,0.0026,abs(hB)/rg);
                float height = max(0.0005,ray.originRadius-rg);
                float distant = smoothstep(0.40,0.82,ray.surfaceT/height);
                // The scaled surface can sit above the analytic sphere.
                // Feather to zero on the limb, nearby vessels and the night side.
                orbitalDay = _RA_OrbitalDay * smoothstep(-0.065,0.16,dot(up,_RA_SunDir.xyz))
                    * incidence * distant * (1-smoothstep(0.003,0.014,abs(hB)/rg));
                surfaceLift = max(_RA_SurfaceLift * day * incidence * land * distant, 1.28*orbitalDay);
            }
            // The two endpoints of a limb ray can both be in vacuum, while
            // its midpoint is in dense air. Allocate samples on both sides
            // of closest approach without increasing the ray's step budget.
            float along = dot(ray.origin, ray.dir);
            float3 tangentPoint = ray.origin - ray.dir * along;
            float split = saturate((-along - tStart) / span);
            float hMin = length(tangentPoint + ray.dir * (along + tStart + split * span)) - rg;

            float cosTheta = dot(ray.dir, _RA_SunDir.xyz);
            float phaseR = RayleighPhase(cosTheta);
            float phaseM = MiePhase(cosTheta, _RA_MieExt.a);

            int steps = skyPass ? 12 : (int)clamp(_RA_March.x, 4.0, 96.0);
            int first = split >= 1.0 ? steps : split <= 0.0 ? 0 :
                (int)clamp(floor(split * steps + 0.5), 1.0, steps - 1.0);
            float firstStep = rcp(max(1, first));
            float secondStep = rcp(max(1, steps-first));
            float fall = saturate((length(tangentPoint + ray.dir * (along + tStart)) - rg - hMin)
                * (0.55 * _RA_Rayleigh.a));
            float rise = saturate((hB - hMin) * (0.55 * _RA_Rayleigh.a));
            // A regular diagonal dither beats against moving cloud rows,
            // especially for the flat orbital fallback. Decouple the phases.
            float3 phaseHash=frac(i.positionCS.xyx*float3(0.1031,0.1030,0.0973));
            phaseHash+=dot(phaseHash,phaseHash.yzx+33.33);
            float jitter = 0.5 + (frac((phaseHash.x+phaseHash.y)*phaseHash.z)-0.5)*_RA_March.y*0.55;

            // Clouds on this pixel: what they add, what they let through, and how far away they are.
            float4 cloud = float4(0.0, 0.0, 0.0, 1.0);
            float cloudT = 1e20;
            if (_RV_Enable.x > 0.5 && cloudVisibility>0)
            {
                cloud = SampleCloudBuffers(i.uv,ray,cloudT);
                // The vertical footprint of a grazing ray may cross several
                // thin cloud edges. Resolve along the projected planet normal,
                // including camera roll. Filter premultiplied radiance and
                // opacity together, never the scene, sun or foreground ship.
                float slope = abs(dot(ray.origin,ray.dir))/ray.originRadius;
                float grazing = (1-smoothstep(0.10,0.32,slope)) *
                    (1-smoothstep(0.10,0.38,(ray.originRadius-rg)/(rt-rg)));
                float resolve = grazing*smoothstep(5,18,cloudT);
                // Reduced foreground pixels already used four individually depth-tested
                // samples. A second radial filter would mix the hidden taps back in.
                bool foreground = _RV_CloudBufferSize.z>1 && ray.geometry &&
                    (!ray.hitGround || ray.surfaceT<ray.groundT);
                UNITY_BRANCH if (!skyPass && !foreground && cloudT<ray.surfaceT && resolve>0.001)
                {
                    float3 up = mul(ray.origin,(float3x3)_RA_AtmosphereFrame);
                    float2 radial = mul(up,(float3x3)_RA_CamToWorld).xy;
                    radial.y *= _ProjectionParams.x*_RA_Flip.x;
                    #if UNITY_UV_STARTS_AT_TOP
                        radial.y = -radial.y;
                    #endif
                    radial *= rsqrt(max(1e-6,dot(radial,radial)));
                    float2 offset = radial*_RV_CloudBufferSize.xy;
                    float4 sum = cloud;
                    float weight = 1;
                    UNITY_UNROLL for(int k=0;k<2;k++)
                    {
                        float2 uv = i.uv + (k==0 ? -offset : offset);
                        float2 moments = tex2Dlod(_RV_Buffer1,float4(uv,0,0)).rg;
                        if(moments.y>1e-4 && moments.x>=ray.surfaceT*moments.y) continue;
                        float sideT = moments.x/max(1e-4,moments.y);
                        float accept = moments.y<=1e-4 ? 1 :
                            1-smoothstep(0.32,0.78,abs(sideT-cloudT)/max(sideT,cloudT));
                        float4 tap = tex2Dlod(_RV_Buffer0,float4(uv,0,0));
                        float w = 0.5*resolve*accept;
                        sum += w*lerp(float4(0,0,0,1),tap,_RV_Weight);
                        weight += w;
                    }
                    cloud = sum / weight;
                }
                cloud = lerp(float4(0,0,0,1),cloud,cloudVisibility);
            }
            if(skyPass) jitter=0.5;
            bool cloudPending = cloud.a < 0.999;
            // Atmosphere jitter is independent of cloud reprojection.
            if (_RV_Enable.x > 0.5) jitter = lerp(0.5, jitter, 0.12);
            shadow = VolumeGroundShadow(ray,beam);
            if (_RV_East.w > 0 && ray.hasSurface && ray.surfaceT < 24.0)
                shadow *= 1-0.43*smoothstep(0.0,0.065,dot(normalize(ray.origin),_RA_SunDir.xyz))*
                    (1-TerrainLight(ray.dir * ray.surfaceT,hB));

            float3 lum = 0.0;
            float3 cloudLum = 0.0;
            float3 trans = 1.0;
            float prev = 0.0;

            float openAir = smoothstep(0.008, 0.08, cloud.a) * cloud.a;
            float sunward = lerp(0.58, 1.0, smoothstep(-0.18, 0.62, cosTheta));
            bool sampleShafts = !skyPass && _RV_Enable.z > 0.0 && openAir > 1e-4;
            float2 shaftSlope = 0, shaftOffset = 0;
            if (sampleShafts)
            {
                float3 right, vertical;
                SolarAxes(right, vertical);
                float invSpan = rcp(SolarSpan());
                float3 offset = ray.origin - _RA_CamPos.xyz;
                shaftSlope = float2(dot(right,ray.dir),dot(vertical,ray.dir)) * invSpan;
                shaftOffset = float2(dot(right,offset),dot(vertical,offset)) * invSpan;
            }
            float shaftFrequency = length(shaftSlope) * _RV_ShaftResolution;
            // Beyond the solar atlas border every tap is exactly one.
            // Bound the last occupied interval once instead of sampling
            // empty space for the rest of each grazing ray.
            float2 shaftEnd=(0.4901+abs(shaftOffset))/max(abs(shaftSlope),1e-9);
            float shaftExit=min(shaftEnd.x,shaftEnd.y);
            UNITY_LOOP for (int s = 0; s < steps; s++)
            {
                bool nearLeg = s < first;
                float u = nearLeg ? (s + 1.0) * firstStep : (s + 1.0 - first) * secondStep;
                float warp = u + (nearLeg ? fall : -rise) * u * (1.0-u);
                float next = nearLeg ? split * warp : split + (1.0-split) * warp;
                float dt = (next - prev) * span;
                float t = tStart + (prev + (next - prev) * jitter) * span;
                prev = next;

                float3 p = tangentPoint + ray.dir * (along + t);
                float pr = length(p);
                float alt = pr - rg;
                float muSun = dot(p, _RA_SunDir.xyz) / pr;

                MediumSample m = SampleMedium(alt);
                float3 ext = max(m.ext, 1e-9);
                float3 stepT = exp(-ext * dt);

                // A cloud blocks direct light, while diffuse skylight remains.
                float beam = 1.0;
                if (sampleShafts && tStart+next*span-dt < shaftExit && pr < _RV_Shell.y + dt * 0.5)
                {
                    // Integrate visibility across the interval. A lone sample
                    // would reproduce the shadow edge in discrete bands.
                    float intervalStart = tStart + next * span - dt;
                    // A ray nearly parallel to the sun stays in the same
                    // column. Sample more only when it crosses map texels.
                    int taps = (int)clamp(ceil(dt * shaftFrequency * 0.34), 1.0, 5.0);
                    float lit = 0.0;
                    UNITY_LOOP for (int b = 0; b < taps; b++)
                    {
                        float d = intervalStart + dt * ((b + 0.5) / taps);
                        float3 airPoint = ray.origin + ray.dir * d;
                        lit += AirShaft(shaftOffset + shaftSlope * d, length(airPoint));
                    }
                    beam = lit / taps;
                }
                float terrain = 1.0;
                if (_RV_Enable.y > 0.5 && alt < 16.0) terrain = TerrainLight(p - ray.origin, alt);
                // Shaft contrast belongs to air that is not covered by cloud
                // radiance. Darkening the haze in front of a cloud reprints
                // the coarse shaft map as blocky cloud-top shade.
                float shaft = lerp(1.0, beam, openAir * sunward);
                float forwardDust = phaseM * smoothstep(0.12, 0.87, cosTheta) *
                    openAir * saturate(beam - 0.46) * _RV_Enable.z * 0.17;
                // Below sea level both unclamped profiles would saturate this sum to one.
                float dense = saturate(0.40 * m.densityMR.x + 0.60 * m.densityMR.y);
                float fill = 1.0 - 0.26 * (1.0 - shaft) * dense;
                float3 src = shaft * terrain * SunTransmittance(pr, muSun) * (m.scatR * phaseR + m.scatM * (phaseM + forwardDust))
                    + fill * MultiScatter(alt, muSun) * (m.scatR + m.scatM);

                // Split the one interval containing the cloud at its actual depth.
                // The sample jitter must not move an entire step of air in front
                // of or behind the cloud. frontT * backT equals stepT.
                float endT = tStart + next * span;
                if (cloudPending && cloudT <= endT)
                {
                    float3 frontT = exp(-ext * clamp(cloudT - (endT - dt), 0.0, dt));
                    float3 air = (1.0 - frontT) + cloud.a * (frontT - stepT);
                    lum += trans * (src * air / ext);
                    cloudLum += trans * frontT * cloud.rgb;
                    trans *= cloud.a;
                    cloudPending = false;
                    if (cloud.a == 0) break;
                }
                else lum += trans * (src - src * stepT) / ext;
                trans *= stepT;
            }

            if (cloudPending)
            {
                cloudLum += trans * cloud.rgb;
                trans *= cloud.a;
            }
            // Apply the camera calibration to air alone. The cloud buffer
            // retains its own illumination and the underlying scene keeps its
            // exposure. Reflections use the display-referred calibration.
            lum *= _RA_SkyExposure.x * (!skyPass && _RA_Flags.w > 0.5 ? _RA_SkyExposure.y : 1.0);
            if (_RA_SkyExposure.z > 0.5)
            {
                // Suppress the bright grazing ring along the menu model's silhouette.
                float impact = length(tangentPoint);
                lum *= lerp(0.32,1.0,smoothstep(0.001,0.046,abs(impact/rg-1.0)));
            }
            float3 eyeUp = ray.origin / ray.originRadius;
            float sunHeight = dot(eyeUp, _RA_SunDir.xyz);
            float dusk = (1-smoothstep(0.0,0.115,sunHeight))*smoothstep(-0.12,-0.01,sunHeight)
                       * (1-smoothstep(0.0,0.25,(ray.originRadius-rg)/(rt-rg)));
            if (_RA_BlueSky > 0.5)
            {
                // Low air grades from a pale amber horizon through neutral
                // haze into slate blue. Correct the sun-tinted rim below.
                float elevation = abs(dot(eyeUp,ray.dir));
                float horizon = 1-smoothstep(0.0,0.18,elevation);
                float upper = smoothstep(0.10,0.52,elevation);
                float warm = horizon*(0.34+0.66*saturate(cosTheta));
                const float3 photopic = float3(0.2126,0.7152,0.0722);
                float energy = dot(lum,photopic);
                float3 tint = lerp(float3(1,1,1),float3(0.72,0.99,1.47),upper);
                tint = lerp(tint,float3(1.28,0.97,0.61),warm);
                lum = lerp(lum,energy*tint,dusk*(0.71-0.38*upper));

                lum *= energy/max(1e-20,dot(lum,photopic));
            }
            float3 moonIce = 0;
            if (_RA_DropletOptics > 0.5) SkyIce(ray,lum,trans,moonIce);
            if (_RA_BlueSky < 0.5)
            {
                float warm = 0.42+0.58*saturate(cosTheta);
                lum *= lerp(1.0,float3(1.25,0.81,0.65),dusk*warm);
            }
            float3 airLight = lum * _RA_Sun.rgb;
            if (_RA_BlueSky > 0.5)
            {
                // Long grazing paths can also transmit a magenta background
                // through ozone. Treat the two terms separately so terrain,
                // spacecraft, cloud radiance and stars retain their own hue.
                float limb = smoothstep(1.15,3.8,span/max(0.001,rt-rg));
                airLight = AirHue(airLight,limb);
                trans = lerp(trans,AirHue(trans,limb),limb);
            }
            inscatter = airLight + cloudLum + moonIce;
            // Limit colour to sunlit ice. Transmittance includes foreground
            // cloud and air already, including when the sky is drawn first.
            UNITY_BRANCH if (_RV_PolarIce.x>0 && sunHeight<0.065 && sunHeight> -0.34 &&
                abs(_RV_PolarIce.z)>0.30 && _RV_Weight>0)
            {
                float3 polar = 0;
                UNITY_BRANCH if (sunHeight> -0.20) polar += PolarCloud(ray,sunHeight,false);
                UNITY_BRANCH if (sunHeight< -0.045) polar += PolarCloud(ray,sunHeight,true);
                inscatter += trans*_RA_Sun.rgb*_RV_Weight*polar;
            }
            // A daylight fill for the disc, with a smooth shoulder before
            // display white. Keep highlights, the sky and reflections intact.
            if (orbitalDay>0)
            {
                float peak = max(inscatter.r,max(inscatter.g,inscatter.b)) * _RA_Sun.a * 0.1;
                float room = saturate(1-peak);
                inscatter *= 1+0.76*orbitalDay*room*room;
            }
            if (skyPass && _RE_Ice.z>0)
            {
                // Place the separate native ice layer behind liquid clouds.
                // trans already includes their view transmission exactly once.
                float alpha = 1-IceThrough(ray.origin,ray.dir);
                float mu = dot(ray.origin/ray.originRadius,_RA_SunDir.xyz);
                float3 light = SunTransmittance(_RE_Ice.x,mu)*_RA_Sun.rgb;
                inscatter += trans * alpha * light * (0.21*smoothstep(-0.075,0.22,mu));
            }
            UNITY_BRANCH if (_RA_Reflected.w > 0 && !skyPass)
            {
                float lunarCos = dot(ray.dir, _RA_Reflector.xyz);
                float3 scatter = (1-trans) * (0.10 + 1.1*MiePhase(lunarCos,0.72));
                float angle = sqrt(max(0,2*(1-lunarCos)));
                float radial = max(0,angle-_RA_Reflector.w);
                float halo = exp(-radial*23.0) * smoothstep(_RA_Reflector.w*0.8,_RA_Reflector.w*1.45,angle);
                if (ray.hasSurface) halo = 0.0;
                inscatter += _RA_Reflected.rgb * (scatter*0.039 + halo*0.012);
            }
            transmittance = trans;
            return true;
        }
        ENDCG

        Pass
        {
            Name "Exact"
            ZTest LEqual
            Blend Off

            CGPROGRAM
            #pragma vertex PlanetCompositeVert
            #pragma fragment Frag

            #include "../Include/LocalEnvironment.hlsl"

            float4 Frag(FullscreenVaryings i) : SV_Target
            {
                float3 lum, trans;
                float shadow,beam,surfaceLift;
                // The water integral replaces the air path even in shallow
                // water. ApplyEnvironment still checks which camera owns the pixel.
                if(_RE_Surface.x>0.5 && _RE_Origin.w>0.5 && _RE_WaterClearance<0)
                {
                    lum=0; trans=1; shadow=1; beam=1; surfaceLift=0;
                }
                else if (!MarchAtmosphere(i, false, lum, trans, shadow, beam, surfaceLift)) discard;

                float4 scene = tex2Dlod(_RA_SceneCopy, float4(SceneCopyUV(i), 0.0, 0.0));
                UNITY_BRANCH if (any(_RE_Surface.xyz > 0.001) || any(_RE_Weather.xyz > 0.001) ||
                                 _RW_Parameters.x>0.5 || any(_RE_Air.xyz>0.001) || _RE_RadiationFog>0 ||
                                 _RE_Climate.w>0 || _RE_Season.y>0.5)
                    ApplyEnvironment(i, scene.rgb, lum, trans, shadow, beam);
                scene.rgb *= _RA_Flags.z > 0.5 ? pow(shadow, 1.0 / 2.2) : shadow;

                float3 sceneLinear = TargetToLinear(scene.rgb);
                // Lift surface colour before view extinction. Preserve the
                // colour ratios and leave sun glitter, sky and cloud emission
                // alone. This curve remains monotonic up to the profile cap.
                float peak = max(sceneLinear.r,max(sceneLinear.g,sceneLinear.b));
                float shoulder = saturate(1-peak);
                sceneLinear *= 1+surfaceLift*shoulder*shoulder/(1+3*max(0,peak));
                UNITY_BRANCH if (_RA_SkyExposure.z > 0.5)
                {
                    PlanetRay ray = BuildPlanetRay(i);
                    if (ray.geometry)
                    {
                        float3 surface = ray.origin + ray.dir * ray.sceneT;
                        float r = length(surface);
                        // The backdrop uses low-key scene lighting. Restore daylight only on
                        // the planet surface, with the same terminator as the atmosphere.
                        float day = smoothstep(-0.02, 0.57, dot(surface, _RA_SunDir.xyz) / max(r, 1e-4));
                        day *= 1.0 - smoothstep(0.008, 0.03, abs(r / _RA_Radii.x - 1.0));
                        sceneLinear = sceneLinear * (1.0 + 1.45 * day) + float3(0.010, 0.016, 0.023) * day;
                    }
                }

                float3 outRgb;
                if (_RA_Flags.w > 0.5)
                {
                    // HDR preserves the range. The project's colour space still determines encoding.
                    outRgb = LinearToTarget(sceneLinear * trans + lum * _RA_Sun.a * 0.1);
                }
                else
                {
                    // The scene is already display-referred. Treat it as the output of the same exposure curve
                    // used for the sky, attenuate it in that space and add the in-scattered light, so the sum
                    // rolls off towards white instead of clipping.
                    float3 lin = min(sceneLinear, 0.9999);
                    float3 result = 1.0 - pow(1.0 - lin, max(trans, 1e-4)) * exp(-lum * _RA_Sun.a);
                    outRgb = LinearToTarget(result);
                }
                ApplyLens(i.uv, outRgb);
                return float4(outRgb, scene.a);
            }
            ENDCG
        }

        Pass
        {
            Name "Blend"
            ZTest LEqual
            // result = sky * (1 - scene) + scene * transmittance
            Blend OneMinusDstColor SrcAlpha, Zero One

            CGPROGRAM
            #pragma vertex PlanetCompositeVert
            #pragma fragment Frag

            float4 Frag(FullscreenVaryings i) : SV_Target
            {
                float3 lum, trans;
                float shadow,beam,unusedLift;
                if (!MarchAtmosphere(i, false, lum, trans, shadow, beam, unusedLift)) discard;

                float3 sky = LinearToTarget(Tonemap(lum));
                float t = dot(trans, float3(0.2126, 0.7152, 0.0722)) * shadow;
                float tTarget = _RA_Flags.z > 0.5 ? pow(t, 1.0 / 2.2) : t;
                return float4(sky, tTarget);
            }
            ENDCG
        }
        Pass
        {
            Name "Precipitation"
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex DropVert
            #pragma fragment DropFrag
            #include "../Include/Precipitation.hlsl"
            ENDCG
        }
        Pass
        {
            Name "ReflectedSky"
            Blend Off
            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment Sky
            float4 Sky(FullscreenVaryings i):SV_Target
            {
                float3 light,trans; float shadow,beam,unusedLift;
                if(!MarchAtmosphere(i,true,light,trans,shadow,beam,unusedLift)) return 0;
                return float4(LinearToTarget(Tonemap(light)),1);
            }
            ENDCG
        }
        Pass
        {
            Name "WaveSlopes"
            Blend Off
            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment Gradients
            // Periodic Fourier slopes. The integer wave vectors tile exactly,
            // with phases and directions spread across an annulus.
            float2 PackSlope(float2 q,float seed)
            {
                float2 gradient=0;
                UNITY_LOOP for(int k=0;k<96;k++)
                {
                    float f=k+1;
                    float angle=f*2.399963+seed;
                    float frequency=exp2(2.1+frac(f*0.41421356+seed)*4.7);
                    float2 wave=round(float2(cos(angle),sin(angle))*frequency);
                    float phase=2*RA_PI*(dot(q,wave)+frac(sin(f*12.917+seed)*1573.31));
                    float weight=rsqrt(1+frequency*0.083);
                    gradient+=normalize(wave)*cos(phase)*weight;
                }
                return 0.5+clamp(gradient*0.068,-0.49,0.49);
            }
            float4 Gradients(FullscreenVaryings i):SV_Target
            {
                return float4(PackSlope(i.uv,0.0),PackSlope(i.uv,1.743));
            }
            ENDCG
        }
        Pass
        {
            Name "TraceWater"
            Blend Off
            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment TraceWater
            #include "../Include/LocalEnvironment.hlsl"
            ENDCG
        }
        Pass
        {
            Name "SurfaceWash"
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex WashVert
            #pragma fragment WashFrag
            #include "../Include/SurfaceWash.hlsl"
            ENDCG
        }
        Pass
        {
            Name "BakeStorm"
            Blend Off
            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment BakeStorm
            #include "../Include/BakeStorm.hlsl"
            ENDCG
        }
        Pass
        {
            Name "VolumeAurora"
            ZTest LEqual
            Blend OneMinusDstColor One
            ColorMask RGB
            CGPROGRAM
            #pragma vertex PlanetCompositeVert
            #pragma fragment AuroraFrag
            #include "../Include/Aurora.hlsl"
            ENDCG
        }
    }
    Fallback Off
}
