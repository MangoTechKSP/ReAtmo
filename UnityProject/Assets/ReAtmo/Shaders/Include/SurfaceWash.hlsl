// Signed strength selects dry dust or water spray. Reuse depth and camera
// uniforms from the precipitation pass. No particle objects or extra RT.
#include "Precipitation.hlsl"
float4 _RE_Wash[4];
float4 _RE_SprayVelocity[4];
float _RE_WashTime;
float4 _RE_Surface, _RE_Snow;

Drop WashVert(uint vertex:SV_VertexID)
{
    uint id=vertex/6u, k=vertex%6u;
    float4 spray=_RE_SprayVelocity[id/96u];
    bool droplet=id%96u>=48u;
    // Only ballistic spray uses the second half. Reject it before the
    // weather fetch, random sequence and trajectory work for dust or steam.
    UNITY_BRANCH if(droplet && spray.w<=0)
    {
        Drop hidden=(Drop)0;
        hidden.vertex=float4(3,3,0,1);
        return hidden;
    }
    float4 source=_RE_Wash[id/96u];
    float3 seed=DropRandom(id+375u);
    float water=step(source.w,0);
    float power=abs(source.w);
    float age=frac(_RE_WashTime*(0.65+seed.x*0.51+0.31*water)+seed.z);
    float sn,cs;
    sincos(6.2831853*(seed.y+0.07*age),sn,cs);
    float3 up=normalize(_RA_CamPos.xyz);
    float3 x=normalize(cross(up,abs(up.z)<0.8 ? float3(0,0,1) : float3(0,1,0)));
    float3 dir=cs*x+sn*cross(x,up);
    float radial=(0.45+age*(9-3*water))*(0.36+power)*(0.65+0.5*seed.x);
    float lift=lerp(age*(1.0+2.0*seed.x),age*(1-age)*(5.5+6*seed.x),water);
    float3 center=source.xyz+dir*radial+up*(0.12+lift*power)+_RE_Wind.xyz*(age*age*0.34);
    float radius=(0.55+2.1*age)*(0.7+power)*(1-0.22*water);
    if(spray.w>0)
    {
        float launch=(3.4+5.1*seed.x)*power;
        float duration=clamp(2*launch/spray.w,0.18,2.8);
        age=frac(_RE_WashTime/duration+seed.z);
        float t=duration*age;
        center=source.xyz+(spray.xyz+dir*(0.7+2.4*seed.y)*(droplet?1.52:1))*t
            +up*(0.16+t*(launch-0.5*spray.w*t))+_RE_Wind.xyz*(0.13*t*t);
        radius=(0.14+age*0.87)*(0.44+seed.x)*power;
        if(droplet) radius=(0.036+0.084*seed.y)*power;
    }
    // Negative w uses the same billboards for boiling surface moisture.
    // Read the actual impact column here, including on GPUs without CPU feedback.
    else if(spray.w<0)
    {
        float2 film=_RW_Parameters.x>0.5 ? SampleStorm(source.xyz*0.001).yz : _RE_Surface.yz;
        float moisture=smoothstep(0.018,0.32,max(film.x,film.y*_RE_Snow.x));
        if(moisture>0.001)
        {
            water=1;
            power=spray.y*moisture;
            float span=min(-spray.w,6);
            age=frac(_RE_WashTime*(0.54+0.28*seed.x)+seed.z);
            float drift=age*age;
            center=source.xyz+dir*span*(0.12+0.43*seed.x+0.35*age)
                +up*(0.12+age*(1.7+span*0.62)*(0.65+seed.y))
                +_RE_Wind.xyz*(drift*0.39);
            radius=(0.19+0.24*span)*(0.72+1.6*age);
        }
        else power*=spray.x;
    }
    float4 clip=mul(_RE_Clip,float4(center,1));
    float2 corner=float2((k==0u || k==3u || k==5u)?-1:1,k==2u || k>=4u?1:-1);
    clip.xy+=corner*float2(length(_RE_Clip[0].xyz),length(_RE_Clip[1].xyz))*radius*float2(1,0.65+0.24*water);
    clip.y*=_ProjectionParams.x*_RA_Flip.x;
    clip.z=clip.w*0.5;
    Drop o;
    o.vertex=clip; o.uv=corner;
    o.flake=float2(droplet?1:0,seed.x);
    if(clip.w<0.25 || power<=0.001) o.vertex=float4(3,3,0,1);
    float alpha=power*smoothstep(0,0.14,age)*(1-age)*(1-smoothstep(100,240,clip.w));
    o.data=float4(clip.w,alpha,water,saturate(dot(up,_RA_SunDir.xyz)*3));
    return o;
}

float WashNoise(float2 p)
{
    float2 f=frac(p);
    f=f*f*(3-2*f);
    float2 cell=floor(p);
    float4 q=frac((dot(cell,float2(1,47))+float4(0,1,47,48))*0.1031);
    q*=q+33.33;
    q=frac(q*(q+q));
    return lerp(lerp(q.x,q.y,f.x),lerp(q.z,q.w,f.x),f.y);
}

float4 WashFrag(Drop i):SV_Target
{
    float falloff=saturate(1-dot(i.uv,i.uv));
    UNITY_BRANCH if(falloff<=0 || i.data.y<=0) return 0;
    float2 uv=i.vertex.xy/_ScreenParams.xy;
    #if UNITY_UV_STARTS_AT_TOP
        uv.y=1-uv.y;
    #endif
    uv.y=0.5+(uv.y-0.5)*_ProjectionParams.x*_RA_Flip.x;
    float depth=SceneEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(uv,0,0)));
    UNITY_BRANCH if(depth<=i.data.x) return 0;
    float2 washNdc=uv*2-1;
    float3 washView=ViewDirection(washNdc);
    float3 washDir=ViewToWorldDirection(washView);
    if(BehindBody(washDir)) return 0;
    float washG0,washG1;
    if(RaySphere(_RA_CamPos.xyz,washDir,_RA_Radii.x,washG0,washG1) && washG0>0 &&
       i.data.x>washG0*max(-washView.z,1e-4)/max(_RA_Radii.w,1e-6)) return 0;
    float2 p=i.uv*5+float2(i.flake.y*31,-_RE_WashTime*2);
    float turbulence=0.65*WashNoise(p)+0.35*WashNoise(p*3.1);
    float alpha=falloff*falloff*i.data.y*saturate((depth-i.data.x)*1.3)*saturate(2*turbulence-0.23);
    if(i.flake.x>0) alpha=falloff*i.data.y*saturate((depth-i.data.x)*2)*2.6;
    float3 tint=lerp(float3(0.70,0.56,0.39),float3(0.86,0.94,1),i.data.z);
    return float4(tint*(0.12+0.86*i.data.w),0.53*alpha);
}
