#ifndef REATMO_INLAND_ICE
#define REATMO_INLAND_ICE
// Only sample the small, body-anchored survey of enclosed water. There is
// no global temperature threshold that can accidentally freeze an ocean.
Texture2D _RE_InlandMask;
float4 _RE_InlandEast, _RE_InlandNorth, _RE_InlandState;

// Return a fracture's edge distance and the random frost of its own plate.
float2 IceFloes(float2 p)
{
    float2 cell=floor(p), f=frac(p);
    float nearD=4, nextD=4, frost=0;
    UNITY_LOOP for(int index=0;index<9;index++)
    {
        float2 k=float2(index%3,index/3)-1;
        float2 rnd=float2(Hash21(cell+k),Hash21(cell+k+23.1));
        float2 d=k+0.17+0.66*rnd-f;
        float dist=dot(d,d);
        nextD=min(nextD,max(nearD,dist));
        frost=dist<nearD ? rnd.y : frost;
        nearD=min(nearD,dist);
    }
    return float2(sqrt(nextD)-sqrt(nearD),frost);
}

float3 InlandWater(float3 water,float3 off,float metres,float3 sky,float sun,float beam,float incidence)
{
    float2 uv=float2(dot(off,_RE_InlandEast.xyz)+_RE_InlandEast.w,
                     dot(off,_RE_InlandNorth.xyz)+_RE_InlandNorth.w);
    float edge=max(abs(uv.x-0.5),abs(uv.y-0.5));
    if(edge>=0.49) return water;
    float4 lake=_RE_InlandMask.SampleLevel(re_linear_clamp_sampler,uv,0);
    float mask=smoothstep(0.06,0.82,lake.r)*(1-smoothstep(0.35,0.49,edge));
    if(mask<0.001) return water;
    float pack=_RE_InlandState.x;
    float thaw=_RE_InlandState.y;
    float sheet=max(pack,0.55*thaw);
    float detail=1-smoothstep(0.42,2.7,metres);
    float frost=0.55, ridge=0;
    UNITY_BRANCH if(detail>0)
    {
        float2 dir=lake.ba*2-1;
        dir*=rsqrt(max(0.1,dot(dir,dir)));
        float3 world=mul((float3x3)_RE_Body,off*1000)+_RE_Anchor.xyz;
        float3 e=mul((float3x3)_RE_Body,normalize(_RE_InlandEast.xyz));
        float3 n=mul((float3x3)_RE_Body,normalize(_RE_InlandNorth.xyz));
        float2 p=float2(dot(world,e),dot(world,n));
        float snow=Noise2(p*0.046)+0.23*(Noise2(p*0.39)-0.5);
        float flow=saturate(lake.g)*thaw;
        float2 uvToKm=float2(length(_RE_InlandEast.xyz),length(_RE_InlandNorth.xyz));
        float stop=1-_RE_InlandMask.SampleLevel(re_linear_clamp_sampler,uv+dir*uvToKm*0.18,0).g;
        float jam=flow*smoothstep(0.10,0.71,stop);
        float2 q=(p+2.7*(snow-0.5))*0.17;
        // Stagger two drifting populations so a clock wrap never resets a
        // visible floe. Slow moving ice bunches against bends and narrows.
        float t=frac(_RE_InlandState.z/64.0);
        float2 motion=dir*flow*(2.6-1.96*jam);
        float2 plates=IceFloes(q-motion*(t-0.5));
        UNITY_BRANCH if(flow>0.001)
            plates=lerp(IceFloes(q-motion*(frac(t+0.5)-0.5)),plates,1-abs(2*t-1));
        float aa=clamp(metres*0.18,0.009,0.25);
        float gap=lerp(0.006,0.18,thaw)*(1-0.76*jam);
        float solid=smoothstep(gap-aa,gap+aa,plates.x);
        float broken=smoothstep(0.02,0.48,pack+thaw*(0.67+0.23*jam)
            +0.37*(snow-0.5)+thaw*0.7*(plates.y-0.5));
        sheet=lerp(sheet,broken*lerp(0.73*(1-thaw),1,solid),detail);
        frost=lerp(frost,saturate(0.8*snow+0.28*plates.y+0.25*jam),detail);
        ridge=detail*solid*(1-smoothstep(gap+aa,gap+0.06+aa,plates.x))*(0.18+0.55*jam);
    }
    float3 ice=lerp(float3(0.12,0.26,0.32),float3(0.82,0.91,0.95),frost)+ridge;
    float3 light=sky*0.52+(0.035+0.64*sun*beam);
    float3 lit=lerp(ice*light,sky,0.09+0.37*pow(saturate(1-incidence),4));
    return lerp(water,LinearToTarget(lit),saturate(mask*sheet));
}
#endif
