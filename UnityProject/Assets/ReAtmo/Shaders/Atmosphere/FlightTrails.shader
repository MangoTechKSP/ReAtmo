Shader "ReAtmo/Environment/FlightTrails"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex TrailVertex
            #pragma fragment TrailPixel
            #include "UnityCG.cginc"
            #include "../Include/Fullscreen.hlsl"
            #include "../Include/AtmosphereCommon.hlsl"
            #include "../Include/PlanetRay.hlsl"

            #define TRAIL_CAPACITY 128
            float4 _RT_Start[TRAIL_CAPACITY], _RT_End[TRAIL_CAPACITY], _RT_Look[TRAIL_CAPACITY];
            float4 _RT_Params, _RT_Clip;
            float3 _RT_Light, _RT_WingNormal;
            float4x4 _RT_View, _RT_Projection;
            float _RT_Time;
            sampler2D _RV_Buffer0, _RV_Buffer1;

            struct TrailVaryings
            {
                float4 position : SV_POSITION;
                float2 screen : TEXCOORD0;
                nointerpolation uint span : TEXCOORD1;
            };

            // Test just the most likely separating plane. The projected midpoint
            // is a hint only. Certify the plane against the actual fragment rays.
            bool OutsideTrailRays(float3 a, float3 b, float3 viewSum, float radius)
            {
                float2 xy = mul(_RT_Projection,float4(viewSum,0)).xy;
                float3 side = abs(xy.x) > abs(xy.y) ? sign(xy.x)*_RT_Projection[0].xyz
                                                   : sign(xy.y)*_RT_Projection[1].xyz;
                float3 n = mul(1.002*_RT_Projection[3].xyz-side,(float3x3)_RT_View);
                float pad = 1e-5 + 1e-4*dot(abs(a)+abs(b),float3(1,1,1));
                if (max(dot(n,a),dot(n,b)) >= -(radius+pad)*length(n)) return false;

                // Before the two positive normalizations in Fullscreen.hlsl,
                // n dot ray is affine in screen.xy. Bound its minimum over
                // [-1,1]^2 and leave room for matrix and dot-product roundoff.
                float3 eyeN = mul(n,(float3x3)_RA_CamToWorld);
                float4 support = mul(float4(eyeN,0),_RA_InvProj);
                float3 bounds = mul(abs(n),abs((float3x3)_RA_CamToWorld));
                float4 scale = mul(float4(bounds,0),abs(_RA_InvProj));
                return support.w > abs(support.x)+abs(support.y)+1e-4*(scale.x+scale.y+scale.w);
            }

            TrailVaryings TrailVertex(uint vertex : SV_VertexID)
            {
                TrailVaryings o;
                o.span = vertex / 6;
                uint v = vertex % 6;
                float2 corner = float2((v == 1 || v == 2 || v == 4), (v == 2 || v == 4 || v == 5));
                float4 a = _RT_Start[o.span], b = _RT_End[o.span];
                float3 av = mul((float3x3)_RT_View, a.xyz), bv = mul((float3x3)_RT_View, b.xyz);
                float radius = max(a.w, b.w);
                // Give a distant vortex enough screen support to integrate a
                // subpixel filament. The fragment pass conserves its line energy.
                if (_RT_Look[o.span].y > 0.5)
                    radius = max(radius, max(length(a.xyz),length(b.xyz))*_RA_March.z*0.88);
                radius *= 1.6;
                float2 lower = -1;
                float2 upper = 1;
                if (-min(av.z,bv.z) + radius <= _RT_Clip.x ||
                    (_RT_Clip.y > 0 && -max(av.z,bv.z) - radius >= _RT_Clip.y)) lower = upper = 2;
                else if (max(av.z, bv.z) + radius < -0.0005)
                {
                    float4 projectedA = mul(_RT_Projection, float4(av, 0));
                    float4 projectedB = mul(_RT_Projection, float4(bv, 0));
                    float2 ca = projectedA.xy / projectedA.w, cb = projectedB.xy / projectedB.w;
                    float2 scale = float2(_RT_Projection._m00,_RT_Projection._m11);
                    float2 footprint = radius * (scale + max(abs(ca), abs(cb))) / (-max(av.z,bv.z) - radius);
                    lower = clamp(min(ca,cb) - footprint, -1, 1);
                    upper = clamp(max(ca,cb) + footprint, -1, 1);
                }
                else if (OutsideTrailRays(a.xyz,b.xyz,av+bv,radius)) lower = upper = 2;
                o.screen = lerp(lower, upper, corner);
                o.position = float4(o.screen.x, o.screen.y * _ProjectionParams.x * _RA_Flip.x, 0, 1);
                return o;
            }

            float4 TrailPixel(TrailVaryings input) : SV_Target
            {
                float4 a = _RT_Start[input.span], b = _RT_End[input.span], style = _RT_Look[input.span];
                float3 axis = b.xyz - a.xyz;
                float axisSq = max(dot(axis,axis), 1e-9);
                float3 eye = ViewDirection(input.screen);
                float3 ray = ViewToWorldDirection(eye);
                float spanDot = dot(axis,ray);
                float along = dot(a.xyz,ray);
                float perpendicularSq = max(0, axisSq - spanDot * spanDot);
                float fraction = saturate((along * spanDot - dot(a.xyz,axis)) / max(perpendicularSq, 1e-9));
                float3 nearest = a.xyz + axis * fraction;
                float axial = dot(nearest,ray);
                bool liquid = style.y > 1.5;
                bool sheet = style.y > 2.5;
                float pixelRadius = style.y > 0.5 ? max(0,axial)*_RA_March.z*0.88 : 0;
                float radius = max(a.w,b.w);
                radius = max(radius,pixelRadius);
                float3 radial = nearest - ray * max(0,axial);
                if (dot(radial,radial) > radius * radius * 2.56) discard;

                float2 uv = input.screen * 0.5 + 0.5;
                float eyeToRay = rcp(max(-eye.z,0.001));
                float surface = _RT_Clip.y > 0 ? _RT_Clip.y * eyeToRay : 1e10;
                if (_RT_Params.z > 0)
                {
                    float depth = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv);
                    surface = min(surface, SceneEyeDepth(depth) * _RT_Params.z * eyeToRay);
                }
                float projected = radius * 1.6 * sqrt(axisSq / max(perpendicularSq, 0.01 * axisSq));
                float start = max(_RT_Clip.x * eyeToRay,max(min(along,along + spanDot) - radius * 1.6, axial - projected));
                float end = min(surface,min(max(along,along + spanDot) + radius * 1.6, axial + projected));
                if (end <= start) discard;

                float cloudT = 1e10;
                float cloudTransmission = 1;
                if (_RT_Params.x > 0.5)
                {
                    float2 raster = uv;
                    raster.y = lerp(raster.y,1-raster.y,step(_ProjectionParams.x * _RA_Flip.x,0));
                #if UNITY_UV_STARTS_AT_TOP
                    raster.y = 1 - raster.y;
                #endif
                    float2 moments = tex2D(_RV_Buffer1,raster).rg;
                    if (moments.y > 1e-4)
                    {
                        cloudT = moments.x / moments.y;
                        cloudTransmission = lerp(1,tex2D(_RV_Buffer0,raster).a,_RT_Params.y);
                    }
                }

                int steps = _RT_Params.w > 0.75 ? 6 : 4;
                float dt = (end - start) / steps;
                float tau = 0, lightingTau = 0;
                float occluded = 0;
                UNITY_LOOP for (int j = 0; j < steps; j++)
                {
                    float distance = start + (0.5 + j) * dt;
                    float3 p = ray * distance;
                    float axialFraction = dot(p - a.xyz,axis) / axisSq;
                    float u = saturate(axialFraction);
                    float core = lerp(a.w,b.w,u);
                    float width = max(core,pixelRadius);
                    float invWidth = rcp(max(width,liquid ? 0.00002 : 0.0001));
                    float3 offset = (p - a.xyz - axis * axialFraction) * invWidth;
                    float beyond = abs(axialFraction-u) * sqrt(axisSq) * invWidth;
                    float shape;
                    float spanWeight = 1;
                    if (sheet)
                    {
                        // Flatten the cloud above the wing. Vary the curl in
                        // aircraft space so it stays attached as the camera pans.
                        float normal = dot(offset,_RT_WingNormal);
                        float lateral = dot(offset,cross(axis*rsqrt(axisSq),_RT_WingNormal));
                        // Double the temporal frequency and broaden the features
                        // 2.5x along the chord for 5x downstream speed. This keeps
                        // both fundamentals below 15 Hz at normal time scale.
                        float clock = frac(_RT_Time*0.25)*6.2831853;
                        float chord = u*0.4;
                        float roll = sin(11.5*chord + 3.7*lateral + style.w - clock*31);
                        float wisp = sin(21*chord - 6.1*lateral + 1.7*style.w - clock*53 + 0.65*roll);
                        float eddy = 0.68*roll + 0.32*wisp;
                        float downstream = smoothstep(0.02,0.55,u);
                        normal -= (0.06+0.10*downstream)*eddy;
                        shape = dot(offset,offset) + 3.1*normal*normal + 2.5*beyond*beyond
                              + downstream*(0.15*sin(8*lateral-2*eddy+style.w) - 0.19*eddy);
                    }
                    else if (liquid)
                    {
                        // A smooth dense centre spreads into a faint halo.
                        // Sharp end caps prevent beads where two spans meet.
                        shape = dot(offset,offset) + 20*beyond*beyond;
                    }
                    else
                    {
                        float bend = sin(dot(p,float3(21.8,36.3,26.8)) + style.w + 0.28 * _RT_Time);
                        float curl = sin(dot(offset,float3(3.1,2.7,5.6)) + bend);
                        shape = dot(offset,offset) + 0.26*curl;
                        if (style.y < 0.5)
                        {
                            // Adjacent solid smoke spans share one cross section.
                            // Complementary ramps avoid drawing two full round
                            // caps. Their difference also fades sub-radius spans.
                            float2 ends = float2(axialFraction,axialFraction-1)*sqrt(axisSq)*invWidth;
                            float2 ramp = smoothstep(-0.75,0.75,ends);
                            spanWeight = ramp.x-ramp.y;
                        }
                        else shape += 3.1*beyond*beyond;
                    }
                    float density = exp(-2.1 * max(0,shape)) * (1 - smoothstep(1.1,2.4,shape));
                    float raw = density * style.x * dt * invWidth * (style.y > 0.5 ? saturate(core*invWidth) : 1);
                    // Use the full cross section for self-shading. Splitting
                    // extinction across a joint must not lighten its centre.
                    lightingTau += raw;
                    raw *= spanWeight;
                    tau += raw;
                    // With no cloud the 1e10 sentinel rounds both edges to
                    // the same float. Centre first so the interval stays finite.
                    occluded += raw * smoothstep(-1.0,1.0,(distance-cloudT)*invWidth);
                }
                float coverage = 1 - exp(-tau);
                if (coverage < 0.001) discard;
                float visible = lerp(1,cloudTransmission,saturate(occluded / max(tau,1e-5)));

                float facing = dot(ray,_RT_Light);
                float3 planetPosition = _RA_CamPos.xyz + mul((float3x3)_RA_AtmosphereFrame,ray * (0.5 * (start + end)));
                float daylight = smoothstep(-0.06,0.12,dot(normalize(planetPosition),_RA_SunDir.xyz));
                float forward = 0.75 + 0.4 * saturate(facing) * saturate(facing);
                float budget = 0.49 + 0.51 * exp(-0.31 * lightingTau);
                float3 sun = _RA_Sun.rgb * (forward * daylight * budget);
                float3 air = float3(0.08,0.12,0.19) * daylight + _RA_Reflected.rgb * 0.3;
                float3 tint = lerp(float3(0.78,0.73,0.68),float3(0.94,0.97,1.0),saturate(style.y));
                float hot = (1 - saturate(style.y)) * exp(-2.3 * style.z) * 0.12;
                float3 lit = (sun * 0.9 + air) * tint + hot * float3(1.0,0.36,0.12);
                if (_RA_Flags.z > 0) lit = sqrt(max(0,lit));
                float alpha = coverage * visible;
                // If a cloud lies in front of a joint, split the attenuated
                // cross section in optical depth. Applying cloud transmission
                // separately to two alpha values leaves a bright seam.
                UNITY_BRANCH if (lightingTau > tau && visible < 0.9999)
                {
                    float through = lerp(1.0, exp(-lightingTau), visible);
                    alpha = 1.0 - pow(max(through,1e-7), tau / max(lightingTau,1e-5));
                }
                return float4(lit * alpha,alpha);
            }
            ENDCG
        }
        Pass
        {
            Name "AuroraArc"
            Blend One One
            ZTest LEqual
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex ArcVertex
            #pragma fragment ArcPixel
            #include "UnityCG.cginc"

            // Eye-space metres, one camera-facing strip per pair of hull contacts.
            // Also compare sampled depth when the camera colour target is detached.
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4 _AA_Eye[13], _AA_Params;
            struct ArcVaryings
            {
                float4 position : SV_POSITION;
                float4 screen : TEXCOORD0;
                float2 offsetDepth : TEXCOORD1;
            };

            ArcVaryings ArcVertex(uint vertex : SV_VertexID)
            {
                uint index=vertex/6, v=vertex%6;
                float3 a=_AA_Eye[index].xyz, b=_AA_Eye[index+1].xyz;
                float4 p=mul(UNITY_MATRIX_P,float4(a,1));
                float4 q=mul(UNITY_MATRIX_P,float4(b,1));
                float2 dir=(q.xy/max(0.001,q.w)-p.xy/max(0.001,p.w))*_ScreenParams.xy;
                dir*=rsqrt(max(1e-8,dot(dir,dir)));
                float end=(v==1 || v==2 || v==4) ? 1 : 0;
                float side=(v==2 || v==4 || v==5) ? 1 : -1;
                float4 pos=lerp(p,q,end);
                float depth=-lerp(a.z,b.z,end);
                float core=clamp(0.5*_ScreenParams.y*abs(UNITY_MATRIX_P._m11)*_AA_Params.x/max(depth,0.001),0.72,3.2);
                pos.xy+=(float2(-dir.y,dir.x)*side*4+dir*(end-0.5))*core*2*pos.w/_ScreenParams.xy;
                ArcVaryings o;
                o.position=pos;
                o.screen=ComputeScreenPos(pos);
                o.offsetDepth=float2(side*4,depth);
                return o;
            }

            float4 ArcPixel(ArcVaryings i) : SV_Target
            {
                float depth=i.offsetDepth.y;
                if (depth<_AA_Params.z || (_AA_Params.w>0 && depth>=_AA_Params.w)) discard;
                float surface=LinearEyeDepth(SAMPLE_DEPTH_TEXTURE_PROJ(_CameraDepthTexture,UNITY_PROJ_COORD(i.screen)));
                if (depth>surface) discard;
                float x=i.offsetDepth.x;
                float3 light=float3(0.86,0.96,1)*exp(-1.7*x*x)+float3(0.085,0.27,0.66)*exp(-0.30*x*x);
                return float4(light*_AA_Params.y,0);
            }
            ENDCG
        }
    }
    Fallback Off
}
