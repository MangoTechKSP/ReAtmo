float4 _RE_Air;      // surface heating, condensation, aerosols, rainbow
float _RE_RadiationFog;
float4 _RE_Climate;  // time, reentry heating, evaporated moisture, refraction enabled
float4 _RE_Shock;    // camera-relative km and characteristic length
float4 _RE_ShockAxis;

float2 RainDepth(PlanetRay ray,float3 up,float altitude)
{
    float2 limit;
    if(!RaySphere(ray.origin,ray.dir,_RA_Radii.x+_RW_Parameters.y,limit.x,limit.y)) return 0;
    float start=max(0,limit.x),end=min(ray.surfaceT,min(limit.y,52));
    if(end<=start) return 0;
    // Sample fixed view intervals. Moving the ground or the cloud bottom
    // clips only the last interval, instead of relocating the entire rain field.
    float vertical=dot(ray.dir,up);
    float curve=(1-vertical*vertical)/(2*_RA_Radii.x);
    float3 drift=_RE_Wind.xyz*0.047;
    float ceiling=max(0.12,_RW_Parameters.y);
    float water=0,lo=start,span=0.78;
    UNITY_LOOP for(int k=0;k<14;k++)
    {
        if(lo>=end || water>18.0) break;
        float hi=min(end,lo+span);
        float t=(lo+hi)*0.5;
        float h=max(0,altitude+t*(vertical+t*curve));
        float level=saturate(h/ceiling);
        float3 p=ray.dir*t-drift*(1-level);
        float sampleRain=SampleStorm(p).r;
        // A shaft fans out below its parent cloud and evaporates as it falls.
        float dissolve=smoothstep(0.0,0.38,level);
        float profile=(0.71+0.29*dissolve)*(1-smoothstep(0.56,1.0,level));
        float visibility=1-smoothstep(19,50,t);
        water+=sampleRain*profile*visibility*(hi-lo);
        lo=hi;
        span=min(span*1.33,5.75);
    }
    return water*float2(1-_RW_Parameters.z,_RW_Parameters.z);
}

float RainImpact(float3 hit,float3 normal,float3 up,float time,float rain,float pixelSize,out float2 slope)
{
    slope=0;
    if(pixelSize>0.08 || rain<0.025) return 0;
    float3 n=mul((float3x3)_RE_Body,normal);
    float3 p=mul((float3x3)_RE_Body,hit*1000)+_RE_Anchor.xyz;
    float2 surface=abs(n.y)>max(abs(n.x),abs(n.z)) ? p.xz : abs(n.x)>abs(n.z) ? p.zy : p.xy;
    float2 cell=floor(surface*6.4);
    float random=frac(dot(cell,float2(0.7548777,0.5698403)));
    float age=frac(time*(1.45+random*1.3)+random*19);
    float wetness=smoothstep(0.03,0.85,rain);
    float fade=(1-smoothstep(0.30,0.78,age))*(1-smoothstep(0.023,0.08,pixelSize));
    float2 offset=frac(surface*6.4)-0.25-0.50*frac(float2(random*14.37,random*37.89));
    float radial=length(offset);
    float radius=0.04+0.58*age;
    float ring=1-smoothstep(0.019,0.11,abs(radial-radius));
    float upward=abs(dot(normal,up));
    slope=offset/max(0.05,radial)*ring*wetness*fade*0.035*upward;
    float splash=(1-smoothstep(0.02,0.2,radial))*exp(-14*age);
    return (ring*0.36*upward+splash*0.62)*wetness*fade;
}

// Primary bow near the antisolar direction. Water dispersion increases
// the angular radius from violet (40.6 degrees) to red (42.3 degrees).
float3 RainBow(float3 dir,float3 up,float daylight,float rainbowRain)
{
    if(rainbowRain<=0.013 || dot(up,_RA_SunDir.xyz)<0) return 0;
    float c=dot(dir,-_RA_SunDir.xyz);
    if(c<0.725 || c>0.782) return 0;
    float angle=acos(clamp(c,-1,1));
    float3 delta=(angle-float3(0.7383,0.7248,0.7090))*220;
    float3 arc=exp(-delta*delta);
    return arc*(0.095*daylight*(1-exp(-0.25*rainbowRain)));
}

float LowLayerPath(float distance,float altitude,float elevation,float radius,float scale)
{
    float curvature=(1-elevation*elevation)/(2*radius);
    float4 t=distance*float4(0.06943,0.33001,0.66999,0.93057);
    float4 h=max(0,altitude+t*(elevation+curvature*t));
    return distance*dot(exp(-h/scale),float4(0.17393,0.32607,0.32607,0.17393));
}

void ApplyAirOptics(FullscreenVaryings i,PlanetRay ray,float3 up,float daylight,float altitude,
    float2 rainDepth,inout float3 scene,inout float3 lum,inout float3 trans)
{
    float distance=min(ray.surfaceT,60);
    float elevation=dot(ray.dir,up);
    float clock=_RE_Climate.x;
    float heat=_RE_Air.x;
    float condensate=_RE_Air.y;
    float aerosols=_RE_Air.z;
    // Add boundary haze in radiance units. The old constant grey source
    // was still fully exposed at night, outlining the entire sea horizon.
    if(_RE_Air.z>0 || condensate>0 || _RE_RadiationFog>0)
    {
        float fog=LowLayerPath(distance,altitude,elevation,_RA_Radii.x,0.14+_RE_Climate.z*0.30);
        float haze=LowLayerPath(distance,altitude,elevation,_RA_Radii.x,0.78);
        float depth=(condensate*0.135*fog+aerosols*0.079*haze)*(1-smoothstep(6,9,altitude));
        if (_RE_RadiationFog>0 && altitude<1.5)
            depth += _RE_RadiationFog * 0.81 * LowLayerPath(distance,altitude,elevation,_RA_Radii.x,0.079);
        float3 filter=exp(-depth*float3(0.93,1.0,1.07));
        float solar=dot(up,_RA_SunDir.xyz);
        float twilight=smoothstep(-0.155,0.028,solar);
        float warm=twilight*(1-smoothstep(-0.02,0.19,solar))*saturate(0.48+dot(ray.dir,_RA_SunDir.xyz)*0.52);
        float3 tint=lerp(float3(0.44,0.61,0.84),float3(1,0.50,0.23),warm);
        float3 scatter=tint*(0.00008+0.010*twilight+0.061*daylight);
        // Keep some of the actual sky radiance for the forward lobe.
        lum=lum*filter+(scatter+min(lum,0.16)*0.29)*(1-filter);
        trans*=filter;
    }

    // Range-limited bending in the heated boundary layer. n-1 decreases
    // with rising temperature in constant pressure, to first order.
    float horizon=abs(elevation);
    float bend=0,horizontal=0,mirage=0,turnAngle=0;
    if(_RE_Climate.w>0.5 && altitude<2.5 && horizon<0.12)
    {
        float path=LowLayerPath(min(distance,35),altitude,elevation,_RA_Radii.x,0.18);
        bend=(0.000085*path)*(1-smoothstep(0.045,0.12,horizon));
        if(heat>0.025)
        {
            float turbulence=Noise2(ScreenNdc(i)*float2(191,248)+float2(clock*1.9,-clock*2.4))-0.5;
            float unstable=heat*(1-exp(-path*0.62))*exp(-altitude*12)*(1-smoothstep(0.021,0.08,horizon));
            bend+=unstable*(0.0026*turbulence-0.00105);
            horizontal=unstable*0.0011*(Noise2(ScreenNdc(i)*float2(236,197)+float2(-clock*2.8,clock*1.4))-0.5);
            float turn=sqrt(2*0.000032*max(0,heat))*exp(-altitude*12);
            turnAngle=turn;
            mirage=unstable*smoothstep(0.2,1.2,distance)*
                (1-smoothstep(0.15*turn,1.0*turn,abs(elevation+turn*0.56)))*smoothstep(0,0.002,-elevation);
        }
    }
    // Turbulent differential refraction at the stellar background. Sample
    // once at the perturbed direction, and modulate the point intensity.
    float twinkle=0;
    if(_RE_Climate.w>0.5 && !ray.hasSurface && altitude<4 && elevation>0 && dot(up,_RA_SunDir.xyz)<0.03)
    {
        float airMass=exp(-altitude*0.85)/(0.17+elevation*4.6);
        float random=Noise2(ScreenNdc(i)*float2(766,679)+float2(clock*6.7,clock*3.8))-0.5;
        bend+=random*0.00048*saturate(airMass);
        twinkle=random*0.15*saturate(airMass)*smoothstep(0.06,0.18,elevation)*smoothstep(0.03,0.27,max(scene.r,max(scene.g,scene.b)));
    }

    if(_RE_Shock.w>0)
    {
        float t=dot(_RE_Shock.xyz,ray.dir);
        if(t>0 && t<ray.surfaceT+_RE_Shock.w)
        {
            float3 front=ray.dir*t-_RE_Shock.xyz;
            float axis=dot(front,_RE_ShockAxis.xyz);
            float mach=_RE_ShockAxis.w;
            float heatFlux=_RE_Climate.y;
            float3 side=front-_RE_ShockAxis.xyz*axis;
            float radius=length(side);
            float cone=_RE_Shock.w*0.29+max(0,-axis)/sqrt(max(0.1,mach*mach-1));
            float belt=(1-smoothstep(0.0,0.25,abs(radius-cone)/_RE_Shock.w))*
                smoothstep(-3.7,-0.16,axis/_RE_Shock.w)*(1-smoothstep(0.09,0.47,axis/_RE_Shock.w));
            float billow=Noise2(float2(radius,axis)*284+float2(clock*9,-clock*12))-0.5;
            bend+=belt*(_RE_Shock.w/max(t,0.02))*0.026*(billow+0.24);
            horizontal-=belt*billow*0.002;
            float outside=smoothstep(t,t+_RE_Shock.w*0.65,ray.surfaceT);
            lum+=float3(1,0.28,0.075)*heatFlux*belt*outside*0.023;
        }
    }
    if(abs(bend)+abs(horizontal)>0.00006)
    {
        float eye;
        float3 side=normalize(cross(up,ray.dir)+float3(1e-6,0,0));
        float2 uv=ScreenUV(i);
        float2 shift=ProjectScreen(ray.dir+up*bend+side*horizontal,eye)-uv;
        float2 pixels=shift*_ScreenParams.xy;
        // Bound displacement in pixels, not FOV. Do not sample through
        // the foreground silhouette or blend two displaced copies of a hull.
        float2 shifted=uv+shift*min(1.0,1.75/max(0.001,length(pixels)));
        if(all(shifted>0.002) && all(shifted<0.998))
        {
            float originalDepth=SceneEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(uv,0,0)));
            float eyeDepth=SceneEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(shifted,0,0)));
            bool clear=originalDepth>1e18 && eyeDepth>1e18;
            bool same=originalDepth>max(45.0,1000*(_RE_Shock.w+length(_RE_Shock.xyz))) &&
                abs(eyeDepth-originalDepth)<0.035*originalDepth;
            if(clear || same) scene=tex2Dlod(_RA_SceneCopy,float4(CopyUV(shifted),0,0)).rgb;
        }
    }
    scene*=1+twinkle;
    // Rays that turn through the hot layer carry an inverted strip of sky.
    // Blend only well beyond local objects.
    float reflected=mirage*saturate(0.11+daylight)*(1-saturate(rainDepth.x+rainDepth.y));
    if(reflected>0.002)
    {
        float eye;
        float3 turned=normalize(ray.dir-up*(2*elevation+turnAngle*0.9));
        float2 mirror=ProjectScreen(turned,eye);
        if(all(mirror>0.003) && all(mirror<0.997))
        {
            float depth=SceneEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(mirror,0,0)));
            float distant=smoothstep(160,450,depth);
            float3 image=tex2Dlod(_RA_SceneCopy,float4(CopyUV(mirror),0,0)).rgb;
            scene=lerp(scene,image,reflected*distant*0.73);
            lum+=float3(0.40,0.54,0.72)*reflected*daylight*smoothstep(1000,3000,depth)*0.028;
        }
    }
}
