#ifndef REATMO_CLOUD_COVERAGE_INCLUDED
#define REATMO_CLOUD_COVERAGE_INCLUDED
#include "CirrusLayout.hlsl"
#include "WeatherCache.hlsl"
#include "CycloneFlow.hlsl"

// Where a cloud layer has cloud: the large-scale field shared by the 2D layers (evaluated per pixel) and the
// volumetric layers (baked into a map). Requires AtmosphereCommon.hlsl and Noise.hlsl.

float4 _RC_Shell;   // x shell radius km, y layer thickness km, z coverage 0..1, w opacity
float4 _RC_Noise;   // x base frequency, y detail frequency, z warp strength, w seed
float4 _RC_Shape;   // x latitude band strength, y edge erosion, z evolution phase, w shadow strength
float4 _RC_Color;   // rgb tint
float4 _RC_Map;     // x 1 = imported, 2 = native low/ice atlas, y width, z longitude offset, w gain
float4 _RC_MapChannel;
float _RC_Jets, _RC_EarthLayerHeight;
float4x4 _RC_WorldToLayer;
sampler2D _RC_CoverageMap;
float4 _RC_Climate; // weather types, cirrus, surface width (0 if absent), Earth year
float4 _RC_SurfaceUV;
float4x4 _RC_ToBody;
sampler2D _RW_Wind;
float4 _RW_Season; // year fraction, northern summer, forecast blend, wind enabled
// Two successive weather systems. XYZ is their spherical displacement,
// A.w is the interpolation phase and B.w is seconds per metre of radius.
float4 _RW_AirA, _RW_AirB;
float4 _RW_Flow; // low-level inflow, upper outflow ratio and tangential decay
float4 _RW_CycloneData[6];

float2 GlobeAngles(float3 p)
{
    return float2(atan2(p.z, p.x) * (0.5 / RA_PI), asin(clamp(p.y, -1, 1)) / RA_PI);
}

// Steer parcels in the tangent plane. A storm does not cross a UV seam or
// change handedness when its longitude passes through +/-180 degrees.
float3 EarthFlow(float3 p, float footprint, out float4 cyclone)
{
    float4 pair = tex2Dlod(_RW_Wind, float4(GlobeAngles(p) + 0.5, 0, 0));
    float2 en = lerp(pair.xy, pair.zw, _RW_Season.z);
    float3 east = float3(-p.z, 0, p.x) * rsqrt(max(1e-8, dot(p.xz, p.xz)));
    float3 velocity = east * en.x + cross(east, p) * en.y;
    cyclone = 0; // liquid bands, eye or cirrus exclusion, development, reach
    UNITY_LOOP for (int i = 0; i < (int)_RW_CycloneCount; i++)
    {
        float4 c = _RW_Cyclones[i];
        float3 delta = p - c.xyz;
        float rr = dot(delta, delta);
        if (rr >= 0.0256) continue;
        float4 data = _RW_CycloneData[i];
        float fade = 1 - smoothstep(0.0064, 0.0256, rr);
        float3 inward = c.xyz - p * dot(p, c.xyz);
        // Limit only the chart backtrace, not the physical wind. A straight
        // half-day step through the eyewall would pull distant fronts into
        // radial streaks. Keep the tangent displacement within one turn.
        float rate = 2 * data.x * c.w * fade / (rr + data.x * data.x);
        float pitch = _RC_Climate.y > 0.5 ? _RW_Flow.y : _RW_Flow.x;
        if (_RC_Climate.y > 0.5) rate *= _RW_Flow.z;
        velocity += (cross(p, c.xyz) * data.w + pitch * inward) * (rate / (1 + rate / 540));
        // Rising liquid clouds replace the upper chart here. Keep its
        // advection outside the storm, without synthesizing a second cap.
        if (_RC_Climate.y > 0.5)
        {
            cyclone.y = max(cyclone.y,CycloneArea(rr,c.w));
            continue;
        }
        // Keep the eye tied to the radius of maximum wind. Outer rainbands
        // scale independently so a compact, intense eye can feed a wide storm.
        // Chord distances are in full-size Earth km, including on resized RSS.
        float km = sqrt(rr) * 6371;
        float spin;
        float arc = CycloneTrack(delta,c.xyz,data,rr,pitch,spin);
        float ragged = PerlinFbm(p * 174 + data.z * 31, footprint * 174, 4);
        float lobes = Perlin3(p * 82 + data.z * 17);
        float size = (0.89 + 0.25 * data.z) * lerp(0.58, 1.0, smoothstep(9, 44, c.w));
        float radius = km / size;
        float ring = km / (6371 * data.x);
        if (ring < 2.86) ring = CycloneRing(ring, spin, data, footprint/data.x);
        float maturity = smoothstep(18, 42, c.w);
        float strength = smoothstep(1, 36, c.w) * fade;
        float eye = (1 - smoothstep(0.51, 0.74, ring)) * maturity;
        float wall = smoothstep(0.50,0.76,ring) * (1-smoothstep(1.13,2.35,ring));

        // Keep the broad inflow spiral but allow local convection to bend,
        // split and interrupt it. A drier flank erodes the overcast first.
        float bias = sin(spin + data.z*5.4);
        float flank = sin(spin + 8*data.y + data.z*6.2831853);
        float warped = radius*clamp(1 + 0.19*flank + 0.30*lobes + 0.26*ragged,0.55,1.62);
        float reach = 1 - smoothstep(315, 910, warped);
        float curl = arc + 0.64*ragged + 0.41*lobes;
        float crest = cos(2*curl + 0.38*sin(3*arc+data.z*6.28));
        float secondary = cos(5*arc + data.z*4.71 + 1.65*lobes);
        float feeder = smoothstep(0.38,1.03,secondary + 0.28*bias + 0.39*lobes);
        float arms = smoothstep(-0.69, 1.08, crest + 0.56*bias + 0.91*ragged + 0.37*lobes);
        arms = max(arms, feeder * (0.46 + 0.25*sin(arc + data.z*13)));
        float gaps = smoothstep(-0.44,0.14,ragged + 0.54*lobes - 0.24*flank + 0.12*secondary);
        float broken = lerp(1,gaps,smoothstep(105,355,radius));
        float rain = arms * reach * broken * saturate(0.89 + 0.39*ragged + 0.21*lobes);
        float canopy = (1-smoothstep(94, 310, warped)) * saturate(0.88 + 0.27*ragged - 0.12*flank);
        float bands = 1 - (1-rain)*(1-canopy)*(1-wall);
        float depth = max(wall, max(canopy*0.92, rain*0.86));
        cyclone = max(cyclone, float4(bands*strength, eye, depth*strength, reach*lerp(0.18,1,broken)*strength));
    }
    if (_RC_EarthLayerHeight > 3)
    {
        float lat = asin(clamp(p.y,-1,1)) * (180.0 / RA_PI);
        float hemisphere = lat < 0 ? -1.0 : 1.0;
        float summer = hemisphere * _RW_Season.y;
        float altitude = _RC_EarthLayerHeight;
        float2 polar = float2((abs(lat) - (48.0+6.0*summer))/12.0,(altitude-(9.8+1.3*summer))/3.0);
        float2 subtropical = float2((abs(lat) - (28.0+3.5*summer))/9.5,(altitude-12.6)/3.1);
        float strength = (1.0-0.22*summer) * smoothstep(3.0,7.0,altitude);
        velocity += east * strength * (34.0*exp(-dot(polar,polar))+24.0*exp(-dot(subtropical,subtropical)));
    }
    return velocity * _RW_Season.w;
}

float2 EarthChart(float3 p, float lod)
{
    float2 uv = GlobeAngles(p) + float2(0.5 + _RC_Map.z, 0.5);
    float2 field = tex2Dlod(_RC_CoverageMap, float4(uv, 0, lod)).rg;
    // Restore mid-frequency contrast at the source, before either the
    // atlas or its high-resolution page is filtered again. Limit overshoot
    // on both sides of a contour and fade out before it becomes subpixel.
    UNITY_BRANCH if (_RC_Map.x > 1.5 && _RC_Climate.y < 0.5 && lod < 1.8)
    {
        float low = tex2Dlod(_RC_CoverageMap,float4(uv,0,lod+1.65)).r;
        float gain = 0.35*(1-smoothstep(0.15,1.8,lod));
        float detail = clamp((field.x-low)*gain,-0.075,0.075);
        field.x += clamp(detail,-0.65*field.x,0.65*(1-field.x));
    }
    // On the ice deck only, R is free. Use it for neighbourhood coverage
    // sampled along the very same backtrace as the fine G signal. A single
    // bright tuft cannot fill the much larger footprint of the coarse mip.
    UNITY_BRANCH if (_RC_Map.x > 1.5 && _RC_Climate.y > 0.5)
    {
        float span = log2(max(1, _RC_Map.y / 128.0));
        field.x = tex2Dlod(_RC_CoverageMap, float4(uv, 0, max(lod,span))).g;
    }
    return field;
}

// Differential rotation about a pressure centre on the unit sphere. The
// compact falloff keeps distant weather systems independent, including at
// the longitude seam. Neighbouring parcels keep their distance from the centre.
float3 TurnFront(float3 p, float3 centre, float strength, float invWidth)
{
    float along = dot(p, centre);
    float ring = saturate(1.0 - (1.0 - along) * invWidth);
    float sn, cs;
    sincos(strength * ring * ring * (3.0 - 2.0 * ring), sn, cs);
    return p * cs + cross(centre, p) * sn + centre * along * (1.0 - cs);
}

// How much cloud there is in direction p (unit vector in the layer's own frame), before shaping.
// Centred on 0.5.
float2 BaseWeather(float3 p, float footprint)
{
    if (_RC_Map.x > 0.5 && _RC_Map.x < 1.5)
    {
        float u = atan2(p.z, p.x) / (2.0 * RA_PI) + 0.5 + _RC_Map.z;
        float v = asin(clamp(p.y, -1.0, 1.0)) / RA_PI + 0.5;
        float lod = log2(max(footprint * _RC_Map.y / (2.0 * RA_PI), 1.0));
        float amount = dot(tex2Dlod(_RC_CoverageMap, float4(u, v, 0.0, lod)), _RC_MapChannel) * _RC_Map.w;
        // Break up the texel grid of low-resolution maps with a little generated variation.
        float texel = 2.0 * RA_PI / _RC_Map.y;
        amount += PerlinFbm(p / (texel * 6.0), footprint / (texel * 6.0), 3) * 0.12;
        return float2(amount, 0.5);
    }

    // The same field is baked in octahedral coordinates for the volume
    // and evaluated on the sphere in map view. All coordinates are 3D.
    float phase = _RC_Shape.z;
    float3 seed = _RC_Noise.w * float3(5.73, 3.11, 7.19);
    // Distort the pressure contours before winding the fronts. Smaller
    // showers use the unrotated position so the spiral arms break apart.
    float3 local = p * _RC_Noise.x + seed;
    float2 eddy = float2(Perlin3(local * 1.6), Perlin3(local.zxy * 2.1 + 3.5));
    float3 air = normalize(p + float3(eddy.x, eddy.y, -eddy.x) * 0.057);
    air = TurnFront(air, normalize(float3(0.45, 0.61, 0.65)), 2.85 * _RC_Noise.z, 6.8);
    air = TurnFront(air, normalize(float3(-0.48, -0.52, 0.72)), -2.85 * _RC_Noise.z, 7.9);
    air = TurnFront(air, normalize(float3(-0.73, 0.58, -0.36)), 2.6 * _RC_Noise.z, 8.6);
    air = TurnFront(air, normalize(float3(0.49, -0.7, -0.65)), -3.0 * _RC_Noise.z, 6.4);
    float3 q = lerp(local, air * _RC_Noise.x + seed, saturate(_RC_Noise.z));
    float winding = smoothstep(0.16, 1.3, length(q - local));
    q += winding * float3(eddy.y, -eddy.x, eddy.x) * 0.37;
    float3 flow = float3(Perlin3(q + float3(21.7, phase, 0.0)),
                         Perlin3(q + float3(0.0, 4.3, phase)),
                         Perlin3(q + float3(phase, 0.0, 9.1)));
    float3 advected = q + flow * (0.72 * _RC_Noise.z);
    float pixel = footprint * _RC_Noise.x;
    float front = PerlinFbm(advected * float3(1.13, 1.94, 1.13), pixel * (1.6 + winding * 3.4), 6);
    float showers = PerlinFbm((local + flow * (0.18 - winding * 0.15)) * 6.7, pixel * 6.7, 6);
    // Keep the locations of pressure systems. Where the rotating chart
    // has stretched a front, give the round, unturned parcels more weight.
    // This uses the same noise sample for the shell and the volume bake.
    float liquid = _RC_Climate.y < 0.5 && _RC_Jets <= 0 ? 1.0 : 0.0;
    float breakup = winding * 0.25 + liquid * (0.08 + 0.05*winding);
    float parcels = Perlin3(local * 1.72 + 0.13 * flow);
    front = lerp(front, parcels, breakup) * (1 + liquid * 0.06 * (1-winding));
    float latitude = asin(clamp(p.y, -1.0, 1.0)) + flow.y * 0.14;
    float belt = cos(latitude * 6.7) * (1.0 - smoothstep(1.10, 1.53, abs(latitude)));
    float moisture = 0.495 + belt * (0.063 * _RC_Shape.x) + front * 1.52;
    float amount = moisture + showers * (0.76 + winding * 0.21);
    // Zonal jets on a gas giant, sheared around the pressure centres.
    if (_RC_Jets > 0.0)
    {
        float lat = asin(clamp(p.y, -1.0, 1.0)) + 0.032 * flow.x + 0.018 * showers + (air.y - p.y) * 0.12;
        float jets = 0.51 + 0.19 * sin(29.0 * lat) + 0.10 * sin(65.0 * lat + flow.y)
                   + 0.07 * sin(119.0 * lat + 2.2 * eddy.y);
        amount = lerp(amount, jets + front * 0.4, _RC_Jets);
    }
    float development = 0.5;
    if (_RC_Climate.x > 0)
    {
        float thermal = 1 - smoothstep(0.18, 0.95, abs(p.y));
        development = 0.27 + 0.36 * thermal + 0.71 * flow.x + 0.46 * front + 0.34 * showers;
        if (_RC_Climate.z > 0)
        {
            // Sample in the fixed surface frame, not the moving weather frame.
            // Broad fetch softens coastlines; local colour picks out arid and
            // vegetated regions without ever tracing a coastline as a cloud.
            float3 body = mul((float3x3)_RC_ToBody, p);
            float2 uv = GlobeAngles(body) * _RC_SurfaceUV.xz + _RC_SurfaceUV.yw;
            float lod = max(0, log2(_RC_Climate.z * max(footprint * 0.16, 0.0015)));
            float4 nearUV = float4(frac(uv.x), saturate(uv.y), 0, lod);
            float4 upwindUV = float4(frac(uv.x - 0.006 * _RC_SurfaceUV.x), saturate(uv.y), 0, lod + 1);
            float3 land = _RC_Map.x > 1.5 ? tex2Dlod(_RW_Wind, nearUV).rgb : tex2Dlod(_RC_CoverageMap, nearUV).rgb;
            float3 fetch = _RC_Map.x > 1.5 ? tex2Dlod(_RW_Wind, upwindUV).rgb : tex2Dlod(_RC_CoverageMap, upwindUV).rgb;
            float water = smoothstep(0.015, 0.13, land.b - land.r);
            float marine = smoothstep(0.015, 0.13, fetch.b - fetch.r);
            float dry = smoothstep(0.01, 0.22, land.r - land.g);
            float coast = max(0, marine - water);
            amount += (0.073 * marine + 0.088 * coast - 0.115 * dry - 0.034) * (0.72 + thermal * 0.28);
            development += thermal * (0.22 * coast + 0.16 * (1 - water)) - 0.19 * marine - 0.14 * dry;
        }
    }
    return saturate(float2(amount, development));
}

// A small GPU-baked volume provides seamless displacement and rounded cells.
// All samples live on the sphere in Cartesian coordinates, including the poles.
sampler3D _RC_IceCells;
float4 _RC_IceClock;

float4 IceSample(float3 uv, float span)
{
    return tex3Dlod(_RC_IceCells,float4(uv,log2(max(1.0,64*span)))) - float4(0.5,0.5,0.5,0.46);
}

float2 IceWeather(float3 p, float footprint, float2 atlas, float3 wind, bool resolve)
{
    float frequency = _RC_Noise.y;
    float pitch = footprint*frequency;
    float ice = atlas.y;
    float mean = 0.118 + 0.178*ice;
    // Shadow columns and remote views need only the mean optical depth.
    UNITY_BRANCH if (!resolve || _RC_IceClock.y < 0.5 || pitch >= 0.36)
        return float2(mean,0.5);

    // Only the long harmonics set the direction. The short scales erode
    // individual tufts without turning an entire row around a gust.
    float3 q = p * frequency + _RC_Noise.w;
    const float3 axis = float3(1.98,7.5,-1.56);
    float3 across = normalize(axis);
    float gentle = 1-smoothstep(0.68,0.86,abs(dot(p,across)));
    float bend = sin(dot(q,float3(0.068,0.025,0.052))+0.28*_RC_Shape.z);
    float phase = dot(q,axis) + 4.2*bend
        + 2.4*cos(dot(q,float3(0.038,-0.026,-0.073))) + _RC_Shape.z;
    // A little crosswind shear. Only the slow bank and advected fold
    // steer the fibres. Do not turn them with the fine crystal noise.
    float4 mass = IceSample(q*0.066 - 0.047*_RC_Shape.z, pitch*0.066);
    phase += 0.46*mass.x + 0.28*mass.z;
    float3 parcel = q + 0.54*mass.xyz;
    float4 fold;
    // Wind displaces the edges of the deck. Blend two staggered backtraces
    // so neither the reset of an interval nor the year seam is visible.
    UNITY_BRANCH if (_RC_Climate.w > 0.5)
    {
        float t = _RC_IceClock.x;
        float3 travel = wind * (720.0 * frequency / 6371000.0);
        float4 a = IceSample((parcel - travel*(t-0.5)).yzx*0.34, pitch*0.45);
        float4 b = IceSample((parcel - travel*(frac(t+0.5)-0.5)).yzx*0.34, pitch*0.45);
        fold = lerp(b,a,1-abs(2*t-1));
    }
    else fold = IceSample(parcel.yzx*0.34, pitch*0.45);
    // Keep uniform ice cheap. A complete veil has no resolved tufts.
    float sheet = smoothstep(0.43,0.76,ice+0.62*mass.z-0.31*mass.y);
    float membrane = 0.19+0.119*ice+0.048*mass.x+0.034*fold.z;
    float unresolved = smoothstep(0.058,0.36,pitch);
    UNITY_BRANCH if (sheet>=1) return float2(lerp(membrane,mean,unresolved),0.5);

    float3 displaced = parcel + 0.20*fold.zxy;
    float4 tufts = IceSample(displaced*1.21, pitch*1.68);
    float3 coreUV = displaced.zxy*2.87 + 0.23*tufts.xyz;
    float4 scales = IceSample(coreUV, pitch*4.1);
    float4 rim = IceSample(displaced.yzx*7.1 + 0.19*scales.xyz, pitch*10);

    // A train of transverse ripples breaks into short, irregular rows.
    // Use the shell direction to keep the crests aligned through the
    // thickness of the deck. Only the slow fields bend whole rows.
    float family = smoothstep(0.18,0.50,atlas.x + 0.52*mass.y + 0.22*fold.x);
    float bank = 0.96*mass.x + 0.62*fold.z + 0.19*tufts.x + 0.38*(ice-0.39);
    float packet = smoothstep(-0.05,0.22,bank);
    float rows = 0;
    UNITY_BRANCH if (family*packet>0 && pitch<0.045)
    {
        float column = dot(normalize(p)*frequency,axis);
        float bendAcross = sin(dot(q,float3(3.7,-1.3,2.1))+2.1*mass.z);
        float warp = 3.8*bendAcross + 9.6*mass.y + 6.3*fold.z + 2.1*tufts.y + 0.86*scales.x;
        float coherence = smoothstep(-0.19,0.22,fold.y+0.57*mass.x+0.52*tufts.x);
        float ridge = sin(13.6*column + 2.1*sin(1.7*column + 2.0*mass.z) + warp + _RC_Shape.z);
        rows = ridge*lerp(0.25,1.02,coherence)*gentle*(1-smoothstep(0.009,0.045,pitch));
    }
    float growth = 0.76*tufts.w + 0.68*scales.w + 0.36*rim.w + 0.28*fold.x;
    float billow = smoothstep(-0.19,0.33,growth + 0.244*rows + 0.18*bank);
    float cotton = packet * (0.035 + 0.98*billow) * (1 + 0.78*rim.x);
    // On the fringe, keep fine wind-combed fibres. Omit the two
    // filament reads where their contribution has fallen to zero.
    float plume = 0;
    UNITY_BRANCH if (family<1)
    {
        float3 comb = q*0.34 + across*(0.48*phase + 1.35*mass.y + 0.39*fold.x + 0.085*fold.z);
        float4 feather = IceSample(comb, pitch*5.6);
        float4 hair = IceSample(2.67*comb.zxy + 0.17*feather.xyz, pitch*16);
        float filaments = smoothstep(-0.12,0.27,0.71*feather.x+0.63*hair.y+0.54*fold.y+0.29*rim.z);
        float tail = smoothstep(-0.08,0.24,0.62*mass.z+0.58*fold.y+0.41*tufts.y+0.11*ice);
        plume = tail*(0.048 + 0.84*filaments);
    }
    float pattern = lerp(plume,cotton,family) + 0.40*family*(1-family)*min(plume,cotton);
    float veil = max(0.10,0.108 + 0.018*ice + 0.046*mass.z + 0.04*fold.z);
    float amount = lerp(veil + pattern*(0.32 + 0.87*ice), membrane, sheet);
    float alpha = lerp(amount,mean,unresolved);
    UNITY_BRANCH if (pitch>=0.058) return float2(saturate(alpha),0.5);
    // Estimate which shoulder faces the light. The second channel shades
    // the tufts without changing their alpha, star mask or yearly motion.
    float3 sun = mul((float3x3)_RC_WorldToLayer, _RA_SunDir.xyz);
    float3 tangent = sun-p*dot(p,sun);
    float blocker = IceSample(coreUV+0.056*tangent.zxy,pitch*4.1).w;
    float facing = saturate(0.5+1.85*(scales.w-blocker)+0.42*tufts.w);
    return float2(saturate(alpha),lerp(facing,0.5,max(sheet,smoothstep(0.014,0.058,pitch))));
}

float2 CloudWeather(float3 p, float footprint, bool resolveIce = false)
{
    bool annual = _RC_Climate.w > 0.5;
    float4 cyclone = 0;
    float3 wind = 0;
    UNITY_BRANCH if (annual) wind = EarthFlow(p, footprint, cyclone);
    // Bound only the backtrace of fast liquid parcels. A displaced chart
    // should not stretch a small cumulus cell over a whole forecast interval.
    // The physical wind, cyclone masks and high ice advection are unchanged.
    bool liquid = _RC_Climate.y < 0.5 && _RC_Jets <= 0;
    float3 chartWind = liquid ? wind * rsqrt(1 + dot(wind,wind) / 1764.0) : wind;
    float2 weather = 0;
    bool nativeChart = _RC_Map.x > 1.5;
    bool iceChart = nativeChart && _RC_Climate.y > 0.5;
    // Share a single procedural evaluation across imported, stock and
    // chart-free Earth paths. Skip it altogether on the thin high deck.
    UNITY_BRANCH if (!iceChart && (!annual || _RC_Map.x < 0.5))
        weather = BaseWeather(annual ? normalize(p-chartWind*0.0018) : p, footprint);
    if (!annual && !nativeChart) return weather;
    float lod = log2(max(footprint * _RC_Map.y / (2 * RA_PI), 1.0));
    float2 atlas = 0;
    UNITY_BRANCH if (!annual) atlas = EarthChart(p, lod);
    else if (_RC_Map.x > 0.5)
    {
        // Both paths share two chart reads. The ice deck retains its
        // staggered advections. Liquid banks follow distinct moving systems
        // so the two wind displacements no longer cancel in the blend.
        float t = frac(_RW_Season.x * 730);
        float3 stepDir = chartWind * lerp(43229.0, 64844.0, _RC_Climate.y) / 6371000.0;
        float3 first = p - stepDir * (frac(t + 0.5) - 0.5);
        float3 second = p - stepDir * (t - 0.5);
        float blend = 1 - abs(2*t - 1);
        bool moving = nativeChart && liquid;
        if (moving)
        {
            float age = _RW_AirA.w;
            float3 travel = chartWind * _RW_AirB.w;
            first = p + cross(_RW_AirA.xyz,p) - travel*age;
            second = p + cross(_RW_AirB.xyz,p) + travel*(1.0-age);
            blend = age*age*(3.0-2.0*age);
        }
        if (!moving) lod = max(lod,0.67807);
        atlas = lerp(EarthChart(normalize(first),lod), EarthChart(normalize(second),lod), blend);
        if (moving)
        {
            // Recover contrast during the handover. Retain broad local
            // climate as a bias and leave the year origin unchanged.
            float2 uv = GlobeAngles(p) + float2(0.5 + _RC_Map.z, 0.5);
            float climate = tex2Dlod(_RC_CoverageMap,float4(uv,0,max(lod,7.0))).r;
            float transport = saturate(lerp(length(_RW_AirA.xyz),length(_RW_AirB.xyz),blend)*16.0);
            float contrast = 0.86 + 1.28*blend*(1.0-blend);
            atlas.x += (atlas.x-climate)*(contrast-1.0)*transport;
        }
    }
    if (iceChart)
    {
        float region = CirrusLayout(p,footprint);
        UNITY_BRANCH if (region<=0 || cyclone.y>=1) return float2(0,0.5);
        float2 cloud = IceWeather(p,footprint,atlas,wind,resolveIce);
        cloud.x = lerp(1-_RC_Shell.z,cloud.x,region*(1-cyclone.y));
        return cloud;
    }
    if (!annual) return saturate(float2(atlas.x + (weather.x-0.5)*0.36,
        weather.y + (atlas.x-0.5)*0.39));
    if (_RC_Map.x > 0.5)
    {
        weather = atlas;
        if (nativeChart)
        {
            // Convection is inferred from cloud depth and tropical heating,
            // never from the separate ice deck.
            weather.y = 0.04 + 0.24*weather.x - 0.10*abs(p.y);
        }
        // Sample a short streamline in the same velocity field as the
        // forecast, including the changing tangent around an eyewall.
        // This runs at chart bake time, not at every volume march step.
        float3 parcel = p * 117 + _RC_Shape.z;
        float3 tangent = wind * rsqrt(49 + dot(wind,wind));
        float cells = PerlinFbm(parcel, footprint * 117, 3);
        float3 drift = tangent * (liquid ? 0.24 + 0.14*cells : 0.39 + 0.22*cells);
        float along = 0.5 * (Perlin3(parcel-drift)+Perlin3(parcel+drift));
        float weight = liquid ? 0.39 * (1-smoothstep(0.17,0.48,footprint*117)) : 0.54;
        cells = lerp(cells,along,weight);
        weather.x = weather.x * _RC_Map.w + cells * 0.31;
        weather.y = saturate(weather.y * 2.25 + cells * 0.36);
        if (nativeChart && liquid)
        {
            // The atlas links moisture to growth. Break that correlation
            // in stable midlatitude air so a wet front can form a rain
            // sheet and weaker fronts can form low or elevated layers.
            // Keep the tropical belt and the subsequent cyclone override.
            float stable = smoothstep(0.29,0.61,abs(p.y)) *
                (1-smoothstep(-0.10,0.09,cells));
            weather.y = lerp(weather.y,0.072,stable);
        }
    }
    float belt = p.y - 0.06 - 0.13 * _RW_Season.y;
    float moisture = 1 - smoothstep(0.02, 0.22, abs(belt));
    weather += float2(0.11, 0.18) * moisture;
    // Bands replace part of the existing cloud, rather than stacking two
    // opaque decks over a fully saturated photograph.
    weather.x *= 1 - cyclone.w * lerp(0.37, 0.54, _RC_Climate.y);
    weather.x = lerp(weather.x, lerp(1.0, 0.79, _RC_Climate.y), saturate(cyclone.x)) * (1 - cyclone.y);
    weather.y = max(weather.y, max(cyclone.x * 0.72, cyclone.z)) * (1 - cyclone.y);
    return saturate(weather);
}

// Cloud opacity in direction p, 0..1.
float CloudOpacity(float3 p, float footprint, bool detailed, float amount)
{
    float threshold = 1.0 - _RC_Shell.z;
    if (_RC_Map.x > 1.5 && _RC_Climate.y > 0.5)
        return saturate(amount - threshold);
    float a = _RC_Map.x > 0.5
        ? smoothstep(threshold - 0.21, threshold + 0.44, amount)
        : smoothstep(threshold - 0.07, threshold + 0.32, amount);

    if (a > 0.002 && _RC_Shape.y > 0.0)
    {
        // Billows from kilometres down to a few hundred metres carve the edges; thick cores resist.
        // The rough variant uses the average billow, which keeps the same overall amount of cloud.
        float billow = 0.45;
        if (detailed) billow = WorleyFbm(p * _RC_Noise.y + _RC_Noise.w * 3.1, footprint * _RC_Noise.y, 5);
        if (_RC_Map.x > 0.5 && detailed)
        {
            float variation = PerlinFbm(p * _RC_Noise.y * 1.6, footprint * _RC_Noise.y * 1.6, 4);
            a = saturate(a * (0.88 + variation * 0.75 + (billow - 0.45) * 0.8));
        }
        float erosion = (1.0 - billow) * _RC_Shape.y * (1.0 - a * 0.65);
        if (_RC_Map.x > 0.5) erosion *= 0.5;
        a = saturate((a - erosion) / max(1.0 - erosion, 1e-3));
    }
    return a;
}

float CloudField(float3 p, float footprint, bool detailed)
{
    return CloudOpacity(p,footprint,detailed,CloudWeather(p,footprint,detailed).x);
}

#endif
