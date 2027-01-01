"""D3D11 WARP probes for the production cloud functions with controlled weather.

The tests isolate density from the atmosphere and lighting. They use both
controlled inputs and reduced textures baked from the production noise functions.
"""
import numpy as np


def check_cloud_forms(root, run):
    shaders = root / 'UnityProject/Assets/ReAtmo/Shaders'
    volume = (shaders / 'Include/VolumeCloudCommon.hlsl').read_text()
    atlas = (shaders / 'Include/CloudCoverage.hlsl').read_text()
    sky = (shaders / 'Atmosphere/AtmosphereComposite.shader').read_text()
    prefix = """
#define UNITY_BRANCH
#define UNITY_LOOP [loop]
#define UNITY_UNROLL [unroll]
RWStructuredBuffer<float4> output : register(u0);
float4 noiseAt(float3 p)
{
    return sin(float4(dot(p,float3(2,1,-1)),dot(p,float3(1,2,2)),
        dot(p,float3(-1,2,-2)),dot(p,float3(3,1,2)))*6.2831853)
        *cos(float4(p.yzx,p.x)*12.56637);
}
"""
    # Scan through the actual native liquid path. The broad group field
    # selects a low or elevated condensation level independently of density.
    liquid = volume[volume.index('struct LiquidProfile'):volume.index('// A group of updrafts shares')]
    liquid = liquid.replace('float4 _RV_ParcelRotation;', '')
    code = prefix + """
static const float4 _RV_Shell = float4(6372,6382,0.65,3.3);
static const float4 _RV_Noise = float4(1./12,1,0.48,0.19);
static const float4 _RV_March = float4(128,4,1,120);
static const float4 _RV_CovSize = float4(512,9,.44,.19);
static const float4 _RV_Offset = float4(.32,.31,.07,0);
static const float4 _RV_ParcelRotation = float4(1,0,1,0);
static const float _RV_Crown = 0.18;
static float raised;
float4 sampleField(float4 uv)
{
    float4 t = noiseAt(uv.xyz);
    float4 value = float4(.46,.46,.46,.68)+t*float4(.12,.12,.12,.26);
    // Hold the inversion field fixed across mip levels for this comparison.
    value.g = .32+.46*raised;
    return value;
}
#define tex3Dlod(tex, uv) sampleField(uv)
""" + liquid + """
[numthreads(8,1,1)] void main(uint3 tid : SV_DispatchThreadID)
{
    uint j=tid.x;
    int family=j/(128*128);
    raised = (family==3 || family==4) ? 1 : 0;
    float2 air = float2(0.68,0.05);
    if (family==1 || family==4) air=float2(.67,.30);
    if (family==2) air=float2(.97,.10);
    if (family==5) air=float2(.71,.57);
    if (family==6) air=float2(.93,.97);
    if (family==7) air=float2(.05,.57);
    float h=(0.5+(j/128)%128)/128.0*1.2;
    float r=6372+10*h;
    float theta=((int)(j%128)-64)*.36/6372;
    float3 p=float3(sin(theta),cos(theta),0)*r;
    float sun=NativeLiquid(p,r,h,air,.014,.008,0,false);
    float eye=NativeLiquid(p,r,h,air,.014,.008,.025,true);
    float far=NativeLiquid(p,r,h,air,3.5,2,1.0,false);
    output[j]=float4(eye,sun,far,h);
}
"""
    profiles = run(code, 8*128*128).reshape(8,128,128,4)
    assert np.isfinite(profiles).all() and profiles.min() >= 0
    assert not profiles[7,:,:,:3].any(), 'Dry air acquired liquid density'
    names = ['stratus','stratocumulus','nimbostratus','altostratus','altocumulus','cumulus','cumulonimbus']
    for mode in range(3):
        rows = profiles[:7,:,:,mode].mean(axis=2)
        heights = profiles[0,:,0,3]
        center = rows @ heights / rows.sum(axis=1)
        assert np.all(rows.max(axis=1) > .01)
        assert center[0] < center[2] < center[3] and center[1] < center[4] < center[6] + .18, center
        assert rows[6,heights>.72].max() > .006 and not rows[5,heights>.62].any()
        assert rows[2].sum() > 1.8*rows[0].sum()
    for a,b in [(0,1),(3,4)]:
        assert profiles[b,:,:,0].std(axis=1).max() > profiles[a,:,:,0].std(axis=1).max()
    for i,name in enumerate(names):
        print('PASS', name, 'mean vertical optical depth %.2f' % (profiles[i,:,:,0].mean()*12*3.3))

    # Replay with the actual periodic 3D noise functions. Bind a small
    # linear-wrapped brick to exercise normal, unforced inversion selection.
    noise = (shaders / 'Include/Noise.hlsl').read_text()
    bake = (shaders / 'Clouds/CloudNoise.shader').read_text()
    detail = bake[bake.index('                float detail = WorleyFbmTile'):bake.index('            ENDCG',bake.index('                float detail = WorleyFbmTile'))]
    size = 32
    brick_code = prefix + noise + """
float4 Bake(float3 uvw)
{
""" + detail + """
[numthreads(8,1,1)] void main(uint3 tid : SV_DispatchThreadID)
{
    uint j=tid.x;
    float3 p = (float3(j%32, (j/32)%32, j/1024)+.5)/32.0;
    output[j]=saturate(Bake(p));
}
"""
    brick = run(brick_code,size**3).reshape(size,size,size,4)
    sampler = """
Texture3D<float4> brick : register(t0);
SamplerState repeatNoise : register(s0);
#define tex3Dlod(tex,uv) brick.SampleLevel(repeatNoise,(uv).xyz,0)
"""
    native = code[:code.index('float4 sampleField')] + sampler + code[code.index('struct LiquidProfile'):]
    # Force only the broad inversion for the paired comparisons. Every
    # other density, erosion, sunlight and self-shadow input is sampled.
    native = native.replace('LiquidProfile profileData =', 'inversionField.g = raised > 0 ? .92 : .08; LiquidProfile profileData =')
    actual = run(native,8*128*128,brick).reshape(8,128,128,4)
    assert np.isfinite(actual).all() and not actual[7,:,:,:3].any()
    # A roll deck covers more columns, while separate cumulus grows taller.
    occupied = actual[:,:,:,0]>.1
    assert occupied[1].any(axis=0).sum() > occupied[5].any(axis=0).sum()
    assert np.where(occupied[1])[0].max() < np.where(occupied[5])[0].max()
    assert actual[6,64:94,:,0].mean() > .25 and not actual[5,64:94,:,0].any()
    # In unforced weather, distinct inversions must arise from the same
    # periodic field, even with a constant moisture/development chart.
    free = native.replace('inversionField.g = raised > 0 ? .92 : .08; ', '')
    free = free.replace('*.36/6372','*271.0/6372').replace(
        'float3(sin(theta),cos(theta),0)*r',
        'normalize(float3(sin(theta),cos(theta),0.52*sin(3.5*theta)))*r')
    unforced = run(free,128*128,brick).reshape(128,128,4)
    assert unforced[:25,:,0].max() > .1 and unforced[40:74,:,0].max() > .1
    print('PASS production Worley texture, low rolls, tower continuity and automatic elevated layers')

    # Feed actual RAV2 moisture levels through the annual weather calculation.
    # Fix the signed parcel noise and use calm wind to isolate stable fronts.
    annual = atlas[atlas.index('        weather = atlas;'):atlas.index('// Cloud opacity in direction p')]
    model = prefix + liquid[:liquid.index('float StratifiedMass')] + """
static float parcelNoise;
float PerlinFbm(float3 p, float s, int n) { return parcelNoise; }
float Perlin3(float3 p) { return parcelNoise; }
float2 Weather(float latitude, float amount, float4 cyclone)
{
    float2 weather = 0, atlas = float2(amount,0);
    float3 p = float3(sqrt(1-latitude*latitude),latitude,0);
    float3 wind = 0;
    const float4 _RC_Map = 1, _RW_Season = 0, _RC_Climate = 0, _RC_Shape = 0;
    const bool nativeChart = true, liquid = true;
    const float footprint = 0.00001;
    {
""" + annual + """
[numthreads(8,1,1)] void main(uint3 tid : SV_DispatchThreadID)
{
    uint k = tid.x;
    bool tropical = k >= 5;
    float latitude = tropical ? .06 : .7;
    parcelNoise = k==2 || k==3 ? 0.05 : k==4 ? 0.0 : k==5 ? .4 : -.12;
    float amount = k==1 || k==5 ? 246 : 189;
    float4 cyclone = k==6 ? float4(1,0,1,0) : k==7 ? float4(0,1,0,0) : 0;
    float2 weather = Weather(latitude,amount/255.0,cyclone);
    weather.x = smoothstep(0.28,1.05,weather.x);
    float4 group = k==3 ? .8 : .35;
    LiquidProfile profileData = LiquidColumn(weather,smoothstep(.18,.88,weather.x),group,.18);
    output[k] = float4(weather,profileData.middle,profileData.rain + profileData.storm*2);
}
"""
    forecast = run(model,8).reshape(8,4)
    assert forecast[0,0]>.5 and forecast[0,1]<.105 and forecast[1,3]>.9, forecast
    assert .19<forecast[2,1]<.4 and forecast[2,2]==0 and forecast[3,2]>.9, forecast
    assert forecast[4,1]>forecast[0,1] and forecast[5,3]>1.5, forecast
    assert forecast[6,3]==2 and not forecast[7,:2].any(), forecast
    print('PASS stable Earth fronts, elevated cells, tropical convection and cyclone eye')

    # Render matched optical-depth studies from the same weather, camera
    # and production noise. Keep the integration deliberately simple so a
    # change to the adaptive controls can be measured independently of TAA.
    march = (shaders / 'Clouds/VolumeClouds.shader').read_text()
    from cloud_scaling import check_scaling
    check_scaling(march, volume, run, native, brick)
    helpers = march[march.index('        float4 _RV_Adaptive;'):march.index('        float4 _CameraDepthTexture_TexelSize;')]
    study = native[:native.index('[numthreads')] + helpers.replace(
        'float4 _RV_Adaptive;', 'static float4 _RV_Adaptive;') + """
[numthreads(8,1,1)] void main(uint3 tid : SV_DispatchThreadID)
{
    uint j = tid.x;
    uint mode = j / (192*108);
    bool full = (mode & 1)==0;
    bool inside = mode >= 2;
    float2 uv = (float2(j%192,(j/192)%108)+.5-float2(96,54))/96;
    _RV_Adaptive = full ? 0 : float4(.20,.45,.25,cos(radians(24.0)));
    float3 d = normalize(float3(uv.x,uv.y+(inside ? -.07 : -.23),1));
    float peripheral = PeripheralLoss(rsqrt(1+dot(uv,uv)));
    float3 eye = float3(7,6372+(inside ? 1.33 : 4),0);
    raised=0;
    float entry = inside ? 0 : .4;
    float cursor = entry;
    float through = 1, prevDensity = 0, light = 0;
    float spacing = (inside ? .060 : .32)/(1-peripheral);
    float samples = 0;
    for (uint s=0;s<64;s++) {
        if (cursor>=entry+(inside ? 3.84 : 20.48)) break;
        float obscured = ObscuredLoss(through,0);
        float embedded = EmbeddedLoss(entry,cursor-entry,through,prevDensity);
        float dt = min(spacing/max(.4,1-max(obscured,embedded)),entry+(inside ? 3.84 : 20.48)-cursor);
        float3 p = eye+d*(cursor+0.5*dt);
        float r = length(p);
        float h=(r-6372)*.1;
        float2 air = inside ? float2(.86,.96) : float2(.65,.57);
        float density = NativeLiquid(p,r,h,air,.022,.009,.025,true);
        samples++;
        float w=through*(1-exp(-density*dt*3.3));
        through-=w;
        float cutoff=.006+.016*obscured;
        if (through<cutoff) w+=through;
        light+=w*(.29+.67*saturate(h*3)+.24*(1-density));
        cursor+=dt;
        prevDensity=density;
        if (through<cutoff) { through=0; break; }
    }
    output[j]=float4(light,through,samples,peripheral);
}
"""
    study_fields = run(study,4*192*108,brick).reshape(4,108,192,4)
    assert np.isfinite(study_fields).all()
    for i,name in [(0,'outside'),(2,'inside')]:
        ref, adaptive = study_fields[i:i+2]
        saved = 1-adaptive[:,:,2].mean()/ref[:,:,2].mean()
        delta = np.abs(ref[:,:,:2]-adaptive[:,:,:2]).mean()
        assert saved>0 and delta<.022, (name,saved,delta)
        assert not adaptive[40:68,74:118,3].any() and adaptive[0,0,3]>.19
        print('PASS %s study, %.2f%% fewer samples, mean absolute light/transmission difference %.5f' % (name,100*saved,delta))
    # Check that the actual camera-target passes opt into the guard and
    # that normal flight, scaled cameras and menu views remain unchanged.
    planet = (shaders / 'Include/PlanetRay.hlsl').read_text()
    flat = (shaders / 'Clouds/FlatClouds.shader').read_text()
    for shader,names in ((sky,['Exact','Blend','VolumeAurora']),(flat,['Shell','IceVolume']),(march,['Composite'])):
        for name in names:
            stage = shader.split('Name "'+name+'"')[1].split('ENDCG')[0]
            assert '#pragma vertex PlanetCompositeVert' in stage and 'ZTest LEqual' in stage
    guard = planet[planet.index('float OrbitalDepthGuard'):planet.index('int _RA_MaskCount;')]
    test = prefix + """
static float4 _RA_CamPos, _RA_Radii, _RA_Flags, _ProjectionParams;
static float4x4 Projection;
static float nearClip;
#define UNITY_MATRIX_P Projection
#define UNITY_NEAR_CLIP_VALUE nearClip
struct FullscreenVaryings { float4 positionCS; };
FullscreenVaryings FullscreenVert(uint id) {
    FullscreenVaryings o;
    o.positionCS=float4(0,0,0,1);
    return o;
}
""" + guard.replace(' : SV_VertexID','') + """
[numthreads(8,1,1)] void main(uint3 tid : SV_DispatchThreadID)
{
    uint n = tid.x;
    bool reversed = (n&1)==1;
    nearClip = reversed ? 1 : -1;
    _RA_CamPos = float4(0,n==2 || n==3 ? 603 : 690,0,0);
    _RA_Radii = float4(600,670,70,.001);
    _RA_Flags = float4(1,1,1,0);
    _ProjectionParams = float4(1,.21,750000,0);
    Projection = float4x4(1,0,0,0, 0,1,0,0, 0,0,reversed ? 0 : -1,reversed ? .21 : -.42, 0,0,-1,0);
    float z=PlanetCompositeVert(0).positionCS.z;
    float scene=n<4 ? 32 : 9000;
    float opaqueZ = reversed ? .21/scene : 1-.42/scene;
    bool passes = reversed ? z>=opaqueZ : z<=opaqueZ;
    output[n]=float4(passes,OrbitalDepthGuard(90,70,6,1),OrbitalDepthGuard(90,70,.001,0),z);
}
"""
    depth = run(test,8).reshape(8,4)
    assert not depth[:2,0].any() and depth[2:,0].all() and not depth[:,1:3].any()
    assert depth[0,3]>.99 and depth[1,3]<.001
    print('PASS live orbital depth guard, forward and reversed depth, lower flight and scaled isolation')

    # Resolve the actual native high deck against an identical moving
    # sample field. Change only the underlying two-channel meteorology.
    ice = atlas[atlas.index('float2 IceWeather('):atlas.index('float2 CloudWeather(')]
    code = prefix + """
static const float4 _RC_Noise=float4(0,790,0,2.4);
static const float4 _RC_Shape=float4(0,0,.24,0);
static const float4 _RC_IceClock=float4(.37,1,0,0);
static const float4 _RC_Climate=float4(1,1,0,1);
static const float3 _RA_SunDir=float3(.6,.8,0);
static const float3x3 _RC_WorldToLayer=float3x3(1,0,0,0,1,0,0,0,1);
float4 IceSample(float3 p,float span) {return noiseAt(p)*float4(.19,.18,.23,.31);}
""" + ice + """
[numthreads(8,1,1)] void main(uint3 tid : SV_DispatchThreadID)
{
    uint j=tid.x;
    float3 p=normalize(float3(float(j%128)*.000046,1,float(j/128)*.000046));
    float3 wind=float3(10,0,15);
    float4 value;
    value.x=IceWeather(p,.00001,float2(.03,.32),wind,true).x;
    value.y=IceWeather(p,.00001,float2(.89,.32),wind,true).x;
    value.z=IceWeather(p,.00001,float2(.55,.97),wind,true).x;
    value.w=IceWeather(p,.002,float2(.55,.97),wind,true).x;
    output[j]=value;
}
"""
    ice_fields = run(code,128*128).reshape(128,128,4)
    assert np.isfinite(ice_fields).all() and np.all((ice_fields>=0)&(ice_fields<=1))
    thin, cells, veil, distant = np.moveaxis(ice_fields,-1,0)
    assert np.abs(thin-cells).mean() > .04
    assert veil.std() < min(thin.std(),cells.std())*.5 and veil.min()>.10
    assert np.ptp(distant)<1e-5 and abs(distant.mean()-(.118+.178*.97))<1e-4
    ice_bake = bake[bake.index('                float3 drift = float3(PerlinFbmTile'):bake.index('            ENDCG',bake.index('                float3 drift = float3(PerlinFbmTile'))]
    ice_brick = run(brick_code.replace(detail,'    float3 p = uvw;\n' + ice_bake),size**3).reshape(size,size,size,4)
    fine = code[:code.index('float4 IceSample')] + sampler + """
float4 IceSample(float3 uv,float span)
{
    return brick.SampleLevel(repeatNoise,uv,0)-float4(.5,.5,.5,.46);
}
""" + code[code.index('float2 IceWeather'):]
    high_fields = run(fine,128*128,ice_brick).reshape(128,128,4)
    assert np.isfinite(high_fields).all() and np.abs(high_fields[:,:,0]-high_fields[:,:,1]).mean()>.02
    assert high_fields[:,:,2].std() < high_fields[:,:,1].std()
    print('PASS cirrus, cirrocumulus, cirrostratus and distant ice filtering')
    from cloud_banks import check_banks
    check_banks(run, native, brick, fine, ice_brick, flat)

    polar = sky[sky.index('        float PolarVisibility'):sky.index('        // Solar shaft-map')]
    code = prefix + """
struct PlanetRay {float3 origin,dir; float surfaceT;};
static const float4 _RA_Radii=float4(6371,6511,140,0);
static const float4 _RV_PolarIce=float4(6394,6454,1,.3);
static const float3x3 _RV_SkyFrame=float3x3(1,0,0,0,1,0,0,0,1);
static const float4 _RA_March=float4(0,0,.0005,0);
static const float3 _RA_SunDir=float3(1,0,0);
bool RaySphere(float3 o,float3 d,float r,out float a,out float b)
{
    float x=dot(o,d),q=x*x+r*r-dot(o,o);
    float halfWidth=sqrt(max(0,q));
    a=-x-halfWidth;b=-x+halfWidth;
    return q>=0;
}
#define tex3Dlod(tex,uv) (float4(.61,.59,.57,.66)+.16*noiseAt((uv).xyz))
""" + polar + """
[numthreads(8,1,1)] void main(uint3 tid : SV_DispatchThreadID)
{
    uint j=tid.x;
    int scene=j/(128*128);
    bool high=(scene & 1)==1;
    float side=high ? 1 : -1;
    float2 uv=float2(int(j%128)-64,int((j/128)%128)-64)*.00063;
    PlanetRay ray;
    float solar = high ? -.145 : -.055;
    ray.origin=normalize(float3(solar,side,0))*6371.1;
    ray.dir=normalize(float3(1,side*(.27+4*uv.x),uv.y*6));
    ray.surfaceT=scene>=2 ? 1 : 1e5;
    float3 result=PolarCloud(ray,high ? -.145 : -.055,high);
    float lat=side;
    int test=int(j%8);
    if (test==1) lat=-lat;
    if (test==2) lat=0.3;
    float visibility=PolarVisibility(lat,test==3 ? 0 : 1,
        test==4 ? .20 : test==5 ? -.49 : -.095,test==6 ? -.40 : .05,.14,high);
    output[j]=float4(result,visibility);
}
"""
    polar_fields = run(code,4*128*128).reshape(4,128,128,4)
    assert np.isfinite(polar_fields).all() and polar_fields.min() >= 0
    assert not polar_fields[2:,:,:,:3].any(), 'Polar light crossed foreground geometry'
    for i in range(2):
        v = polar_fields[i,0,:8,3]
        assert v[0]>.4 and not v[1:7].any() and v[7]==v[0], v
        assert polar_fields[i,:,:,:3].max() > .004
    pearl = polar_fields[0,:,:,:3]
    assert np.ptp(pearl[:,:,0]-pearl[:,:,2]) > .004, 'Missing iridescence'
    assert np.all(polar_fields[1,:,:,2] >= polar_fields[1,:,:,0])
    print('PASS nacreous and noctilucent ice, latitude, seasons, twilight, sun shadow and depth')
    illuminated = code[:code.index('#define tex3Dlod')] + sampler + code[code.index('        float PolarVisibility'):]
    polar_noise = run(illuminated,4*128*128,brick).reshape(4,128,128,4)
    assert np.isfinite(polar_noise).all() and not polar_noise[2:,:,:,:3].any()
    assert np.ptp(polar_noise[0,:,:,0]-polar_noise[0,:,:,2])>.004
    return actual, high_fields, polar_noise, study_fields
