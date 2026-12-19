#ifndef REATMO_FULLSCREEN_INCLUDED
#define REATMO_FULLSCREEN_INCLUDED

// Fullscreen triangle generated from the vertex id (drawn with DrawProcedural, 3 vertices), plus the
// helpers that turn a pixel into a view ray. Requires UnityCG.cginc to be included first.
//
// Three vertical conventions are in play and are kept apart on purpose:
//   uv      raster coordinates of the target being written. A texture that was copied from the current
//           target (the scene copy) is addressed with these.
//   ndc     raw clip-space xy as rasterised.
//   screen  the camera's own notion of up, independent of whether Unity is rendering upside down into an
//           intermediate target. Camera textures (depth) and view rays use this.

struct FullscreenVaryings
{
    float4 positionCS : SV_POSITION;
    float2 uv : TEXCOORD0;
    float2 ndc : TEXCOORD1;
};

FullscreenVaryings FullscreenVert(uint vertexID : SV_VertexID)
{
    FullscreenVaryings o;
    float2 v = float2((vertexID << 1) & 2, vertexID & 2);
    o.positionCS = float4(v * 2.0 - 1.0, 0.0, 1.0);
    o.ndc = o.positionCS.xy;
    o.uv = v;
#if UNITY_UV_STARTS_AT_TOP
    o.uv.y = 1.0 - o.uv.y;
#endif
    return o;
}

// Inverse of the camera's projection matrix and its camera-to-world rotation, both in OpenGL convention
// (camera looks down -Z), set from script. _RA_Flip: x = extra vertical flip of rays and depth lookups
// (+1 or -1), y = 1 to flip scene-copy lookups. Both exist only as a field override for odd setups.
float4x4 _RA_InvProj;
float4x4 _RA_CamToWorld;
float4 _RA_Flip;

float2 ScreenNdc(FullscreenVaryings i)
{
    return float2(i.ndc.x, i.ndc.y * _ProjectionParams.x * _RA_Flip.x);
}

float2 ScreenUV(FullscreenVaryings i)
{
    return ScreenNdc(i) * 0.5 + 0.5;
}

float2 SceneCopyUV(FullscreenVaryings i)
{
    return float2(i.uv.x, lerp(i.uv.y, 1.0 - i.uv.y, _RA_Flip.y));
}

// View-space direction through a pixel (unit length, -Z forward).
float3 ViewDirection(float2 screenNdc)
{
    // The scaled camera's far plane rounds to infinity (w=0). A point inside the
    // frustum gives the same perspective direction without a homogeneous divide.
    float4 v = mul(_RA_InvProj, float4(screenNdc, 0.0, 1.0));
    return normalize(v.xyz);
}

float3 ViewToWorldDirection(float3 viewDir)
{
    return normalize(mul((float3x3)_RA_CamToWorld, viewDir));
}

// At the local camera's 0.21..750000 m range the rounded GPU projection differs
// from coefficients reconstructed from near/far by kilometres at orbital distances.
// Invert the matrix terms used to write depth. Keep the cleared depth as open sky.
float SceneEyeDepth(float raw)
{
#if defined(UNITY_REVERSED_Z)
    if (raw <= 0.0) return 1e20;
    return UNITY_MATRIX_P._m23 / max(raw + UNITY_MATRIX_P._m22, 1e-12);
#else
    return raw >= 1.0 ? 1e20 : LinearEyeDepth(raw);
#endif
}

// Interleaved gradient noise: cheap, well distributed per-pixel random value in [0, 1).
float InterleavedGradientNoise(float2 pixel)
{
    return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
}

#endif
