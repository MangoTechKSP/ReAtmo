using System;
using System.Collections.Generic;
using System.IO;
using ReAtmo.RenderCore;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ReAtmo.EditorTools
{
    // -executeMethod ReAtmo.EditorTools.LensResponseTest.Run
    public static class LensResponseTest
    {
        public static void Run()
        {
            const int w = 768, h = 432;
            bool ok = false;
            var objects = new List<Object>();
            var cb = new CommandBuffer { name = "Lens energy and depth" };
            var old = RenderTexture.active;
            T Keep<T>(T item) where T : Object { objects.Add(item); return item; }
            Material Mat(string name) => Keep(new Material(Shader.Find(name)));
            try
            {
                var output = Environment.GetEnvironmentVariable("REATMO_TEST_OUTPUT");
                if (string.IsNullOrEmpty(output)) output = Path.Combine(Application.dataPath, "../../build/render-test");
                Directory.CreateDirectory(output);
                var lens = Mat(SunFlarePass.FlareShader);
                var flat = Mat(PlanetPasses.FlatCloudShader);
                var volume = Mat(VolumeCloudPass.ShaderName);
                CloudNoise.Build(Mat(CloudNoise.ShaderName));
                var camera = Keep(new GameObject("Optical bench")).AddComponent<Camera>();
                camera.enabled = false;
                camera.cullingMask = 1 << 29;
                camera.allowHDR = true;
                camera.allowMSAA = false;
                camera.renderingPath = RenderingPath.Forward;
                camera.nearClipPlane = .15f;
                camera.farClipPlane = 22000;
                camera.depthTextureMode = DepthTextureMode.Depth;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.fieldOfView = 43;
                camera.targetTexture = Keep(new RenderTexture(w, h, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear));
                camera.AddCommandBuffer(CameraEvent.AfterForwardAlpha, cb);
                var read = Keep(new Texture2D(w,h,TextureFormat.RGBAFloat,false,true));
                var display = Keep(new Texture2D(w,h,TextureFormat.RGB24,false,true));
                var shield = Keep(GameObject.CreatePrimitive(PrimitiveType.Cube));
                shield.layer = 29;
                var black = Mat("Standard");
                black.color = Color.black;
                black.SetFloat("_Glossiness", 0);
                black.SetFloat("_SpecularHighlights", 0);
                black.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
                black.EnableKeyword("_GLOSSYREFLECTIONS_OFF");
                shield.GetComponent<Renderer>().sharedMaterial = black;
                shield.transform.localScale = new Vector3(5,4,.01f);
                shield.SetActive(false);
                var settings = new PassSettings { HdrTarget = true };
                var controls = new FlareSettings { DepthTaps = 12, GhostCount = 8, Spikes = true, Rays = true,
                    Halo = true, Streak = true, HdrGain = 1, Intensity = 1 };
                var source = new SunFlareView { Style = new SunFlareStyle(), UseDepth = true, AngularRadius = .013f };
                void Aim(float x, float y, float range)
                {
                    source.Direction = camera.ViewportPointToRay(new Vector3(x,y,0)).direction;
                    source.SourceDistance = range;
                    source.EyeDepth = range * source.Direction.z;
                }

                double Frame(string name, bool draw = true)
                {
                    cb.Clear();
                    PlanetPasses.SetCamera(cb, camera, settings);
                    if (draw) SunFlarePass.Draw(cb,lens,flat,volume,source,camera,settings,controls);
                    camera.Render();
                    RenderTexture.active = camera.targetTexture;
                    read.ReadPixels(new Rect(0,0,w,h),0,0);
                    read.Apply(false);
                    var pixels = read.GetPixels();
                    double energy = 0;
                    for (int i=0;i<pixels.Length;i++)
                    {
                        Color c = pixels[i];
                        energy += c.r + c.g + c.b;
                        pixels[i] = new Color(Mathf.Sqrt(Mathf.Clamp01(c.r)), Mathf.Sqrt(Mathf.Clamp01(c.g)),
                            Mathf.Sqrt(Mathf.Clamp01(c.b)));
                    }
                    if (!(energy >= 0 && energy < 1e7)) throw new Exception("Nonfinite HDR frame " + name);
                    display.SetPixels(pixels);
                    display.Apply(false);
                    File.WriteAllBytes(Path.Combine(output,name+".png"),display.EncodeToPNG());
                    Debug.Log("[LensTest] " + name + " energy=" + energy.ToString("F4"));
                    return energy;
                }

                void Check(bool valid, string reason) { if (!valid) throw new Exception(reason); }
                // Track both solar limbs through sunrise at the surface,
                // in the stratosphere and from low Earth orbit.
                var savedSource = source;
                var savedControls = controls;
                var savedRotation = camera.transform.rotation;
                float savedFov = camera.fieldOfView;
                try
                {
                    controls = new FlareSettings { ResolveDisc=true, HdrGain=1, Intensity=1 };
                    source = new SunFlareView { Style=new SunFlareStyle { Glow=0, Rays=0, Ghosts=0 },
                        AngularRadius=.00465f };
                    camera.fieldOfView=3;
                    foreach (int altitude in new[] { 0,45,400 })
                    {
                        var world = new PlanetView { RadiusKm=6371, CameraPosKm=Vector3.up*(6371+altitude),
                            Medium=new AtmosphereMedium { GroundRadius=6371, Height=100, RayleighScaleHeight=8 } };
                        float solarHorizon=-Mathf.Acos(6371f/(6371+altitude));
                        camera.transform.rotation=Quaternion.Euler(-solarHorizon*Mathf.Rad2Deg,0,0);
                        float previous=-2;
                        int step=0;
                        foreach(float degrees in new[] { -34f/60,0,.56f })
                        {
                            float altitudeAngle=solarHorizon+degrees*Mathf.Deg2Rad;
                            var direction=new Vector3(0,Mathf.Sin(altitudeAngle),Mathf.Cos(altitudeAngle));
                            source.Direction=direction;
                            Check(!SolarRefraction.Apply(source,world,0) && source.Direction==direction,
                                "Refraction without pressure");
                            Check(SolarRefraction.Apply(source,world,101.325f),"Missing refraction");
                            float apparent=Mathf.Asin(source.Direction.y);
                            float minutes=(apparent-altitudeAngle)*Mathf.Rad2Deg*60;
                            Debug.Log("[LensTest] sunrise km="+altitude+" liftArcmin="+minutes+" scale="+source.VerticalScale);
                            Check(apparent>previous && minutes>0 && source.VerticalScale<1 &&
                                source.VerticalScale>.08f, "Sunrise inversion or disc collapse");
                            if (altitude==0 && step==0) Check(minutes>31 && minutes<36,"Earth solarHorizon calibration");
                            previous=apparent;
                            Check(Frame("sunrise-"+altitude+"km-"+step)>0,"Empty solar disc");
                            step++;
                        }
                        source.Direction=Vector3.up;
                        Check(!SolarRefraction.Apply(source,world,101.325f) && source.VerticalScale==1,"Bent zenith");
                        world.Medium.IsVacuum=true;
                        source.Direction=Vector3.forward;
                        Check(!SolarRefraction.Apply(source,world,101.325f),"Refraction in vacuum");
                    }
                }
                finally
                {
                    camera.fieldOfView=savedFov;
                    camera.transform.rotation=savedRotation;
                    controls=savedControls;
                    source=savedSource;
                }
                // A scaled gas giant is wider at the equator. The ray grazes
                // real air even though it misses a sphere in camera space.
                var gas = new PlanetView { RadiusKm=600, AtmosphereFrame=Matrix4x4.Scale(new Vector3(.8f,1,.8f)),
                    CameraPosKm=new Vector3(605/.8f,0,-1200), Luts=new AtmosphereLuts(),
                    Medium=new AtmosphereMedium { GroundRadius=600, Height=55, RayleighScaleHeight=10,
                        RayleighScattering=new Vector3(.0058f,.0135f,.0331f) } };
                var scene = new List<PlanetView> {gas};
                Aim(.5f,.5f,0);
                double vacuum = Frame("spheroid-clear");
                try
                {
                    gas.Luts.Build(Mat(AtmosphereLuts.ShaderName),gas.Medium);
                    Check(SunFlarePass.FindAir(scene,Vector3.forward,500000)==null,"Air beyond emitter");
                    source.Air=SunFlarePass.FindAir(scene,source.Direction);
                    Check(source.Air==gas,"Lost oblate atmosphere");
                    double edge = Frame("spheroid-grazing");
                    Check(edge>0 && edge<vacuum*.92,"Missing equatorial extinction");
                    var nearer = new PlanetView { CameraPosKm=new Vector3(0,0,-1500), RadiusKm=600,
                        Medium=gas.Medium, Luts=gas.Luts };
                    scene.Add(nearer);
                    Check(SunFlarePass.FindAir(scene,Vector3.forward)==nearer,"Wrong world-space entry order");
                    scene.Reverse();
                    Check(SunFlarePass.FindAir(scene,Vector3.forward)==nearer,"Order-dependent atmosphere");
                    source.Air=null;
                }
                finally { gas.Luts.Release(); }
                gas.SunOccluders.Add(new FlatCloudLayer { AltitudeKm=6 });
                Check(SunFlarePass.CloudsInRange(gas,Vector3.forward,0,.00465f),"Lost equatorial cloud");
                gas.CameraPosKm=new Vector3(605/.8f,0,0);
                Check(SunFlarePass.CloudsInRange(gas,Vector3.right,1300,.01f) &&
                    !SunFlarePass.CloudsInRange(gas,Vector3.right,1100,.01f),"Oblate finite cloud path");
                int hits=0, skipped=0;
                foreach(float stretch in new[] { 1f,.9f,.75f })
                foreach(float angular in new[] { .0001f,.00465f,.0192f,.08f })
                for(int j=0;j<720;j++)
                {
                    float phi=j*Mathf.PI/360;
                    gas.AtmosphereFrame=Matrix4x4.Scale(new Vector3(stretch,1,stretch));
                    gas.CameraPosKm=new Vector3(1200*Mathf.Sin(phi),0,-1200*Mathf.Cos(phi));
                    Vector3 eye=gas.AtmosphereFrame.MultiplyVector(gas.CameraPosKm);
                    bool keep=SunFlarePass.CloudsInRange(gas,Vector3.forward,0,angular);
                    if (!keep) skipped++;
                    for (int sign=-1;sign<=1;sign+=2)
                    {
                        Vector3 ray=new Vector3(.6f*angular*sign,.6f*angular,1).normalized;
                        if (Vector3.Dot(ray,eye)>=0 || Vector3.Cross(ray,eye).sqrMagnitude>=606*606) continue;
                        hits++;
                        Check(keep,"Discarded an intersecting cloud mask ray");
                    }
                }
                Check(skipped>5500 && hits>2000,"Missing cloud prefilter control");
                Debug.Log("[LensTest] 8640 cloud paths, skipped="+skipped+" positive rays="+hits);
                Aim(.71f,.67f,0);
                double star = Frame("sun");
                controls.GhostCount = 0;
                double direct = Frame("sun-no-ghosts");
                Check(star > direct + .5 && direct > 10, "Missing internal reflections");
                controls.GhostCount = 8;
                source.Visibility = .25f;
                Check(Math.Abs(Frame("sun-eclipse")/star-.25) < .002, "Eclipse did not scale sensor energy");
                source.Visibility = 1;
                shield.SetActive(true);
                var centre = source.Direction * (8 / source.Direction.z);
                shield.transform.position = centre;
                double blackLevel = Frame("shield-only",false);
                Check(Math.Abs(Frame("sun-hidden")-blackLevel)<.01,"Sun leaked through terrain");
                shield.transform.position = centre + Vector3.right * 2.5f;
                double half = Frame("sun-half") - Frame("half-shield-only",false);
                Check(half/star > .38 && half/star < .62, "Depth samples unbalanced at a half-disc");
                shield.transform.position = centre;
                // Resolve the photosphere separately from sensor glare. In a
                // partial eclipse the exposed surface must retain its radiance.
                var original = source.Style;
                source.Style = new SunFlareStyle { Glow=0, Rays=0, Ghosts=0, Halo=0, Streak=0, SpikeIntensity=0 };
                controls.ResolveDisc = true;
                source.AngularRadius = .047f;
                source.Brightness = .36f;
                Aim(.5f,.5f,0);
                shield.SetActive(false);
                float Pixel(int x, int y) => read.GetPixel(w/2+x,h/2+y).r;
                double unobscured = Frame("disc-full");
                float centreLight=Pixel(0,0), offAxis=Pixel(-11,0);
                Check(centreLight>offAxis && offAxis>Pixel(-21,0),"Missing stellar limb darkening");
                // Use independent pinhole rays, not the renderer's homography.
                // A circular billboard can conserve total energy while losing a
                // large part of the limb in a wide-angle corner.
                void ProjectedDisc(float u, float v, Quaternion orientation, float squash, bool transit, string label)
                {
                    camera.fieldOfView = 82;
                    camera.worldToCameraMatrix = Matrix4x4.Scale(new Vector3(1,1,-1)) *
                        Matrix4x4.Rotate(Quaternion.Inverse(orientation));
                    float f = Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * .5f);
                    Vector3 RayAt(float x, float y) => orientation *
                        new Vector3((2*x-1)*f*w/h, (2*y-1)*f, 1).normalized;
                    Vector3 axis = RayAt(u,v);
                    Vector3 right = Vector3.Cross(orientation * Vector3.up,axis).normalized;
                    Vector3 up = Vector3.Cross(axis,right);
                    Vector3 vertical = .6f * right + .8f * up;
                    source.Direction = axis;
                    source.AngularRadius = .065f;
                    source.ApparentUp = vertical;
                    source.VerticalScale = squash;
                    source.Visibility = transit ? .5f : 1;
                    source.ResetLimbs();
                    if (transit) source.AddLimb(new Vector2(.8f,-.6f),1000000,1000000);
                    Frame("disc-projection-" + label);
                    Color[] frame = read.GetPixels();
                    int inside=0, outside=0, missed=0, leaked=0;
                    float tangent = Mathf.Tan(source.AngularRadius);
                    for (int y=(int)(v*h)-65; y<=(int)(v*h)+65; y++)
                    for (int x=(int)(u*w)-65; x<=(int)(u*w)+65; x++)
                    {
                        Vector3 ray = RayAt((x+.5f)/w,(y+.5f)/h);
                        Vector3 p = (ray / Vector3.Dot(ray,axis) - axis) / tangent;
                        p += vertical * (Vector3.Dot(p,vertical) * (1/squash-1));
                        float edge = transit ? Vector3.Dot(p,.8f*right-.6f*up) : -1;
                        float red = frame[y*w+x].r;
                        if (p.sqrMagnitude < .84f*.84f && edge < -.08f)
                        {
                            inside++;
                            if (red < .3f) missed++;
                        }
                        if (p.sqrMagnitude > 1.13f*1.13f || edge > .08f)
                        {
                            outside++;
                            if (red > .01f) leaked++;
                        }
                    }
                    Check(inside > 120 && outside > 1000 && missed == 0 && leaked == 0,
                        $"Off-axis photosphere {label}: missing {missed}/{inside}, leaked {leaked}/{outside}");
                    Debug.Log($"[LensTest] {label} verified {inside} inner and {outside} outer rays");
                }
                source.UseDepth = false;
                ProjectedDisc(.22f,.22f,Quaternion.identity,1,false,"lower-left");
                ProjectedDisc(.78f,.22f,Quaternion.identity,1,false,"lower-right");
                ProjectedDisc(.22f,.78f,Quaternion.identity,1,false,"upper-left");
                ProjectedDisc(.78f,.78f,Quaternion.identity,1,false,"upper-right");
                var overridePose = Quaternion.Euler(13,27,41);
                ProjectedDisc(.78f,.78f,overridePose,.56f,false,"flattened");
                ProjectedDisc(.78f,.78f,overridePose,.56f,true,"masked");
                camera.ResetWorldToCameraMatrix();
                camera.fieldOfView = 43;
                source.UseDepth = true;
                source.ResetLimbs();
                source.Visibility = source.VerticalScale = 1;
                source.ApparentUp = Vector3.zero;
                source.AngularRadius = .047f;
                Aim(.5f,.5f,0);
                // Compare the conic against independent ray/spheroid hits,
                // including tilted axes, grazing views and a second moon.
                float oldRadius = source.AngularRadius;
                source.AngularRadius=.085f;
                var spheroid=Matrix4x4.Scale(new Vector3(.75f,1,.75f));
                float span=Mathf.Tan(source.AngularRadius);
                long samples=0;
                double peakError=0;
                for(int tilt=0;tilt<4;tilt++)
                for(int step=-5;step<=5;step++)
                {
                    var basis=Matrix4x4.Rotate(Quaternion.AngleAxis(tilt*30,Vector3.forward));
                    Matrix4x4 transform=basis*spheroid*basis.transpose;
                    Vector3 body=new Vector3(step*.32f,.12f,16);
                    source.ResetLimbs();
                    bool hidden=source.AddSpheroid(body,.72f,transform,Vector3.forward,Vector3.up,source.AngularRadius);
                    bool moon=tilt==3;
                    if(moon) source.AddLimb(Vector2.left,.52,.36);
                    float visible=hidden ? 0 : source.TransitVisibility();
                    int total=0,blocked=0;
                    const int n=180;
                    Vector3 toward=transform.MultiplyVector(body);
                    for (int j=0;j<n;j++)
                    for (int k=0;k<n;k++)
                    {
                        float x=(2*k+1)/(float)n-1,y=(2*j+1)/(float)n-1;
                        if (x*x+y*y>1) continue;
                        total++;
                        Vector3 ray=transform.MultiplyVector(new Vector3(x*span,y*span,1));
                        if ((Vector3.Dot(toward,ray)>0 && Vector3.Cross(toward,ray).sqrMagnitude<=.72f*.72f*ray.sqrMagnitude) ||
                            (moon && (x+.52f)*(x+.52f)+y*y<=.36f*.36f)) blocked++;
                    }
                    samples+=total;
                    peakError=Math.Max(peakError,Math.Abs(visible-(1-blocked/(double)total)));
                    if (tilt==0 || (tilt==3 && step==0))
                    {
                        source.Visibility=visible;
                        Frame(tilt==0?"oblate-"+(step+5).ToString("00"):"oblate-with-moon");
                        if(tilt==0 && step==0)
                            Check(Pixel(28,0)<.001f && Pixel(0,-28)>.04f,"Circular mask on oblate body");
                    }
                }
                Debug.Log("[LensTest] spheroid rays="+samples+" peak area error="+peakError);
                Check(peakError<.003,"Incorrect projected oblate area");
                source.ResetLimbs();
                Check(!source.AddSpheroid(Vector3.back*16,1,spheroid,Vector3.forward,Vector3.up,.05f) &&
                    !source.HasCurves,"Behind-camera occultation");
                Check(source.AddSpheroid(Vector3.forward*2,1,spheroid,Vector3.forward,Vector3.up,.05f),
                    "Missed total oblate eclipse");
                source.ResetLimbs();
                source.AddSpheroid(Vector3.down,1,spheroid,Vector3.forward,Vector3.up,.05f);
                Check(Mathf.Abs(source.TransitVisibility()-.5f)<.004f,"Surface horizon");
                source.ResetLimbs();
                float lastHorizon=0;
                for (int altitude=0;altitude<=24;altitude++)
                {
                    source.ResetLimbs();
                    source.AddSpheroid(0,-70000000.0-altitude,0,70000000,spheroid,Vector3.forward,Vector3.up,.0009);
                    float current=source.TransitVisibility();
                    Check(current>=lastHorizon && (altitude!=4 || Math.Abs(current-.676946)<.0001) &&
                        (altitude!=5 || Math.Abs(current-.697150)<.0001),"Gas giant horizon at "+altitude+" m: "+current);
                    lastHorizon=current;
                }
                source.ResetLimbs();
                for (int i=0;i<12;i++) source.AddSpheroid(Vector3.forward*16,.72f,spheroid,Vector3.forward,Vector3.up,.085f);
                float crowded=source.TransitVisibility();
                source.ResetLimbs();
                source.AddSpheroid(Vector3.forward*16,.72f,spheroid,Vector3.forward,Vector3.up,.085f);
                Check(Mathf.Abs(source.TransitVisibility()-crowded)<.00001f,"Duplicate spheroid union");
                source.ResetLimbs();
                source.AngularRadius=oldRadius;
                source.Visibility=1;
                Check(Math.Abs(Frame("oblate-reset")/unobscured-1)<.0001,"Stale conic");
                // Simulate Camera 01 -> Camera 00. The second camera clears
                // depth, so its own depth lookup cannot see the far ridge.
                var atlas = new LensDepthAtlas();
                var distant=Keep(new GameObject("Far lens camera")).AddComponent<Camera>();
                distant.CopyFrom(camera);
                distant.enabled=false;
                distant.targetTexture=camera.targetTexture;
                distant.RemoveAllCommandBuffers();
                distant.nearClipPlane=20;
                var farCommands=new CommandBuffer { name="Capture far lens tiles" };
                distant.AddCommandBuffer(CameraEvent.AfterForwardAlpha,farCommands);
                float originalClip=camera.farClipPlane;
                camera.farClipPlane=20;
                var nearWall=Keep(Object.Instantiate(shield));
                nearWall.SetActive(false);
                try
                {
                    shield.transform.localScale=new Vector3(12,12,.1f);
                    shield.SetActive(true);
                    int index=40;
                    void CaptureFar(float y, bool lampFirst=false)
                    {
                        shield.transform.position=new Vector3(0,y,40);
                        atlas.Begin(distant,camera,++index);
                        farCommands.Clear();
                        PlanetPasses.SetCamera(farCommands,distant,settings);
                        Aim(.5f,.5f,0);
                        atlas.Capture(farCommands,lens,source,1,Vector2.zero);
                        Aim(.5f,.5f,lampFirst?30:55);
                        atlas.Capture(farCommands,lens,source,lampFirst?-3:-1,Vector2.zero);
                        Aim(.5f,.5f,lampFirst?55:30);
                        atlas.Capture(farCommands,lens,source,lampFirst?-1:-3,Vector2.zero);
                        atlas.End(farCommands);
                        distant.Render();
                        Check(atlas.Matches(distant,camera,index) && !atlas.Matches(distant,camera,index-1),"Stale camera pair");
                        Aim(.5f,.5f,0);
                        atlas.Bind(source,1);
                    }
                    CaptureFar(0);
                    camera.clearFlags=CameraClearFlags.Depth;
                    Check(Frame("split-ridge")<.01,"Star shone through far ridge");
                    atlas.Bind(source,999);
                    Check(source.FarMask==null,"Unknown light reused a mask");
                    Check(Math.Abs(Frame("split-no-mask")/unobscured-1)<.002,"Invalid split control");
                    CaptureFar(0,true);
                    Aim(.5f,.5f,55);
                    atlas.Bind(source,-1);
                    Check(Frame("split-behind")<.01,"Plume shone through ridge");
                    Aim(.5f,.5f,30);
                    atlas.Bind(source,-3);
                    Check(Frame("split-before")>unobscured*.8,"Far depth behind lamp suppressed it");
                    CaptureFar(6);
                    double part=Frame("split-top");
                    Check(part>unobscured*.45 && part<unobscured*.55 &&
                        Pixel(0,11)<.001f && Pixel(0,-11)>.04f,"Far tile orientation or coverage");
                    nearWall.transform.localScale=new Vector3(2,2,.01f);
                    nearWall.transform.position=new Vector3(0,-1,5);
                    nearWall.SetActive(true);
                    CaptureFar(6);
                    Check(Frame("split-both")<.01,"Complementary masks leaked");
                    nearWall.SetActive(false);
                    CaptureFar(15);
                    Check(Math.Abs(Frame("split-reset")/unobscured-1)<.002,"Stale split mask");
                    // The same diagonal edge on either side of the camera split
                    // must clip the same off-axis, flattened stellar image.
                    distant.fieldOfView = camera.fieldOfView = 82;
                    Aim(.78f,.72f,0);
                    source.ApparentUp = Vector3.up;
                    source.VerticalScale = .58f;
                    shield.transform.rotation = Quaternion.AngleAxis(-31,Vector3.forward);
                    shield.transform.position = source.Direction * (40/source.Direction.z) + shield.transform.up * 6;
                    atlas.Begin(distant,camera,++index);
                    farCommands.Clear();
                    PlanetPasses.SetCamera(farCommands,distant,settings);
                    Check(SunFlarePass.Project(distant,source.Direction,out Vector2 projected),"Off-axis projection");
                    atlas.Capture(farCommands,lens,source,1,projected);
                    atlas.End(farCommands);
                    distant.Render();
                    atlas.Bind(source,1);
                    Check(source.FarMask != null, "Missing oblique far mask");
                    Frame("split-oblique-far");
                    var obliqueFar = read.GetPixels();
                    source.FarMask = null;
                    camera.clearFlags = CameraClearFlags.SolidColor;
                    shield.transform.position *= .125f;
                    shield.transform.localScale *= .125f;
                    Frame("split-oblique-near");
                    var obliqueNear = read.GetPixels();
                    int covered = 0, mismatch = 0;
                    for (int i=0;i<obliqueNear.Length;i++)
                    {
                        bool nearVisible = obliqueNear[i].r > .08f, farVisible = obliqueFar[i].r > .08f;
                        if (nearVisible) covered++;
                        if (nearVisible != farVisible) mismatch++;
                    }
                    Check(covered > 70 && mismatch < covered*.12f,
                        $"Split camera projection mismatched {mismatch} of {covered} visible pixels");
                    shield.transform.rotation = Quaternion.identity;
                    source.VerticalScale = 1;
                    source.ApparentUp = Vector3.zero;
                    distant.fieldOfView = camera.fieldOfView = 43;
                    atlas.Begin(distant,camera,++index);
                    Check(!atlas.Matches(distant,distant,index),"Different partner camera reused mask");
                    camera.worldToCameraMatrix=Matrix4x4.Rotate(Quaternion.AngleAxis(1,Vector3.up))*camera.worldToCameraMatrix;
                    Check(!atlas.Matches(distant,camera,index),"Overridden view matrix reused mask");
                    camera.ResetWorldToCameraMatrix();
                    camera.farClipPlane=18;
                    Check(!atlas.Matches(distant,camera,index),"Gap between clipping ranges accepted");
                    camera.farClipPlane=20;
                    camera.fieldOfView+=4;
                    Check(!atlas.Matches(distant,camera,index),"Mismatched field of view");
                    camera.fieldOfView-=4;
                    for(int j=0;j<128;j++)
                    {
                        var rotation=Quaternion.Euler(j*.7f, j*17.7f, j*4.35f);
                        distant.transform.rotation=camera.transform.rotation=rotation;
                        atlas.Begin(distant,camera,++index);
                        Check(atlas.Matches(distant,camera,index),"Identical camera rejected");
                        camera.transform.rotation*=Quaternion.Euler(0,.03f,0);
                        Check(!atlas.Matches(distant,camera,index),"Different camera rays paired");
                    }
                    distant.transform.rotation=camera.transform.rotation=Quaternion.identity;
                }
                finally
                {
                    source.FarMask=null;
                    camera.farClipPlane=originalClip;
                    camera.clearFlags=CameraClearFlags.SolidColor;
                    distant.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha,farCommands);
                    farCommands.Release();
                    atlas.Release();
                    nearWall.SetActive(false);
                    shield.transform.localScale=new Vector3(5,4,.01f);
                    Aim(.5f,.5f,0);
                }

                shield.SetActive(true);
                shield.transform.position=new Vector3(2.5f,0,8);
                double terrain=Frame("disc-horizon");
                Check(terrain/unobscured>.47 && terrain/unobscured<.53 &&
                    Pixel(11,0)<.001f && Mathf.Abs(Pixel(-11,0)-offAxis)<.002f, "Terrain did not clip the disc");
                shield.SetActive(false);
                source.AddLimb(Vector2.down,1000000,1000000);
                source.Visibility=.5f;
                double horizon=Frame("disc-sunset");
                Check(horizon/unobscured>.47 && horizon/unobscured<.53 &&
                    Pixel(0,-11)<.001f && Pixel(0,11)>.1f, "Planet horizon orientation or precision");
                source.ResetLimbs();
                source.AddLimb(Vector2.right,0,.64);
                source.Visibility=1-.64f*.64f;
                double annular=Frame("disc-annular");
                Check(Pixel(0,0)<.001f && Pixel(20,0)>.1f && annular<unobscured*.65,"Annular eclipse geometry");
                source.ResetLimbs();
                source.AddLimb(Vector2.left,.52,.32);
                source.AddLimb(Vector2.right,.52,.32);
                source.Visibility=1-2*.32f*.32f;
                Frame("disc-double");
                Check(Pixel(-13,0)<.001f && Pixel(13,0)<.001f &&
                    Mathf.Abs(Pixel(0,0)-centreLight)<.002f,"Dual occultation");
                source.ResetLimbs();
                for (int j=0;j<9;j++) source.AddLimb(Vector2.right,0,.5);
                source.Visibility=.75f;
                Check(Math.Abs(Frame("disc-overflow")/unobscured-.75)<.002, "Mask overflow must preserve integrated flux");
                source.ResetLimbs();
                // Partial transit through an off-axis sun. A blocker entering
                // from the right moves to the left and exposes the right limb.
                source.AngularRadius=.055f;
                Aim(.67f,.63f,0);
                double initialEnergy=0, previousEnergy=double.PositiveInfinity;
                for (int j=0;j<=10;j++)
                {
                    double x=(5-j)*.4;
                    source.ResetLimbs();
                    source.AddLimb(x>=0 ? Vector2.right : Vector2.left, Math.Abs(x), .86);
                    source.Visibility=SunFlarePass.DiscVisibility(Math.Abs(x),1,.86);
                    double current=Frame("transit-"+j.ToString("00"));
                    if (j==0) initialEnergy=current;
                    if (j<=5) Check(current<previousEnergy, "Ingress brightened unexpectedly");
                    else Check(current>previousEnergy, "Egress dimmed unexpectedly");
                    previousEnergy=current;
                }
                Check(Math.Abs(previousEnergy/initialEnergy-1)<.001, "Transit left a stale limb");
                source.ResetLimbs();
                double last=0;
                for(int k=-24;k<=24;k++)
                {
                    double elevation=k*.001;
                    float light=SunFlarePass.LocalSunlight(600,600,elevation,.019);
                    Check(light>=last && (k!=0 || Math.Abs(light-.5)<.004), "Solar horizon continuity");
                    last=light;
                }
                source.Style=original;
                controls.ResolveDisc=false;
                source.AngularRadius=.013f;
                source.Visibility=1;
                shield.transform.position=centre;
                shield.SetActive(true);
                source.Style.Color = new Color(.22f,.6f,1);
                source.Style.Size = .34f;
                source.Brightness = .43f;
                Aim(.71f,.67f,4);
                double near = Frame("lamp-near") - blackLevel;
                Aim(.71f,.67f,12);
                Check(near > 5 && Math.Abs(Frame("lamp-hidden")-blackLevel)<.01, "Finite depth mismatch");
                shield.SetActive(false);
                source.Style = SunFlareStyle.CreatePlume();
                source.Brightness = .72f;
                // Test the actual nozzle profile with all lens options on,
                // then without the optional sensor streak or disc detail.
                void CheckPlume(string name)
                {
                    Aim(.5f,.5f,120);
                    Check(Frame(name)>5 && Pixel(0,0)>.1f, "Missing nozzle flare");
                    Check(Pixel(-13,0)>.04f && Pixel(12,0)>.04f &&
                        Pixel(0,6)<.001f && Pixel(0,-7)<.001f, "Plume is not a flat horizontal streak");
                    Check(Mathf.Abs(Pixel(-13,0)-Pixel(12,0))<.003f, "Asymmetric plume wings");
                }
                controls.ResolveDisc=true;
                CheckPlume("plume-horizontal");
                camera.transform.rotation=Quaternion.AngleAxis(63,Vector3.forward);
                controls.ResolveDisc=controls.Streak=false;
                CheckPlume("plume-rolled");
                camera.transform.rotation=Quaternion.identity;
                controls.Streak=true;
                shield.SetActive(true);
                Aim(.71f,.67f,12);
                Check(Math.Abs(Frame("plume-hidden")-blackLevel)<.01, "Nozzle leaked through terrain");
                shield.SetActive(false);
                Aim(.38f,.56f,120);
                var view = new PlanetView { Name="Earth", RadiusKm=6371, CameraPosKm=source.Direction * 6371.125f };
                var cloud = new FlatCloudLayer { CoverageMap=Texture2D.whiteTexture, AltitudeKm=.55f,
                    ShellRadiusM=6371550, Opacity=1, Coverage=1, Erosion=0, ShadowStrength=1 };
                view.SunOccluders.Add(cloud);
                Check(!SunFlarePass.CloudsInRange(view,source.Direction,120) &&
                    SunFlarePass.CloudsInRange(view,source.Direction,800), "Shell prefilter");
                double unmasked = Frame("plume-clear");
                source.Clouds.Add(view);
                double inFront = Frame("plume-before-deck");
                Aim(.38f,.56f,800);
                double behind = Frame("plume-behind-deck");
                Check(unmasked > 5 && Math.Abs(inFront-unmasked)<.01 && behind < .7*inFront, "Flat cloud distance");
                view.SunOccluders.Clear();
                var map = Keep(new RenderTexture(64,32,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear));
                map.Create();
                RenderTexture.active = map;
                GL.Clear(false,true,Color.white);
                view.Volumes.Add(new VolumeCloudLayer { Flat=cloud, BottomKm=.4f, ThicknessKm=1.2f,
                    Coverage=map, BakedPhase=0, Density=24, MinTop=1, Erosion=0 });
                Aim(.38f,.56f,120);
                double a = Frame("plume-before-cumulus");
                Aim(.38f,.56f,520);
                double b = Frame("plume-in-cumulus");
                Aim(.38f,.56f,1900);
                double farEnergy = Frame("plume-behind-cumulus");
                Check(Math.Abs(a-unmasked)<.01 && b<a && farEnergy<b && farEnergy<.25*a, "Volume distance response");
                Debug.Log("[LensTest] Passed, " + SystemInfo.graphicsDeviceType);
                ok = true;
            }
            catch(Exception e) { Debug.LogException(e); }
            finally
            {
                RenderTexture.active = old;
                cb.Release();
                CloudNoise.Release();
                foreach (var obj in objects) Object.DestroyImmediate(obj);
            }
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }
    }
}
