#include "SeasonalClimate.hlsl"
float4 _RE_Season;
float4 _RW_SnowGlobe; // body-space sunlight, snow sheet width (zero for local weather)
float4x4 _RW_ToLayer;
Texture2D _RW_Settled;
SamplerState rw_linear_clamp_sampler;
float _RW_HasSettled;
float4 _RW_HeightX, _RW_HeightY, _RW_Thermal;
float4 _RW_Centre, _RW_Bake, _RW_BakeEast, _RW_BakeNorth, _RW_PreviousEast, _RW_PreviousNorth;
sampler2D _RW_Previous;

float4 BakeStorm(FullscreenVaryings i):SV_Target
{
    float3 plane=(i.uv.x-0.5)*_RW_BakeEast.xyz+(i.uv.y-0.5)*_RW_BakeNorth.xyz;
    bool globe=_RW_SnowGlobe.w>0;
    float3 body=globe ? OctDecode(i.uv) : normalize(_RW_Centre.xyz+plane);
    float seasonal=SeasonalKelvin(body.y,_RE_Season.x);
    float prior=0;
    UNITY_BRANCH if(globe)
    {
        if(_RW_Bake.z>0) prior=tex2Dlod(_RW_Previous,float4(i.uv,0,0)).r;
        // Warm, bare regions need neither the cloud column nor a melt step.
        if(seasonal>=275 && prior<=0) return 0;
    }
    float3 dir=normalize(mul((float3x3)_RW_ToLayer,body));
    float2 weather=LayerWeather(dir,0.55/_RW_Centre.w);
    float cover=weather.x;
    float optical=0;
    if(cover>0.30)
    {
        float depth=_RV_Shell.y-_RV_Shell.x;
        float r=_RV_Shell.x+depth*0.24;
        optical+=Density(dir*r,r,0.30,float2(0.85,0),false,0)*0.34;
        r+=depth*0.22;
        optical+=Density(dir*r,r,0.35,float2(0.85,0),false,0)*0.39;
        r+=depth*0.20;
        optical+=Density(dir*r,r,0.45,float2(0.85,0),false,0)*0.57;
    }
    float cloudDepth=optical*_RV_Shell.w*_RW_Bake.w;
    float rain=smoothstep(0.40,1.35,cloudDepth)*smoothstep(0.33,0.61,cover)*
        smoothstep(1.15,3.3,_RW_Bake.w);
    if (_RV_Morphology > 0)
    {
        float convective = smoothstep(0.38,0.81,weather.y);
        float rainSheet = (1-smoothstep(0.08,0.32,weather.y))*smoothstep(0.63,0.92,cover);
        rain *= _RV_Morphology > 1.5 ? 0 : max(convective, rainSheet*0.46);
    }
    float2 accumulated=0;
    if(globe) accumulated.y=prior;
    else if(_RW_Bake.z>0)
    {
        float2 uv=float2(dot(plane,_RW_PreviousEast.xyz)+_RW_PreviousEast.w,
                        dot(plane,_RW_PreviousNorth.xyz)+_RW_PreviousNorth.w);
        if(all(uv>0) && all(uv<1)) accumulated=tex2Dlod(_RW_Previous,float4(uv,0,0)).gb;
        else if(_RW_HasSettled>0) accumulated.y=_RW_Settled.SampleLevel(rw_linear_clamp_sampler,OctEncode(body),0).r;
    }
    float kelvin=_RW_Thermal.z>0 ? _RW_Thermal.z : 275-6*_RW_Bake.y;
    if (_RE_Season.y>0.5)
    {
        // Both charts sample the same sea-level temperature. The local
        // chart adds the height of the actual receiver, never the camera.
        kelvin=seasonal;
    }
    if (_RW_Thermal.x>0)
    {
        float2 uv=float2(dot(plane,_RW_HeightX.xyz)+_RW_HeightX.w,dot(plane,_RW_HeightY.xyz)+_RW_HeightY.w);
        float edge=max(abs(uv.x-0.5),abs(uv.y-0.5));
        float terrain=GroundHeight(tex2Dlod(_RV_Terrain,float4(saturate(uv),0,0)).r);
        float local=1-smoothstep(0.37,0.49,edge);
        if (_RE_Season.y>0.5) kelvin-=6.5*max(0,lerp(_RW_Thermal.y,terrain,local));
        else kelvin-=(terrain-_RW_Thermal.y)*6.5*local;
        float top=_RV_Shell.y-_RW_Centre.w;
        rain*=1-local*smoothstep(top-0.45,top,terrain);
    }
    else if(!globe && _RE_Season.y>0.5) kelvin-=6.5*max(0,_RW_Thermal.y);
    float frozen=SeasonalFreeze(kelvin);
    // Returning to an existing snowpack must not freeze-filter the stored
    // amount a second time. The melt step handles thawing ground.
    if(_RW_Bake.z<0) accumulated.y=tex2Dlod(_RW_Previous,float4(OctEncode(body),0,0)).r;
    float snow=rain*frozen;
    float liquid=rain-snow;
    float sun=globe || _RE_Season.y>0.5 ? saturate(dot(body,_RW_SnowGlobe.xyz)) : _RW_Thermal.w;
    float melt=min(accumulated.y,_RW_Bake.x*(0.002+0.007*sun+0.006*liquid)
        *smoothstep(272.4,277.4,kelvin));
    // Melt becomes surface water. Rain wets the ground; snow leaves a thin
    // damp film. After precipitation stops, warm sun evaporates that water.
    float falling=liquid+snow;
    float dry=(1-smoothstep(0.015,0.10,falling))*(0.0035+0.016*sun)*smoothstep(273.2,291,kelvin);
    accumulated.x=saturate(accumulated.x+melt+_RW_Bake.x*(liquid*0.034+snow*0.003-dry));
    accumulated.y=saturate(accumulated.y+_RW_Bake.x*snow*0.012-melt);
    if(globe) return accumulated.y;
    return float4(rain,accumulated,saturate(cloudDepth*0.38));
}
