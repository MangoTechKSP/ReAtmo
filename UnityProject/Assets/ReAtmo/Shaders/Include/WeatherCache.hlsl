#ifndef REATMO_WEATHER_CACHE_INCLUDED
#define REATMO_WEATHER_CACHE_INCLUDED

// RG and BA are consecutive Earth forecasts. The blend runs backwards
// on alternate intervals so the endpoint stays in the same channel pair.
float _RW_ChartMix;

float2 ReadWeather(float4 samplePair)
{
    return lerp(samplePair.rg, samplePair.ba, _RW_ChartMix);
}

// The opposite side of an octahedral fold is the mirror along the edge,
// not the opposite texture border. Only footprints touching a fold need
// extra reads. At the south pole all four corners have equal weight.
float2 OctWeather(sampler2D chart, float2 uv, float lod, float size)
{
    float2 w = 0.5 * saturate(1 - (2 * size * exp2(-lod)) * min(uv.yx,1-uv.yx));
    float4 value = tex2Dlod(chart,float4(uv,0,lod));
    UNITY_BRANCH if (w.x > 0)
        value = lerp(value,tex2Dlod(chart,float4(1-uv.x,uv.y,0,lod)),w.x);
    UNITY_BRANCH if (w.y > 0)
    {
        float4 other = tex2Dlod(chart,float4(uv.x,1-uv.y,0,lod));
        if (w.x > 0) other = lerp(other,tex2Dlod(chart,float4(1-uv,0,lod)),w.x);
        value = lerp(value,other,w.y);
    }
    return ReadWeather(value);
}
#endif
