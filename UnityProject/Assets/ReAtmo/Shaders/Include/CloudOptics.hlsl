#ifndef REATMO_CLOUD_OPTICS_INCLUDED
#define REATMO_CLOUD_OPTICS_INCLUDED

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
