// Ground light is sampled once at the visible cloud, never along every march step.
// The planet frame is independent of cloud advection and camera rotation.
float4x4 _CityBody;
float4 _CityGrid;       // tile texels, border, reciprocal atlas width, directory face width
float4 _CityColor;      // Mirage radiance, highest usable directory level
float4 _CityMode;       // Mirage, ReCity, local inverse width (km), local texels per km
float4 _CityEast, _CityNorth;
Texture2D<float4> _CityPages;
Texture2D _CityAtlas, _CityDistricts;
SamplerState city_linear_clamp_sampler;

// Interoperate with the Mirage 0.5 coarse directory. Address one whole mip
// row stack per cube face, then honor the resident parent and its gutter.
// Use only city-light levels, never high-res slots owned solely by terrain.
float CityPage(float2 faceUV, int face, float level)
{
    float side = exp2(level);
    int2 cell = (int2)floor(faceUV * side);
    cell += int2(face * (int)_CityGrid.w, (int)side - 1);
    uint2 bytes = (uint2)(_CityPages.Load(int3(cell,0)).rg * 255 + 0.5);
    uint tag = bytes.x + 256u * bytes.y;
    if (tag < 32768u) return 0;
    uint parent = (tag >> 12) & 7u;
    if ((float)parent > level) return 0;
    float2 tile = float2(tag & 63u, (tag >> 6) & 63u);
    float2 pos = tile * (_CityGrid.x + 2*_CityGrid.y) + _CityGrid.y;
    pos += frac(faceUV * exp2((float)parent)) * _CityGrid.x;
    return _CityAtlas.SampleLevel(city_linear_clamp_sampler, pos * _CityGrid.z, 0).r;
}

float NightAtlas(float3 n, float spread)
{
    // Standard cubemap ordering +X -X +Y -Y +Z -Z with rows running south.
    float3 a = abs(n);
    int face;
    float2 p;
    if (a.x >= max(a.y,a.z))
    {
        face = n.x > 0 ? 0 : 1;
        p = float2(-sign(n.x)*n.z,-n.y)/a.x;
    }
    else if (a.y >= a.z)
    {
        face = n.y > 0 ? 2 : 3;
        p = float2(n.x,sign(n.y)*n.z)/a.y;
    }
    else
    {
        face = n.z > 0 ? 4 : 5;
        p = float2(sign(n.z)*n.x,-n.y)/a.z;
    }
    float2 uv = clamp(0.5 + 0.5*p, 0, 0.9999999);
    float pitch = 2*_RA_Radii.x * rsqrt(1+dot(p,p)) / _CityGrid.x;
    float lod = clamp(log2(pitch / spread), 0, _CityColor.w);
    float lo = floor(lod);
    float mask = CityPage(uv,face,lo);
    UNITY_BRANCH if (lod>lo)
        mask = lerp(mask,CityPage(uv,face,lo+1),lod-lo);
    return mask;
}

float3 CityBounce(float3 up, float height, float3 view, float pixelKm, float opacity)
{
    float night = 1-smoothstep(-0.11,0.075,dot(up,_RA_SunDir.xyz));
    UNITY_BRANCH if (night<=0 || height>24) return 0;
    float3 n = mul((float3x3)_CityBody,up);
    float pitch = pixelKm / max(0.15,abs(dot(up,view)));
    float spread = max(0.45 + 0.52*max(0,height),pitch);
    float3 flux = 0;
    UNITY_BRANCH if (_CityMode.x>0)
        flux = _CityColor.rgb * NightAtlas(n,spread);
    UNITY_BRANCH if (_CityMode.y>0)
    {
        float2 xy = float2(dot(n,_CityEast.xyz),dot(n,_CityNorth.xyz));
        float2 uv = 0.5 + xy*(_RA_Radii.x*_CityMode.z);
        float edge = max(abs(uv.x-0.5),abs(uv.y-0.5));
        // The tangent projection also maps the antipode to the centre.
        UNITY_BRANCH if (edge < 0.5 && dot(n,cross(_CityEast.xyz,_CityNorth.xyz))>0)
        {
            float lod = max(0,log2(spread*_CityMode.w));
            float2 districts = _CityDistricts.SampleLevel(city_linear_clamp_sampler,uv,lod).rg;
            float3 local = districts.x * float3(1,0.56,0.24) + districts.y * float3(0.88,0.76,0.60);
            local *= _CityMode.y * (1-smoothstep(0.39,0.5,edge));
            // Much of the local lighting is already in the orbital survey.
            flux = max(flux,local) + 0.22*min(flux,local);
        }
    }
    float overhead = smoothstep(-0.20,0.65,-dot(view,up));
    float shield = 1-overhead*saturate(opacity)*0.78;
    float falloff = exp2(-0.30*max(0,height-1))*(1-smoothstep(16,24,height));
    return (0.077*night*falloff*shield)*flux/(1+flux);
}

// Limit only the top of the exposed cloud contribution. Apply a common
// gain to preserve hue. HDR uses exposure / 10, LDR uses 1 - exp(-x).
float3 CloudHighlights(float3 radiance)
{
    float peak = max(radiance.r,max(radiance.g,radiance.b))*_RA_Sun.a;
    float shoulder = _RA_Flags.w>0.5 ? smoothstep(6.5,11.5,peak) : smoothstep(1.1,3.0,peak);
    return radiance * (1 - 0.03*shoulder);
}
