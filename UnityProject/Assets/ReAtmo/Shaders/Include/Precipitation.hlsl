// One draw, no particle objects, no persistent buffers. Positions repeat
// in three nested volumes, anchored to the rotating planet in metres.
float4x4 _RE_Body;
float4 _RE_Weather,_RE_Wind,_RE_Anchor,_RE_CamMotion;
int _RE_JetCount;
float4 _RE_JetStart[4],_RE_JetVector[4];
#include "StormField.hlsl"
struct Drop
{
    float4 vertex : SV_POSITION;
    float2 uv : TEXCOORD0;
    float4 data : TEXCOORD1;
    float2 flake : TEXCOORD2; // tumble angle and projected radius
};
float3 DropRandom(uint idx)
{
    float3 p=frac((float(idx)+0.5)*float3(0.1031,0.1030,0.0973));
    p+=dot(p,p.yzx+33.33);
    return frac((p.xxy+p.yzz)*p.zyx);
}
Drop DropVert(uint vertex:SV_VertexID)
{
    uint id=vertex/6u, k=vertex%6u;
    float3 rnd=DropRandom(id);
    float3 shape=DropRandom(id+91721u);
    float box=id%10u<2u ? 8 : id%10u<6u ? 32 : 128;
    float3 up=normalize(_RA_CamPos.xyz);
    // Match the local weather phase used by the lens, haze and particle budget.
    float snowFraction=_RW_Parameters.x>0.5 ? _RW_Parameters.z :
        _RE_Weather.y/max(0.0001,_RE_Weather.x+_RE_Weather.y);
    float snow=1-step(snowFraction,shape.z);
    float3 velocity=lerp(0.48,0.81,snow)*_RE_Wind.xyz - up*lerp(6+3*shape.x,0.55+1.1*shape.y,snow);
    float kind=snow; // 0 rain, 1 snow, 2 hail, 3 graupel, 4 drizzle, 5 wet aggregates
    float gust=0;
    float4 eventColumn=0;
    UNITY_BRANCH if(_RW_Events.x>0 && _RW_Parameters.x>0.5)
    {
        // The 128 m lattice fits well inside a single 1.5 km weather cell.
        // Use its centre for phase selection and reuse the same chart fetch.
        eventColumn=SampleStorm(0);
        float rate=eventColumn.r;
        float deep=smoothstep(0.54,0.91,eventColumn.a)*smoothstep(0.50,0.94,rate);
        float cold=1-smoothstep(271,280,_RW_Events.y);
        float seed=frac(shape.x*7.19+shape.y*3.43);
        float hail=deep*(1-cold)*(1-smoothstep(292,301,_RW_Events.y))*0.32;
        float graupel=cold*smoothstep(0.16,0.70,rate)*smoothstep(0.30,0.69,eventColumn.a)*0.66;
        float wet=1-smoothstep(0.7,3.8,abs(_RW_Events.y-273.15));
        if(seed<hail || seed<hail+graupel)
        {
            bool hard=seed<hail;
            kind=hard ? 2 : 3;
            float fall=hard ? 13+12*shape.y : 1.7+2.3*shape.y;
            velocity=(hard ? 0.24 : 0.68)*_RE_Wind.xyz-up*fall;
        }
        else if(snow>0 && seed<wet)
        {
            kind=5;
            velocity=0.74*_RE_Wind.xyz-up*(1.05+1.35*shape.y);
        }
        else if(snow==0 && seed<(1-smoothstep(0.07,0.32,rate))*(1-cold))
        {
            kind=4;
            velocity=0.87*_RE_Wind.xyz-up*(0.75+1.35*shape.y);
        }
        gust=smoothstep(6,17,_RW_Parameters.w)*smoothstep(0.30,0.88,rate);
    }
    float3 advect=mul((float3x3)_RE_Body,velocity);
    // Anchor is the camera in body metres and is rewritten every frame.
    // The lattice stays planet-fixed, so a still camera sees only falling
    // drops, while cockpit flight subtracts a moving anchor and the same
    // drops stream backward through the view.
    float3 pos=(frac(rnd+(advect*_RE_Weather.w-_RE_Anchor.xyz)/box)-0.5)*box;
    float fade=1-smoothstep(0.34,0.50,max(abs(pos.x),max(abs(pos.y),abs(pos.z)))/box);
    float3 center=mul(pos,(float3x3)_RE_Body);
    // Integrate gusts over a bounded displacement. Multiplying a varying
    // gust speed by universal time would teleport the entire particle field.
    if(gust>0)
    {
        float wave=_RE_Weather.w*(6.283185*863/4096)+dot(rnd,float3(1.7,0.9,2.1));
        center+=_RE_Wind.xyz*(0.064*gust*sin(wave));
        velocity+=_RE_Wind.xyz*(0.085*gust*cos(wave));
    }
    if(kind==1 || kind==5)
    {
        float3 sway=sin(_RE_Weather.w*(1.3+shape.x)+rnd*6.283185);
        sway-=up*dot(up,sway);
        center+=sway*(0.095+0.17*shape.y);
    }
    if(_RW_Parameters.x>0.5)
    {
        float altitude=length(_RA_CamPos.xyz)-_RA_Radii.x + 0.001*dot(center,up);
        float4 storm=eventColumn;
        UNITY_BRANCH if(_RW_Events.x<=0) storm=SampleStorm(center*0.001);
        fade*=smoothstep(0.02,0.5,storm.r)*(1-smoothstep(_RW_Parameters.y-0.1,_RW_Parameters.y+0.25,altitude));
    }
    // Deflect only nearby drops. Never multiply a moving nozzle by world time.
    UNITY_LOOP for(int j=0;j<_RE_JetCount;j++)
    {
        float4 jet=_RE_JetVector[j];
        float3 d=center-_RE_JetStart[j].xyz;
        float z=dot(d,jet.xyz);
        float reach=clamp(jet.w*0.84,6,85);
        if(z<=0 || z>=reach) continue;
        float w=_RE_JetStart[j].w+0.16*z;
        float3 radial=d-jet.xyz*z;
        float r2=dot(radial,radial)/(w*w);
        float f=saturate(1-0.16*r2);
        float speed=min(115,jet.w/w)*saturate(3*(1-z/reach))*f*f/(1+r2);
        float3 gust=(jet.xyz+radial*(0.09/w))*speed;
        velocity+=gust*0.55;
        center+=gust*(0.012+0.016*shape.y);
    }
    float4 clip=mul(_RE_Clip,float4(center,1));
    // The anchor's fourth component carries the cabin clearance in metres.
    // Reject whole quads using the centre shared by all six vertices. The
    // margin covers the longest 21 px half-streak plus its projected width.
    float nearDrop = max(0.4, _RE_Anchor.w);
    UNITY_BRANCH if (clip.w <= nearDrop || fade < 0.001 ||
        any(abs(clip.xy) > clip.w * (1.0 + 52.0 / _ScreenParams.xy)))
    {
        Drop hidden = (Drop)0;
        hidden.vertex = float4(3,3,0,1);
        return hidden;
    }
    // Streaks follow airspeed relative to the camera. Positions stay on
    // the planet lattice, so a parked camera does not make drops crawl.
    float3 camVel=mul(_RE_CamMotion.xyz,(float3x3)_RE_Body);
    float3 relative=velocity-camVel;
    float stretch=0.006+0.011*shape.z+0.0035*saturate(length(camVel)*0.018);
    float4 tail=mul(_RE_Clip,float4(center-relative*stretch,1));
    float2 delta=(tail.xy/max(0.1,tail.w)-clip.xy/max(0.1,clip.w))*_ScreenParams.xy*0.5;
    float len=max(length(delta),0.001);
    float2 dir=len<0.002 ? float2(0,1) : delta/len;
    float width=clamp((0.38+shape.y*0.56)*2.4/max(1,clip.w),0.69,1.48);
    if(snow>0) width=clamp((0.0028+shape.x*shape.x*0.010)/(_RA_March.z*max(0.7,clip.w)),0.74,5.6);
    float aspect=lerp(clamp(len*0.5,1,21),width,snow);
    if(kind==2 || kind==3)
    {
        float diameter=kind==2 ? 0.004+0.010*shape.y : 0.001+0.003*shape.y;
        width=clamp(diameter/(_RA_March.z*max(0.7,clip.w)),0.74,4.5);
        aspect=width+min(0.22*len,width*1.3);
    }
    else if(kind==4) { width*=0.78; aspect=clamp(len*0.26,0.85,5); fade*=0.55; }
    else if(kind==5) { width*=1.36; aspect=width*1.13; }
    float2 corner=float2((k==0u || k==3u || k==5u)?-1:1,k==2u || k>=4u?1:-1);
    float2 offset=dir*corner.y*aspect+float2(dir.y,-dir.x)*width*corner.x;
    clip.xy+=offset*(2/_ScreenParams.xy)*clip.w;
    clip.y*=_ProjectionParams.x*_RA_Flip.x;
    clip.z=clip.w*0.5;
    Drop o;
    o.vertex=clip; o.uv=corner;
    o.flake=float2(rnd.x*6.283185+_RE_Weather.w*(shape.y-0.5)*3,width);
    o.data=float4(clip.w,fade*(0.19+0.19*shape.z)*smoothstep(nearDrop,nearDrop+1.1,clip.w),kind,saturate(dot(up,_RA_SunDir.xyz)*3));
    return o;
}
float4 DropFrag(Drop i):SV_Target
{
    float2 uv=i.vertex.xy/_ScreenParams.xy;
    #if UNITY_UV_STARTS_AT_TOP
        uv.y=1-uv.y;
    #endif
    uv.y=0.5+(uv.y-0.5)*_ProjectionParams.x*_RA_Flip.x;
    float terrain=SceneEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(uv,0,0)));
    clip(terrain-i.data.x);
    float2 dropNdc=uv*2-1;
    float3 dropView=ViewDirection(dropNdc);
    float3 dropDir=ViewToWorldDirection(dropView);
    if(BehindBody(dropDir)) clip(-1);
    float dropG0,dropG1;
    if(RaySphere(_RA_CamPos.xyz,dropDir,_RA_Radii.x,dropG0,dropG1) && dropG0>0)
        clip(dropG0*max(-dropView.z,1e-4)/max(_RA_Radii.w,1e-6)-i.data.x);
    float profile=saturate(1-dot(i.uv,i.uv));
    float kind=i.data.z;
    if(kind==1 && i.flake.y>1.5)
    {
        // Six irregular lobes only on resolved flakes. Distant flakes
        // keep an area-filtered core instead of shimmering spokes.
        float sn,cs;
        sincos(i.flake.x,sn,cs);
        float2 p=float2(dot(i.uv,float2(cs,sn)),dot(i.uv,float2(-sn,cs)));
        p.y*=1.0+0.58*abs(sn);
        float r=length(p);
        float x=p.x/max(0.001,r);
        float arms=abs(x*(4*x*x-3));
        float edge=0.51+0.36*arms*arms+0.08*p.x;
        float aa=0.72/i.flake.y;
        profile=lerp(profile,1-smoothstep(edge-aa,edge+aa,r),smoothstep(1.5,3.8,i.flake.y));
    }
    if(kind==5 && i.flake.y>1.5)
    {
        float2 axis=float2(cos(i.flake.x),sin(i.flake.x));
        float2 lobe=i.uv+axis*0.33;
        profile=max(profile,0.74*saturate(1-2.7*dot(lobe,lobe)));
    }
    float frozen=(kind==0 || kind==4) ? 0 : 1;
    float alpha=profile*i.data.y*lerp(1,2.45,frozen)/(1+0.014*i.data.x);
    if(kind==2 || kind==3)
    {
        // Clear ice has a cool translucent core and a compact glint.
        // Rimed snow pellets scatter more uniformly.
        float2 glint=i.uv-float2(0.24,0.30);
        float shine=saturate(1-6*dot(glint,glint));
        float3 pellet=kind==2 ? float3(0.59,0.75,0.84)+0.60*shine*shine : float3(0.90,0.94,0.96);
        return float4(pellet*(0.17+0.83*i.data.w+_RE_Weather.z),saturate(alpha*(kind==2 ? 0.86 : 1.12)));
    }
    return float4(lerp(float3(0.79,0.85,0.91),float3(0.91,0.96,1),frozen)*
        (0.17+0.83*i.data.w+_RE_Weather.z),alpha);
}
