// The same moving storm cell drives the shell and the volume. One query
// per visible cloud column, independent of the number of march samples.
float4 _RL_Cells; // face resolution, seconds within cycle, cycle, weather types
float4 _RL_Stroke; // direction in layer space and current optical pulse

uint StormBits(uint key)
{
    key ^= key >> 16;
    key *= 0x7feb352du;
    key ^= key >> 15;
    key *= 0x846ca68bu;
    return key ^ (key >> 16);
}

float ChannelDiffusion(float2 d, float2 tip)
{
    float along=saturate(dot(d,tip)/dot(tip,tip));
    float2 side=d-tip*along;
    return (1-0.72*along)*exp2(-dot(side,side)*(0.62+0.70*along));
}

float LightningPulse(float3 n, float footprint)
{
    // The local discharge shares its direction and timing with the
    // bolt and thunder. Its broad halo reaches the underside of the deck.
    float nearby = 0;
    UNITY_BRANCH if (_RL_Stroke.w > 0)
    {
        float3 delta = (n - _RL_Stroke.xyz) * _RA_Radii.x;
        UNITY_BRANCH if (dot(delta,delta)<144)
        {
            // Model light diffusing from an extended, forked channel. Uneven
            // optical depth breaks up the halo before it reaches the cloud top.
            float3 pole=abs(n.y)<0.92 ? float3(0,1,0) : float3(1,0,0);
            float3 east=normalize(cross(pole,_RL_Stroke.xyz));
            float2 d=float2(dot(delta,east),dot(delta,cross(_RL_Stroke.xyz,east)));
            float sn,cs;
            sincos(dot(_RL_Stroke.xyz,float3(53,143,71)),sn,cs);
            d=float2(cs*d.x-sn*d.y,sn*d.x+cs*d.y);
            float depth=Perlin3(delta*.56+_RL_Stroke.xyz*48);
            float breakup=Perlin3(delta*1.45+_RL_Stroke.xyz*82);
            d+=float2(depth,breakup)*float2(1.6,.75);
            float glow=0.18*exp2(-dot(d,d)*0.094);
            glow+=0.60*ChannelDiffusion(d,float2(5.8,1.3));
            glow+=0.40*ChannelDiffusion(d,float2(-2.9,-2.5));
            glow+=0.27*ChannelDiffusion(d-float2(1.6,0.3),float2(2.1,-2.8));
            nearby=_RL_Stroke.w*glow*clamp(0.25+0.29*depth+0.15*breakup,0.075,0.48);
        }
    }
    // Use face-local cells with a dark margin, so neither the date line
    // nor the poles duplicate an event. No hash depends on camera or frame.
    float3 a = abs(n);
    float3 face = a.x >= max(a.y,a.z) ? float3(n.zy / a.x,n.x > 0 ? 1 : 2)
        : (a.y >= a.z ? float3(n.xz / a.y,n.y > 0 ? 3 : 4)
                        : float3(n.xy / a.z,n.z > 0 ? 5 : 6));
    float2 uv = (face.xy * 0.5 + 0.5) * _RL_Cells.x;
    uint cell = (uint)face.z * 65536u + (uint)uv.y * 256u + (uint)uv.x;
    uint h = StormBits(cell);
    float phase = _RL_Cells.y + float(h & 65535u) * (12.0 / 65536.0);
    uint tick = (uint)_RL_Cells.z;
    if (phase >= 12) { phase -= 12; tick++; }
    // Electrical activity persists for several minutes, with long quiet
    // spells. In an active cell each 12 s slot has a 16% chance of a
    // discharge (0.8/min). Use independent bits for timing and position.
    tick &= 65535u;
    uint window = ((tick + (h >> 26)) & 65535u) >> 6;
    if (StormBits(h ^ (window * 65537u)) >= 0x50000000u) return nearby;
    if (StormBits(h ^ (tick * 747796405u) ^ 0x9e3779b9u) >= 0x28f5c28fu) return nearby;
    uint bits = StormBits(h + tick * 131071u);
    phase -= float((bits >> 25) & 127u) * (6.0/127.0);
    if (phase < 0 || phase >= 0.61) return nearby;
    float2 centre = 0.32 + float2(bits & 255u,(bits >> 8) & 255u) * (0.36 / 255.0);
    float2 delta = frac(uv) - centre;
    float d2 = dot(delta,delta);
    if (d2 >= 0.10) return nearby;
    // A short return stroke sometimes follows the first discharge.
    float age = phase - (0.09 + float((bits >> 16) & 255u) * (0.16 / 255.0));
    float flash = exp2(-phase*13.5);
    if (age >= 0 && (bits & 0x1000000u) != 0u) flash += 0.72*exp2(-age*19);
    float blur = min(0.024,0.065*footprint*footprint*_RL_Cells.x*_RL_Cells.x);
    float core = 0.008 + blur;
    float glow = 0.008/core * exp2(-d2/core) + 0.23*exp2(-d2*31);
    return nearby + flash * glow * (1-smoothstep(0.055,0.10,d2));
}

float3 LightningRadiance(float pulse, float2 weather, float cosine)
{
    float convection = _RL_Cells.w > 0.5 ? smoothstep(0.54,0.84,weather.y) : 1;
    float deep = smoothstep(0.49,0.81,weather.x) * convection;
    float contrast = 1 - 0.82*smoothstep(-0.09,0.20,cosine);
    return float3(0.63,0.76,1.0) * (pulse*deep*contrast*1.75);
}
