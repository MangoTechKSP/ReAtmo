#ifndef REATMO_CIRRUS_LAYOUT_INCLUDED
#define REATMO_CIRRUS_LAYOUT_INCLUDED

// Only the high bank envelope drifts here. Keep the Earth flow lookup in
// geographic coordinates. Stock planets already rotate the layer itself.
float2 _RC_BankRotation; // cosine, sine
float CirrusLayout(float3 p, float footprint)
{
    p.xz = _RC_BankRotation.x*p.xz + _RC_BankRotation.y*float2(p.z,-p.x);
    // Five oblique long waves on the sphere give irregular, continuous
    // banks across poles and the longitude seam. Select the upper ~5%
    // of the field, keeping the ice density inside a bank unchanged.
    float f = sin(dot(p,float3(43,81,-23))) + sin(dot(p,float3(-54,17,61)))
            + sin(dot(p,float3(19,-57,-84))) + 0.75*sin(dot(p,float3(97,67,41)))
            + 0.57*sin(dot(p,float3(-121,134,-81)));
    float width = 0.22 + min(1.6,48*footprint);
    float bank = smoothstep(2.36-width,2.36+width,f);
    return lerp(bank,0.05,smoothstep(0.009,0.03,footprint));
}
#endif
