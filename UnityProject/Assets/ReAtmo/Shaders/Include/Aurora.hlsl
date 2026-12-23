float4x4 _AU_Frame;
float4 _AU_Shell, _AU_Control, _AU_Phase;

// Periodic value noise along a field-line footprint. Integer cell counts
// close the oval without a discontinuity at +/- pi.
float AuroraStrands(float turns, float cells)
{
    float x=frac(turns)*cells;
    float2 n=floor(x)+float2(0,1);
    n-=step(cells,n)*cells;
    n=frac((n+17.37)*0.1031);
    n*=n+33.33;
    n=frac(n*(n+n));
    float t=frac(x);
    return lerp(n.x,n.y,t*t*(3-2*t))-0.5;
}

float3 AuroraSegment(float3 origin, float3 dir, float3 sun, float lo, float hi)
{
    if (hi<=lo) return 0;
    float3 p0=origin+lo*dir, p1=origin+hi*dir;
    float baseR=_AU_Shell.x, depth=_AU_Shell.y-baseR;
    float limit=cos(_AU_Shell.z+4.6*_AU_Shell.w);
    if (max(abs(p0.y),abs(p1.y)) < limit*baseR) return 0;
    if (min(dot(p0,sun),dot(p1,sun))>0.07*_AU_Shell.y) return 0;
    int count=(int)_AU_Control.w;
    float ds=(hi-lo)/count;
    float3 light=0;
    UNITY_LOOP for(int k=0;k<count;k++)
    {
        float t=lo+(k+0.5)*ds;
        float3 p=origin+t*dir;
        float r=length(p);
        float h=saturate((r-baseR)/depth);
        float night=1-smoothstep(-0.19,0.07,dot(p,sun)/r);
        // Dipole field line r = L sin^2(theta). Map height back to
        // one magnetic footpoint to keep curtains coherent vertically.
        float foot=length(p.xz)/r*sqrt(baseR/r);
        float offset=(foot-sin(_AU_Shell.z))/_AU_Shell.w;
        if (abs(offset)>4 || night<=0) continue;
        float az=atan2(p.z,p.x)*sign(p.y);
        float4 f=_AU_Phase;
        float arc=az+0.044*sin(5*az+f.x)+0.013*sin(14*az-f.y);
        float midnight=-dot(p.xz,sun.xz)/max(1,length(p.xz));
        float fold=0.49*sin(4*arc+f.x)+0.26*sin(11*arc-f.y)+0.13*sin(25*arc+f.z)+0.68*midnight;
        float d=offset-fold;
        float pixel=t*_RA_March.z/max(1,r*_AU_Shell.w);
        float width=0.116+min(0.52,pixel*0.55+ds*0.085/(r*_AU_Shell.w));
        float secondary=(d-0.78-0.48*sin(9*arc+f.y))/(width*1.62);
        float split=smoothstep(-0.3,0.7,sin(6*az+f.x+fold*2));
        float curtain=exp(-d*d/(width*width))+0.39*split*exp(-secondary*secondary);
        UNITY_BRANCH if (curtain < 0.0001) continue;
        // Break the periodic comb while keeping the strands attached to
        // magnetic longitude and continuous across the date line.
        float turns=(arc+0.006*sin(37*az+f.y)+0.003*sin(93*az-f.w))*0.15915494;
        float broad=AuroraStrands(turns+0.003*sin(f.y),153);
        float fine=AuroraStrands(turns+0.001*sin(f.z),653);
        float beam=0.61+0.55*broad+0.16*sin(27*arc+f.z+3*fold)
                  +0.46*fine*(1-smoothstep(0.01,0.085,pixel));
        float active=saturate(0.46+0.26*midnight+0.37*sin(3*arc-f.x)+0.26*sin(7*arc+f.y));
        float flux=curtain*0.23/width*lerp(max(0.01,beam),0.64,saturate(pixel))*active*night;
        float3 z=(h-float3(0.058,0.17,0.52))*float3(15,6.7,3.6);
        float3 bands=exp(-z*z);
        // O I green / red and a low N2+ fringe; H2 UV in false colour.
        float3 earth=bands.x*float3(0.16,0.05,0.27)+bands.y*float3(0.052,1,0.34)+bands.z*float3(0.19,0.042,0.096);
        float3 giant=bands.x*float3(0.38,0.04,0.22)+bands.y*float3(0.21,0.49,1)+bands.z*float3(0.36,0.10,0.72);
        light+=flux*lerp(earth,giant,_AU_Control.y)*smoothstep(0,0.045,h)*(1-smoothstep(0.78,1,h));
    }
    return light*ds/depth;
}

float4 AuroraFrag(FullscreenVaryings i):SV_Target
{
    PlanetRay ray=BuildPlanetRay(i);
    if (BehindBody(ray.worldDir) || (!ray.geometry && _RA_Flags.y<0.5)) discard;
    float a,b,c,d;
    if (!RaySphere(ray.origin,ray.dir,_AU_Shell.y,a,b)) discard;
    a=max(0,a); b=min(b,ray.surfaceT);
    if (b<=a) discard;
    float3x3 frame=(float3x3)_AU_Frame;
    float3 origin=mul(frame,ray.origin),dir=mul(frame,ray.dir),sun=mul(frame,_RA_SunDir.xyz);
    float3 glow;
    if (RaySphere(ray.origin,ray.dir,_AU_Shell.x,c,d))
        glow=AuroraSegment(origin,dir,sun,a,min(b,c))+AuroraSegment(origin,dir,sun,max(a,d),b);
    else glow=AuroraSegment(origin,dir,sun,a,b);
    if (_AU_Control.z>0 && ray.originRadius<_AU_Shell.x)
    {
        float dist;
        glow*=SampleCloudBuffers(i.uv,ray.surfaceT,dist).a;
    }
    float mu=dot(ray.origin,ray.dir)/ray.originRadius;
    float air=exp(-max(0,ray.originRadius-_RA_Radii.x)/8);
    glow*=0.42*_AU_Control.x*exp(-0.12*air/max(0.045,mu));
    return float4(_RA_Flags.w>0.5 ? glow*(_RA_Sun.a*0.1) : LinearToTarget(Tonemap(glow)),0);
}
