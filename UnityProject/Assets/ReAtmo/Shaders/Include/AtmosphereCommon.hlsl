#ifndef REATMO_ATMOSPHERE_COMMON_INCLUDED
#define REATMO_ATMOSPHERE_COMMON_INCLUDED

// Shared atmosphere model: medium description, lookup-table parametrisation and phase functions.
// All lengths are kilometres in a frame centred on the planet.
//
// The model follows the published physically based sky literature: a Rayleigh and a Mie component with
// exponential density profiles, an absorbing layer with a tent profile, a transmittance table indexed by
// (radius, zenith cosine) and a multiple-scattering table indexed by (sun zenith cosine, altitude).

#define RA_PI 3.14159265358979

float4 _RA_SkyExposure; // sky gain, HDR gain, menu daylight, sine of apparent stellar radius
float4 _RA_Radii;       // x ground radius, y top radius, z atmosphere depth, w kilometres per world unit of the camera
float4 _RA_Rayleigh;    // rgb scattering per km at sea level, a 1 / scale height
float4 _RA_MieScat;     // rgb scattering per km at sea level, a 1 / scale height
float4 _RA_MieExt;      // rgb extinction per km at sea level, a anisotropy g
float4 _RA_Absorb;      // rgb absorption per km at the layer centre
float4 _RA_AbsorbShape; // x layer centre altitude, y 1 / half width
float4 _RA_Ground;      // rgb ground albedo, w optical depth of diffuse haze
float4 _RA_LutSize;     // xy transmittance table size, zw multiple-scattering table size

sampler2D _RA_TransLut;
sampler2D _RA_MsLut;

struct MediumSample
{
    float3 scatR;
    float3 scatM;
    float3 ext;
    float2 densityMR; // Mie and Rayleigh profiles before scattering and haze
};

MediumSample SampleMedium(float altitude)
{
    float h = max(altitude, 0.0);
    float dR = exp(-h * _RA_Rayleigh.a);
    float dM = exp(-h * _RA_MieScat.a);
    // Smooth the centre and both ends while preserving integrated opacity.
    float dA = 1.0-smoothstep(0.0,1.0,abs(h-_RA_AbsorbShape.x)*_RA_AbsorbShape.y);
    MediumSample m;
    m.densityMR = float2(dM, dR);
    m.scatR = _RA_Rayleigh.rgb * dR;
    m.scatM = _RA_MieScat.rgb * dM;
    m.ext = m.scatR + _RA_MieExt.rgb * dM + _RA_Absorb.rgb * dA;
    // A dilute, broad scattering tail is most visible along grazing paths.
    // Integrate it in the same medium for sunlight, sky and ocean reflections;
    // taper to zero before the shell ends so there is no bright outer ring.
    if (_RA_Ground.w > 0)
    {
        float z = saturate(h / _RA_Radii.z);
        float haze = _RA_Ground.w * (5.6 / _RA_Radii.z) * exp(-5.6 * z)
                   * (1 - smoothstep(0.62, 1.0, z));
        m.scatR += haze * float3(0.81, 0.88, 0.94);
        m.ext += haze;
    }
    return m;
}

// Intersection of a ray with a sphere centred on the origin. Written through the closest-approach vector,
// which stays accurate when the origin is far away compared with the radius.
bool RaySphere(float3 o, float3 d, float radius, out float t0, out float t1)
{
    float b = dot(o, d);
    float3 l = o - b * d;
    float disc = radius * radius - dot(l, l);
    if (disc < 0.0)
    {
        t0 = -1.0;
        t1 = -1.0;
        return false;
    }
    float s = sqrt(disc);
    t0 = -b - s;
    t1 = -b + s;
    return true;
}

float RayleighPhase(float cosTheta)
{
    return 3.0 / (16.0 * RA_PI) * (1.0 + cosTheta * cosTheta);
}

// Cornette-Shanks phase function.
float MiePhase(float cosTheta, float g)
{
    float g2 = g * g;
    float k = 3.0 / (8.0 * RA_PI) * (1.0 - g2) / (2.0 + g2);
    return k * (1.0 + cosTheta * cosTheta) / pow(max(1.0 + g2 - 2.0 * g * cosTheta, 1e-4), 1.5);
}

float TexelToUnit(float u, float size) { return saturate((u - 0.5 / size) / (1.0 - 1.0 / size)); }
float UnitToTexel(float x, float size) { return 0.5 / size + x * (1.0 - 1.0 / size); }

// ---- transmittance table: x = distance to the top boundary (normalised), y = radius (through rho)

float2 TransmittanceUV(float r, float mu)
{
    float rg = _RA_Radii.x, rt = _RA_Radii.y;
    float H = sqrt(max(rt * rt - rg * rg, 0.0));
    float rho = sqrt(max(r * r - rg * rg, 0.0));
    float disc = r * r * (mu * mu - 1.0) + rt * rt;
    float d = max(-r * mu + sqrt(max(disc, 0.0)), 0.0);
    float dMin = rt - r;
    float dMax = rho + H;
    float xMu = (d - dMin) / max(dMax - dMin, 1e-6);
    float xR = rho / H;
    return float2(UnitToTexel(saturate(xMu), _RA_LutSize.x), UnitToTexel(saturate(xR), _RA_LutSize.y));
}

void TransmittanceParams(float2 uv, out float r, out float mu)
{
    float rg = _RA_Radii.x, rt = _RA_Radii.y;
    float xMu = TexelToUnit(uv.x, _RA_LutSize.x);
    float xR = TexelToUnit(uv.y, _RA_LutSize.y);
    float H = sqrt(max(rt * rt - rg * rg, 0.0));
    float rho = H * xR;
    r = sqrt(rho * rho + rg * rg);
    float dMin = rt - r;
    float dMax = rho + H;
    float d = dMin + xMu * (dMax - dMin);
    mu = d <= 1e-6 ? 1.0 : (H * H - rho * rho - d * d) / (2.0 * r * d);
    mu = clamp(mu, -1.0, 1.0);
}

// Transmittance from radius r towards zenith cosine mu, to the top of the atmosphere. The planet itself
// is not considered here.
float3 TransmittanceToTop(float r, float mu)
{
    r = clamp(r, _RA_Radii.x, _RA_Radii.y);
    return tex2Dlod(_RA_TransLut, float4(TransmittanceUV(r, mu), 0.0, 0.0)).rgb;
}

// Project a finite disc onto the local horizon. The derivative of solar
// elevation in cosine space is rg/r at the limb. Use the default disc when
// baking a view-independent scattering table with no observer data.
float PlanetShadow(float r, float muSun)
{
    float rg = _RA_Radii.x;
    float sinH = min(rg / max(r, rg), 1.0);
    float muHorizon = -sqrt(max(1.0 - sinH * sinH, 0.0));
    float disc = _RA_SkyExposure.w > 0 ? _RA_SkyExposure.w : 0.00465;
    float x = clamp((muSun - muHorizon) / max(1e-7, sinH * disc), -1.0, 1.0);
    // Odd least-squares fit of circular segment area, constrained to both
    // contacts. Maximum absolute error 0.00071 on a straight limb.
    float s = x * x;
    return saturate(0.5 + x * (0.63804865 + s * (-0.12318373 + s * (0.03388929 - 0.04875421 * s))));
}

// Diffuse cloud illumination fades over a short twilight band below the
// local limb. The higher ice layers still see the sun after the ground sets.
float CloudTwilight(float r, float muSun)
{
    float groundRatio = min(1.0, _RA_Radii.x / r);
    float aboveLimb = muSun + sqrt(saturate(1.0 - groundRatio * groundRatio));
    return smoothstep(-0.047, 0.025, aboveLimb);
}

// Sunlight reaching a point: atmosphere transmittance times the planet's shadow.
float3 SunTransmittance(float r, float muSun)
{
    return TransmittanceToTop(r, muSun) * PlanetShadow(r, muSun);
}

// ---- multiple-scattering table: x = sun zenith cosine, y = altitude

float2 MultiScatterUV(float altitude, float muSun)
{
    float x = saturate(muSun * 0.5 + 0.5);
    float y = saturate(altitude / _RA_Radii.z);
    return float2(UnitToTexel(x, _RA_LutSize.z), UnitToTexel(y, _RA_LutSize.w));
}

float3 MultiScatter(float altitude, float muSun)
{
    return tex2Dlod(_RA_MsLut, float4(MultiScatterUV(altitude, muSun), 0.0, 0.0)).rgb;
}

#endif
