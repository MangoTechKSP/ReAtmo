// World-space weather and water share the existing scene colour and depth.
float4 _RE_Swell[5], _RE_Origin, _RE_Surface, _RE_Weather, _RE_Wind, _RE_Patch, _RE_Sea, _RE_Drift, _RE_Strike, _RE_Anchor, _RE_Season;
float4 _RE_CamMotion, _RE_SurfaceFlow, _RE_Lens;
int _RE_HeatCount;
float4 _RE_HeatPoint[8], _RE_HeatState[8], _RE_HeatBounds;
#include "StormField.hlsl"
#include "SeasonalClimate.hlsl"
float4x4 _RE_Body;
sampler2D _RE_Waves, _RE_Mirror;
Texture2D _RE_Ripples, _RE_Sky, _RE_WaterTrail;
UNITY_DECLARE_TEX2DARRAY(_RE_OceanSpectrum);
float _RE_SpectralOcean, _RE_SceneReflection, _RE_WaterClearance, _RE_OceanDaylight;

float2 SpectrumWarp(float2 metres)
{
    // Break the short tiles with a larger, stationary field. All periods
    // divide the moving ocean origin's 4096 m wrap.
    return tex2Dlod(_RE_Waves,float4(metres/512.0,0,2.0)).xy-0.5;
}

float2 BroadSpectrumUV(float2 metres, float2 warp)
{
    return (metres + warp * 51.0) / 64.0;
}

float4 SpectrumAt(float2 metres, float footprint)
{
    float broadWeight = 1.0 - smoothstep(1.1,5.0,footprint);
    if (broadWeight <= 0.0) return 0;
    float2 warp = SpectrumWarp(metres);
    float mip = log2(max(1.0, footprint));
    float4 broad = UNITY_SAMPLE_TEX2DARRAY_LOD(_RE_OceanSpectrum,
        float3(BroadSpectrumUV(metres,warp),0), min(6.0,mip));
    float fineWeight = 1.0-smoothstep(0.12,0.9,footprint);
    if (fineWeight > 0.0)
    {
        float2 fine = metres + warp.yx * float2(22.0,-25.0);
        float4 shortWave = UNITY_SAMPLE_TEX2DARRAY_LOD(_RE_OceanSpectrum,
            float3(float2(fine.y,-fine.x)/8.0,1), min(6.0,log2(max(1.0,footprint*8.0))));
        shortWave.xy = float2(-shortWave.y,shortWave.x);
        broad += fineWeight * shortWave;
    }
    return broad * broadWeight;
}

float WaterSpecular(float3 n, float3 view, float3 light, float roughness)
{
    float nl=saturate(dot(n,light)), nv=saturate(dot(n,view));
    float3 h=normalize(light+view);
    float nh=saturate(dot(n,h));
    float alpha2=roughness*roughness;
    float d=1.0+(alpha2-1.0)*nh*nh;
    float ggx=alpha2/max(1e-6,3.14159265*d*d);
    float v=nl*sqrt(alpha2+(1-alpha2)*nv*nv);
    float l=nv*sqrt(alpha2+(1-alpha2)*nl*nl);
    float fresnel=0.0204+0.9796*pow(1.0-saturate(dot(view,h)),5.0);
    return min(2.2,ggx*fresnel*nl/max(0.06,2*(v+l)));
}
float4 _RE_TrailOrigin;
float4 _RE_Snow, _RE_SnowExclusion; // enabled, displaced terrain, ocean, reference height; vessel sphere
float3 _RE_TrailEast,_RE_TrailNorth;

float Hash21(float2 v)
{
    float3 q=frac(v.xyx*float3(0.1031,0.11369,0.13787));
    q+=dot(q,q.yzx+19.19);
    return frac((q.x+q.y)*q.z);
}

float Noise2(float2 p)
{
    float2 k=floor(p),f=frac(p); f=f*f*(3-2*f);
    return lerp(lerp(Hash21(k),Hash21(k+float2(1,0)),f.x),
                lerp(Hash21(k+float2(0,1)),Hash21(k+1),f.x),f.y);
}

// Interpolated value and analytic derivatives, in lattice units.
// Use a single set of corners for both sides of each wind-carved rib.
float3 SnowRelief(float2 p)
{
    float2 k=floor(p), f=frac(p);
    float2 w=f*f*(3-2*f);
    float a=Hash21(k), b=Hash21(k+float2(1,0));
    float c=Hash21(k+float2(0,1)), d=Hash21(k+1);
    float2 slope=float2(lerp(b-a,d-c,w.y),lerp(c-a,d-b,w.x));
    return float3(lerp(lerp(a,b,w.x),lerp(c,d,w.x),w.y)-0.5,slope*6*f*(1-f));
}

// Deposits have a long axis. Keep it anchored to the terrain instead
// of rotating the entire bed every time the local wind changes.
float SnowDrift(float2 coord, float pitch)
{
    float2 p=float2(0.86*coord.x+0.51*coord.y,0.86*coord.y-0.51*coord.x);
    float broad=Noise2(p*float2(0.009,0.015));
    float bank=Noise2(p*float2(0.028,0.071)+broad*1.25);
    float v=0.52*broad+0.48*bank;
    UNITY_BRANCH if(pitch<2.8)
    {
        float ridge=Noise2(p*float2(0.097,0.36)+bank*1.8);
        v+=0.16*(ridge-0.5)*(1-smoothstep(0.52,2.8,pitch));
    }
    return v;
}

// Filter the extent of the snowfield separately from the texture on it.
// The transition widens as a pixel starts to cover the entire margin.
float SnowExtent(float load,float drift,float incline,float shelter,float pitch)
{
    float slopeLoss=(1-smoothstep(0.36,0.94,incline))*0.30;
    float deposit=load+((drift-0.5)*0.82+shelter*0.09)*(1-smoothstep(0.32,0.78,load));
    float aa=0.006+0.018*smoothstep(0.02,0.45,pitch)+0.12*smoothstep(0.45,8,pitch);
    float edge=0.23+slopeLoss;
    return smoothstep(edge-aa,edge+aa,deposit)*smoothstep(0.008,0.095,load);
}

float2 ProjectScreen(float3 relative,out float eye)
{
    float4 clip=mul(_RE_Clip,float4(relative,1));
    eye=clip.w;
    return clip.xy/max(clip.w,1e-6)*0.5+0.5;
}
float2 CopyUV(float2 uv)
{
    float y=_ProjectionParams.x*_RA_Flip.x;
    #if UNITY_UV_STARTS_AT_TOP
        y=-y;
    #endif
    y*=1-2*_RA_Flip.y;
    uv.y=(uv.y-0.5)*y+0.5;
    return uv;
}

// Trace only puddle pixels. Ray distances are metres in the local camera.
// A depth crossing is refined before testing thickness to reject silhouettes.
float4 PoolReflection(float3 origin,float3 reflected,float4 fallback)
{
    float start=max(0.12,0.006*length(origin)), travel=start, prev=0;
    UNITY_LOOP for(int k=0;k<15;k++)
    {
        float eye;
        float2 uv=ProjectScreen(origin+reflected*travel,eye);
        if(eye<0.05 || any(uv<0) || any(uv>1)) break;
        float z=SceneEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(uv,0,0)));
        if(eye>z && z>0 && k>0)
        {
            float end=travel;
            UNITY_UNROLL for(int j=0;j<4;j++)
            {
                float mid=(prev+end)*0.5;
                float2 sampleUV=ProjectScreen(origin+reflected*mid,eye);
                float depth=SceneEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(sampleUV,0,0)));
                if(eye>depth) {end=mid; uv=sampleUV; z=depth;} else prev=mid;
            }
            float hitW;
            ProjectScreen(origin+reflected*end,hitW);
            if(hitW-z<max(0.38,hitW*0.025))
            {
                float fade=saturate(24*min(min(uv.x,uv.y),min(1-uv.x,1-uv.y)));
                return lerp(fallback,float4(tex2Dlod(_RA_SceneCopy,float4(CopyUV(uv),0,0)).rgb,1),fade);
            }
            break;
        }
        prev=travel;
        travel=travel*1.52+start;
    }
    return fallback;
}

float4 TraceWater(FullscreenVaryings i):SV_Target
{
    PlanetRay ray=BuildPlanetRay(i);
    if(!ray.hasSurface || ray.surfaceT>0.20 || ray.surfaceT<0.002) return 0;
    float3 up=normalize(ray.origin);
    float3 contactPos=ray.dir*ray.surfaceT;
    if(abs(length(ray.origin+contactPos)-_RA_Radii.x)>0.003) return 0;
    float3 r=reflect(ray.dir,up);
    if(dot(r,up)<0.025) return 0;
    return PoolReflection(contactPos*1000+up*0.03,r,0);
}

// A 384 x 96 upper hemisphere. It contains the scattering solution and
// the visible portion of the actual cloud buffers. No reflected camera.
float3 ReflectedSky(float3 dir,float3 up,float3 east,float3 north)
{
    float2 uv=float2(atan2(dot(dir,east),dot(dir,north))*(0.5/RA_PI)+0.5,sqrt(saturate(dot(dir,up))));
    return _RE_Sky.SampleLevel(re_linear_clamp_sampler,saturate(uv),0).rgb;
}
float2 WindSlope(float2 p, float footprint, float rain, out float2 swellTap)
{
    float longSpeed=length(_RE_Sea.xy),speed=length(_RE_Sea.zw);
    float2 wind=_RE_Sea.xy/max(longSpeed,0.01);
    float2 crossWind=float2(wind.y,-wind.x);
    float lod=log2(max(0.001,footprint*512));
    // Integer transforms with different rotations preserve the world-origin
    // wrap. Their angular spectra and drifting phases break up regular rows.
    float2x2 skewA=float2x2(3,1,-1,3),skewB=float2x2(1,-2,2,1);
    float swellLod=max(2,lod-11);
    float4 rawSwell=tex2Dlod(_RE_Waves,float4((p-_RE_Drift.xy)/2048,0,swellLod));
    swellTap=float2(rawSwell.z,swellLod);
    float4 swell=rawSwell-0.5;
    p+=swell.xy*24.0;
    float4 a=tex2Dlod(_RE_Waves,float4((p-_RE_Drift.xy)/256,0,max(0,lod-8)))-0.5;
    float4 b=tex2Dlod(_RE_Waves,float4(mul(skewA,(p-_RE_Drift.xy*0.5)/256)+a.xy*0.081,0,max(0,lod-6.25)))-0.5;
    float4 c=tex2Dlod(_RE_Waves,float4(mul(skewB,(p-_RE_Drift.zw)/64)+b.zw*0.091,0,max(0,lod-4.8)))-0.5;
    float2 capillary=0;
    if(footprint<0.37)
        capillary=(tex2Dlod(_RE_Waves,float4((p-_RE_Drift.zw*0.25)/8+c.xy*0.093,0,max(0,lod-3.0))).xy-0.5)*
            (1-smoothstep(0.10,0.37,footprint));
    float envelope=0.78+0.51*smoothstep(-0.20,0.19,a.x+a.w);
    float2 broad=(swell.zw*0.24+a.zw*0.47+b.xy*0.42)*saturate(longSpeed*0.12);
    broad-=0.33*crossWind*dot(broad,crossWind);
    float2 ripples=(c.zw*0.38+capillary*0.25)*saturate(speed*0.14+rain*0.27);
    return (broad+ripples)*envelope;
}

float Bolt(float3 dir,float3 up,float3 east,float3 north,float altitude,float depth)
{
    float3 toward=east*_RE_Strike.x+north*_RE_Strike.y;
    float facing=dot(dir,toward);
    if(facing<0.15 || facing*depth<_RE_Strike.z) return 0;
    float h=altitude+_RE_Strike.z*dot(dir,up)/facing;
    if(h<0 || h>2.3) return 0;
    float x=_RE_Strike.z*dot(dir,cross(toward,up))/facing;
    float s=h+_RE_Strike.w*52;
    x+=0.16*(Noise2(float2(3*s,2))-0.5)+0.071*(Noise2(float2(14*s,4))-0.5)+0.015*(Noise2(float2(s*55,7))-0.5);
    float d=min(abs(x),abs(x-(1.3-h)*0.3+0.017*(Noise2(float2(s*38,2))-0.5))+0.0008+max(0,h-1.3)+max(0,0.66-h));
    return (0.46*exp(-d*370)+0.055*exp(-d*22))*(1-smoothstep(1.2,2.3,h));
}

#include "AirOptics.hlsl"

float2 OceanPlane(float3 hit,float3 east,float3 north)
{
    return 1000*float2(dot(hit,east),dot(hit,north));
}

// Altitude above the mean sphere, measured without subtracting two
// large radii. The same wave phases drive intersections and buoyancy.
float SeaAltitude(float3 relative,float3 up,float radius,float eyeAltitude)
{
    float vertical=dot(relative,up);
    return 1000*(eyeAltitude+vertical+dot(relative-up*vertical,relative-up*vertical)/(2*radius));
}

float4 SampleWaterTrail(float3 relative)
{
    if(_RE_TrailOrigin.w<=0) return 0;
    float3 q=(relative-_RE_TrailOrigin.xyz)*_RE_TrailOrigin.w;
    float2 uv=float2(dot(q,_RE_TrailEast),dot(q,_RE_TrailNorth))+0.5;
    if(any(uv<=0) || any(uv>=1)) return 0;
    float4 v=_RE_WaterTrail.SampleLevel(re_linear_clamp_sampler,uv,0);
    // Decode once to physical slopes and metres (WaterTrail.Pack).
    v.yzw=(v.yzw-128.0/255.0)*(255.0/127.0)/float3(2.25,2.25,2.2);
    return v*(1-smoothstep(0.445,0.50,max(abs(uv.x-0.5),abs(uv.y-0.5))));
}

float SeaHeight(float2 at, float2 viewStretch, float footprint, out float2 gradient, out float compression)
{
    gradient = 0;
    compression = 0;
    float height = 0;
    UNITY_UNROLL for (int j = 0; j < 5; j++)
    {
        float4 wave = _RE_Swell[j];
        float k = length(wave.xy);
        float span = footprint * (k + abs(dot(wave.xy, viewStretch)));
        float amplitude = wave.w * (1.0 - smoothstep(0.55, 2.8, span));
        float sn, cs;
        sincos(wave.z + dot(at, wave.xy), sn, cs);
        // First bound harmonic of a travelling gravity wave. Its shorter
        // wavelength is filtered separately to keep distant crests stable.
        float steepness = min(0.18, k * wave.w) * (1.0 - smoothstep(0.35, 1.4, span));
        height += amplitude * (sn + steepness * (sn * sn - 0.5));
        gradient += wave.xy * (amplitude * cs * (1.0 + 2.0 * steepness * sn));
        compression += k * amplitude * sn;
    }
    return height;
}

// ShallowWater.Encode: signed metres, negative centred slope, compression.
float4 PatchAt(float3 relative,float3 east,float3 north)
{
    if(_RE_Patch.w<=0) return 0;
    float3 p=(relative-_RE_Patch.xyz)*_RE_Patch.w;
    float2 q=float2(dot(p,east),dot(p,north));
    float edge=max(abs(q.x),abs(q.y));
    if(edge>=0.48) return 0;
    float4 v=_RE_Ripples.SampleLevel(re_linear_clamp_sampler,q+0.5,0);
    v.rgb=(v.rgb-128.0/255.0)*(255.0/127.0)*float3(0.55,0.8,0.8);
    return v*(1-smoothstep(0.35,0.48,edge));
}

// All lengths are kilometres except the signed height and wave field (metres).
// Neither the pixel footprint nor the angle of view changes the actual surface.
float WaterDistance(float3 p,float3 up,float3 east,float3 north,float eye)
{
    float2 slope;
    float compression;
    float2 at=OceanPlane(p,east,north);
    float h=SeaHeight(at,0,0,slope,compression);
    if (_RE_SpectralOcean > 0.5)
    {
        // Keep the eye on the same interface as CPU effects without reading
        // back the FFT. Restore all short-wave displacement within 40 cm.
        float metresAway=length(p)*1000.0;
        float resolved=smoothstep(0,0.4,metresAway)*(1.0-smoothstep(16.0,48.0,metresAway));
        if (resolved > 0)
        {
            float2 metres = _RE_Origin.xy + at;
            h += 0.55 * resolved * UNITY_SAMPLE_TEX2DARRAY_LOD(_RE_OceanSpectrum,
                float3(BroadSpectrumUV(metres,SpectrumWarp(metres)),0),0).z;
        }
    }
    return SeaAltitude(p,up,_RA_Radii.x,eye)-h-SampleWaterTrail(p).w-PatchAt(p,east,north).r;
}

// Bracket the first crossing from either side of the interface. Relative
// coordinates retain centimetre precision, even with a sub-metre camera.
float IntersectSea(PlanetRay ray,float3 up,float3 east,float3 north,float eye,float meanT,out bool submerged)
{
    float envelope=0.002;
    UNITY_UNROLL for(int k=0;k<5;k++) envelope+=1.09*abs(_RE_Swell[k].w);
    if (_RE_SpectralOcean>0.5) envelope+=0.10;
    if(_RE_Patch.w>0) envelope+=0.55;
    if(_RE_TrailOrigin.w>0) envelope+=0.46;
    float vertical=dot(ray.dir,up);
    submerged=_RE_WaterClearance<0;
    float signSide=submerged ? -1 : 1;
    float toward=-signSide*vertical;
    float gap=eye*signSide-envelope*0.001;
    if(gap>0 && toward<=0) return meanT;
    if(abs(eye)*1000<envelope && (submerged!=(eye<0))) meanT=1e20;
    float first=max(0,gap/max(0.00001,toward));
    if(first>=0.19 || first>ray.sceneT) return meanT;
    float endT=toward>0 ? (eye*signSide+envelope*0.001+0.00004)/toward : 0.12;
    endT=min(min(endT,0.22),ray.sceneT);
    float last=first;
    float residual=first>0 ? signSide*WaterDistance(ray.dir*first,up,east,north,eye) : abs(_RE_WaterClearance);
    if(residual<=0) return first;
    float delta=(endT-first)/8.0;
    if(delta<=0) return 1e20;
    UNITY_LOOP for(int k=1;k<=12;k++)
    {
        // Do not step over the nearest crest when grazing the surface.
        float stepT=min(delta,max(0.00045,0.001*residual/(0.22+abs(vertical))));
        stepT=max(stepT,(endT-last)/(18-k));
        float t=k==12 ? endT : min(endT,last+stepT);
        float next=signSide*WaterDistance(ray.dir*t,up,east,north,eye);
        if(next<=0)
        {
            UNITY_UNROLL for(int j=0;j<2;j++)
            {
                float mid=lerp(last,t,clamp(residual/max(1e-6,residual-next),0.08,0.92));
                float gapMid=signSide*WaterDistance(ray.dir*mid,up,east,north,eye);
                if(gapMid>0) { last=mid; residual=gapMid; } else { t=mid;next=gapMid; }
            }
            float hit=lerp(last,t,residual/max(1e-6,residual-next));
            return meanT<min(0.25,ray.sceneT) ? lerp(hit,meanT,smoothstep(0.14,0.19,first)) : hit;
        }
        if(t>=endT) break;
        last=t; residual=next;
    }
    // A dry hull can lie below mean sea level in a trough. If geometry
    // terminated the search before a crossing, do not paint the mean plane.
    if(ray.geometry && endT>=ray.sceneT) return 1e20;
    // At the limit of the short surface search, a missed crest must not
    // punch a hole in a pixel that still intersects the mean ocean.
    return endT < 0.19 && meanT < 0.11 ? 1e20 : meanT;
}

#include "WaterLight.hlsl"
#include "InlandIce.hlsl"

Texture2D _RE_SnowMap;

// The far sheet belongs to the ground, under the air and the cloud composite.
// Positive relief identifies mountains even when a shaded slope looks blue.
// At unresolved coasts use the underlying colour to reject open water.
void DistantSnow(PlanetRay ray,float3 hit,float3 face,float localSnow,float blend,inout float3 scene)
{
    bool scaled=_RA_Radii.w>0.0011;
    if(_RA_March.w>0.5 && (!ray.geometry || ray.sceneT>ray.surfaceT+0.001)) return;
    float3 pointKm=ray.dir*ray.surfaceT;
    float height=length(ray.origin+pointKm)-_RA_Radii.x;
    bool hasRelief=scaled && ray.geometry && (_RA_Flags.x>1.5 || _RA_March.w>0.5);
    float limit=hasRelief ? min(32.0,0.05*_RA_Radii.x) : max(12,0.0025*_RA_Radii.x);
    if(abs(height)>limit) return;
    if(_RE_SnowExclusion.w>0 && distance(pointKm,_RE_SnowExclusion.xyz)<_RE_SnowExclusion.w) return;
    float noon=dot(hit,_RA_SunDir.xyz);
    if(noon<=-0.04) return;
    float3 base=TargetToLinear(scene);
    float land=1;
    if(_RE_Snow.z>0)
    {
        if(!scaled && ray.geometry) land=smoothstep(0.0003,0.0025,height);
        else if(hasRelief && abs(height)>max(0.035,0.00004*_RA_Radii.x)) land=step(0,height);
        else
        {
            float dry=max(base.r,base.g);
            land=smoothstep(0.003,0.025,dry)*(1-smoothstep(0.90,1.06,base.b/max(0.001,dry)));
        }
    }
    if(land<=0) return;
    // The short-range rain lookup clamps its offset to 80 km. Project
    // the actual receiver here so distant chart edges never smear.
    if(ray.surfaceT>80 && _RW_Parameters.x>0.5) localSnow=SampleStorm(pointKm).z;
    float3 body=mul((float3x3)_RE_Body,hit);
    float angle=ray.surfaceT*_RA_March.z/(_RA_Radii.x*max(0.15,abs(dot(hit,ray.dir))));
    float mip=log2(max(1,angle*_RE_Season.w*0.5));
    float sheet=_RE_SnowMap.SampleLevel(re_linear_clamp_sampler,OctEncode(body),mip).r;
    // Retain the higher-resolution melt and accumulation where the local
    // storm chart is valid. Never let its edge erase snow on the globe.
    float detail=0;
    if(_RW_Parameters.x>0.5)
    {
        float2 uv=float2(dot(pointKm,_RW_East.xyz)+_RW_East.w,dot(pointKm,_RW_North.xyz)+_RW_North.w);
        detail=1-smoothstep(0.30,0.44,max(abs(uv.x-0.5),abs(uv.y-0.5)));
        detail*=1-smoothstep(15,30,ray.surfaceT);
    }
    float cover=lerp(sheet,localSnow,detail);
    if(cover<=0.008) return;
    float pitch=angle*_RA_Radii.x*1000;
    float albedo=dot(base,float3(0.213,0.715,0.072));
    float light=saturate(noon);
    // Beyond the local depth range retain the terrain contrast already
    // present in the scaled renderer instead of inventing slopes from sky.
    float valid=ray.geometry ? (1-smoothstep(14,21,ray.surfaceT))*smoothstep(0.4,0.9,dot(face,face)) : 0;
    face*=dot(face,hit)<0 ? -1 : 1;
    float incline=lerp(1,saturate(dot(face,hit)),valid);
    float direct=lerp(light,saturate(dot(face,_RA_SunDir.xyz)),valid);
    float drift=0.5;
    UNITY_BRANCH if(pitch<150 && cover<0.78)
    {
        float3 p=body*_RA_Radii.x;
        float a=Noise2(p.xz*3.1+p.y*float2(1.7,-2.3));
        float b=Noise2(p.zy*10.5+p.x*float2(-5,7)+1.3*a);
        drift+=((a-0.5)*0.7+(b-0.5)*0.3)*(1-smoothstep(30,150,pitch));
    }
    float extent=SnowExtent(cover,drift,incline,light-direct,pitch);
    float amount=lerp(extent,smoothstep(0.025,0.43,cover),smoothstep(45,320,pitch));
    float relief=lerp(0.39,1.05,saturate(sqrt(max(0,albedo))*2.1));
    float3 snow=relief*(float3(0.13,0.19,0.29)*sqrt(light)+float3(0.82,0.81,0.78)*direct);
    float mask=blend*land*amount*smoothstep(0.34,0.71,incline)*smoothstep(-0.04,0.12,noon);
    scene=LinearToTarget(lerp(base,max(base,snow),mask*0.95));
}

void ApplyEnvironment(FullscreenVaryings i,inout float3 scene,inout float3 lum,inout float3 trans,inout float shadow,float beam)
{
    PlanetRay ray=BuildPlanetRay(i);
    // Submerged cameras bypass MarchAtmosphere. Preserve the far pass
    // wherever the near camera cleared depth but retained its colour.
    if(!ray.geometry && _RA_Flags.y<0.5) discard;
    float3 up=normalize(ray.origin);
    float3 east=_RE_East.xyz,north=cross(up,east);
    float sun=smoothstep(-0.032,0.28,dot(up,_RA_SunDir.xyz));
    float surfaceAltitude=max(0,ray.originRadius-_RA_Radii.x);
    if(_RE_Surface.x+_RE_Surface.y+_RE_Surface.z+_RE_Weather.x+_RE_Weather.y+_RE_Weather.z+_RW_Parameters.x+_RE_Season.y<=0.001)
    {
        ApplyAirOptics(i,ray,up,sun,surfaceAltitude,0,scene,lum,trans);
        return;
    }
    // Use the exact camera altitude for the water, including cameras
    // below the mean level. The air solver keeps its own above-ground eye.
    bool exposed=_RE_Surface.x>0.5 && _RE_Origin.w>0.5;
    float eye=_RE_Surface.x>0.5 ? _RE_Origin.z*0.001 : ray.originRadius-_RA_Radii.x;
    float b=(_RA_Radii.x+eye)*dot(up,ray.dir);
    float c=eye*(2*_RA_Radii.x+eye);
    float disc=b*b-c;
    float root=sqrt(max(0,disc));
    float waterT=eye<0 ? (b>0 ? -c/(b+root) : root-b) :
        (disc>=0 && b<0 ? c/max(-b+root,1e-7) : 1e20);
    bool submerged=exposed && eye<0;
    UNITY_BRANCH if(exposed && abs(eye)<0.045)
        waterT=IntersectSea(ray,up,east,north,eye,waterT,submerged);
    UNITY_BRANCH if(submerged)
    {
        if(BehindBody(ray.worldDir)) discard;
        scene=SubmergedView(ray,up,east,north,_RE_WaterClearance,waterT,sun,scene);
        trans=1;lum=0;shadow=1;
        return;
    }
    bool waveHit=exposed && waterT<ray.sceneT && waterT<1e19;
    if(exposed)
    {
        ray.surfaceT=min(ray.sceneT,waterT);
        ray.hasSurface=ray.surfaceT<1e19;
    }
    float3 off=ray.dir*min(80.0,ray.surfaceT);
    float3 geom=ray.dir*min(22.0,ray.sceneT);
    float3 dx=ddx(geom),dy=ddy(geom);
    float footprint=ray.surfaceT*_RA_March.z*1000*1.12;
    float3 normal=cross(dx,dy);
    normal*=rsqrt(max(dot(normal,normal),1e-26));
    float rain=_RE_Weather.x, snow=_RE_Weather.y;
    float4 column=0;
    float2 precipDepth=0;
    bool bowFromMoon=_RE_MoonBow>0.5 && _RA_Reflected.w>0.002 && dot(up,_RA_SunDir.xyz)<-0.082;
    float bowCosine=RainbowCosine(ray.dir,_RW_Parameters.x>0.5 ? 1-_RW_Parameters.z : rain,bowFromMoon);
    float bowDepth=0,bowDistance=0,virga=0;
    if(_RW_Parameters.x>0.5)
    {
        column=SampleStorm(off);
        rain=column.x*(1-_RW_Parameters.z);
        snow=column.x*_RW_Parameters.z;
        precipDepth=RainDepth(ray,up,surfaceAltitude,bowCosine>0,bowDistance,virga);
        bowDepth=precipDepth.x;
    }
    else
    {
        UNITY_BRANCH if(bowCosine>0)
        {
            // Local weather without a storm chart has a uniform liquid
            // column up to the default precipitation ceiling.
            float start,end;
            if(RainPath(ray,1.7,5,start,end))
            {
                bowDepth=(end-start)*rain;
                bowDistance=(start+end)*0.5;
            }
        }
    }
    float wetness=_RW_Parameters.x>0.5 ? column.y : _RE_Surface.y;
    float snowCover=_RW_Parameters.x>0.5 ? column.z : _RE_Surface.z;
    float snowBlend=_RE_Season.w>0 ? smoothstep(1.5,6.0,ray.surfaceT) : 0;
    float storm=_RW_Parameters.x>0.5
        ? 0.81*(1-exp(-0.21*(precipDepth.x+precipDepth.y)))
        : smoothstep(0.01,0.87,rain+snow);
    float3 sky=lerp(float3(0.44,0.61,0.79),float3(0.34,0.38,0.43),storm)*(sun*0.83+0.07);
    float clock=_RE_Surface.w;
    ApplyAirOptics(i,ray,up,sun,surfaceAltitude,precipDepth,scene,lum,trans);
    if(ray.hasSurface && (waveHit || (_RE_Surface.x>0.0 && waterT < 1e19) ||
                          (ray.surfaceT < 22 && ray.surfaceT > 0.0004)))
    {
        float slope=abs(dot(normal,up));
        float alt=ray.geometry ? length(ray.origin+ray.dir*ray.sceneT)-_RA_Radii.x : 1e6;
        float sea = exposed ? (waveHit ? 1 : 0) :
            _RE_Surface.x * (1-smoothstep(0.0009,0.0045,abs(alt)))
            * smoothstep(-0.006,-0.002,ray.sceneT-waterT);
        float4 localFluid=PatchAt(off,east,north);
        float ripple=localFluid.x;
        float2 wakeSlope=localFluid.yz;
        float2 plane=_RE_Origin.xy+float2(dot(off,east),dot(off,north))*1000;
        float impact=0;
        float2 impactSlope=0;
        UNITY_BRANCH if(rain>0.025 && ray.geometry && ray.sceneT<0.067)
            impact=RainImpact(ray.dir*ray.sceneT,normal,up,clock,rain,footprint,impactSlope);
        float grazing=1-saturate(-dot(ray.dir,up));
        float fresnel=0.022+0.978*pow(grazing,5);
        UNITY_BRANCH if(sea>0.001)
        {
            off=ray.dir*ray.surfaceT;
            float incidence=max(0.012,abs(dot(ray.dir,up)));
            float2 wavesAt=OceanPlane(off,east,north);
            float2 planarDir=float2(dot(ray.dir,east),dot(ray.dir,north));
            float2 viewStretch = planarDir / incidence;
            float2 slopeSea;
            float crestCompression;
            // The hit still follows the full wave. Shading follows the part of its
            // slope that is resolved by this pixel, especially at grazing angles.
            float height = SeaHeight(wavesAt, viewStretch, footprint, slopeSea, crestCompression);
            // One Newton correction near the camera. Include the slope in
            // the ray derivative, and bound the correction near silhouettes.
            float travel=-height/max(0.18,incidence);
            UNITY_BRANCH if(!waveHit && ray.surfaceT<0.24 && incidence>0.035)
            {
                float denom=max(0.085,incidence+dot(planarDir,slopeSea));
                float blend=1-smoothstep(0.12,0.24,ray.surfaceT);
                travel=lerp(travel,clamp(-height/denom,-6.0,6.0),blend);
                float2 displaced=wavesAt+planarDir*travel;
                float2 corrected;
                float correctedCompression;
                SeaHeight(displaced, viewStretch, footprint, corrected, correctedCompression);
                slopeSea = lerp(slopeSea, corrected, blend);
                crestCompression = lerp(crestCompression, correctedCompression, blend);
            }
            if(waveHit) travel=0;
            plane+=planarDir*travel;
            off+=ray.dir*(0.001*travel);
            float projectedFootprint = footprint * rsqrt(incidence);
            float unresolved = smoothstep(0.22, 3.5, projectedFootprint);
            float4 spectrum = 0;
            plane=_RE_Origin.xy+OceanPlane(off,east,north);
            float2 swellTap;
            float2 grad = WindSlope(plane, projectedFootprint, rain, swellTap) - slopeSea;
            UNITY_BRANCH if (_RE_SpectralOcean > 0.5)
            {
                spectrum = SpectrumAt(plane, projectedFootprint);
                grad -= spectrum.xy * 0.48;
            }
            // At flight altitude the pixel covers many crests. Keep their
            // slope distribution in the glint lobe, not in a repeating normal.
            float resolved=1-smoothstep(3.5,19.0,projectedFootprint);
            grad*=resolved*lerp(0.61,1,smoothstep(0.01,0.15,incidence));
            grad+=wakeSlope+impactSlope;
            float4 trail=SampleWaterTrail(off);
            float3 trailNormal=_RE_TrailEast*trail.y+_RE_TrailNorth*trail.z;
            grad-=float2(dot(trailNormal,east),dot(trailNormal,north));
            float3 hitUp=normalize(ray.origin+off);
            float3 n=normalize(hitUp+east*grad.x+north*grad.y);
            float3 r=reflect(ray.dir,n);
            float grazingWave=1-saturate(-dot(n,ray.dir));
            float F=0.021+0.979*pow(grazingWave,5);
            F=lerp(min(F,0.79),F,smoothstep(0.0,0.16,incidence));
            float openSky = smoothstep(-0.075,0.055,dot(r,up));
            F *= lerp(0.82,1.0,openSky);
            float3 refl=ReflectedSky(r,up,east,north);
            float3 soft=ReflectedSky(reflect(ray.dir,hitUp),up,east,north);
            // Both views already contain atmospheric reddening. Keep the
            // reflected hue, including at sunset and under a passing cloud.
            float3 skyLight=TargetToLinear(soft);
            float skyBlur = smoothstep(0.15,1.8,projectedFootprint)*0.54;
            float3 reflected=lerp(TargetToLinear(refl),skyLight,max(skyBlur,0.18*(1.0-openSky)));
            float3 overcast=lerp(skyLight,dot(skyLight,float3(0.213,0.715,0.072)).xxx,0.56);
            refl=LinearToTarget(lerp(reflected,overcast*0.58,storm*0.75));
            UNITY_BRANCH if(_RE_SceneReflection>0.5 && ray.surfaceT<0.20)
            {
                float2 shift=mul((float3x3)_RE_Clip,n-up).xy;
                #if UNITY_UV_STARTS_AT_TOP
                    shift.y=-shift.y;
                #endif
                shift.y*=_ProjectionParams.x*_RA_Flip.x;
                float2 uv=clamp(i.uv+shift*float2(0.051,0.098),0.001,0.999);
                float4 mirror=tex2Dlod(_RE_Mirror,float4(uv,0,0));
                float edge=1-smoothstep(0.12,0.2,ray.surfaceT);
                edge *= lerp(0.72,1.0,openSky);
                refl=refl*(1-mirror.a*edge)+mirror.rgb*edge;
            }
            float micro=unresolved;
            float solar=dot(hitUp,_RA_SunDir.xyz);
            float directSun=smoothstep(0.0,0.020,solar)*TerrainLight(off,0.003);
            float windRoughness=saturate(length(_RE_Sea.zw)/18.0);
            float roughness=0.036+0.085*windRoughness+0.115*micro;
            float dusk=(1-smoothstep(0,0.16,solar))*directSun*(1-storm);
            float3 tint=skyLight/max(0.035,max(skyLight.r,max(skyLight.g,skyLight.b)));
            float3 warm=lerp(1.0,tint,0.10+0.82*dusk);
            float3 halfVector = _RA_SunDir.xyz-ray.dir;
            halfVector *= rsqrt(max(1e-10,dot(halfVector,halfVector)));
            float3 glintNormal = normalize(lerp(n,hitUp,0.75*unresolved));
            float glitter = pow(saturate(dot(hitUp,halfVector)),39);
            // Inside the reflection camera range keep resolved facets intact.
            // A large, foreshortened pixel instead sees a distribution of slopes.
            float glintBlend = smoothstep(0.20,1.25,ray.surfaceT) * smoothstep(0.85,5.0,projectedFootprint);
            // WindSlope starts at this same unwarped UV. The projected footprint
            // can choose a different mip near the horizon, so compare the actual LODs.
            float glintLod = max(2,log2(max(1,footprint*0.25)));
            float glintZ = swellTap.x;
            UNITY_BRANCH if (glintLod != swellTap.y)
                glintZ = tex2Dlod(_RE_Waves,float4((plane-_RE_Drift.xy)/2048.0,0,glintLod)).z;
            float broadGlint = 1+resolved*(glintZ-0.5)*0.36;
            float3 sunSpec = 0;
            UNITY_BRANCH if (glintBlend < 1)
            {
                float glint = pow(saturate(dot(glintNormal,halfVector)),lerp(1300,72,micro));
                float shapedLight = glint*lerp(1.85,0.46,micro)+glitter*lerp(0.041,0.137,micro)*broadGlint;
                float facetLight = WaterSpecular(n,-ray.dir,_RA_SunDir.xyz,roughness);
                sunSpec = (1.0-storm)*directSun*warm*lerp(shapedLight,facetLight,0.23);
            }
            float crest=saturate(0.38+dot(n-up,_RA_SunDir.xyz)*1.7+0.7*grad.y);
            float3 hit=ray.origin+off;
            float bottom=150.0;
            if (_RV_East.w>0.0)
            {
                float2 uv=TerrainUV(off);
                float mapEdge=max(abs(uv.x-0.5),abs(uv.y-0.5));
                if(mapEdge<0.48)
                {
                    float encoded=tex2Dlod(_RV_Terrain,float4(uv,0,0)).a;
                    // Only zero denotes absent bathymetry. Codes 1..6 are shallow water.
                    if(encoded>0)
                        bottom=lerp(encoded*encoded*310.0,150.0,smoothstep(0.36,0.48,mapEdge));
                }
            }
            // The colour of the bed is visible through short paths. Red is
            // extinguished before blue/green; the deep-water term takes over
            // gradually in the distance and at shallow viewing angles.
            float3 viewInWater=refract(ray.dir,n,1.0/1.333);
            float path=bottom/max(0.16,abs(dot(viewInWater,up)));
            // Shadow the opaque shore fraction before replacing the sea.
            // Reflected radiance already includes the sky and its clouds.
            // Only direct illumination responds to the local solar column.
            scene *= _RA_Flags.z > 0.5 ? pow(shadow,1.0/2.2) : shadow;
            shadow=1;
            if (_RE_IceShadows>0 && solar>0)
                beam*=IceThrough(hit,_RA_SunDir.xyz);
            float sunlit=(0.065+0.935*sun*(1-storm*0.56))*lerp(0.66,1,beam);
            // A blue-green return from the sunlit water column, attenuated
            // under cloud shadows. Keep glint and the shallow seabed separate.
            float3 deepTint=lerp(float3(0.022,0.117,0.193),float3(0.038,0.163,0.260),crest);
            float waterDay=_RE_OceanDaylight*smoothstep(0.035,0.55,solar)*(1-storm);
            float3 deep=TargetToLinear((deepTint + waterDay*float3(0.024,0.136,0.216))*sunlit);
            float3 bed=TargetToLinear(float3(0.41,0.41,0.31)*sunlit);
            float sediment=(1-smoothstep(4,25,bottom))*0.29;
            float turbidity=saturate(rain*0.7+storm*0.28+sediment);
            float3 waterBody;
            if(exposed)
                waterBody=ThroughWater(ray,off,up,viewInWater,scene,deep,bed,path,east,north,sun*beam,turbidity);
            else
                waterBody=WaterTransmission(bed,deep,path,turbidity);
            sunSpec*=beam;
            float diffuse=dot(waterBody,float3(0.213,0.715,0.072));
            waterBody=lerp(waterBody,tint*diffuse,(0.10+0.25*dusk)*smoothstep(2,19,path));
            float3 water=LinearToTarget(lerp(waterBody,TargetToLinear(refl),F));
            float crestGlint=pow(saturate(dot(n,halfVector)),24)*saturate(length(grad)*3.1);
            water+=directSun*sun*windRoughness*soft*0.17*crestGlint*(1-storm)*beam;
            float windChop=smoothstep(5,16,length(_RE_Sea.zw));
            float foamGrain=0.5;
            float grainDetail=1-smoothstep(0.18,0.95,projectedFootprint);
            UNITY_BRANCH if(grainDetail>0)
                foamGrain=lerp(0.5,Noise2(plane*0.72-_RE_Drift.zw*0.17),grainDetail);
            float crestFoam = resolved*max(spectrum.w*0.73,
                0.7*smoothstep(0.14,0.35,crestCompression+0.28*length(slopeSea))) *
                smoothstep(0.32,0.65,foamGrain)*windChop;
            // Foam follows converging water and the steep shoulders of
            // passing crests, not a white disk at the pressure minimum.
            float breaking=localFluid.a*0.72+max(0,ripple)*0.31+0.57*length(wakeSlope);
            float washFoam=smoothstep(0.07,0.39,breaking)*lerp(0.22,0.94,foamGrain);
            float shoreFoam=(1-smoothstep(0.36,1.75,bottom))*smoothstep(0.45,0.76,foamGrain)*(0.15+0.55*windChop);
            float wakeFoam=0;
            if(trail.x>0.003)
            {
                float bubbles=0.5;
                UNITY_BRANCH if(grainDetail>0)
                    bubbles=lerp(0.5,Noise2(plane*1.24+_RE_Drift.zw*0.04),grainDetail);
                wakeFoam=pow(trail.x,0.74)*lerp(0.48,1.52,smoothstep(0.22,0.72,bubbles));
            }
            // Downwash also roughens the two travelling flanks, even
            // without ship foam or the vessel-centred ripple simulation.
            float flank=smoothstep(0.045,0.23,length(trail.yz)+max(0,trail.w)*0.38);
            wakeFoam+=flank*foamGrain*0.42;
            float foam=saturate(crestFoam+washFoam+shoreFoam+wakeFoam);
            float froth=0;
            // Foam collects in thin ridges before breaking into bubbles.
            // Warp in metres by the moving surface, not by screen pixels.
            UNITY_BRANCH if(foam>0.012 && projectedFootprint<0.56)
            {
                float2 stream=plane-_RE_Drift.zw*0.11+1.3*slopeSea+0.42*wakeSlope;
                stream+=float2(0.82,-0.63)*(foamGrain-0.5);
                float2 uv=float2(dot(stream,float2(0.8,0.6)),dot(stream,float2(-0.6,0.8)));
                float filaments=Noise2(uv*float2(1.65,3.25));
                float cells=Noise2(uv.yx*6.7+filaments*1.8);
                float close=1-smoothstep(0.035,0.18,projectedFootprint);
                float lace=1-smoothstep(0.025,0.16,abs(filaments+0.24*(cells-0.5)*close-0.5));
                float holes=smoothstep(0.57,0.79,cells)*close;
                float laceWeight=1-smoothstep(0.12,0.56,projectedFootprint);
                froth=(0.68*lace-0.52*holes+0.27*(filaments-0.5))*laceWeight;
                foam=saturate(foam+froth*smoothstep(0.012,0.24,foam)*(1-0.65*foam));
            }
            float3 whitecap=LinearToTarget((skyLight*0.56+warm*sun*beam*0.44)*(1-0.47*storm)*(1+0.32*froth));
            water=lerp(water,whitecap,foam);
            if (_RA_Reflected.w > 0)
            {
                float moonUp = smoothstep(-0.04,0.26,dot(hitUp,_RA_Reflector.xyz));
                float glint = WaterSpecular(n,-ray.dir,_RA_Reflector.xyz,roughness*1.16);
                water += LinearToTarget(_RA_Reflected.rgb * moonUp * (0.008 + glint*0.18*fresnel));
            }
            float3 nearReflection = water + sunSpec*(1-0.76*foam);
            UNITY_BRANCH if (glintBlend > 0)
            {
                // A single slope lobe replaces the overlapping clipped GGX and
                // broad highlight. Wind redistributes its energy across angles.
                float nh = saturate(dot(glintNormal,halfVector));
                float slope2 = (1-nh*nh) / max(1e-5,nh*nh);
                float variance = 0.0036 + 0.0090*windRoughness;
                float lobe = exp(-0.5*slope2/variance) * (0.00165/variance);
                // Use the *hit* horizon. The camera vertical is several degrees
                // off at altitude and leaves a hard, bright line at tangency.
                float nv = saturate(-dot(hitUp,ray.dir));
                float masking = nv * rsqrt(nv*nv + variance);
                float3 incident = SunTransmittance(_RA_Radii.x+0.001,solar) * _RA_Sun.rgb;
                float3 spec = incident * (lobe+0.044*glitter) * broadGlint * masking *
                    ((1-storm)*directSun*beam*(1-0.76*foam));
                // Combine in linear light. In display range the reflection
                // uses the remaining headroom, as in the atmosphere composite.
                float3 baseLight = TargetToLinear(water);
                float3 lit = _RA_Flags.w > 0.5 ? baseLight+spec :
                    baseLight + saturate(1-baseLight)*(1-exp(-spec));
                water = lerp(nearReflection,LinearToTarget(lit),glintBlend);
            }
            else water = nearReflection;
            water+=abs(ripple)*0.14+impact*sun*0.34;
            UNITY_BRANCH if(_RE_InlandState.w>0 && sea>0)
                water=InlandWater(water,off,projectedFootprint,skyLight,sun,beam,incidence);
            scene=lerp(scene,max(0,water),sea);
        }
        else if(ray.geometry)
        {
            // Work on the opaque ground hit only, never on the sea or sky.
            // Fresh meltwater glistens until sustained heating dries the film.
            float3 fromHeat=geom*1000-_RE_HeatBounds.xyz;
            UNITY_BRANCH if(_RE_HeatCount>0 && dot(fromHeat,fromHeat)<_RE_HeatBounds.w &&
                slope>0.34 && wetness+snowCover>0.001)
            {
                float heat=0;
                UNITY_LOOP for(int h=0; h<_RE_HeatCount; h++)
                {
                    float4 mark=_RE_HeatPoint[h];
                    float3 delta=geom*1000-mark.xyz;
                    float height=dot(delta,up);
                    float d2=(dot(delta,delta)+3*height*height)/(mark.w*mark.w);
                    heat=max(heat,_RE_HeatState[h].x*(1-smoothstep(0.045,1,d2)));
                }
                float melted=smoothstep(0.02,0.56,heat);
                float dry=smoothstep(0.22,0.93,heat);
                wetness=saturate(wetness+snowCover*_RE_Snow.x*melted*0.78)*(1-dry);
                snowCover*=1-melted;
                impact*=1-dry;
            }
            UNITY_BRANCH if(wetness>0 || rain>0)
            {
                // Procedural 16K grid over 256 metres. Interpolate at the
                // native 15.625 mm pitch instead of allocating a full atlas.
                // Stationary ground keeps the storm-chart wetness. A fast vessel
                // sheds that film: marks slide backward along surface velocity.
                float3 hitKm=ray.dir*ray.sceneT;
                float craftMask=0;
                if(_RE_SnowExclusion.w>0)
                    craftMask=1-smoothstep(0.82,1.18,length(hitKm-_RE_SnowExclusion.xyz)/_RE_SnowExclusion.w);
                float craftSpeed=_RE_SurfaceFlow.w;
                float movingCraft=craftMask*smoothstep(7,26,craftSpeed);
                float hold=1-movingCraft*0.72;
                float3 bodyHit=mul((float3x3)_RE_Body,hitKm*1000)+_RE_Anchor.xyz;
                float2 filmUV=float2(dot(bodyHit,float3(0.73,0.19,0.66)),dot(bodyHit,float3(-0.41,0.82,0.39)));
                UNITY_BRANCH if(movingCraft>0.01)
                {
                    float3 slip=mul((float3x3)_RE_Body,-_RE_SurfaceFlow.xyz);
                    filmUV+=float2(dot(slip,float3(0.73,0.19,0.66)),dot(slip,float3(-0.41,0.82,0.39)))
                        *_RE_Surface.w*0.085*movingCraft;
                }
                float film=0.55+0.45*Noise2(filmUV*1.7)+0.22*Noise2(filmUV*float2(0.55,4.8));
                float beads=smoothstep(0.42,0.86,Noise2(filmUV*6.4+wetness*2.1))*wetness;
                scene*=1-(wetness*0.16+rain*0.07)*(0.65+0.35*slope)*hold*lerp(0.82,1.08,film);
                scene=lerp(scene,float3(0.58,0.66,0.72),wetness*0.10*slope*hold);
                scene=lerp(scene,float3(0.70,0.76,0.82),beads*0.22*hold*(sun+0.18));
                scene=lerp(scene,float3(0.64,0.71,0.76),impact*0.48*(sun+0.13));
                UNITY_BRANCH if(wetness>0.01 && slope>0.94 && ray.surfaceT<0.90)
                {
                    float2 poolUV=plane*0.14;
                    float level=Noise2(poolUV)*0.63+Noise2(poolUV*3.37)*0.24+
                                Noise2(poolUV*12.6)*0.10+Noise2(plane*64)*0.03*saturate(1-footprint*12);
                    float edge=0.70-wetness*0.23;
                    float wet=smoothstep(edge,edge+0.076,level)*wetness*smoothstep(0.94,0.992,slope)
                             *(1-smoothstep(0.40,0.90,ray.surfaceT))*hold;
                    scene*=1-wetness*0.16*hold*(1-smoothstep(0.40,0.90,ray.surfaceT));
                    UNITY_BRANCH if(wet>0.005)
                    {
                        float2 drift=0;
                        UNITY_BRANCH if(rain>0 && footprint<0.5)
                            drift=(float2(Noise2(plane*4+clock),Noise2(plane*5-clock))-0.5)*rain*0.026
                                *(1-smoothstep(0.20,0.50,footprint));
                        drift+=wakeSlope*0.28+impactSlope*0.6;
                        float3 n=normalize(up+east*drift.x+north*drift.y);
                        float3 r=reflect(ray.dir,n);
                        // Keep local depth tracing near the viewer. Distant pools
                        // reflect the shared sky and cloud map without extra rays.
                        float3 mirror=lerp(ReflectedSky(r,up,east,north),sky,storm);
                        UNITY_BRANCH if(ray.surfaceT<0.30)
                        {
                            float3 hit=PoolReflection(off*1000+0.045*up,r,float4(mirror,0)).rgb;
                            mirror=lerp(hit,mirror,smoothstep(0.22,0.30,ray.surfaceT));
                        }
                        scene=lerp(scene,lerp(scene*0.67,mirror,0.32+fresnel*0.68),wet);
                    }
                }
            }
            // Composite only onto opaque depth. Parallax owns its displaced
            // geometry, normal maps and lighting; retain the incoming contrast.
            UNITY_BRANCH if(_RE_Snow.x>0 && snowBlend<1 && snowCover>0.002 && slope>0.34 && ray.sceneT<=ray.surfaceT+0.001)
            {
                float ground=1-snowBlend;
                if(_RE_Snow.z>0) ground*=smoothstep(0.0003,0.0025,alt);
                // Snow stays on a parked hull and on the ground. Fast flight
                // scours the vessel sphere so cover cannot ride along.
                if(_RE_SnowExclusion.w>0)
                    ground*=lerp(1,smoothstep(0.8,1.1,length(off-_RE_SnowExclusion.xyz)/_RE_SnowExclusion.w),
                        smoothstep(6,22,_RE_SurfaceFlow.w));
                float3 local=mul((float3x3)_RE_Body,off*1000)+_RE_Anchor.xyz;
                float3 eastB=mul((float3x3)_RE_Body,east);
                float3 northB=mul((float3x3)_RE_Body,north);
                float2 coord=float2(dot(local,eastB),dot(local,northB));
                float3 face=dot(normal,up)<0 ? -normal : normal;
                float pitch=footprint/max(0.12,abs(dot(face,ray.dir)));
                float direct=saturate(dot(face,_RA_SunDir.xyz));
                float shelter=saturate(dot(up,_RA_SunDir.xyz))-direct;
                float drift=SnowDrift(coord,pitch);
                float2 across=float2(0.86,0.51);
                float2 along=float2(-0.51,0.86);
                float2 bed=float2(dot(coord,across),dot(coord,along));
                float3 rib=0;
                UNITY_BRANCH if(pitch<0.44)
                {
                    // Thin wind crust over a broader drift. Warp the short
                    // axis and break the thaw edge without punching holes in deep snow.
                    float warp=Noise2(bed*float2(0.43,0.71)+drift*2.1);
                    float2 q=bed*float2(0.68,3.4)+float2(drift,warp*1.8);
                    rib=SnowRelief(q)*(1-smoothstep(0.055,0.32,pitch));
                    drift+=(warp-0.5)*0.126*(1-smoothstep(0.14,0.44,pitch))+rib.x*0.053;
                }
                float settled=SnowExtent(snowCover,drift,slope,shelter,pitch);
                float retention=smoothstep(lerp(0.40,0.35,_RE_Snow.y),0.76,slope);
                float mask=ground*retention*settled;
                mask*=1-smoothstep(0.20,0.72,wetness)*(1-smoothstep(0.07,0.38,snowCover));

                // Gentle wind ribs change the normal and never perforate the sheet.
                // Resolve grain only within a few centimetres per pixel.
                float3 snowN=face;
                float grain=0;
                UNITY_BRANCH if(mask>0 && pitch<0.8)
                {
                    float3 bank=SnowRelief(bed*float2(0.19,0.73)+drift*0.65);
                    float2 slopeUV=bank.yz*float2(0.036,0.125)*(1-smoothstep(0.16,0.8,pitch));
                    slopeUV+=rib.yz*float2(0.024,0.102);
                    float2 grad=across*slopeUV.x+along*slopeUV.y;
                    snowN=normalize(face-east*grad.x-north*grad.y);
                    UNITY_BRANCH if(pitch<0.045)
                    {
                        grain=(Noise2(coord*22.0)-0.5)*(1-smoothstep(0.006,0.045,pitch));
                        snowN=normalize(snowN+north*grain*0.045);
                    }
                }
                float3 base=TargetToLinear(scene);
                float value=dot(base,float3(0.213,0.715,0.072));
                float ambient=saturate(sqrt(max(0,value))*2.0);
                float ndotl=saturate(dot(snowN,_RA_SunDir.xyz));
                float3 skylight=float3(0.18,0.26,0.39)*(0.68+0.32*slope);
                float3 sunlight=float3(0.80,0.78,0.72)*ndotl*(1-0.73*storm);
                float3 powder=0.006+sun*(skylight+sunlight)*lerp(0.76,1.04,ambient);
                powder*=0.955+0.09*drift+grain*0.054+rib.x*0.057;
                // Wet soil at the thaw line, followed by an opaque snow cap.
                float rim=smoothstep(0.05,0.37,snowCover)*(1-smoothstep(0.34,0.65,snowCover));
                base*=1-0.14*rim*ground*retention*(1-settled);
                scene=LinearToTarget(lerp(base,powder,mask*lerp(0.985,0.95,_RE_Snow.y)));
            }
        }
    }
    UNITY_BRANCH if(snowBlend>0 && ray.hasSurface && !waveHit && _RE_Snow.x>0)
        DistantSnow(ray,normalize(ray.origin+ray.dir*ray.surfaceT),normal,snowCover,snowBlend,scene);

    // Same cloud deck, same season, same place: a camera in orbit sees the
    // curtains that the surface cameras resolve as flakes.
    float distant=smoothstep(3.2,14,surfaceAltitude);
    UNITY_BRANCH if(_RE_Season.y>0.5 && ray.hasSurface && distant>0)
    {
        float3 receiver=ray.origin+ray.dir*ray.surfaceT;
        float3 hit=normalize(receiver);
        float3 body=mul((float3x3)_RE_Body,hit);
        // LayerWeather takes radians. Feeding it a kilometre footprint forced
        // every orbital view onto the last mip, even through a zoom lens.
        float angle=ray.surfaceT*_RA_March.z/(_RA_Radii.x*max(0.15,abs(dot(hit,ray.dir))));
        float2 weather=LayerWeather(mul((float3x3)_RV_WorldToLayer,hit),angle);
        float height=clamp(length(receiver)-_RA_Radii.x,0,12);
        float kelvin=SeasonalKelvin(body.y,_RE_Season.x)-height*6.5;
        float deck=smoothstep(0.36,0.70,weather.x);
        float flake=deck*SeasonalFreeze(kelvin);
        float drop=deck-flake;
        float tau=(flake*0.85+drop*0.28)*distant;
        float veil=1-exp(-tau);
        float3 fall=lerp(float3(0.62,0.66,0.70),float3(0.86,0.90,0.94),flake);
        // The unresolved curtain is at the receiver, behind the entire
        // view path. A foreground cloud must occlude it just like the sea.
        veil*=smoothstep(0.0,0.025,abs(dot(hit,ray.dir)));
        lum+=trans*fall*((0.012+0.03*smoothstep(-0.05,0.25,dot(hit,_RA_SunDir.xyz)))*veil);
        trans*=1-veil*0.72;
    }
    if(rain+snow+precipDepth.x+precipDepth.y+_RE_Weather.z+virga>0)
    {
        float dist=min(ray.surfaceT,6);
        float tau=_RW_Parameters.x>0.5 ? precipDepth.x*0.17+precipDepth.y*0.21 :
            dist*(rain*1.1+snow*0.94);
        // A wind-driven snow squall obscures distant scenery faster
        // than falling rain. Virga contributes only to the airborne veil.
        if(_RW_Events.x>0)
        {
            float gust=smoothstep(6,17,_RW_Parameters.w);
            tau+=0.094*virga+gust*(0.065*precipDepth.x+0.39*precipDepth.y);
        }
        float fog=1-exp(-min(7,tau));
        float twilight=smoothstep(-0.14,0.04,dot(up,_RA_SunDir.xyz));
        float gray=dot(lum,float3(0.23,0.68,0.09));
        float3 veil=float3(0.70,0.80,0.91)*(0.0001+0.009*twilight+0.024*sun+0.33*min(gray,0.092));
        // Extinction and in-scattering share a continuous optical depth.
        lum=lerp(lum,veil,fog*0.82);
        trans*=1-fog;
        if(_RE_Weather.z>0.001)
        {
            float bolt=Bolt(ray.dir,up,east,north,ray.originRadius-_RA_Radii.x,ray.surfaceT);
            lum+=_RE_Weather.z*float3(0.81,0.88,1)*(0.044*fog+bolt);
        }
    }
    UNITY_BRANCH if(bowCosine>0) lum+=RainBow(i,ray,bowCosine,bowDepth,bowDistance,bowFromMoon);
    UNITY_BRANCH if(_RW_Events.x>0) SuspendedWeather(ray,up,surfaceAltitude,sun,lum,trans);
}

// Cheap camera-lens film. Droplets stay on the rim; the centre of the
// frame is left open. Stillness is already baked into _RE_Lens.yz.
void ApplyLens(float2 uv,inout float3 color)
{
    if(_RE_Lens.x<0.5) return;
    float water=_RE_Lens.y, snow=_RE_Lens.z, fly=_RE_Lens.w;
    if(water+snow<0.012) return;
    float2 p=uv*2-1;
    float2 corner=abs(p);
    float rim=smoothstep(0.38,0.96,max(corner.x*0.92,corner.y));
    rim=max(rim,smoothstep(0.62,1.05,length(p*float2(0.78,1))));
    if(rim<0.01) return;
    float3 camVel=mul(_RE_CamMotion.xyz,(float3x3)_RE_Body);
    float3 viewBack=mul(-camVel,(float3x3)_RA_CamToWorld);
    float flowLen=length(viewBack.xy);
    float2 dir=flowLen>1e-4 ? viewBack.xy/flowLen : float2(0,-1);
    float2 drift=dir*fly*0.085+float2(p.y,-p.x)*fly*0.012;
    float2 q=uv+drift;
    float2 cell=floor(q*float2(18,11));
    float rnd=Hash21(cell+3.1);
    float2 local=frac(q*float2(18,11))-0.5;
    local+=float2(Hash21(cell+1.7),Hash21(cell+8.4))*0.28-0.14;
    float drop=saturate(1-dot(local,local)*lerp(7.5,3.4,rnd));
    drop*=smoothstep(0.18,0.72,rnd)*water;
    float2 sUV=q*float2(9,6)+float2(2.4,-1.1);
    float clump=smoothstep(0.52,0.88,Noise2(sUV*2.3)+0.18*Noise2(sUV*6.1))*snow;
    float streak=0;
    UNITY_BRANCH if(fly>0.08 && water>0.02)
    {
        float2 s=q+dir*fly*0.04;
        float lane=abs(frac(dot(s,float2(-dir.y,dir.x))*22+rnd)-0.5);
        streak=water*fly*(1-smoothstep(0.02,0.11,lane))*smoothstep(0.35,0.9,Hash21(floor(s*16)));
    }
    float film=rim*(drop*0.55+clump*0.62+streak*0.28);
    film=min(film,0.46);
    float3 wet=lerp(color,color*0.72+float3(0.18,0.22,0.26),drop*rim*0.65);
    float3 flake=lerp(wet,float3(0.86,0.90,0.94),clump*rim*0.55);
    color=lerp(color,flake,film);
}
