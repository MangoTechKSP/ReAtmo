"""Offline single-mesh shadow regression. Run on Windows with Python 3 and numpy.

Use the production projection and receiver in D3D11 WARP. The test substitutes
a connected triangle mesh and a barycentric depth lookup for Unity's scene.
It does not need the game, Unity editor, a physical GPU or a display.
"""
import ctypes as ct
from pathlib import Path

import numpy as np


def run(source, count):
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
