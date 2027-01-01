"""Reduced-resolution cloud regressions for the D3D11 WARP harness."""
import numpy as np


def check_scaling(march, volume, run, native, brick):
    # Hold time, camera and atmosphere still for 16 frames. Exercise thin
    # columns as well as gaps with the same periodic volume as the flight tests.
    # Alternate valid history, invalidation and a cold start. No previous
    # radiance can rescue a ray discarded before reprojection.
    spatial = march[march.index('float3 hash = frac(float3(i.positionCS'):march.index('float nearTop = _RV_NativeDeck')]
    edge = march[march.index('nearTop = max(nearTop,nearWall);'):march.index('float rayleighMax =')]
    limits = march[march.index('jitterAmount *= 1-0.58'):march.index('bool second = false;')]
    sample = march[march.index('float samplePhase ='):march.index('float3 p = originL + dirL * t;',march.index('float samplePhase ='))]
    code = native[:native.index('[numthreads')] + """
struct Pixel {float4 positionCS;};
[numthreads(8,1,1)] void main(uint3 tid : SV_DispatchThreadID)
{
    uint j=tid.x;
    uint frame=(j/4096)%16;
    uint test=j/65536;
    float divisor = test==0 ? 1 : test==1 ? 1.25 : test==2 ? 1.5 :
                    test==3 ? 2 : test==4 ? 2.75 : test==5 ? 3 : 4;
    float4 _RV_Light = float4(0,0,divisor,0);
    bool reused = test>0 && frame!=0 && frame!=8;
    // Vary the legacy phase input even with the history buffer bound.
    float4 _RV_Temporal = float4(reused,.66,
        reused && divisor<3 ? frac(frame*.61803399) : 0,0);
    Pixel i;
    float2 xy=float2(j%64,(j/64)%64)+.5;
    i.positionCS=float4(xy+floor(float2(953,537)/divisor),0,1);
    float orbit=0;
    float nearTop=smoothstep(0.0,64.0,xy.y);
    float nearWall=0;
    float geometric=.15;
""" + spatial + edge + limits + """
    float alpha=0;
    float3 eye=float3((xy.x-32)*.5,6372,(xy.y-32)*.5);
    raised=0;
    for (int stepIndex=0;stepIndex<12;stepIndex++)
    {
        float lo=stepIndex*.62, hi=lo+.62;
""" + sample + """
        float3 p=eye+float3(.18,1,.07)*t;
        float r=length(p);
        float density=NativeLiquid(p,r,(r-6372)*.1,float2(.60,.31),
                                    .03*divisor,.009*divisor,.62,true);
        alpha+=(1-alpha)*(1-exp(-density*.62*3.3));
    }
    output[j]=float4(alpha,phaseOffset,jitterAmount,divisor);
}
"""
    rays = run(code,7*16*4096,brick).reshape(7,16,64,64,4)
    assert np.isfinite(rays).all()
    coverage = rays[:,:,:,:,0]
    assert np.all(coverage.max(axis=(1,2,3))>.35) and np.all(coverage.min(axis=(1,2,3))<.01)
    assert np.ptp(rays[:,:,:,:,:3],axis=1).max()<1e-6, 'Static cloud sampling changed between frames'
    print('PASS 16-frame static volume sequences at divisors 1, 1.25, 1.5, 2, 2.75, 3 and 4')

    # Move the sampling footprint from a cloud in front of a ridge to one
    # behind it. Both sides are opaque enough to make a centroid test pop.
    resolve = volume[volume.index('float4 SampleCloudBuffers('):volume.rindex('#endif')]
    code = """
#define UNITY_BRANCH
#define UNITY_UNROLL [unroll]
#define _RV_Buffer0 0
#define _RV_Buffer1 1
#define tex2Dlod(tex, coord) Fixture(tex, (coord).xy)
static float4 _RV_CloudBufferSize;
static const float _RV_Weight=1;
static const float4 _RA_Radii=float4(600,670,70,.001);
struct PlanetRay {
    float surfaceT,groundT,originRadius;
    bool geometry,hitGround;
};
RWStructuredBuffer<float4> output : register(u0);
float4 Fixture(int tex,float2 uv)
{
    float f=saturate((uv.x-.25)*2);
    if (tex==1) return float4(lerp(2,8,f)*.75,.75,0,0);
    return float4(.75*(1-f),0,.75*f,.25);
}
""" + resolve + """
[numthreads(8,1,1)] void main(uint3 tid : SV_DispatchThreadID)
{
    uint j=tid.x;
    uint mode=j/256;
    float f=(j%256)/255.0;
    _RV_CloudBufferSize=float4(.5,.5,mode==0 ? 1.5 : 2,0);
    PlanetRay ray;
    ray.geometry=mode!=3;
    ray.originRadius=610;
    ray.hitGround=true;
    ray.groundT=mode==3 ? 5 : 12;
    ray.surfaceT=mode==2 ? .032 : 5;
    float distance;
    float4 c=SampleCloudBuffers(float2(.25+.5*f,.5),ray,distance);
    output[j]=float4(c.r,c.b,1-c.a,min(15,distance));
}
"""
    boundary = run(code,4*256).reshape(4,256,4)
    assert np.isfinite(boundary).all()
    expected = .75*np.linspace(1,0,256)
    assert np.allclose(boundary[:2,:,0],expected,atol=2e-6)
    assert np.allclose(boundary[:2,:,2],expected,atol=2e-6)
    assert not boundary[:2,:,1].any(), 'Hidden colour leaked through terrain'
    assert not boundary[2,:,:3].any(), 'Cloud leaked onto a nearby solid'
    assert np.allclose(boundary[3,:,2],.75) and np.all(boundary[3,:,3]<5)
    print('PASS fractional and half-resolution ridge traversal, solid occlusion and limb')
    check_history_and_grid(march, run)
    return coverage,boundary


def check_history_and_grid(march, run):
    # Exercise the production reprojection and moment write together. Color
    # encodes whether the history lookup preserved a stationary pixel center.
    history = march[march.index('if (_RV_Temporal.x > 0.5)'):march.index('// Evaluate after history blending')]
    write = march[march.index('float opacity = saturate(1.0-o.light.a);'):]
    corner = march[march.index('float2 o = 0.5 * max(0, _RV_NativeSize.zw'):march.index('float d0 = SAMPLE_DEPTH_TEXTURE_LOD', march.index('float2 o = 0.5 * max(0, _RV_NativeSize.zw'))]
    code = """
#define UNITY_UV_STARTS_AT_TOP 0
#define _RV_LastMoments 1
#define _RV_LastLight 0
#define tex2Dlod(tex, coord) ReadHistory(tex, (coord).xy)
RWStructuredBuffer<float4> output : register(u0);
struct Pixel { float2 uv; };
struct Ray { float3 dir; };
struct MarchOutput { float4 light, distance; };
static uint mode;
float4 ReadHistory(int tex,float2 uv)
{
    float alpha=mode==2 ? 0 : mode==5 ? .95 : mode==6 ? .40 : .48;
    if (tex==1) return float4((mode==3 ? 10 : 4)*alpha,alpha,0,0);
    return float4(uv.x==.5 ? .22 : .18,.2,.2,1-alpha);
}
[numthreads(8,1,1)] void main(uint3 tid : SV_DispatchThreadID)
{
    mode=tid.x%8;
    float2 viewport=float2(1919,1079);
    float divisor=1+mode*.375;
    float2 grid=floor(viewport/divisor);
    float4 _RV_NativeSize=float4(grid,1/grid);
    float4 _CameraDepthTexture_TexelSize=float4(float2(1,-1)/viewport,viewport);
    if (tid.x>=8) {
""" + corner + """
        output[tid.x]=float4(o,grid);
        return;
    }
    Pixel i; i.uv=float2(.5,.5);
    Ray ray; ray.dir=float3(0,0,1);
    float distWeight=mode==4 ? .00005 : .4;
    float distSum=4*distWeight, through=1-distWeight;
    float wakeEnd=0,pressureChange=0;
    float4 _RV_Temporal=float4(mode!=0,.66,0,0);
    float3 _RV_CameraDelta=0;
    float4 _ProjectionParams=1,_RA_Flip=1;
    float drift=(mode==7 ? .04 : .002)*2/grid.x;
    float4x4 _RV_Previous=float4x4(1,0,0,drift,0,1,0,0,0,0,1,0,0,0,0,1);
    MarchOutput o;
    o.light=float4(.2,.2,.2,through);
""" + history + write[:write.index('return o;')] + """
    output[tid.x]=float4(o.light.r,1-o.light.a,o.distance.rg);
}
"""
    data = run(code,16)
    assert np.isfinite(data).all()
    red,opacity,moment,weight = data[:8].T
    assert np.allclose(weight,opacity) and np.allclose(moment,4*opacity)
    assert np.allclose(opacity[[0,2,3,4,5,6]],[.4,.4,.4,.00005,.4,.4],atol=1e-7)
    assert .4 < opacity[1] < .48 and np.isclose(opacity[7],opacity[1])
    assert red[1] > .2 > red[7], 'Reprojection failed to isolate sub-texel drift'
    viewport = np.array([1919,1079])
    grid = np.floor(viewport/(1+np.arange(8)[:,None]*.375))
    assert np.array_equal(data[8:,2:],grid)
    assert np.allclose(data[8:,:2],.5*(1/grid-1/viewport),atol=1e-9)
    print('PASS history rejection, centroid preservation and odd viewport corner offsets')
