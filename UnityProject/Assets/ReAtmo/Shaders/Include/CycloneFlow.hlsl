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
#endif
