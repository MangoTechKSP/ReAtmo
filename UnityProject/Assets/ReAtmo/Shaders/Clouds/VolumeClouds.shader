// Volumetric clouds: a layer between two altitudes, filled with a density field and lit by marching rays
// through it. The approach is the one described in the published real-time cloud literature:
//   - where clouds are comes from a coverage map (baked here from the same field the 2D layers use, or
//     from an imported map), which only carries the large-scale picture;
//   - their shape comes from repeating 3D noise, carved by a height profile and eroded at the edges with
//     finer noise, so the detail is generated and does not depend on the map's resolution;
//   - each sample is lit by a short march towards the sun, with a cheap stand-in for light that has been
//     scattered many times, plus skylight.
//
// Pass 0 "Coverage":  bakes the layer's coverage field into its map.
// Pass 1 "March":     renders the layer into two low-resolution buffers:
//                       buffer 0 = light scattered towards the camera (rgb), light let through (a)
//                       buffer 1 = distance bookkeeping (r = weighted distance, g = weight), a as buffer 0
//                     Layers are drawn far to near with blending, so the buffers end up holding all of them.
// Pass 2 "Composite": puts the buffers on screen directly. Used only when no atmosphere pass follows;
//                     normally the atmosphere pass reads the buffers and places the clouds inside the air.
Shader "ReAtmo/Clouds/Volume"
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
        #include "../Include/VolumeCloudCommon.hlsl"

        // Reductions are zero for full quality and full-resolution captures.
        // xyzw: peripheral, obscured, embedded, cosine of the focus half-angle.
        float4 _RV_Adaptive;

        float PeripheralLoss(float cosView)
        {
            // The actual projection follows optical zoom and asymmetric views.
            // Ease across an angular band instead of cutting a ring in the sky.
            float start = _RV_Adaptive.w;
            return _RV_Adaptive.x * smoothstep(0.0,max(0.085,0.76*(1-start)),start-cosView);
        }

        float ObscuredLoss(float through, float hidden)
        {
            return _RV_Adaptive.y * max(hidden,1-smoothstep(0.035,0.30,through));
        }

        float EmbeddedLoss(float entry, float travelled, float through, float density)
        {
            // Only relax a ray that has accumulated real optical depth close
            // to the eye. Flying through a gap in the shell costs no detail.
            float local = 1-smoothstep(0.015,0.12,entry);
            float fog = 1-smoothstep(0.19,0.82,through);
            return _RV_Adaptive.z*local*fog*smoothstep(0.035,0.20,density)*
                smoothstep(0.035,0.16,travelled);
        }

        float4 _CameraDepthTexture_TexelSize;
        float4x4 _RV_Previous;
        // Native interleave. xy shifts the packed grid to this frame's
        // subpixel in texture space. zw is the size of a sampling cell.
        float4 _RV_Grid;
        float4 _RV_NativeSize;
        float4 _RV_BowTip, _RV_BowFlow, _RV_Front, _RV_Shocks;

        // Aircraft cloud lights. World axes, camera-relative kilometres.
        float4 _RV_LampWindow; // nearest distance, farthest distance, count
        float4 _RV_LampPos[4]; // xyz position, w range
        float4 _RV_LampAxis[4]; // xyz direction, w outer cosine or -1 for a point
        float4 _RV_LampRGB[4]; // linear energy, w reciprocal penumbra width

        // Work about the closest point on the ray to keep the discriminant
        // stable. Clip the cell against the range sphere and the forward
        // sheet of the cone. A narrow beam can cross between march samples.
        bool LampInterval(float3 dir, float4 lamp, float4 axis, inout float2 cell)
        {
            float centre = dot(lamp.xyz, dir);
            float3 offset = centre * dir - lamp.xyz;
            float r2 = dot(offset, offset);
            float chord2 = lamp.w * lamp.w - r2;
            if (chord2 <= 0) return false;
            float halfChord = sqrt(chord2);
            float lo = max(cell.x - centre, -halfChord);
            float hi = min(cell.y - centre, halfChord);
            if (hi <= lo) return false;
            if (axis.w >= 0)
            {
                float u = dot(dir, axis.xyz), v = dot(offset, axis.xyz);
                if (max(u * lo, u * hi) + v <= 0) return false;
                if (u > 0) lo = max(lo, -v / u);
                if (u < 0) hi = min(hi, -v / u);
                float k = axis.w * axis.w;
                float a = u * u - k, b = u * v, c = v * v - k * r2;
                // a*s*s + 2*b*s + c >= 0 within the forward half-space.
                if (abs(a) < 1e-6)
                {
                    if (b > 0) lo = max(lo, -0.5 * c / b);
                    else if (b < 0) hi = min(hi, -0.5 * c / b);
                    else if (c <= 0) return false;
                }
                else
                {
                    float disc = b * b - a * c;
                    if (disc < 0) return false;
                    float q = -b - (b >= 0 ? sqrt(disc) : -sqrt(disc));
                    float x = q / a, y = q == 0 ? x : c / q;
                    if (a < 0)
                    {
                        lo = max(lo, min(x, y));
                        hi = min(hi, max(x, y));
                    }
                    else if (u > 0) lo = max(lo, max(x, y));
                    else hi = min(hi, min(x, y));
                }
            }
            cell = float2(lo, hi) + centre;
            return hi > lo;
        }

        float LampFalloff(float3 delta, float rangeKm, float4 axis, float edge)
        {
            float d2 = dot(delta, delta);
            float x = d2 / max(1e-12, rangeKm * rangeKm);
            float fade = saturate(1 - x);
            float mu = dot(delta, axis.xyz) * rsqrt(max(1e-14, d2));
            float cone = axis.w < 0 ? 1 : saturate((mu - axis.w) * edge);
            return fade * fade * cone * cone * (3 - 2 * cone) / (1 + 12 * x);
        }

        float3 AircraftScatter(float3 dir, float lo, float hi)
        {
            float3 energy = 0;
            [loop] for (int j = 0; j < (int)_RV_LampWindow.z; ++j)
            {
                float4 lamp = _RV_LampPos[j], axis = _RV_LampAxis[j];
                float2 cell = float2(lo, hi);
                UNITY_BRANCH if (LampInterval(dir, lamp, axis, cell))
                {
                    // Five-point Gauss quadrature over only the lit fraction.
                    // Use the marcher's existing cloud opacity and visibility.
                    float width = cell.y - cell.x;
                    float3 mid = dir * (cell.x + 0.5 * width) - lamp.xyz;
                    float3 stepRay = dir * width;
                    float4 rgb = _RV_LampRGB[j];
                    float3 a = stepRay * 0.269234655;
                    float3 b = stepRay * 0.453089923;
                    float weight = 0.284444444 * LampFalloff(mid, lamp.w, axis, rgb.w)
                        + 0.239314335 * (LampFalloff(mid - a, lamp.w, axis, rgb.w)
                                       + LampFalloff(mid + a, lamp.w, axis, rgb.w))
                        + 0.118463443 * (LampFalloff(mid - b, lamp.w, axis, rgb.w)
                                       + LampFalloff(mid + b, lamp.w, axis, rgb.w));
                    energy += rgb.xyz * (weight * saturate(width / (hi - lo)));
                }
            }
            return energy;
        }
        // End aircraft cloud lights.

        // A compressed rim and a broader rarefaction behind it. Both terms
        // multiply existing condensate; a pulse cannot paint cloud in clear sky.
        float PressureResponse(float x)
        {
            float rim=saturate(1-abs(x));
            float rare=saturate(1-abs((x+2.0)*0.5));
            return rim*rim*0.76-rare*rare*0.38;
        }

        // Integrate only the pressure profile inside an existing cloud step.
        // Neither pressure nor its bounds may move any weather or lighting sample.
        // x is the signed change in optical length, y is its compressed part.
        float2 PressureIntegral(float3 dir,float2 interval,bool bow)
        {
            float span=interval.y-interval.x;
            if(span<=0) return 0;
            float a=_RV_BowFlow.w;
            float width=bow ? 0.85*a : 0.006+0.038*_RV_Front.w;
            float slope2=_RV_Shocks.z*_RV_Shocks.z;
            float3 origin=bow ? _RV_BowTip.xyz : _RV_Front.xyz;
            float2 sum=0;
            int count=bow ? 24 : 10;
            float ds=span/count;
            UNITY_LOOP for(int j=0;j<count;j++)
            {
                float3 rel=dir*(interval.x+(j+0.5)*ds)-origin;
                float response;
                if(bow)
                {
                    float back=-dot(rel,_RV_BowFlow.xyz);
                    if(back<=-a || back>=9*a) continue;
                    float radial2=max(0,dot(rel,rel)-back*back);
                    float q=3.7*a+back*slope2;
                    float d=(radial2-back*(7.4*a+back*slope2))*0.5*rsqrt(max(1e-12,radial2+q*q));
                    response=(1-smoothstep(4*a,9*a,back))*PressureResponse(d/width);
                }
                else response=PressureResponse((length(rel)-_RV_Front.w)/width);
                sum+=float2(response,max(0,response));
            }
            return sum*(ds*(bow ? _RV_Shocks.x : _RV_Shocks.y));
        }

        float3 _RV_CameraDelta;
        sampler2D _RV_LastLight, _RV_LastMoments;
        float4 _RV_Upper;
        sampler2D _RV_UpperCoverage;
        float _RV_UpperMix;
        float4x4 _RV_UpperFrame;

        float4 _RV_AircraftBounds, _RV_AircraftA[5], _RV_AircraftB[5];
        int _RV_AircraftCount;

        float AircraftLight(float3 relative, float footprint)
        {
            // Only rays inside the projected penumbra reach the capsule loop.
            float3 delta=_RV_AircraftBounds.xyz-relative;
            float3 sun=_RA_SunDir.xyz;
            float t=dot(delta,sun);
            float aa=max(footprint*0.68,0.00008)+max(0,t)*max(0.003,_RA_SunDir.w);
            float radius=_RV_AircraftBounds.w;
            float3 axis=delta-sun*t;
            if(t<=-radius || t>6+radius || dot(axis,axis)>(radius+aa)*(radius+aa)) return 1;
            float blocked=0;
            UNITY_LOOP for(int j=0;j<_RV_AircraftCount;j++)
            {
                float4 a=_RV_AircraftA[j], b=_RV_AircraftB[j];
                float3 v=b.xyz-a.xyz, q=a.xyz-relative;
                float3 segment=v-sun*dot(v,sun);
                float u=saturate(-dot(q,segment)/max(1e-12,dot(segment,segment)));
                q+=v*u;
                float alongSun=dot(q,sun);
                if(alongSun<=0) continue;
                float r=lerp(a.w,b.w,u);
                float hit=1-smoothstep(r-aa,r+aa,length(q-sun*alongSun));
                blocked=max(blocked,hit*saturate(1.55*r/aa));
            }
            return 1-0.93*blocked*(1-smoothstep(4.5,6,t));
        }

        float UpperLight(float3 location,float footprint)
        {
            if (_RV_Upper.z <= 0.0 || dot(location, location) > _RV_Upper.x * _RV_Upper.x) return 1.0;
            float a, b;
            if (!RaySphere(location, _RA_SunDir.xyz, _RV_Upper.x, a, b)) return 1.0;
            float3 n = (location + _RA_SunDir.xyz * b) / _RV_Upper.x;
            float3 chart=mul((float3x3)_RV_UpperFrame, n);
            UNITY_BRANCH if(_RV_Upper.w<0)
            {
                float span=max(footprint,b*0.009);
                float bank = CirrusLayout(chart,span/_RV_Upper.x);
                UNITY_BRANCH if (bank<=0) return 1.0;
                bank *= 1-CycloneAreaAt(chart);
                float2 st=GlobeAngles(chart)+float2(0.5+_RV_Upper.y,0.5);
                float lod=log2(max(1.4,span*(-_RV_Upper.w)/(6.283185*_RV_Upper.x)));
                float ice=tex2Dlod(_RV_UpperCoverage,float4(st,0,lod)).g;
                float tau=bank*_RV_Upper.z*(0.029+0.31*ice*ice);
                return exp(-tau/max(0.32,dot(n,_RA_SunDir.xyz)));
            }
            float2 uv = OctEncode(chart);
            float4 upper = tex2Dlod(_RV_UpperCoverage,float4(uv,0,0));
            float cover = lerp(upper.r,upper.b,_RV_UpperMix) + _RV_Upper.y - 1.0;
            float tau = _RV_Upper.w * smoothstep(-0.04, 0.51, cover) / max(dot(n, _RA_SunDir.xyz), 0.2);
            return lerp(1.0, exp(-tau), _RV_Upper.z);
        }

        float2 NoiseVisibility(float sampleSpan)
        {
            // Average sub-step detail instead of aliasing it into noise along the ray.
            return saturate(float2(1.8, 1.5) - sampleSpan * _RV_Noise.xy * float2(4.0, 2.7));
        }

        float HenyeyGreenstein(float cosTheta, float g)
        {
            float g2 = g * g;
            return (1.0 - g2) / (4.0 * RA_PI * pow(max(1.0 + g2 - 2.0 * g * cosTheta, 1e-4), 1.5));
        }

        // Forward peak (the bright rim around the sun) plus a weak backward lobe.
        float CloudPhase(float cosTheta, float spread)
        {
            return lerp(HenyeyGreenstein(cosTheta, 0.8 * spread), HenyeyGreenstein(cosTheta, -0.3 * spread), 0.3);
        }
        float4 BakeCoverage(FullscreenVaryings i) : SV_Target
        {
            float3 dir;
            float pitch = 2.2 / _RV_CovSize.x;
            if (_RV_CovSize.w < 0.5) dir = OctDecode(i.uv);
            else if (_RV_Page.z > 0)
            {
                // Wrap across all 16K sectors before evaluating the field.
                // Identical sphere coordinates on both sides avoid seams.
                float2 uv = _RV_Page.xy + (i.uv - 0.5) / _RV_Page.z;
                float2 angle = float2(frac(uv.x) - 0.5, uv.y) * (2 * RA_PI);
                float2 sn, cs;
                sincos(angle, sn, cs);
                dir = mul(float3(cs.x * cs.y, sn.y, sn.x * cs.y), (float3x3)_RV_TileFrame);
                pitch = rcp(_RV_Page.w);
            }
            else dir = normalize(mul(float3((i.uv-0.5)*0.275,1),(float3x3)_RV_TileFrame));
            float2 weather = saturate(CloudWeather(dir, pitch));
            if (_RV_CovSize.w > 0.5 && _RV_Page.z > 0)
            {
                // Perturb an existing contour with zero mean. A one-sided
                // erosion here erases thin decks as the page comes into view.
                float edge = smoothstep(0.38,0.65,weather.x) * (1 - smoothstep(0.7,0.95,weather.x));
                float3 stream = dir * float3(570, 1450, 820) + _RC_Shape.z;
                weather.x += edge * 0.055 * PerlinFbm(stream, pitch * 1450, 3);
            }
            return float4(weather, weather);
        }
        ENDCG

        Pass
        {
            Name "Coverage"
            ColorMask RG
            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment BakeCoverage

            ENDCG
        }

        Pass
        {
            Name "March"
            // Each layer goes in front of what is already in the buffers:
            // new = this + transmittance_of_this * previous, for every channel of both buffers.
            Blend One SrcAlpha, Zero SrcAlpha

            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment Frag

            struct MarchOutput
            {
                float4 light : SV_Target0;
                float4 distance : SV_Target1;
            };

            float _RV_LayerSide;

            MarchOutput Frag(FullscreenVaryings i)
            {
                // Evaluate the exact native ray, including depth and dither.
                // Keep the packed viewport out of the pixel footprint.
                UNITY_BRANCH if (_RV_Grid.z > 1)
                {
                    float2 shift = _RV_Grid.xy;
                    i.uv += shift;
                    #if UNITY_UV_STARTS_AT_TOP
                        shift.y = -shift.y;
                    #endif
                    i.ndc += 2 * shift;
                    i.positionCS.xy = i.uv * _RV_NativeSize.xy;
                }
                // The corner gather replaces all four scene-depth fields on coarse pixels.
                // A displaced scaled surface needs the exact depth path, including
                // its ellipsoid path scale and the below-sea-level mesh exception.
                bool coarseDepth = _RA_Flags.x > 0.5 && _RA_Flags.x < 1.5 && _RV_Light.z > 1.0 && _RA_March.w < 0.5;
                PlanetRay ray = BuildPlanetRay(i, !coarseDepth);
                if (BehindBody(ray.worldDir)) discard;

                // Neither rejection needs depth. A front half ending at the eye has zero span.
                float rb;
                float rt = StormRayBounds(ray.origin,ray.dir,rb);
                float t0, t1;
                if (!RaySphere(ray.origin, ray.dir, rt, t0, t1) || t1 <= 0.0) discard;
                float closest = -dot(ray.origin, ray.dir);
                if (_RV_LayerSide > 0 && closest <= 0.0) discard;

                // This buffer is coarser than the screen. March as far as the farthest thing its pixel
                // covers; nearer things within the pixel are sorted out when the buffer is applied.
                if (coarseDepth)
                {
                    float2 uv = ScreenUV(i);
                    // Centre the corner taps on source pixels, even at odd viewport sizes.
                    float2 o = 0.5 * max(0, _RV_NativeSize.zw - abs(_CameraDepthTexture_TexelSize.xy));
                    float d0 = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv + float2(-o.x, -o.y), 0.0, 0.0));
                    float d1 = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv + float2(o.x, -o.y), 0.0, 0.0));
                    float d2 = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv + float2(-o.x, o.y), 0.0, 0.0));
                    float d3 = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(uv + float2(o.x, o.y), 0.0, 0.0));
                #if defined(UNITY_REVERSED_Z)
                    float farRaw = min(min(d0, d1), min(d2, d3));
                #else
                    float farRaw = max(max(d0, d1), max(d2, d3));
                #endif
                    // A near camera owns geometry only. Ignore clear corners
                    // on a mixed ridge pixel; the full-resolution pass clips it.
                    UNITY_BRANCH if(_RA_Flags.y<0.5)
                    {
                        float4 raw=float4(d0,d1,d2,d3);
                    #if defined(UNITY_REVERSED_Z)
                        if(!any(raw>0))
                        {
                            if(_RV_Light.z<=2.0) discard;
                            raw=SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(uv,0,0));
                            if(raw.x<=0) discard;
                        }
                        raw=raw>0 ? raw : 1;
                        farRaw=min(min(raw.x,raw.y),min(raw.z,raw.w));
                    #else
                        if(!any(raw<1))
                        {
                            if(_RV_Light.z<=2.0) discard;
                            raw=SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(uv,0,0));
                            if(raw.x>=1) discard;
                        }
                        raw=raw<1 ? raw : 0;
                        farRaw=max(max(raw.x,raw.y),max(raw.z,raw.w));
                    #endif
                    }
                    float farEye = SceneEyeDepth(farRaw);
                    float3 viewDir = ViewDirection(ScreenNdc(i));
                    ray.geometry = farEye < 1e19;
                    ray.sceneT = ray.geometry ? farEye / max(-viewDir.z, 1e-4) * _RA_Radii.w : 1e20;
                    ray.surfaceT = min(ray.sceneT, ray.groundT);
                    ray.hasSurface = ray.geometry || ray.hitGround;
                }
                if (!ray.geometry && _RA_Flags.y < 0.5) discard;

                float thickness = rt - rb;

                // The parts of the ray inside the layer: at most two stretches, one before the ray dips
                // under the layer and one after it comes back up.
                float b0, b1;
                bool inner = RaySphere(ray.origin, ray.dir, rb, b0, b1);

                float startA = max(t0, 0.0), endA = t1;
                float startB = 0.0, endB = -1.0;
                if (inner && b1 > 0.0)
                {
                    if (b0 > 0.0)
                    {
                        endA = b0;
                        startB = b1;
                        endB = t1;
                    }
                    else startA = b1;
                }
                float limit = min(ray.surfaceT, _RV_March.w);
                // Across the limb, near and far halves of nested shells have opposite draw orders.
                if (_RV_LayerSide != 0)
                {
                    float tangent = max(0, closest);
                    if (_RV_LayerSide > 0) limit = min(limit, tangent);
                    else
                    {
                        startA = max(startA, tangent);
                        startB = max(startB, tangent);
                    }
                }
                // A grazing ray can leave the base, skim the sea and enter
                // the deck again hundreds of km away. Do not let the second
                // bank pull a nearby cloud's depth centroid into the haze.
                // Fade only that bank as the ray approaches sea level.
                // Below the base, normalise to eye height for level gaze.
                float hiddenFar = 0;
                if (_RV_NativeDeck>0 && inner && closest>0 && b1>0 && b1<limit)
                {
                    float clearance = length(ray.origin + closest*ray.dir)-_RA_Radii.x;
                    float scale = max(0.0001,min(rb,ray.originRadius)-_RA_Radii.x);
                    hiddenFar = _RV_ParcelRotation.z*(1-smoothstep(0.0,1.0,clearance/scale));
                }
                float lenA = max(min(endA, limit) - startA, 0.0);
                float lenB = max(min(endB, limit) - startB, 0.0);
                float span = lenA + lenB;
                if (span <= 0.0) discard;

                float3x3 toLayer = (float3x3)_RV_WorldToLayer;
                float3 originL = mul(toLayer, ray.origin);
                float3 dirL = mul(toLayer, ray.dir);
                float3 sunL = mul(toLayer, _RA_SunDir.xyz);

                float cosTheta = dot(ray.dir, _RA_SunDir.xyz);
                float3 glory = 0;
                UNITY_BRANCH if (_RA_CloudGloryBlur > 0 && _RV_Morphology > 0.5 && _RV_Morphology < 1.5 &&
                    _RV_Stream.w < 0.5 && ray.originRadius > rt)
                    glory = DropletGlory(cosTheta);
                bool gloryVisible = any(glory != 0);
                float moonPhase = _RA_Reflected.w > 0
                    ? 0.23+0.64*pow(saturate(dot(ray.dir,_RA_Reflector.xyz)),8) : 0;
                float sigma = _RV_Shell.w;
                float steps = clamp(_RV_March.x, 8.0, 8192.0);
                int lightSteps = (int)clamp(_RV_March.y, 1.0, 8.0);
                bool detailed = _RV_March.z > 0.5;
                // From orbit each sample already integrates many lobes.
                // Spend the saved steps following sunlight to distant towers.
                float orbit = _RV_Morphology>0 ? smoothstep(0.035,0.09,startA*_RA_March.z*_RV_Noise.x) : 0;
                // A high orbit can project a whole cloud system into a pixel.
                // Preserve zoomed-in detail and still integrate the shell in 3D.
                float highOrbit = smoothstep(0.15,0.60,(ray.originRadius-rt)/_RA_Radii.x);
                float unresolved = highOrbit * smoothstep(0.12,0.5,startA*_RA_March.z*_RV_Noise.x);
                // Keep the fractional budget through interval placement. Rounding
                // here moves every sample at once on concentric distance contours.
                steps = lerp(steps,min(steps,16.0),orbit);
                steps = lerp(steps,min(steps,12.0),unresolved);
                // Only the first three probes are ever used. Interpolate the
                // growth rate instead of switching the cone when 5 becomes 4.
                float peripheral = PeripheralLoss(-ViewDirection(ScreenNdc(i)).z);
                // Keep a floor for thin layers and retain all orbital samples
                // once the projected footprint has already reduced the budget.
                steps = lerp(steps,max(min(steps,24.0),steps*(1-peripheral)),1-orbit);
                float lightGrowth = lerp(lightSteps <= 4 ? 2.63 : 1.96, 2.63, orbit);

                // The phase only depends on the view and sun directions, so evaluate it once per ray.
                float forward = CloudPhase(cosTheta, 1.0);
                float3 phase = float3(forward / (1.0 + 1.55 * forward),
                    0.43 * CloudPhase(cosTheta, 0.52), 0.16 * CloudPhase(cosTheta, 0.27));
                bool halo = _RA_IceHalo > 0.5 && _RV_Morphology > 1.5;
                bool solarHalo = halo && InIceHalo(cosTheta);
                float3 haloPhase = 0;
                UNITY_BRANCH if (solarHalo)
                    haloPhase = 0.10 * IceHaloProfile(cosTheta, _RA_March.z, 0.00465);
                bool icePillars = _RA_IcePillars > 0.5 && _RV_Morphology > 1.5;
                UNITY_BRANCH if (icePillars && cosTheta > 0.956)
                {
                    // Use one representative ice orientation for the path. The
                    // existing first-scatter term supplies sunlight and self-shadowing.
                    float sample = lenA > 0 ? startA + lenA * 0.5 : startB + lenB * 0.5;
                    float3 crystal = ray.origin + sample * ray.dir;
                    float radius = length(crystal);
                    float3 up = crystal / radius;
                    phase.x += 0.37 * IcePillarProfile(ray.dir, _RA_SunDir.xyz, up, _RA_March.z, 0.00465);
                }

                // Step length follows distance: short beside the camera, longer
                // farther along the ray. The player sets the near length, and the
                // step count is the budget that keeps the whole shell covered.
                float endT = lenB > 0.0 ? startB + lenB : startA + lenA;
                float nearStep = max(_RV_Step.x, 0.0005);
                float growKm = max(_RV_Step.y, 0.5);
                float prevDensity = 0.0;
                float clippedEndA = startA + lenA;
                // Independent pixel phases break step contours without a regular
                // dither grid. Keep the same integration lattice on every frame,
                // including camera cuts, lightning and history allocation changes.
                float3 hash = frac(float3(i.positionCS.xyx) * 0.1031);
                hash += dot(hash, hash.yzx + 33.33);
                float phaseOffset = frac((hash.x + hash.y) * hash.z);
                float jitterAmount = lerp(0.38,0.19,orbit);
                // Sample a coherent set of intervals along each near ray.
                // Independent offsets at each step leave gaps and overlaps
                // exactly where a lit crown first becomes opaque.
                float nearTop = _RV_NativeDeck*(1-orbit)*smoothstep(0.05,0.40,-dot(dirL,originL)/ray.originRadius);
                // Within a tower the first opaque boundary can be vertical.
                // Refine it even on a level or ascending view ray.
                float nearWall = saturate((rt-_RV_Shell.y)/max(_RV_Storm.y,0.001))*(1-orbit);
                nearTop = max(nearTop,nearWall);
                // A coarse pixel must not take its only sample at the far edge of a thin deck.
                float edgeJitter = 1.0 - 0.42*smoothstep(1.0,2.0,_RV_Light.z);
                jitterAmount=lerp(jitterAmount,edgeJitter,nearTop);

                float rayleighMax = max(max(_RA_Rayleigh.r, _RA_Rayleigh.g), max(_RA_Rayleigh.b, 1e-9));
                float3 skyTint = lerp(float3(1.0, 1.0, 1.0), _RA_Rayleigh.rgb / rayleighMax, 0.6) * step(1e-8, rayleighMax);

                bool corona = _RA_SunDir.w > 0 && _RV_Morphology > 0.5 && _RV_Morphology < 1.5 && _RV_Stream.w < 0.5;
                bool sunCorona = corona && cosTheta > 0.99;
                bool moonCorona = corona && !sunCorona && moonPhase > 0 && dot(ray.dir,_RA_Reflector.xyz) > 0.99;
                float3 coronaLight = 0;
                float3 light = 0.0;
                // Reserve transmission once per far bank. Weighting each
                // sample by the same factor would still turn opaque.
                float bypass = inner && b1>0 && startA>=b1 ? hiddenFar : 0;
                float through = 1.0-bypass;
                // A single depth must describe more than one bank in a pixel.
                // Use visible optical depth along shallow flight rays. Keep
                // separate weights for occlusion and for the depth centroid.
                float viewAltitude = max(0,ray.originRadius-_RA_Radii.x);
                float lowEye = 1-smoothstep(0.12,0.34,viewAltitude/max(0.01,_RA_Radii.z));
                float shallow = 1-smoothstep(0.12,0.38,abs(closest)/ray.originRadius);
                float airRate = (_RA_Rayleigh.g+_RA_MieExt.g*0.45)*_RV_ParcelRotation.z*lowEye*shallow;
                const float opaqueAir = 3.1;
                float visibleEnd = min(_RV_March.w, opaqueAir/max(airRate,1e-10));
                float visibleAlpha = 0;
                float distSum = 0.0, distWeight = 0.0;
                float cursor = startA;
                float wakeBegin=1e20,wakeEnd=-1;
                if(_RV_WakeCount>=2)
                    RaySphere(-_RV_WakeBounds.xyz,ray.dir,_RV_WakeBounds.w,wakeBegin,wakeEnd);
                // Three short ray intervals at most: bow, front and back
                // of one expanding pulse. Do not subdivide its empty centre.
                float2 bowSpan=float2(1e20,-1),pulseA=bowSpan,pulseB=bowSpan;
                UNITY_BRANCH if(_RV_Shocks.x>0)
                {
                    float3 mid=_RV_BowTip.xyz-4.5*_RV_BowFlow.w*_RV_BowFlow.xyz;
                    float radius=_RV_BowFlow.w*sqrt(87+81*_RV_Shocks.z*_RV_Shocks.z);
                    RaySphere(-mid,ray.dir,radius,bowSpan.x,bowSpan.y);
                }
                UNITY_BRANCH if(_RV_Shocks.y>0)
                {
                    float width=0.006+0.038*_RV_Front.w;
                    float inner=_RV_Front.w-4*width;
                    float2 roots;
                    if(RaySphere(-_RV_Front.xyz,ray.dir,_RV_Front.w+width,pulseA.x,pulseA.y)
                        && inner>0 && RaySphere(-_RV_Front.xyz,ray.dir,inner,roots.x,roots.y))
                    {
                        pulseB=float2(roots.y,pulseA.y);
                        pulseA.y=roots.x;
                    }
                }
                int wakeRefinements=20;
                float pressureChange=0;
                // Add samples only for a long path through cloud. The remaining
                // distance sets a coverage floor even on the last iteration.
                float stepBudget = steps * (1.0 + 0.5 * smoothstep(6.0, 24.0, span));
                int maxSteps = (int)ceil(stepBudget);
                // At the horizon the planet can hide the entire second stretch
                // between two adjacent rays. Give the first kilometre its own
                // spacing, independent of that stretch and of the span bonus.
                // These are part of the normal budget, not extra iterations.
                int localSteps = min(24, (int)(steps * (1.0/3.0)));
                float localWeight = 1.0 - smoothstep(0.0, 1.5, startA);
                // A 12 m near stride would grow past 27 km at one Earth radius.
                // Keep several vertical samples even on a nadir ray through a
                // thin deck. The remaining-step floor still bounds grazing work.
                float orbitalStride = span / max(1e-6, highOrbit * (8.0 - 2.0 * unresolved));
                // Invert a gently accelerating quadratic schedule over
                // the remaining path. A distant horizon must not force
                // kilometre-sized intervals through the nearest cumulus.
                float concentrate = _RV_NativeDeck * (1-highOrbit) *
                    smoothstep(0.012,0.078,span*_RV_Noise.x/stepBudget);
                // A long, grazing ray can acquire a second stretch of cloud
                // beyond the horizon. Grow steps geometrically, so that
                // adding that stretch cannot erase nearby billows.
                float liquid = _RV_ParcelRotation.z*(1-highOrbit);
                float geometric = liquid*smoothstep(0.004,0.015,lenA*_RV_Noise.x/stepBudget);
                // Use the outer exit on long rays even when the ocean
                // cuts them short. The opaque hit still stops integration.
                float grazing = smoothstep(2.0,5.0,lenA/thickness);
                float reachKm = lerp(span,max(span,min(t1,_RV_March.w)-startA),grazing);
                // Near the horizon the outer exit can shift by kilometres
                // between rows. Do not move every near sample with that exit.
                // Share a geometric schedule across the deck using the chord
                // from the tangent at cloud base to the outer shell. Cover
                // at least the whole visible path, even in very clear air.
                float tangentKm = sqrt(thickness*(rt+rb));
                float sharedReach = min(_RV_March.w,max(tangentKm,visibleEnd));
                float lockWeight = liquid*shallow*(1-smoothstep(0,1.5,startA/thickness));
                reachKm = lerp(reachKm,max(0,sharedReach-startA),lockWeight);
                float offset = 0.94+0.26*startA;
                float ratio = exp2(log2(1+reachKm/offset)/max(1,stepBudget-2))-1;
                jitterAmount *= 1-0.58*geometric*(1-nearWall);
                jitterAmount *= 1-0.39*nearWall;
                bool second = false;
                float fineStep = 0;
                int substeps = 0;
                int edgeBudget = 1;
                UNITY_LOOP for (int s = 0; s < maxSteps; s++)
                {
                    if (cursor >= endT - 1e-5) break;
                    if (!second && lenB > 0.0 && cursor >= clippedEndA - 1e-5)
                    {
                        cursor = startB;
                        bypass = through*hiddenFar;
                        through -= bypass;
                        if (through<=1e-5) break;
                        prevDensity = 0.0;
                        second = true;
                    }
                    // Check after jumping to a second bank. All following
                    // samples have exactly zero visibility at this point.
                    if (cursor >= visibleEnd) break;
                    float segmentEnd = second ? endT : clippedEndA;
                    float segmentLeft = segmentEnd - cursor;
                    bool hasFarSegment = !second && lenB > 0.0;
                    // Reserve one iteration for the far segment across the
                    // inner-shell gap, then distribute the shared budget.
                    float pathLeft = segmentLeft + (hasFarSegment ? lenB : 0.0);
                    float remainingSteps = max(1.0, stepBudget - s - (hasFarSegment ? 1.0 : 0.0));
                    float nominal = nearStep * (1.0 + cursor / growKm);
                    // Change stride continuously as extinction builds. Avoid
                    // classifying the surface from a separate weather sample.
                    float stride = lerp(1.22, 0.72, smoothstep(0.002, 0.045, prevDensity))
                        + 0.52 * smoothstep(0.16, 0.42, prevDensity);
                    float progress = saturate(s / stepBudget);
                    float weight = (0.12+1.76*progress+0.88/stepBudget)/(1+0.88*progress);
                    float floorStep = pathLeft / remainingSteps * lerp(1,weight,concentrate);
                    float spacing = max(min(nominal * stride, orbitalStride),floorStep);
                    if (!second && s < localSteps && localWeight > 0.0)
                    {
                        float u = (s + 0.5) / localSteps;
                        float localStride = max(nominal * stride, nearStep + 0.15 * u * u);
                        spacing = lerp(spacing, min(spacing, localStride), localWeight);
                    }
                    // Advance in camera distance across an empty gap too.
                    // An interval is clipped at either shell exit below.
                    float growth = (offset+cursor-startA)*ratio;
                    spacing = lerp(spacing,max(growth,nominal*stride),geometric);
                    spacing = max(spacing,geometric*saturate(2-remainingSteps)*pathLeft);
                    // Treat a second shell crossing independently. Do not let
                    // an opaque front turn a visible hole into missing sky.
                    float hidden = (second || bypass>0) ? hiddenFar : 0;
                    float obscured = ObscuredLoss(through,hidden);
                    float embedded = EmbeddedLoss(startA,cursor-startA,through,prevDensity);
                    float loss = max(obscured,embedded);
                    // Use the actual, longer dt for extinction and moments.
                    // Keep local lights, wake refinement and the entry edge intact.
                    bool nearLight = cursor < _RV_LampWindow.y && cursor+spacing*2.5 > _RV_LampWindow.x;
                    if (!nearLight && (cursor>=wakeEnd || cursor+spacing*2.5<=wakeBegin))
                        spacing *= rcp(max(0.40,1-loss));
                    bool refining = substeps > 0;
                    if (refining)
                    {
                        // Ease back to the normal stride behind the lit skin.
                        spacing = lerp(spacing, fineStep, smoothstep(0.0, 5.0, (float)substeps));
                        substeps--;
                    }
                    float lo = cursor;
                    float hi = min(segmentEnd, cursor + spacing);
                    cursor = hi;
                    // Preserve the regular march outside the short trail.
                    if(wakeRefinements>0 && hi>wakeBegin && lo<wakeEnd && hi-lo>0.041)
                    {
                        float refinement = clamp(lo * _RA_March.z * 1.5, 0.035, 0.18);
                        float split=max(lo,wakeBegin)+refinement;
                        if(split<hi-0.01)
                        {
                            hi=cursor=split;
                            s--;
                            wakeRefinements--;
                        }
                    }
                    float dt = hi - lo;
                    if (dt <= 0.0) continue;
                    float samplePhase = 0.5 + jitterAmount * (phaseOffset - 0.5);
                    float t = lerp(lo, hi, samplePhase);

                    float3 p = originL + dirL * t;
                    float r = length(p);
                    // The ray covers a whole reduced-buffer texel. Preserve
                    // the near detail and filter progressively at distance.
                    float footprint = t * _RA_March.z;
                    // PixelAngle already includes the buffer divisor. Keep a
                    // small extra margin at distance without blurring nearby cells.
                    footprint *= lerp(1.0,sqrt(max(1.0,_RV_Light.z)),smoothstep(0.002,0.038,footprint*_RV_Noise.x) *
                        (1 - 0.72*_RV_NativeDeck));
                    // Keep density filtering continuous across the wake bound.
                    // Local substeps resolve the displacement without resampling finer noise.
                    // Coarsen the integration intervals under a manual work
                    // limit without mip-filtering the weather a second time.
                    // The projected footprint remains the anti-aliasing floor.
                    // A wake refinement or a clipped shell end can be much
                    // shorter than the proposed stride, even beside the eye.
                    float closeDeck = _RV_NativeDeck*(1-smoothstep(6,24,t));
                    float filterSpacing = dt * _RV_Step.w * (1-0.32*closeDeck);
                    float2 fade = NoiseVisibility(max(footprint, filterSpacing * 0.46));

                    float3 relative = ray.dir * t;
                    float2 wake=0;
                    if(t>wakeBegin && t<wakeEnd && _RV_WakeCount>=2)
                    {
                        float3 shift;
                        wake=WakeAt(relative,shift);
                        p+=mul(toLayer,shift);
                        r=length(p);
                    }
                    float3 sourceP=p;
                    float sourceR=r, terrainLight;
                    float cover=TerrainColumn(relative,sourceP,sourceR,true,terrainLight);
                    UNITY_BRANCH if(cover<=0) { prevDensity=0; continue; }
                    float tower;
                    float density = ViewDensity(sourceP, sourceR, max(footprint, 0.44 * filterSpacing), fade, detailed && fade.y > 0.0, max(footprint, filterSpacing * 0.082), dt, dirL,tower);
                    if(wake.x+wake.y>0)
                    {
                        density *= (1-0.985*wake.x)*(1+0.81*wake.y);
                        if(wake.y>0.015)
                        {
                            float height=saturate((r-rb)/thickness);
                            float humidity=LayerCoverage(p/r,footprint/r);
                            float mist=0.63*wake.y*(1-wake.x)*smoothstep(0.22,0.61,humidity);
                            density+=mist*smoothstep(0.0,0.17,height)*(1-smoothstep(0.58,0.83,height));
                        }
                    }
                    // Place a short, continuous fine march across the first
                    // dense interface. Start at the last empty sample so an
                    // edge between the two coarse samples is included. These
                    // samples come out of the existing march budget.
                    UNITY_BRANCH if(!refining && edgeBudget>0 && nearTop>0.01 && prevDensity<0.012 && density>=0.012 &&
                        dt*sigma>0.09 && s+14<maxSteps && dt>nearStep*1.1 && wake.x+wake.y==0)
                    {
                        float back = prevDensity<=0 && through>0.999 && !second ? dt*(1.0-samplePhase) : 0;
                        cursor=max(startA,lo-back);
                        fineStep=dt*lerp(0.86,0.32,smoothstep(0.01,0.62,nearTop));
                        // Avoid a coarse staircase when crossing the rim at
                        // 20-60 km. Reallocate from the same sample budget.
                        fineStep=lerp(fineStep,min(fineStep,0.22*_RV_Storm.z),nearWall);
                        substeps=12;
                        edgeBudget--;
                        continue;
                    }
                    density*=cover;
                    prevDensity = density;
                    if (density <= 0.0) continue;
                    float compressedFraction=0;
                    UNITY_BRANCH if(_RV_Shocks.x+_RV_Shocks.y>0)
                    {
                        float2 integral=0;
                        if(hi>bowSpan.x && lo<bowSpan.y)
                            integral+=PressureIntegral(ray.dir,float2(max(lo,bowSpan.x),min(hi,bowSpan.y)),true);
                        if(hi>pulseA.x && lo<pulseA.y)
                            integral+=PressureIntegral(ray.dir,float2(max(lo,pulseA.x),min(hi,pulseA.y)),false);
                        if(hi>pulseB.x && lo<pulseB.y)
                            integral+=PressureIntegral(ray.dir,float2(max(lo,pulseB.x),min(hi,pulseB.y)),false);
                        float2 fraction=integral/dt;
                        density*=max(0.2,1+fraction.x);
                        compressedFraction=fraction.y;
                        pressureChange=max(pressureChange,abs(fraction.x)+fraction.y);
                    }
                    // Towards the sun: how much cloud the light had to cross to get here.
                    float depth = 0.0;
                    // Resolve the first lobe, then grow the intervals to sample
                    // the other billows and neighbouring cloud at low sun.
                    float reach = clamp(0.074 / _RV_Noise.y, thickness * 0.012, thickness * 0.042);
                    reach = lerp(reach,thickness*0.13,orbit);
                    float sunExit=0;
                    float along = 0.0;
                    float horizon = dot(p,sunL)/r;
                    float tauStep=density*sigma*dt;
                    float w=through*(1-exp(-tauStep));
                    if (w < 0.00001) continue;
                    float sunlight = PlanetShadow(r, horizon);
                    float occlusion = sunlight > 0.0
                        ? UpperLight(ray.origin + relative,footprint) * terrainLight : 0.0;
                    UNITY_BRANCH if(_RV_AircraftCount>0 && occlusion>0)
                        occlusion*=AircraftLight(relative,footprint);
                    float overhead=_RV_NativeDeck*smoothstep(-0.05,0.36,-dot(dirL,p)/r);
                    float remaining=w*occlusion*sunlight;
                    float facing=0;
                    // Early out for night, terrain, opaque decks and negligible
                    // contributions, even if the selected light budget is high.
                    // We are inside the outer shell. Only its positive root
                    // matters. Use the factored difference for thin layers.
                    if(remaining>0.0004)
                    {
                        float projected = horizon*r;
                        sunExit = sqrt(max(0.0, projected*projected+(rt-r)*(rt+r))) - projected;
                    }
                    // Distant grazing cloud is already filtered by footprint;
                    // spending the full light budget there is not resolved.
                    // Use one coarse tail probe for resolved, partially
                    // illuminated turrets at high quality only.
                    // Collapse the last interval into the weather tail continuously.
                    // A binary third tap draws a ring at a fixed projected distance.
                    float thirdSpan = _RV_Morphology > 0.5 && _RV_Morphology < 1.5
                        ? (1.0 - smoothstep(0.025,0.038,footprint * _RV_Noise.x)) *
                          (1.0 - smoothstep(0.35,0.45,density)) : 0.0;
                    thirdSpan=max(thirdSpan,overhead*(1-smoothstep(0.045,0.21,footprint*_RV_Noise.x)));
                    int lightBudget = min(lightSteps, thirdSpan > 0.0 ? 3 : 2);
                    UNITY_LOOP for (int k = 0; k < lightBudget; k++)
                    {
                        // Stop by remaining radiance, taper the last interval
                        // instead of changing shadow depth by a whole sample.
                        float budget=remaining*exp(-depth*sigma*1.15);
                        if (along >= sunExit || depth*sigma > 4.3 || budget<0.00025) break;
                        float span = min(sunExit-along,reach);
                        if (k == 2) span *= thirdSpan;
                        float3 q = p + sunL * (along + span*0.52);
                        float lightSpan = max(span*0.46, _RV_Morphology > 0 ? footprint * 1.7 : 0);
                        float qr = length(q);
                        float localCover=TerrainProbe(relative+_RA_SunDir.xyz*(along+span*.52),q,qr);
                        float blocker;
                        UNITY_BRANCH if(localCover<=0) blocker=0;
                        else if (k > 0 && _RV_Morphology > 0.5 && _RV_Morphology < 1.5 &&
                                 !(k==1 && _RV_NativeDeck>0 && lightSteps>=4 && lightSpan*_RV_Noise.x<0.045))
                            blocker = BroadSolarDensity(q, qr, lightSpan);
                        else
                        {
                            float2 lightFade = NoiseVisibility(lightSpan);
                            blocker = Density(q, qr, lightSpan, lightFade,
                                detailed && k == 0 && lightFade.y > 0 && lightSpan*_RV_Noise.y < 0.085, 0.0,
                                nearTop*min(span*0.64,thickness*0.042),sunL);
                        }
                        blocker*=localCover;
                        // Estimate the sun-facing density gradient using the two
                        // nearest shadow samples, without extra normal probes.
                        float reliefWeight = _RV_Morphology > 0.5 && _RV_Morphology < 1.5
                            ? (k == 0 ? 0.82 : 0.18) : (k == 0 ? 0.58 : 0.42);
                        if (k < 2) facing += (density - blocker) * reliefWeight;
                        depth += blocker * span * smoothstep(0.00025,0.0012,budget);
                        along += span;
                        reach *= lightGrowth;
                    }
                    // Distant cloud columns can shade this cloud even
                    // beyond the short, fully detailed shadow march.
                    if (remaining>0.0005 && depth*sigma<2.8 && sunExit>along+0.4)
                    {
                        // Limit the cone to nearby weather at grazing angles.
                        // One midpoint all the way to the horizon skips neighbours.
                        float tail=min(sunExit-along,thickness*3.5);
                        float3 farPoint=p+sunL*(along+tail*0.31);
                        float farR=length(farPoint);
                        float tailWeight=TerrainProbe(relative+_RA_SunDir.xyz*(along+tail*.31),farPoint,farR);
                        // The additional ray headroom belongs to storm towers only.
                        // Never stretch the background deck over their tops.
                        float farHeight=saturate((farR-_RV_Shell.x)/(_RV_Shell.y-_RV_Shell.x)*(1+_RV_Crown));
                        float2 field=LayerWeather(farPoint/farR,tail*0.11/r);
                        float coverage=field.x;
                        float ceiling=_RV_Morphology>0 ? 0.28+0.43*smoothstep(0.14,0.87,field.y)+0.28*coverage
                            : lerp(_RV_Noise.w,0.85,coverage);
                        float tailCover = tailWeight*smoothstep(.28,.88,coverage);
                        // A short cumulus cluster leaves open sky beside it.
                        // Avoid projecting the taller storm profile through
                        // every gap in a broken liquid deck.
                        tailCover *= 1-liquid*0.68*(1-smoothstep(0.68,0.94,field.y));
                        depth+=min(tail,thickness*1.8)*tailCover*
                            smoothstep(0.03,0.19,farHeight)*(1-smoothstep(ceiling*0.55,ceiling,farHeight))*
                            0.41*smoothstep(0.4,1.2,tail)*smoothstep(0.0005,0.004,remaining)*
                            (1-smoothstep(1.55,2.8,depth*sigma));
                    }
                    depth *= sigma * (1.68+0.86*overhead);

                    // Light scattered once, plus a few rounds standing in for light scattered many times:
                    // each round sees a thinner cloud and scatters more evenly.
                    float3 attenuation = exp(-depth * float3(1.14, 0.71, 0.36));
                    float direct = dot(phase, attenuation);
                    // Keep small density peaks from flashing as separate
                    // highlights in low, forward-scattered sunlight.
                    float relief = _RV_Morphology > 0 ? lerp(0.42, 0.78, smoothstep(0.02, 0.28, horizon)) : 1.18;
                    float facingGain = clamp(0.94 + relief*facing*(1-0.54*nearTop),0.33,1.86);
                    direct *= facingGain;

                    float h = saturate((r - _RV_Shell.x) / (_RV_Shell.y-_RV_Shell.x));
                    float muSun = horizon;
                    float3 sun = sunlight > 0.0 ? TransmittanceToTop(r, muSun) * sunlight : 0.0;
                    float3 sky = skyTint * smoothstep(-0.2, 0.3, muSun) * CloudTwilight(r, muSun) * (0.35 + 0.65 * h);

                    float fill=exp(-0.38*depth);
                    float skylight=exp(-density*1.44*(1.17-h));
                    float3 indirect=sky*(0.020*_RV_Light.y)*(0.28+0.82*skylight)*(0.56+0.56*fill);
                    float duskSide = (1-smoothstep(0.03,0.21,muSun)) * smoothstep(-0.14,0.012,muSun);
                    indirect *= lerp(1,float3(0.84,0.93,1.08),duskSide * (1-h));
                    indirect+=sun*(0.0048*fill*occlusion)*(0.26+0.74*density);
                    float3 source = sun * occlusion * (direct * _RV_Light.x) + indirect;
                    // Neutral bright caps, cooler shaded bases. Thin sunward
                    // rims scatter extra light at grazing incidence only.
                    if (_RV_NativeDeck > 0)
                    {
                        // Compare a sun-facing lobe with its own lee, including
                        // at the crown where a nearly white cap used to clip.
                        // Direct light is directional; skylight still reaches
                        // hollow areas and is noticeably cooler than sunlight.
                        float rim=smoothstep(-0.29,0.34,facing);
                        float shade=(1-exp(-0.92*depth))*(0.95-0.4*rim);
                        float capLight=lerp(0.82,1.06,rim)*(1-0.17*shade);
                        float3 cool=lerp(float3(1,1,1),float3(0.88,0.94,1.02),shade);
                        source*=lerp(float3(1,1,1),cool*capLight,overhead);
                        float exposed = exp(-depth*0.84);
                        float baseShade = (1-smoothstep(0.05,0.43,h))*(1-exposed);
                        source *= lerp(float3(1,1,1), float3(0.73,0.81,0.92),baseShade);
                        // Bright, nearly neutral droplets where the sunward
                        // path is short. Retain the blue bounce in cavities,
                        // twilight colour and the original shadow visibility.
                        float daylight = smoothstep(0.06,0.54,muSun);
                        float litFace = daylight * exp(-depth*0.60) * occlusion;
                        // Soft skylight reaches shaded flanks via neighbouring
                        // droplets. It vanishes in the lower, dense interior.
                        float3 diffuseSky = lerp(sky,sky.ggg,0.38);
                        float bounce = (0.32+0.68*skylight) * (0.014+0.021*(1-exposed));
                        source += diffuseSky * (bounce*daylight*_RV_Light.y);
                        // Neighbouring droplets return a neutral component
                        // to the lee even when the nearest direct beam is cut.
                        source += sun * (0.008*daylight*shade*(0.28+0.72*h));
                        // Inside a sunlit eyewall the first few hundred metres
                        // are filled with multiply scattered, almost white light.
                        float mist = nearWall*(1-smoothstep(0.25,3.8,t/_RV_Storm.z))*
                            smoothstep(0.16,0.60,density);
                        source += sun*(0.038*mist*daylight*occlusion);
                        float white = dot(source,float3(0.2126,0.7152,0.0722));
                        float headroom = rcp(1+white*2.2);
                        source += litFace * ((1.01+0.14*closeDeck)*headroom*source*(0.70+0.30*rim)
                            + 0.68*(white-source));
                        float silver = smoothstep(0.46,0.99,cosTheta) * exposed;
                        source += sun*occlusion*(0.012*silver*saturate(1-density)*saturate(0.5+facing));
                    }
                    UNITY_BRANCH if (gloryVisible)
                        source += sun * occlusion * glory * (0.46 * smoothstep(0.08,0.32,muSun) *
                            phase.x * attenuation.x * facingGain * _RV_Light.x);
                    UNITY_BRANCH if (solarHalo)
                        source += sun * occlusion * haloPhase * (attenuation.x * _RV_Light.x);
                    source *= _RA_Sun.rgb;
                    // A lifted ray ceiling must not dim the exposed top. Use
                    // the actual tower column, never a whole ray or planet.
                    if (tower > 0)
                    {
                        float sunlit = smoothstep(0.06,0.42,muSun)*occlusion;
                        float exposure = tower*sunlit*(0.42+0.58*exp(-depth*0.52));
                        source = CycloneWhite(source,exposure);
                    }
                    // Below a few percent contrast, distant banks are
                    // indistinguishable from the air already integrated in
                    // the composite. They cannot mask a nearer cloud.
                    float airDepth = t*airRate;
                    float visibility = 1-smoothstep(1.1,opaqueAir,airDepth);
                    // Keep only the existing once-scattered beam. Ambient, glory
                    // and multiple scattering must not generate a corona.
                    UNITY_BRANCH if (sunCorona)
                        coronaLight += visibility * sun * occlusion * _RA_Sun.rgb *
                            (w * phase.x * attenuation.x * facingGain * _RV_Light.x);
                    UNITY_BRANCH if (moonPhase > 0)
                    {
                        float moonUp = dot(ray.origin+relative,_RA_Reflector.xyz)/r;
                        float3 moonLight = _RA_Reflected.rgb * (moonPhase*smoothstep(-0.07,0.42,moonUp)*
                            (0.29+0.71*exp(-density*1.25)));
                        source += moonLight;
                        UNITY_BRANCH if (moonCorona) coronaLight += visibility * w * moonLight;
                    }
                    float compressed=wake.y*(1-wake.x);
                    source*=1+0.54*compressed+1.15*compressedFraction;
                    source+=compressed*(0.0036*sky+sun*(0.0028*occlusion));


                    through -= w;
                    // Integrate the small opaque tail with local illumination.
                    // The untraced portion contributes at most 1.6% at the
                    // strongest setting. Fold it into the last optical sample.
                    float cutoff = 0.006 + 0.016*obscured;
                    if (through < cutoff) w += through;
                    float contribution = visibility*w;
                    UNITY_BRANCH if (lo < _RV_LampWindow.y && hi > _RV_LampWindow.x)
                        source += AircraftScatter(ray.dir, lo, hi);
                    light += source*contribution;
                    visibleAlpha += contribution;
                    float moment = contribution / (1+airDepth*airDepth);
                    distSum += t*moment;
                    distWeight += moment;
                    if (through < cutoff) break;
                }

                if (distWeight <= 1e-5) discard;
                through = saturate(1-visibleAlpha);
                // Restore the premultiplied moment convention used by
                // temporal reprojection, filtering and the depth test.
                distSum *= visibleAlpha/distWeight;
                distWeight = visibleAlpha;

                UNITY_BRANCH if (icePillars && moonPhase > 0 && dot(ray.dir, _RA_Reflector.xyz) > 0.956)
                {
                    float3 crystal = ray.origin + (distSum / distWeight) * ray.dir;
                    float radius = length(crystal);
                    light += (0.43 * distWeight) * LunarPillar(ray.dir, crystal / radius, radius, _RA_March.z);
                }
                UNITY_BRANCH if (halo && moonPhase > 0 && InIceHalo(dot(ray.dir, _RA_Reflector.xyz)))
                {
                    float3 crystal = ray.origin + (distSum / distWeight) * ray.dir;
                    float radius = length(crystal);
                    light += (0.23 * distWeight * through) * LunarIceHalo(ray.dir, crystal / radius, radius, _RA_March.z);
                }
                UNITY_BRANCH if ((sunCorona || moonCorona) && through > 0)
                {
                    float cosine = sunCorona ? cosTheta : dot(ray.dir, _RA_Reflector.xyz);
                    float disc = sunCorona ? _RA_SunDir.w : _RA_Reflector.w;
                    light += coronaLight * ((sunCorona ? 0.52 : 0.42) * through) *
                        CloudCorona(cosine, disc, _RA_March.z);
                }
                MarchOutput o;
                UNITY_BRANCH if (_CityMode.x+_CityMode.y>0)
                {
                    float distanceKm = distSum/distWeight;
                    float3 litPoint = ray.origin + ray.dir*distanceKm;
                    float radial = length(litPoint);
                    light += distWeight * CityBounce(litPoint/max(radial,0.001),radial-_RA_Radii.x,
                        ray.dir,distanceKm*_RA_March.z,distWeight);
                }
                o.light = float4(CloudHighlights(light * _RV_Tint.rgb), through);
                if (_RV_Temporal.x > 0.5)
                {
                    float3 rel = ray.dir * (distSum / distWeight);
                    float4 clipPos = mul(_RV_Previous, float4(rel, 1));
                    float2 prev = clipPos.xy / max(clipPos.w, 1e-5);
                    if (clipPos.w > 0 && max(abs(prev.x),abs(prev.y)) < 0.998)
                    {
                        prev.y *= _ProjectionParams.x * _RA_Flip.x;
                        #if UNITY_UV_STARTS_AT_TOP
                            prev.y = -prev.y;
                        #endif
                        prev = prev * 0.5 + 0.5;
                        // Suppress round-off drift in a stationary view without pinning real motion.
                        if (all(abs(prev-i.uv)*_RV_NativeSize.xy < 0.005)) prev=i.uv;
                        float2 m = tex2Dlod(_RV_LastMoments,float4(prev,0,0)).rg;
                        float expected = length(rel + _RV_CameraDelta);
                        float error = abs(m.x / max(m.y, 1e-4) - expected);
                        float4 old = tex2Dlod(_RV_LastLight,float4(prev,0,0));
                        float trust = smoothstep(0.0001,0.01,min(m.y,distWeight)) *
                            (1.0 - smoothstep(0.018,0.095,error / max(expected,0.6))) *
                                      (1.0 - smoothstep(0.03,0.24,abs(old.a-through)));
                        // A single mean depth is less representative when
                        // multiple billows move across one another in parallax.
                        float3 lateral = cross(_RV_CameraDelta,ray.dir);
                        float travel = dot(lateral,lateral)/max(0.01,expected*expected);
                        trust *= 1.0 - 0.78*smoothstep(0.000002,0.00014,travel);
                        trust*=wakeEnd>0 ? 0.18 : lerp(1,0.18,saturate(pressureChange*8));
                        float4 range = 0.28 * o.light + float4(0.005,0.005,0.005,0.1);
                        o.light = lerp(o.light,clamp(old,o.light-range,o.light+range),_RV_Temporal.y*trust);
                    }
                }
                // Evaluate after history blending so the first stroke is
                // not suppressed. Use the visible optical centroid, not a
                // ground projection which could light a foreground ridge.
                UNITY_BRANCH if (_RL_Cells.x>0)
                {
                    float depth=distSum/distWeight;
                    float3 n=normalize(originL+dirL*depth);
                    float footprint=depth*_RA_March.z/(_RV_Shell.x*max(0.08,abs(dot(n,dirL))));
                    float pulse=LightningPulse(n,footprint);
                    UNITY_BRANCH if (pulse>0.0002)
                    {
                        float2 sky=LayerWeather(n,footprint);
                        float3 flashPoint=originL+dirL*depth;
                        float height=saturate((length(flashPoint)-_RV_Shell.x)/(_RV_Shell.y-_RV_Shell.x));
                        float shielding=1;
                        UNITY_BRANCH if (_RL_Stroke.w>0)
                        {
                            float billow=tex3Dlod(_RV_ShapeTex,float4(flashPoint*_RV_Noise.x*.62+_RV_Offset.xyz,1)).r;
                            shielding=exp2(-2.2*abs(height-0.54))*lerp(.19,1.3,smoothstep(.13,.79,billow));
                        }
                        o.light.rgb+=distWeight*shielding*LightningRadiance(pulse,sky,dot(n,sunL));
                    }
                }
                // Keep the current ray's centroid but weight it by the resolved opacity.
                // Interpolating yesterday's alpha with today's unfiltered moments can
                // otherwise move the entire footprint across a foreground depth.
                float opacity = saturate(1.0-o.light.a);
                o.distance = float4(distSum*(opacity/distWeight),opacity,0.0,o.light.a);
                return o;
            }
            ENDCG
        }

        Pass
        {
            Name "Composite"
            ZTest LEqual
            Blend One SrcAlpha, Zero One

            CGPROGRAM
            #pragma vertex PlanetCompositeVert
            #pragma fragment Frag

            float4 Frag(FullscreenVaryings i) : SV_Target
            {
                PlanetRay ray = BuildPlanetRay(i);
                if (BehindBody(ray.worldDir)) discard;
                if (!ray.geometry && _RA_Flags.y < 0.5) discard;
                float distance;
                float4 c = SampleCloudBuffers(i.uv, ray, distance);
                float shadow = VolumeGroundShadow(ray);
                if (c.a > 0.999 && shadow > 0.999) discard;
                float3 radiance = c.rgb;
                float3 color = _RA_Flags.w > 0.5 ? radiance * _RA_Sun.a * 0.1 : Tonemap(radiance);
                float keep = _RA_Flags.z > 0.5 ? pow(c.a * shadow, 1.0 / 2.2) : c.a * shadow;
                return float4(LinearToTarget(color), keep);
            }
            ENDCG
        }
        Pass
        {
            Name "SolarTransmittance"
            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment Frag
            float4 Frag(FullscreenVaryings i) : SV_Target
            {
                float3 right, up;
                SolarAxes(right, up);
                float3 p = _RA_CamPos.xyz + SolarSpan() * ((i.uv.x - 0.5) * right + (i.uv.y - 0.5) * up);
                float a, entry, exit;
                float rb;
                float rt = StormRayBounds(p,_RA_SunDir.xyz,rb);
                if (!RaySphere(p, _RA_SunDir.xyz, rb, a, entry)) return 1.0;
                if (!RaySphere(p, _RA_SunDir.xyz, rt, a, exit)) return 1.0;
                float3 start = mul((float3x3)_RV_WorldToLayer, p + entry * _RA_SunDir.xyz);
                float3 sun = mul((float3x3)_RV_WorldToLayer, _RA_SunDir.xyz);
                float fullTaps = clamp(ceil((exit - entry) * _RV_Noise.x * 32.0), 16.0, 40.0);
                int taps = (int)max(8.0, floor(fullTaps * _RV_Step.w + 0.5));
                float dt = (exit - entry) / taps;
                float depth = 0;
                UNITY_LOOP for (int k = 0; k < taps; k++)
                {
                    float3 q = start + sun * ((k + 0.5) * dt);
                    float radiusHere = length(q);
                    float weight=TerrainProbe(p-_RA_CamPos.xyz+_RA_SunDir.xyz*(entry+(k+.5)*dt),q,radiusHere);
                    if(weight<=0) continue;
                    float d = weight*Density(q, radiusHere, SolarSpan() / 400.0, float2(1, 0), false, 0.0);
                    depth += d * dt;
                    if (depth * _RV_Shell.w > 6.0) break;
                }
                return exp(-depth * _RV_Shell.w);
            }
            ENDCG
        }
        Pass
        {
            Name "SunOcclusion"
            // Same contract as the flat-cloud pass: multiply the star's remaining light.
            Blend Zero SrcColor, Zero One
            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment FragOcclusion

            float _RS_RangeKm;
            float4 _RS_Dir;

            float4 FragOcclusion(FullscreenVaryings i) : SV_Target
            {
                float3 o = _RA_CamPos.xyz;
                float ro = length(o);
                float minR = _RA_Radii.x + 0.0005;
                if (ro < minR)
                {
                    o = ro > 1e-6 ? o * (minR / ro) : float3(0.0, minR, 0.0);
                    ro = minR;
                }

                float3 sd = normalize(mul((float3x3)_RA_AtmosphereFrame, _RS_Dir.xyz));
                float3 right = normalize(cross(sd, abs(sd.y) < 0.99 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0)));
                float3 up = cross(right, sd);
                float2 j = (i.positionCS.xy * 0.5 - 0.5) * 2.4;
                float3 dir = normalize(sd + (right * j.x + up * j.y) * _RS_Dir.w);
                if (_RS_RangeKm <= 0 && BehindBody(dir)) return 0.0;

                float rb;
                float rt = StormRayBounds(o,dir,rb);
                float t0, t1, b0, b1;
                if (!RaySphere(o, dir, rt, t0, t1) || t1 <= 0.0) return 1.0;
                float startA = max(t0, 0.0), endA = t1;
                float startB = 0.0, endB = -1.0;
                if (RaySphere(o, dir, rb, b0, b1) && b1 > 0.0)
                {
                    if (b0 > 0.0) { endA = b0; startB = b1; endB = t1; }
                    else startA = b1;
                }
                float g0, g1;
                if (RaySphere(o, dir, _RA_Radii.x, g0, g1) && g0 > 0.0)
                {
                    endA = min(endA, g0);
                    endB = min(endB, g0);
                }
                if (_RS_RangeKm > 0)
                {
                    endA = min(endA, _RS_RangeKm);
                    endB = min(endB, _RS_RangeKm);
                }
                // Both disjoint shell intervals must be nonnegative, including
                // when the ray ends before the first entry.
                float spanA = max(endA - startA, 0.0);
                float span = spanA + max(endB - startB, 0.0);
                if (span <= 0.0) return 1.0;

                float3x3 toLayer = (float3x3)_RV_WorldToLayer;
                float3 originL = mul(toLayer, o);
                float3 dirL = mul(toLayer, dir);
                int taps = (int)clamp(ceil(span * _RV_Noise.x * 18.0), 12.0, 36.0);
                float dt = span / taps;
                float depth = 0.0;
                UNITY_LOOP for (int k = 0; k < taps; k++)
                {
                    float along = (k + 0.5) * dt;
                    float t = along < spanA ? startA + along : startB + (along - spanA);
                    float3 q = originL + dirL * t;
                    float footprint = t * max(_RS_Dir.w, _RA_March.z);
                    float radiusHere = length(q);
                    float weight=TerrainProbe(dir*t,q,radiusHere);
                    if(weight<=0) continue;
                    float d = weight*Density(q, radiusHere, footprint, float2(1, 0), false, footprint);
                    depth += d * dt;
                    if (depth * _RV_Shell.w > 6.0) break;
                }
                float through = lerp(1.0, exp(-depth * _RV_Shell.w), _RV_Weight);
                return float4(through, through, through, 1.0);
            }
            ENDCG
        }

        Pass
        {
            Name "NativeResolve"
            Blend Off
            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment ResolveNative

            struct NativeOutput
            {
                float4 light : SV_Target0;
                float2 moments : SV_Target1;
            };

            NativeOutput ResolveNative(FullscreenVaryings i)
            {
                float2 grid = _RV_Grid.zw;
                float2 uv = i.uv - _RV_Grid.xy;
                float2 cell = uv * _RV_NativeSize.xy / grid;
                bool updated = all(abs(frac(cell) - 0.5) * grid < 0.25);
                NativeOutput o;
                // Clamp to actual sample centres on the outermost partial footprint.
                float2 inset = 0.5 * grid * _RV_NativeSize.zw;
                uv = clamp(uv, inset, 1 - inset);
                o.light = tex2Dlod(_RV_Buffer0,float4(uv,0,0));
                o.moments = tex2Dlod(_RV_Buffer1,float4(uv,0,0)).rg;
                if (updated) return o;

                PlanetRay ray = BuildPlanetRay(i);
                float d = o.moments.x / max(o.moments.y,1e-5);
                // Reproject using the local optical centroid, at infinity in clear sky.
                float4 clip = mul(_RV_Previous, float4(ray.worldDir, d>0.001 ? rcp(max(d,0.001)) : 0));
                float2 prev = clip.xy / max(clip.w,1e-5);
                prev.y *= _ProjectionParams.x * _RA_Flip.x;
                #if UNITY_UV_STARTS_AT_TOP
                    prev.y = -prev.y;
                #endif
                prev = prev * 0.5 + 0.5;
                if (clip.w <= 0 || any(prev < 0) || any(prev > 1)) return o;
                // Keep stationary pixels texel-exact across many ping-pong frames.
                if (all(abs(prev-i.uv) * _RV_NativeSize.xy < 0.005)) prev=i.uv;
                float4 old = tex2Dlod(_RV_LastLight,float4(prev,0,0));
                float2 m = tex2Dlod(_RV_LastMoments,float4(prev,0,0)).rg;
                float depth = m.x / max(m.y,1e-5);
                float travel = dot(ray.worldDir,_RV_CameraDelta);
                float distance = max(0,depth-travel);
                // Large depth/opacity disagreements indicate new silhouettes.
                // Keep native detail on a still camera even at thin edges.
                float motion = saturate(length((prev-i.uv)*_RV_NativeSize.xy)*0.16 +
                    length(_RV_CameraDelta)*100 / max(0.1,d));
                float delta = abs(old.a-o.light.a);
                float reject = motion * smoothstep(0.10,0.50,delta);
                if (ray.surfaceT < distance && m.y>1e-5) reject = 1;
                if (ray.surfaceT < d && o.moments.y>1e-5)
                {
                    o.light=float4(0,0,0,1);
                    o.moments=0;
                }
                // A small contribution from the fresh grid tracks drifting
                // density between exact visits without blurring a static view.
                float fresh = saturate(reject + 0.06 * motion + 0.25 * smoothstep(0.45,0.95,delta));
                o.light=lerp(old,o.light,fresh);
                o.moments=lerp(float2(distance*m.y,m.y),o.moments,fresh);
                return o;
            }
            ENDCG
        }

        // Alternate the write mask. The other forecast remains resident,
        // including during the normal single-draw forecast rollover.
        Pass
        {
            Name "Forecast"
            ColorMask BA
            CGPROGRAM
            #pragma vertex FullscreenVert
            #pragma fragment BakeCoverage
            ENDCG
        }
    }
    Fallback Off
}
