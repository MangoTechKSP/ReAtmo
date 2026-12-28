#ifndef REATMO_CYCLONE_FLOW_INCLUDED
#define REATMO_CYCLONE_FLOW_INCLUDED

// Chord d on the unit sphere gives tan(great-circle distance / 2).
// For inward/tangential speed ratio a, the streamline invariant is
// signed azimuth + log(tan(distance/2))/a. A change of hemisphere
// reverses rotation but never turns low-level inflow into outflow.
float CycloneTrack(float3 delta, float3 c, float4 data, float d2, float pitch, out float spin)
{
    float3 east = normalize(float3(-c.z,0,c.x));
    float angle = atan2(dot(delta,cross(east,c)), dot(delta,east)+1e-9);
    spin = data.w * (angle - data.z*6.2831853) - 12*data.y;
    float radial = max(d2,1e-10)*4 / ((4-d2)*data.x*data.x);
    return spin + (0.5/pitch)*log(radial);
}

// A shared contour for the liquid chart, ice shield and flight volume.
// Spin is signed in the storm frame. Integer harmonics keep the azimuth
// seam closed. Shear displaces one side of the eye, while rotating lobes
// curl into the wall. Leave the wind calculation and ray bounds spherical.
float CycloneRing(float ring, float spin, float4 data, float pixelRadii)
{
    float seed = data.z * 6.2831853;
    float shear = sin(spin + seed + 8.0*data.y);
    float turn = spin + 0.48*shear + 0.61*(ring-0.64);
    float oval = cos(2*spin + seed*1.71 + 3.0*data.y);
    float scallop = sin(3*turn - seed) + 0.55*cos(5*turn + seed*2.2);
    float fine = 1-smoothstep(0.15,0.54,pixelRadii);
    float shape = 0.071*shear + (0.084+0.055*data.z)*oval + 0.065*scallop*fine;
    float weight = (1-smoothstep(1.25,2.86,ring)) * (1-smoothstep(0.48,1.35,pixelRadii));
    return ring * (1 + clamp(shape,-0.23,0.23)*weight);
}

// Separate high ice fades out over the convective system. Use the same
// measure for visible cirrus, sunlight, the sky probe and water reflections.
float _RW_CycloneCount;
float4 _RW_Cyclones[6];

float CycloneArea(float rr, float speed)
{
    return smoothstep(18,34,speed) * (1-smoothstep(0.0074,0.0256,rr));
}

float CycloneAreaAt(float3 p)
{
    float area = 0;
    UNITY_LOOP for (int i=0; i<(int)_RW_CycloneCount; i++)
    {
        float4 center = _RW_Cyclones[i];
        float3 delta = p-center.xyz;
        area = max(area,CycloneArea(dot(delta,delta),center.w));
    }
    return area;
}

// Keep solar relief and reduce the deep blue skylight cast on exposed
// cumulonimbus. The extra diffuse return fades in shadow and at dusk.
float3 CycloneWhite(float3 lit, float exposure)
{
    float y = dot(lit,float3(0.2126,0.7152,0.0722));
    float lift = 0.19/(0.08+y);
    return lerp(lit, y*(1+lift), saturate(exposure));
}
#endif
