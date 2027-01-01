"""Offline single-mesh shadow regression. Run on Windows with Python 3 and numpy.

Use the production projection and receiver in D3D11 WARP. The test substitutes
a connected triangle mesh and a barycentric depth lookup for Unity's scene.
It does not need the game, Unity editor, a physical GPU or a display.
"""
import ctypes as ct
from pathlib import Path

import numpy as np


def run(source, count, texture=None):
    """Compile a compute probe, execute it on the CPU and read back float4s."""
    ptr, uint, status = ct.c_void_p, ct.c_uint, ct.c_int
    ref = ct.byref
    objects = []

    def method(obj, slot, result, *types):
        address = ct.cast(obj, ct.POINTER(ct.POINTER(ptr)))[0][slot]
        function = ct.WINFUNCTYPE(result, ptr, *types)(address)
        return lambda *args: function(obj, *args)

    def check(hr):
        if hr < 0:
            raise RuntimeError("Direct3D failure 0x%08x" % (hr & 0xffffffff))

    def handle():
        obj = ptr()
        objects.append(obj)
        return obj

    def blob_data(blob):
        return method(blob, 3, ptr)()

    def buffer(usage, bind, access, misc, stride):
        result = handle()
        desc = (uint * 6)(count * 16, usage, bind, access, misc, stride)
        check(method(device, 3, status, ptr, ptr, ptr)(desc, None, ref(result)))
        return result

    try:
        device, context, blob, errors = handle(), handle(), handle(), handle()
        check(ct.windll.d3d11.D3D11CreateDevice(
            None, 5, None, 0, None, 0, 7, ref(device), None, ref(context)))
        source = source.encode("ascii")
        hr = ct.windll.d3dcompiler_47.D3DCompile(
            source, len(source), None, None, None, b"main", b"cs_5_0", 0, 0, ref(blob), ref(errors))
        if errors:
            print(ct.string_at(blob_data(errors)).decode())
        check(hr)
        shader, view = handle(), handle()
        check(method(device, 18, status, ptr, ct.c_size_t, ptr, ptr)(
            blob_data(blob), method(blob, 4, ct.c_size_t)(), None, ref(shader)))
        if texture is not None:
            # One linear, wrapping 3D texture, as used by the cloud noise bake.
            brick = np.ascontiguousarray(texture, dtype=np.float32)
            side = brick.shape[0]
            assert brick.shape == (side, side, side, 4)
            resource, srv, sampler = handle(), handle(), handle()
            desc = (uint * 9)(side, side, side, 1, 2, 1, 8, 0, 0)
            class Data(ct.Structure):
                _fields_ = [('pixels', ptr), ('pitch', uint), ('slice', uint)]
            data = Data(brick.ctypes.data, side*16, side*side*16)
            check(method(device, 6, status, ptr, ptr, ptr)(desc, ref(data), ref(resource)))
            check(method(device, 7, status, ptr, ptr, ptr)(resource, None, ref(srv)))
            state = (uint * 13)(0x15, 1, 1, 1, 0, 1, 1, 0, 0, 0, 0, 0, 0)
            check(method(device, 23, status, ptr, ptr)(state, ref(sampler)))
            method(context, 67, None, uint, uint, ptr)(0, 1, ref(srv))
            method(context, 70, None, uint, uint, ptr)(0, 1, ref(sampler))
        output = buffer(0, 128, 0, 64, 16)
        staging = buffer(3, 0, 131072, 0, 0)
        check(method(device, 8, status, ptr, ptr, ptr)(output, None, ref(view)))
        method(context, 68, None, uint, uint, ptr, ptr)(0, 1, ref(view), None)
        method(context, 69, None, ptr, ptr, uint)(shader, None, 0)
        method(context, 41, None, uint, uint, uint)(count // 8, 1, 1)
        method(context, 47, None, ptr, ptr)(staging, output)
        mapped = (ptr * 3)()
        check(method(context, 14, status, ptr, uint, uint, uint, ptr)(staging, 0, 1, 0, mapped))
        try:
            values = ((ct.c_float * 4) * count).from_address(mapped[0])
            return np.ctypeslib.as_array(values).copy()
        finally:
            method(context, 15, None, ptr, uint)(staging, 0)
    finally:
        for obj in reversed(objects):
            if obj:
                method(obj, 2, uint)()


root = Path(__file__).resolve().parents[2]
s = (root / 'UnityProject/Assets/ReAtmo/Shaders/Atmosphere/VesselShadow.shader').read_text()
sun = s[s.index('float3 SunSpace'):s.index('        ENDCG')].replace('mul(unity_ObjectToWorld,vertex)','vertex')
rec = s[s.index('float4 ReceiveFrag'):s.index('            ENDCG',s.index('float4 ReceiveFrag'))].replace(': SV_Target','')
cast = s[s.index('struct Caster'):s.index('            float CastFrag')].replace(' : POSITION','').replace(' : SV_POSITION','').replace(' : TEXCOORD0','')
code = '''
#define UNITY_UNROLL [unroll]
#define UNITY_BRANCH [branch]
#define UNITY_REVERSED_Z 1
#define UNITY_UV_STARTS_AT_TOP 1
RWStructuredBuffer<float4> output : register(u0);
static float4 _RVS_Origin=float4(0,0,0,1./12);
static float4 _RVS_Sun;
static float4 _RVS_Right;
static float4 _RVS_Up=float4(0,0,1,0);
struct Receiver {float3 chart;float3 normal;};
''' +sun+cast+'''
static bool wing;
float4 map(float4 tap)
{
    // One connected indexed mesh. Six triangles make the cabin roof,
    // two join the rear edge to the raised wing and two form the wing.
    float3 vertices[12] = {
      float3(-2,0,-1),float3(-.44,0,-1),float3(.44,0,-1),float3(2,0,-1),
      float3(-2,0,1),float3(-.44,0,1),float3(.44,0,1),float3(2,0,1),
      float3(-.44,2,-1),float3(.44,2,-1),float3(-.44,2,1),float3(.44,2,1)
    };
    int3 faces[10]={int3(0,4,5),int3(0,5,1),int3(1,5,6),int3(1,6,2),
      int3(2,6,7),int3(2,7,3),int3(1,2,9),int3(1,9,8),int3(8,10,11),int3(8,11,9)};
    float depth=1;
    [loop] for(int f=0;f<(wing?10:6);f++)
    {
        int3 ix=faces[f];
        Caster a=CastVert(float4(vertices[ix.x],1));
        Caster b=CastVert(float4(vertices[ix.y],1));
        Caster c=CastVert(float4(vertices[ix.z],1));
        float2 ab=b.pos.xy-a.pos.xy;
        float2 ac=c.pos.xy-a.pos.xy;
        float2 t=float2(2*tap.x-1,1-2*tap.y)-a.pos.xy;
        float det=ab.x*ac.y-ab.y*ac.x;
        if(abs(det)<1e-8) continue;
        float u=(t.x*ac.y-t.y*ac.x)/det;
        float v=(ab.x*t.y-ab.y*t.x)/det;
        if(u>=-1e-6 && v>=-1e-6 && u+v<=1.000001)
            depth=min(depth,a.depth+(b.depth-a.depth)*u+(c.depth-a.depth)*v);
    }
    return depth.xxxx;
}
#define tex2Dlod(t,p) map(p)
''' +rec+'''
[numthreads(8,1,1)]
void main(uint3 tid:SV_DispatchThreadID)
{
    uint j=tid.x;
    uint k=j/1024;
    float x=(j%1024+.5)/256-2;
    float tanRoll=(int(k)-32)/64.;
    _RVS_Sun=float4(normalize(float3(tanRoll,1,0)),.42);
    _RVS_Right=float4(_RVS_Sun.y,-_RVS_Sun.x,0,1./1024);
    float4 vertexIn=float4(x,0,.05,1);
    Receiver r;
    r.chart=SunSpace(vertexIn);
    r.normal=float3(0,1,0);
    wing=true;
    float lit=ReceiveFrag(r).x;
    wing=false;
    float baseline=ReceiveFrag(r).x;
    wing=true;
    r.normal=-r.normal;
    float back=ReceiveFrag(r).x;
    float4 pos=CastVert(vertexIn).pos;
    output[j]=float4(lit,baseline,back,length(float3(pos.x*.5+.5,.5-pos.y*.5,1-pos.z)-r.chart));
}
'''

for size in (512, 1024):
    result = run(code.replace('1./1024', '1./' + str(size)), 65 * 1024).reshape(65, 1024, 4)
    assert np.isfinite(result).all()
    assert np.allclose(result[:, :, 1:3], 1) and result[:, :, 3].max() < 1e-6
    shadow = 1 - result[:, :, 0]
    x = (np.arange(1024) + .5) / 256 - 2
    centres = (shadow @ x) / shadow.sum(1)
    # A wing two metres above the receiver should shift by -2 tan(roll).
    error = abs(centres + 2 * (np.arange(65) - 32) / 64)
    assert error.max() < 12 / size and np.all(np.diff(centres) < 0)
    assert abs(shadow.max() - .42) < 1e-5
    assert np.all(((shadow > .001) & (shadow < .419)).sum(1) > 0)
    print(f"PASS single mesh at {size}, 65 roll samples, maximum centre error {error.max():.6f} m")

# Probe the production cabin receiver. A narrow pane 1.5 m above the
# receiver casts onto a horizontal strip. Sample the same map at two budgets.
s = (root / 'UnityProject/Assets/ReAtmo/Shaders/Atmosphere/CabinSun.shader').read_text()
chart = s[s.index('float3 Chart'):s.index('struct Caster')]
receiver = s[s.index('float ThroughPane'):s.index('ENDCG', s.index('float ThroughPane'))]
code = '''
#define UNITY_UNROLL [unroll]
#define UNITY_BRANCH [branch]
RWStructuredBuffer<float4> output : register(u0);
static float4 _RCS_Centre=float4(0,0,0,1./96);
static float4 _RCS_Sun, _RCS_Right, _RCS_Up;
static float4 _RCS_Axis=float4(1,0,0,1);
static float4 _RCS_Tint=float4(1,.97,.91,0);
static float3 _WorldSpaceCameraPos=float3(0,.6,0);
static int mode;
struct Receiver { float3 p; float3 normal; };
''' + chart + '''
float4 readMap(float4 t)
{
    // Intersect the light ray at this texel with each plane.
    float x=(t.x-.5)*16/_RCS_Sun.y;
    float k=_RCS_Sun.x/_RCS_Sun.y;
    float paneX=x+1.5*k;
    float glass=Chart(float3(paneX,1.5,0)).z;
    float solid=Chart(float3(x,0,0)).z;
    if(abs(paneX)>.135 || abs(t.y-.5)*8>.19 || mode==1) glass=1;
    if(mode==2) solid=Chart(float3(x+.7*k,.7,0)).z;
    if(mode==3 && paneX>0) solid=Chart(float3(x+1.45*k,1.45,0)).z;
    return float4(solid,glass,0,0);
}
#define tex2Dlod(t,p) readMap(p)
''' + receiver.replace(': SV_Target','') + '''
[numthreads(8,1,1)]
void main(uint3 tid : SV_DispatchThreadID)
{
    uint j=tid.x;
    float k=(float(j/1024)-32)/64;
    _RCS_Sun=float4(normalize(float3(k,1,0)),1);
    _RCS_Right=float4(_RCS_Sun.y/16,-_RCS_Sun.x/16,0,1./WIDTH);
    _RCS_Up=float4(0,0,1./8,2./WIDTH);
    Receiver r;
    r.p=float3((float(j%1024)+.5)/256-2,0,0);
    r.normal=float3(0,1,0);
    mode=0;
    float open=ReceiveFrag(r).x;
    mode=1;
    _RCS_Tint.w=1;
    float sealed=ReceiveFrag(r).x;
    mode=2;
    float blocked=ReceiveFrag(r).x;
    mode=3;
    _RCS_Tint.w=0;
    float partial=ReceiveFrag(r).x;
    output[j]=float4(open,sealed,blocked,partial);
}
'''
for size in (1024, 1536):
    result = run(code.replace('WIDTH', str(size)), 65 * 1024).reshape(65, 1024, 4)
    assert np.isfinite(result).all()
    assert (result[:, :, 1:3] == 0).all(), 'Light leaked past the hull or seat'
    direct, half = result[:, :, 0], result[:, :, 3]
    x = (np.arange(1024) + .5) / 256 - 2
    centres = (direct @ x) / direct.sum(1)
    error = abs(centres + 1.5 * (np.arange(65) - 32) / 64)
    assert error.max() < 16 / size and np.all(np.diff(centres) < 0)
    assert np.allclose(half.sum(1) / direct.sum(1), .5, atol=.065)
    assert np.all((half @ x) / half.sum(1) < centres - .05)
    print(f"PASS cabin at {size}, 65 angles, maximum centre error {error.max():.6f} m, shade and seat occlusion")

# Look across the beam at a back-facing panel, then turn off haze or sun.
air_code = code[:code.index('    mode=0;')] + '''
    r.normal=float3(0,-1,0);
    mode=0;
    _RCS_Tint.w=1;
    float haze=ReceiveFrag(r).x;
    _RCS_Tint.w=0;
    float off=ReceiveFrag(r).x;
    _RCS_Tint.w=1;
    _RCS_Sun.w=0;
    float4 night=ReceiveFrag(r);
    output[j]=float4(haze,off,night.x,night.w);
}
'''
air = run(air_code.replace('WIDTH', '1536'), 65 * 1024)
assert 0 < air[:, 0].max() < .06 and np.all(air[:, 1:3] == 0) and np.all(air[:, 3] == 1)
print("PASS cabin shafts, independent haze switch and night cutoff")

# Exercise the production depth and visibility gates with synthetic samples
# from a tree's shadow mask. Discard is the identity for DstColor / Zero.
s = (root / 'UnityProject/Assets/ReAtmo/Shaders/Atmosphere/CanopyLight.shader').read_text()
pixel = s[s.index('float Beam('):s.index('ENDCG')].replace(': SV_Target', '').replace('discard;', 'return 1;')
code = '''
#define UNITY_UNROLL [unroll]
#define UNITY_BRANCH [branch]
#define SAMPLE_DEPTH_TEXTURE_LOD(tex,uv) testZ
#define tex2Dlod(tex,uv) sampleMask(uv)
#define ScreenUV(i) float2(.5,.5)
#define ScreenNdc(i) float2(0,0)
#define SceneEyeDepth(z) z
#define ViewDirection(i) float3(0,0,-1)
#define ViewToWorldDirection(d) d
struct FullscreenVaryings { uint id; };
RWStructuredBuffer<float4> output : register(u0);
static float4 _RCL_Crowns[3];
static float4 _RCL_Info;
static float4 _RCL_Sun;
static float _RCL_Ready, testZ, centreLight, neighbourLight;
float4 sampleMask(float4 t)
{
    float a = all(t.xy == .5) ? centreLight : neighbourLight;
    return a.xxxx;
}
''' + pixel + '''
[numthreads(8,1,1)]
void main(uint3 tid : SV_DispatchThreadID)
{
    FullscreenVaryings i;
    i.id=tid.x;
    int c=i.id%16;
    float k=(float(i.id/16)-32)/32;
    float3 sun=normalize(float3(k,1,0));
    _RCL_Sun=float4(sun,.22);
    _RCL_Ready=c==1 ? 0 : 1;
    testZ=c==2 ? 1e20 : c==3 ? 2 : 10;
    float3 target=float3(0,0,-10);
    _RCL_Crowns[0]=float4(target+sun*(c==4 ? -6 : c==5 ? 50 : 6),.25);
    _RCL_Crowns[1]=_RCL_Crowns[2]=_RCL_Crowns[0];
    _RCL_Info=float4(.01,.01,c==6?0:c==7?3:1,48);
    centreLight=c==8 ? 0 : c==9 ? .4 : 1;
    neighbourLight=c==9 ? .8 : c==10 ? 1 : .25;
    output[i.id]=CanopyPixel(i);
}
'''
canopy = run(code, 65*16).reshape(65,16,4)
assert np.isfinite(canopy).all() and np.allclose(canopy[:,:,3], 1)
assert np.allclose(canopy[:,[1,2,3,4,5,6,8,9,10],:], 1)
assert np.allclose(canopy[:,0], canopy[:,7]) and np.allclose(canopy[:,0,0], 1.165)
assert np.all(canopy[:,0,0] > canopy[:,0,2])
print("PASS canopy mask, 65 sun directions, foreground, sky, overlap and missing shadows")

# Trace the actual aircraft light helper against a dense reference. The ray
# crosses an off-axis cone, a point source and a cone aimed back at the eye.
volume = (root / 'UnityProject/Assets/ReAtmo/Shaders/Clouds/VolumeClouds.shader').read_text()
lamps = volume[volume.index('        bool LampInterval'):volume.index('        // End aircraft cloud lights.')]
lamp_code = """
#define UNITY_BRANCH [branch]
RWStructuredBuffer<float4> output : register(u0);
static const float4 _RV_LampWindow = float4(0, 0.3, 3, 0);
static const float4 _RV_LampPos[3] = {
    float4(-0.045, 0, 0.065, 0.122), float4(0, 0, 0.1, 0.04), float4(0, 0, 0.15, 0.122)
};
static const float4 _RV_LampAxis[3] = {
    float4(1, 0, 0, 0.9781476), float4(0, 0, 0, -1), float4(0, 0, -1, 0.9781476)
};
static const float4 _RV_LampRGB[3] = {
    float4(1, 0, 0, 108), float4(0, 1, 0, 1), float4(0, 0, 1, 108)
};
""" + lamps + """
[numthreads(8,1,1)] void main(uint3 tid : SV_DispatchThreadID)
{
    uint j = tid.x;
    float3 d = normalize(float3((int(j % 65) - 32) / 32.0, 0, 1));
    int cells = (int)(j / 65) * 5;
    float3 rgb = 0;
    for (int i = 0; i < 40; ++i)
    {
        float lo = i * 0.005;
        if (i >= cells) break;
        rgb += AircraftScatter(d, lo, lo + 0.005) * 0.005;
    }
    float2 span = float2(0, 0.2);
    bool hit = LampInterval(d, float4(0,0,0.04,0.12), float4(0,0,1,0.9781476), span);
    output[j] = float4(rgb, hit ? span.y - span.x : 0);
}
"""
actual = run(lamp_code, 65 * 16).reshape(16, 65, 4)
assert np.isfinite(actual).all() and (actual >= 0).all()
assert not actual[0, :, :3].any() and not actual[1, 32, :3].any()
assert actual[4, 32, :3].min() > 0 and abs(actual[0, 32, 3] - .12) < 1e-5
assert not actual[:, 0, 3].any() and not actual[:, -1, 3].any()
t = (np.arange(20000) + 0.5) * 1e-5
for ix, slope in enumerate(np.linspace(-1, 1, 65)):
    z = t / np.hypot(slope, 1)
    x = slope * z
    for ch, (dx, dz, radius, axial) in enumerate([
            (x + .045, z - .065, .122, x + .045),
            (x, z - .10, .04, None),
            (x, z - .15, .122, .15 - z)]):
        r = np.hypot(dx, dz)
        q = (r / radius) ** 2
        angular = 1 if axial is None else np.clip((axial / r - .9781476) * 108, 0, 1)
        power = np.maximum(0, 1 - q) ** 2 / (1 + 12 * q) * angular ** 2 * (3 - 2 * angular)
        expected = np.r_[0, np.cumsum(power)[2499::2500] * 1e-5]
        np.testing.assert_allclose(actual[:9, ix, ch], expected, atol=0.00012, rtol=0.006)
print('PASS aircraft cloud light intervals, beam falloff, foreground cutoffs and point sources')

from cloud_forms import check_cloud_forms
check_cloud_forms(root, run)

from booster_trails import check_booster
check_booster(root, run)
