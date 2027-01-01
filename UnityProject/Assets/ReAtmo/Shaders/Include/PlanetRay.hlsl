#ifndef REATMO_PLANET_RAY_INCLUDED
#define REATMO_PLANET_RAY_INCLUDED

// Builds, for one pixel, the view ray in the planet's frame (kilometres, planet centre at the origin) and
// finds what the ray runs into: scene geometry from the camera depth texture, and the planet's sea-level
// sphere, which stands in for any surface that is not in the depth texture (scaled-space planets, oceans).
// Requires UnityCG.cginc, Fullscreen.hlsl and AtmosphereCommon.hlsl.

float4x4 _RA_AtmosphereFrame;
float4 _RA_CamPos;  // xyz camera position relative to the planet centre
float4 _RA_SunDir;  // xyz unit vector towards the sun
float4 _RA_Sun;     // rgb sunlight colour and strength, a exposure
float4 _RA_Reflector; // direction to the strongest reflecting body, angular radius
float4 _RA_Reflected; // night-adapted colour of the reflecting body, strength in w
float _RA_DropletOptics;
float4 _RA_Flags;   // x 1 = scene depth, 2 = scaled relief only, y 1 = also treat pixels without geometry, z 1 = target stores gamma-encoded colour, w 1 = target is HDR
float4 _RA_March;   // x step count, y jitter, z pixel angle in radians, w prefer actual scaled surface

UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);

// Camera-target passes also test the live opaque depth attachment. Some
// part shaders write depth there without contributing a ShadowCaster to
// _CameraDepthTexture. A cleared sample must not put the limb on the ship.
// Use a short guard plane only in the rarefied upper atmosphere and space.
// At lower altitudes, scaled views and probes retain the full air path.
float OrbitalDepthGuard(float altitude, float height, float units, float depthMode)
{
    if (depthMode != 1 || units <= 0 || units > 0.00101 || height <= 0) return 0;
    return min(0.5, max(0,altitude)*0.01)*smoothstep(0.58,0.86,altitude/height)/units;
}

FullscreenVaryings PlanetCompositeVert(uint vertexID : SV_VertexID)
{
    FullscreenVaryings o = FullscreenVert(vertexID);
    float distanceToGuard = OrbitalDepthGuard(length(_RA_CamPos.xyz)-_RA_Radii.x,
        _RA_Radii.z, _RA_Radii.w, _RA_Flags.x);
    o.positionCS.z = UNITY_NEAR_CLIP_VALUE;
    if (distanceToGuard > _ProjectionParams.y)
    {
        float eye = min(distanceToGuard,0.95*_ProjectionParams.z);
        float4 plane = mul(UNITY_MATRIX_P,float4(0,0,-eye,1));
        o.positionCS.z = clamp(plane.z/max(plane.w,1e-6),-1.0,1.0);
    }
    return o;
}

int _RA_MaskCount;
float4 _RA_Masks[8];
bool BehindBody(float3 dir)
{
    UNITY_LOOP for (int k=0;k<_RA_MaskCount;k++)
    {
        float4 disc=_RA_Masks[k];
        float3 limb=cross(dir,disc.xyz);
        if (dot(dir,disc.xyz)>0 && dot(limb,limb)<disc.w) return true;
    }
    return false;
}

struct PlanetRay
{
    float3 origin;
    float3 dir;
    float3 worldDir;
    float originRadius;
    bool geometry;      // the depth texture has something on this pixel
    float sceneT;       // distance to that geometry
    bool hitGround;     // the ray meets the sea-level sphere in front of the camera
    float groundT;
    float surfaceT;     // nearest of geometry and ground, or a very large number
    bool hasSurface;
};

PlanetRay BuildPlanetRay(FullscreenVaryings i, bool readCenterDepth)
{
    PlanetRay ray;
    float3 viewDir = ViewDirection(ScreenNdc(i));
    ray.worldDir = ViewToWorldDirection(viewDir);
    float3 raw = mul((float3x3)_RA_AtmosphereFrame, ray.worldDir);
    float pathScale = length(raw);
    ray.dir = raw / max(pathScale, 1e-6);

    // Keep the eye just above sea level so the maths never starts inside the planet.
    float rg = _RA_Radii.x;
    float3 o = _RA_CamPos.xyz;
    float ro = length(o);
    float minR = rg + 0.0005;
    if (ro < minR)
    {
        o = ro > 1e-6 ? o * (minR / ro) : float3(0.0, minR, 0.0);
        ro = minR;
    }
    ray.origin = o;
    ray.originRadius = ro;

    ray.geometry = false;
    ray.sceneT = 1e20;
    if (readCenterDepth && _RA_Flags.x > 0.5)
    {
        float raw = SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture, float4(ScreenUV(i), 0.0, 0.0));
        float eye = SceneEyeDepth(raw);
        if (eye < 1e19)
        {
            ray.geometry = true;
            ray.sceneT = eye / max(-viewDir.z, 1e-4) * (_RA_Radii.w * pathScale);
        }
    }

    float g0, g1;
    ray.hitGround = RaySphere(o, ray.dir, rg, g0, g1) && g0 > 0.0;
    ray.groundT = ray.hitGround ? g0 : 1e20;

    // Stock scaled depth can contain sky, map icons or another planet.
    // Only a near-side mountain can shorten this ray. Ocean and missing or
    // unrelated depth retain the analytic surface, including at the limb.
    UNITY_BRANCH if (_RA_Flags.x > 1.5 && ray.geometry)
    {
        float r = length(o + ray.dir * ray.sceneT);
        ray.geometry = ray.sceneT <= -dot(o,ray.dir) && r > rg && r <= rg * 1.05;
        if (!ray.geometry) ray.sceneT = 1e20;
    }

    ray.surfaceT = min(ray.sceneT, ray.groundT);
    // Mirage displaces its scaled surface on both sides of sea level. A
    // front-facing depth near this planet belongs to that surface even when
    // it lies behind the ideal sphere. Keep the sphere for missing depth.
    if (_RA_March.w > 0.5 && ray.geometry && ray.sceneT > ray.groundT &&
        ray.sceneT <= -dot(o, ray.dir))
    {
        float radius = length(o + ray.dir * ray.sceneT);
        if (abs(radius - rg) < rg * 0.01) ray.surfaceT = ray.sceneT;
    }
    ray.hasSurface = ray.geometry || ray.hitGround;
    return ray;
}

PlanetRay BuildPlanetRay(FullscreenVaryings i)
{
    return BuildPlanetRay(i, true);
}

// Colour handling. The game's framebuffer holds display-referred, usually gamma-encoded colour.
float3 TargetToLinear(float3 c)
{
    return _RA_Flags.z > 0.5 ? pow(max(c, 0.0), 2.2) : c;
}

float3 LinearToTarget(float3 c)
{
    return _RA_Flags.z > 0.5 ? pow(max(c, 0.0), 1.0 / 2.2) : c;
}

// Scene radiance (sun = _RA_Sun) to display range.
float3 Tonemap(float3 radiance)
{
    return 1.0 - exp(-radiance * _RA_Sun.a);
}

#endif
