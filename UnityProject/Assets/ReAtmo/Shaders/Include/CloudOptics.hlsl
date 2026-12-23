#ifndef REATMO_CLOUD_OPTICS_INCLUDED
#define REATMO_CLOUD_OPTICS_INCLUDED

float _RA_IcePillars;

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
