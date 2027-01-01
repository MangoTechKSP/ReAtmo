float4 _RE_Air;      // surface heating, condensation, aerosols, rainbow
float _RE_RadiationFog;
float _RE_FogBow;    // gain weighted by the liquid fraction of the fog
float _RE_MoonBow;
float4 _RE_Climate;  // time, altitude, evaporated moisture, refraction enabled

bool RainPath(PlanetRay ray,float ceiling,float range,out float start,out float end)
{
    float entry,exit;
    bool hit=RaySphere(ray.origin,ray.dir,_RA_Radii.x+ceiling,entry,exit);
    start=max(0,entry);
    end=min(ray.surfaceT,min(exit,range));
    return hit && end>start;
}

float2 RainDepth(PlanetRay ray,float3 up,float altitude,bool locateRain,out float rainDistance,out float virga)
{
    rainDistance=0;
    virga=0;
    float start,end;
    if(!RainPath(ray,_RW_Parameters.y,52,start,end)) return 0;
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
        float4 chart=SampleStorm(p);
        float sampleRain=chart.r;
        // A shaft fans out below its parent cloud and evaporates as it falls.
        float dissolve=smoothstep(0.0,0.38,level);
        float profile=(0.71+0.29*dissolve)*(1-smoothstep(0.56,1.0,level));
        float visibility=1-smoothstep(19,50,t);
        float depth=sampleRain*profile*visibility*(hi-lo);
        // Dry fallstreaks are visible just below marginal cloud columns.
        // No rain reaches the ground, lens, snowpack or rainbow integral.
        if(_RW_Events.w>0 && chart.r<0.08)
        {
            float above=saturate((h-_RW_Events.z)/max(0.12,ceiling-_RW_Events.z));
            float fringe=smoothstep(0.035,0.17,chart.a)*(1-smoothstep(0,0.08,chart.r));
            float trail=smoothstep(0.23,0.68,above)*(1-smoothstep(0.84,1.0,above));
            virga+=fringe*trail*visibility*(hi-lo)*_RW_Events.w;
        }
        water+=depth;
        UNITY_BRANCH if(locateRain) rainDistance+=depth*t;
        lo=hi;
        span=min(span*1.33,5.75);
    }
    UNITY_BRANCH if(locateRain) rainDistance/=max(water,1e-5);
    return water*float2(1-_RW_Parameters.z,_RW_Parameters.z);
}

// Integrate a shallow, wind-aligned layer in kilometres. Clip the path
// against opaque geometry before evaluating any wind or lighting terms.
void SuspendedWeather(PlanetRay ray,float3 up,float altitude,float sun,inout float3 lum,inout float3 trans)
{
    float4 w=_RW_Suspension;
    float amount=dot(w,float4(1,1,1,1));
    UNITY_BRANCH if(amount<0.002) return;
    float top=dot(w,float4(0.024,0.33,0.052,0.014))/amount;
    float eye=max(0,altitude-_RW_Events.z);
    float vertical=dot(up,ray.dir);
    float lengthKm=min(ray.surfaceT,lerp(1.4,6.0,saturate(w.y)));
    float enter=vertical<0 ? max(0,(eye-top)/max(-vertical,0.0001)) : 0;
    float exit=vertical>0 ? min(lengthKm,(top-eye)/max(vertical,0.0001)) : lengthKm;
    if(exit<=enter) return;
    float mid=(enter+exit)*0.5;
    float level=saturate((eye+mid*vertical)/top);
    // Whole cycles across the 4096 m floating-origin wrap. Advect the
    // filaments with continuous offsets supplied by the local weather clock.
    float3 p=_RE_Anchor.xyz+mul((float3x3)_RE_Body,ray.dir)*(mid*1000)-_RW_Advection.xyz;
    p*=6.283185/4096;
    float3 billow=sin(p.yzx*float3(13,9,11)+p.zxy*float3(7,8,5)+level*2.7);
    float3 streak=sin(p*float3(43,71,57)+billow*1.7);
    float wave=dot(billow,float3(0.41,0.32,0.27));
    float roll=dot(streak,float3(0.36,0.38,0.26));
    float plume=0.62+0.34*wave+0.28*roll*(1-0.72*w.y);
    float weight=(exit-enter)*(1-level)*(1-level)*plume;
    float tau=weight*dot(w,float4(9,1.6,5.4,13));
    float3 tint=lerp(float3(0.78,0.87,0.94),float3(0.86,0.63,0.40),w.y/amount);
    float glow=smoothstep(-0.13,0.04,dot(up,_RA_SunDir.xyz));
    float forward=saturate(dot(ray.dir,_RA_SunDir.xyz));
    float3 veil=tint*(0.0001+0.008*glow+sun*(0.022+0.016*forward*forward));
    float extinction=1-exp(-min(6,tau));
    lum=lerp(lum,veil,extinction);
    trans*=1-extinction;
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

// Broad dot-product bounds avoid evaluating the spectrum or looking up
// the position of the droplets for rays outside the two caustics.
float RainbowCosine(float3 dir,float rainFraction,bool lunar)
{
    UNITY_BRANCH if(rainFraction<=0 || (!lunar && (_RE_Air.w<=0.5 || max(_RA_Sun.r,max(_RA_Sun.g,_RA_Sun.b))<=0)))
        return 0;
    float3 source=lunar ? _RA_Reflector.xyz : _RA_SunDir.xyz;
    float cosine=dot(dir,-source);
    return ((cosine>0.724 && cosine<0.773) || (cosine>0.573 && cosine<0.660)) ? cosine : 0;
}

float3 RainbowSpectrum(float cosine)
{
    float angle=acos(cosine)*(180.0/RA_PI);
    bool primary=cosine>0.70;
    // One internal reflection puts red at the outer edge. Two reflections
    // reverse the order and broaden the weaker secondary bow.
    float4 shortWave=(angle-(primary ? float4(40.60,40.96,41.30,41.57) :
        float4(53.20,52.57,52.03,51.55)))*(primary ? 4.1 : 2.65);
    float3 longWave=(angle-(primary ? float3(41.83,42.07,42.30) :
        float3(51.15,50.77,50.36)))*(primary ? 4.1 : 2.65);
    shortWave=exp(-shortWave*shortWave);
    longWave=exp(-longWave*longWave);
    float3 spectrum=shortWave.x*float3(0.34,0.02,0.83)+shortWave.y*float3(0.03,0.20,1)+
        shortWave.z*float3(0.01,0.68,0.71)+shortWave.w*float3(0.07,0.89,0.06)+
        longWave.x*float3(0.69,0.62,0.02)+longWave.y*float3(0.79,0.26,0.01)+
        longWave.z*float3(0.91,0.04,0.01);
    return spectrum*(primary ? 1.0 : 0.24);
}

float BowVisibility(FullscreenVaryings i,PlanetRay ray,float distance)
{
    // Use the cloud moment as a depth test, so a cloud behind the droplets
    // can supply a dark background without attenuating the bow.
    float visibility=1;
    UNITY_BRANCH if(_RV_Enable.x>0.5)
    {
        float2 moments=tex2Dlod(_RV_Buffer1,float4(i.uv,0,0)).rg;
        if(moments.y>1e-4)
        {
            float cloudDistance=moments.x/moments.y;
            if(cloudDistance<ray.surfaceT)
            {
                float transition=0.25+0.09*distance;
                float foreground=smoothstep(-transition,transition,distance-cloudDistance);
                visibility=1-foreground*(1-tex2Dlod(_RV_Buffer0,float4(i.uv,0,0)).a)*_RV_Weight;
            }
        }
    }
    return visibility;
}

float LunarRainLight(float3 drop,float radius,float3 source)
{
    // Estimate the optical depth through the cached weather deck on the
    // lunar beam. The solar shaft and terrain maps have a different direction.
    float transmission=1;
    UNITY_BRANCH if(_RV_Enable.y>0.5 && radius<_RV_Shell.x)
    {
        float innerStart,innerEnd,outerStart,outerEnd;
        if(RaySphere(drop,source,_RV_Shell.x,innerStart,innerEnd) &&
           RaySphere(drop,source,_RV_Shell.y,outerStart,outerEnd))
        {
            float lengthKm=clamp(outerEnd-innerEnd,0,14);
            float3 sample=normalize(drop+source*(innerEnd+lengthKm*0.5));
            float3 layer=mul((float3x3)_RV_WorldToLayer,sample);
            float cover=LayerCoverage(layer,0.0006+0.12*lengthKm/radius);
            transmission=exp(-0.26*_RV_Shell.w*lengthKm*cover*cover);
        }
    }
    return transmission;
}

float3 RainBow(FullscreenVaryings i,PlanetRay ray,float cosine,float depth,float distance,bool lunar)
{
    UNITY_BRANCH if(depth<=0.013) return 0;
    float3 offset=ray.dir*distance;
    float3 drop=ray.origin+offset;
    float radius=length(drop);
    float3 source=lunar ? _RA_Reflector.xyz : _RA_SunDir.xyz;
    float elevation=dot(drop,source)/radius;
    float lit=PlanetShadow(radius,elevation);
    UNITY_BRANCH if(lit<=0) return 0;
    UNITY_BRANCH if(lunar) lit*=LunarRainLight(drop,radius,source);
    else lit*=CloudBeam(drop,radius)*TerrainLight(offset,radius-_RA_Radii.x);
    UNITY_BRANCH if(lit<=0.001) return 0;

    float visibility=BowVisibility(i,ray,distance);
    float3 light=lunar ? _RA_Reflected.rgb*smoothstep(0.002,0.014,_RA_Reflected.w) : _RA_Sun.rgb;
    float3 direct=light*TransmittanceToTop(radius,elevation)*lit;
    float midHeight=length(ray.origin+0.5*offset)-_RA_Radii.x;
    float3 view=exp(-SampleMedium(midHeight).ext*distance);
    float rainLight=0.14*(1-exp(-0.31*depth));
    float3 spectrum=RainbowSpectrum(cosine);
    if(lunar) spectrum=lerp(spectrum,dot(spectrum,float3(0.2126,0.7152,0.0722)),0.74);
    return spectrum*direct*view*(visibility*rainLight);
}

float LowLayerPath(float distance,float altitude,float elevation,float radius,float scale)
{
    float curvature=(1-elevation*elevation)/(2*radius);
    float4 t=distance*float4(0.06943,0.33001,0.66999,0.93057);
    float4 h=max(0,altitude+t*(elevation+curvature*t));
    return distance*dot(exp(-h/scale),float4(0.17393,0.32607,0.32607,0.17393));
}

// Small droplets broaden the primary caustic until its colours overlap.
// Use cosine space so only rays within the broad rim need any lighting work.
float3 FogBowLight(FullscreenVaryings i,PlanetRay ray,float distance,float altitude,float elevation,
    float solar,float fogDepth,float extinction,float scale,float aerosolDepth)
{
    bool lunar=solar < -0.045 && _RA_Reflected.w>0;
    float3 light=lunar ? _RA_Reflected.rgb : _RA_Sun.rgb;
    float3 toward=lunar ? _RA_Reflector.xyz : _RA_SunDir.xyz;
    float band=(0.78801+dot(ray.dir,toward))/0.045;
    UNITY_BRANCH if(abs(band)>=2.0 || max(light.r,max(light.g,light.b))<=0) return 0;

    // On steep sky rays the first quadrature node can already be above
    // the fog. Blend towards the exponential column once its far end
    // is negligible. Keep the depth-clipped integral for shorter paths.
    float rise=distance*elevation/scale;
    UNITY_BRANCH if(rise>6)
    {
        float column=extinction*scale*exp(-altitude/scale)/max(elevation,1e-5);
        fogDepth=lerp(fogDepth,column,smoothstep(6,18,rise));
    }
    UNITY_BRANCH if(fogDepth<=0.0001) return 0;
    // A representative scattering point within both the visible segment
    // and one mean free path. Downward rays enter the denser air later.
    float travel=min(distance*0.5,rcp(extinction));
    if(elevation>0) travel=min(travel,scale/max(elevation,1e-5));
    else if(elevation<0) travel=max(travel,distance-scale/max(-elevation,1e-5));
    float3 offset=ray.dir*travel;
    float3 drop=ray.origin+offset;
    float radius=length(drop);
    float mu=dot(drop,toward)/radius;
    float sunlit=PlanetShadow(radius,mu);
    UNITY_BRANCH if(sunlit<=0) return 0;
    // The terrain and shaft maps are projected along sunlight only.
    UNITY_BRANCH if(!lunar) sunlit*=CloudBeam(drop,radius)*TerrainLight(offset,radius-_RA_Radii.x);
    UNITY_BRANCH if(sunlit<=0.001) return 0;
    float visibility=BowVisibility(i,ray,travel);
    UNITY_BRANCH if(visibility<=0) return 0;

    float3 beam=light*TransmittanceToTop(radius,mu);
    float midHeight=length(ray.origin+0.5*offset)-_RA_Radii.x;
    float3 air=exp(-SampleMedium(midHeight).ext*travel);
    // Direct illumination is lost in thick fog. The diffuse component
    // remains in the ordinary haze pass and does not form a bow.
    float incoming=extinction*scale*exp(-max(0,radius-_RA_Radii.x)/scale)/max(0.05,mu);
    float single=(1-exp(-fogDepth))*exp(-incoming-0.38*fogDepth-0.5*aerosolDepth);
    float rim=exp(-band*band)*(1-smoothstep(1.45,2.0,abs(band)));
    float3 tint=1+band*float3(0.115,0.005,-0.115);
    return tint*beam*air*(0.075*_RE_FogBow*single*rim*visibility*sunlit);
}

// The inversion follows the basin floor, not every mountain slope. Use
// four quadrature nodes only on cold, calm nights inside a live terrain map.
float BasinPath(float3 dir,float distance,float altitude,float elevation)
{
    float span=min(distance,18.0);
    float curvature=(1-elevation*elevation)/(2*_RA_Radii.x);
    // Clip the integration interval before allocating the quadrature
    // nodes. From 10 km up, a full-ray four-point rule misses a 100 m layer.
    float begin=0;
    UNITY_BRANCH if (elevation < -0.035)
    {
        float descent=rcp(-elevation);
        begin=max(0,(altitude-_RV_Relief.z-0.34)*descent);
        span=min(span,(altitude-_RV_Relief.y+0.055+curvature*span*span)*descent);
        if(span<=begin) return 0;
        // Steep views can span several kilometres of relief. Centre the
        // samples on the actual column, using the visible endpoint as a seed.
        if(elevation < -0.55)
        {
            float2 proj=TerrainUV(dir*span);
            float floorKm=GroundHeight(tex2Dlod(_RV_Terrain,float4(proj,0,0)).r);
            float crossing=(altitude-floorKm+curvature*span*span)*descent;
            begin=max(begin,crossing-0.52*descent);
            span=min(span,crossing+0.13*descent);
            if(span<=begin) return 0;
        }
    }
    span-=begin;
    float4 t=begin+span*float4(0.06943,0.33001,0.66999,0.93057);
    float4 h=altitude+t*(elevation+curvature*t);
    float4 fog=0;
    UNITY_UNROLL for(int j=0;j<4;j++)
    {
        float2 uv=TerrainUV(dir*t[j]);
        float4 sampleMap=tex2Dlod(_RV_Terrain,float4(uv,0,0));
        float pool=saturate((128-sampleMap.b*255)/127);
        float above=h[j]-GroundHeight(sampleMap.r);
        float edge=1-smoothstep(0.36,0.49,TerrainEdge(uv));
        // Avoid a subsurface sheet behind a ridge or a uniform wall above it.
        float depth=0.045+pool*0.105;
        // Bilinear samples from a steep ridge can retain a fraction of the
        // valley mask. Limit the inversion to the highest sheltered floor.
        float lid=1-smoothstep(0.06,0.34,h[j]-_RV_Relief.z);
        fog[j]=pool*pool*edge*lid*smoothstep(-0.055,0,above)*exp(-max(0,above)/depth);
    }
    return span*dot(fog,float4(0.17393,0.32607,0.32607,0.17393));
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
        float fade=1-smoothstep(6,9,altitude);
        float scale=0.14+_RE_Climate.z*0.30;
        float fog=0,haze=0;
        UNITY_BRANCH if(condensate>0 && fade>0)
            fog=LowLayerPath(distance,altitude,elevation,_RA_Radii.x,scale);
        UNITY_BRANCH if(aerosols>0 && fade>0)
            haze=LowLayerPath(distance,altitude,elevation,_RA_Radii.x,0.78);
        float mist=condensate*0.135*fog;
        float dust=aerosols*0.079*haze;
        float depth=(mist+dust)*fade;
        float ground=altitude<1.5 ? _RE_RadiationFog*0.81 : 0;
        float groundDepth=0;
        UNITY_BRANCH if(ground>0)
            groundDepth=ground*LowLayerPath(distance,altitude,elevation,_RA_Radii.x,0.079);
        UNITY_BRANCH if(_RV_Relief.w>0 && _RE_RadiationFog>0 &&
            altitude+min(0,elevation)*min(distance,18.0)<_RV_Relief.z+1.2)
        {
            float pool=BasinPath(ray.dir,distance,altitude,elevation);
            groundDepth+=pool*_RE_RadiationFog*0.92;
        }
        depth+=groundDepth;
        float3 filter=exp(-depth*float3(0.93,1.0,1.07));
        float solar=dot(up,_RA_SunDir.xyz);
        float twilight=smoothstep(-0.155,0.028,solar);
        float warm=twilight*(1-smoothstep(-0.02,0.19,solar))*saturate(0.48+dot(ray.dir,_RA_SunDir.xyz)*0.52);
        float3 tint=lerp(float3(0.44,0.61,0.84),float3(1,0.50,0.23),warm);
        float3 scatter=tint*(0.00008+0.010*twilight+0.061*daylight);
        // Keep some of the actual sky radiance for the forward lobe.
        lum=lum*filter+(scatter+min(lum,0.16)*0.29)*(1-filter);
        trans*=filter;
        float liquid=condensate*0.135*fade;
        UNITY_BRANCH if(_RE_FogBow>0 && liquid+ground>0)
        {
            float height=(liquid*scale+ground*0.079)/(liquid+ground);
            lum+=FogBowLight(i,ray,distance,altitude,elevation,solar,mist*fade+groundDepth,
                liquid+ground,height,dust*fade);
        }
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
            bool same=originalDepth>45.0 &&
                abs(eyeDepth-originalDepth)<0.035*originalDepth;
            if(clear || same) scene=tex2Dlod(_RA_SceneCopy,float4(CopyUV(shifted),0,0)).rgb;
        }
    }
    scene*=1+twinkle;
    // Rays that turn through the hot layer carry an inverted strip of sky.
    // Blend only well beyond local objects.
    float reflected=saturate(mirage*saturate(0.11+daylight)*(1-saturate(rainDepth.x+rainDepth.y)));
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
