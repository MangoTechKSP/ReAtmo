#ifndef REATMO_STORM_FIELD
#define REATMO_STORM_FIELD
Texture2D _RW_Map;
SamplerState re_linear_clamp_sampler;
float4 _RW_East, _RW_North, _RW_Parameters; // enabled, cloud base km, snow fraction, wind shear

// Enabled, surface temperature (K), terrain height (km), dry subcloud fraction.
float4 _RW_Events;
// Blowing snow, lofted dust, sea smoke and spindrift.
float4 _RW_Suspension, _RW_Advection;

float4 SampleStorm(float3 offsetKm)
{
    if (_RW_Parameters.x < 0.5) return 0;
    float2 uv=float2(dot(offsetKm,_RW_East.xyz)+_RW_East.w,dot(offsetKm,_RW_North.xyz)+_RW_North.w);
    return _RW_Map.SampleLevel(re_linear_clamp_sampler,saturate(uv),0)*
        (1-smoothstep(0.44,0.50,max(abs(uv.x-0.5),abs(uv.y-0.5))));
}
#endif
