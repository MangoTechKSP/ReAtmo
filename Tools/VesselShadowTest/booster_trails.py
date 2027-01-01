"""Compare a continuous solid-motor wake to the same wake with internal joints."""
import numpy as np


def check_booster(root, run):
    src = (root / 'UnityProject/Assets/ReAtmo/Shaders/Atmosphere/FlightTrails.shader').read_text()
    # Keep the production capsule, lighting and extinction. Supply fixed
    # camera rays, a clear scene and a controllable cloud in front.
    start = src.index('float3 axis = b.xyz - a.xyz;', src.index('float4 TrailPixel'))
    body = src[start:src.index('            ENDCG', start)]
    body = body[:body.index('float3 eye =')] + body[body.index('float spanDot ='):]
    body = body[:body.index('float2 uv =')] + 'float surface=1e10, eyeToRay=1;\n' + body[body.index('float projected ='):]
    body = body[:body.index('if (_RT_Params.x')] + """
    if (cloud) { cloudT=0.5; cloudTransmission=.37; }
    """ + body[body.index('int steps ='):]
    code = """
#define UNITY_LOOP [loop]
#define UNITY_BRANCH [branch]
RWStructuredBuffer<float4> output : register(u0);
static const float4 _RT_Clip=0, _RA_March=0, _RA_Flags=0, _RA_Sun=1.55, _RA_Reflected=0;
static const float3 _RT_Light=float3(0,1,0), _RT_WingNormal=0, _RA_CamPos=float3(0,6387,1), _RA_SunDir=float3(0,1,0);
static const float3x3 _RA_AtmosphereFrame=float3x3(1,0,0,0,1,0,0,0,1);
static const float _RT_Time=177.93;
float4 Trail(float lo, float hi, float3 ray, bool cloud, float quality)
{
    float4 a=float4(0,lo,-1,.006), b=float4(0,hi,-1,.006);
    float4 style=float4(1.1,0,.2,32), _RT_Params=float4(0,0,0,quality);
""" + body.replace('discard;', 'return 0;') + """
[numthreads(8,1,1)] void main(uint3 tid : SV_DispatchThreadID)
{
    uint j=tid.x;
    float3 ray=normalize(float3(0,(int(j%160)-80)*.000125,-1));
    int mode=(j/160)%3;
    float q=(j/480)%2;
    bool cloud=j>=960;
    float4 colour;
    if (mode==0) colour=Trail(-.10,.10,ray,cloud,q);
    else
    {
        float end=mode==1 ? 0 : .0005;
        colour=Trail(-.10,-end,ray,cloud,q);
        if (mode==2) {
            float4 mid=Trail(-end,end,ray,cloud,q);
            colour=mid+(1-mid.a)*colour;
        }
        float4 last=Trail(end,.10,ray,cloud,q);
        colour=last+(1-last.a)*colour;
    }
    output[j]=colour;
}
"""
    rgba = run(code, 1920).reshape(2, 2, 3, 160, 4)
    assert np.isfinite(rgba).all() and rgba[0, :, :, :, 3].min() > .45
    np.testing.assert_allclose(rgba[:, :, 0], rgba[:, :, 1], atol=.003)
    np.testing.assert_allclose(rgba[:, :, 0], rgba[:, :, 2], atol=.005)
    np.testing.assert_allclose(rgba[1, :, 0], rgba[0, :, 0] * .37, atol=1e-5)
    print('PASS solid smoke joints, sub-radius live spans, clear sky and cloud occlusion')
