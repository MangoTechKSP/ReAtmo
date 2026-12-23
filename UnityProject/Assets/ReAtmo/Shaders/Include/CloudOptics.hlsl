#ifndef REATMO_CLOUD_OPTICS_INCLUDED
#define REATMO_CLOUD_OPTICS_INCLUDED

float _RA_IcePillars;
float _RA_IceHalo;

// Randomly oriented hexagonal prisms. A 60-degree wedge has minimum
// deviation 2 asin(n/2) - pi/3. Approximate visible indices 1.307,
// 1.310, 1.314 give the red inner edge and a mostly white outer shoulder.
bool InIceHalo(float cosine)
{
    return cosine > 0.898794 && cosine < 0.939693; // 20 to 26 degrees
}

float3 IceHaloProfile(float cosine, float pixelAngle, float discRadius)
{
    float angle = acos(cosine);
    float3 delta = angle - float3(0.37720, 0.38117, 0.38647);
    float width = sqrt(0.0044*0.0044 + 0.25*discRadius*discRadius + 0.16*pixelAngle*pixelAngle);
    // Finite source and pixel support soften the caustic. Suppress unresolved
    // peaks and fade the outward tail before the angular rejection boundary.
    float peak = min(1.0, 0.005 / width) * smoothstep(0.3491, 0.371, angle)
        * (1.0 - smoothstep(0.420, 0.4537, angle));
    float3 edge = smoothstep(-1.5*width, width, delta);
    float3 ring = peak * edge * exp(-max(delta, 0) * 52.0);
    return lerp(ring.ggg, ring, 0.60);
}

float3 LunarIceHalo(float3 view, float3 up, float radius, float pixelAngle)
{
    float3 result = 0;
    float cosine = dot(view, _RA_Reflector.xyz);
    UNITY_BRANCH if (_RA_Reflected.w > 0 && InIceHalo(cosine))
    {
        float mu = dot(up, _RA_Reflector.xyz);
        float3 ring = IceHaloProfile(cosine, pixelAngle, _RA_Reflector.w);
        result = _RA_Reflected.rgb * lerp(ring.ggg, ring, 0.25)
            * (PlanetShadow(radius, mu) * smoothstep(-0.07, 0.30, mu));
    }
    return result;
}

// The reflection half-vector joins the directions from the ice plate
// to the light and to the eye. A narrow tilt distribution about the
// local vertical confines the glints to the light's vertical meridian.
float IcePillarProfile(float3 view, float3 source, float3 up, float pixelAngle, float discRadius)
{
    float separation = dot(view, source);
    float elevation = dot(source, up);
    UNITY_BRANCH if (separation < 0.956 || elevation < -0.14 || elevation > 0.24) return 0;
    float3 halfVector = source - view;
    float axial = dot(halfVector, up);
    float axialSquared = axial * axial;
    float sidewaysSquared = max(0, dot(halfVector, halfVector) - axialSquared);
    float tiltWidth = abs(axial) * 0.041;
    float pixelWidth = max(0.00035, 0.64 * pixelAngle + 0.38 * discRadius);
    float variance = tiltWidth * tiltWidth + pixelWidth * pixelWidth;
    float glints = exp(-0.5 * sidewaysSquared / variance) * tiltWidth * rsqrt(variance);
    return glints * smoothstep(0.956, 0.976, separation) *
        smoothstep(-0.14, -0.075, elevation) * (1 - smoothstep(0.078, 0.24, elevation));
}

float3 LunarPillar(float3 view, float3 up, float radius, float pixelAngle)
{
    UNITY_BRANCH if (_RA_Reflected.w <= 0) return 0;
    float glints = IcePillarProfile(view, _RA_Reflector.xyz, up, pixelAngle, _RA_Reflector.w);
    UNITY_BRANCH if (glints <= 0.0001) return 0;
    return _RA_Reflected.rgb * SunTransmittance(radius, dot(up, _RA_Reflector.xyz)) * glints;
}

// Approximate the first diffraction lobe for a narrow distribution of
// 15 micrometre water droplets. The Airy first zero is 1.22 lambda / D.
// q = squared chord distance has solid angle measure pi dq. Both quartic
// kernels have equal area, so the narrow peak borrows from the broad rim.
float3 CloudCorona(float cosine, float discRadius, float pixelAngle)
{
    float q = max(0, 2 * (1 - cosine));
    float3 radius = (1.22 / 15.0) * float3(0.64, 0.55, 0.46);
    float3 area = radius * radius;
    // Axis variance of this kernel is radius^2 / 10.8. Add a uniform disc
    // and a square pixel by their variance, preserving integrated energy.
    float blur = 2.7 * discRadius * discRadius + 0.9 * pixelAngle * pixelAngle;
    float3 sharp = rcp(area + blur);
    float wide = rcp(0.12 * 0.12 + blur);
    float3 core = saturate(1 - q * sharp);
    float skirt = saturate(1 - q * wide);
    core = core * core * core * (0.5 + 0.5 * core);
    skirt = skirt * skirt * skirt * (0.5 + 0.5 * skirt);
    float resolve = (1 - smoothstep(0.025, 0.040, discRadius)) *
                    (1 - smoothstep(0.010, 0.022, pixelAngle));
    return resolve * area * (sharp * core - wide * skirt);
}

// A weak, wavelength-separated backscatter feature in liquid droplets. The
// red ring is wider than blue. Evaluate once per viewing ray, away from ice.
float3 DropletGlory(float cosine, float pixelAngle)
{
    if (cosine > -0.9962) return 0;
    float angle = sqrt(max(0,2.0*(1.0+cosine)));
    float width = max(0.0048,1.55*pixelAngle);
    float3 offset = (angle-float3(0.041,0.035,0.029))/width;
    float3 secondary = (angle-float3(0.068,0.059,0.050))/(width*1.43);
    float resolved = 1.0-smoothstep(0.005,0.025,pixelAngle);
    return resolved * (exp(-offset*offset)+0.36*exp(-secondary*secondary));
}

#endif
