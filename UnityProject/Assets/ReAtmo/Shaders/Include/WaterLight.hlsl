// Absorption + out-scattering per metre in clear coastal water (linear RGB).
static const float3 waterLoss=float3(0.086,0.028,0.017);

float3 WaterTransmission(float3 source, float3 deep, float metres, float turbidity)
{
    float3 extinction = waterLoss + saturate(turbidity) * float3(0.019,0.026,0.034);
    float3 remaining = exp(-extinction * max(0.0,metres));
    return lerp(deep, source, remaining);
}

float3 WaterSun(float3 up)
{
    return -refract(-_RA_SunDir.xyz,up,0.75019);
}

// Trace the light back to the moving surface. A shared pair of wave-slope
// bands modulates the incident beam, both for caustics and for the volume.
float FocusedBend(float2 p)
{
    float bend;
    UNITY_BRANCH if (_RE_SpectralOcean > 0.5)
    {
        float2 slope = SpectrumAt(p,0.18).xy;
        bend = dot(slope,float2(0.81,0.59));
    }
    else
    {
        float2 uv=(p-_RE_Drift.xy)/128;
        float2 slope=tex2Dlod(_RE_Waves,float4(uv,0,1.6)).xy-0.5;
        float2 other=tex2Dlod(_RE_Waves,float4(uv.yx*2.37+slope*0.092,0,2.0)).zw-0.5;
        bend=slope.x+other.y*0.73;
    }
    return bend;
}

float FocusedLight(float2 p)
{
    // Calm water still scatters the beam, but has no focusing modulation.
    float drive=saturate(length(_RE_Sea.xy)*0.18);
    float focus=1;
    UNITY_BRANCH if (drive!=0)
    {
        float ridge=1-smoothstep(0.012,0.13,abs(FocusedBend(p)));
        focus=lerp(1,0.49+ridge*1.27,drive);
    }
    return focus;
}

float3 SubmergedView(PlanetRay ray,float3 up,float3 east,float3 north,float clearance,
                     float surfaceT,float sun,float3 original)
{
    float z=min(ray.sceneT,surfaceT);
    float metres=min(z*1000,125);
    float3 edge=ray.dir*min(z,0.125);
    float3 source=0;
    float3 beam=WaterSun(up);
    float2 horizontal=OceanPlane(beam,east,north)*0.001/max(0.5,dot(beam,up));
    float depth=max(0,-clearance);
    float direction=dot(ray.dir,up);
    float2 planar=OceanPlane(ray.dir,east,north)*0.001;
    float2 start=_RE_Origin.xy+horizontal*depth;
    float2 rate=planar-horizontal*direction;
    if(z<0.125 && surfaceT<ray.sceneT)
    {
        float2 at=OceanPlane(edge,east,north);
        float2 slope;
        float compression;
        SeaHeight(at,0,0,slope,compression);
        float4 wake=SampleWaterTrail(edge);
        float3 wakeN=wake.y*_RE_TrailEast+wake.z*_RE_TrailNorth;
        float footprint=max(0.01,metres*_RA_March.z);
        float2 unusedSwell;
        float2 shortSlope = WindSlope(_RE_Origin.xy+at,footprint,0,unusedSwell);
        if (_RE_SpectralOcean > 0.5)
            shortSlope -= SpectrumAt(_RE_Origin.xy+at,footprint).xy*0.48;
        float2 tilt=shortSlope-slope+PatchAt(edge,east,north).yz;
        float3 n=normalize(up+east*tilt.x+north*tilt.y-wakeN);
        float3 exitDir=refract(ray.dir,-n,1.333);
        float cosAir=saturate(dot(exitDir,n));
        float internalReflection=0.021+0.979*pow(1-cosAir,5);
        float3 above=0;
        if(cosAir>0)
        {
            above=TargetToLinear(ReflectedSky(exitDir,up,east,north));
            above+=sun*float3(1,0.96,0.82)*pow(saturate(dot(exitDir,_RA_SunDir.xyz)),1300)*2;
        }
        source=lerp(above,float3(0.003,0.049,0.075)*sun,internalReflection);
    }
    else if(z<0.125 && ray.geometry)
    {
        float d=max(0,depth-metres*direction);
        source=TargetToLinear(original)*exp(-waterLoss*d*0.53);
        UNITY_BRANCH if (sun!=0)
            source*=lerp(1,FocusedLight(start+rate*metres),sun*0.70);
    }
    float3 transmission=exp(-waterLoss*metres);
    float3 light=float3(0.003,0.048,0.086);
    float forward=pow(saturate(dot(ray.dir,beam)),9);
    float scattering=0;
    // A fixed exponential depth grid prevents the beam pattern from
    // stretching whenever the viewing ray hits a different object.
    UNITY_BRANCH if(sun>0 && depth<105)
    {
        float lo=0, span=2.6;
        UNITY_LOOP for(int j=0;j<7;j++)
        {
            if(lo>=metres) break;
            float hi=min(metres,lo+span);
            float m=(lo+hi)*0.5;
            float d=max(0,depth-m*direction);
            scattering+=(hi-lo)*FocusedLight(start+rate*m)*exp(-m*0.052-d*0.074);
            lo=hi;
            span*=1.41;
        }
        scattering*=sun*(0.0022+0.017*forward);
    }
    source*=1-smoothstep(85,125,metres);
    float3 volume=light*(1-transmission)*(0.035+0.72*sun*exp(-depth*0.044));
    volume+=float3(0.32,0.88,1)*scattering;
    return LinearToTarget(source*transmission+volume);
}

// Reproject a refracted sample, rejecting geometry on the dry side and
// off-screen endpoints. The original pixel stays valid at silhouettes.
float3 ThroughWater(PlanetRay ray,float3 off,float3 up,float3 transmitted,float3 scene,
                    float3 deep,float3 bed,inout float opticalPath,float3 east,float3 north,float sun,float turbidity)
{
    float direct=(ray.sceneT-ray.surfaceT)*1000;
    if (!ray.geometry || direct <= 0 || direct > 180)
        return WaterTransmission(bed,deep,opticalPath,turbidity);
    float3 endpoint = ray.dir * ray.sceneT;
    float surfaceAltitude = SeaAltitude(off,up,_RA_Radii.x,_RE_Origin.z*0.001);
    float receiverAltitude = SeaAltitude(endpoint,up,_RA_Radii.x,_RE_Origin.z*0.001);
    float drop = surfaceAltitude-receiverAltitude;
    // A rising ray can enter a crest and hit a submerged wing above
    // the entry point. Check the actual surface only on that uncommon path.
    // Refracting down to a higher receiver has no solution, so keep the
    // original sample and attenuate over the segment behind the crest.
    float path=max(0,drop)/max(0.19,-dot(transmitted,up));
    UNITY_BRANCH if (drop < 0)
    {
        float clearance=1;
        UNITY_BRANCH if(ray.sceneT<0.19)
            clearance=WaterDistance(endpoint,up,east,north,_RE_Origin.z*0.001);
        if(clearance<0) path=direct*smoothstep(0,0.04,-drop);
        else if(drop < -0.04) return WaterTransmission(bed,deep,opticalPath,turbidity);
    }

    // A nearby submerged vessel is a short water path in a deep ocean.
    float3 target=scene;
    UNITY_BRANCH if(drop>0 && ray.surfaceT<0.24 && path>0.06)
    {
        float travel=path;
        float eye;
        float2 uv=ProjectScreen(off*1000+transmitted*travel,eye);
        if(eye>0 && all(uv>0) && all(uv<1))
        {
            float z=SceneEyeDepth(SAMPLE_DEPTH_TEXTURE_LOD(_CameraDepthTexture,float4(uv,0,0)));
            float3 q=(off+transmitted*(travel*0.001))*(min(z,eye+190)/eye);
            float3 diff=q-off;
            // Convert the camera-relative offset from km for the 1.5 to 16 cm surface fade.
            float depth=-1000*dot(diff,up);
            float edge=saturate(20*min(min(uv.x,uv.y),min(1-uv.x,1-uv.y)));
            float weight=edge*smoothstep(0.015,0.16,depth)*(1-smoothstep(0.22,0.67,abs(z-eye)/max(1,travel)));
            weight*=1-smoothstep(0.13,0.24,ray.surfaceT);
            if(weight>0)
            {
                target=lerp(scene,tex2Dlod(_RA_SceneCopy,float4(CopyUV(uv),0,0)).rgb,weight);
                path=lerp(path,length(diff)*1000,weight);
                endpoint=lerp(endpoint,q,weight);
            }
        }
    }
    float3 source=TargetToLinear(target);
    UNITY_BRANCH if(drop>0 && path<32 && sun!=0)
    {
        float depth=max(0,1000*dot(off-endpoint,up));
        float3 light=WaterSun(up);
        float3 intercept=endpoint+light*(depth*0.001/max(0.5,dot(light,up)));
        float focus=FocusedLight(_RE_Origin.xy+OceanPlane(intercept,east,north));
        source*=1+(focus-1)*sun*smoothstep(0,0.5,depth)*(1-smoothstep(12,32,path));
    }
    float3 result=WaterTransmission(source,deep,path,turbidity);
    // At grazing angles the vertical drop can still be small at the
    // search limit. Fade both radiance and its depth-dependent tint.
    UNITY_BRANCH if(direct>150)
    {
        float fade=smoothstep(150,180,direct);
        result=lerp(result,WaterTransmission(bed,deep,opticalPath,turbidity),fade);
        path=lerp(path,opticalPath,fade);
    }
    opticalPath=path;
    return result;
}
