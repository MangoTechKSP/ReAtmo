#ifndef REATMO_FLAT_DETAIL_INCLUDED
#define REATMO_FLAT_DETAIL_INCLUDED

// The octahedral weather bake uses clamp addressing. Across a south-face
// edge its neighbour is the mirror along that edge. Include the fourth
// corner near the pole. Most fragments still need just one cache lookup.
float2 FlatWeather(float3 p, float footprint, bool resolveIce = false)
{
    UNITY_BRANCH if (_RC_WeatherSize <= 0) return CloudWeather(p, footprint, resolveIce);
    float2 uv = p.xz / (abs(p.x) + abs(p.y) + abs(p.z));
    if (p.y < 0)
        uv = (1 - abs(uv.yx)) * float2(uv.x >= 0 ? 1 : -1, uv.y >= 0 ? 1 : -1);
    float span = max(1.0 / _RC_WeatherSize, footprint / 2.2);
    float lod = log2(span * _RC_WeatherSize);
    float2 blend = 0.5 * saturate(1 - (1 - abs(uv.yx)) / span);
    uv = uv * 0.5 + 0.5;
    float2 raw = tex2Dlod(_RC_WeatherCache, float4(uv, 0, lod)).rg;
    UNITY_BRANCH if (blend.x > 0)
        raw = lerp(raw, tex2Dlod(_RC_WeatherCache, float4(1-uv.x,uv.y,0,lod)).rg, blend.x);
    UNITY_BRANCH if (blend.y > 0)
    {
        float2 other = tex2Dlod(_RC_WeatherCache, float4(uv.x,1-uv.y,0,lod)).rg;
        if (blend.x > 0)
            other = lerp(other, tex2Dlod(_RC_WeatherCache, float4(1-uv,0,lod)).rg, blend.x);
        raw = lerp(raw, other, blend.y);
    }
    return raw;
}

// The three components share each of the eight PCG hashes. Interpolate
// in layer-space Cartesian coordinates, with no longitude or polar charts.
float3 FlatVectorNoise(float3 q)
{
    float3 c = floor(q);
    float3 f = q - c;
    float3 w = f * f * (3 - 2 * f);
    float3 a = lerp(Hash33(c), Hash33(c + float3(1,0,0)), w.x);
    float3 b = lerp(Hash33(c + float3(0,1,0)), Hash33(c + float3(1,1,0)), w.x);
    float3 d = lerp(Hash33(c + float3(0,0,1)), Hash33(c + float3(1,0,1)), w.x);
    float3 e = lerp(Hash33(c + float3(0,1,1)), Hash33(c + 1), w.x);
    return lerp(lerp(a,b,w.y), lerp(d,e,w.y), w.z) * 2 - 1;
}

// Stock parcels already rotate in _RC_WorldToLayer. For annual weather
// interpolate the same adjacent forecast pair as the large-scale chart.
// Keep the tangent bounded and let it vanish smoothly at either pole.
float3 FlatDrift(float3 p)
{
    float3 east = float3(-p.z,0,p.x);
    UNITY_BRANCH if (_RC_Climate.w > 0.5 && dot(east,east) > 1e-10)
    {
        float2 uv = GlobeAngles(p) + 0.5;
        float4 pair = tex2Dlod(_RW_Wind, float4(uv,0,0));
        float2 v = lerp(pair.xy,pair.zw,_RW_Season.z) * _RW_Season.w;
        east *= rsqrt(0.0025 + dot(east,east));
        return (east*v.x + cross(east,p)*v.y) * rsqrt(36 + dot(v,v));
    }
    return east;
}

// Signed density perturbations act before coverage thresholding. Clear
// weather stays clear, but marginal columns can grow into broken cloudlets.
// Filter each octave in angular units before it falls below two pixels.
float FlatOpacity(float3 p, float footprint, float2 weather, out float relief)
{
    relief = 0;
    if (_RC_Jets > 0.5 || _RC_Shape.y <= 0 || (_RC_Map.x > 1.5 && _RC_Climate.y > 0.5))
        return CloudOpacity(p,footprint,true,weather.x);

    float strength = saturate(1.85 * _RC_Shape.y);
    float edge = 1 - _RC_Shell.z - (_RC_Map.x > 0.5 ? 0.21 : 0.07);
    if (weather.x <= max(0,edge - 0.15 * strength)) return 0;
    float fine = max(1, _RC_Noise.y);
    float meso = min(fine, max(8, sqrt(fine * 6.0)));
    float pixel = meso * footprint;
    float visible = 1 - smoothstep(0.15,0.48,pixel);
    UNITY_BRANCH if (visible <= 0)
        return CloudOpacity(p,footprint,false,weather.x);

    float ice = _RC_Climate.y;
    float3 drift = FlatDrift(p);
    // Both annual phase and the 4096-unit stock cycle close continuously.
    float sn, cs;
    sincos(_RC_Shape.z * (653.0 * 2.0 * RA_PI / 4096.0),sn,cs);
    float3 salt = _RC_Noise.w * float3(2.37,5.17,3.83);
    float3 q = p * meso + salt;
    float3 v = FlatVectorNoise(q + float3(cs,sn,-cs) * 0.38 - drift * (0.58*sn));
    float3 tangent = cross(p,v);
    float3 warp = tangent * (0.28 + 0.36*saturate(_RC_Noise.z)) + drift * (0.27*v.z - 0.56*sn);
    float secondary = 1 - smoothstep(0.11,0.44,pixel*3.1);
    float3 eddy = 0;
    UNITY_BRANCH if (secondary > 0)
        eddy = FlatVectorNoise(q.zxy * 2.73 + warp.zxy * 1.45 + 7.32) * secondary;
    float bank = dot(v,float3(0.55,-0.37,0.39)) + dot(eddy,float3(0.44,0.28,-0.31));
    float cell = 0, lace = 0;
    float pitch = footprint * fine;
    UNITY_BRANCH if (pitch < 0.50)
    {
        float3 parcel = p * fine + salt + warp * (1.6 + 1.1*ice) + cross(p,eddy) * 0.58;
        if (ice > 0.5)
        {
            // Short samples along the streamline stretch ice filaments,
            // while the transverse warp breaks up uninterrupted bands.
            float3 span = drift * (0.53 + 0.18*v.x);
            float strands = 0.5*Perlin3(parcel) + 0.25*(Perlin3(parcel-span)+Perlin3(parcel+span));
            cell = strands * (1 - smoothstep(0.10,0.44,pitch));
            lace = PerlinFbm(parcel * 2.93, pitch * 3.4, 3);
        }
        else
        {
            // Four cellular octaves replace five unwarped octaves. Keep
            // the mean of unresolved billows identical to CloudOpacity.
            cell = WorleyFbm(parcel,pitch*1.22,4) - 0.45;
            lace = PerlinFbm(parcel.yzx * 3.17 + 11.3,pitch*3.8,3);
        }
    }
    // Resolve grouped heads in convective banks. Keep the signed detail
    // tied to the same filtered field for opacity and sun-facing relief.
    float towers = (1-ice)*smoothstep(0.34,0.88,weather.y)*smoothstep(0.18,0.68,weather.x);
    float shoulder = smoothstep(-0.24,0.16,cell);
    float structure = (0.29*bank + (0.89+0.32*towers)*cell
                     + (0.59+0.40*towers*(shoulder-0.5))*lace) * visible;
    float amount = weather.x + clamp(structure * 0.39,-0.15,0.15) * strength;
    float a = CloudOpacity(p,footprint,false,amount);
    // Dense cores retain their coverage but still show shaded scallops.
    relief = clamp((structure + 0.16*bank*visible) * strength,-0.52,0.52);
    float holes = saturate(-structure * (0.23 + 0.51*ice)) * strength;
    return a * (1 - holes);
}

// A zero-thickness sphere otherwise ends at full slant opacity. The
// tangent gap is r*(1-sin(theta)), evaluated without cancellation.
float FlatLimb(float radius, float distanceKm, float cosView, float eyeRadius)
{
    float gap = radius*cosView*cosView / (1 + sqrt(saturate(1-cosView*cosView)));
    float shell = min(0.38*_RC_Shell.y, 0.003*radius);
    float span = max(1.35*distanceKm*_RA_March.z, shell);
    float outside = smoothstep(0, max(0.001,shell), eyeRadius-radius);
    return lerp(1.0, smoothstep(0,max(1e-5,span),gap),outside);
}
#endif
