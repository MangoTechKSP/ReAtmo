"""Probe liquid texture work and integrated ice banks in the WARP harness.

The counters measure logical texture reads, not GPU time. All cases use a
linear-wrapped brick and the same optical paths as the cloud profile tests.
"""
import numpy as np


def check_banks(run, native, brick, ice, ice_brick, flat):
    liquid = native[:native.index('[numthreads')]
    liquid = liquid.replace('inversionField.g = raised > 0 ? .92 : .08; ', '')
    sampler = liquid[liquid.index('#define tex3Dlod'):].splitlines()[0]
    liquid = liquid.replace(sampler, """
static float reads = 0;
float4 Fetch(float4 uv)
{
    reads++;
    return brick.SampleLevel(repeatNoise,uv.xyz,0);
}
#define tex3Dlod(tex,uv) Fetch(uv)
""")
    liquid += """
[numthreads(8,1,1)] void main(uint3 tid : SV_DispatchThreadID)
{
    uint j = tid.x;
    int k = j/(256*128);
    float h = (j%128+.5)/128*1.18;
    float2 air = k==0 ? float2(.68,.05) : k==1 ? float2(.72,.60) :
                 k==2 ? float2(.97,.10) : k==3 ? float2(.92,.97) : float2(.67,.30);
    float r = 6372+h*10;
    float3 p = r*normalize(float3((int((j/128)%256)-128)*.00050,1,0));
    float near = NativeLiquid(p,r,h,air,.014,.008,.025,true);
    float a = reads;
    float far = NativeLiquid(p,r,h,air,6,4,.1,false);
    output[j] = float4(near,far,a,reads-a);
}
"""
    def sample(source):
        return run(source,5*256*128,brick).reshape(5,256,128,4)

    # Run the same profiles with the saturation and distance bounds disabled.
    reference = liquid.replace('if (profileData.sheet>=1 &&', 'if (false &&')
    reference = reference.replace('if (span>=0.15)', 'if (false)')
    reference = reference.replace('d<full+0.353*influence', 'd<0.54')
    base, actual = sample(reference), sample(liquid)
    assert np.isfinite(actual).all()
    assert np.allclose(base[:,:,:,:2],actual[:,:,:,:2],atol=2e-6)
    assert actual[2,:,:,2].mean() < .85*base[2,:,:,2].mean()
    assert not actual[1:4,:,:,3].any()
    print('PASS rain saturation, distant mean and liquid texture costs')

    # Integrate the six depth samples through a real spherical shell.
    # Compare horizontal and vertical gradients in the same patch of sky.
    code = ice[:ice.index('[numthreads')].replace(
        'float4 IceSample(float3 uv,float span)', 'static float reads=0; float4 IceSample(float3 uv,float span)')
    code = code.replace('return brick.SampleLevel', 'reads++; return brick.SampleLevel')
    # Earth uses seed 8.42 and nonzero erosion for the full six-step path.
    code = code.replace('float4(0,790,0,2.4)', 'float4(0,790,0,8.42)')
    code = code.replace('float4(0,0,.24,0)', 'float4(0,.31,.24,0)')
    code += """
static const float4 _RC_Shell=float4(6382.8,.85,.9,.57);
static const float4 _RA_March=float4(0,0,.0014,0);
""" + flat[flat.index('float IceLobe('):flat.index('float3 IceRadiance(')] + """
[numthreads(8,1,1)] void main(uint3 tid : SV_DispatchThreadID)
{
    uint j = tid.x;
    float2 screen = (float2(j%256,j/256)+.5-float2(128,80))/160;
    float3 eye = normalize(float3(1,.3683,.064));
    float3 north = normalize(float3(0,1,0)-eye.y*eye);
    float3 east = cross(eye,north);
    float3 dir = normalize(eye+east*screen.x+north*(screen.y+.35));
    float3 o = eye*6371;
    float halfD = _RC_Shell.y*.5;
    float2 rad = _RC_Shell.x+float2(-halfD,halfD);
    float b = dot(o,dir);
    float2 t = sqrt(b*b+(rad-6371)*(rad+6371))-b;
    float3 cloud = IntegrateIce(o+dir*t.x,dir,t.y-t.x,t.x,float2(.62,.34),
                                float3(0,8,17),_RA_SunDir);
    output[j] = float4(cloud,reads);
}
"""
    bank = run(code,256*160,ice_brick).reshape(160,256,4)
    assert np.isfinite(bank).all()
    alpha = bank[:,:,0]
    across, along = (np.abs(np.diff(alpha,axis=i)).mean() for i in (0,1))
    assert .01 < alpha.mean() < .35 and alpha.std() > .035
    assert across > 1.1*along and along > .001
    assert 54 <= bank[:,:,3].mean() < 66
    print('PASS broken ice rows, clear gaps and six-sample texture budget')
