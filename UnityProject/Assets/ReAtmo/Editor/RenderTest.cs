using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;
using ReAtmo.RenderCore;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.EditorTools
{
    /// <summary>
    /// Renders test images with the same shaders and the same RenderCore classes the game plugin uses, so the
    /// atmosphere and cloud maths can be checked without starting the game.
    /// Batch mode entry point: -executeMethod ReAtmo.EditorTools.RenderTest.Run   (needs a graphics device)
    /// Output: ../build/render-test/*.png
    /// </summary>
    public static class RenderTest
    {
        private const int Width = 1120, Height = 630;
        private const int SequenceWidth = 480, SequenceHeight = 270;

        private static string outDir;
        private static AssetBundle testBundle;
        private static Shader[] bundledShaders;
        private static Material lutMaterial, atmoMaterial, cloudMaterial, flareMaterial, noiseMaterial, volumeMaterial, tornadoMaterial, plasmaMaterial;
        private static bool volumetric;
        private static VolumeCloudLayer volumeLayer;
        private static VolumeCloudLayer iceLayer;
        private static readonly CloudHistory history = new CloudHistory();
        private static bool usePreset;
        private static bool drawFlare = true;
        private static AtmosphereMedium medium;
        private static Material trailMaterial;
        private static SunFlareView testLens;
        private static Action<CommandBuffer> testBeforeAir;
        private static AtmosphereLuts luts;
        private static readonly List<UnityEngine.Object> garbage = new List<UnityEngine.Object>();

        [MenuItem("ReAtmo/Render Test Images")]
        public static void Run()
        {
            bool ok = false;
            try
            {
                string output = Environment.GetEnvironmentVariable("REATMO_TEST_OUTPUT");
                outDir = Path.GetFullPath(string.IsNullOrEmpty(output) ?
                    Path.Combine(Application.dataPath, "../../build/render-test") : output);
                Directory.CreateDirectory(outDir);
                Debug.Log("[ReAtmoTest] device=" + SystemInfo.graphicsDeviceType + " colorSpace=" + QualitySettings.activeColorSpace
                    + " reversedZ=" + SystemInfo.usesReversedZBuffer);

                string bundlePath=Environment.GetEnvironmentVariable("REATMO_TEST_BUNDLE");
                if(!string.IsNullOrEmpty(bundlePath))
                {
                    testBundle=AssetBundle.LoadFromFile(Path.GetFullPath(bundlePath));
                    if(testBundle==null) throw new Exception("Cannot open test bundle " + bundlePath);
                    bundledShaders=testBundle.LoadAllAssets<Shader>();
                    Debug.Log("[ReAtmoTest] Loaded " + bundledShaders.Length + " raster shaders from " + bundlePath);
                }
                lutMaterial = Mat(AtmosphereLuts.ShaderName);
                atmoMaterial = Mat(PlanetPasses.AtmosphereShader);
                tornadoMaterial = Mat(PlanetPasses.TornadoShader);
                plasmaMaterial = Mat(PlanetPasses.PlasmaShader);
                cloudMaterial = Mat(PlanetPasses.FlatCloudShader);
                flareMaterial = Mat(SunFlarePass.FlareShader);
                trailMaterial = Mat(FlightTrailPass.ShaderName);
                noiseMaterial = Mat(CloudNoise.ShaderName);
                volumeMaterial = Mat(VolumeCloudPass.ShaderName);
                var noiseWatch = System.Diagnostics.Stopwatch.StartNew();
                CloudNoise.Build(noiseMaterial);
                Debug.Log("[ReAtmoTest] cloud noise built, valid=" + CloudNoise.IsValid + " (" + noiseWatch.ElapsedMilliseconds + " ms)");

                medium = KerbinMedium();
                luts = new AtmosphereLuts();
                luts.Build(lutMaterial, medium);
                SaveRT(luts.Transmittance, "lut-transmittance.png", 1f);
                SaveRT(luts.MultiScatter, "lut-multiscatter.png", 20f);

                string only = Environment.GetEnvironmentVariable("REATMO_TEST_ONLY");
                const string oceanPath="Assets/ReAtmo/Shaders/Ocean/OceanSpectrum.compute";
                var ocean = testBundle==null ? AssetDatabase.LoadAssetAtPath<ComputeShader>(oceanPath)
                    : testBundle.LoadAsset<ComputeShader>(oceanPath);
                PlanetPasses.SetOceanSpectrum(ocean);
                bool review = only == "review";
                if (review || string.IsNullOrEmpty(only) || only.Contains("sea-waves") || only == "dynamic" || only == "dynamic-waves")
                    TestOceanSpectrum(ocean);
                if (review)
                {
                    TestAirflowPrecisions();
                    DynamicViews("dynamic");
                    OpticalViews();
                    CryogenicViews();
                    ReferenceViews();
                    PresetViews("sol-scatter");
                    PresetViews("profiles");
                }
                else if (only == "optics" || only == "detail")
                {
                    OpticalViews();
                    if (only == "detail") CryogenicViews();
                }
                else if (only == "cloud-pressure") CloudPressureViews();
                else if (only == "wind-continuity") WindContinuity();
                else if (only == "cloud-clearance") CloudClearanceViews();
                else if (only == "basin") BasinViews();
                else if (only == "vapour") VapourViews();
                else if (only == "inland-ice") InlandIceViews();
                else if (only == "jet-heat") JetHeatViews();
                else if (only == "fogbow")
                {
                    TestFlatCloudBounds();
                    FogBowViews();
                }
                else if (only == "moonbow") MoonBowViews();
                else if (only == "ice-pillars") IcePillarViews();
                else if (only == "cloud-corona" || only == "cloud-corona-reference")
                    IceHaloTest.Run(outDir, only == "cloud-corona-reference", IceHaloTest.Mode.Corona);
                else if (only == "cloud-glory" || only == "cloud-glory-reference")
                    IceHaloTest.Run(outDir, only == "cloud-glory-reference", IceHaloTest.Mode.Glory);
                else if (only == "cloud-glory-motion")
                    IceHaloTest.Run(outDir, false, IceHaloTest.Mode.GloryMotion);
                else if (only == "cloud-light-history" || only == "cloud-light-history-reference")
                    IceHaloTest.Run(outDir, only == "cloud-light-history-reference", IceHaloTest.Mode.LightingHistory);
                else if (only == "ice-halo" || only == "ice-halo-reference")
                    IceHaloTest.Run(outDir, only == "ice-halo-reference");
                else if (only == "dynamic-ice-pillars") IcePillarViews(true);
                else if (only == "scaled-occlusion")
                {
                    TestScaledOcclusion();
                    OrbitViews("orbit-mask");
                }
                else if (only == "scene-copy") TestSceneCopyReuse();
                else if (only == "storm-readback") StormReadbackTest.Run(volumeMaterial, atmoMaterial, medium, outDir);
                else if (only == "cloud-budget")
                {
                    TestManualCloudWork();
                    TestCloudBudgetFeedback();
                    GroundViews("runtime-cloud-pressure-preview");
                }
                else if (only == "scaled-scissor") TestScaledScissor();
                else if (only == "cloud-depth") TestCloudDepth();
                else if (only == "cloud-horizon") TestCloudHorizon();
                else if (only == "cloud-bands") TestCloudBands();
                else if (only == "cloud-uniforms") CloudUniformTest.Run(outDir, cloudMaterial, volumeMaterial);
                else if (only == "earth-weather")
                {
                    TestWeatherYear();
                    DynamicViews("dynamic-cloud");
                }
                else if (only == "precip-phase") TestPrecipitationPhase();
                else if (only == "orbit-snow") TestOrbitSnow();
                else if (only == "dynamic-trails") OpticalViews(trailsOnly: true);
                else if (only == "orbital-clouds") OrbitalCloudViews();
                else if (only == "orbital-lightning") OrbitalCloudViews(null,"-storm");
                else if (only == "atlas" || only == "orbit-light") AtlasViews();
                else if (only == "weather-motion") WeatherMotion();
                else if (only == "cloud-decks") CloudDeckViews();
                else if (only == "cloud-density") CloudDensityViews();
                else if (only == "cryogenic") CryogenicViews();
                else if (only == "references") ReferenceViews();
                else if (only == "ocean-spectrum") TestOceanSpectrum(ocean, true);
                else if (only == "blast") TestBlast();
                else if (only == "water-samples") TestWaterSamples();
                else if (only == "water-crossing") TestWaterCrossing();
                else if (only == "water-probes")
                {
                    ReferenceViews(true);
                    TestOceanSpectrum(ocean);
                }
                else if (only == "acceptance")
                {
                    DynamicViews("dynamic-plasma");
                    CryogenicViews();
                    ReferenceViews();
                }
                else if (only == "profiles" || only == "sol-scatter-surface" || only == "sol-scatter-puffs") PresetViews(only);
                else if (only == "airflow") TestAirflowPrecisions();
                else if (!string.IsNullOrEmpty(only) && only.StartsWith("dynamic"))
                    DynamicViews(only);
                else
                {
                    OrbitViews(only);
                    GroundViews(only);
                    Ground("tornado-reference", only, NewCamera(0.7f, 70000f), NewLight(), 1600, -6, 39, 23, 54, true, false);
                    TestCoverageInputs();
                    PresetViews(only);
                }
                ok = true;
            }
            catch (Exception e)
            {
                Debug.LogError("[ReAtmoTest] failed: " + e);
            }
            finally
            {
                if (luts != null) luts.Release();
                PlanetPasses.ReleaseWater();
                CloudNoise.Release();
                CloudNoise.ReleaseIce();
                EarthWeather.Release();
                if (iceLayer != null) iceLayer.Release();
                iceLayer = null;
                if (volumeLayer != null) volumeLayer.Release();
                volumeLayer = null;
                usePreset = false;
                drawFlare = true;
                foreach (UnityEngine.Object o in garbage) if (o != null) UnityEngine.Object.DestroyImmediate(o);
                garbage.Clear();
                bundledShaders=null;
                if(testBundle!=null) testBundle.Unload(true);
                testBundle=null;
            }
            Debug.Log("[ReAtmoTest] finished, success=" + ok);
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }

        // Editor-only snapshots. Copy both layers before the next dispatch overwrites the surface.
        private static Color[][] ReadOcean(RenderTexture surface, int mip)
        {
            if (surface.volumeDepth != 2) throw new Exception("Expected two ocean cascades");
            var layers = new Color[2][];
            int width = surface.width >> mip, height = surface.height >> mip;
            if (SystemInfo.supportsAsyncGPUReadback)
            {
                var request = AsyncGPUReadback.Request(surface, mip, TextureFormat.RGBAFloat);
                request.WaitForCompletion();
                if (request.hasError || request.layerCount != layers.Length)
                    throw new Exception("Ocean spectrum readback failed at mip " + mip);
                for (int band = 0; band < layers.Length; band++)
                    layers[band] = request.GetData<Color>(band).ToArray();
            }
            else
            {
                var previous = RenderTexture.active;
                var pixels = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true);
                try
                {
                    for (int band = 0; band < layers.Length; band++)
                    {
                        Graphics.SetRenderTarget(surface, mip, CubemapFace.Unknown, band);
                        pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                        layers[band] = pixels.GetPixels();
                    }
                }
                finally
                {
                    RenderTexture.active = previous;
                    UnityEngine.Object.DestroyImmediate(pixels);
                }
            }
            foreach (var layer in layers)
                if (layer.Length != width * height) throw new Exception("Incomplete ocean mip " + mip);
            return layers;
        }

        private static void TestOceanSpectrum(ComputeShader program, bool required = false)
        {
            if (!SystemInfo.supportsComputeShaders)
            {
                if (required) throw new Exception("Ocean spectrum requires compute shaders");
                Debug.Log("[ReAtmoTest] ocean spectrum skipped: compute shaders unavailable");
                return;
            }
            Debug.Log("[ReAtmoTest] ocean spectrum GPU compute, readback=" +
                (SystemInfo.supportsAsyncGPUReadback ? "async" : "synchronous ReadPixels"));
            if (program == null) throw new Exception("Missing ocean spectrum shader");
            var spectrum = new OceanSpectrum();
            var cb = new CommandBuffer { name = "Check the two ocean cascades" };
            try
            {
                spectrum.Configure(program);
                var wind = new Vector4(12, 3, 14, 1);
                RenderTexture surface = spectrum.Update(cb, wind, 250, 9.81f);
                if (surface == null) throw new Exception("Ocean spectral surface unavailable");
                Graphics.ExecuteCommandBuffer(cb);
                var first = ReadOcean(surface, 0);
                cb.Clear();
                spectrum.Update(cb, wind, 250.15, 9.81f);
                Graphics.ExecuteCommandBuffer(cb);
                var second = ReadOcean(surface, 0);
                var coarse = ReadOcean(surface, 2);
                for (int band = 0; band < second.Length; band++)
                {
                    var older = first[band];
                    var newer = second[band];
                    double height = 0, energy = 0, motion = 0;
                    float maxFoam = 0;
                    int capped = 0;
                    for (int i = 0; i < newer.Length; i++)
                    {
                        Color x = newer[i];
                        if (!ValidWave(x,band)) throw new Exception($"Invalid ocean sample in cascade {band}: {x}");
                        if (Mathf.Abs(x.b) >= (band == 0 ? 0.1795f : 0.0548f)) capped++;
                        height += x.b;
                        energy += x.b * x.b;
                        float difference = x.b - older[i].b;
                        motion += difference * difference;
                        maxFoam = Mathf.Max(maxFoam, x.a);
                    }
                    double rms = Math.Sqrt(energy / newer.Length);
                    if (rms < 0.002 || capped > 0.12 * newer.Length ||
                        Math.Abs(height / newer.Length) > 0.002 ||
                        Math.Sqrt(motion / newer.Length) < 0.001)
                        throw new Exception("Degenerate ocean cascade " + band + ": " + rms);
                    Debug.Log($"[ReAtmoTest] ocean cascade {band} height RMS={rms:F4} m foam={maxFoam:F3} capped={capped}");
                    foreach (Color x in coarse[band])
                        if (!ValidWave(x,band)) throw new Exception($"Invalid ocean mip in cascade {band}: {x}");
                }
            }
            finally { cb.Release(); spectrum.Release(); }
        }

        private static bool ValidWave(Color value,int band) => Mathf.Abs(value.r) <= 0.701f &&
            Mathf.Abs(value.g) <= 0.701f && Mathf.Abs(value.b) <= (band == 0 ? 0.181f : 0.056f) &&
            value.a >= 0 && value.a <= 1.001f;

        private static Material Mat(string shader)
        {
            // Test meshes use Unity's own Standard material. Keep every game
            // shader on the strict bundle-only path during packaged tests.
            bool fixture = shader=="Standard" || shader=="Hidden/ReAtmo/Test/WindContinuity" || shader=="Hidden/ReAtmo/Test/Atlas";
            Shader s = bundledShaders==null || fixture ? Shader.Find(shader)
                : Array.Find(bundledShaders, item=>item!=null && item.name==shader);
            if (s == null || !s.isSupported) throw new Exception("Unity shader unavailable: " + shader);
            var m = new Material(s) { hideFlags = HideFlags.HideAndDontSave };
            garbage.Add(m);
            return m;
        }

        /// <summary>The values of GameData/ReAtmo/Configs/Bodies/Kerbin.cfg, resolved for a 600 km / 70 km body.</summary>
        private static AtmosphereMedium KerbinMedium()
        {
            const float h = 70f;
            float hr = 0.08f * h, hm = 0.012f * h, ow = 0.23f * h;
            var mieScat = new Vector3(0.0048f, 0.0048f, 0.0048f) / hm;
            return new AtmosphereMedium
            {
                GroundRadius = 600f,
                Height = h,
                LimbHaze = 0.021f,
                RayleighScattering = new Vector3(0.0464f, 0.1085f, 0.2648f) / hr,
                RayleighScaleHeight = hr,
                MieScattering = mieScat,
                MieExtinction = mieScat * 2.1f,
                MieScaleHeight = hm,
                MieAnisotropy = 0.8f,
                Absorption = new Vector3(0.00975f, 0.0175f, 0.0026f) / ow,
                AbsorptionCenter = 0.25f * h,
                AbsorptionHalfWidth = ow,
                GroundAlbedo = new Vector3(0.3f, 0.3f, 0.3f)
            };
        }

        private static FlatCloudLayer DefaultLayer()
        {
            return new FlatCloudLayer { Name = "Clouds", AltitudeKm = 4.9f, ThicknessKm = 1.4f };
        }

        private static VolumeCloudLayer DefaultVolume()
        {
            if (volumeLayer == null)
            {
                volumeLayer = new VolumeCloudLayer { Name = "Cumulus", BottomKm = 1.5f, ThicknessKm = 3.5f };
                volumeLayer.Flat = new FlatCloudLayer { Name = "Cumulus", AltitudeKm = 3.25f, ThicknessKm = 3.5f, Coverage = 0.4f };
            }
            return volumeLayer;
        }

        private static void AddClouds(PlanetView pv)
        {
            if (volumetric)
            {
                pv.Volumes.Add(DefaultVolume());
                pv.SunOccluders.Add(DefaultVolume().Flat);
            }
            else
            {
                pv.Clouds.Add(usePreset ? volumeLayer.Flat : DefaultLayer());
                pv.SunOccluders.Add(pv.Clouds[0]);
            }
            if (iceLayer != null)
            {
                if (volumetric) pv.Volumes.Add(iceLayer);
                else pv.Clouds.Add(iceLayer.Flat);
                pv.SunOccluders.Add(iceLayer.Flat);
            }
        }

        private static PassSettings Settings()
        {
            return new PassSettings
            {
                Steps = 24,
                Jitter = 0.6f,
                Exposure = 10f,
                GammaTarget = QualitySettings.activeColorSpace == ColorSpace.Gamma,
                HdrTarget = false,
                ExactComposite = true,
                CloudShadows = true,
                CloudDetail = true
            };
        }

        private static void TestManualCloudWork()
        {
            int checks = 0;
            foreach (int baseline in new[] {16, 48, 52, 64, 104, 8192})
            for (int lights = 1; lights <= 8; lights++)
            {
                int lastSteps = 0, lastLights = 0, lastGround = 0, lastResolution = 0;
                for (int i = 50; i <= 100; i++)
                {
                    var pass = new PassSettings { WorkFraction = i * 0.01f };
                    var plan = new VolumeSettings { Steps = baseline, Downscale = 2, LightSteps = lights,
                        StepLength = 12f, ShadowWork = pass.WorkScale, GroundShadow = true, Detail = true };
                    CloudStepPlan.ApplyWork(ref plan, pass);
                    if (plan.Steps < Math.Max(lastSteps, CloudStepPlan.MinSteps) || plan.Steps > baseline ||
                        plan.LightSteps < Math.Max(lastLights, 1) || plan.LightSteps > lights ||
                        plan.GroundTaps < Math.Max(lastGround, 4) || plan.GroundTaps > 8 ||
                        plan.ShaftResolution < Math.Max(lastResolution, 256) || plan.ShaftResolution > 512 ||
                        (lastResolution > 0 && plan.ShaftResolution > lastResolution + 32) ||
                        (i >= 99 && plan.ShaftResolution != (baseline >= 52 ? 512 : 256)) ||
                        (i == 50 && baseline == 52 && plan.ShaftResolution != 256) || !plan.Detail || !plan.GroundShadow ||
                        Mathf.Abs(plan.StepLength * pass.WorkScale - 12f) > 0.00001f ||
                        (i >= 99 && plan.LightSteps != lights) ||
                        (i == 100 && (plan.Steps != baseline || plan.GroundTaps != 8)) ||
                        (i == 50 && (plan.LightSteps > 2 || plan.GroundTaps != 4)))
                        throw new Exception($"Cloud work failure {baseline}/{lights} at {i}%");
                    lastSteps = plan.Steps;
                    lastLights = plan.LightSteps;
                    lastGround = plan.GroundTaps;
                    lastResolution = plan.ShaftResolution;
                    checks++;
                }
            }
            Debug.Log($"[ReAtmoTest] {checks} manual cloud budget plans passed");
        }

        private static void TestCloudBudgetFeedback()
        {
            var budget = new CloudFrameBudget();
            budget.Observe(1f / 60, 60);
            if (budget.ObservedFps != 60 || Mathf.Abs(budget.MeanMs - 1000f / 60) > 0.001f)
                throw new Exception("Cloud feedback did not record the active frame target");
            budget.Observe(0.5f, 45);
            if (budget.ObservedFps != 45 || budget.MeanMs != 0 || budget.Level != 0)
                throw new Exception("Cloud feedback retained the previous target or accepted a loading hitch");
            budget.Observe(1f / 45, 45);
            if (Mathf.Abs(budget.MeanMs - 1000f / 45) > 0.001f)
                throw new Exception("Cloud feedback did not resume at the new frame target");
            budget.Observe(1f / 45, 0);
            if (budget.ObservedFps != 0 || budget.MeanMs != 0)
                throw new Exception("Cloud feedback was retained after turning off the target");
            budget.Observe(1f / 60, 60);
            for (int gap = 0; gap < 4; gap++)
            {
                budget.Observe(0.9f, 60);
                budget.Observe(0.9f, 60);
                budget.Observe(1f / 60, 60);
            }
            if (budget.Level != 0 || Mathf.Abs(budget.MeanMs - 1000f / 60) > 0.001f)
                throw new Exception("Separated long frames affected cloud quality");
            budget.Observe(float.NaN, 60);
            budget.Observe(float.PositiveInfinity, 60);
            if (Mathf.Abs(budget.MeanMs - 1000f / 60) > 0.001f || float.IsNaN(budget.MeanMs))
                throw new Exception("Invalid frame time affected cloud feedback");

            for (int frame = 0; frame < 5; frame++) budget.Observe(0.36f, 60);
            if (budget.Level != 1 || budget.MeanMs <= 1000f / 60 || budget.MeanMs > 250f)
                throw new Exception("Cloud feedback ignored a sustained sub-four-FPS load");
            for (int frame = 0; frame < 20; frame++) budget.Observe(0.36f, 60);
            var reduced = new VolumeSettings { Steps = 144, LightSteps = 6 };
            budget.Apply(ref reduced);
            if (budget.Level != 3 || reduced.Steps != 56 || reduced.LightSteps != 2)
                throw new Exception("Cloud feedback did not reach its heavy load floor");

            for (int frame = 0; frame < 1200; frame++) budget.Observe(0.01f, 60);
            if (budget.Level != 0 || !(budget.MeanMs < 12f))
                throw new Exception("Cloud quality did not recover after sustained overload");
            Debug.Log("[ReAtmoTest] cloud budget passed isolated hitches, sustained slow frames, recovery, target changes and Off");
        }

        // ------------------------------------------------------------------ orbit: world units of 6 km, like scaled space

        private static void TestSceneCopyReuse()
        {
            const int width = 481, height = 271;
            var api = SystemInfo.graphicsDeviceType;
            if (api != GraphicsDeviceType.Direct3D11 && api != GraphicsDeviceType.Vulkan)
                throw new Exception("Scene-copy fixture requires Direct3D11 or Vulkan");

            var cam = NewCamera(0.3f, 10000);
            cam.fieldOfView = 47;
            cam.depthTextureMode = DepthTextureMode.None;
            var backdrop = new Texture2D(4, 4, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point };
            garbage.Add(backdrop);
            for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
                backdrop.SetPixel(x, y, new Color(0.06f + 0.065f * x, 0.025f + 0.085f * y, 0.16f + 0.03f * x * y));
            backdrop.Apply(false);

            PlanetView Body(string name, float x, float y)
            {
                return new PlanetView
                {
                    Name = name, RadiusKm = medium.GroundRadius, UnitsToKm = 6,
                    CameraPosKm = -new Vector3(x, y, 1).normalized * (35 * medium.GroundRadius),
                    Medium = medium, Luts = luts, ApplyBackground = true, UseDepth = false,
                    SunDir = new Vector3(-0.4f, 0.55f, -0.73f).normalized
                };
            }

            var a = Body("A", -0.56f, -0.16f);
            var b = Body("B", -0.18f, 0.14f);
            var c = Body("C", 0.19f, -0.19f);
            var d = Body("D", 0.55f, 0.21f);
            var barrier = Body("Ineligible C", 0.19f, -0.19f);
            barrier.FogBow = 1; // Eligible for scissoring, excluded from reuse even in dry air.
            int preboundTarget = Shader.PropertyToID("_RE_Test_Prebound");

            void Pair(string name, PlanetView[] views, int expectedCopies, bool hdr = false,
                bool flip = false, bool prebound = false)
            {
                if (hdr && !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf))
                    throw new Exception("Scene-copy HDR fixture requires ARGBHalf");
                int stride = hdr ? 8 : 4;
                var rt = new RenderTexture(width, height, 24,
                    hdr ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                var pixels = new Texture2D(width, height, hdr ? TextureFormat.RGBAHalf : TextureFormat.RGBA32, false, true);
                var previous = RenderTexture.active;
                try
                {
                    rt.Create();
                    cam.targetTexture = rt;
                    cam.allowHDR = hdr;
                    PassSettings settings = Settings();
                    settings.ExactComposite = true;
                    settings.ScissorDistantBodies = true;
                    settings.GammaTarget = false;
                    settings.HdrTarget = hdr;
                    settings.FlipRays = settings.FlipCopy = flip;
                    settings.AuroraGain = 0;
                    var stripes = new List<Rect>();
                    foreach (PlanetView view in views)
                    {
                        if (!PlanetPasses.IsVisible(view, cam) ||
                            !PlanetPasses.TryGetScissor(view, cam, out Rect clip) || clip.width <= 0 ||
                            clip.height <= 0 || clip.width * clip.height >= width * height * 0.3f)
                            throw new Exception("Invalid scene-copy test scissor for " + view.Name);
                        foreach (Rect prior in stripes)
                            if (!prior.Equals(clip) && prior.xMin < clip.xMax + 2 && clip.xMin < prior.xMax + 2)
                                throw new Exception("Distinct scene-copy stripes must be horizontally disjoint");
                        stripes.Add(clip);
                    }

                    byte[] Capture(bool batched, bool drawBodies, bool prebind, string label = null)
                    {
                        var cb = new CommandBuffer { name = "ReAtmo scene-copy test" };
                        try
                        {
                            cb.Blit(backdrop, BuiltinRenderTextureType.CameraTarget);
                            if (prebind)
                            {
                                cb.GetTemporaryRT(preboundTarget, width, height, 0, FilterMode.Point,
                                    hdr ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32);
                                cb.SetRenderTarget(preboundTarget);
                                cb.ClearRenderTarget(false, true, new Color(0.71f, 0.14f, 0.37f));
                            }
                            PlanetPasses.SetCamera(cb, cam, settings);
                            if (drawBodies && batched)
                            {
                                var run = new PlanetPasses.SceneCopyRun(cam, settings, views.Length);
                                try
                                {
                                    foreach (PlanetView view in views)
                                        PlanetPasses.DrawAtmosphere(cb, atmoMaterial, view, cam, settings, null, ref run);
                                }
                                finally { run.Close(cb); }
                                if (run.CopyCount != expectedCopies)
                                    throw new Exception($"{name}: expected {expectedCopies} scene copies, recorded {run.CopyCount}");
                            }
                            else if (drawBodies)
                            {
                                foreach (PlanetView view in views)
                                    PlanetPasses.DrawAtmosphere(cb, atmoMaterial, view, cam, settings);
                            }
                            if (prebind) cb.ReleaseTemporaryRT(preboundTarget);

                            cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                            cam.Render();
                            RenderTexture.active = rt;
                            pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                            byte[] data = pixels.GetRawTextureData<byte>().ToArray();
                            RenderTexture.active = previous;
                            if (data.Length != width * height * stride) throw new Exception("Wrong scene-copy readback size");
                            if (label != null)
                            {
                                string file = "scene-copy-" + name + "-" + label;
                                File.WriteAllBytes(Path.Combine(outDir, file + (hdr ? ".rgba16f" : ".rgba8")), data);
                                SaveRT(rt, file + (hdr ? "-hdr" : "") + ".png", 1);
                            }
                            return data;
                        }
                        finally
                        {
                            cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                            cb.Release();
                        }
                    }

                    int ChangedPixels(byte[] first, byte[] second, Rect stripe)
                    {
                        int count = 0;
                        for (int y = 0; y < height; y++)
                        for (int x = (int)stripe.xMin; x < (int)stripe.xMax; x++)
                        {
                            int start = (y * width + x) * stride;
                            int rgbEnd = start + (hdr ? 6 : 3);
                            for (int i = start; i < rgbEnd; i++)
                            {
                                if (first[i] == second[i]) continue;
                                count++;
                                break;
                            }
                        }
                        return count;
                    }

                    byte[] clear = Capture(false, false, false);
                    byte[] standalone = Capture(false, true, prebound, "standalone");
                    byte[] batch = Capture(true, true, prebound, "batch");
                    foreach (Rect stripe in stripes)
                        if (ChangedPixels(clear, standalone, stripe) < 24)
                            throw new Exception(name + ": atmosphere stripe did not visibly render");
                    if (prebound && ChangedPixels(Capture(false, true, false), standalone, stripes[0]) < 24)
                        throw new Exception(name + ": prebound target was not distinguishable from CameraTarget");
                    for (int i = 0; i < standalone.Length; i++)
                        if (standalone[i] != batch[i])
                            throw new Exception($"{name}: raw byte {i} differs ({standalone[i]} != {batch[i]})");
                    Debug.Log($"[ReAtmoTest] scene-copy {name}: {expectedCopies} copies, exact raw match");
                }
                finally
                {
                    RenderTexture.active = previous;
                    cam.targetTexture = null;
                    UnityEngine.Object.DestroyImmediate(pixels);
                    rt.Release();
                    UnityEngine.Object.DestroyImmediate(rt);
                }
            }

            Pair("disjoint-prebound", new[] { a, b, c, d }, 2, prebound: true);
            Pair("overlapping-hdr-flipped", new[] { a, b, c, b }, 3, hdr: true, flip: true);
            Pair("barrier", new[] { a, b, barrier, d }, 4);
            Pair("two-body-fallback", new[] { a, b }, 2);
        }

        private static void TestScaledScissor()
        {
            const int width = 481, height = 271;
            GraphicsDeviceType api = SystemInfo.graphicsDeviceType;
            if (api != GraphicsDeviceType.Direct3D11 && api != GraphicsDeviceType.Vulkan)
                throw new Exception("Scaled scissor fixture requires Direct3D11 or Vulkan");

            var cam = NewCamera(0.3f, 10000);
            cam.fieldOfView = 47;
            cam.depthTextureMode = DepthTextureMode.None;
            cam.backgroundColor = new Color(0.033f, 0.018f, 0.052f);
            const float unitsToKm = 6;

            PlanetView Body(string name, Vector3 direction)
            {
                return new PlanetView
                {
                    Name = name, RadiusKm = medium.GroundRadius, UnitsToKm = unitsToKm,
                    CameraPosKm = -direction.normalized * (20 * medium.GroundRadius),
                    Medium = medium, Luts = luts, ApplyBackground = true, UseDepth = false,
                    SunDir = new Vector3(-0.38f, 0.47f, -0.8f).normalized
                };
            }

            var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            garbage.Add(sphere);
            var opaque = new Material(Shader.Find("Unlit/Color")) { color = new Color(0.11f, 0.22f, 0.045f) };
            garbage.Add(opaque);
            sphere.GetComponent<Renderer>().sharedMaterial = opaque;
            sphere.transform.localScale = Vector3.one * (2 * medium.GroundRadius / unitsToKm);

            void Pair(string name, Vector3 direction, bool exact, bool flipRays, bool flipCopy, bool hdr,
                bool cloudsOnly = false, bool oblate = false)
            {
                var body = Body("Scissored body", direction);
                if (oblate)
                {
                    Matrix4x4 tilt = Matrix4x4.Rotate(Quaternion.Euler(22, 41, 17));
                    body.AtmosphereFrame = tilt * Matrix4x4.Scale(new Vector3(0.75f, 1, 0.75f)) * tilt.transpose;
                }
                // This second draw uses the ordinary full viewport, after the primed
                // cloud or atmosphere draw. Its disc lies well outside the first scissor.
                var follow = Body("Follow-up body", new Vector3(direction.x < 0 ? 0.58f : -0.58f, 0, 1));
                body.Clouds.Add(new FlatCloudLayer
                {
                    Name = "Near cloud shell", AltitudeKm = 9, ThicknessKm = 4, ShellRadiusM = (body.RadiusKm + 9) * 1000,
                    Coverage = 0.94f, BaseFrequency = 6.8f, Erosion = 0.3f, Seed = 11, Tint = Color.white
                });
                sphere.transform.position = -body.CameraPosKm / unitsToKm;
                if (hdr && !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf))
                    throw new Exception("Scaled scissor HDR fixture requires ARGBHalf");
                var rt = new RenderTexture(width, height, 24,
                    hdr ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                var readback = new Texture2D(width, height, hdr ? TextureFormat.RGBAHalf : TextureFormat.RGBA32, false, true);
                var savedTarget = RenderTexture.active;
                try
                {
                    rt.Create();
                    cam.targetTexture = rt;
                    cam.allowHDR = hdr;
                    if (!PlanetPasses.IsVisible(body, cam) ||
                        !PlanetPasses.TryGetScissor(body, cam, out Rect rect) ||
                        rect.width <= 0 || rect.height <= 0 || rect.width * rect.height >= width * height * 0.55f)
                        throw new Exception("Scaled scissor fixture did not select a bounded visible draw: " + name);
                    if (!PlanetPasses.TryGetScissor(follow, cam, out Rect opposite) ||
                        rect.xMax > opposite.xMin && opposite.xMax > rect.xMin)
                        throw new Exception("Follow-up body is not horizontally outside the first scissor: " + name);

                    if (name == "center-exact")
                    {
                        body.AtmosphereFrame = Matrix4x4.Scale(new Vector3(1, 0, 1));
                        if (PlanetPasses.TryGetScissor(body, cam, out _) || !PlanetPasses.IsVisible(body, cam))
                            throw new Exception("Degenerate frame was culled or accepted a scissor");
                        body.AtmosphereFrame = Matrix4x4.identity;
                        TestOblateLimb(cam);

                        Matrix4x4 projection = cam.projectionMatrix;
                        projection.m02 = 0.1f;
                        cam.projectionMatrix = projection;
                        if (PlanetPasses.TryGetScissor(body, cam, out _)) throw new Exception("Custom projection accepted scissor");
                        cam.ResetProjectionMatrix();

                        cam.rect = new Rect(0, 0, 0.8f, 1);
                        if (PlanetPasses.TryGetScissor(body, cam, out _)) throw new Exception("Partial viewport accepted scissor");
                        cam.rect = new Rect(0, 0, 1, 1);
                    }

                    byte[] Capture(bool scissor, bool primary, bool marker, string label = null)
                    {
                        var cb = new CommandBuffer { name = "ReAtmo scaled scissor test" };
                        try
                        {
                            PassSettings settings = Settings();
                            settings.ExactComposite = exact;
                            settings.FlipRays = flipRays;
                            settings.FlipCopy = flipCopy;
                            settings.HdrTarget = hdr;
                            settings.GammaTarget = false;
                            settings.ScissorDistantBodies = scissor;
                            PlanetPasses.SetCamera(cb, cam, settings);
                            if (primary)
                            {
                                PlanetPasses.DrawClouds(cb, cloudMaterial, body, cam, settings);
                                if (!cloudsOnly) PlanetPasses.DrawAtmosphere(cb, atmoMaterial, body, cam, settings);
                            }
                            settings.ScissorDistantBodies = false;
                            if (marker) PlanetPasses.DrawAtmosphere(cb, atmoMaterial, follow, cam, settings);
                            cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                            cam.Render();

                            RenderTexture.active = rt;
                            readback.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                            byte[] data = readback.GetRawTextureData<byte>().ToArray();
                            RenderTexture.active = savedTarget;
                            if (label != null)
                            {
                                File.WriteAllBytes(Path.Combine(outDir, "scaled-scissor-" + name + "-" + label +
                                    (hdr ? ".rgba16f" : ".rgba8")), data);
                                SaveRT(rt, "scaled-scissor-" + name + "-" + label + (hdr ? "-hdr" : "") + ".png", 1);
                            }
                            return data;
                        }
                        finally
                        {
                            cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                            cb.Release();
                        }
                    }

                    int ChangedPixels(byte[] a, byte[] b)
                    {
                        int stride = hdr ? 8 : 4;
                        if (a.Length != width * height * stride || a.Length != b.Length)
                            throw new Exception("Unexpected scaled scissor readback size");
                        int count = 0;
                        for (int i = 0; i < a.Length; i += stride)
                        {
                            int end = i + (hdr ? 6 : 3);
                            for (int j = i; j < end; j++)
                            {
                                if (a[j] == b[j]) continue;
                                count++;
                                break;
                            }
                        }
                        return count;
                    }

                    byte[] untouched = Capture(false, false, false);
                    byte[] primaryOnly = Capture(false, true, false);
                    byte[] baseline = Capture(false, true, true, "full");
                    byte[] clipped = Capture(true, true, true, "bounded");
                    int bodyPixels = ChangedPixels(untouched, primaryOnly);
                    int markerPixels = ChangedPixels(primaryOnly, baseline);
                    if (bodyPixels < 24 || markerPixels < 24)
                        throw new Exception($"Uninformative scaled scissor case {name}: body={bodyPixels}, follow-up={markerPixels}");
                    for (int i = 0; i < baseline.Length; i++)
                        if (baseline[i] != clipped[i])
                            throw new Exception($"Scaled scissor pixel mismatch: {name}, byte {i}, {baseline[i]} != {clipped[i]}");
                    Debug.Log($"[ReAtmoTest] scaled scissor {name}: {rect}, body={bodyPixels}, follow-up={markerPixels}, exact raw match");
                }
                finally
                {
                    RenderTexture.active = savedTarget;
                    cam.targetTexture = null;
                    UnityEngine.Object.DestroyImmediate(readback);
                    rt.Release();
                    UnityEngine.Object.DestroyImmediate(rt);
                }
            }

            Pair("center-exact", Vector3.forward, true, false, false, false);
            Pair("right-exact-flipped", new Vector3(0.31f, 0.19f, 1), true, true, true, false);
            Pair("left-blend", new Vector3(-0.36f, -0.21f, 1), false, false, false, false);
            Pair("right-blend-flipped", new Vector3(0.39f, -0.16f, 1), false, true, false, false);
            Pair("left-exact-hdr", new Vector3(-0.28f, 0.24f, 1), true, false, true, true);
            Pair("right-clouds-reset", new Vector3(0.27f, 0.07f, 1), false, false, false, false, cloudsOnly: true);
            Pair("oblate-exact-flipped", new Vector3(0.29f, 0.16f, 1), true, true, true, false, oblate: true);
            Pair("oblate-blend-hdr", new Vector3(-0.21f, -0.19f, 1), false, false, false, true, oblate: true);
        }

        private static void TestOblateLimb(Camera cam)
        {
            Quaternion saved = cam.transform.rotation;
            try
            {
                const float polar = 0.75f, range = 7800, radius = 600;
                Vector3 axis = new Vector3(1, 1, 1).normalized;
                Vector3 forward = Vector3.Cross(axis, Vector3.up).normalized;
                Vector3 tangent = Vector3.Cross(axis, forward);
                Quaternion facing = Quaternion.LookRotation(forward, tangent);
                Vector3 cornerOffset = facing * new Vector3(cam.aspect, 1, 0);
                cam.transform.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(cornerOffset, tangent, forward), forward) * facing;

                Matrix4x4 rotation = Matrix4x4.Rotate(Quaternion.FromToRotation(Vector3.up, axis));
                Matrix4x4 frame = rotation * Matrix4x4.Scale(new Vector3(polar, 1, polar)) * rotation.transpose;
                float oldScale = Mathf.Min(frame.GetColumn(0).magnitude,
                    Mathf.Min(frame.GetColumn(1).magnitude, frame.GetColumn(2).magnitude));
                float oldAngle = Mathf.Asin(radius / (range * oldScale)) * Mathf.Rad2Deg;
                float actualAngle = Mathf.Asin(radius / (range * polar)) * Mathf.Rad2Deg;
                Vector3 outerCorner = cam.ViewportPointToRay(new Vector3(1, 1)).direction;
                float diagonal = Vector3.Angle(forward, outerCorner);
                float bearing = diagonal + Mathf.Lerp(oldAngle, actualAngle, 0.45f);
                var view = new PlanetView
                {
                    RadiusKm = radius,
                    CameraPosKm = -range * (Quaternion.AngleAxis(bearing, axis) * forward),
                    AtmosphereFrame = frame
                };
                var point = new Vector3(0.998f, 0.998f);
                Vector3 ray = frame.MultiplyVector(cam.ViewportPointToRay(point).direction).normalized;
                Vector3 eye = frame.MultiplyVector(view.CameraPosKm);
                if (bearing - oldAngle <= diagonal || Vector3.Dot(eye, ray) >= 0 ||
                    Vector3.Cross(eye, ray).sqrMagnitude >= radius * radius)
                    throw new Exception("Oblate limb fixture must hit a ray outside the original angular bound");
                if (!PlanetPasses.IsVisible(view, cam) || !PlanetPasses.TryGetScissor(view, cam, out Rect clip) ||
                    !clip.Contains(new Vector2(point.x * cam.pixelWidth, point.y * cam.pixelHeight)))
                    throw new Exception("Oblate limb at the viewport corner was clipped");
                Debug.Log("[ReAtmoTest] rotated oblate limb remains visible beyond the former angular bound");
            }
            finally
            {
                cam.transform.rotation = saved;
            }
        }

        private static void TestScaledOcclusion()
        {
            var rng = new System.Random(756913);
            var batch = new ScaledOcclusion();
            const int targets = 5, bodies = 32;
            var variants = new PlanetView[targets];
            var reference = new PlanetView[targets];
            var offsets = new Vector3[bodies];
            var radii = new float[bodies];
            for (int i = 0; i < targets; i++)
            {
                variants[i] = new PlanetView { RadiusKm = medium.GroundRadius, Medium = medium };
                reference[i] = new PlanetView { RadiusKm = medium.GroundRadius, Medium = medium };
            }
            int filled = 0, inside = 0;
            for (int scene = 0; scene < 128; scene++)
            {
                batch.Clear();
                for (int i = 0; i < bodies; i++)
                {
                    float depth = i < targets
                        ? (scene % 16 == 0 || i == 0 ? 180f : 1300f + 110f * i)
                        : 100f + 1200f * (float)rng.NextDouble();
                    offsets[i] = new Vector3(0.22f * (float)(rng.NextDouble() - 0.5),
                        0.22f * (float)(rng.NextDouble() - 0.5), 1f).normalized * depth;
                    radii[i] = i < targets ? medium.GroundRadius : 0.047f * offsets[i].magnitude;
                }
                offsets[targets] = offsets[2];
                radii[targets] = 18f;
                for (int i = 0; i < targets; i++)
                {
                    PlanetView legacy = reference[i], prepared = variants[i];
                    legacy.ForegroundCount = prepared.ForegroundCount = 0;
                    legacy.CameraPosKm = prepared.CameraPosKm = -offsets[i];
                    batch.AddTarget(i, prepared);
                    for (int j = 0; j < bodies; j++)
                        if (i != j) legacy.AddOccluder(offsets[j], radii[j]);
                }
                if (scene % 16 == 0)
                {
                    if (batch.HasTargets) throw new Exception("Inside views entered the scaled blocker scan");
                    inside++;
                }
                for (int j = 0; j < bodies; j++)
                    batch.AddBlocker(j, offsets[j], radii[j]);
                for (int i = 0; i < targets; i++)
                {
                    PlanetView legacy = reference[i], prepared = variants[i];
                    if (legacy.ForegroundCount != prepared.ForegroundCount)
                        throw new Exception("Scaled mask count differs at scene " + scene);
                    if (prepared.ForegroundCount == prepared.Foreground.Length) filled++;
                    for (int j = 0; j < prepared.ForegroundCount; j++)
                        if (!legacy.Foreground[j].Equals(prepared.Foreground[j]))
                            throw new Exception("Scaled mask value or order differs at scene " + scene);
                }
            }
            if (inside == 0 || filled == 0) throw new Exception("Scaled occlusion fixtures did not cover both bounds");
            Debug.Log($"[ReAtmoTest] scaled occlusion matched {targets * 128} targets, {filled} full buffers and {inside} inside scenes");
        }

        private static void OrbitViews(string only)
        {
            const float unitsToKm = 6f;
            float radius = medium.GroundRadius / unitsToKm;

            GameObject planet = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            garbage.Add(planet);
            planet.transform.localScale = Vector3.one * radius * 2f;
            var planetMat = new Material(Shader.Find("Standard"));
            garbage.Add(planetMat);
            planetMat.SetFloat("_Glossiness", 0.15f);
            planetMat.mainTexture = PlanetTexture();
            planet.GetComponent<Renderer>().sharedMaterial = planetMat;

            Light sun = NewLight();
            Camera cam = NewCamera(0.5f, 20000f);

            // name, camera distance in radii, camera elevation above the equator, sun azimuth from the camera, sun elevation, look offset, fov
            Orbit("orbit-menu", only, cam, sun, planet, unitsToKm, 1.9f, 20f, 50f, 15f, new Vector3(0f, 0f, 0f), 60f, true, true);
            Orbit("orbit-limb", only, cam, sun, planet, unitsToKm, 1.25f, 10f, 70f, 5f, new Vector3(0.9f, 0.45f, 0f), 60f, true, true);
            Orbit("orbit-terminator", only, cam, sun, planet, unitsToKm, 2.6f, 5f, 100f, 0f, Vector3.zero, 50f, true, true);
            Orbit("orbit-backlit", only, cam, sun, planet, unitsToKm, 2.2f, 0f, 168f, 2f, Vector3.zero, 60f, true, true);
            Orbit("orbit-noclouds", only, cam, sun, planet, unitsToKm, 1.9f, 20f, 50f, 15f, Vector3.zero, 60f, true, false);
            Orbit("orbit-mask", only, cam, sun, planet, unitsToKm, 1.9f,20f,50f,15f,Vector3.zero,60f,true,true);
            Orbit("orbit-stock", only, cam, sun, planet, unitsToKm, 1.9f, 20f, 50f, 15f, Vector3.zero, 60f, false, false);
            Orbit("orbit-closeup", only, cam, sun, planet, unitsToKm, 1.12f, 30f, 40f, 30f, new Vector3(0.3f, -0.2f, 0f), 60f, true, true);
            // The star just clear of the limb, then half hidden behind it.
            Orbit("orbit-sun", only, cam, sun, planet, unitsToKm, 2.2f, 0f, 146f, 6f, Vector3.zero, 60f, true, true);
            Orbit("orbit-sun-setting", only, cam, sun, planet, unitsToKm, 2.2f, 0f, 150.6f, 0f, Vector3.zero, 60f, true, true);
            Orbit("orbit-sun-vacuum", only, cam, sun, planet, unitsToKm, 3.5f, 0f, 150f, 12f, new Vector3(1.2f, 0.6f, 0f), 60f, false, false);

            volumetric = true;
            Orbit("vol-orbit-low", only, cam, sun, planet, unitsToKm, 1.12f, 30f, 40f, 30f, new Vector3(0.3f, -0.2f, 0f), 60f, true, true);
            Orbit("vol-orbit", only, cam, sun, planet, unitsToKm, 1.9f, 20f, 50f, 15f, Vector3.zero, 60f, true, true);
            var land=planetMat.mainTexture;
            planetMat.mainTexture=Texture2D.whiteTexture;
            planetMat.color=new Color(0.05f,0.14f,0.29f);
            Orbit("vol-orbit-low-ocean", only, cam, sun, planet, unitsToKm, 1.12f, 30f, 40f, 30f, new Vector3(0.3f, -0.2f, 0f), 60f, true, true);
            Orbit("vol-orbit-ocean", only, cam, sun, planet, unitsToKm, 1.9f, 20f, 50f, 15f, Vector3.zero, 60f, true, true);
            planetMat.mainTexture=land;
            planetMat.color=Color.white;
            volumetric = false;
            // Reproduce Camera ScaledSpace, including the very large far/near ratio.
            cam.nearClipPlane = 0.2f;
            cam.farClipPlane = 1e9f;
            Vector4 far = cam.projectionMatrix.inverse * new Vector4(0f, 0f, 1f, 1f);
            Debug.Log("[ReAtmoTest] scaled projection far w=" + far.w);
            Orbit("orbit-map", only, cam, sun, planet, unitsToKm, 1.9f, 20f, 50f, 15f, Vector3.zero, 60f, true, true);
            {
                SetupWeather();
                volumeLayer.Flat.SurfaceColor = land;
                Orbit("orbit-map-kerbin", only, cam, sun, planet, unitsToKm, 2.3f, 20f, 50f, 15f, Vector3.zero, 60f, true, true);
                Orbit("orbit-shadow-map", only, cam, sun, planet, unitsToKm, 1.3f, 20, 72, 14, Vector3.zero, 35, true, true);
                volumetric = true;
                Orbit("orbit-shadow-volume", only, cam, sun, planet, unitsToKm, 1.3f, 20, 72, 14, Vector3.zero, 35, true, true);
                Orbit("orbit-shadow-control", only, cam, sun, planet, unitsToKm, 1.3f, 20, 72, 14, Vector3.zero, 35, true, true);
                volumetric = false;
                volumeLayer.Release();
                usePreset = false;
                volumeLayer = null;
            }
            planet.SetActive(false);
        }

        private static void Orbit(string name, string only, Camera cam, Light sun, GameObject planet, float unitsToKm,
            float distRadii, float camElevation, float sunAzimuth, float sunElevation, Vector3 lookOffset, float fov,
            bool atmosphere, bool clouds, FlatCloudLayer mapDeck = null, FlatCloudLayer mapIce = null)
        {
            if (!string.IsNullOrEmpty(only) && name.IndexOf(only, StringComparison.OrdinalIgnoreCase) < 0) return;

            float radius = planet.transform.localScale.x * 0.5f;
            Vector3 camDir = Quaternion.Euler(-camElevation, 0f, 0f) * Vector3.back;
            cam.transform.position = camDir * radius * distRadii;
            cam.fieldOfView = fov;
            cam.transform.LookAt(lookOffset * radius, Vector3.up);

            Vector3 sunDir = Quaternion.Euler(-sunElevation, sunAzimuth, 0f) * Vector3.back;
            sun.transform.rotation = Quaternion.LookRotation(-sunDir);

            var pv = new PlanetView
            {
                Name = "Kerbin",
                CameraPosKm = (cam.transform.position - planet.transform.position) * unitsToKm,
                SunDir = sunDir,
                RadiusKm = medium.GroundRadius,
                UnitsToKm = unitsToKm,
                WorldToBody = Matrix4x4.Rotate(Quaternion.Inverse(planet.transform.rotation)),
                UseDepth = false,
                ApplyBackground = true,
                Time = 1000.0,
                Medium = atmosphere ? medium : null,
                Luts = atmosphere ? luts : null
            };
            if (name.StartsWith("sol-scatter-map-"))
            {
                // Compare identical scaled-camera rays against the previous
                // flight exposure. Earth exercises mesh depth, Kerbin the sphere.
                pv.Name = name.Contains("-earth-") ? "Earth" : "Kerbin";
                pv.MapView = !name.Contains("-before-");
                pv.UseDepth = pv.UseMeshSurface = pv.Name == "Earth";
                pv.UseScaledTerrainDepth = pv.MapView && pv.UseMeshSurface;
                if (clouds && mapDeck != null)
                {
                    pv.Clouds.Add(mapDeck);
                    pv.Clouds.Add(mapIce);
                    pv.SunOccluders.AddRange(pv.Clouds);
                }
                else if (clouds) pv.Clouds.Add(DefaultLayer());
            }
            else if (clouds) AddClouds(pv);
            if (name.StartsWith("sol-scatter-menu-"))
            {
                pv.UseDepth = true;
                pv.AtmosphereFrame = Matrix4x4.Scale(new Vector3(1f, 1f / 0.86f, 1f));
                pv.RestoreMenuDaylight = name == "sol-scatter-menu-hdr";
            }
            if (name.StartsWith("sol-scatter-mesh-"))
            {
                cam.depthTextureMode |= DepthTextureMode.Depth;
                pv.UseDepth = true;
                pv.UseMeshSurface = name == "sol-scatter-mesh-depth";
            }
            if (name == "orbit-mask")
            {
                Vector3 offset = cam.transform.forward * 100;
                pv.AddOccluder(offset, 18);
                if (pv.ForegroundCount != 1) throw new Exception("Missing scaled occluder");
                Color32[] reference = null;
                Render("orbit-mask-reference", cam, pv, capture: pixels => reference = pixels);
                pv.ForegroundCount = 0;
                var batch = new ScaledOcclusion();
                batch.AddTarget(0, pv);
                batch.AddBlocker(1, offset, 18);
                Render(name, cam, pv, capture: pixels =>
                {
                    for (int j = 0; j < pixels.Length; j++)
                        if (!pixels[j].Equals(reference[j])) throw new Exception("Visible mask differs at pixel " + j);
                });
                return;
            }
            Render(name,cam,pv);
        }

        // ------------------------------------------------------------------ ground: world units of 1 m, like the local scene

        // Keep the ground and camera fixed so a steam response can be
        // separated from the snow and meltwater in the surface shader.
        static void JetHeatViews()
        {
            var floor=GameObject.CreatePrimitive(PrimitiveType.Plane);
            garbage.Add(floor);
            floor.transform.localScale=Vector3.one*40;
            var pavement=new Material(Shader.Find("Standard")) { color=new Color(.26f,.24f,.20f) };
            pavement.SetFloat("_Glossiness",.04f);
            garbage.Add(pavement);
            floor.GetComponent<Renderer>().sharedMaterial=pavement;
            var cam=NewCamera(.15f,500);
            cam.depthTextureMode=DepthTextureMode.Depth;
            cam.transform.position=new Vector3(0,5,-9);
            cam.transform.LookAt(Vector3.zero);
            cam.fieldOfView=43;
            var sun=NewLight();
            var light=new Vector3(.32f,.73f,-.42f).normalized;
            sun.transform.rotation=Quaternion.LookRotation(-light);
            var pv=new PlanetView
            {
                Name="Kerbin", Time=122, CameraPosKm=Vector3.up*medium.GroundRadius+cam.transform.position*.001f,
                SunDir=light, RadiusKm=medium.GroundRadius, UnitsToKm=.001f, UseDepth=true,
                Medium=medium, Luts=luts, ApplyBackground=true, WaterEast=Vector3.right,
                WaterAxis=new Vector4(2,0,1,0), SnowSurface=new Vector4(1,0,0,0)
            };
            bool old=drawFlare;
            drawFlare=false;
            Color32[] Shot(string name,float cover,float film,float heat,float vapour)
            {
                pv.JetHeatCount=pv.WashCount=0;
                pv.Surface=new Vector4(0,film,cover,122);
                if(heat>0) pv.AddJetHeat(-cam.transform.position,3.1f,heat,vapour);
                Color32[] image=null;
                Render("dynamic-jet-heat-"+name,cam,pv,capture:data=>image=data);
                return image;
            }
            int Count(Color32[] a, Color32[] b)
            {
                int n=0;
                for(int i=0;i<a.Length;i++)
                    if(Math.Abs(a[i].r-b[i].r)+Math.Abs(a[i].g-b[i].g)+Math.Abs(a[i].b-b[i].b)>6) n++;
                return n;
            }
            try
            {
                var dry=Shot("dry",0,0,0,0);
                var dryFired=Shot("dry-fired",0,0,1,1);
                var snow=Shot("snow",1,0,0,0);
                var melt=Shot("melt",1,0,.48f,0);
                var steam=Shot("steam",1,0,.48f,.9f);
                pv.Time+=.3;
                var moved=Shot("drift",1,0,.48f,.9f);
                var hot=Shot("hot",1,0,1,0);
                var puddle=Shot("wet",0,1,0,0);
                var cleared=Shot("evaporated",0,1,1,0);
                var boil=Shot("boil",0,1,1,.9f);
                int leak=Count(dry,dryFired), melted=Count(snow,melt), evaporated=Count(puddle,cleared);
                int veil=Count(melt,steam), drift=Count(steam,moved), mist=Count(cleared,boil);
                int centre=SequenceWidth*(SequenceHeight/2)+SequenceWidth/2;
                int error=Math.Abs(hot[centre].b-dry[centre].b)+Math.Abs(cleared[centre].b-dry[centre].b);
                Debug.Log($"[ReAtmoTest] jet heat dry={leak} melted={melted} evaporated={evaporated} steam={veil} drift={drift} mist={mist} centre={error}");
                if(leak>0 || melted<100 || evaporated<100 || veil<10 || drift<10 || mist<10 || error>3)
                    throw new Exception("Incorrect exhaust heat or vapour response");
                var wall=GameObject.CreatePrimitive(PrimitiveType.Cube);
                garbage.Add(wall);
                wall.transform.position=new Vector3(0,3,-6);
                wall.transform.localScale=new Vector3(40,24,.2f);
                wall.GetComponent<Renderer>().sharedMaterial=pavement;
                int blocked=Count(Shot("wall",1,0,0,0),Shot("wall-fired",1,0,1,1));
                wall.SetActive(false);
                Debug.Log($"[ReAtmoTest] jet heat foreground leak={blocked}");
                if(blocked!=0) throw new Exception("Steam visible through a foreground wall");
            }
            finally { drawFlare=old; floor.SetActive(false); sun.enabled=false; }
        }

        // Measure resolved, broken cloud edges instead of requiring continuous
        // parallel bands. A blank sheet or a single large disc cannot pass.
        private static void CheckIceTexture(Texture2D preview, string name)
        {
            var pixels = preview.GetPixels32();
            int w = preview.width, bright = 0, boundaries = 0;
            for (int k=0; k<pixels.Length; k++)
            {
                if (pixels[k].r < 64) continue;
                bright++;
                if (k % w > 0 && pixels[k-1].r < 64) boundaries++;
                if (k >= w && pixels[k-w].r < 64) boundaries++;
            }
            Debug.Log($"[ReAtmoTest] {name} cloudlets area={bright/(double)pixels.Length:P2} edges={boundaries}");
            if (bright < pixels.Length/1000 || bright > pixels.Length*0.7 || boundaries < 400)
                throw new Exception("Missing broken cloud structure in "+name);
        }

        // A metre-scale, 13 m span test airframe. The engine and vortex paths
        // are synthetic, the wing sheet geometry and depth pass are shared.
        private static void InlandIceViews()
        {
            drawFlare=false;
            var cam=NewCamera(0.25f,250000);
            cam.depthTextureMode=DepthTextureMode.Depth;
            cam.fieldOfView=58;
            var view=new PlanetView { Name="Kerbin", RadiusKm=medium.GroundRadius, Medium=medium,
                Luts=luts, UseDepth=true, SunDir=new Vector3(-0.62f,0.57f,-0.53f).normalized,
                Surface=new Vector4(1,0,0,0), WaterEast=Vector3.right, Time=31,
                InlandEast=new Vector4(1f/6,0,0,0.5f), InlandNorth=new Vector4(0,0,1f/6,0.5f),
                SeaState=new Vector4(2.1f,0.7f,1.8f,0.6f) };
            NewLight().transform.rotation=Quaternion.LookRotation(-view.SunDir);
            WindSwell.Advance(view.Swell,new Vector2(2.1f,0.7f),9.81f,Vector2.zero,0);
            var channel=new Texture2D(2,2,TextureFormat.RGBA32,false,true);
            garbage.Add(channel);
            for(int k=0;k<4;k++) channel.SetPixel(k%2,k/2,new Color(1,1,1,0.5f));
            channel.Apply();
            Color32[] clear=null, broken=null;
            foreach (string stage in new[] {"open","ocean","frozen","thaw","drift","far"})
            {
                bool far=stage=="far", spring=stage=="thaw" || stage=="drift";
                var pos=far ? new Vector3(0,1100,-720) : new Vector3(7,14,-20);
                cam.transform.position=pos;
                cam.transform.LookAt(Vector3.zero);
                view.CameraPosKm=Vector3.up*view.RadiusKm+pos*0.001f;
                view.OceanOrigin=new Vector4(0,0,pos.y,1);
                view.InlandMask=stage=="open" ? null : stage=="ocean" ? Texture2D.blackTexture : channel;
                view.InlandState=new Vector4(spring?0.21f:1,spring?0.91f:0,stage=="drift"?22:12,1);
                Render("inland-"+stage,cam,view,capture:pixels=>
                {
                    if(stage=="open") { clear=pixels; return; }
                    if(far) return;
                    int changed=0;
                    var reference=stage=="drift" ? broken : clear;
                    for(int k=0;k<pixels.Length;k++) if(Math.Abs(pixels[k].r-reference[k].r)>3) changed++;
                    if(stage=="thaw") broken=pixels;
                    Debug.Log("[ReAtmoTest] inland-"+stage+" changed="+changed);
                    if(stage=="ocean" ? changed>pixels.Length/500 : changed<pixels.Length/25)
                        throw new Exception("Inland ice mask or drift "+stage);
                });
            }
        }

        private static void VapourViews()
        {
            drawFlare = false;
            var cam = NewCamera(0.08f,300000);
            cam.fieldOfView = 39;
            cam.depthTextureMode = DepthTextureMode.Depth;
            cam.backgroundColor = new Color(0.10f,0.20f,0.32f);
            Vector3 light = new Vector3(0.48f,0.86f,-0.4f).normalized;
            NewLight().transform.rotation = Quaternion.LookRotation(-light);
            var trails = new TrailSegments();
            var pv = new PlanetView { Name="Kerbin", RadiusKm=medium.GroundRadius,
                CameraPosKm=Vector3.up*(medium.GroundRadius+7.6f), UnitsToKm=0.001f, SunDir=light,
                UseDepth=true, ApplyBackground=true, Medium=medium, Luts=luts, FlightTrails=trails, Time=5.3 };
            var frame = new GameObject("Vapour test aircraft");
            garbage.Add(frame);
            frame.transform.rotation = Quaternion.Euler(-17,0,-12);
            var skin = new Material(Shader.Find("Standard"));
            var glass = new Material(Shader.Find("Standard"));
            garbage.Add(skin);
            garbage.Add(glass);
            skin.color = new Color(0.31f,0.37f,0.43f);
            glass.color = new Color(0.05f,0.09f,0.13f);
            glass.SetFloat("_Glossiness",0.81f);
            void PartShape(Vector3 at,Vector3 size,Material mat)
            {
                var o=GameObject.CreatePrimitive(PrimitiveType.Sphere);
                o.transform.SetParent(frame.transform,false);
                o.transform.localPosition=at;
                o.transform.localScale=size;
                o.GetComponent<Renderer>().sharedMaterial=mat;
            }
            void Panel(Vector3 a,Vector3 b,Vector3 c,Vector3 d)
            {
                var wing=new GameObject("Panel");
                wing.transform.SetParent(frame.transform,false);
                var mesh=new Mesh { vertices=new[]{a,b,c,d,a,b,c,d}, triangles=new[]{0,1,2,0,2,3,4,6,5,4,7,6} };
                garbage.Add(mesh);
                mesh.RecalculateNormals();
                wing.AddComponent<MeshFilter>().sharedMesh=mesh;
                wing.AddComponent<MeshRenderer>().sharedMaterial=skin;
            }
            PartShape(new Vector3(0,0,0.8f),new Vector3(2.25f,1.8f,17.8f),skin);
            PartShape(new Vector3(0,0.77f,3.1f),new Vector3(1.29f,1.05f,3.94f),glass);
            for (int s=-1;s<=1;s+=2)
            {
                PartShape(new Vector3(1.13f*s,0,-1.85f),new Vector3(1.42f,1.35f,10.92f),skin);
                Panel(new Vector3(0,0,4.7f),new Vector3(s*6.5f,0,-1.9f),
                    new Vector3(s*6.5f,0,-3.6f),new Vector3(0,0,-3.2f));
                Panel(new Vector3(s,0,-4.2f),new Vector3(s*3.95f,0,-6.7f),
                    new Vector3(s*3.4f,0,-7.9f),new Vector3(s,0,-7.35f));
                Panel(new Vector3(s*1.2f,0,-3.65f),new Vector3(s*2.6f,2.84f,-6.15f),
                    new Vector3(s*2.7f,2.94f,-7.68f),new Vector3(s*1.2f,0,-7.62f));
            }
            foreach (bool far in new[]{false,true})
            {
                cam.transform.position = far ? new Vector3(104,62,-92) : new Vector3(24,17,-9);
                cam.transform.LookAt(Vector3.back*(far ? 47 : 4));
                Vector3 Rel(Vector3 pos) => (pos-cam.transform.position)*0.001f;
                var tr = frame.transform;
                trails.Clear();
                string key = far ? "vapour-wide" : "vapour-close";
                Color32[] baseline=null;
                Render(key+"-control",cam,pv,capture: pixels=>baseline=pixels);
                foreach (string kind in new[]{"sheet","tips","ice","combined"})
                {
                    trails.Clear();
                    bool all = kind=="combined";
                    if(all || kind=="sheet") trails.WingSheets(Rel(tr.position),tr.forward,tr.right,0.0065f,0.94f);
                    for(int s=-1;s<=1;s+=2)
                    for(int k=0;k<13;k++)
                    {
                        float a=k/13f,b=(k+1)/13f;
                        Vector3 Tip(float t) => Rel(tr.TransformPoint(s*6.5f,0.08f,-3.1f)+
                            new Vector3(s*t*1.5f,-2.5f*t-10*t*t,-160*t));
                        Vector3 Ice(float t) => Rel(tr.TransformPoint(s*1.13f,0,-7.2f)+
                            new Vector3(s*t*1.2f,-0.6f-8*t*t,-12-242*t));
                        if(all || kind=="tips") trails.AddVapour(Tip(a),Tip(b),0.000122f+a*0.00025f,
                            0.000122f+b*0.00025f,0.87f*(1-a),false,a,s*1.6f);
                        if(all || kind=="ice") trails.Add(Ice(a),Ice(b),0.00077f+a*0.0019f,
                            0.00077f+b*0.0019f,0.68f*(1-0.5f*a),true,a,s*2.1f);
                    }
                    Render(key+"-"+kind,cam,pv,capture: pixels=>
                    {
                        int changed=0;
                        for(int i=0;i<pixels.Length;i++)
                            if(Math.Abs(pixels[i].r-baseline[i].r)>4) changed++;
                        Debug.Log($"[ReAtmoTest] {key}-{kind} changed pixels={changed}");
                        if(changed < 25) throw new Exception("No visible vapour in "+key+"-"+kind);
                    });
                    if (!far && kind=="sheet")
                    {
                        // Fixed camera, constant load. Isolate the movement of
                        // the condensate from changes in the aircraft's pose.
                        double epoch=pv.Time;
                        Color32[] previous=null;
                        long motion=0;
                        const int frames=30;
                        for (int f=0;f<frames;f++)
                        {
                            pv.Time=epoch+f/30.0;
                            Render("vapour-flow-"+f.ToString("D2"),cam,pv,capture:pixels=>
                            {
                                if (previous!=null)
                                    for (int k=0;k<pixels.Length;k++) motion+=Math.Abs(pixels[k].r-previous[k].r);
                                previous=pixels;
                            });
                        }
                        pv.Time=epoch;
                        Debug.Log("[ReAtmoTest] vapour motion per frame="+motion/(frames-1));
                        if(motion<1000*(frames-1)) throw new Exception("Wing sheet stopped moving");
                    }
                }
            }
        }

        // Exercise the real coverage pass over a fixed geographic page.
        // An orbit-wide difference alone cannot catch a launch pad stuck
        // under a single cloud. Use UT hours, including exact yearly closure.
        private static void WeatherMotion()
        {
            SetupWeather("Earth");
            var map = VectorWeatherMap.Decode(File.ReadAllBytes(Path.Combine(Application.dataPath,
                "../../build/local-clouds/atlas/Earth.rav")), "Earth");
            const int n = 192;
            var block = new MaterialPropertyBlock();
            var page = RenderTexture.GetTemporary(n,n,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
            var capture = new Texture2D(n,n,TextureFormat.RGBA32,false,true);
            var previous = RenderTexture.active;
            bool wind = WindField.Enabled;
            try
            {
                WindField.Enabled = true;
                volumeLayer.ApplyAtlas("Earth",map,6371000,140000,EarthWeather.Year,false);
                var layer = volumeLayer.Flat;
                Color32[] start = null, last = null;
                int changed = 0;
                var rows = new System.Collections.Generic.List<string> { "hour,center,localMean,change" };
                using (var cb = new CommandBuffer())
                for (int hour=0; hour<=169; hour++)
                {
                    bool seam = hour==169;
                    double t = seam ? EarthWeather.Year : hour*3600.0;
                    block.Clear();
                    PlanetPasses.FillField(block,layer,VolumeCloudPass.Phase(layer,t),t);
                    block.SetVector(ShaderIds.VolCovSize,new Vector4(n,4,0,1));
                    block.SetMatrix("_RV_TileFrame",Matrix4x4.identity);
                    block.SetVector("_RV_Page",new Vector4(110.951f/360f+0.5f,19.6145f/360f,
                        16384f/n,16384f/(2*Mathf.PI)));
                    cb.Clear();
                    cb.SetRenderTarget(page);
                    cb.DrawProcedural(Matrix4x4.identity,volumeMaterial,0,MeshTopology.Triangles,3,1,block);
                    Graphics.ExecuteCommandBuffer(cb);
                    RenderTexture.active=page;
                    capture.ReadPixels(new Rect(0,0,n,n),0,0);
                    capture.Apply();
                    var data = capture.GetPixels32();
                    if (hour == 0) start = data;
                    long delta=0, local=0;
                    for (int i=0;i<data.Length;i++)
                    {
                        if (seam && (start[i].r!=data[i].r || start[i].g!=data[i].g))
                            throw new Exception("Wenchang yearly weather mismatch");
                        if (last!=null) delta+=Math.Abs(data[i].r-last[i].r);
                        if (Math.Abs(i%n-n/2)<9 && Math.Abs(i/n-n/2)<9) local+=data[i].r;
                    }
                    if (seam) break;
                    if (hour>0 && delta>data.Length) changed++;
                    rows.Add(string.Format(CultureInfo.InvariantCulture,"{0},{1},{2:F3},{3:F4}",
                        hour,data[n*n/2+n/2].r,local/289.0,delta/(double)data.Length));
                    last=data;
                    if (hour<=48 || hour%6==0)
                        File.WriteAllBytes(Path.Combine(outDir,"wenchang-"+hour+".png"),capture.EncodeToPNG());
                }
                File.WriteAllLines(Path.Combine(outDir,"wenchang.csv"),rows.ToArray());
                Debug.Log("[ReAtmoTest] Wenchang changed hours="+changed+"/168, year seam exact");
                if (changed<140) throw new Exception("Weather frozen over Wenchang");
            }
            finally
            {
                WindField.Enabled=wind;
                RenderTexture.active=previous;
                RenderTexture.ReleaseTemporary(page);
                UnityEngine.Object.DestroyImmediate(capture);
                volumeLayer.Release();
                volumeLayer=null;
                usePreset=false;
                UnityEngine.Object.DestroyImmediate(map);
            }
        }

        private static void AtlasViews()
        {
            CloudNoise.EnsureIce(noiseMaterial);
            if (CloudNoise.Ice == null || !CloudNoise.Ice.IsCreated()) throw new Exception("Ice cells unavailable");
            var material = Mat("Hidden/ReAtmo/Test/Atlas");
            var cam = NewCamera(0.3f, 600000);
            cam.depthTextureMode = DepthTextureMode.Depth;
            cam.transform.position = Vector3.up * 160;
            cam.transform.rotation = Quaternion.Euler(-34, 0, 0);
            cam.fieldOfView = 65;
            var sun = NewLight();
            Vector3 light = Quaternion.Euler(-38, 86, 0) * Vector3.forward;
            sun.transform.rotation = Quaternion.LookRotation(-light);
            const int w = 1536, h = 768;
            foreach (string body in new[] { "Kerbin", "Earth" })
            {
                bool earth = body == "Earth";
                string path = Path.Combine(Application.dataPath, "../../build/local-clouds/atlas",
                    earth ? "Earth.rav" : "Stock.rav");
                var map = VectorWeatherMap.Decode(File.ReadAllBytes(path), body);
                if (map.width != 16384 || map.height != 8192) throw new Exception("Atlas resolution");
                VolumeCloudLayer deck;
                if (earth)
                {
                    // Use the layer shipped in the zip, including its density and light response.
                    string file = Path.Combine(Application.dataPath, "../../GameData/ReAtmo/Configs/Bodies/Earth.cfg");
                    deck = ReadLayer("CLOUD_LAYER" + Regex.Split(File.ReadAllText(file), @"\bCLOUD_LAYER\b")[1]);
                }
                else
                {
                    deck = new VolumeCloudLayer {
                        Name="KerbinTradeWinds", BottomKm=1.52f, ThicknessKm=3.96f, Density=4.15f,
                        ShapeSizeKm=12.2f, DetailSizeKm=1.06f, Erosion=0.45f, MinTop=0.23f,
                        Brightness=0.79f, Ambient=1.15f, Wisps=0.19f, Shafts=0.94f, ShadowStrength=0.57f,
                        Flat=new FlatCloudLayer { Name="KerbinTradeWinds", WindSpeed=14.5f, Evolution=0.65f,
                            Coverage=0.389f, Bands=0.88f, Warp=1.05f, Erosion=0.46f, Seed=2.37f,
                            ShadowStrength=0.57f, Opacity=0.88f }
                    };
                }
                double radius = earth ? 6371000 : 600000;
                var ice = deck.ApplyAtlas(body, map, radius, 70000, 0, false);
                var quarter = new VolumeCloudLayer { Flat = new FlatCloudLayer(), BottomKm=deck.BottomKm,
                    ThicknessKm=deck.ThicknessKm, Density=deck.Density };
                var small = quarter.ApplyAtlas(body, map, radius/4, 70000, ice.YearSeconds/8, false);
                if (Mathf.Abs(small.AltitudeKm*4-ice.AltitudeKm)>1e-5 ||
                    Mathf.Abs(quarter.ThicknessKm*quarter.Density-deck.ThicknessKm*deck.Density)>1e-5 ||
                    ice.Drift(0) != ice.Drift(ice.YearSeconds) ||
                    small.YearPhase(small.YearSeconds/4) != ice.YearPhase(ice.YearSeconds/4))
                    throw new Exception("Rescaled atlas mismatch");
                var block = new MaterialPropertyBlock();
                var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                var preview = new Texture2D(w, h, TextureFormat.RGB24, false, true);
                var old = RenderTexture.active;
                Color32[] initial = null;
                foreach (string view in new[] { "initial", "year", "drift", "poles", "waves", "patches" })
                {
                    double time = view=="year" ? ice.YearSeconds : view=="drift" ? ice.YearSeconds*0.17 : 0;
                    bool zoom = view=="waves" || view=="patches";
                    block.SetFloat("_Poles", view=="poles" ? 1 : 0);
                    // Sample inside two banks for the detail checks. The global
                    // pass below independently measures their actual footprint.
                    block.SetFloat("_Zoom", zoom ? Mathf.Min(0.012f,11f/ice.DetailFrequency) : 0);
                    PlanetPasses.FillField(block, ice, VolumeCloudPass.Phase(ice, time), time);
                    block.SetVector("_RC_Shell", new Vector4(ice.ShellRadiusM/1000, ice.ThicknessKm, ice.Coverage, ice.Opacity));
                    var rotation = view=="waves" ? Quaternion.Euler(0,75,96) : Quaternion.Euler(0,196,65);
                    block.SetMatrix("_RC_WorldToLayer", zoom ? ice.Drift(time)*Matrix4x4.Rotate(rotation) : ice.Drift(time));
                    using (var cb = new CommandBuffer())
                    {
                        cb.SetRenderTarget(rt);
                        cb.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3, 1, block);
                        Graphics.ExecuteCommandBuffer(cb);
                    }
                    RenderTexture.active = rt;
                    preview.ReadPixels(new Rect(0,0,w,h),0,0);
                    preview.Apply();
                    if (view=="poles" || zoom)
                    {
                        File.WriteAllBytes(Path.Combine(outDir,body+"-"+view+".png"),preview.EncodeToPNG());
                        if (zoom) CheckIceTexture(preview,body+"-"+view);
                        continue;
                    }
                    var pixels = preview.GetPixels32();
                    if (time == 0)
                    {
                        initial = pixels;
                        double clear = 0, covered = 0, alpha = 0;
                        for (int k=0; k<pixels.Length; k++)
                        {
                            if (pixels[k].r > 72) continue;
                            double weight = Math.Sin(Math.PI * (k/w+0.5)/h);
                            clear += weight;
                            if (pixels[k].b/255.0*ice.Opacity >= 0.005) covered += weight;
                            alpha += weight*pixels[k].b/255*ice.Opacity;
                        }
                        Debug.Log($"[ReAtmoTest] {body} 16K clear columns ice coverage={covered/clear:P2} mean alpha={alpha/clear:P2}");
                        // Density of banks, not the optical depth of each tuft.
                        if (clear<=0 || covered/clear<0.040 || covered/clear>0.060 ||
                            alpha/covered<0.012 || alpha/covered>0.12)
                            throw new Exception("Clear sky ice coverage or opacity");
                        for (int c=0;c<3;c++)
                        {
                            var grey = new Color32[pixels.Length];
                            for (int k=0;k<pixels.Length;k++)
                            {
                                byte value = c==0 ? pixels[k].r : c==1 ? pixels[k].g : (byte)Math.Min(255,5*pixels[k].b);
                                grey[k] = new Color32(value,value,value,255);
                            }
                            preview.SetPixels32(grey);
                            preview.Apply();
                            File.WriteAllBytes(Path.Combine(outDir,body+(c==0 ? "-low.png" : c==1 ? "-ice.png" : "-banks.png")),preview.EncodeToPNG());
                        }
                    }
                    else
                    {
                        int moved=0;
                        for(int k=0;k<pixels.Length;k++) if(pixels[k].b!=initial[k].b) moved++;
                        if (time==ice.YearSeconds ? moved!=0 : moved<w*h/40) throw new Exception("Ice motion or year seam");
                    }
                }
                RenderTexture.active=old;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(preview);
                // The volume bake and the proxy must agree at both ends of
                // the year. Exercise the physical weather path, not just ice.
                Color32[] start = null;
                foreach (double time in new[] { 0, ice.YearSeconds*0.17, ice.YearSeconds })
                {
                    VolumeCloudPass.EnsureCoverage(volumeMaterial,deck,time,512);
                    var data = new Texture2D(512,512,TextureFormat.RGBA32,false,true);
                    RenderTexture.active=deck.Coverage;
                    data.ReadPixels(new Rect(0,0,512,512),0,0);
                    data.Apply();
                    RenderTexture.active=old;
                    var sample=data.GetPixels32();
                    UnityEngine.Object.DestroyImmediate(data);
                    if (time==0) { start=sample; continue; }
                    int changed=0;
                    for(int i=0;i<sample.Length;i++)
                        if(start[i].r!=sample[i].r || start[i].g!=sample[i].g) changed++;
                    if(time==ice.YearSeconds ? changed!=0 : changed<sample.Length/5)
                        throw new Exception("Low deck motion or year seam on "+body);
                }
                deck.Release();
                if (earth && Environment.GetEnvironmentVariable("REATMO_ATLAS_CHARTS_ONLY") != "1")
                {
                    var mie = Vector3.one * (0.009f / 1.2f);
                    var air = new AtmosphereMedium {
                        GroundRadius=6371, Height=140, RayleighScaleHeight=8, MieScaleHeight=1.2f,
                        RayleighScattering=new Vector3(0.0464f,0.1085f,0.2648f)/8, MieScattering=mie,
                        MieExtinction=mie*2.1f, MieAnisotropy=0.8f, GroundAlbedo=Vector3.one*0.3f,
                        AbsorptionCenter=25, AbsorptionHalfWidth=15,
                        Absorption=new Vector3(0.00975f,0.0282f,0.0013f)/15
                    };
                    var earthLuts = new AtmosphereLuts();
                    try
                    {
                        earthLuts.Build(lutMaterial, air);
                        var pv = new PlanetView { Name=body, CameraPosKm=Vector3.up*(air.GroundRadius+0.16f),
                            RadiusKm=air.GroundRadius, WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,75,96)),
                            UnitsToKm=0.001f, SunDir=light, UseDepth=true, ApplyBackground=true, Medium=air, Luts=earthLuts };
                        pv.Clouds.Add(ice);
                        pv.SunOccluders.Add(ice);
                        Render("Earth-clear",cam,pv);
                        pv.Time=1100;
                        Render("Earth-drift",cam,pv);
                        pv.Time=0;
                        pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,196,65));
                        Render("Earth-feathers",cam,pv);
                        foreach (int yaw in new[] { 133, 218, 323, 335, 0 })
                        {
                            pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,yaw,96));
                            Render("Earth-sky-"+yaw,cam,pv);
                        }
                        pv.Volumes.Add(deck);
                        pv.SunOccluders.Add(deck.Flat);
                        foreach (int yaw in new[] { 133, 218, 323, 335, 0 })
                        {
                            pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,yaw,96));
                            Render("Earth-bank-"+yaw,cam,pv);
                        }
                        AtlasFlight(cam, pv, deck, ice);
                    }
                    finally { deck.Release(); earthLuts.Release(); }
                }
                if (!earth && Environment.GetEnvironmentVariable("REATMO_ATLAS_CHARTS_ONLY") != "1")
                {
                    var pv = new PlanetView { Name=body, CameraPosKm=Vector3.up*(medium.GroundRadius+0.16f),
                        RadiusKm=medium.GroundRadius, WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,124,88)),
                        UnitsToKm=0.001f, SunDir=light, UseDepth=true, ApplyBackground=true, Medium=medium, Luts=luts };
                    Color32[] clear = null;
                    Render("clear-control",cam,pv,capture: pixels => clear=pixels);
                    pv.Clouds.Add(ice);
                    pv.SunOccluders.Add(ice);
                    void CheckBank(Color32[] pixels,bool overhead)
                    {
                        int changed=0;
                        for(int i=0;i<pixels.Length;i++)
                            if(Math.Abs(pixels[i].r-clear[i].r)>1) changed++;
                        Debug.Log($"[ReAtmoTest] visible high ice pixels={changed}, overhead={overhead}");
                        if(overhead && changed<pixels.Length/20) throw new Exception("Missing overhead bank");
                        if(!overhead && (changed<pixels.Length/200 || changed>pixels.Length/4))
                            throw new Exception("Expected sparse ice at the bank edge");
                    }
                    // The oblique view samples an edge. Aim up into the same
                    // bank to verify the interior still has substantial cover.
                    Render("clear-ice",cam,pv,capture:pixels=>CheckBank(pixels,false));
                    var oblique=cam.transform.rotation;
                    cam.transform.rotation=Quaternion.Euler(-88,0,0);
                    pv.Clouds.Clear();
                    pv.SunOccluders.Clear();
                    Render("zenith-control",cam,pv,capture:pixels=>clear=pixels);
                    pv.Clouds.Add(ice);
                    pv.SunOccluders.Add(ice);
                    Render("zenith-ice",cam,pv,capture:pixels=>CheckBank(pixels,true));
                    cam.transform.rotation=oblique;
                    pv.Time=1100;
                    Render("clear-drift",cam,pv);
                    pv.Time=0;
                    pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,75,96));
                    Render("clear-waves",cam,pv);
                    var forward = cam.transform.rotation;
                    cam.transform.rotation = Quaternion.Euler(-48,90,0);
                    Render("clear-waves-side",cam,pv);
                    cam.transform.rotation = Quaternion.Euler(-62,-90,0);
                    Render("clear-waves-backlit",cam,pv);
                    cam.transform.rotation = forward;
                    pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,277,92));
                    Render("clear-waves-west",cam,pv);
                    pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,196,65));
                    Render("clear-patches",cam,pv);
                    pv.WorldToBody=Matrix4x4.identity;
                    Render("clear-polar",cam,pv);
                    cam.transform.rotation=Quaternion.Euler(-30,35,0);
                    foreach (int elevation in new[] { 12, 4, -2 })
                    {
                        pv.SunDir=Quaternion.Euler(-elevation,66,0)*Vector3.forward;
                        sun.transform.rotation=Quaternion.LookRotation(-pv.SunDir);
                        pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,75,96));
                        Render("ice-sun-"+elevation,cam,pv);
                    }
                    pv.Volumes.Add(deck);
                    pv.SunOccluders.Add(deck.Flat);
                    foreach (int yaw in new[] { 243, 183, 54, 98, 141, 292 })
                    {
                        pv.SunDir=Quaternion.Euler(yaw<180 ? -28 : -7,66,0)*Vector3.forward;
                        sun.transform.rotation=Quaternion.LookRotation(-pv.SunDir);
                        pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,yaw,96));
                        Render("mixed-sky-"+yaw,cam,pv);
                    }
                    // Side light reveals the transition from cumulus bases
                    // to sunlit crowns without a lens flare in front of them.
                    cam.transform.rotation=Quaternion.Euler(-27,0,0);
                    pv.SunDir=Quaternion.Euler(-38,110,0)*Vector3.forward;
                    sun.transform.rotation=Quaternion.LookRotation(-pv.SunDir);
                    foreach (int yaw in new[] { 183, 243, 98, 63, 54, 112, 149, 269, 311, 335 })
                    {
                        pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,yaw,96));
                        Render("day-bank-"+yaw,cam,pv);
                    }
                    // Look along the cloud tops with the sun close to setting.
                    cam.transform.position = Vector3.up*5600;
                    cam.transform.rotation=Quaternion.Euler(8,15,0);
                    pv.CameraPosKm=Vector3.up*(medium.GroundRadius+5.6f);
                    pv.SunDir=Quaternion.Euler(-5,73,0)*Vector3.forward;
                    sun.transform.rotation=Quaternion.LookRotation(-pv.SunDir);
                    foreach (int yaw in new[] { 183, 243, 54 })
                    {
                        pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,yaw,96));
                        Render("cloud-top-"+yaw,cam,pv);
                    }
                    AtlasFlight(cam, pv, deck, ice);
                    cam.transform.position=Vector3.up*160;
                    deck.Release();
                    cam.transform.rotation=forward;
                    sun.transform.rotation=Quaternion.LookRotation(-light);
                }
                UnityEngine.Object.DestroyImmediate(map);
            }
            TestWeatherYear();
        }

        private static void AtlasFlight(Camera cam, PlanetView pv, VolumeCloudLayer deck, FlatCloudLayer ice)
        {
            bool rss = pv.Name == "Earth";
            var before = cam.transform.rotation;
            var origin = cam.transform.position;
            string world = pv.Name + "-";
            pv.SunDir = Quaternion.Euler(-34,100,0) * Vector3.forward;
            pv.WorldToBody = Matrix4x4.Rotate(Quaternion.Euler(0,rss ? 323 : 183,96));
            Action<float,float,float> point = (alt,pitch,yaw) =>
            {
                cam.transform.position = Vector3.up * (alt * 1000);
                cam.transform.rotation = Quaternion.Euler(pitch,yaw,0);
                pv.CameraPosKm = Vector3.up * (pv.RadiusKm + alt);
            };
            try
            {
                float altitude = rss ? 412 : 80;
                if (Environment.GetEnvironmentVariable("REATMO_TEST_ONLY")=="orbit-light")
                {
                    // The normal atlas shots use the display curve. Exercise the
                    // linear flight target too, using identical rays and UT.
                    var sun=pv.SunDir;
                    foreach (string scene in new[]{"day","dusk","zenith","scaled","night","ldr"})
                    {
                        bool scaled=scene=="scaled";
                        pv.UseMeshSurface=scaled;
                        pv.UnitsToKm=scaled ? 6f : 0.001f;
                        point(altitude,scene=="zenith" ? 82 : rss ? 36 : 43,0);
                        cam.transform.position=Vector3.up*(altitude/pv.UnitsToKm);
                        pv.SunDir=scene=="dusk" ? Quaternion.Euler(-4,92,0)*Vector3.forward :
                            scene=="night" ? -Vector3.up : sun;
                        Color32[] baseline=null;
                        string key=world+"orbit-"+scene;
                        string suffix=scene=="ldr" ? "-ldr" : "-hdr";
                        pv.FlightView=false;
                        Render(key+"-before"+suffix,cam,pv,capture:pixels=>baseline=pixels);
                        pv.FlightView=true;
                        Render(key+"-after"+suffix,cam,pv,capture:pixels=>
                        {
                            long lift=0;
                            for(int i=0;i<pixels.Length;i++) lift+=pixels[i].b-baseline[i].b;
                            Debug.Log($"[ReAtmoTest] {key} blue delta {(double)lift/pixels.Length:F2}");
                            if((scene=="ldr" || scene=="night") ? lift!=0 : lift<pixels.Length)
                                throw new Exception("Orbital lighting mismatch in "+key);
                        });
                    }
                    pv.FlightView=false;
                    pv.UseMeshSurface=false;
                    pv.UnitsToKm=0.001f;
                    pv.SunDir=sun;
                    return;
                }
                foreach (int pitch in new[] { 15, 36, 64, 90 })
                {
                    point(altitude,pitch,0);
                    Render(world+"orbit-"+pitch,cam,pv);
                }
                point(rss ? 15 : 8,26,0);
                Render(world+"overflight",cam,pv);
                for(int i=0;i<8;i++)
                {
                    point(altitude,36,0.046f*i);
                    Render(world+"pan-"+i,cam,pv);
                }
                // Look across a second field into low sunlight. This also
                // checks the image after a large camera rotation.
                pv.SunDir=Quaternion.Euler(-11,47,0)*Vector3.forward;
                point(altitude,32,5);
                Render(world+"orbit-dawn",cam,pv);
                point(rss ? 13.8f : 7.1f,21,3);
                Render(world+"top-dawn",cam,pv);
                pv.SunDir=Quaternion.Euler(-28,103,0)*Vector3.forward;
                foreach (int yaw in rss ? new[] {0,149,218,285} : new[] {98,112,269,311})
                {
                    pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,yaw,96));
                    point(rss ? 14 : 7,48,12);
                    Render(world+"summit-"+yaw,cam,pv);
                }
                if(!rss)
                {
                    pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,269,96));
                    point(6.25f,82,0);
                    pv.SunDir=-cam.transform.forward;
                    cam.fieldOfView=9;
                    Color32[] bare=null;
                    Render("aircraft-shadow-off",cam,pv,capture:pixels=>bare=pixels);
                    pv.AircraftShadowCount=3;
                    pv.AircraftShadowBounds=new Vector4(0,0,0,0.042f);
                    pv.AircraftShadowA[0]=new Vector4(0,0,-0.030f,0.004f);
                    pv.AircraftShadowB[0]=new Vector4(0,0,0.034f,0.003f);
                    for(int j=1;j<=2;j++)
                    {
                        pv.AircraftShadowA[j]=new Vector4(0,0,0.004f,0.006f);
                        pv.AircraftShadowB[j]=new Vector4(j==1 ? -0.032f : 0.032f,0,-0.011f,0.0018f);
                    }
                    Render("aircraft-shadow-on",cam,pv,capture:pixels=>
                    {
                        int darker=0;
                        for(int k=0;k<pixels.Length;k++)
                            if(bare[k].r-pixels[k].r>3) darker++;
                        Debug.Log("[ReAtmoTest] aircraft shadow pixels="+darker);
                        if(darker<100 || darker>pixels.Length/3)
                            throw new Exception("Aircraft shadow missing or not localized");
                    });
                    pv.AircraftShadowCount=0;
                    cam.fieldOfView=65;
                }
                pv.SunDir=Quaternion.Euler(-34,100,0)*Vector3.forward;
                pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,rss ? 323 : 183,96));
                // Cross the ice with the liquid volume still live. A separate
                // ice-only test below cannot catch a foreground handoff pop.
                pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,rss ? 75 : 217,96));
                Color32[] prior = null;
                foreach (int meters in new[] { -20, -1, 0, 1, 20 })
                {
                    point(ice.AltitudeKm+meters*0.001f,0,0);
                    Render(world+"decks-"+meters,cam,pv,capture: pixels =>
                    {
                        if (prior!=null && (meters==0 || meters==1))
                        {
                            int lo=pixels.Length*45/100, hi=pixels.Length*55/100;
                            long total=0;
                            for(int k=lo;k<hi;k++) total+=Math.Abs(pixels[k].r-prior[k].r);
                            double change=(double)total/(hi-lo);
                            Debug.Log("[ReAtmoTest] "+world+"decks horizon at "+meters+" m delta="+change);
                            if(change>3.0) throw new Exception(world+"ice discontinuity with volume clouds");
                        }
                        prior=pixels;
                    });
                }
                pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,rss ? 323 : 183,96));
                pv.Volumes.Clear();
                pv.SunOccluders.Remove(deck.Flat);
                pv.Clouds.Add(deck.Flat);
                point(pv.RadiusKm*1.56f,78,0);
                Render(world+"proxy",cam,pv);
                pv.Clouds.Remove(deck.Flat);
                // Inspect the same high cloudlets from inside and from
                // opposite sides without the lower deck occluding them.
                pv.WorldToBody = Matrix4x4.Rotate(Quaternion.Euler(0,rss ? 75 : 217,96));
                foreach (int offset in new[] { -120, -36, 0, 36, 120, 320, 2100, 6400 })
                {
                    float depth = offset*0.01f;
                    point(ice.AltitudeKm+depth*ice.ThicknessKm,
                        Mathf.Clamp(depth*19,-31,37),0);
                    Render(world+"ice-depth-"+offset,cam,pv);
                }
                // Exactly on the nominal ice sphere the near root is zero.
                // Compare against an empty sky at the same position.
                pv.WorldToBody = Matrix4x4.Rotate(Quaternion.Euler(0,rss ? 75 : 217,96));
                point(ice.AltitudeKm,0,0);
                pv.Clouds.Remove(ice);
                pv.SunOccluders.Remove(ice);
                Color32[] blank = null;
                Render(world+"cross-clear",cam,pv,capture: pixels => blank=pixels);
                pv.Clouds.Add(ice);
                pv.SunOccluders.Add(ice);
                foreach (int offset in new[] { -1,0,1 })
                {
                    point(ice.AltitudeKm+offset*0.02f,0,0);
                    Render(world+"cross-"+offset,cam,pv,capture: pixels =>
                    {
                        if (offset!=0) return;
                        int visible=0;
                        for(int k=0;k<pixels.Length;k++)
                            if(Math.Abs(pixels[k].r-blank[k].r)>1) visible++;
                        Debug.Log("[ReAtmoTest] "+world+"ice crossing pixels="+visible);
                        if(visible<pixels.Length*0.5) throw new Exception(world+"missing ice at shell crossing");
                    });
                }
            }
            finally
            {
                cam.transform.position=origin;
                cam.transform.rotation=before;
            }
        }

        static CityLighting cityTest;

        static void CityViews(Camera cam, Light sun)
        {
            // Every entry resolves to its root. Use two synthetic lit
            // districts. This fixture is independent of saved games and mods.
            const int tile=256;
            var pages=new Texture2D(12,3,TextureFormat.RGBA32,false,true);
            var atlas=new Texture2D(tile*2,tile*2,TextureFormat.RGBA32,false,true);
            var local=new Texture2D(CityLighting.Pixels,CityLighting.Pixels,TextureFormat.RGBA32,true,true);
            garbage.Add(pages); garbage.Add(atlas); garbage.Add(local);
            var directory=new Color32[36];
            for (int i=0;i<directory.Length;i++) directory[i]=new Color32(1,128,0,0);
            pages.SetPixels32(directory); pages.Apply(false);
            var values=new Color32[4*tile*tile];
            for (int y=0;y<tile;y++)
            for (int x=0;x<tile;x++)
            {
                float mix=Mathf.Exp(-0.012f*((x-129)*(x-129)+(y-129)*(y-129)));
                values[(y*2+1)*tile+x]=new Color32((byte)(190*mix),0,0,255);
            }
            atlas.SetPixels32(values); atlas.Apply(false);
            var lamps=new Color32[CityLighting.Pixels*CityLighting.Pixels];
            CityLighting.AddDistrict(lamps,1.4f,-3,2.4f,420,700);
            CityLighting.AddDistrict(lamps,-1,-1,2.4f,280,260);
            local.SetPixels32(lamps); local.Apply();
            cityTest=new CityLighting { Pages=pages,Atlas=atlas,Grid=new Vector4(tile,0,0.5f/tile,2),
                Tint=new Vector4(0.9f,0.774f,0.558f,1) };
            // Optionally check the installed shader interface without booting the game.
            string file=System.Environment.GetEnvironmentVariable("REATMO_TEST_MIRAGE");
            if (!string.IsNullOrEmpty(file))
            {
                var bundle=AssetBundle.LoadFromFile(file);
                if (!bundle) throw new Exception("Mirage test asset bundle unavailable");
                try
                {
                    Shader scaled=Array.Find(bundle.LoadAllAssets<Shader>(),shader=>shader.name=="Mirage/Scaled");
                    if (!scaled) throw new Exception("Missing Mirage/Scaled");
                    var mat=new Material(scaled);
                    try
                    {
                        mat.SetTexture("_VTPageTable",pages);
                        mat.SetTexture("_EmissiveTileAtlas",atlas);
                        mat.SetFloat("_HasEmissiveVT",1);
                        mat.SetFloat("_VTTileSize",tile);
                        mat.SetFloat("_VTTileBorder",0);
                        mat.SetFloat("_EmissiveMaxLevel",1);
                        mat.SetColor("_EmissiveColor",new Color(0.9f,0.774f,0.558f));
                        mat.SetFloat("_EmissiveLightMode",0);
                        if (cityTest.SetMirage(mat)) throw new Exception("Accepted a lava material");
                        mat.SetFloat("_EmissiveLightMode",-1);
                        if (!cityTest.SetMirage(mat)) throw new Exception("Missing Mirage bindings");
                        Debug.Log("[ReAtmoTest] Mirage material bindings passed");
                    }
                    finally { UnityEngine.Object.DestroyImmediate(mat); }
                }
                finally { bundle.Unload(true); }
            }
            cityTest.Districts=local;
            cityTest.DistrictGain=1;
            var rotation=Matrix4x4.Rotate(Quaternion.Euler(0,183,88));
            cityTest.East=rotation.MultiplyVector(Vector3.right);
            cityTest.North=rotation.MultiplyVector(Vector3.back);
            try
            {
                foreach (string scene in new[]{"night","flat","day","clear"})
                {
                    volumetric=scene!="flat";
                    bool noChange=scene=="day" || scene=="clear";
                    Color32[] baseline=null;
                    foreach (string mode in new[]{"off","mirage","recity","both"})
                    {
                        string name="city-"+scene+"-"+mode+"-hdr";
                        Ground(name,"city-",cam,sun,1250,24,30,scene=="day" ? 38 : -32,60,
                            true,scene!="clear",capture:pixels=>
                            {
                                if (mode=="off") { baseline=pixels; return; }
                                int count=0, peak=0;
                                for (int j=0;j<pixels.Length;j++)
                                {
                                    int diff=(int)pixels[j].r-baseline[j].r;
                                    if (diff>2) count++;
                                    peak=Mathf.Max(peak,Mathf.Abs(diff));
                                }
                                Debug.Log("[ReAtmoTest] "+name+" lit pixels="+count+" peak="+peak);
                                if (noChange ? peak>1 : count<50) throw new Exception("City lighting check failed "+name);
                            });
                    }
                }
            }
            finally { volumetric=true; cityTest=default(CityLighting); }
        }

        private static void GroundViews(string only)
        {
            GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            garbage.Add(ground);
            ground.transform.localScale = Vector3.one * 60000f;
            var groundMat = new Material(Shader.Find("Standard"));
            garbage.Add(groundMat);
            groundMat.color = new Color(0.22f, 0.36f, 0.16f);
            groundMat.SetFloat("_Glossiness", 0f);
            ground.GetComponent<Renderer>().sharedMaterial = groundMat;

            var rockMat = new Material(Shader.Find("Standard"));
            garbage.Add(rockMat);
            rockMat.color = new Color(0.45f, 0.40f, 0.36f);
            rockMat.SetFloat("_Glossiness", 0f);

            // "Mountains" at growing distances to show aerial perspective.
            var rocks = new List<GameObject>();
            float[] dist = { 800f, 4000f, 12000f, 30000f, 70000f, 140000f };
            for (int i = 0; i < dist.Length; i++)
            {
                GameObject rock = GameObject.CreatePrimitive(PrimitiveType.Cube);
                garbage.Add(rock);
                rocks.Add(rock);
                float size = dist[i] * 0.18f;
                rock.transform.position = new Vector3((i - 2.5f) * dist[i] * 0.22f, size * 0.3f, dist[i]);
                rock.transform.localScale = new Vector3(size, size * 0.8f, size);
                rock.transform.rotation = Quaternion.Euler(0f, 30f * i, 0f);
                rock.GetComponent<Renderer>().sharedMaterial = rockMat;
            }

            Light sun = NewLight();
            Camera cam = NewCamera(0.3f, 750000f);
            cam.depthTextureMode = DepthTextureMode.Depth;

            // name, altitude m, pitch (up positive), sun azimuth, sun elevation, clouds
            Ground("ground-noon", only, cam, sun, 100f, 6f, 120f, 55f, 60f, true, true);
            Ground("ground-noon-noclouds", only, cam, sun, 100f, 6f, 120f, 55f, 60f, true, false);
            Ground("ground-stock", only, cam, sun, 100f, 6f, 120f, 55f, 60f, false, false);
            Ground("ground-sunset", only, cam, sun, 100f, 8f, 5f, 2.5f, 60f, true, true);
            Ground("ground-twilight", only, cam, sun, 100f, 10f, 5f, -4f, 60f, true, false);
            Ground("ground-zenith", only, cam, sun, 100f, 60f, 90f, 35f, 90f, true, true);
            Ground("air-12km", only, cam, sun, 12000f, -12f, 60f, 35f, 60f, true, true);
            Ground("air-40km", only, cam, sun, 40000f, -20f, 140f, 25f, 60f, true, true);
            Ground("sun-day", only, cam, sun, 100f, 18f, 12f, 28f, 60f, true, false);
            Ground("sun-day-clouds", only, cam, sun, 100f, 18f, 12f, 28f, 60f, true, true);
            Ground("sun-review-upper-right", only, cam, sun, 2000, 0, 38, 22, 60, true, false);
            Ground("sun-review-upper-left", only, cam, sun, 2000, 0, -38, 22, 60, true, false);
            Ground("sun-review-offscreen", only, cam, sun, 2000, 5, 49, 18, 60, true, false);
            Ground("sun-review-eclipsed", only, cam, sun, 100f, 3, 12, -4f, 60f, true, false);
            Ground("sun-low", only, cam, sun, 100f, 6f, -8f, 7f, 60f, true, false);
            Ground("sun-set", only, cam, sun, 100f, 6f, -36f, 1.2f, 60f, true, false);
            Ground("sun-set-clouds", only, cam, sun, 100f, 10f, -36f, 3f, 60f, true, true);
            Ground("sun-behind-rock", only, cam, sun, 100f, 6f, -5.4f, 4.6f, 60f, true, false);
            Ground("sun-air-12km", only, cam, sun, 12000f, -4f, 14f, 3f, 60f, true, true);

            volumetric = true;
            Ground("vol-ground-noon", only, cam, sun, 100f, 14f, 120f, 55f, 60f, true, true);
            Ground("vol-ground-up", only, cam, sun, 100f, 55f, 90f, 40f, 75f, true, true);
            Ground("vol-ground-sun", only, cam, sun, 100f, 20f, 12f, 30f, 60f, true, true);
            Ground("vol-ground-sunset", only, cam, sun, 100f, 12f, -36f, 2.5f, 60f, true, true);
            Ground("vol-ground-dusk", only, cam, sun, 100f, 14f, -36f, -2.5f, 60f, true, true);
            Ground("vol-in-cloud", only, cam, sun, 2600f, 2f, 70f, 40f, 60f, true, true);
            Ground("vol-above", only, cam, sun, 7000f, -14f, 60f, 35f, 60f, true, true);
            Ground("vol-above-sunset", only, cam, sun, 7000f, -8f, -30f, 3f, 60f, true, true);
            Ground("vol-high", only, cam, sun, 40000f, -28f, 140f, 30f, 60f, true, true);
            GameObject post=GameObject.CreatePrimitive(PrimitiveType.Cube);
            garbage.Add(post);
            post.transform.position=new Vector3(0,6,32);
            post.transform.localScale=new Vector3(17,12,4);
            var postMaterial=new Material(Shader.Find("Standard"));
            garbage.Add(postMaterial);
            postMaterial.color=Color.red;
            post.GetComponent<Renderer>().sharedMaterial=postMaterial;
            Ground("local-jetty",only,cam,sun,5,-5,135,35,62,true,true);
            Ground("local-pools", only, cam, sun, 8, -8, -42, 19, 64, true, true);
            Ground("local-dry", only, cam, sun, 8, -8, -42, 19, 64, true, true);
            Ground("local-showers",only,cam,sun,8,-8,-42,19,64,true,true);
            Ground("local-jetwind",only,cam,sun,8,-8,-42,19,64,true,true);
            Ground("local-wash",only,cam,sun,5,-10,-42,19,64,true,true);
            Ground("plan-storm-bake",only,cam,sun,210,6,-52,21,65,true,true);
            if(string.IsNullOrEmpty(only) || only.StartsWith("snow-"))
            {
                snowField=new StormField();
                try
                {
                    foreach(string stage in new[]{"start","cold","melt"})
                        Ground("snow-bake-"+stage,"",cam,sun,210,6,-52,21,65,true,true);
                }
                finally { snowField.Clear();snowField=null; }
                post.SetActive(false);
                foreach(string stage in new[]{"clear","fall","settled","parallax"})
                    Ground("snow-"+stage,only,cam,sun,10,-13,-52,32,65,true,true);
                Ground("snow-close",only,cam,sun,2.2f,-28,-52,32,58,true,true);
                Ground("snow-thaw",only,cam,sun,5,-23,-54,20,58,true,false);
                Ground("snow-sunlit",only,cam,sun,2.2f,-28,-52,32,58,true,false);
                if (only=="snow-")
                {
                    // Reuse one irregular mesh and fixed sun for snow-line comparisons.
                    foreach (var rock in rocks) rock.SetActive(false);
                    var ridge=new GameObject("Snow test ridge");
                    garbage.Add(ridge);
                    var mesh=new Mesh();
                    garbage.Add(mesh);
                    mesh.indexFormat=IndexFormat.UInt32;
                    const int n=481;
                    var pos=new Vector3[n*n];
                    var triangles=new int[(n-1)*(n-1)*6];
                    for(int j=0;j<n;j++)
                    for(int i=0;i<n;i++)
                    {
                        float x=(i-240)*5f, z=j*4.5f;
                        float height=0,amp=214;
                        for(float pitch=550;pitch>9;pitch*=0.49f)
                        {
                            height+=amp*(1-Mathf.Abs(2*Mathf.PerlinNoise(x/pitch+12.4f,z/pitch+6.21f)-1));
                            amp*=0.394f;
                        }
                        height+=130*Mathf.Sin(x*0.004f+z*0.002f);
                        int k=i+j*n;
                        pos[k]=new Vector3(x,Mathf.Max(1,height+z*0.22f-99),z+200);
                        if(i==n-1 || j==n-1) continue;
                        int t=(i+j*(n-1))*6;
                        triangles[t]=k;triangles[t+1]=k+n;triangles[t+2]=k+1;
                        triangles[t+3]=k+1;triangles[t+4]=k+n;triangles[t+5]=k+n+1;
                    }
                    mesh.vertices=pos; mesh.triangles=triangles; mesh.RecalculateNormals();
                    ridge.AddComponent<MeshFilter>().sharedMesh=mesh;
                    ridge.AddComponent<MeshRenderer>().sharedMaterial=rockMat;
                    foreach (var type in new[]{"bare","patch","winter"})
                        Ground("snow-ridge-"+type,only,cam,sun,625,-16,-69,32,53,true,false);
                    ridge.SetActive(false);
                    foreach (var rock in rocks) rock.SetActive(true);
                }
                post.SetActive(true);
            }
            Ground("plan-rain-curtain",only,cam,sun,30,5,-30,18,63,true,true);
            Ground("plan-rainbow",only,cam,sun,5,6,180,27,68,true,true);
            Ground("plan-mirage",only,cam,sun,2,0,-55,22,58,true,true);
            Ground("plan-shock",only,cam,sun,9,1,-45,27,60,true,true);
            Ground("plan-sea-waves",only,cam,sun,2,-4,22,4,57,true,true);
            Ground("plan-sea-waves-aerial",only,cam,sun,64,-39,-23,35,65,true,false);
            ground.transform.position=Vector3.down*20;
            Ground("plan-sea-waves-grazing-a",only,cam,sun,115,-7,12,9,57,true,false);
            Ground("plan-sea-waves-grazing-b",only,cam,sun,115,-7,12,9,57,true,false);
            ground.SetActive(false);
            Ground("plan-sea-waves-high",only,cam,sun,30000,-22,0,22,60,true,false);
            ground.SetActive(true);
            post.SetActive(false);
            Ground("plan-air-wash",only,cam,sun,9,-13,11,36,58,true,true);
            Ground("plan-ship-foam",only,cam,sun,17,-15,11,36,58,true,true);
            Ground("plan-ship-control",only,cam,sun,17,-15,11,36,58,true,true);
            Ground("plan-ship-ultra",only,cam,sun,17,-15,11,36,58,true,true);
            Ground("plan-ship-extreme",only,cam,sun,17,-15,11,36,58,true,true);
            ground.transform.position=Vector3.zero;
            post.SetActive(false);
            foreach (GameObject rock in rocks) rock.SetActive(false);
            Ground("vol-ground-noon-no-rocks", only, cam, sun, 100f, 14f, 120f, 55f, 60f, true, true);
            Ground("vol-standalone", only, cam, sun, 100f, 14f, 120f, 55f, 60f, false, true);
            {
                SetupWeather();
                volumeLayer.Flat.SurfaceColor = PlanetTexture();
                if (only=="city-") { CityViews(cam,sun); return; }
                if (only=="highlights-" || only=="highlights-boosted-")
                {
                    foreach (string tag in only=="highlights-" ? new[]{"hdr","ldr"} : new[]{"hdr"})
                    {
                        Ground(only+"top-"+tag,only,cam,sun,9200,-52,123,64,64,true,true);
                        Ground(only+"side-"+tag,only,cam,sun,3300,12,16,18,55,true,true);
                        Ground(only+"clear-"+tag,only,cam,sun,3300,12,16,18,55,true,false);
                    }
                    return;
                }
                if (only=="cost-" || only=="edge-" || only=="native-" || only=="capture-")
                {
                    try
                    {
                        if (only=="capture-")
                        {
                            foreach (string angle in new[]{"below","grazing"})
                            {
                                bool low=angle=="below";
                                history.Release();
                                Ground("capture-"+angle+"-hdr",only,cam,sun,low?1250:2850,
                                    low?24:2,low?30:9,low?38:5,low?60:58,true,true);
                            }
                        }
                        else if (only=="native-")
                        {
                            foreach (string angle in new[]{"below","grazing"})
                            foreach (string mode in new[]{"sky","full","max","16","32","64","moving"})
                            {
                                bool low=angle=="below";
                                history.Release();
                                Ground("native-"+angle+"-"+mode+"-hdr",only,cam,sun,low?1250:2850,
                                    low?24:2,low?30:9,low?38:5,low?60:58,true,mode!="sky");
                            }
                        }
                        else if (only=="cost-")
                        {
                            foreach (string angle in new[]{"below","grazing"})
                            foreach (string mode in new[]{"sky","auto","eco","balanced","fast","minimum","third","quarter","light","steps","shafts","detail","near","shadow","taa"})
                            {
                                bool low=angle=="below";
                                history.Release();
                                Ground("cost-"+angle+"-"+mode+"-hdr",only,cam,sun,low?1250:2850,
                                    low?24:2, low?30:9, low?38:5, low?60:58,true,mode!="sky");
                            }
                        }
                        else
                        {
                            foreach (string motion in new[]{"still","pan"})
                            {
                                history.Release();
                                for(int i=0;i<12;i++)
                                    Ground("edge-"+motion+"-"+i.ToString("00")+"-hdr",only,cam,sun,
                                        1250,24+(motion=="pan" ? i*0.04f : 0),30,38,60,true,true);
                            }
                        }
                    }
                    finally { history.Release(); }
                    return;
                }
                Ground("runtime-cloud-top", only, cam, sun, 6800, -48, 80, 28, 60, true, true);
                Ground("runtime-cloud-grazing", only, cam, sun, 2850, 2, 9, 5, 58, true, true);
                Ground("runtime-cloud-pressure", only, cam, sun, 2850, 2, 9, 5, 58, true, true);
                Ground("runtime-cloud-pressure-preview", only, cam, sun, 2850, 2, 9, 5, 58, true, true);
                // The 600 km test plane has a visible straight edge at grazing angles.
                ground.SetActive(false);
                Ground("runtime-cloud-grazing-sky", only, cam, sun, 2850, 2, 9, 5, 58, true, true);
                ground.SetActive(true);
                Ground("runtime-cloud-below", only, cam, sun, 1250, 24, 30, 38, 60, true, true);
                Ground("climate-kerbin-16k", only, cam, sun, 6800, -17, 80, 28, 60, true, true);
                Ground("climate-kerbin-32k", only, cam, sun, 6800, -17, 80, 28, 60, true, true);
                Ground("climate-kerbin", only, cam, sun, 6800, -17, 80, 28, 60, true, true);
                // At orbital altitude the upper layer is nearer the camera.
                // Keep both layers visible; only switch off the upper caster.
                Ground("local-dual-orbit-control",only,cam,sun,78000,-66,105,31,54,true,true);
                Ground("local-dual-orbit-shadow",only,cam,sun,78000,-66,105,31,54,true,true);
                TestCloudForms(only,cam,sun);
                TestAurora(only,cam,sun);
                for (int k = 0; k < 8; k++)
                    Ground("vol-weather-" + k, only, cam, sun, 160f, 18f, -72f, 32f, 68f, true, true);
                drawFlare = false;
                if(SunFlarePass.LocalSunlight(600,600,-0.021,0.019)!=0 ||
                   Mathf.Abs(SunFlarePass.LocalSunlight(600,600,0,0.019)-0.5f)>0.01f ||
                   SunFlarePass.LocalSunlight(600,600,0.021,0.019)!=1 ||
                   SunFlarePass.LocalSunlight(620,600,-0.12,0.019)!=1 ||
                   SunFlarePass.LocalSunlight(620,600,-0.28,0.019)!=0)
                    throw new Exception("Solar horizon or horizon dip");
                foreach(int alt in new[]{4,85,280,1100,1860,3600,8200,18000})
                    Ground("rimcheck-"+alt,only,cam,sun,alt,alt>4000?-10:1,45,-1.6f,33,true,true);
                Ground("rimcheck-day",only,cam,sun,135,4,-33,24,54,true,true);
                Ground("rimcheck-up",only,cam,sun,180,23,92,15,38,true,true);
                Ground("rimcheck-cloud",only,cam,sun,7100,-19,72,12,40,true,true);
                Ground("rimcheck-night",only,cam,sun,25,0,0,-7,29,true,true);
                // Static field, camera and vessel climb together. Near the zenith
                // the same ray must continue to sample the same column.
                for(int j=0;j<9;j++)
                    Ground("fix-ascent-"+j,only,cam,sun,190+j*31,90,-63,22,20,true,true);
                // Frozen UT. Both camera and aircraft move 12 m per sample.
                // A fixed-pivot pass from exactly the same camera isolates
                // march-phase changes from true parallax and weather motion.
                foreach(int altitude in new[]{1800,3100})
                foreach(string mode in new[]{"moving","fixed"})
                {
                    volumeLayer.Release();
                    for(int j=0;j<10;j++)
                        Ground("flight-"+mode+"-"+altitude+"-"+j,only,cam,sun,altitude,0,75,18,50,true,true,j*12);
                }
                foreach(int h in new[]{1800,2700,4700,6100,12000,18000,27000,44000})
                    Ground("fix-deck-"+h,only,cam,sun,h,h>6000?-12:0,75,6,50,true,true);
                Ground("fix-dusk",only,cam,sun,15500,-8,12,0,49,true,true);
                Ground("fix-twilight",only,cam,sun,23000,-12,55,-3,45,true,true);
                ground.transform.position=Vector3.down*9;
                post.SetActive(true);
                var oldPosition=post.transform.position;
                var oldScale=post.transform.localScale;
                postMaterial.EnableKeyword("_EMISSION");
                postMaterial.SetColor("_EmissionColor",new Color(0.66f,0.045f,0.013f));
                post.transform.position=new Vector3(0,-2,12);
                post.transform.localScale=new Vector3(2,11,2);
                for(int q=0;q<5;q++)
                {
                    var tank=new ShallowWater(q);
                    int n=tank.Size, mid=n/2;
                    tank.Downwash(new Vector2(mid,mid),Vector2.up,5,1);
                    if(tank.Height(mid,mid)>-0.4f || tank.Height(mid+(int)(4/tank.Cell),mid)<=0)
                        throw new Exception("Missing downwash trough or crest "+q);
                    float peak=0;
                    for(int tick=0;tick<Math.Round(3/tank.StepSeconds);tick++)
                    {
                        tank.Step(9.81f);
                        peak=Mathf.Max(peak,Mathf.Abs(tank.Height(mid+Mathf.RoundToInt(7/tank.Cell),mid)));
                    }
                    if(float.IsNaN(peak) || peak<0.005f || peak>0.6f) throw new Exception("Water propagation "+peak);
                    Debug.Log("[ReAtmoTest] water grid "+n+" @ "+Math.Round(1/tank.StepSeconds)+" Hz: 7 m peak="+peak);
                }
                float previousResponse=0;
                var trail=new WaterTrail(1);
                for(int range=0;range<3;range++)
                {
                    var tank=new ShallowWater(1,range,range);
                    trail.Configure(1,range);
                    float span=1<<range;
                    if(tank.Span!=48*span || trail.Span!=256*span)
                        throw new Exception("Unexpected water area");
                    int mid=tank.Size/2;
                    tank.Footprint(new Vector2(mid,mid),Vector2.up,4,1,0.21f);
                    float response=-tank.Height(mid,mid);
                    if(response<=previousResponse) throw new Exception("Water response did not increase");
                    previousResponse=response;
                }
                var fluid=new ShallowWater();
                fluid.Downwash(new Vector2(24,24),Vector2.up,5,1);
                if(fluid.Height(24,24)>-0.20f || fluid.Height(29,24)!=0)
                    throw new Exception("Downwash pressure footprint");
                fluid.Shift(48,48);
                fluid.Displace(24,24,0.35f);
                fluid.Shift(1,0);
                if(fluid.Height(23,24)>-0.34f) throw new Exception("Wave shifted with the eye");
                for(int tick=0;tick<9;tick++) fluid.Step(9.81f);
                if(Mathf.Abs(fluid.Height(25,24))<0.0005f) throw new Exception("No fluid propagation");
                var map=new Texture2D(ShallowWater.Side,ShallowWater.Side,TextureFormat.RGBA32,false,true);
                var pixels=new Color32[ShallowWater.Side*ShallowWater.Side];
                fluid.Encode(pixels);
                map.SetPixels32(pixels); map.Apply(false);
                testFluid=map;
                Ground("fix-water-fluid",only,cam,sun,4,-20,-35,48,57,true,true);
                testFluid=null;
                UnityEngine.Object.DestroyImmediate(map);
                for(int tick=0;tick<240;tick++) fluid.Step(9.81f);
                float peakHeight=0;
                for(int x=1;x<47;x++) for(int y=1;y<47;y++)
                    peakHeight=Mathf.Max(peakHeight,Mathf.Abs(fluid.Height(x,y)));
                if(!(peakHeight<0.006f)) throw new Exception("Fluid failed to settle");
                Debug.Log("[ReAtmoTest] shallow water residual m="+peakHeight);
                Ground("fix-water-clear",only,cam,sun,4,-20,-35,48,57,true,true);
                Ground("fix-water-pitch",only,cam,sun,4,-6,-35,48,57,true,true);
                Ground("fix-water-side",only,cam,sun,1.2f,-4,-35,48,57,true,true);
                Ground("fix-water-edge",only,cam,sun,0.14f,0,-35,48,57,true,true);
                Ground("fix-water-below",only,cam,sun,-4,13,-35,48,75,true,true);
                Ground("fix-water-window",only,cam,sun,-8,64,-35,48,96,true,true);
                Ground("fix-water-floor",only,cam,sun,-3,-20,5,45,70,true,true);
                Ground("rimcheck-coast",only,cam,sun,4,-3,-15,0.5f,49,true,true);
                Ground("rimcheck-shock",only,cam,sun,2,0,3,20,58,true,true);
                postMaterial.DisableKeyword("_EMISSION");
                post.transform.position=oldPosition;
                post.transform.localScale=oldScale;
                post.SetActive(false);
                ground.transform.position=Vector3.zero;
                if (string.IsNullOrEmpty(only) || only == "zoom-")
                {
                    // Same weather and lighting, isolate lens zoom from moving along the view ray.
                    foreach (bool dolly in new[]{false,true})
                    {
                        try
                        {
                            float darkest=255f, lightest=0f;
                            for (int j=0;j<=6;j++)
                            {
                                float fov = dolly ? 30 : 50*Mathf.Pow(0.79f,j);
                                float travel = dolly ? 165*j : 0;
                                string key = "zoom-"+(dolly?"move":"lens")+j;
                                Ground(key,only,cam,sun,7400,-29,72,21,fov,true,true,travel);
                                if (history.Reused!=(j>0)) throw new Exception("Zoom history "+key);
                                Ground(key+"-raw",only,cam,sun,7400,-29,72,21,fov,true,true,travel);
                                darkest=Mathf.Min(darkest,zoomCentre);
                                lightest=Mathf.Max(lightest,zoomCentre);
                            }
                            Debug.Log("[ReAtmoTest] zoom "+(dolly?"move":"lens")+" centre range /255="+(lightest-darkest).ToString("F2"));
                        }
                        finally { history.Release(); }
                    }
                    Ground("zoom-low-raw",only,cam,sun,7400,-29,72,5,44,true,true);
                    Ground("zoom-rim-raw",only,cam,sun,160,28,24,34,52,true,true);
                    Ground("zoom-base-raw",only,cam,sun,160,28,99,42,52,true,true);
                    Ground("zoom-inside-raw",only,cam,sun,2360,3,106,37,45,true,true);
                    Ground("zoom-tangent-raw",only,cam,sun,8500,-8,96,37,23,true,true);
                    Ground("zoom-orbit-wide-raw",only,cam,sun,78000,-66,105,31,54,true,true);
                    Ground("zoom-orbit-tight-raw",only,cam,sun,78000,-66,105,31,14,true,true);
                }
                if (string.IsNullOrEmpty(only) || only == "vol-temporal")
                {
                    try
                    {
                        for (int j=0;j<5;j++)
                        {
                            Ground("vol-temporal-"+j, only, cam, sun, 160f, j==4 ? 62 : 18+j*0.08f, -72f,32f,68f-j*6f,true,true);
                            if (history.Bytes<=0 || history.Reused!=(j>0 && j<4)) throw new Exception("Cloud history transition "+j);
                        }
                        if(volumeLayer.LocalTile==null || volumeLayer.LocalTile.width!=2048)
                            throw new Exception("16K local tile absent");
                        Debug.Log("[ReAtmoTest] history during zoom and cut OK, bytes="+history.Bytes);
                        if(history.Begin(null,null,null,1920,1080,null) || history.Bytes!=0)
                            throw new Exception("Cloud history memory cap");
                        Debug.Log("[ReAtmoTest] history memory cap OK");
                    }
                    finally { history.Release(); }
                    if (history.Bytes!=0) throw new Exception("history not released");
                    var grid = new TunnelGrid();
                    grid.Clear();
                    grid.Obstacle(30,20,16,5,0.08f);
                    var flowTimer=System.Diagnostics.Stopwatch.StartNew();
                    for(int j=0;j<150;j++) grid.Step();
                    double cpuMs=flowTimer.Elapsed.TotalMilliseconds;
                    for(int y=1;y<TunnelGrid.Height-1;y++) for(int x=1;x<TunnelGrid.Width-1;x++)
                    {
                        float u=grid.SpeedAt(x,y);
                        if(float.IsNaN(u)||float.IsInfinity(u)) throw new Exception("Tunnel unstable");
                    }
                    var probes=new[]{new Vector2(19.3f,20),new Vector2(41,20),new Vector2(31.6f,24.5f),new Vector2(30,20)};
                    if(!(grid.Probe(41,20).x<0.95f && grid.Probe(19.3f,20).z>0)) throw new Exception("Tunnel pressure/wake");
                    if(GpuTunnel.Supported)
                    {
                        var cs=AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/ReAtmo/Shaders/Airflow.compute");
                        using(var gpuGrid=new GpuTunnel(cs))
                        {
                            gpuGrid.Reset(grid,probes,false);
                            gpuGrid.Advance(3,false);
                            gpuGrid.Reset(grid,probes,true);
                            gpuGrid.Advance(147,false);
                            AsyncGPUReadback.WaitAllRequests();
                            if(gpuGrid.ReadySteps!=0) throw new Exception("Stale flow readback");
                            gpuGrid.Advance(3,true);
                            AsyncGPUReadback.WaitAllRequests();
                            if(gpuGrid.Failed || gpuGrid.ReadySteps!=150) throw new Exception("GPU flow readback");
                            float error=0;
                            for(int j=0;j<probes.Length;j++)
                                error=Mathf.Max(error,Vector3.Distance(grid.Probe(probes[j].x,probes[j].y),gpuGrid.Flow[j]));
                            if(!(error<0.005f)) throw new Exception("GPU/CPU probe error "+error);
                            Debug.Log("[ReAtmoTest] GPU flow OK max error="+error+" wake="+gpuGrid.Flow[1]);
                            flowTimer.Restart();
                            gpuGrid.Advance(150,false);
                            AsyncGPUReadback.WaitAllRequests();
                            if(gpuGrid.ReadySteps!=300) throw new Exception("GPU flow did not progress");
                            Debug.Log("[ReAtmoTest] bench flow batch 150 steps ms CPU="+cpuMs.ToString("F2")+
                                " GPU inc. one readback="+flowTimer.Elapsed.TotalMilliseconds.ToString("F2"));
                        }
                    }
                    var exposure=new ExposureGrid();
                    exposure.Begin(2,2);
                    exposure.Project(0,Vector3.zero,Vector3.one);
                    exposure.Project(1,Vector3.forward,Vector3.one);
                    if(exposure.Fraction(0)!=0 || exposure.Fraction(1)!=1) throw new Exception("Exposure depth");
                    exposure.Begin(1,2); exposure.Project(0,Vector3.zero,Vector3.one);
                    if(exposure.Fraction(0)!=1) throw new Exception("Exposure reuse");
                    Vector3 velocity=new Vector3(0,-5,55);
                    var load=AirLoads.Evaluate(velocity,1.225f,340,1,1,Vector3.up,6,0);
                    var fast=AirLoads.Evaluate(2*velocity,1.225f,680,1,1,Vector3.up,6,0);
                    if(!(load.y>0 && Vector3.Dot(load,velocity)<0 && (fast-4*load).magnitude<1e-4f))
                        throw new Exception("Lift, drag or dynamic pressure");
                    Vector3 crosswind = Vector3.right * 12;
                    Vector3 delta = AirLoads.Evaluate(velocity-crosswind,1.225f,340,1,1,Vector3.up,6,0)-load;
                    Vector3 correction = AirLoads.LimitWindDelta(delta,crosswind,0.02f,0.02f);
                    if (correction.x <= 0 || correction.magnitude > 0.12001f ||
                        AirLoads.LimitWindDelta(delta,Vector3.zero,1,0.02f) != Vector3.zero)
                        throw new Exception("Stock crosswind direction, bound or calm");
                    Debug.Log("[ReAtmoTest] stock wind correction OK");
                    WindField.Enabled=false;
                    var breeze=WindField.Sample(Vector3.up,Vector3.forward,Vector3.right,200,12,1000,100,100);
                    WindField.Enabled=true;
                    if (breeze!=Vector3.zero || !(WindField.Sample(Vector3.up,Vector3.forward,Vector3.right,200,12,1000,100,100).magnitude>1))
                        throw new Exception("Wind toggle");
                    var jet=new ExhaustJet(Vector3.zero,Vector3.down,100,1.225f,Vector3.up,12);
                    var core=jet.Sample(Vector3.down*3,Vector3.up);
                    var edge=jet.Sample(Vector3.down*3+Vector3.right,Vector3.up);
                    var wash=jet.Sample(Vector3.down*12+Vector3.right*3,Vector3.up);
                    if(!(core.y<edge.y && edge.y<0 && wash.x>0 && jet.Sample(Vector3.up,Vector3.up)==Vector3.zero &&
                        jet.Sample(Vector3.down*60,Vector3.up)==Vector3.zero && jet.Speed(20)<jet.Speed(5)))
                        throw new Exception("Jet direction, falloff or ground wash");
                    Debug.Log("[ReAtmoTest] tunnel and wind OK, jet="+core+" wash="+wash);
                }
                if(string.IsNullOrEmpty(only) || only=="perf-")
                {
                    try
                    {
                        foreach(string id in new[]{"sky","quality","half","warm","taa","low"})
                            Ground("perf-"+id,only,cam,sun,160,18,-72,32,68,true,id!="sky");
                    }
                    finally {history.Release();}
                }
                foreach(string view in new[]{"clear","rain","storm","snow","sea","terrain","dual","dual-shadow"})
                    Ground("local-"+view,only,cam,sun,view=="sea"?12:125,view=="sea"?-12:4,view=="sea"?8:-42,19,64,true,true);
                for(int i=0;i<3;i++)
                {
                    Ground("vol-wake-control-"+i,only,cam,sun,2100+620*i,0,-38,38,61,true,true);
                    Ground("vol-wake-active-"+i,only,cam,sun,2100+620*i,0,-38,38,61,true,true);
                }
                float shafts = volumeLayer.Shafts;
                volumeLayer.Shafts = 0;
                Ground("beam-control", only, cam, sun, 120f, 11f, 26f, 18f, 56f, true, true);
                volumeLayer.Shafts = shafts;
                Ground("beam-sun", only, cam, sun, 120f, 11f, 26f, 18f, 56f, true, true);
                for (int j = 0; j < 7; j++)
                    Ground("beam-gap-" + j, only, cam, sun, 90f, 12f, -12f, 22f, 60f, true, true);
                Ground("beam-side", only, cam, sun, 120f, 11f, 43f, 26f, 56f, true, true);
                drawFlare = true;
                ground.SetActive(false);
                Ground("local-blue", only, cam, sun, 7,-2,-87,45,58,true,true);
                Ground("horizon-water",only,cam,sun,32,-7,22,3,32,true,true);
                for (int j=0;j<6;j++)
                    Ground("horizon-bank-"+j,only,cam,sun,120,4,67,3,14,true,true);
                for (int j=0;j<6;j++)
                    Ground("horizon-rise-"+j,only,cam,sun,850+j*320,2,67,3,14,true,true);
                Ground("local-sunset", only, cam, sun, 8,6,-9,2,49,true,true);
                Ground("local-clearwater",only,cam,sun,16,-27,37,51,61,true,true);
                Ground("local-calm", only, cam, sun, 7,-2,-87,45,58,true,true);
                ground.SetActive(true);
                Ground("vol-map-horizon", only, cam, sun, 100f, 7f, 105f, 36f, 60f, true, true);
                Ground("vol-map-side", only, cam, sun, 3380f, -4f, -48f, 27f, 45f, true, true);
                Ground("vol-map-wisps", only, cam, sun, 1450f, 8f, 45f, 20f, 36f, true, true);
                // Hold the camera still for isolation tests of the two edge effects.
                float wisps = volumeLayer.Wisps;
                volumeLayer.Wisps = 0f;
                Ground("vol-map-fringe-control", only, cam, sun, 340f, 47f, -76f, 31f, 44f, true, true);
                volumeLayer.Wisps = wisps;
                Ground("vol-map-fringe", only, cam, sun, 340f, 47f, -76f, 31f, 44f, true, true);
                Ground("vol-map-noon", only, cam, sun, 100f, 21f, 120f, 55f, 68f, true, true);
                Ground("vol-map-flight", only, cam, sun, 12500f, -10f, 135f, 32f, 60f, true, true);
                Ground("vol-map-sunset", only, cam, sun, 4500f, -6f, -28f, 3f, 60f, true, true);
                float waves = volumeLayer.Waves;
                volumeLayer.Waves = 0f;
                Ground("vol-map-above-control", only, cam, sun, 8500f, -18f, 60f, 35f, 68f, true, true);
                volumeLayer.Waves = waves;
                Ground("vol-map-above", only, cam, sun, 8500f, -18f, 60f, 35f, 68f, true, true);
                // Track one weather field through the local camera's full zoom range.
                ground.SetActive(false);
                cam.nearClipPlane = 0.21f;
                Ground("vol-map-up", only, cam, sun, 100f, 73f, 100f, 45f, 65f, true, true);
                Ground("vol-map-down-025", only, cam, sun, 25000f, -89f, 60f, 35f, 60f, true, true);
                Ground("vol-map-down-110", only, cam, sun, 110000f, -89f, 60f, 35f, 60f, true, true);
                Ground("vol-map-down-300", only, cam, sun, 300000f, -89f, 60f, 35f, 60f, true, true);
                Ground("vol-map-slant", only, cam, sun, 110000f, -47f, 60f, 35f, 60f, true, true);
                // Render the same views over opaque terrain (depth), keeping the camera projection fixed.
                GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                garbage.Add(sphere);
                sphere.transform.position = Vector3.down * medium.GroundRadius * 1000f;
                sphere.transform.localScale = Vector3.one * medium.GroundRadius * 2000f;
                sphere.GetComponent<Renderer>().sharedMaterial = groundMat;
                groundMat.color = Color.black;
                Ground("vol-map-terrain-025", only, cam, sun, 25000f, -89f, 60f, 35f, 60f, true, true);
                Ground("vol-map-terrain-110", only, cam, sun, 110000f, -89f, 60f, 35f, 60f, true, true);
                Ground("vol-map-terrain-300", only, cam, sun, 300000f, -89f, 60f, 35f, 60f, true, true);
                Ground("vol-map-terrain-slant", only, cam, sun, 110000f, -47f, 60f, 35f, 60f, true, true);
                // The foreground must still occlude a distant cloud after the depth correction.
                GameObject blocker = GameObject.CreatePrimitive(PrimitiveType.Cube);
                garbage.Add(blocker);
                blocker.transform.position = new Vector3(0f, 109980f, 0.35f);
                blocker.transform.localScale = Vector3.one * 4f;
                blocker.GetComponent<Renderer>().sharedMaterial = rockMat;
                Ground("vol-map-foreground", only, cam, sun, 110000f, -89f, 60f, 35f, 60f, true, true);
                blocker.SetActive(false);
                sphere.SetActive(false);
                Matrix4x4 gpu = GL.GetGPUProjectionMatrix(cam.projectionMatrix, true);
                Debug.Log("[ReAtmoTest] depth projection zz=" + gpu.m22 + " zw=" + gpu.m23);
            }
            volumetric = false;
        }

        static void TestAurora(string only, Camera cam, Light sun)
        {
            if (!string.IsNullOrEmpty(only) && !only.StartsWith("aurora-")) return;
            if(Aurora.For("Mun").Top>0 || Aurora.For("Duna").Top>0)
                throw new Exception("Aurora applied to an unsupported body");
            bool flare = drawFlare;
            drawFlare=false;
            Ground("aurora-Kerbin",only,cam,sun,300,29,10,-19,76,true,false);
            Ground("aurora-control",only,cam,sun,300,29,10,-19,76,true,false);
            Ground("aurora-day",only,cam,sun,300,29,10,60,76,true,false);
            Ground("aurora-clouds",only,cam,sun,300,29,10,-19,76,true,true);
            foreach(string body in new[]{"Earth","Jool","Jupiter","Saturn","Uranus","Neptune"})
                Ground("aurora-"+body,only,cam,sun,300,-89,0,-55,60,false,false);
            drawFlare=flare;
        }

        static void TestCloudForms(string only, Camera cam, Light sun)
        {
            var budget = new CloudFrameBudget();
            for(int i=0;i<60;i++) budget.Observe(1f/60,60);
            budget.Observe(0.23f,60);
            if(budget.Level!=0) throw new Exception("Budget reacted to an isolated hitch");
            for(int i=0;i<160;i++) budget.Observe(1f/30,60);
            if(budget.Level!=3) throw new Exception("Budget did not respond to overload");
            for(int i=0;i<1300;i++) budget.Observe(1f/100,60);
            if(budget.Level!=0) throw new Exception("Budget did not recover");
            int deck = CloudStepPlan.Choose(64, 6.8f, 1.52f, 3.96f, -0.29f);
            int steep = CloudStepPlan.Choose(64, 6.8f, 1.52f, 3.96f, -0.92f);
            int orbit = CloudStepPlan.Choose(64, 80f, 1.52f, 3.96f, -0.70f);
            if (deck < 160) throw new Exception("Auto steps stayed low on a near cloud deck");
            if (steep < 112 || steep >= deck) throw new Exception("Auto steps ignored a steep deck view");
            if (orbit != 64) throw new Exception("Auto steps raised a distant view");
            Debug.Log("[ReAtmoTest] frame budget overload, recovery and hitch OK");
            Debug.Log("[ReAtmoTest] auto steps deck=" + deck + " steep=" + steep + " orbit=" + orbit);
            if (!string.IsNullOrEmpty(only) && !only.StartsWith("form-")) return;
            var layer = volumeLayer;
            float oldCover=layer.Flat.Coverage, bottom=layer.BottomKm, depth=layer.ThicknessKm, density=layer.Density;
            bool flare=drawFlare;
            drawFlare=false;
            layer.Flat.Coverage=0.46f;
            foreach(string form in new[]{"stratus","stratocumulus","humilis","mediocris","congestus",
                "cumulonimbus","nimbostratus","altocumulus","altostratus","lenticular","anvil",
                "cirrus","cirrocumulus","cirrostratus"})
            {
                layer.Regime=CloudForms.Regime(form);
                if(layer.Regime.w!=1) throw new Exception("Unknown cloud form "+form);
                layer.Flat.Cirrus=form.StartsWith("cirr");
                if(layer.Flat.Cirrus) {layer.BottomKm=8;layer.ThicknessKm=1.6f;layer.Density=0.65f;}
                Ground("form-"+form,only,cam,sun,layer.Flat.Cirrus?150:5900,layer.Flat.Cirrus?39:-21,65,22,67,true,true);
            }
            layer.BottomKm=bottom;layer.ThicknessKm=depth;layer.Density=density;
            layer.Regime=Vector4.zero;
            layer.Flat.Cirrus=false;
            layer.Flat.Coverage=oldCover;
            Ground("form-noctilucent",only,cam,sun,150,18,5,-8,62,true,true);
            Ground("form-fog",only,cam,sun,9,2,6,-1,62,true,true);
            drawFlare=flare;
        }

        // Use the local vector maps when available, otherwise test the shipped
        // procedural fallback. No KSP assemblies or external mods are loaded.
        private static void SetupWeather(string body = "Kerbin")
        {
            if (volumeLayer != null) volumeLayer.Release();
            if (iceLayer != null) iceLayer.Release();
            iceLayer = null;
            string file = Path.Combine(Application.dataPath, "../../GameData/ReAtmo/Configs/Bodies/" + body + ".cfg");
            string[] layers = Regex.Split(File.ReadAllText(file), @"\bCLOUD_LAYER\b");
            volumeLayer = ReadLayer("CLOUD_LAYER" + layers[1]);
            if (layers.Length > 2) iceLayer = ReadLayer("CLOUD_LAYER" + layers[2]);
            usePreset = true;
        }

        private static VolumeCloudLayer ReadLayer(string text)
        {
            string Read(string block, string key)
            {
                string node = Regex.Match(text, @"\b" + block + @"\s*\{([^{}]*)").Groups[1].Value;
                var match = Regex.Match(node, @"(?m)^\s*" + key + @"\s*=\s*([^\r\n]+)");
                if (!match.Success) throw new InvalidDataException("Missing " + block + "." + key);
                return match.Groups[1].Value;
            }
            float Value(string block, string key) => float.Parse(Read(block, key), CultureInfo.InvariantCulture);
            Vector3 Triple(string block, string key)
            {
                var parts = Read(block, key).Split(',');
                float At(int i) => float.Parse(parts[i], CultureInfo.InvariantCulture);
                return new Vector3(At(0), At(1), At(2));
            }
            const string layer = "CLOUD_LAYER", volume = "VOLUME", field = "PROCEDURAL";
            Vector3 tint = Triple(layer, "color");
            float bottom = Value(layer, "altitude") * 0.001f;
            float thickness = Value(layer, "thickness") * 0.001f;
            float altitude = bottom + thickness * 0.5f;
            float radius = (medium.GroundRadius + altitude) * 1000f;
            float shadow = Value("SHADOW", "strength");
            Texture2D map = null;
            if (text.Contains("COVERAGE"))
            {
                string path = Path.Combine(Application.dataPath, "../../build/local-clouds", Read("COVERAGE", "map").Trim());
                if (File.Exists(path))
                {
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    map = VectorWeatherMap.Decode(File.ReadAllBytes(path), path);
                    garbage.Add(map);
                    Debug.Log("[ReAtmoTest] vector " + Path.GetFileName(path) + " " + map.width + "x" + map.height + " " + timer.ElapsedMilliseconds + " ms");
                }
                else if (!text.Contains("PROCEDURAL")) return null;
            }
            return new VolumeCloudLayer
            {
                Name = Read(layer, "name"), BottomKm = bottom, ThicknessKm = thickness,
                Density = Value(layer, "density"), Brightness = Value(volume, "brightness"),
                Ambient = Value(volume, "ambient"), MinTop = Value(volume, "minTop"),
                ShapeSizeKm = Value(volume, "shapeSize") * 0.001f, DetailSizeKm = Value(volume, "detailSize") * 0.001f,
                Erosion = Value(volume, "erosion"), ShadowStrength = shadow,
                Shafts = Value(volume, "shafts"), Wisps = Value(volume, "wisps"), Waves = Value(volume, "waves"),
                Flat = new FlatCloudLayer
                {
                    Name = Read(layer, "name"), AltitudeKm = altitude, ThicknessKm = thickness,
                    WeatherTypes = text.Contains("morphology = "), Cirrus = text.Contains("morphology = cirrus"),
                    SurfaceClimate = text.Contains("climate = surface"), AnnualWeather = text.Contains("climate = earth"),
                    ShellRadiusM = radius, CoverageMap = map,
                    MapLongitudeOffset = map == null ? 0 : Value("COVERAGE", "longitudeOffset") / 360,
                    Coverage = Value(map == null ? field : layer, "coverage"), Opacity = Value(layer, "opacity"), ShadowStrength = shadow,
                    BaseFrequency = map == null ? radius / Value(field, "featureSize") : 3.2f,
                    DetailFrequency = map == null ? radius / Value(field, "detailSize") : radius / (200 * medium.Height),
                    Jets = map == null ? Value(field, "jets") : 0, Tint = new Color(tint.x, tint.y, tint.z),
                    Seed = map == null ? Value(field, "seed") : 0, Warp = map == null ? Value(field, "warp") : 0.7f,
                    Bands = map == null ? Value(field, "bands") : 1, Erosion = map == null ? Value(field, "erosion") : 0.55f,
                    WindSpeed = Value("MOTION", "wind"), Evolution = Value("MOTION", "evolution")
                }
            };
        }

        private static void TestCoverageInputs()
        {
            var material = Mat(CoverageImages.ShaderName);
            var faces = new Texture[6];
            for (int i = 0; i < faces.Length; i++)
            {
                var tile = new Texture2D(32, 32, TextureFormat.RGBA32, false, true);
                garbage.Add(tile);
                var pixels = new Color[1024];
                for (int j = 0; j < pixels.Length; j++)
                    pixels[j] = new Color(0, (i + 1) / 7f, 1f, (6 - i) / 7f);
                tile.SetPixels(pixels);
                tile.Apply();
                faces[i] = CoverageImages.Decode(tile.EncodeToPNG(), "test.png");
                garbage.Add(faces[i]);
            }
            void Check(bool cube, params int[] indices)
            {
                var map = CoverageImages.Assemble(material, faces, cube ? 6 : 3, cube ? 1 : 2, cube, cube ? 'A' : 'G', false);
                var prev = RenderTexture.active;
                try
                {
                    RenderTexture.active = map;
                    var read = new Texture2D(map.width, map.height, TextureFormat.RGBA32, false, true);
                    garbage.Add(read);
                    read.ReadPixels(new Rect(0, 0, map.width, map.height), 0, 0);
                    read.Apply();
                    for (int j = 0; j < indices.Length; j += 3)
                    {
                        float expected = indices[j + 2] / 7f;
                        float actual = read.GetPixel(indices[j], indices[j + 1]).r;
                        if (Mathf.Abs(actual - expected) > 0.02f)
                            throw new Exception("Coverage orientation or channel mismatch at " + j + " cube=" + cube + " got " + actual + " expected " + expected);
                    }
                }
                finally
                {
                    RenderTexture.active = prev;
                    CloudNoise.DestroyTexture(map);
                }
            }
            Check(false, 16,48,1, 48,48,2, 80,48,3, 16,16,4, 48,16,5, 80,16,6);
            Check(true, 64,32,6, 1,32,5, 64,61,4, 64,2,3, 96,32,2, 32,32,1);
            foreach(bool dxt1 in new[]{true,false})
            {
                byte[] data=new byte[128+(dxt1?8:16)];
                void Put(int at,int value) => BitConverter.GetBytes(value).CopyTo(data,at);
                Put(0,0x20534444); Put(4,124); Put(12,4); Put(16,4); Put(84,dxt1 ? 0x31545844 : 0x35545844);
                var tex=CoverageImages.Decode(data,"test.dds");
                garbage.Add(tex);
                if(tex.width!=4 || tex.isReadable) throw new Exception("DDS upload");
            }
            Debug.Log("[ReAtmoTest] PNG, DDS, tiled G and cube A directions passed");
        }

        // Validate the actual composition on a curved surface. The optional SOL
        // colour chart is supplied by the tester and never enters the bundle.
        private static void SurfaceViews(Camera cam, Light sun)
        {
            string path = Environment.GetEnvironmentVariable("REATMO_TEST_EARTH_DDS");
            var surface = new GameObject("Surface exposure patch");
            garbage.Add(surface);
            var mesh = new Mesh();
            var material = new Material(Shader.Find("Standard"));
            garbage.Add(mesh);
            garbage.Add(material);
            material.SetFloat("_Glossiness",0);
            material.color = new Color(0.28f,0.37f,0.32f);
            if (!string.IsNullOrEmpty(path))
            {
                // Read only the BC7 blocks around the coast, at native resolution.
                using (var reader = new BinaryReader(File.OpenRead(path)))
                {
                    var header = reader.ReadBytes(148);
                    if (header.Length!=148 || BitConverter.ToInt32(header,0)!=0x20534444 ||
                        BitConverter.ToInt32(header,16)!=16384 || BitConverter.ToInt32(header,12)!=8192 ||
                        BitConverter.ToInt32(header,128)!=98 || BitConverter.ToInt32(header,28)<3)
                        throw new InvalidDataException("Expected a 16K BC7 Earth colour chart");
                    var patch = new byte[2048*2048];
                    for(int row=0;row<2048/4;row++)
                    {
                        reader.BaseStream.Position=148+((row+3968/4)*16384+14336)*4;
                        if(reader.Read(patch,row*8192,8192)!=8192) throw new EndOfStreamException();
                    }
                    var texture = new Texture2D(2048,2048,TextureFormat.BC7,false);
                    garbage.Add(texture);
                    texture.wrapMode=TextureWrapMode.Clamp;
                    texture.LoadRawTextureData(patch);
                    texture.Apply(false,true);
                    material.mainTexture=texture;
                    material.color=Color.white;
                }
            }
            surface.AddComponent<MeshFilter>().sharedMesh=mesh;
            surface.AddComponent<MeshRenderer>().sharedMaterial=material;
            int side=201;
            var vertices=new Vector3[side*side];
            var uv=new Vector2[side*side];
            var triangles=new int[6*(side-1)*(side-1)];
            int t=0;
            float radius=medium.GroundRadius;
            for(int y=0;y<side;y++)
            for(int x=0;x<side;x++)
            {
                int k=x+y*side;
                Vector3 dir = new Vector3((x-100)*8,radius,(y-40)*8).normalized;
                vertices[k]=(dir-Vector3.up)*radius;
                // Look east over Hainan. SOL's DDS wraps at 90 E and U decreases eastward.
                const float latitude=19.4f, longitude=110.35f;
                uv[k]=new Vector2(1.25f-longitude/360f-Mathf.Atan2(dir.z,dir.y)/(2*Mathf.PI*Mathf.Cos(latitude*Mathf.Deg2Rad)),
                    0.5f+latitude/180f-Mathf.Asin(dir.x)/Mathf.PI);
                uv[k]=new Vector2((uv[k].x*16384-14336)/2048,(uv[k].y*8192-3968)/2048);
                if(x==0 || y==0) continue;
                triangles[t++]=k-side-1; triangles[t++]=k-1; triangles[t++]=k;
                triangles[t++]=k-side-1; triangles[t++]=k; triangles[t++]=k-side;
            }
            mesh.vertices=vertices;
            mesh.uv=uv;
            mesh.triangles=triangles;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            float gain=medium.HighSurfaceGain;
            if(gain<=1) throw new Exception("Missing Earth surface calibration");
            void Pair(string label,float height,float elevation,bool expectLift,bool scaled=false,
                bool map=false,bool hdr=true)
            {
                float unit=scaled ? 6 : 0.001f;
                cam.nearClipPlane=0.025f/unit;
                cam.farClipPlane=1400/unit;
                surface.transform.localScale=Vector3.one/unit;
                cam.transform.position=Vector3.up*(height/unit);
                cam.transform.rotation=Quaternion.Euler(22,0,0);
                cam.fieldOfView=60;
                Vector3 light=Quaternion.Euler(-elevation,31,0)*Vector3.forward;
                sun.transform.rotation=Quaternion.LookRotation(-light);
                sun.intensity=elevation>0 ? 1 : 0;
                RenderSettings.ambientLight=elevation>0 ? new Color(0.31f,0.33f,0.36f) : new Color(0.02f,0.02f,0.02f);
                var pv=new PlanetView
                {
                    Name="Earth", CameraPosKm=Vector3.up*(radius+height), SunDir=light,
                    RadiusKm=radius, UnitsToKm=unit, Medium=medium, Luts=luts,
                    UseDepth=true, UseMeshSurface=scaled, MapView=map, ApplyBackground=true
                };
                string prefix="sol-scatter-surface-"+label, suffix=hdr ? "-hdr" : "-ldr";
                Color32[] before=null, after=null;
                medium.HighSurfaceGain=1;
                Render(prefix+"-before"+suffix,cam,pv,capture:p=>before=p);
                medium.HighSurfaceGain=gain;
                Render(prefix+"-after"+suffix,cam,pv,capture:p=>after=p);
                long delta=0;
                int changed=0, sky=0, clipped=0;
                for(int n=0;n<after.Length;++n)
                {
                    int d=after[n].g-before[n].g;
                    if(n<after.Length/2)
                    {
                        delta+=d;
                        if(d>0) changed++;
                        if(after[n].g==255 && before[n].g<255) clipped++;
                    }
                    if(n>after.Length*97/100 && d!=0) sky++;
                    if(!expectLift && (d!=0 || after[n].r!=before[n].r || after[n].b!=before[n].b))
                        throw new Exception("Unexpected surface calibration in "+label);
                }
                Debug.Log($"[ReAtmoTest] SOL {label} mean green lift {2.0*delta/after.Length:F2}, water/land changed {changed}, sky {sky}, clipped {clipped}");
                if(expectLift && (changed<after.Length/15 || delta<=0 || clipped>after.Length/500 || sky>0))
                    throw new Exception("High surface or sky mismatch in "+label);
            }
            try
            {
                Pair("day",38,42,true);
                Pair("dusk",38,5,true);
                Pair("ldr",38,12,true,hdr:false);
                Pair("scaled",65,12,true,true);
                Pair("upper",110,30,true,true);
                Pair("night",38,-18,false);
                Pair("low",3,40,false);
                Pair("orbit",400,40,false,true);
                Pair("map",65,40,false,true,true);
            }
            finally
            {
                medium.HighSurfaceGain=gain;
                surface.SetActive(false);
            }
        }

        // Fixed 1120 x 630 crops from the Earth and Kerbin grazing views.
        // Average along each row before measuring the vertical second
        // difference. This separates coherent bands from uncorrelated grain.
        private static float CloudStripeRms(Color32[] pixels, RectInt crop)
        {
            const int half = 6;
            double energy = 0;
            int count = 0;
            for (int y = crop.yMin + 1; y < crop.yMax - 1; y++)
            {
                int row = (Height - 1 - y) * Width;
                float residual = 0;
                for (int x = crop.xMin; x < crop.xMax; x++)
                {
                    int p = row + x;
                    residual += Luma(p) - 0.5f * (Luma(p - Width) + Luma(p + Width));
                    if (x < crop.xMin + 2 * half) continue;
                    double mean = residual / (2 * half + 1);
                    energy += mean * mean;
                    count++;
                    p -= 2 * half;
                    residual -= Luma(p) - 0.5f * (Luma(p - Width) + Luma(p + Width));
                }
            }
            return (float)Math.Sqrt(energy / count);

            float Luma(int k) => pixels[k].r * 0.299f + pixels[k].g * 0.587f + pixels[k].b * 0.114f;
        }

        // Use the same atlas, world orientation and elapsed times for the
        // camera and the lighting tests. No saved game or local map imports.
        private static void LowCloudViews(Camera cam, Light light, bool storms = false)
        {
            bool wind=WindField.Enabled;
            WindField.Enabled=true;
            volumetric=true;
            var floor=GameObject.CreatePrimitive(PrimitiveType.Plane);
            garbage.Add(floor);
            floor.transform.localScale=Vector3.one*25000;
            var ground=new Material(Shader.Find("Standard"));
            garbage.Add(ground);
            ground.color=new Color(.23f,.30f,.19f);
            ground.SetFloat("_Glossiness",0);
            floor.GetComponent<Renderer>().sharedMaterial=ground;
            string path=Path.Combine(Application.dataPath,"../../build/local-clouds/atlas");
            try
            {
                foreach (string body in new[]{"Earth","Kerbin"})
                {
                    bool earth=body=="Earth";
                    if(!earth)
                    {
                        medium=KerbinMedium();
                        luts.Release();
                        luts=new AtmosphereLuts();
                        luts.Build(lutMaterial,medium);
                    }
                    SetupWeather(body);
                    var map=VectorWeatherMap.Decode(File.ReadAllBytes(Path.Combine(path,earth?"Earth.rav":"Stock.rav")),body);
                    try
                    {
                        var ice=volumeLayer.ApplyAtlas(body,map,medium.GroundRadius*1000,medium.Height*1000,earth?EarthWeather.Year:9203545,false);
                        if (storms)
                        {
                            floor.SetActive(false);
                            TestWeatherYear();
                            foreach (int day in new[] { 249, 22, 184, 278, 12, 34 })
                            {
                                double ut = day * 86400.0;
                                Vector4 center = EarthWeather.Cyclone(ut, 0, out Vector4 structure);
                                float lat = Mathf.Asin(center.y)*Mathf.Rad2Deg;
                                float lon = Mathf.Atan2(center.z, center.x)*Mathf.Rad2Deg;
                                Debug.Log($"[ReAtmoTest] storm {day} lat={lat:F2} lon={lon:F2} speed={center.w:F1}");
                                foreach (int km in new[] { 1750, 420 })
                                    Ground($"low-puff-Earth-storm-{day}-{km}-hdr",null,cam,light,
                                        km*1000,-90,93,53,60,true,true,oceanIce:ice,
                                        oceanYaw:180-lon,oceanLatitude:lat,weatherUT:ut);
                                if (day==34 && (center.y>=0 || structure.w>=0)) throw new Exception("Southern cyclone orientation");
                                if(day==22 || day==249 || day==34 || day==12)
                                {
                                    // The test camera faces west. Start in the eastern eyewall
                                    // and emerge into the eye, as seen from a survey aircraft.
                                    float radius=structure.x*Mathf.Rad2Deg/Mathf.Cos(lat*Mathf.Deg2Rad);
                                    void Eye(string tag, float offset, float altitude, float pitch, float fov)
                                    {
                                        Ground($"low-puff-Earth-storm-{day}-{tag}-hdr",null,cam,light,
                                            altitude,pitch,108,56,fov,true,true,oceanIce:ice,
                                            oceanYaw:180-lon-offset*radius,oceanLatitude:lat,weatherUT:ut);
                                    }
                                    Eye("vertical",0,104000,-90,60);
                                    Eye("wall",.84f,4400,7,65);
                                    Eye("breakout",.41f,4400,7,65);
                                    Eye("inside",0,4400,7,65);
                                    Eye("above",0,10500,0,66);
                                    Eye("rim",0,15500,0,62);
                                    Eye("overshoot",0,19000,0,38);
                                    Eye("clear",0,21000,0,38);
                                }
                            }
                            return;
                        }
                        void View(string tag, float yaw, float altitude, float pitch, double ut=1000,
                            Action<Color32[]> capture=null)
                        {
                            Ground("low-puff-"+body+"-"+tag,null,cam,light,altitude,pitch,78,40,60,true,true,
                                oceanYaw:yaw,oceanLatitude:earth?-6:2,weatherUT:ut,capture:capture);
                        }
                        float h=earth?4600:3430;
                        float angle=earth?218:183;
                        for(int i=0;i<6;i++)
                            View("pass"+i,angle+i*(earth?1.7f:3.5f),h,-14);
                        View("top",angle,h*1.6f,-38);
                        View("base",angle,680,22);
                        for(int i=0;i<4;i++) View("side"+i,angle+i*4.2f,earth?5500:4650,-12);
                        floor.SetActive(false);
                        // Cross the same rim in fractions of a pixel, then a few
                        // pixels. A single pose can accidentally miss the bands.
                        foreach (var scene in earth ? new[] { "day", "dusk" } : new[] { "rim" })
                        {
                            bool dusk = scene == "dusk";
                            var crop = !earth ? new RectInt(240,135,501,110) :
                                dusk ? new RectInt(821,251,297,41) : new RectInt(780,225,338,38);
                            float total = 0;
                            float[] tilts = { 0, 0.05f, 0.36f };
                            for (int frame = 0; frame < tilts.Length; frame++)
                            {
                                string key = "low-puff-"+body+"-stripe-"+scene+"-"+frame+
                                    "-marine" + (dusk ? "-hdr" : "");
                                float pitch = (dusk ? -3.6f : earth ? -7 : -14) + tilts[frame];
                                Ground(key,null,cam,light,earth ? 3420 : 3430,pitch,
                                    dusk ? 65 : 78,dusk ? 6 : 40,dusk ? 48 : 60,true,true,
                                    oceanYaw:earth ? 218 : 186.5f,oceanLatitude:earth ? -6 : 2,weatherUT:1000,
                                    capture:pixels=>total+=CloudStripeRms(pixels,crop));
                            }
                            float rms = total / tilts.Length;
                            Debug.Log($"[ReAtmoTest] {body} {scene} stripe RMS {rms:F3}");
                            if (!(rms > 0.01f && rms < 1.23f))
                                throw new Exception("Missing clouds or striping at " + body + " " + scene);
                        }
                        View("coast-dry",angle,h,-10);
                        View("coast-sea",angle,h,-10);
                        View("coast-rain",angle,h,-10);
                        View("coast-low",angle,80,2);
                        // A long grazing ray sees both the near bank and the
                        // opposite limb. Compare regular flight with F1 at
                        // low sun, retaining exactly the same air and weather.
                        foreach(string mode in new[]{"flight","capture"})
                            Ground("low-puff-"+body+"-marine-"+mode+"-hdr",null,cam,light,
                                earth?3420:3050,-3.6f,65,6,48,true,true,
                                oceanYaw:angle,oceanLatitude:earth?-6:2,weatherUT:1000);
                        for(int i=0;i<6;i++) View("marine"+i,angle+i*(earth?1.7f:3.5f),earth?3420:3050,-7);
                        floor.SetActive(true);
                        Color32[] initial=null;
                        long Difference(Color32[] pixels)
                        {
                            long sum=0;
                            for(int i=0;i<pixels.Length;i++)
                                sum+=Math.Abs(initial[i].r-pixels[i].r)+Math.Abs(initial[i].g-pixels[i].g)+Math.Abs(initial[i].b-pixels[i].b);
                            return sum;
                        }
                        View("drift0",angle,h,-14,1000,pixels=>initial=pixels);
                        for(int i=1;i<8;i++) View("drift"+i,angle,h,-14,1000+i*4);
                        View("drift8",angle,h,-14,1032,pixels=>
                        {
                            if(Difference(pixels)==0) throw new Exception(body+" cloud field is stationary");
                        });
                        View("repeat",angle,h,-14,1000+volumeLayer.Flat.YearSeconds,pixels=>
                        {
                            if(Difference(pixels)>pixels.Length/100)
                                throw new Exception(body+" cloud field does not repeat after one year");
                        });
                    }
                    finally { volumeLayer.Release(); UnityEngine.Object.DestroyImmediate(map); }
                }
            }
            finally { WindField.Enabled=wind; }
        }

        private static void PresetViews(string only)
        {
            bool gallery = only == "profiles";
            var cam = NewCamera(0.21f, 750000f);
            cam.depthTextureMode = DepthTextureMode.Depth;
            var light = NewLight();
            var planet = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            garbage.Add(planet);
            var mat = new Material(Shader.Find("Standard"));
            garbage.Add(mat);
            planet.GetComponent<Renderer>().sharedMaterial = mat;
            void Pair(string name, float radius, float height, Color surface)
            {
                if (!gallery && !string.IsNullOrEmpty(only) && !(name == "Earth" &&
                    (only.StartsWith("sol-scatter", StringComparison.OrdinalIgnoreCase) ||
                    only.StartsWith("climate-") || "preset-earth-orbit-night".Contains(only.ToLowerInvariant()) ||
                    only.StartsWith("preset-earth-orbit-night", StringComparison.OrdinalIgnoreCase))) && !("preset-" + name + "-orbit").ToLowerInvariant().Contains(only.ToLowerInvariant())
                    && !("preset-" + name + "-local").ToLowerInvariant().Contains(only.ToLowerInvariant())) return;
                string localPath = Path.Combine(Application.dataPath, "../../GameData/ReAtmo/Configs/Bodies/" + name + ".cfg");
                string text;
                if (!gallery && File.Exists(localPath)) text = File.ReadAllText(localPath);
                else
                {
                    string builtIn = File.ReadAllText(Path.Combine(Application.dataPath, "../../Source/ReAtmo/Config/SolarSystem.cfg"));
                    text = Array.Find(Regex.Split(builtIn, @"\bREATMO_BODY\b"),
                        node => Regex.IsMatch(node, @"(?m)^\s*name\s*=\s*" + Regex.Escape(name) + @"\s*$"));
                    if (text == null) throw new InvalidDataException("Missing atmosphere preset for " + name);
                }
                string Read(string block, string key) => Regex.Match(Regex.Match(text, @"\b" + block + @"\s*\{([^{}]*)").Groups[1].Value,
                    @"(?m)^\s*" + key + @"\s*=\s*([^\r\n]+)").Groups[1].Value.Trim();
                float Parse(string n, float fallback = 0f) => n.Length == 0 ? fallback : float.Parse(n, CultureInfo.InvariantCulture);
                float Km(string v) => v.EndsWith("H") ? Parse(v.TrimEnd('H')) * height :
                    v.EndsWith("km", StringComparison.OrdinalIgnoreCase) ? Parse(v.Substring(0, v.Length - 2)) :
                    Parse(v.TrimEnd('m')) / 1000f;
                Vector3 Optical(string key)
                {
                    var rgb = Read(key, "zenithOpticalDepth").Split(',');
                    if (rgb.Length == 1) return Vector3.one * Parse(rgb[0]);
                    if (rgb.Length != 3) throw new FormatException("Invalid optical depth in " + name + " " + key);
                    return new Vector3(Parse(rgb[0]), Parse(rgb[1]), Parse(rgb[2]));
                }
                float hr = Km(Read("RAYLEIGH", "scaleHeight")), hm = Km(Read("MIE", "scaleHeight"));
                var mie = Optical("MIE") / hm;
                medium = new AtmosphereMedium {
                    GroundRadius = radius, Height = height, RayleighScaleHeight = hr, MieScaleHeight = hm,
                    LimbHaze = name == "Earth" ? Parse(Read("ATMOSPHERE","limbHaze")) : 0,
                    SkyGain = name == "Earth" ? Parse(Read("ATMOSPHERE","skyGain"), 1f) : 1,
                    HdrDaylightGain = Parse(Read("ATMOSPHERE","hdrDaylightGain"), 1f),
                    HighSurfaceGain = Parse(Read("ATMOSPHERE","highSurfaceGain"), 1f),
                    OceanDaylight = Parse(Read("ATMOSPHERE","oceanDaylight")),
                    HdrSkyGain = name == "Earth" ? Parse(Read("ATMOSPHERE","hdrSkyGain"), 1f) : 1,
                    RayleighScattering = Optical("RAYLEIGH") / hr, MieScattering = mie,
                    MieExtinction = mie * (1f + Parse(Read("MIE", "absorptionRatio"), 0.11f)),
                    MieAnisotropy = Parse(Read("MIE", "anisotropy")),
                    GroundAlbedo = Vector3.one * Parse(Read("ATMOSPHERE", "groundAlbedo"), 0.3f)
                };
                if (text.Contains("OZONE"))
                {
                    medium.AbsorptionHalfWidth = Km(Read("OZONE", "halfWidth"));
                    medium.AbsorptionCenter = Km(Read("OZONE", "center"));
                    medium.Absorption = Optical("OZONE") / medium.AbsorptionHalfWidth;
                }
                luts.Release();
                luts = new AtmosphereLuts();
                luts.Build(lutMaterial, medium);
                if (only=="sol-scatter-puffs" || only=="sol-scatter-typhoon")
                {
                    planet.SetActive(false);
                    LowCloudViews(cam,light,only=="sol-scatter-typhoon");
                    return;
                }
                if (only=="sol-scatter-surface")
                {
                    planet.SetActive(false);
                    drawFlare=false;
                    SurfaceViews(cam,light);
                    return;
                }
                if (gallery)
                {
                    mat.color = surface;
                    planet.SetActive(true);
                    planet.transform.localScale = Vector3.one * radius / 3f;
                    Orbit("profile-" + name.ToLowerInvariant(), null, cam, light, planet, 6f,
                        2.78f, 13f, 58f, 19f, Vector3.zero, 65f, true, false);
                    return;
                }
                if (only == null || !only.StartsWith("sol-scatter", StringComparison.OrdinalIgnoreCase))
                    SetupWeather(name);
                mat.color = surface;
                planet.SetActive(true);
                planet.transform.localScale = Vector3.one * radius / 3f;
                volumetric = false;
                Orbit("preset-" + name + "-orbit", only, cam, light, planet, 6f, 2.3f, 16f, 38f, 13f, Vector3.zero, 60f, true, true);
                if (name == "Earth")
                {
                    bool flare = drawFlare;
                    if (string.IsNullOrEmpty(only) || only.StartsWith("sol-scatter", StringComparison.OrdinalIgnoreCase))
                    {
                        drawFlare = false;
                        Vector3 originalScale = planet.transform.localScale;
                        planet.transform.localScale = Vector3.Scale(originalScale, new Vector3(1, 0.86f, 1));
                        float sky = medium.SkyGain, hdr = medium.HdrSkyGain;
                        Orbit("sol-scatter-menu-control-hdr", only, cam, light, planet, 6f,
                            1.63f, 9f, 52f, 17f, Vector3.zero, 68f, true, true);
                        Orbit("sol-scatter-menu-hdr", only, cam, light, planet, 6f,
                            1.63f, 9f, 52f, 17f, Vector3.zero, 68f, true, true);
                        Orbit("sol-scatter-menu-ldr", only, cam, light, planet, 6f,
                            1.63f, 9f, 52f, 17f, Vector3.zero, 68f, true, true);
                        medium.SkyGain = 1;
                        Orbit("sol-scatter-menu-before-ldr", only, cam, light, planet, 6f,
                            1.63f, 9f, 52f, 17f, Vector3.zero, 68f, true, true);
                        medium.SkyGain = sky;
                        planet.transform.localScale = originalScale * 0.998f;
                        Orbit("sol-scatter-mesh-sphere", only, cam, light, planet, 6f,
                            1.63f, 9f, 52f, 17f, Vector3.zero, 68f, true, false);
                        Orbit("sol-scatter-mesh-depth", only, cam, light, planet, 6f,
                            1.63f, 9f, 52f, 17f, Vector3.zero, 68f, true, false);
                        planet.transform.localScale = originalScale;
                        if (only == "sol-scatter" || (only != null && only.StartsWith("sol-scatter-map")))
                        {
                            // Use one map at a time and leave the flight presets
                            // and cloud histories untouched for the following tests.
                            var earthAir = medium;
                            var earthTables = luts;
                            bool hadIce = CloudNoise.Ice != null;
                            var stockTables = new AtmosphereLuts();
                            var cameraPosition = cam.transform.position;
                            var cameraRotation = cam.transform.rotation;
                            float fieldOfView = cam.fieldOfView;
                            var lightRotation = light.transform.rotation;
                            void MapPair(string body, string chart)
                            {
                                string prefix = "sol-scatter-map-" + body.ToLowerInvariant();
                                if (!prefix.Contains(only) && !only.StartsWith(prefix)) return;
                                planet.transform.localScale = Vector3.one * (medium.GroundRadius / 3f);
                                string config = Path.Combine(Application.dataPath, "../../GameData/ReAtmo/Configs/Bodies", body + ".cfg");
                                string path = Path.Combine(Application.dataPath, "../../build/local-clouds/atlas", chart);
                                VolumeCloudLayer deck = null;
                                FlatCloudLayer ice = null;
                                Texture2D atlas = null;
                                try
                                {
                                    if (File.Exists(config) && File.Exists(path))
                                    {
                                        deck = ReadLayer("CLOUD_LAYER" + Regex.Split(File.ReadAllText(config), @"\bCLOUD_LAYER\b")[1]);
                                        atlas = VectorWeatherMap.Decode(File.ReadAllBytes(path), body);
                                        ice = deck.ApplyAtlas(body, atlas, medium.GroundRadius * 1000, medium.Height * 1000, 0, false);
                                        CloudNoise.EnsureIce(noiseMaterial);
                                    }
                                    foreach (string version in new[] { "before", "after" })
                                    {
                                        string shot = prefix + "-" + version;
                                        Orbit(shot + "-clear-hdr", only, cam, light, planet, 6f,
                                            2.55f, 9f, 58f, 17f, Vector3.zero, 56f, true, false);
                                        Orbit(shot + "-clouds-hdr", only, cam, light, planet, 6f,
                                            2.55f, 9f, 58f, 17f, Vector3.zero, 56f, true, true, deck?.Flat, ice);
                                        Orbit(shot + "-limb-hdr", only, cam, light, planet, 6f,
                                            1.36f, 0, 65f, -23f, 1.36f * Vector3.up, 36f, true, false);
                                    }
                                }
                                finally
                                {
                                    deck?.Release();
                                    if (atlas != null) UnityEngine.Object.DestroyImmediate(atlas);
                                }
                            }
                            try
                            {
                                MapPair("Earth", "Earth.rav");
                                medium = KerbinMedium();
                                luts = stockTables;
                                luts.Build(lutMaterial, medium);
                                mat.color = new Color(.19f, .35f, .52f);
                                MapPair("Kerbin", "Stock.rav");
                            }
                            finally
                            {
                                medium = earthAir;
                                luts = earthTables;
                                stockTables.Release();
                                if (!hadIce) CloudNoise.ReleaseIce();
                                mat.color = surface;
                                planet.transform.localScale = originalScale;
                                cam.transform.position = cameraPosition;
                                cam.transform.rotation = cameraRotation;
                                cam.fieldOfView = fieldOfView;
                                light.transform.rotation = lightRotation;
                            }
                        }
                        planet.SetActive(false);
                        medium.SkyGain = 1;
                        medium.HdrSkyGain = 1;
                        float day = medium.HdrDaylightGain;
                        medium.HdrDaylightGain = 1;
                        Ground("sol-scatter-flight-before-hdr", only, cam, light, 4300, 7, 41, 15, 64, true, false);
                        medium.SkyGain = sky;
                        medium.HdrSkyGain = hdr;
                        medium.HdrDaylightGain = day;
                        Ground("sol-scatter-limb-45km", only, cam, light, 45000, -6.6f, 90, 8, 58, true, false);
                        Ground("sol-scatter-limb-400km", only, cam, light, 400000, -19.7f, 95, 14, 58, true, false);
                        Ground("sol-scatter-limb-400km-twilight", only, cam, light, 400000, -19.7f, 95, -14, 58, true, false);
                        Ground("sol-scatter-flight-hdr", only, cam, light, 4300, 7, 41, 15, 64, true, false);
                        Ground("sol-scatter-flight-ldr", only, cam, light, 4300, 7, 41, 15, 64, true, false);
                        volumetric = true;
                        Ground("sol-scatter-flight-cloud-legacy-hdr", only, cam, light, 6200, -19, 58, 23, 64, true, true);
                        Ground("sol-scatter-flight-cloud-hdr", only, cam, light, 6200, -19, 58, 23, 64, true, true);
                        Ground("sol-scatter-flight-night-cloud-hdr", only, cam, light, 6200, -19, 58, -22, 64, true, true);
                        // Fly over the same patch of sea at multiple heights using
                        // the actual release atlas, without loading KSP or TUFX.
                        string atlasPath = Path.Combine(Application.dataPath, "../../build/local-clouds/atlas/Earth.rav");
                        if (File.Exists(localPath) && File.Exists(atlasPath) && only == "sol-scatter")
                        {
                            SetupWeather("Earth");
                            var atlas = VectorWeatherMap.Decode(File.ReadAllBytes(atlasPath), "Earth");
                            try
                            {
                                // Map tests release their temporary noise field.
                                // Exercise the same ice cells as the flight renderer.
                                CloudNoise.EnsureIce(noiseMaterial);
                                if (CloudNoise.Ice == null || !CloudNoise.Ice.IsCreated())
                                    throw new Exception("Missing ocean ice cells");
                                var cirrus = volumeLayer.ApplyAtlas("Earth", atlas, 6371000, 140000, 31557600, false);
                                void Look(string tag, float altitude, float pitch, float yaw=218, float elevation=48)
                                {
                                    Ground("sol-scatter-final-" + tag + "-hdr", only, cam, light, altitude, pitch,
                                        86, elevation, 64, true, true, oceanIce: cirrus, oceanYaw: yaw);
                                }
                                Look("base", 450, 18);
                                Look("low", 5100, 0);
                                Look("deck", 7200, -18);
                                Look("high", 11500, -19);
                                Look("wide", 13500, -22, 323);
                                Look("sea", 8500, -37, 133);
                                Look("banks", 7200, -9, 335);
                                Look("angle", 9000, -6, 218, 27);
                                Look("sun", 10300, -23, 217, 63);
                                Look("edge", 8200, -12, 219, 55);
                                Look("islands", 9600, -25, 322, 57);
                                // Hold the camera and solar half-vector fixed. Separate
                                // the reflected sky, camera depth, projected shadow and
                                // foreground ice from each other in the water composite.
                                Color32[] highClear = null, surfaceClear = null, surfaceIce = null;
                                void CheckWater(string tag, Color32[] pixels)
                                {
                                    if (tag == "high-clear") highClear = pixels;
                                    if (tag == "surface-clear") surfaceClear = pixels;
                                    if (tag == "surface-ice-unshaded") surfaceIce = pixels;
                                    var reference = tag == "high-ice-unshaded" ? highClear :
                                        tag == "surface-ice-unshaded" ? surfaceClear :
                                        tag == "surface-ice" ? surfaceIce : null;
                                    if (reference == null) return;
                                    // ReadPixels starts at the bottom. Exclude the sky above
                                    // the horizon so visible clouds cannot pass the water test.
                                    int count = tag.StartsWith("high-") ? pixels.Length : pixels.Length / 2;
                                    int changed = 0;
                                    for (int k = 0; k < count; ++k)
                                        if (pixels[k].r != reference[k].r || pixels[k].g != reference[k].g ||
                                            pixels[k].b != reference[k].b) ++changed;
                                    Debug.Log($"[ReAtmoTest] {tag} changed {changed}/{count} ocean pixels");
                                    if (changed < count/1000) throw new Exception("Missing ice over water in " + tag);
                                }
                                void Water(string tag, float altitude, float down, bool liquid, bool ice)
                                {
                                    Ground("sol-scatter-water-" + tag + "-hdr", only, cam, light,
                                        altitude, -down, 0, down, 64, true, liquid, oceanIce: cirrus,
                                        oceanYaw: 75, weatherUT: 0, omitIce: !ice, capture: pixels => CheckWater(tag,pixels));
                                }
                                Water("clear", 8500, 37, false, false);
                                Water("glint", 8500, 37, true, true);
                                Water("glint-unshaded", 8500, 37, true, true);
                                Water("glint-dry", 8500, 37, true, true);
                                Water("high-clear", 14500, 42, false, false);
                                Water("high-ice", 14500, 42, false, true);
                                Water("high-ice-unshaded", 14500, 42, false, true);
                                Water("surface", 20, 10, true, true);
                                Water("surface-nomirror", 20, 10, true, true);
                                Water("surface-clear", 20, 10, false, false);
                                Water("surface-ice-unshaded", 20, 10, false, true);
                                Water("surface-ice", 20, 10, false, true);
                                // Wenchang at 19.6145 N, 110.951 E. Keep the sun
                                // fixed to separate weather from the day/night cycle.
                                for (int hour = 0; hour <= 48; hour += 3)
                                    Ground("sol-scatter-final-wenchang-" + hour + "-hdr", only,
                                        cam, light, 45, 40, 86, 50, 76, true, true, oceanIce: cirrus,
                                        oceanYaw: 69.049f, oceanLatitude: 19.6145f, weatherUT: hour * 3600.0);
                            }
                            finally
                            {
                                volumeLayer.Release();
                                volumeLayer = null;
                                usePreset = false;
                                UnityEngine.Object.DestroyImmediate(atlas);
                            }
                        }
                        volumetric = false;
                        planet.SetActive(true);
                    }
                    drawFlare = false;
                    Orbit("preset-Earth-orbit-night-clouds", only, cam, light, planet, 6f,
                        2.3f, 0f, 166f, 0f, Vector3.zero, 60f, true, true);
                    Orbit("preset-Earth-orbit-night-clear", only, cam, light, planet, 6f,
                        2.3f, 0f, 166f, 0f, Vector3.zero, 60f, true, false);
                    drawFlare = flare;
                }
                planet.SetActive(false);
                volumetric = true;
                if (name == "Earth")
                {
                    TestWeatherYear();
                    Ground("preset-Earth-local-cloud-tops", only, cam, light, 7200, -32, 65, 38, 62, true, true);
                    Ground("preset-Earth-local-cloud-base", only, cam, light, 1000, 16, 58, 24, 62, true, true);
                    Ground("climate-typhoon", only, cam, light, 730000, -89, 93, 53, 62, true, true);
                    Ground("climate-january", only, cam, light, 730000, -89, 93, 53, 62, true, true);
                }
                Ground("preset-" + name + "-local", only, cam, light, name == "Earth" ? 400000f : (volumeLayer.BottomKm + volumeLayer.ThicknessKm * 2.4f) * 1000f,
                    name == "Earth" ? -72f : -23f, 65f, 32f, 62f, true, true);
            }
            if (gallery)
            {
                drawFlare = false;
                Pair("Kerbin",600,70,new Color(.19f,.35f,.52f));
                Pair("Venus",6052,145,new Color(.78f,.64f,.38f));
                Pair("Mars",3389,125,new Color(.61f,.30f,.17f));
                Pair("Jupiter",69911,1550,new Color(.73f,.54f,.33f));
                Pair("Saturn",58232,2000,new Color(.74f,.67f,.45f));
                Pair("Uranus",25362,1400,new Color(.41f,.68f,.77f));
                Pair("Neptune",24622,1250,new Color(.24f,.41f,.67f));
                Pair("Titan",2575,600,new Color(.57f,.36f,.17f));
                Pair("Triton",1353,110,new Color(.67f,.65f,.55f));
                Pair("Pluto",1187,110,new Color(.52f,.42f,.36f));
                drawFlare = false;
            }
            Pair("Duna", 320, 50, new Color(0.62f, 0.27f, 0.12f));
            Pair("Eve", 700, 90, new Color(0.42f, 0.19f, 0.56f));
            Pair("Jool", 6000, 200, new Color(0.22f, 0.49f, 0.12f));
            Pair("Laythe", 500, 50, new Color(0.09f, 0.24f, 0.39f));
            Pair("Earth", 6371, 140, new Color(0.07f, 0.17f, 0.29f));
        }

        const double TyphoonTime = 249 * 86400.0;
        static void TestWeatherYear()
        {
            // Walk actual forecast calls across the seam. Keep chronology
            // independent of camera order, time warp and display scale.
            double cursor = 0;
            int typhoons = 0;
            while (cursor < EarthWeather.Year)
            {
                double wait = EarthWeather.NextTyphoon(cursor, out Vector4 centre);
                double peak = cursor + wait;
                if (peak >= EarthWeather.Year) break;
                if (wait < 0 || ++typhoons > 20 || centre.w < 33 || EarthWeather.PacificCount(peak) < 1 ||
                    !EarthWeather.InCycloneCore(peak, (Vector3)centre))
                    throw new Exception("Invalid typhoon forecast " + peak);
                var small = new FlatCloudLayer { NativeAtlas = true, YearSeconds = EarthWeather.Year / 8 };
                Vector4 scaled = EarthWeather.Cyclone(small.ForecastTime(peak / 8), 0, out _);
                if ((centre-scaled).sqrMagnitude > 1e-6f ||
                    (centre-EarthWeather.Cyclone(peak-EarthWeather.Year,0,out _)).sqrMagnitude > 1e-6f)
                    throw new Exception("Typhoon moved at matching annual phase");
                cursor = peak + 1;
            }
            if (typhoons != 20) throw new Exception("Unexpected annual typhoon count");
            Debug.Log("[ReAtmoTest] NW Pacific typhoons per orbit=" + typhoons);
            int maxCount = 0;
            var northAtlantic = new Vector3(0.50f, 0.70710678f, -0.50f).normalized;
            Vector3 ground = EarthWeather.Sample(northAtlantic, 21.0*86400, 0f, 0f, false);
            Vector3 low = EarthWeather.Sample(northAtlantic, 21.0*86400, 10f, 10f, true);
            Vector3 upper = EarthWeather.Sample(northAtlantic, 21.0*86400, 10000f, 10000f, true);
            if (ground.sqrMagnitude > 0.001f || upper.magnitude < low.magnitude + 11f ||
                Vector3.Dot(northAtlantic,upper)>0.001f || WindField.SurfaceShear(4,true)<=WindField.SurfaceShear(4,false))
                throw new Exception("Wind roughness or upper jet regression");
            Vector3 station = new Vector3(-0.6f, 0.25f, 0.8f).normalized;
            for (int i = 0; i < 1461; i++)
            {
                double t = i * 21600.0;
                int count = EarthWeather.CycloneCount(t);
                maxCount = Mathf.Max(maxCount, count);
                Vector3 velocity = EarthWeather.Sample(station, t);
                if (float.IsNaN(velocity.x) || Mathf.Abs(Vector3.Dot(station, velocity)) > 0.001f ||
                    (velocity - EarthWeather.Sample(station, t + EarthWeather.Year)).magnitude > 0.002f ||
                    count != EarthWeather.CycloneCount(t + EarthWeather.Year))
                    throw new Exception("Earth weather timeline failed at " + t);
            }
            if (maxCount == 0 || EarthWeather.CycloneCount(TyphoonTime) == 0) throw new Exception("Missing tropical systems");
            bool found = false;
            for (int i = 0; i < 80 * 24; i++)
            {
                double t = 133 * 86400.0 + i * 3600.0;
                found |= EarthWeather.TryTornado(t, 35.5f, -97.5f, out _);
                if (EarthWeather.TryTornado(t, 0f, -36f, out _) ||
                    EarthWeather.TryTornado(t, 67f, -98f, out _))
                    throw new Exception("Tornado generated outside a plausible corridor");
            }
            if (!found || CloudStepPlan.OrbitalVolumeWeight(6371f, 6371f) != 1f ||
                Mathf.Abs(CloudStepPlan.OrbitalVolumeWeight(7963.75f, 6371f) - 0.5f) > 0.001f ||
                CloudStepPlan.OrbitalVolumeWeight(9556.5f, 6371f) != 0f)
                throw new Exception("Earth weather or orbital cloud transition");
            Debug.Log("[ReAtmoTest] seasonal tornado corridors, orbital cloud transition, yearly wind and cyclones passed; peak active cyclones=" + maxCount);
        }

        static Texture2D testFluid;
        static StormField snowField;
        static float coldPeak, coldWet;
        private static void Ground(string name, string only, Camera cam, Light sun, float altitude, float pitch,
            float sunAzimuth, float sunElevation, float fov, bool atmosphere, bool clouds, float travel=0,
            FlatCloudLayer oceanIce=null, float oceanYaw=0, float oceanLatitude=-6, double weatherUT=1000, bool omitIce=false,
            Action<Color32[]> capture=null)
        {
            if (!string.IsNullOrEmpty(only) && name.IndexOf(only, StringComparison.OrdinalIgnoreCase) < 0) return;

            cam.transform.position = new Vector3(0f, altitude, 0f);
            float longitude = name.StartsWith("vol-weather-") ? 181f + (name[name.Length - 1] - '0') * 1.5f : 0f;
            if (name.StartsWith("beam-gap-")) longitude = 184f + (name[name.Length - 1] - '0') * 1.35f;
            bool crosswind = name == "vol-map-wisps" || name == "vol-map-side";
            if (name.StartsWith("zoom-") || name.StartsWith("rimcheck-") || name.StartsWith("fix-") || name.StartsWith("flight-")) longitude=181f;
            if (name.StartsWith("horizon-bank-")) longitude=181f+(name[name.Length-1]-'0')*1.5f;
            if (name.StartsWith("horizon-rise-")) longitude=183f;
            cam.transform.rotation = Quaternion.Euler(-pitch, name == "vol-map-side" ? -90f : crosswind ? 90f : 0f, 0f);
            cam.transform.position += cam.transform.forward * travel;
            cam.fieldOfView = fov;

            Vector3 sunDir = Quaternion.Euler(-sunElevation, sunAzimuth, 0f) * Vector3.forward;
            sun.transform.rotation = Quaternion.LookRotation(-sunDir);
            sun.intensity = sunElevation > 0f ? 1f : 0f;

            var pv = new PlanetView
            {
                Name = "Kerbin",
                CameraPosKm = Vector3.up * medium.GroundRadius + cam.transform.position * 0.001f,
                SunDir = sunDir,
                RadiusKm = medium.GroundRadius,
                UnitsToKm = 0.001f,
                UseDepth = true,
                ApplyBackground = true,
                Time = 1000.0,
                WorldToBody = !usePreset ? Matrix4x4.identity
                    : Matrix4x4.Rotate(Quaternion.Euler(0f, longitude > 0f ? longitude : name.StartsWith("beam-") ? 187f : name.StartsWith("vol-map-fringe") ? 184f : name == "vol-map-horizon" || crosswind ? 186f : 183f, 88f)),
                Medium = atmosphere ? medium : null,
                Luts = atmosphere ? luts : null
            };
            // The bundled configs get their native atlas at runtime. Mirror
            // that setup before testing the virtual 16K to 64K weather page.
            if (name.StartsWith("climate-") && volumeLayer != null && !volumeLayer.Flat.NativeAtlas)
            {
                bool earth = !name.StartsWith("climate-kerbin");
                string body = earth ? "Earth" : "Kerbin";
                string path = Path.Combine(Application.dataPath,"../../build/local-clouds/atlas",earth ? "Earth.rav" : "Stock.rav");
                var atlas = VectorWeatherMap.Decode(File.ReadAllBytes(path),body);
                garbage.Add(atlas);
                volumeLayer.ApplyAtlas(body,atlas,medium.GroundRadius*1000,medium.Height*1000,0,false);
            }
            if (name == "climate-typhoon" || name == "climate-january")
            {
                Vector4 data;
                pv.Name = "Earth";
                Vector3 center = EarthWeather.Cyclone(TyphoonTime, 0, out data);
                pv.Time = name == "climate-typhoon" ? TyphoonTime : 0;
                pv.WorldToBody = Matrix4x4.Rotate(Quaternion.FromToRotation(Vector3.up, center));
            }
            if (name.StartsWith("low-puff-"))
            {
                pv.Name=name.Contains("-Earth-")?"Earth":"Kerbin";
                pv.Time=weatherUT;
                pv.WorldToBody=Matrix4x4.Rotate(Quaternion.Euler(0,oceanYaw,90-oceanLatitude));
                pv.FlightView=true;
                if((name.Contains("-coast-") || name.Contains("-marine")) && !name.EndsWith("-dry"))
                {
                    pv.Surface=new Vector4(1,0,0,61);
                    pv.SeaState=new Vector4(6,3,7,2);
                    pv.WaveOffset=new Vector4(12,54,82,94);
                    pv.WaterEast=Vector3.right;
                    pv.OceanOrigin=new Vector4(0,0,altitude,1);
                    WindSwell.Advance(pv.Swell,pv.SeaState,9.81f,Vector2.zero,1);
                    if(name.EndsWith("-rain")) pv.Season=new Vector4(0,1,altitude,0);
                }
            }
            if (oceanIce != null)
            {
                pv.Name = "Earth";
                if (!omitIce)
                {
                    pv.Clouds.Add(oceanIce);
                    pv.SunOccluders.Add(oceanIce);
                }
                pv.Time = weatherUT;
                pv.WorldToBody = Matrix4x4.Rotate(Quaternion.Euler(0, oceanYaw, 90 - oceanLatitude));
                pv.Surface = name.EndsWith("-dry-hdr") ? Vector4.zero : new Vector4(1, 0, 0, 61);
                pv.SeaState = new Vector4(6, 3, 7, 2);
                pv.WaveOffset = new Vector4(12, 54, 82, 94);
                pv.WaterEast = Vector3.right;
                pv.OceanOrigin = new Vector4(0, 0, altitude, 1);
                WindSwell.Advance(pv.Swell, pv.SeaState, 9.81f, Vector2.zero, 1);
            }
            if (clouds) AddClouds(pv);
            if (name == "tornado-reference")
            {
                pv.TornadoOrigin = new Vector4(-0.42f, -1.54f, 5.2f, 2.1f);
                pv.TornadoMotion = new Vector4(0.26f, 0f, 0.14f, 0.95f);
            }
            if(name.StartsWith("aurora-"))
            {
                string body = atmosphere ? "Kerbin" : name.Substring(7);
                pv.Aurora=Aurora.For(body);
                if(pv.Aurora.Top<=pv.Aurora.Bottom) throw new Exception("Missing magnetic profile "+body);
                if(!atmosphere)
                {
                    pv.RadiusKm=body=="Earth"?6371:body=="Jool"?6000:body=="Jupiter"?69911:
                        body=="Saturn"?58232:body=="Uranus"?25362:24622;
                    pv.CameraPosKm=Vector3.up*pv.RadiusKm*1.83f;
                    pv.UseDepth=false;
                }
                Vector3 location=Quaternion.AngleAxis(atmosphere?25:4,Vector3.right)*Vector3.up;
                pv.WorldToBody=Matrix4x4.Rotate(Quaternion.FromToRotation(Vector3.up,pv.Aurora.Pole)*
                    Quaternion.FromToRotation(location,Vector3.up));
            }
            if (name=="form-noctilucent") pv.WorldToBody=Matrix4x4.identity;
            if (name=="form-fog")
            {
                pv.RadiationFog=BoundaryAir.RadiationFog(285,1,0.2f,-0.16f,1,0.25f);
                pv.AirOptics=new Vector4(0,0,0.09f,0);
                if(pv.RadiationFog<=0 || BoundaryAir.RadiationFog(285,12,0.2f,-0.16f,1,0.25f)>0)
                    throw new Exception("Radiation fog wind suppression");
            }
            Texture2D ridge=null;
            Texture2D rainfall=null;
            VolumeCloudLayer upper=null;
            WaterTrail waterTrail=null;
            if(name.StartsWith("snow-bake-"))
            {
                pv.Storm=snowField;
                pv.StormLayer=pv.Volumes[0];
                pv.Time+=name.EndsWith("cold") ? 90 : name.EndsWith("melt") ? 210 : 0;
                pv.FreezeFraction=name.EndsWith("melt") ? 0 : 1;
                pv.GroundKelvin=pv.FreezeFraction>0 ? 262 : 284;
                float top=pv.StormLayer.BottomKm+pv.StormLayer.ThicknessKm;
                pv.SnowSurface.w=pv.StormLayer.BottomKm+0.5f;
                if(pv.PrecipitationCeilingKm<=pv.SnowSurface.w) throw new Exception("Snow hidden on mountain");
                pv.SnowSurface.w=top+1;
                if(pv.PrecipitationCeilingKm>top) throw new Exception("Snow above cloud top");
                pv.SnowSurface=new Vector4(1,0,0,0);
            }
            else if(name.StartsWith("snow-"))
            {
                bool falling=name=="snow-fall";
                pv.Surface=new Vector4(0,0,name=="snow-clear"?0:falling?0.29f:0.93f,69);
                if(name=="snow-ridge-patch") pv.Surface.z=0.24f;
                if(name=="snow-thaw") pv.Surface.z=0.34f;
                if(name=="snow-ridge-bare") pv.Surface.z=0;
                pv.Weather=new Vector4(0,falling?0.83f:0,0,69);
                pv.WaterAxis=new Vector4(3,0,1.5f,0);
                pv.WaterEast=Vector3.right;
                pv.SurfaceAnchor=new Vector4(126,-53,52,0);
                pv.SnowSurface=new Vector4(1,name=="snow-parallax"?1:0,0,0);
            }
            if(name=="plan-storm-bake")
            {
                pv.Storm=new StormField();
                pv.StormLayer=pv.Volumes[0];
                pv.WaterEast=Vector3.right;
            }
            bool rim=name.StartsWith("rimcheck-");
            if(name=="plan-rain-curtain" || name=="plan-rainbow" || (rim && altitude<6000 && !name.Contains("shock")))
            {
                bool bow=name=="plan-rainbow";
                rainfall=new Texture2D(64,64,TextureFormat.RGBA32,false,true)
                    {filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
                for(int v=0;v<64;v++)
                for(int u=0;u<64;u++)
                {
                    float x=(u-(bow?31:43))/10f;
                    float y=(v-(bow?51:47))/7f;
                    float intensity=Mathf.Exp(-0.9f*(x*x+y*y));
                    if(rim) intensity=Mathf.Exp(-0.5f*(Mathf.Pow((u-32)/2.1f,2)+Mathf.Pow((v-49)/3.1f,2)));
                    rainfall.SetPixel(u,v,new Color(intensity,intensity*0.5f,0,intensity));
                }
                rainfall.Apply();
                pv.RainMap=rainfall;
                pv.RainEast=new Vector4(0.1f,0,0,0.5f);
                pv.RainNorth=new Vector4(0,0,0.1f,0.5f);
                pv.WaterEast=Vector3.right;
                pv.Weather.w=pv.Surface.w=61;
                pv.AirOptics=new Vector4(0,0,0,bow?1:0);
            }
            if(rim)
            {
                pv.RainEast=new Vector4(1f/96,0,0,0.5f);
                pv.RainNorth=new Vector4(0,0,1f/96,0.5f);
                pv.AirOptics=new Vector4(0,0.32f,0.12f,0);
                pv.AirOpticsClimate=new Vector4(61,0,0.33f,1);
            }
            if(name=="plan-mirage")
            {
                pv.AirOptics=new Vector4(0.87f,0.16f,0.15f,0);
                pv.AirOpticsClimate=new Vector4(61,0,0.26f,1);
            }
            if(name=="plan-shock" || name=="rimcheck-shock")
            {
                pv.PlasmaCenter=new Vector4(0,0,0.025f,0.5f);
                pv.PlasmaWind=new Vector4(1,0,0,12f);
                pv.PlasmaBounds=new Vector4(0.004f,0.012f,0.004f,0);
                pv.PlasmaFrame=Matrix4x4.identity;
                pv.AirOpticsClimate=new Vector4(61,0.82f,0,1);
            }
            if(name=="plan-air-wash" || name.StartsWith("plan-ship-"))
            {
                bool ship=name.StartsWith("plan-ship-");
                pv.WorldToBody=Matrix4x4.identity;
                waterTrail=new WaterTrail(name.EndsWith("extreme")?2:name.EndsWith("ultra")?1:0);
                for(int j=0;j<18;j++)
                {
                    Vector3 point=new Vector3(j*1.6f-17,pv.RadiusKm*1000,j*4.8f+8);
                    waterTrail.Emit(point,new Vector3(1,0,3).normalized,pv.Time-3.48+j*0.20f,5,ship?24:65,0.98f,ship);
                }
                waterTrail.Populate(pv);
                Color32[] pixels=((Texture2D)pv.WaterTrail).GetPixels32();
                bool foam=false, displacement=false;
                foreach(var pixel in pixels)
                {
                    foam|=pixel.r>12;
                    displacement|=Mathf.Abs(pixel.a-128)>5 && Mathf.Abs(pixel.b-128)>3;
                }
                if(!displacement || foam!=ship) throw new Exception("Ship foam or downwash displacement");
                if(name=="plan-ship-control") pv.WaterTrail=null;
                else pv.AddSpray(new Vector3(10,-altitude,90),new Vector3(1,0,3).normalized,Vector3.up,5,0.98f,ship,9.81f);
                Debug.Log("[ReAtmoTest] water trail "+(ship?"foam":"downwash")+" OK "+waterTrail.Size+" @ "+waterTrail.RefreshHz+" Hz");
            }
            pv.WaterEast=Vector3.right;
            if(name=="local-showers" || name=="local-jetwind") pv.Weather=new Vector4(0.68f,0,0,61);
            if(name=="local-jetwind")
            {
                pv.JetCount=1;
                pv.JetStart[0]=new Vector4(-2,1,3,0.61f);
                pv.JetVector[0]=new Vector4(0.8f,-0.6f,0,60);
            }
            if(name=="local-pools") pv.Surface=new Vector4(0,1,0,61);
            if(name=="local-wash")
            {
                pv.WashCount=2;
                pv.WashCenter[0]=new Vector4(-8,-5,18,0.8f);
                pv.WashCenter[1]=new Vector4(8,-5,18,-0.8f);
            }
            if(name=="local-storm")
            {
                pv.Weather=new Vector4(1,0,1,61);
                pv.WaterAxis=new Vector4(5,0,2,0);
                pv.Strike=new Vector4(0.18f,-0.98366f,2,0.12f);
            }
            if (name=="local-rain" || name=="local-snow" || name=="local-sea")
            {
                if(name=="local-snow") pv.SnowSurface=new Vector4(1,0,0,0);
                pv.Surface=new Vector4(name=="local-sea"?1:0,name=="local-rain"?1:0,name=="local-snow"?1:0,61);
                pv.Weather=new Vector4(name=="local-rain"?1:0,name=="local-snow"?1:0,0,61);
                pv.WaterAxis=new Vector4(7,0,2,0);
            }
            if(name=="local-blue" || name=="local-sea" || name=="local-sunset" || name=="local-jetty" || name=="local-calm" || name=="horizon-water" ||
               name.StartsWith("plan-sea-waves") || name.StartsWith("fix-water-") || name=="rimcheck-coast" || waterTrail!=null)
            {
                if(testFluid!=null)
                {
                    pv.Ripples=testFluid;
                    pv.WaterOrigin=new Vector4(0,0,0.010f,1000f/ShallowWater.Side);
                }
                if(name.StartsWith("fix-water-") || name=="rimcheck-coast" ||
                   name.StartsWith("plan-sea-waves-") || waterTrail!=null)
                    pv.OceanOrigin=new Vector4(0,0,altitude,1);
                pv.Surface=new Vector4(1,0,0,61);
                pv.SeaState=name=="local-calm" ? Vector4.zero : name.StartsWith("plan-sea-waves") ?
                    new Vector4(13,7,14,6) : new Vector4(6,3,7,2);
                pv.WaveOffset=new Vector4(12,54,82,94);
                WindSwell.Advance(pv.Swell,pv.SeaState,9.81f,Vector2.zero,1);
                if (name == "plan-sea-waves-grazing-b")
                {
                    pv.Time += 1.0 / 30.0;
                    WindSwell.Advance(pv.Swell,pv.SeaState,9.81f,Vector2.zero,1f/30f);
                    pv.WaveOffset += new Vector4(13,7,14,6) * (1f/30f);
                }
                if(name=="local-calm" && pv.Swell[0]!=Vector4.zero) throw new Exception("Windless swell");
                if(name=="local-blue" && !(Mathf.Abs(WindSwell.VerticalAcceleration(pv.Swell,Vector2.zero,9.81f))>0.01f))
                    throw new Exception("Inactive swell");
            }
            if(name.StartsWith("vol-wake-active"))
            {
                pv.WakeNodes[0]=new Vector4(-0.046f,0.025f,0.13f,0.052f);
                pv.WakeNodes[1]=new Vector4(0.022f,0.031f,0.26f,0.069f);
                pv.WakeNodes[2]=new Vector4(0.097f,0.040f,0.44f,0.083f);
                pv.WakeNodes[3]=new Vector4(0.168f,0.067f,0.64f,0.094f);
                for(int n=0;n<4;n++) pv.WakeMotion[n]=new Vector4(1,0,0,n*0.72f);
                pv.SetWakeBounds(4);
            }
            if(name=="local-clearwater")
            {
                pv.Surface=new Vector4(1,0,0,61);
                pv.SeaState=new Vector4(6,3,7,2);
                pv.TerrainShadows=false;
                ridge=new Texture2D(24,24,TextureFormat.RGBA32,false,true){filterMode=FilterMode.Bilinear};
                for(int j=0;j<24;j++) for(int k=0;k<24;k++)
                    ridge.SetPixel(k,j,new Color(0,0,0,Mathf.Sqrt(Mathf.Lerp(1.8f,32f,Mathf.SmoothStep(0,1,k/23f))/310f)));
                ridge.Apply();
                pv.Terrain=ridge;
                pv.TerrainEast=new Vector4(8,0,0,0.5f);
                pv.TerrainNorth=new Vector4(0,0,0.2f,0.5f);
            }
            if(name=="local-terrain")
            {
                ridge=new Texture2D(24,24,TextureFormat.RGBA32,false,true);
                for(int j=0;j<24;j++) for(int k=0;k<24;k++)
                    ridge.SetPixel(k,j,new Color(0.03f, k<12 ? 0.22f : 0,0,1));
                ridge.Apply();
                pv.Terrain=ridge;
                pv.TerrainEast=new Vector4(1f/30,0,0,0.5f);
                pv.TerrainNorth=new Vector4(0,0,1f/30,0.5f);
            }
            if(name.StartsWith("local-dual"))
            {
                upper=new VolumeCloudLayer { Name="upper", BottomKm=6,ThicknessKm=1.7f,Density=2,
                    ShadowStrength=name.EndsWith("shadow") ? 0.85f : 0,
                    Flat=new FlatCloudLayer {Name="upper",AltitudeKm=6.85f,ThicknessKm=1.7f,Coverage=0.65f} };
                pv.Volumes.Add(upper);
            }
            if (name.StartsWith("city-"))
            {
                // A fixed low deck makes this a lighting test even when the
                // local weather preset has no cloud over either district.
                if (name.StartsWith("city-flat-"))
                {
                    var deck=new FlatCloudLayer { Name="City deck", AltitudeKm=2.7f,
                        ThicknessKm=1.4f, Coverage=0.94f, BaseFrequency=6.8f, Erosion=0.3f,
                        Seed=11f, Tint=Color.white, ShellRadiusM=(pv.RadiusKm+2.7f)*1000 };
                    pv.Clouds[0]=deck;
                    pv.SunOccluders[0]=deck;
                }
                pv.Cities=cityTest;
                if (name.Contains("-recity-") || name.Contains("-off-")) pv.Cities.Atlas=null;
                if (name.Contains("-mirage-") || name.Contains("-off-")) pv.Cities.Districts=null;
            }
            try { Render(name, cam, pv, capture:capture); }
            finally
            {
                if(ridge!=null) UnityEngine.Object.DestroyImmediate(ridge);
                if(rainfall!=null) UnityEngine.Object.DestroyImmediate(rainfall);
                if(pv.Storm!=snowField) pv.Storm?.Clear();
                waterTrail?.Clear();
                if(upper!=null) upper.Release();
            }
        }

        private static void TestAirflowPrecisions()
        {
            if (!GpuTunnel.Supported)
                Debug.Log("[ReAtmoTest] airflow CPU-only fallback, GPU comparison skipped: compute=" +
                    SystemInfo.supportsComputeShaders + " asyncReadback=" + SystemInfo.supportsAsyncGPUReadback);
            Vector3 flow = new Vector3(0.5f,0.1f,0.75f);
            int cases = 0;
            for (int pitch=-90; pitch<=90; pitch+=5)
            for (int yaw=-180; yaw<=180; yaw+=5)
            {
                Vector3 inlet = Quaternion.AngleAxis(pitch,Vector3.right)*Vector3.forward;
                Vector3 v = 100*(Mathf.Cos(yaw*Mathf.Deg2Rad)*inlet+Mathf.Sin(yaw*Mathf.Deg2Rad)*Vector3.right);
                Vector3 before = v;
                float pressure = AirLoads.ApplyTunnel(ref v,inlet,Vector3.up,v.magnitude,340,flow,1);
                float share = Mathf.Max(0,Mathf.Cos(yaw*Mathf.Deg2Rad));
                if (v.x!=before.x || Mathf.Abs(pressure-0.12f*share*share)>1e-5f ||
                    (Mathf.Abs(yaw)>=90 && (v-before).sqrMagnitude>1e-8f) ||
                    (yaw==0 && Mathf.Abs(Vector3.Dot(v,inlet)-72.5f)>1e-4f))
                    throw new Exception("Tunnel crossflow mismatch at "+pitch+"/"+yaw);
                cases++;
            }
            Vector3 jet = new Vector3(300,0,300), unchanged = jet;
            if (AirLoads.ApplyTunnel(ref jet,Vector3.forward,Vector3.up,jet.magnitude,340,flow,1)!=0 || jet!=unchanged)
                throw new Exception("Supersonic station accepted subsonic correction");
            Debug.Log("[ReAtmoTest] tunnel crossflow orientations="+cases+" plus local supersonic jet");
            const string path="Assets/ReAtmo/Shaders/Airflow.compute";
            TestAirflowLayout(AssetDatabase.LoadAssetAtPath<ComputeShader>(path),true);
            string legacy=Environment.GetEnvironmentVariable("REATMO_AIRFLOW_LEGACY_BUNDLE");
            if(string.IsNullOrEmpty(legacy)) return;
            var bundle=AssetBundle.LoadFromFile(legacy);
            if(bundle==null) throw new Exception("Cannot load legacy airflow bundle "+legacy);
            try { TestAirflowLayout(bundle.LoadAsset<ComputeShader>(path),false); }
            finally { bundle.Unload(true); }
        }

        private static void TestAirflowLayout(ComputeShader compute,bool packed)
        {
            if(GpuTunnel.Supported && (compute==null || !compute.HasKernel("SampleFlow") ||
                compute.HasKernel("SampleFlowPacked")!=packed))
                throw new Exception("Unexpected airflow compute layout, expected packed="+packed);
            using (var gpu = GpuTunnel.Supported ? new GpuTunnel(compute) : null)
            {
                for(int quality=0; quality<3; quality++)
                {
                    var grid = new TunnelGrid(quality);
                    grid.Clear(55,false);
                    grid.Obstacle(18.5f,12.5f,0.5f,0.5f,22*Mathf.Deg2Rad);
                    if (Array.IndexOf(grid.solid,1) < 0)
                        throw new Exception("Rotated small obstacle missing at " + grid.Columns);
                    grid.Clear();
                    float scale = grid.Columns/80f;
                    grid.Obstacle(30*scale,20*scale,16*scale,5*scale,0.08f);
                    int steps = Mathf.CeilToInt(150*scale);
                    for(int i=0; i<steps; i++) grid.Step(i==steps-1);
                    var probes = new[] { new Vector2(19.3f,20)*scale, new Vector2(41,20)*scale,
                        new Vector2(31.6f,24.5f)*scale, new Vector2(30,20)*scale };
                    if (!(grid.Probe(probes[1].x,probes[1].y).x < 0.98f && grid.Probe(probes[0].x,probes[0].y).z > 0))
                        throw new Exception("Airflow obstacle or wake missing at " + grid.Columns);
                    bool motion = packed && quality == 2 &&
                        Environment.GetEnvironmentVariable("REATMO_TEST_ONLY") == "airflow";
                    if (gpu == null)
                    {
                        if (motion) AirflowMotion(grid, null, steps);
                        continue;
                    }
                    // SpeedAt on the CPU reference would read flow, not readback data.
                    var preview=new TunnelGrid(quality);
                    preview.Clear(55,false);
                    preview.Obstacle(30*scale,20*scale,16*scale,5*scale,0.08f);
                    gpu.Reset(preview,probes,false);
                    gpu.Advance(2,false);
                    // Reset the geometry and grow the preview buffer while
                    // the previous async snapshot is in flight.
                    gpu.Reset(preview,probes,true);
                    gpu.Advance(steps-1,false);
                    AsyncGPUReadback.WaitAllRequests();
                    if(gpu.ReadySteps!=0) throw new Exception("Stale airflow result");
                    gpu.Advance(1,true);
                    AsyncGPUReadback.WaitAllRequests();
                    if(gpu.Failed || gpu.ReadySteps!=steps) throw new Exception("Airflow readback failed at " + grid.Columns);
                    float error=0;
                    for(int i=0; i<probes.Length; i++)
                        error=Mathf.Max(error,Vector3.Distance(gpu.Flow[i],grid.Probe(probes[i].x,probes[i].y)));
                    if(!(error<=0.009f)) throw new Exception("CPU/GPU airflow disagree by " + error);
                    float imageError=0;
                    for(int y=0;y<grid.Rows;y++)
                    for(int x=0;x<grid.Columns;x++)
                    {
                        float delta=Mathf.Abs(preview.SpeedAt(x,y)-grid.SpeedAt(x,y));
                        if(!(delta<0.009f)) throw new Exception($"Airflow preview mismatch at {grid.Columns} ({x},{y}): {delta}");
                        imageError=Mathf.Max(imageError,delta);
                    }
                    Debug.Log($"[ReAtmoTest] {grid.Columns}x{grid.Rows} airflow CPU/GPU probe max error={error:F6} image max error={imageError:F6} packed={packed}");
                    if (motion) AirflowMotion(preview, gpu, steps);
                }
            }
        }

        private static void AirflowMotion(TunnelGrid grid, GpuTunnel gpu, int initialSteps)
        {
            var image = new Texture2D(grid.Columns, grid.Rows, TextureFormat.RGB24, false);
            try
            {
                const int interval = 18;
                for (int frame = 0; frame < 6; frame++)
                {
                    if (frame > 0)
                    {
                        if (gpu == null)
                        {
                            for (int step = 0; step < interval; step++) grid.Step(step == interval - 1);
                        }
                        else
                        {
                            gpu.Advance(interval, true);
                            AsyncGPUReadback.WaitAllRequests();
                            if (gpu.Failed || gpu.ReadySteps != initialSteps + frame * interval)
                                throw new Exception("Airflow preview motion readback failed");
                        }
                    }
                    grid.Paint();
                    image.SetPixels32(grid.Pixels);
                    image.Apply(false, false);
                    File.WriteAllBytes(Path.Combine(outDir, $"airflow-preview-{frame:D2}.png"), image.EncodeToPNG());
                }
                Debug.Log("[ReAtmoTest] captured six airflow preview frames using " + (gpu == null ? "CPU" : "GPU"));
            }
            finally { UnityEngine.Object.DestroyImmediate(image); }
        }

        private static void TestBlast()
        {
            var material = Mat(PlanetPasses.BlastShader);
            var camera = NewCamera(0.15f, 250000);
            camera.backgroundColor = new Color(0.17f,0.24f,0.34f);
            camera.depthTextureMode = DepthTextureMode.Depth;
            camera.cullingMask = 1 << 28;
            camera.allowHDR = true;
            camera.fieldOfView = 56;
            var view = new PlanetView { Name = "Kerbin", RadiusKm = 600, Medium = medium, Luts = luts,
                CameraPosKm = Vector3.up * 600.04f, UseDepth = true, SunDir = new Vector3(-0.6f,0.8f,0) };
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.layer = 28;
            wall.transform.position = new Vector3(0,0,12);
            wall.transform.localScale = new Vector3(50,30,1);
            wall.GetComponent<Renderer>().sharedMaterial = Mat("Standard");
            wall.SetActive(false);
            garbage.Add(wall);
            var cloud = new Texture2D(1,1,TextureFormat.RGBA32,false,true);
            garbage.Add(cloud);
            // A fully opaque cloud at the camera, with a nonzero moment denominator.
            cloud.SetPixel(0,0,new Color(0,1,0,0));
            cloud.Apply();
            var blast = new BlastView {
                Center = new Vector4(0,-0.003f,0.038f,0.32f), Axis = new Vector4(1,0,0,0.80f),
                Up = new Vector4(0,1,0,1), Parameters = new Vector4(0.006f,1,0.90f,17),
                Motion = new Vector4(0,0,0,0.05f) };
            var rt = new RenderTexture(480,270,24,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
            camera.targetTexture = rt;
            Color32[] Capture(string name, params BlastView[] bursts)
            {
                view.BlastCount = bursts.Length;
                Array.Copy(bursts,view.Blasts,bursts.Length);
                var cb = new CommandBuffer { name = "Blast regression" };
                try
                {
                    var settings = Settings();
                    settings.HdrTarget = true;
                    PlanetPasses.SetCamera(cb,camera,settings);
                    if (view.CloudBuffer)
                    {
                        cb.SetGlobalTexture("_RV_Buffer0",cloud);
                        cb.SetGlobalTexture("_RV_Buffer1",cloud);
                    }
                    int before = cb.sizeInBytes;
                    PlanetPasses.DrawBlast(cb,material,view,camera,settings);
                    if (bursts.Length == 0 && cb.sizeInBytes != before)
                        throw new Exception("An empty blast pass recorded commands");
                    camera.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,cb);
                    camera.Render();
                    var samples = ReadCloudDepthBytes(rt,TextureFormat.RGBAHalf);
                    for (int i=0;i<samples.Length;i+=2)
                        if ((BitConverter.ToUInt16(samples,i)&0x7c00)==0x7c00)
                            throw new Exception("Nonfinite blast sample in "+name);
                    Color32[] pixels = null;
                    SaveRT(rt,"blast-"+name+"-hdr.png",1,capture:p=>pixels=p);
                    return pixels;
                }
                finally
                {
                    camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,cb);
                    cb.Release();
                }
            }
            void Compare(string name, Color32[] a, Color32[] b, bool visible)
            {
                int changed = 0;
                for (int i=0;i<a.Length;i++)
                    if (Math.Abs(a[i].r-b[i].r)+Math.Abs(a[i].g-b[i].g)+Math.Abs(a[i].b-b[i].b)>4) changed++;
                Debug.Log("[ReAtmoTest] blast "+name+" changed pixels="+changed);
                if (visible ? changed<64 : changed!=0) throw new Exception("Blast "+name+" changed pixels="+changed);
            }
            try
            {
                var empty = Capture("empty");
                var hot = Capture("kerbin",blast);
                Compare("emission",empty,hot,true);
                wall.SetActive(true);
                Compare("foreground depth",Capture("wall"),Capture("hidden",blast),false);
                wall.SetActive(false);
                view.CloudBuffer = true;
                Compare("opaque cloud",empty,Capture("cloud",blast),false);
                view.CloudBuffer = false;
                view.TrailFarClipKm = 0.010f;
                Compare("near camera",empty,Capture("split",blast),false);
                view.TrailFarClipKm = 0;
                var lean = blast;
                lean.Parameters.z = 0;
                Compare("fuel",hot,Capture("dry",lean),true);
                var reverse = blast;
                reverse.Axis.x = -1;
                Compare("momentum",hot,Capture("reverse",reverse),true);
                reverse.Center.z += 0.005f;
                Compare("overlap",hot,Capture("pair",reverse,blast),true);
                var smoke = blast;
                smoke.Center.w = 2.9f;
                smoke.Motion = new Vector4(-0.004f,0,0,0.46f);
                var mature = Capture("smoke",smoke);
                Compare("cooling",hot,mature,true);
                smoke.Up.w = 0.15f;
                Compare("buoyancy",mature,Capture("reduced-g",smoke),true);
                view.Name = "Earth";
                view.RadiusKm = 6371;
                view.CameraPosKm = Vector3.up * 6371.04f;
                view.Medium = KerbinMedium();
                view.Medium.GroundRadius = view.RadiusKm;
                Compare("RSS local coordinates",hot,Capture("rss",blast),false);
                view.Medium = null;
                view.Luts = null;
                blast.Parameters.y = 0;
                blast.Motion.w = 0.38f;
                var vacuum = Capture("vacuum",blast);
                Compare("vacuum flash",empty,vacuum,true);
                blast.Up.w = 0;
                Compare("vacuum has no buoyancy",vacuum,Capture("vacuum-zero-g",blast),false);
                blast.Motion.w = 1;
                Compare("expiry",empty,Capture("expired",blast),false);
            }
            finally
            {
                camera.targetTexture = null;
                rt.Release();
                UnityEngine.Object.DestroyImmediate(rt);
            }
        }

        // Keep the mean-sphere crossing behind a dry marker in a trough, then
        // flatten the water. A change of range must not flip these two cases.
        private static void TestWaterCrossing()
        {
            CaptureWaterCrossing();
            luts.Release();
            medium=new AtmosphereMedium
            {
                GroundRadius=6371,Height=125,RayleighScaleHeight=8,MieScaleHeight=1.2f,
                RayleighScattering=new Vector3(.0464f,.1085f,.2648f)/8f,
                MieScattering=Vector3.one*.013f/1.2f,MieExtinction=Vector3.one*.015f/1.2f,
                Absorption=new Vector3(.00975f,.0282f,.0013f)/15,AbsorptionCenter=25,AbsorptionHalfWidth=15
            };
            luts=new AtmosphereLuts();
            luts.Build(lutMaterial,medium);
            CaptureWaterCrossing();
        }

        private static void CaptureWaterCrossing()
        {
            const int w=321,h=181;
            bool earth=medium.GroundRadius>6000;
            Debug.Log("[ReAtmoTest] water crossing radius km="+medium.GroundRadius);
            var cam=NewCamera(.09f,250000);
            cam.depthTextureMode=DepthTextureMode.Depth;
            cam.cullingMask=1<<28;
            var view=new PlanetView { Name=earth?"Earth":"Kerbin", RadiusKm=medium.GroundRadius, Medium=medium, Luts=luts,
                UseDepth=true, Surface=new Vector4(1,0,0,0), WaterEast=Vector3.right, Time=1,
                SunDir=new Vector3(-.62f,.57f,-.53f).normalized };
            var wing=GameObject.CreatePrimitive(PrimitiveType.Cube);
            garbage.Add(wing);
            wing.layer=28;
            wing.transform.localScale=new Vector3(12,.9f,.01f);
            var paint=Mat("Standard");
            paint.color=Color.black;
            paint.EnableKeyword("_EMISSION");
            paint.SetColor("_EmissionColor",new Color(.96f,.08f,.018f));
            wing.GetComponent<Renderer>().sharedMaterial=paint;
            var target=new RenderTexture(w,h,24,RenderTextureFormat.ARGB32);
            cam.targetTexture=target;
            Color32 Center(string label,float altitude,bool fft=false)
            {
                cam.transform.position=Vector3.up*altitude;
                view.CameraPosKm=Vector3.up*(view.RadiusKm+altitude*.001f);
                view.OceanOrigin=new Vector4(0,0,altitude,1);
                view.CacheClearance();
                var settings=Settings();
                settings.DisableOceanSpectrum=!fft;
                settings.DisableSeaReflections=true;
                var cb=new CommandBuffer { name="Water crossing "+label };
                try
                {
                    PlanetPasses.SetCamera(cb,cam,settings);
                    PlanetPasses.DrawAtmosphere(cb,atmoMaterial,view,cam,settings);
                    cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,cb);
                    cam.Render();
                    Color32 sample=default;
                    SaveRT(target,"crossing-"+view.Name+"-"+label+".png",1,capture:p=>sample=p[p.Length/2]);
                    return sample;
                }
                finally
                {
                    cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,cb);
                    cb.Release();
                }
            }
            int Delta(Color32 a,Color32 b) => Math.Abs(a.r-b.r)+Math.Abs(a.g-b.g)+Math.Abs(a.b-b.b);
            try
            {
                var ray=new Vector3(Mathf.Sqrt(1-.22f*.22f),-.22f,0);
                cam.transform.rotation=wing.transform.rotation=Quaternion.LookRotation(ray);
                cam.fieldOfView=6;
                foreach(int range in new[]{109,111})
                {
                    double radius=view.RadiusKm*1000.0;
                    float altitude=(float)(Math.Sqrt(radius*radius-(1-.22*.22)*range*range)-radius+.22*range);
                    wing.transform.position=Vector3.up*altitude+ray*(range+.5f);
                    view.Surface.x=0;
                    var air=Center(range+"-air",altitude);
                    view.Surface.x=1;
                    Array.Clear(view.Swell,0,view.Swell.Length);
                    var wet=Center(range+"-wet",altitude);
                    WindSwell.Advance(view.Swell,new Vector2(8,0),9.81f,Vector2.zero,1);
                    var dry=Center(range+"-trough",altitude);
                    Debug.Log($"[ReAtmoTest] hull {range}m dry={Delta(air,dry)} wet={Delta(air,wet)}");
                    if(Delta(air,dry)>3 || Delta(air,wet)<8) throw new Exception("Hull waterline at "+range);
                }
                // A low upward ray enters the rising face of a crest at 2 m.
                // The wing is above the entry point but 72 cm below the wave.
                Array.Clear(view.Swell,0,view.Swell.Length);
                WindSwell.Advance(view.Swell,new Vector2(8,0),9.81f,Vector2.zero,11.6f);
                ray=new Vector3(Mathf.Sqrt(1-.025f*.025f),.025f,0);
                cam.transform.rotation=wing.transform.rotation=Quaternion.LookRotation(ray);
                wing.transform.position=Vector3.up*.05f+ray*12;
                var red=Center("rising-red",.05f);
                paint.SetColor("_EmissionColor",new Color(.018f,.65f,.96f));
                var blue=Center("rising-blue",.05f);
                Debug.Log($"[ReAtmoTest] rising wave receiver delta={Delta(red,blue)}");
                if(Delta(red,blue)<8) throw new Exception("Submerged wing missing behind rising wave");
                wing.transform.position=Vector3.up*.05f+ray*35;
                var dryBlue=Center("behind-crest-blue",.05f);
                paint.SetColor("_EmissionColor",new Color(.96f,.08f,.018f));
                if(Delta(dryBlue,Center("behind-crest-red",.05f))>3)
                    throw new Exception("Dry wing leaking through foreground crest");

                // Move a shallow receiver through the slant-distance limit.
                // Varying only its colour isolates transmission from reflections.
                Array.Clear(view.Swell,0,view.Swell.Length);
                ray=new Vector3(Mathf.Sqrt(1-.11f*.11f),-.11f,0);
                cam.transform.rotation=wing.transform.rotation=Quaternion.LookRotation(ray);
                double r=view.RadiusKm*1000.0, b=(r+50)*.11, c=50*(2*r+50);
                float hit=(float)(c/(b+Math.Sqrt(b*b-c)));
                int Contrast(int metres)
                {
                    wing.transform.position=Vector3.up*50+ray*(hit+metres);
                    paint.SetColor("_EmissionColor",new Color(.96f,.08f,.018f));
                    var a=Center("range-"+metres+"-red",50);
                    paint.SetColor("_EmissionColor",new Color(.018f,.65f,.96f));
                    return Delta(a,Center("range-"+metres+"-blue",50));
                }
                int inside=Contrast(145),limit=Contrast(179),outside=Contrast(181);
                Debug.Log($"[ReAtmoTest] grazing receiver delta={inside}/{limit}/{outside}");
                if(inside<8 || limit>6 || outside>3) throw new Exception("Sharp water visibility cutoff");
                // Dry basin floor several kilometres above the ocean.
                wing.transform.localScale=new Vector3(120,70,2);
                wing.transform.position=Vector3.up*4800+ray*1500;
                view.Surface.x=0;
                var basin=Center("basin-control",4800);
                view.Surface.x=1;
                if(Delta(basin,Center("basin-ocean",4800))>3)
                    throw new Exception("False water over high dry ground");

                wing.SetActive(false);
                cam.fieldOfView=52;
                cam.transform.rotation=Quaternion.Euler(64,0,0);
                Array.Clear(view.Swell,0,view.Swell.Length);
                var shore=new Texture2D(2,2,TextureFormat.RGBA32,false,true);
                garbage.Add(shore);
                view.Terrain=shore;
                view.TerrainEast=new Vector4(1,0,0,.5f);
                view.TerrainNorth=new Vector4(0,0,1,.5f);
                Color32 Shelf(byte code)
                {
                    var pixel=new Color32(0,0,128,code);
                    shore.SetPixels32(new[]{pixel,pixel,pixel,pixel});
                    shore.Apply();
                    return Center("shore-"+code,3);
                }
                var unknown=Shelf(0);
                var ankle=Shelf(6);
                var shallow=Shelf(7);
                Debug.Log($"[ReAtmoTest] shore 0/6={Delta(unknown,ankle)} 6/7={Delta(ankle,shallow)}");
                if(Delta(unknown,ankle)<24 || Delta(ankle,shallow)>12) throw new Exception("Shore depth discontinuity");
                view.Terrain=null;
                cam.transform.rotation=Quaternion.Euler(-6,0,0);
                view.SeaState=new Vector4(9,0,9,0);
                foreach(bool crest in new[]{false,true})
                {
                    Array.Clear(view.Swell,0,view.Swell.Length);
                    WindSwell.Advance(view.Swell,new Vector2(9,0),9.81f,Vector2.zero,crest ? 3.5f : .1f);
                    float surface=WindSwell.Height(view.Swell,Vector2.zero);
                    var above=Center(crest?"crest-air":"trough-air",surface+.03f,true);
                    if(view.BelowWater) throw new Exception("Dry camera marked submerged");
                    var below=Center(crest?"crest-water":"trough-water",surface-.03f,true);
                    Debug.Log($"[ReAtmoTest] surface {surface} crossing delta={Delta(above,below)}");
                    if(!view.BelowWater || Delta(above,below)<8) throw new Exception("Wave eye transition");
                    if(Mathf.Abs(view.WaterClearance+.03f)>.0001f)
                        throw new Exception("Stale wave clearance");
                    for(int j=-12;j<=12;j++)
                    {
                        Vector3 offset=new Vector3(j*.57f,0,1.2f);
                        float level=WindSwell.Height(view.Swell,new Vector2(offset.x,-offset.z));
                        if(view.SubmergedSource(offset,level+.02) || !view.SubmergedSource(offset,level-.02))
                            throw new Exception("Wrong local flare waterline");
                    }
                    if(view.SubmergedSource(Vector3.right*220,.01) ||
                        !view.SubmergedSource(Vector3.right*220,-.01)) throw new Exception("Distant water plane");
                }
            }
            finally
            {
                cam.targetTexture=null;
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
            }
        }

        private static void TestWaterSamples()
        {
            const int width = 320, height = 180;
            if (!SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf))
                throw new Exception("Water sampling requires half-float targets");
            var cam = NewCamera(0.25f, 250000);
            cam.depthTextureMode = DepthTextureMode.Depth;
            cam.cullingMask = 1 << 28;
            var sun = NewLight();
            var view = new PlanetView { Name = "Kerbin", RadiusKm = medium.GroundRadius, Medium = medium,
                Luts = luts, UseDepth = true, Surface = new Vector4(1,0,0,0), WaterEast = Vector3.right, Time = 31 };

            // Standard supplies a depth pass. Emission keeps the receivers visible below the horizon.
            GameObject Receiver(Vector3 position, Vector3 size, Color emission)
            {
                var mesh = GameObject.CreatePrimitive(PrimitiveType.Cube);
                garbage.Add(mesh);
                mesh.layer = 28;
                mesh.transform.position = position;
                mesh.transform.localScale = size;
                var material = new Material(Shader.Find("Standard")) { color = Color.black };
                garbage.Add(material);
                material.EnableKeyword("_EMISSION");
                material.SetColor("_EmissionColor", emission);
                mesh.GetComponent<Renderer>().sharedMaterial = material;
                return mesh;
            }
            var near = Receiver(new Vector3(-5,-6,12), new Vector3(7,5,1), new Color(1,0.28f,0.08f));
            var far = Receiver(new Vector3(24,-11,60), new Vector3(32,16,1), new Color(0.12f,0.8f,1));
            var floor = Receiver(new Vector3(0,-5,24), new Vector3(26,1,17), new Color(0.85f,0.55f,0.25f));

            byte[] Capture(string name, float altitude, float down, float solarY, bool fft,
                bool calm = false, bool targets = true, bool hdr = true, bool composite = true, bool? gamma = null)
            {
                near.SetActive(targets && altitude < 0);
                far.SetActive(targets && altitude < 0);
                floor.SetActive(targets && altitude == 16);
                cam.transform.position = Vector3.up * altitude;
                cam.transform.rotation = Quaternion.Euler(down, 0, 0);
                cam.fieldOfView = 57;
                cam.allowHDR = hdr;
                view.SunDir = new Vector3(0, solarY, Mathf.Sqrt(1 - solarY * solarY));
                sun.transform.rotation = Quaternion.LookRotation(-view.SunDir);
                view.CameraPosKm = Vector3.up * (medium.GroundRadius + altitude * 0.001f);
                view.OceanOrigin = new Vector4(0,0,altitude,1);
                view.SeaState = calm ? new Vector4(0,0,3.8f,2.1f) : new Vector4(6.8f,1.3f,3.8f,2.1f);
                WindSwell.Advance(view.Swell, new Vector2(view.SeaState.x,view.SeaState.y), 9.81f, Vector2.zero, 0);
                var rt = new RenderTexture(width, height, 24, hdr ? RenderTextureFormat.ARGBHalf :
                    RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                var cb = new CommandBuffer { name = "Water sampling regression" };
                try
                {
                    cam.targetTexture = rt;
                    var settings = Settings();
                    settings.DisableOceanSpectrum = !fft;
                    settings.HdrTarget = hdr;
                    if (gamma.HasValue) settings.GammaTarget = gamma.Value;
                    PlanetPasses.SetCamera(cb, cam, settings);
                    if (composite) PlanetPasses.DrawAtmosphere(cb, atmoMaterial, view, cam, settings);
                    cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                    cam.Render();
                    var raw = ReadCloudDepthBytes(rt, hdr ? TextureFormat.RGBAHalf : TextureFormat.RGBA32);
                    if (hdr)
                        for (int i = 0; i < raw.Length; i += 2)
                            if ((BitConverter.ToUInt16(raw, i) & 0x7c00) == 0x7c00)
                                throw new Exception("Non-finite water sample in " + name);
                    File.WriteAllBytes(Path.Combine(outDir, "water-samples-" + name + (hdr ? ".rgba16f" : ".rgba8")), raw);
                    if (name.StartsWith("glint-")) SaveRT(rt,"water-"+name+".png",1f);
                    return raw;
                }
                finally
                {
                    cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                    cb.Release();
                    cam.targetTexture = null;
                    rt.Release();
                    UnityEngine.Object.DestroyImmediate(rt);
                }
            }

            // Each half contains one isolated submerged receiver. The far one spans all seven beam bins.
            void CheckBoth(string name, byte[] a, byte[] b)
            {
                int left = 0, right = 0;
                for (int i = 0; i < a.Length; i += 8)
                    for (int c = 0; c < 6; c++)
                        if (a[i+c] != b[i+c])
                        {
                            if ((i / 8) % width < width / 2) left++; else right++;
                            break;
                        }
                if (left < 32 || right < 32) throw new Exception($"Water {name} inactive: {left}/{right}");
                Debug.Log($"[ReAtmoTest] water {name} changed {left}/{right} pixels");
            }

            const float day = 0.57f, dark = -0.15f;
            Capture("surface-lit", 16, 40, day, true);
            var night = Capture("surface-dark", 16, 40, dark, true);
            CheckBoth("shallow receiver", night, Capture("surface-empty", 16, 40, dark, true, targets: false));
            Capture("grazing", 115, 7, 0.156f, true);
            Capture("high", 30000, 22, 0.375f, false);
            // At 8.5 km over Kerbin, a sun 18 degrees up reflects about
            // 22 degrees below level. Both strips stay below the sea limb.
            foreach (bool gamma in new[] { true,false })
            {
                string id = gamma ? "glint-gamma" : "glint-linear";
                var pixels = Capture(id,8500,22,.31f,false,hdr:false,gamma:gamma);
                int clipped = 0;
                double centre = 0, sides = 0;
                for (int y=height/2-8; y<height/2+8; y++)
                {
                    for (int x=-32; x<32; x++)
                    {
                        int k = (y*width+width/2+x)*4;
                        if (pixels[k]>=250 && pixels[k+1]>=250 && pixels[k+2]>=250) clipped++;
                        double luma = .213*pixels[k]+.715*pixels[k+1]+.072*pixels[k+2];
                        if (x>=-4 && x<4) centre += luma/128;
                        if (x<-28 || x>=28) sides += luma/128;
                    }
                }
                Debug.Log($"[ReAtmoTest] water {id} centre={centre:F2} flanks={sides:F2} clipped={clipped}/1024");
                if (clipped>10 || centre<sides+4)
                    throw new Exception("Clipped or missing distant sun path: "+id);
            }
            Capture("glint-hdr",8500,22,.31f,false,gamma:false);
            var lit = Capture("below-lit", -4, 5, day, true);
            var darkWater = Capture("below-dark", -4, 5, dark, true);
            CheckBoth("submerged depth", darkWater, Capture("below-empty", -4, 5, dark, true, targets: false));
            CheckBoth("twilight", darkWater, Capture("below-dim", -4, 5, -0.025f, true));
            Capture("below-calm", -4, 5, day, true, calm: true);
            CheckBoth("spectrum", lit, Capture("below-legacy", -4, 5, day, false));
            Capture("below-calm-legacy", -4, 5, day, false, calm: true);
            Capture("surface-dark-legacy", 16, 40, dark, false, hdr: false);
            Capture("below-dark-legacy", -4, 5, dark, false, hdr: false);

            // Simulate a near pass with cleared depth over a coloured far pass.
            // The near camera owns only the two receivers, at either side of
            // the old -12 m fast-path boundary.
            cam.backgroundColor = new Color(.72f,.12f,.55f);
            view.ApplyBackground = false;
            foreach (int metres in new[]{11,13})
            {
                string id="split-"+metres;
                var farColour=Capture(id+"-control",-metres,-10,day,false,targets:false,composite:false);
                var empty=Capture(id+"-empty",-metres,-10,day,false,targets:false);
                for(int j=0;j<empty.Length;j++)
                    if(empty[j]!=farColour[j]) throw new Exception("Near water pass overwrote far colour at "+metres);
                var raw=Capture(id+"-raw",-metres,-10,day,false,composite:false);
                CheckBoth(id,raw,Capture(id+"-wet",-metres,-10,day,false));
            }
        }

        private static void ReferenceViews(bool probe = false)
        {
            drawFlare = false;
            var cam = NewCamera(0.25f,250000);
            cam.depthTextureMode = DepthTextureMode.Depth;
            cam.fieldOfView = 49;
            var view = new PlanetView { Name = "Earth", RadiusKm = medium.GroundRadius, Medium = medium,
                Luts = luts, UseDepth = true, SunDir = new Vector3(-0.62f,0.57f,-0.53f).normalized };
            var sun = NewLight();
            sun.transform.rotation = Quaternion.LookRotation(-view.SunDir);
            var aircraft = new GameObject("Waterline observer target");
            garbage.Add(aircraft);
            var hiVis = new Material(Shader.Find("Standard")) { color = new Color(0.85f,0.22f,0.028f) };
            var wingFinish = new Material(Shader.Find("Standard")) { color = new Color(0.86f,0.87f,0.84f) };
            garbage.Add(hiVis);
            garbage.Add(wingFinish);

            void Surface(PrimitiveType kind, Vector3 position, Vector3 size, Material material)
            {
                GameObject mesh = GameObject.CreatePrimitive(kind);
                mesh.transform.SetParent(aircraft.transform,false);
                mesh.transform.localPosition = position;
                mesh.transform.localScale = size;
                mesh.GetComponent<Renderer>().sharedMaterial = material;
            }

            Surface(PrimitiveType.Sphere,new Vector3(0,0,0),new Vector3(3.2f,1.35f,16),hiVis);
            Surface(PrimitiveType.Cube,new Vector3(0,0,0.7f),new Vector3(21,0.24f,3.4f),wingFinish);
            Surface(PrimitiveType.Cube,new Vector3(0,0,-4.8f),new Vector3(5.6f,0.14f,1.5f),wingFinish);
            view.Surface = new Vector4(1,0,0,0);
            view.WaterEast = Vector3.right;
            view.SeaState = new Vector4(6.8f,1.3f,3.8f,2.1f);
            for (int i = 0; i < (probe ? 8 : 12); i++)
            {
                float depth = probe ? 4.9f : 0.2f + 0.47f * i;
                aircraft.transform.position = new Vector3(0,-depth,0);
                aircraft.transform.rotation = Quaternion.Euler(0,-22 + (probe ? 0 : 1.35f * i),1.5f);
                bool near = i < (probe ? 4 : 8);
                cam.transform.position = near ? new Vector3(8,16,-23) : new Vector3(45,620,-178);
                cam.fieldOfView = near ? 50 : 6.2f;
                cam.transform.LookAt(Vector3.zero);
                view.CameraPosKm = Vector3.up * medium.GroundRadius + cam.transform.position * 0.001f;
                view.OceanOrigin = new Vector4(0,0,cam.transform.position.y,1);
                view.Time = 31 + (probe ? 0 : i*0.18f);
                WindSwell.Advance(view.Swell,new Vector2(6.8f,1.3f),9.81f,Vector2.zero,!probe && i > 0 ? 0.18f : 0);
                Render(probe ? $"water-probe-{i:00}" : $"dynamic-waterline-{i:00}",cam,view);
            }
            aircraft.SetActive(false);
            if (probe) return;
            view.Surface = Vector4.zero;
            view.OceanOrigin = Vector4.zero;
            cam.transform.position = Vector3.zero;
            view.CameraPosKm = Vector3.up * (medium.GroundRadius + 0.023f);
            cam.fieldOfView = 60;
            cam.transform.rotation = Quaternion.LookRotation(new Vector3(0,0.24f,1));
            var veil = new VolumeCloudLayer { Name = "Twilight stratocumulus", BottomKm = 1.12f, ThicknessKm = 0.88f,
                ShapeSizeKm = 1.92f, DetailSizeKm = 0.17f, Density = 4.25f, Shafts = 1, ShadowStrength = 0.9f,
                Flat = new FlatCloudLayer { Name = "Broken twilight deck", AltitudeKm = 1.56f,
                    ThicknessKm = 0.88f, ShellRadiusM = medium.GroundRadius*1000+1560,
                    Coverage = 0.73f, Erosion = 0.49f, BaseFrequency = 8.2f, Seed = 7.85f } };
            try
            {
                view.Volumes.Add(veil);
                for (int i = 0; i < 8; i++)
                {
                    view.Time = 300 + i * 11.0;
                    view.SunDir = new Vector3(0.60f-i*0.044f,0.09f-i*0.016f,1).normalized;
                    Render($"dynamic-twilight-{i:00}",cam,view);
                }
            }
            finally
            {
                view.Volumes.Clear();
                veil.Release();
            }

            cam.transform.rotation = Quaternion.LookRotation(new Vector3(0,0.24f,1));
            view.AirOptics = new Vector4(0,0,0,1);
            view.Weather = new Vector4(0.57f,0,0,0);
            for (int i = 0; i < 9; i++)
            {
                int lighting = i == 8 ? 4 : i;
                float elevation = Mathf.Lerp(19,44,lighting/8f) * Mathf.Deg2Rad;
                view.SunDir = new Vector3(0.13f*Mathf.Sin(lighting*0.25f),Mathf.Sin(elevation),-Mathf.Cos(elevation)).normalized;
                view.SunColor = Color.white * (i == 8 ? 0 : 1);
                view.Time = 635 + i*0.28f;
                Render($"dynamic-rainbow-{i:00}",cam,view);
            }
        }

        private static void CryogenicViews()
        {
            var cam = NewCamera(0.2f, 2000000);
            cam.depthTextureMode = DepthTextureMode.Depth;
            cam.fieldOfView = 43;
            cam.transform.position = new Vector3(25,24,-67);
            cam.transform.LookAt(new Vector3(1,24,0));
            var sun = NewLight();
            Vector3 towardSun = new Vector3(-0.45f,0.55f,-0.71f).normalized;
            sun.transform.rotation = Quaternion.LookRotation(-towardSun);
            sun.intensity = 1.25f;
            var vessel = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            vessel.transform.localScale = new Vector3(8.9f,22,8.9f);
            vessel.transform.position = new Vector3(0,22,0);
            var metal = new Material(Shader.Find("Standard")) { color = new Color(0.21f,0.24f,0.28f) };
            metal.SetFloat("_Metallic",0.32f);
            metal.SetFloat("_Glossiness",0.70f);
            vessel.GetComponent<Renderer>().sharedMaterial = metal;
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.transform.localScale = new Vector3(75,1,75);
            var concrete = new Material(Shader.Find("Standard")) { color = new Color(0.21f,0.22f,0.24f) };
            ground.GetComponent<Renderer>().sharedMaterial = concrete;
            garbage.Add(vessel);
            garbage.Add(metal);
            garbage.Add(ground);
            garbage.Add(concrete);
            var coating = Mat(CryogenicPass.ShaderName);
            var block = new MaterialPropertyBlock();
            var view = new PlanetView { Name = "Earth", RadiusKm = medium.GroundRadius, Medium = medium,
                Luts = luts, SunDir = towardSun, UseDepth = true, FlightTrails = new TrailSegments() };
            view.CameraPosKm = Vector3.up * medium.GroundRadius + cam.transform.position * 0.001f;
            var mesh = vessel.GetComponent<MeshFilter>().sharedMesh;
            drawFlare = false;
            float frost = 0;
            try
            {
                for (int i = 0; i < 12; i++)
                {
                    float age = i < 8 ? -1 : (i - 8) * 0.63f;
                    float liquid = Mathf.Min(0.97f,0.18f + 0.14f * i);
                    float previous = frost;
                    frost = CryogenicPass.FrostLine(frost,liquid,0.69f,1.4f);
                    if (frost < previous || frost > liquid + 0.001)
                        throw new Exception("Tank frost front must track liquid fill");
                    view.Time = 11 + 0.63f * i;
                    view.FlightTrails.Clear();
                    for (int vent = 0; vent < 2; vent++)
                    {
                        Vector3 nozzle = new Vector3(4.17f,vent == 0 ? 19 : 36,-1.2f);
                        Vector3 Vapor(float u) => (nozzle - cam.transform.position + new Vector3(9.5f*u,
                            -3.3f*u*u + 0.47f*Mathf.Sin(9*u - i*0.34f)*u, 6.2f*u*u)) * 0.001f;
                        for (int j = 0; j < 8; j++)
                        {
                            float a = j/8f, b = (j+1)/8f;
                            view.FlightTrails.Add(Vapor(a),Vapor(b),0.00029f + a*0.0011f,0.00029f + b*0.0011f,
                                (2.5f-a*1.8f) * (i > 10 ? 0.5f : 1),true,a*4f,vent*4.31f);
                        }
                    }
                    testBeforeAir = buffer =>
                    {
                        CryogenicPass.Frost(buffer,coating,block,mesh,vessel.transform.localToWorldMatrix,0,
                            Vector3.zero,Vector3.up,44,Mathf.Max(0,frost - Mathf.Max(age,0)*0.43f),0.87f,towardSun);
                        CryogenicPass.Ice(buffer,coating,block,Vector3.zero,Vector3.up,Vector3.right,
                            new Vector3(4,0,0),4.45f,43,age,0.95f,towardSun,1);
                    };
                    Render($"dynamic-cryogenic-{i:00}",cam,view);
                }
            }
            finally
            {
                testBeforeAir = null;
                vessel.SetActive(false);
                ground.SetActive(false);
                sun.enabled = false;
            }
        }

        private static void TestFlatCloudBounds()
        {
            var camera = NewCamera(0.2f,2000000);
            camera.fieldOfView = 58;
            var target = new RenderTexture(480,270,0);
            camera.targetTexture = target;
            garbage.Add(target);
            var view = new PlanetView { RadiusKm = medium.GroundRadius, Medium = medium, Luts = luts };
            var highest = new FlatCloudLayer { AltitudeKm = medium.Height * 1.18f };
            var lower = new FlatCloudLayer { AltitudeKm = 0.6f };
            int visible = 0;
            for (int i = 0; i < 384; i++)
            {
                Vector3 bearing = Quaternion.Euler((i % 30) * 7, i * 17, 0) * Vector3.forward;
                view.CameraPosKm = bearing * (view.RadiusKm + medium.Height + (i % 12) * 97);
                view.AtmosphereFrame = Matrix4x4.Scale(i % 2 == 0 ? Vector3.one : new Vector3(0.84f,1,0.84f));
                camera.transform.rotation = Quaternion.LookRotation(Quaternion.AngleAxis(i % 119,Vector3.up) * -bearing);
                view.Clouds.Add(lower);
                view.Clouds.Add(highest);
                bool populated = PlanetPasses.IsVisible(view,camera);
                view.Clouds.Clear();
                bool early = PlanetPasses.IsVisible(view,camera,view.RadiusKm+highest.AltitudeKm);
                if (populated != early) throw new Exception("Flat cloud pre-cull changed visibility");
                if (early) visible++;
            }
            if (visible == 0 || visible == 384) throw new Exception("Flat cloud pre-cull fixture has no boundary cases");
            camera.targetTexture = null;
            Debug.Log($"[ReAtmoTest] flat cloud pre-cull matched populated bounds in 384 cases ({visible} visible)");
        }

        private static void CloudDensityViews()
        {
            var cam = NewCamera(0.2f, 300000);
            cam.cullingMask = 0;
            cam.fieldOfView = 54;
            cam.transform.position = Vector3.up * 200;
            cam.transform.rotation = Quaternion.Euler(-16, 0, 0);
            var view = new PlanetView
            {
                Name = "Kerbin", RadiusKm = medium.GroundRadius, Medium = medium, Luts = luts,
                CameraPosKm = Vector3.up * (medium.GroundRadius + 0.2f),
                SunDir = new Vector3(0.55f, 0.68f, -0.48f).normalized, Time = 0
            };
            const int side = 512;
            var map = new Texture2D(side, side, TextureFormat.RGBA32, true, true);
            var texels = new Color32[side * side];
            byte[] bins = { 103, 104, 117, 118, 124, 125, 145, 180, 235, 235 };
            bool oldFlare = drawFlare, oldWind = WindField.Enabled;
            drawFlare = false;
            WindField.Enabled = true;
            try
            {
                // Keep the volume pass in the reference so atmospheric jitter is identical.
                // At coverage 0.5, red 111 gives 0.10562 before wind (at most 0.13414
                // after it). Red 124 gives 0.17684 in still air. Both are empty.
                Color32[] reference = null;
                foreach (string mode in new[] { "zero", "empty-wind", "empty-still", "liquid", "typed-tiled", "ice" })
                {
                    bool empty = mode.StartsWith("empty-", StringComparison.Ordinal);
                    bool tiled = mode == "typed-tiled";
                    int value = mode == "zero" ? 0 : mode == "empty-wind" ? 111 : empty ? 124 : -1;
                    for (int x = 0; x < side; x++)
                        texels[x] = new Color32(value < 0 ? bins[(x + 9) % bins.Length] : (byte)value, 160, 0, 255);
                    for (int y = 1; y < side; y++) Array.Copy(texels, 0, texels, y * side, side);
                    map.SetPixels32(texels);
                    map.Apply();
                    var layer = new VolumeCloudLayer
                    {
                        Name = mode, ShapeSizeKm = 4.2f, DetailSizeKm = 0.36f, Density = 6,
                        Flat = new FlatCloudLayer
                        {
                            AltitudeKm = 3.25f, ThicknessKm = 3.5f, Coverage = 0.5f, CoverageMap = map,
                            WindSpeed = mode == "empty-still" ? 0 : 14, WeatherTypes = tiled || mode == "ice",
                            Cirrus = mode == "ice", ShellRadiusM = (view.RadiusKm + 3.25f) * 1000
                        }
                    };
                    view.Volumes.Add(layer);
                    try
                    {
                        // Supply exact octahedral values without BaseWeather's procedural perturbation.
                        // At time zero EnsureCoverage reuses this map. The typed page is baked normally.
                        layer.Coverage = new RenderTexture(side, side, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                            { useMipMap = true, autoGenerateMips = true, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp };
                        var previous = RenderTexture.active;
                        try { Graphics.Blit(map, layer.Coverage); }
                        finally { RenderTexture.active = previous; }
                        layer.BakedPhase = 0;
                        Color32[] pixels = null;
                        Render("cloud-density-" + mode, cam, view, capture: p => pixels = p);
                        if (view.ShadowLayer != layer || view.ShaftStrength <= 0 ||
                            (tiled && SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8) && layer.LocalTile == null))
                            throw new Exception("Missing cloud density pass or page for " + mode);
                        if (mode == "zero") { reference = pixels; continue; }
                        int changed = 0;
                        for (int j = 0; j < pixels.Length; j++)
                        {
                            Color32 a = reference[j], b = pixels[j];
                            if (a.r != b.r || a.g != b.g || a.b != b.b) changed++;
                        }
                        Debug.Log($"[ReAtmoTest] cloud density {mode}: {changed} changed pixels, tiled={layer.LocalTile != null}");
                        if (empty ? changed != 0 : changed < pixels.Length / 100)
                            throw new Exception("Unexpected cloud density coverage for " + mode);
                    }
                    finally { view.Volumes.Clear(); layer.Release(); }
                }
            }
            finally
            {
                WindField.Enabled = oldWind;
                drawFlare = oldFlare;
                UnityEngine.Object.DestroyImmediate(map);
            }
        }

        // Pitch the very same centre scanline across the analytic limb. The
        // distant stretch of cloud appears on the sky side only. Neither the
        // opacity nor the optical centroid of the dense foreground should jump.
        private static void TestCloudHorizon()
        {
            const int width = 65, height = 17, scale = 2;
            const float altitude = 2.85f;
            var cam = NewCamera(0.21f, 750000);
            cam.fieldOfView = 1f;
            cam.depthTextureMode = DepthTextureMode.Depth;
            cam.cullingMask = 1 << 30;
            var blocker = GameObject.CreatePrimitive(PrimitiveType.Cube);
            garbage.Add(blocker);
            blocker.layer = 30;
            blocker.transform.localScale = new Vector3(3, 3, 1);
            var view = new PlanetView
            {
                Name = "Kerbin", RadiusKm = medium.GroundRadius, UnitsToKm = 0.001f,
                CameraPosKm = Vector3.up * (medium.GroundRadius + altitude),
                Medium = medium, Luts = luts, ApplyBackground = true, UseDepth = true,
                SunDir = new Vector3(0.43f, 0.47f, -0.77f).normalized
            };
            float dip = Mathf.Acos(view.RadiusKm / view.CameraPosKm.y) * Mathf.Rad2Deg;
            var deck = new VolumeCloudLayer
            {
                Name = "Horizon sheet", BottomKm = 1.52f, ThicknessKm = 3.96f,
                ShapeSizeKm = 12.2f, DetailSizeKm = 1.06f, Density = 9f,
                // Saturated stable sheet without an inversion or weather holes.
                Regime = new Vector4(0, 0, 1, 1),
                Flat = new FlatCloudLayer { AltitudeKm = 3.5f, ThicknessKm = 3.96f,
                    ShellRadiusM = (view.RadiusKm + 3.5f) * 1000, WeatherTypes = true,
                    Coverage = 1, CoverageMap = Texture2D.whiteTexture }
            };
            view.Volumes.Add(deck);
            var rt = new RenderTexture(width * scale, height * scale, 24, RenderTextureFormat.ARGB32);
            var light = new RenderTexture(width, height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var moments = new RenderTexture(width, height, 0,
                VolumeCloudPass.MomentFormat(SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf)),
                RenderTextureReadWrite.Linear);
            var cb = new CommandBuffer { name = "ReAtmo cloud horizon" };
            var previous = RenderTexture.active;
            try
            {
                if (!rt.Create() || !light.Create() || !moments.Create())
                    throw new Exception("Cannot allocate horizon test targets");
                cam.targetTexture = rt;
                cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                VolumeCloudPass.EnsureCoverage(volumeMaterial, deck, view.Time, 256);
                Vector2 Capture(int steps, float offset, bool obstructed)
                {
                    cam.transform.rotation = Quaternion.Euler(dip + offset, 0, 0);
                    blocker.SetActive(obstructed);
                    blocker.transform.position = cam.transform.forward * 12.5f;
                    blocker.transform.rotation = cam.transform.rotation;
                    cb.Clear();
                    var settings = Settings();
                    PlanetPasses.SetCamera(cb, cam, settings);
                    var clouds = new VolumeSettings { Steps = steps, Downscale = scale, StepLength = 12,
                        LightSteps = 1, Detail = true, DisableShafts = true };
                    if (!VolumeCloudPass.Draw(cb, volumeMaterial, view, cam, settings, clouds))
                        throw new Exception("Horizon test did not record the volume pass");
                    cb.CopyTexture(new RenderTargetIdentifier(ShaderIds.VolBuffer0), new RenderTargetIdentifier(light));
                    cb.CopyTexture(new RenderTargetIdentifier(ShaderIds.VolBuffer1), new RenderTargetIdentifier(moments));
                    VolumeCloudPass.ReleaseBuffers(cb, view);
                    cam.Render();
                    var rgba = ReadCloudDepthBytes(light, TextureFormat.RGBAHalf);
                    var depth = ReadCloudDepthBytes(moments, TextureFormat.RGBAHalf);
                    float through = 0, distance = 0, mass = 0;
                    for (int x = 0; x < width; x++)
                    {
                        int i = ((height / 2) * width + x) * 8;
                        through += Mathf.HalfToFloat(BitConverter.ToUInt16(rgba, i + 6));
                        distance += Mathf.HalfToFloat(BitConverter.ToUInt16(depth, i));
                        mass += Mathf.HalfToFloat(BitConverter.ToUInt16(depth, i + 2));
                    }
                    if (!(mass > 0)) throw new Exception("Empty cloud horizon scanline");
                    return new Vector2(through / width, distance / mass);
                }
                foreach (int steps in new[] { 52, 104 })
                {
                    var sea = Capture(steps, 0.03f, false);
                    var sky = Capture(steps, -0.03f, false);
                    var near = Capture(steps, -0.03f, true);
                    Debug.Log($"[ReAtmoTest] cloud-horizon steps={steps} (transmission, km) sea={sea:F4} sky={sky:F4} near={near:F4}");
                    if (!(sea.x < 0.035f && sky.x < 0.035f && Mathf.Abs(sea.x - sky.x) < 0.015f &&
                        sea.y > 0 && sky.y > 0 && Mathf.Max(sea.y, sky.y) < 0.24f && Mathf.Abs(sea.y - sky.y) < 0.025f))
                        throw new Exception("Near-cloud extinction changed across the horizon");
                    if (!(near.x > 0.65f && near.x < 1 && near.y > 0 && near.y < 0.013f))
                        throw new Exception("The 12 m foreground object failed to clip the cloud");
                }
            }
            finally
            {
                cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                cb.Release();
                cam.targetTexture = null;
                RenderTexture.active = previous;
                deck.Release();
                foreach (var target in new[] { rt, light, moments })
                {
                    target.Release();
                    UnityEngine.Object.DestroyImmediate(target);
                }
            }
        }

        // A saturated, stationary sheet removes weather fronts from the
        // measurement. Move through the former reconstruction cutoff with
        // identical projection. The real limb and both shell legs remain in view.
        private static void TestCloudBands()
        {
            const int width = 320, height = 180;
            var cam = NewCamera(.21f, 750000);
            cam.fieldOfView = 18;
            cam.cullingMask = 0;
            cam.transform.rotation = Quaternion.Euler(Mathf.Acos(1f / 1.12f) * Mathf.Rad2Deg + 6, 0, 0);
            var view = new PlanetView
            {
                Name = "Kerbin", RadiusKm = medium.GroundRadius, UnitsToKm = .001f,
                Medium = medium, Luts = luts, ApplyBackground = true, UseDepth = false,
                SunDir = new Vector3(.53f, .64f, -.56f).normalized, Time = 730
            };
            var deck = new VolumeCloudLayer
            {
                Name = "Upper air", BottomKm = 1.52f, ThicknessKm = 3.96f,
                ShapeSizeKm = 12.2f, DetailSizeKm = 1.06f, Density = 2.8f,
                Regime = new Vector4(.65f, 0, 1, 1),
                Flat = new FlatCloudLayer { AltitudeKm = 3.5f, ThicknessKm = 3.96f,
                    ShellRadiusM = (view.RadiusKm + 3.5f) * 1000, WeatherTypes = true,
                    Coverage = 1, CoverageMap = Texture2D.whiteTexture }
            };
            view.Volumes.Add(deck);
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var cb = new CommandBuffer { name = "ReAtmo upper air cloud bands" };
            var previous = RenderTexture.active;
            try
            {
                if (!target.Create()) throw new Exception("Cloud band target unavailable");
                cam.targetTexture = target;
                cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                VolumeCloudPass.EnsureCoverage(volumeMaterial, deck, view.Time, 256);
                foreach (int scale in new[] { 2, 4 })
                foreach (bool lit in new[] { false, true })
                {
                    // White background with zero exposure isolates the actual
                    // reconstructed transmittance. Black isolates scattered light.
                    cam.backgroundColor = lit ? Color.black : Color.white;
                    var settings = Settings();
                    settings.GammaTarget = false;
                    if (!lit) settings.Exposure = 0;
                    var clouds = new VolumeSettings { Steps = 64, Downscale = scale,
                        StepLength = 12, LightSteps = 6, Detail = true, DisableShafts = true };
                    string label = "cloud-bands-" + scale + (lit ? "-light" : "-through");
                    Color32[] last = null;
                    for (int frame = 0; frame < 4; frame++)
                    {
                        float altitude = view.RadiusKm * .12f + (frame - 1.5f) * .02f;
                        view.CameraPosKm = Vector3.up * (view.RadiusKm + altitude);
                        cam.transform.position = Vector3.up * (altitude * 1000);
                        cb.Clear();
                        PlanetPasses.SetCamera(cb, cam, settings);
                        if (!VolumeCloudPass.Draw(cb, volumeMaterial, view, cam, settings, clouds))
                            throw new Exception("Upper-air cloud pass unavailable");
                        VolumeCloudPass.Composite(cb, volumeMaterial, view, cam, settings);
                        cam.Render();
                        Color32[] pixels = null;
                        SaveRT(target, label + "-" + frame + ".png", 1, capture: p => pixels = p);
                        // Stay below the limb for the stripe metric. The visible
                        // sky/cloud edge is a real discontinuity, not a defect.
                        float maxJump = 0, motion = 0, signal = 0;
                        int rows = 0;
                        for (int y = height / 3; y < 2 * height / 3; y++)
                        {
                            float row = 0, change = 0;
                            for (int x = width / 4; x < 3 * width / 4; x++)
                            {
                                int i = y * width + x;
                                row += pixels[i].g - pixels[i - width].g;
                                signal += lit ? pixels[i].g : 255 - pixels[i].g;
                                if (last != null) change += Math.Abs(pixels[i].g - last[i].g);
                            }
                            maxJump = Mathf.Max(maxJump, Mathf.Abs(row) / (width / 2));
                            motion = Mathf.Max(motion, change / (width / 2));
                            rows++;
                        }
                        float mean = signal / (rows * width / 2);
                        Debug.Log($"[ReAtmoTest] {label} frame={frame} signal={mean:F2} rowJump={maxJump:F2} motion={motion:F2}");
                        if (mean < (lit ? 3 : 80) || maxJump > 24 || motion > 9)
                            throw new Exception("Upper-air cloud stripe or discontinuity: " + label);
                        last = pixels;
                    }
                }
            }
            finally
            {
                cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                cb.Release();
                cam.targetTexture = null;
                RenderTexture.active = previous;
                deck.Release();
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
            }
        }

        private static void TestCloudDepth()
        {
            const int width = 481, height = 271;
            if (!SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ||
                (SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) == 0)
                throw new Exception("Cloud-depth test requires half-float targets and exact texture copies");

            var cam = NewCamera(0.25f, 180000);
            cam.fieldOfView = 52;
            cam.transform.position = Vector3.up * 1630;
            cam.transform.rotation = Quaternion.Euler(-1, 0, 0);
            cam.depthTextureMode = DepthTextureMode.Depth;
            cam.backgroundColor = new Color(0.035f, 0.063f, 0.11f, 1);
            var solid = GameObject.CreatePrimitive(PrimitiveType.Cube);
            garbage.Add(solid);
            solid.transform.position = cam.transform.position + new Vector3(-105, 0, 310);
            solid.transform.localScale = new Vector3(240, 190, 35);
            solid.transform.rotation = Quaternion.Euler(0, 0, -11);
            var rock = new Material(Shader.Find("Standard")) { color = new Color(0.46f, 0.24f, 0.13f) };
            garbage.Add(rock);
            solid.GetComponent<Renderer>().sharedMaterial = rock;

            var view = new PlanetView
            {
                Name = "Kerbin", RadiusKm = medium.GroundRadius, UnitsToKm = 0.001f,
                CameraPosKm = Vector3.up * (medium.GroundRadius + 1.63f),
                Medium = medium, Luts = luts, ApplyBackground = true, Time = 730,
                SunDir = new Vector3(0.43f, 0.47f, -0.77f).normalized
            };

            VolumeCloudLayer Deck(string name, float bottom, float thickness, float seed, float density, Color tint)
            {
                float center = bottom + thickness * 0.5f;
                return new VolumeCloudLayer
                {
                    Name = name, BottomKm = bottom, ThicknessKm = thickness, Density = density,
                    ShapeSizeKm = 1.8f, DetailSizeKm = 0.22f, Erosion = 0.18f, MinTop = 0.55f,
                    Flat = new FlatCloudLayer
                    {
                        AltitudeKm = center, ThicknessKm = thickness, ShellRadiusM = (view.RadiusKm + center) * 1000,
                        Coverage = 0.95f, CoverageMap = Texture2D.whiteTexture, Seed = seed, Tint = tint
                    }
                };
            }

            var lower = Deck("Lower", 0.7f, 0.70f, 6.3f, 5.5f, new Color(0.87f, 0.95f, 1));
            var upper = Deck("Upper", 2.05f, 1.60f, 15.1f, 4.3f, new Color(1, 0.92f, 0.81f));
            view.Volumes.Add(upper);
            view.Volumes.Add(lower);
            RenderTexture previous = RenderTexture.active;
            try
            {
                foreach (VolumeCloudLayer layer in view.Volumes)
                    VolumeCloudPass.EnsureCoverage(volumeMaterial, layer, view.Time, 256);

                byte[] Capture(string name, int scale, bool depth, bool mesh = false)
                {
                    int w = width / scale, h = height / scale;
                    var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                    var light = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                    var moments = new RenderTexture(w, h, 0,
                        VolumeCloudPass.MomentFormat(SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf)),
                        RenderTextureReadWrite.Linear);
                    var cb = new CommandBuffer { name = "ReAtmo cloud depth test" };
                    try
                    {
                        rt.Create();
                        light.Create();
                        moments.Create();
                        cam.targetTexture = rt;
                        view.UseDepth = depth;
                        view.UseMeshSurface = mesh;
                        view.AtmosphereFrame = mesh ? Matrix4x4.Scale(new Vector3(1.04f, 1, 0.98f)) : Matrix4x4.identity;
                        var settings = Settings();
                        var clouds = new VolumeSettings
                        {
                            Downscale = scale, Steps = 40, LightSteps = 3, StepLength = 22,
                            Detail = true, NearDetail = true, CoverageSize = 256,
                            GroundShadow = false, DisableShafts = true
                        };
                        PlanetPasses.SetCamera(cb, cam, settings);
                        if (!VolumeCloudPass.Draw(cb, volumeMaterial, view, cam, settings, clouds) || !view.CloudBuffer)
                            throw new Exception("Cloud-depth fixture did not record the volume pass");
                        cb.CopyTexture(new RenderTargetIdentifier(ShaderIds.VolBuffer0), new RenderTargetIdentifier(light));
                        cb.CopyTexture(new RenderTargetIdentifier(ShaderIds.VolBuffer1), new RenderTargetIdentifier(moments));
                        cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                        PlanetPasses.DrawAtmosphere(cb, atmoMaterial, view, cam, settings);

                        cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                        cam.Render();
                        byte[] lightPixels = ReadCloudDepthBytes(light, TextureFormat.RGBAHalf);
                        byte[] momentPixels = ReadCloudDepthBytes(moments, TextureFormat.RGBAHalf);
                        if (lightPixels.Length != w * h * 8 || momentPixels.Length != w * h * 8)
                            throw new Exception("Unexpected half-float cloud-depth target size");
                        int marched = 0;
                        int attenuated = 0;
                        for (int i = 0; i < momentPixels.Length; i += 8)
                        {
                            int weight = BitConverter.ToUInt16(momentPixels, i + 2);
                            if (weight > 0x0100 && weight < 0x7c00) marched++;
                            if (BitConverter.ToUInt16(lightPixels, i + 6) < 0x3bff) attenuated++;
                        }
                        if (marched < 24 || attenuated < 24)
                            throw new Exception($"Cloud-depth {name} produced empty cloud buffers: {marched}/{attenuated}");

                        string file = "cloud-depth-" + name;
                        File.WriteAllBytes(Path.Combine(outDir, file + "-light.rgba16f"), lightPixels);
                        File.WriteAllBytes(Path.Combine(outDir, file + "-moments.rgba16f"), momentPixels);
                        File.WriteAllBytes(Path.Combine(outDir, file + "-composite.rgba8"),
                            ReadCloudDepthBytes(rt, TextureFormat.RGBA32));
                        SaveRT(rt, file + ".png", 1);
                        Debug.Log($"[ReAtmoTest] cloud-depth {name}: {w}x{h}, marched={marched}, attenuated={attenuated}");
                        return momentPixels;
                    }
                    finally
                    {
                        cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                        cb.Release();
                        cam.targetTexture = null;
                        foreach (RenderTexture target in new[] { rt, light, moments })
                        {
                            target.Release();
                            UnityEngine.Object.DestroyImmediate(target);
                        }
                    }
                }

                Capture("depth-1", 1, true);
                byte[] depthMoments = Capture("depth-2", 2, true);
                Capture("depth-4", 4, true);
                Capture("mesh-oblate-2", 2, true, mesh: true);
                byte[] noDepth = Capture("no-depth-2", 2, false);
                int changed = 0;
                for (int i = 0; i < depthMoments.Length; i += 8)
                    if (BitConverter.ToUInt16(depthMoments, i + 2) != BitConverter.ToUInt16(noDepth, i + 2)) changed++;
                if (changed < 24) throw new Exception("Opaque geometry did not influence coarse cloud depth");
                Debug.Log($"[ReAtmoTest] cloud-depth depth control changed {changed} coarse moment pixels");
            }
            finally
            {
                RenderTexture.active = previous;
                lower.Release();
                upper.Release();
            }
        }

        private static byte[] ReadCloudDepthBytes(RenderTexture target, TextureFormat format)
        {
            RenderTexture previous = RenderTexture.active;
            var pixels = new Texture2D(target.width, target.height, format, false, true);
            try
            {
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0, false);
                return pixels.GetRawTextureData<byte>().ToArray();
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(pixels);
            }
        }

        // Use a fully developed liquid deck, then remove it. Keeping the
        // camera and the surface colour fixed isolates settled snow from the
        // existing orbital precipitation veil and from the local rain chart.
        private static void TestOrbitSnow()
        {
            foreach(bool earth in new[]{false,true})
            {
                if(earth)
                {
                    luts.Release();
                    medium=new AtmosphereMedium
                    {
                        GroundRadius=6371,Height=125,RayleighScaleHeight=8,MieScaleHeight=1.2f,
                        RayleighScattering=new Vector3(.0464f,.1085f,.2648f)/8f,
                        MieScattering=Vector3.one*.013f/1.2f,MieExtinction=Vector3.one*.015f/1.2f,
                        Absorption=new Vector3(.00975f,.0282f,.0013f)/15,AbsorptionCenter=25,AbsorptionHalfWidth=15
                    };
                    luts=new AtmosphereLuts();
                    luts.Build(lutMaterial,medium);
                }
                var cam=NewCamera(.18f,2000000);
                cam.fieldOfView=35;
                cam.depthTextureMode=DepthTextureMode.Depth;
                cam.cullingMask=1<<28;
                const int size=192;
                var rt=new RenderTexture(size,size,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
                cam.targetTexture=rt;
                var layer=new VolumeCloudLayer
                {
                    Flat=new FlatCloudLayer { Coverage=.55f, WindSpeed=0, Evolution=0 },
                    ThicknessKm=4, Density=48, Erosion=0, MinTop=1, BakedPhase=0,
                    Coverage=new RenderTexture(128,128,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear)
                    { useMipMap=true,autoGenerateMips=true }
                };
                layer.Coverage.Create();
                var view=new PlanetView { Name=earth?"Earth":"Kerbin",RadiusKm=medium.GroundRadius,
                    Medium=medium,Luts=luts,Storm=new StormField(),StormLayer=layer,
                    SunDir=Vector3.back,WaterEast=Vector3.right,Time=1000,GroundKelvin=252,FreezeFraction=1 };
                var land=new Color(.38f,.29f,.16f);
                var plane=GameObject.CreatePrimitive(PrimitiveType.Cube);
                garbage.Add(plane);
                plane.layer=28;
                var paint=Mat("Standard");
                paint.color=Color.black;
                paint.EnableKeyword("_EMISSION");
                paint.SetColor("_EmissionColor",land);
                plane.GetComponent<Renderer>().sharedMaterial=paint;
                var polar=Matrix4x4.Rotate(Quaternion.FromToRotation(Vector3.back,Vector3.up));
                string prefix="orbit-snow-"+view.Name+"-";
                Color32[] Capture(string name,bool snow,bool mesh=false,float height=2,bool local=false)
                {
                    float altitude=local ? 16 : view.RadiusKm*.32f;
                    view.CameraPosKm=Vector3.back*(view.RadiusKm+altitude);
                    view.UnitsToKm=local ? .001f : 6;
                    view.UseMeshSurface=mesh && !local;
                    view.UseDepth=mesh;
                    view.Season=new Vector4(0,1,altitude,0);
                    view.SnowSurface=new Vector4(snow?1:0,0,1,0);
                    view.RainMap=null;
                    plane.SetActive(mesh);
                    float range=(altitude-height)/view.UnitsToKm;
                    plane.transform.position=Vector3.forward*range;
                    plane.transform.localScale=new Vector3(range,range,range*.00005f);
                    var cb=new CommandBuffer { name="Orbital snow "+name };
                    try
                    {
                        var settings=Settings();
                        PlanetPasses.SetCamera(cb,cam,settings);
                        PlanetPasses.DrawAtmosphere(cb,atmoMaterial,view,cam,settings);
                        cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,cb);
                        cam.Render();
                        Color32[] result=null;
                        SaveRT(rt,prefix+name+".png",1,capture:p=>result=p);
                        return result;
                    }
                    finally { cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,cb); cb.Release(); }
                }
                void Compare(string name,Color32[] a,Color32[] b,bool white)
                {
                    int changed=0,peak=0;
                    for(int y=80;y<112;y++)
                    for(int x=80;x<112;x++)
                    {
                        int i=x+y*size;
                        int delta=b[i].r+b[i].g+b[i].b-a[i].r-a[i].g-a[i].b;
                        if(delta>12) changed++;
                        peak=Math.Max(peak,Math.Abs(delta));
                    }
                    Debug.Log($"[ReAtmoTest] {prefix}{name} brighter={changed} peak={peak}");
                    if(white ? changed<32 : peak>3) throw new Exception("Snow control "+prefix+name);
                }
                try
                {
                    view.WorldToBody=polar;
                    cam.backgroundColor=land;
                    Graphics.Blit(Texture2D.blackTexture,layer.Coverage);
                    var bare=Capture("bare",false);
                    Compare("clear",bare,Capture("clear",true),false);
                    Graphics.Blit(Texture2D.whiteTexture,layer.Coverage);
                    view.Time+=90;
                    var fall=Capture("fall",true);
                    Compare("fall",Capture("fall-off",false),fall,true);
                    Capture("accumulation",true);
                    var first=view.Storm.SnowMap;
                    Graphics.Blit(Texture2D.blackTexture,layer.Coverage);
                    view.Time+=1;
                    var after=Capture("after",true);
                    if(first==null || view.Storm.SnowMap!=first) throw new Exception("Snow sheet not reused");
                    Compare("after",bare,after,true);
                    cam.backgroundColor=new Color(.01f,.08f,.32f);
                    var water=Capture("ocean",true);
                    Compare("ocean",Capture("ocean-off",false),water,false);
                    cam.backgroundColor=land;
                    Graphics.Blit(Texture2D.whiteTexture,layer.Coverage);
                    view.WorldToBody=Matrix4x4.identity;
                    Compare("warm",Capture("warm-off",false),Capture("warm",true),false);
                    view.WorldToBody=polar;
                    Compare("mirage",Capture("mesh-off",false,true),Capture("mesh",true,true),true);
                    paint.SetColor("_EmissionColor",new Color(.03f,.08f,.22f));
                    Compare("ridge",Capture("ridge-off",false,true,18),Capture("ridge",true,true,18),true);
                    paint.SetColor("_EmissionColor",land);
                    Compare("submerged",Capture("submerged-off",false,true,-2),Capture("submerged",true,true,-2),false);
                    Compare("foreground",Capture("near-off",false,true,60),Capture("near",true,true,60),false);
                    Compare("local",Capture("local-off",false,true,2,true),Capture("local",true,true,2,true),true);
                    Graphics.Blit(Texture2D.blackTexture,layer.Coverage);
                    view.Time=100;
                    Compare("rewind",bare,Capture("rewind",true),false);
                    Capture("disabled",false);
                    if(view.Storm.SnowMap!=null) throw new Exception("Retained disabled snow sheet");
                    SnowCoast(cam,view,layer,prefix);
                }
                finally
                {
                    plane.SetActive(false);
                    cam.targetTexture=null;
                    rt.Release();
                    UnityEngine.Object.DestroyImmediate(rt);
                    view.Storm.Clear();
                    layer.Release();
                }
            }
        }


        // A synthetic coastline and a tilted polar cap exercise a whole disc,
        // including the limb. The unit tests above isolate individual pixels.
        static void SnowCoast(Camera cam,PlanetView view,VolumeCloudLayer layer,string prefix)
        {
            var globe=GameObject.CreatePrimitive(PrimitiveType.Sphere);
            garbage.Add(globe);
            globe.layer=28;
            const int size=448;
            var target=new RenderTexture(size,size,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
            var before=cam.targetTexture;
            var ground=Mat("Standard");
            var map=new Texture2D(512,256,TextureFormat.RGBA32,true);
            garbage.Add(map);
            var pixels=new Color32[map.width*map.height];
            for(int y=0;y<map.height;y++)
            for(int x=0;x<map.width;x++)
            {
                float lon=x*2*Mathf.PI/map.width, lat=(y/(float)map.height-.5f)*Mathf.PI;
                float a=Mathf.Cos(lat)*Mathf.Cos(lon),b=Mathf.Cos(lat)*Mathf.Sin(lon),c=Mathf.Sin(lat);
                float h=0,f=1.55f;
                for(int k=0;k<6;k++,f*=2)
                    h+=(Mathf.PerlinNoise(5.8f+(a+.6f*c)*f,3.1f+(b-.37f*c)*f)-.49f)/f;
                pixels[x+y*map.width]=h<-.015f ? Color.Lerp(new Color(.035f,.18f,.35f),new Color(.08f,.36f,.55f),1+8*h)
                    : Color.Lerp(new Color(.19f,.32f,.11f),new Color(.59f,.47f,.32f),h*6);
            }
            map.SetPixels32(pixels);
            map.Apply();
            ground.mainTexture=map;
            var front=new Texture2D(128,128,TextureFormat.RGBA32,false,true);
            garbage.Add(front);
            var cover=new Color32[128*128];
            for(int v=0;v<128;v++)
            for(int u=0;u<128;u++)
            {
                float band=.08f+Mathf.PerlinNoise(u*.077f,v*.083f)+.33f*Mathf.PerlinNoise(u*.21f,v*.27f);
                cover[u+v*128]=new Color(band,1,1,1);
            }
            front.SetPixels32(cover);
            front.Apply();
            ground.SetFloat("_Glossiness",.04f);
            globe.GetComponent<Renderer>().sharedMaterial=ground;
            var light=NewLight();
            light.transform.rotation=Quaternion.LookRotation(Vector3.forward);
            try
            {
                view.UnitsToKm=6;
                view.UseMeshSurface=view.UseDepth=false;
                view.WorldToBody=Matrix4x4.Rotate(Quaternion.AngleAxis(36,Vector3.right));
                view.CameraPosKm=Vector3.back*view.RadiusKm*2;
                globe.transform.position=-view.CameraPosKm/view.UnitsToKm;
                globe.transform.localScale=Vector3.one*2*view.RadiusKm/view.UnitsToKm;
                cam.fieldOfView=67;
                cam.targetTexture=target;
                cam.backgroundColor=Color.black;
                view.Storm.Clear();
                view.Time=500;
                view.SnowSurface=new Vector4(1,0,1,0);
                view.RainMap=null;
                Color32[] Frame(string id,float tilt,bool precipitation)
                {
                    view.Season=new Vector4(tilt,1,view.RadiusKm,0);
                    Graphics.Blit(precipitation ? front : Texture2D.blackTexture,layer.Coverage);
                    var cb=new CommandBuffer {name="Coast "+id};
                    try
                    {
                        var settings=Settings();
                        PlanetPasses.SetCamera(cb,cam,settings);
                        PlanetPasses.DrawAtmosphere(cb,atmoMaterial,view,cam,settings);
                        if(view.RainMap!=null) throw new Exception("Local storm chart requested from orbit");
                        cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,cb);
                        cam.Render();
                        Color32[] data=null;
                        SaveRT(target,prefix+id+".png",1,capture:p=>data=p);
                        return data;
                    }
                    finally { cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,cb); cb.Release(); }
                }
                var bare=Frame("coast",-.40f,false);
                view.Time+=90;
                Frame("storm",-.40f,true);
                view.Time+=1;
                var snow=Frame("settled",-.40f,false);
                for(int k=0;k<3;k++) { view.Time+=100; Frame("spring"+k,.85f,false); }
                view.Time+=100;
                var melted=Frame("thaw",.85f,false);
                int frost=0,thaw=0,leak=0;
                for(int j=0;j<bare.Length;j++)
                {
                    int x=j%size-size/2,y=j/size-size/2;
                    if(snow[j].r>bare[j].r+12)
                    {
                        frost++;
                        if(x*x+y*y>202*202) leak++;
                        if(melted[j].r+12<snow[j].r) thaw++;
                    }
                }
                Debug.Log($"[ReAtmoTest] {prefix}coast snow={frost} thaw={thaw} leak={leak}");
                if(frost<500 || thaw<100 || leak>0) throw new Exception("Snow coast control "+prefix);
            }
            finally
            {
                light.enabled=false;
                globe.SetActive(false);
                cam.targetTexture=before;
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
            }
        }

        private static void TestPrecipitationPhase()
        {
            const int width = 481, height = 271;
            const float clock = 16.28f;
            var cam = NewCamera(0.2f, 180000);
            cam.fieldOfView = 62;
            cam.cullingMask = 0;
            cam.depthTextureMode = DepthTextureMode.Depth;
            cam.transform.rotation = Quaternion.Euler(-4, 0, 0);
            var view = new PlanetView
            {
                Name = "Kerbin", RadiusKm = medium.GroundRadius, UnitsToKm = 0.001f,
                CameraPosKm = Vector3.up * (medium.GroundRadius + 0.032f),
                Medium = medium, Luts = luts, ApplyBackground = true, UseDepth = true,
                SunDir = new Vector3(-0.42f, 0.26f, -0.87f).normalized, Time = clock
            };
            int pass = atmoMaterial.FindPass("Precipitation");
            if (pass < 0) throw new Exception("Missing precipitation shader pass");
            var cells = new Texture2D(32, 32, TextureFormat.RGBA32, false, true)
                { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            garbage.Add(cells);
            for (int y = 0; y < cells.height; y++)
            for (int x = 0; x < cells.width; x++)
            {
                float east = (x + 0.5f) / cells.width;
                float north = (y + 0.5f) / cells.height;
                float strength = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0.38f, 0.72f, east)) *
                    (0.7f + 0.3f * Mathf.Sin(north * Mathf.PI));
                cells.SetPixel(x, y, new Color(strength, 0, 0, 1));
            }
            cells.Apply(false);

            byte[] Capture(string name, float snow, float season, Texture map, bool masked = false,
                float ceiling = 1.7f, bool draw = true, float elapsed = 0)
            {
                var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                var pixels = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
                var cb = new CommandBuffer { name = "ReAtmo precipitation phase test" };
                var previous = RenderTexture.active;
                try
                {
                    cam.targetTexture = rt;
                    if (draw)
                    {
                        PassSettings settings = Settings();
                        PlanetPasses.SetCamera(cb, cam, settings);
                        PlanetPasses.FillCommon(view, cam, settings);
                        MaterialPropertyBlock block = PlanetPasses.block;
                        block.SetMatrix("_RE_Body", view.WorldToBody);
                        block.SetMatrix("_RE_Clip", cam.projectionMatrix * cam.worldToCameraMatrix);
                        block.SetVector("_RE_Weather", new Vector4(1 - snow, snow, 0, clock + elapsed));
                        block.SetVector("_RE_Wind", new Vector4(1.8f, 0, 0.6f, 0));
                        block.SetVector("_RE_Season", new Vector4(0, season, 0, 0));
                        block.SetVector("_RW_Parameters", new Vector4(map != null ? 1 : 0, ceiling, snow, 0));
                        block.SetVector("_RW_East", new Vector4(masked ? 7 : 0, 0, 0, 0.5f));
                        block.SetVector("_RW_North", new Vector4(0, 0, masked ? 3 : 0, 0.5f));
                        block.SetTexture("_RW_Map", map != null ? map : Texture2D.blackTexture);
                        cb.DrawProcedural(Matrix4x4.identity, atmoMaterial, pass, MeshTopology.Triangles, 12400 * 6, 1, block);
                    }
                    cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                    cam.Render();
                    RenderTexture.active = rt;
                    pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                    byte[] raw = pixels.GetRawTextureData<byte>().ToArray();
                    if (raw.Length != width * height * 4) throw new Exception("Wrong precipitation phase target size");
                    SaveRT(rt, "precip-phase-" + name + ".png", 1);
                    return raw;
                }
                finally
                {
                    RenderTexture.active = previous;
                    cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                    cb.Release();
                    cam.targetTexture = null;
                    rt.Release();
                    UnityEngine.Object.DestroyImmediate(rt);
                    UnityEngine.Object.DestroyImmediate(pixels);
                }
            }

            int Changed(byte[] a, byte[] b)
            {
                int count = 0;
                for (int i = 0; i < a.Length; i += 4)
                    if (a[i] != b[i] || a[i + 1] != b[i + 1] || a[i + 2] != b[i + 2]) count++;
                return count;
            }

            byte[] clear = Capture("clear", 0, 0, null, draw: false);
            var failures = new List<string>();
            foreach (float snow in new[] { 0f, 0.5f, 1f })
            {
                string phase = snow == 0 ? "warm" : snow == 1 ? "frozen" : "mixed";
                // Contradict the old surrogate: the pole used to show flakes in
                // warm air, while the equator used to show rain in frozen air.
                view.WorldToBody = snow == 0 ? Matrix4x4.identity :
                    Matrix4x4.Rotate(Quaternion.AngleAxis(90, Vector3.forward));
                byte[] mapped = Capture(phase + "-mapped", snow, 1, Texture2D.whiteTexture);
                byte[] placebo = Capture(phase + "-season-off", snow, 0, Texture2D.whiteTexture);
                byte[] mapless = Capture(phase + "-mapless", snow, 0, null);
                if (Changed(mapped, clear) < 24) throw new Exception(phase + ": no visible precipitation");
                if (Changed(mapped, placebo) != 0 || Changed(mapped, mapless) != 0)
                    failures.Add(phase + ": local precipitation phase changed with the seasonal surrogate or uniform map");
            }
            byte[] allRain = Capture("rain-reference", 0, 0, Texture2D.whiteTexture);
            byte[] allSnow = Capture("snow-reference", 1, 0, Texture2D.whiteTexture);
            byte[] mixed = Capture("mix-reference", 0.5f, 0, Texture2D.whiteTexture);
            if (Changed(mixed, allRain) < 24 || Changed(mixed, allSnow) < 24)
                throw new Exception("Mixed precipitation did not differ from the endpoint phases");
            byte[] last = mixed;
            for (int frame = 1; frame <= 6; frame++)
            {
                byte[] next = Capture($"mixed-motion-{frame:D2}", 0.5f, 0, Texture2D.whiteTexture, elapsed: frame / 12f);
                if (Changed(last, next) < 24) throw new Exception("Mixed precipitation did not move with time");
                last = next;
            }
            byte[] maskedRain = Capture("warm-masked", 0, 1, cells, masked: true);
            byte[] maskedSnow = Capture("frozen-masked", 1, 1, cells, masked: true);
            int rainMask = Changed(maskedRain, clear), snowMask = Changed(maskedSnow, clear);
            if (rainMask < 24 || rainMask >= Changed(allRain, clear) ||
                snowMask < 24 || snowMask >= Changed(allSnow, clear))
                failures.Add("Mapped storm coverage did not mask both precipitation phases");
            if (Changed(Capture("frozen-dry", 1, 1, Texture2D.blackTexture), clear) != 0 ||
                Changed(Capture("warm-above-deck", 0, 1, Texture2D.whiteTexture, ceiling: -0.5f), clear) != 0)
                throw new Exception("A dry map or low precipitation ceiling leaked particles");

            bool oldFlare = drawFlare;
            drawFlare = false;
            try
            {
                cam.transform.rotation = Quaternion.Euler(-8, 0, 0);
                view.Clouds.Add(new FlatCloudLayer
                {
                    Name = "Storm deck", AltitudeKm = 1.4f, ThicknessKm = 0.75f, Coverage = 0.88f,
                    Opacity = 0.78f, Tint = new Color(0.64f, 0.71f, 0.82f), WeatherTypes = true
                });
                view.RainMap = cells;
                view.RainEast = new Vector4(0.1f, 0, 0, 0.64f);
                view.RainNorth = new Vector4(0, 0, 0.10f, 0.5f);
                view.WaterAxis = new Vector3(1.8f, 0, 0.6f);
                view.Season = new Vector4(0, 1, 0.032f, 0);
                view.WorldToBody = Matrix4x4.identity;
                view.FreezeFraction = 0;
                view.Weather = new Vector4(0.78f, 0, 0, clock);
                Render("precip-phase-preview-rain", cam, view);
                view.WorldToBody = Matrix4x4.Rotate(Quaternion.AngleAxis(90, Vector3.forward));
                view.FreezeFraction = 1;
                view.Weather = new Vector4(0, 0.78f, 0, clock);
                Render("precip-phase-preview-snow", cam, view);
            }
            finally { drawFlare = oldFlare; }

            if (failures.Count > 0) throw new Exception(string.Join("; ", failures));
            Debug.Log($"[ReAtmoTest] mapped precipitation phases matched; storm mask left {rainMask} rain and {snowMask} snow pixels");
        }

        // Reuse a fixed sun, date, orbit and coverage for comparisons of effects
        // that depend on the cloud buffer. The optional callback runs before each draw.
        static void OrbitalCloudViews(Action<PlanetView, VolumeCloudLayer, float> configure = null, string suffix = "")
        {
            bool oldFlare = drawFlare;
            drawFlare = false;
            var cam = NewCamera(0.5f, 30000f);
            cam.depthTextureMode = DepthTextureMode.Depth;
            cam.fieldOfView = 69;
            cam.transform.rotation = Quaternion.LookRotation(Vector3.down, Vector3.forward);
            var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            garbage.Add(sphere);
            var surface = new Material(Shader.Find("Standard")) { color = new Color(.06f, .17f, .30f) };
            garbage.Add(surface);
            surface.SetFloat("_Glossiness", .06f);
            sphere.GetComponent<Renderer>().sharedMaterial = surface;
            var light = NewLight();
            var sun = new Vector3(.93f,.31f,-.23f).normalized;
            bool storm = suffix=="-storm";
            if(storm) sun = new Vector3(.79f,-.61f,.12f).normalized;
            light.transform.rotation = Quaternion.LookRotation(-sun);
            try
            {
                foreach (bool earth in new[] { false, true })
                {
                    var air = earth ? new AtmosphereMedium
                    {
                        GroundRadius = 6371, Height = 140, RayleighScaleHeight = 8, MieScaleHeight = 1.2f,
                        RayleighScattering = new Vector3(.0464f,.1085f,.2648f) / 8,
                        MieScattering = Vector3.one * .013f / 1.2f, MieExtinction = Vector3.one * .015f / 1.2f,
                        Absorption = new Vector3(.00975f,.0282f,.0013f) / 15, AbsorptionCenter = 25, AbsorptionHalfWidth = 15
                    } : KerbinMedium();
                    var tables = new AtmosphereLuts();
                    var pv = new PlanetView { Name = earth ? "Earth" : "Kerbin", RadiusKm = air.GroundRadius,
                        Medium = air, Luts = tables, Time = TyphoonTime, SunDir = sun, UseDepth = true,
                        UnitsToKm = 6, ApplyBackground = true };
                    sphere.transform.localScale = Vector3.one * (2 * pv.RadiusKm / pv.UnitsToKm);
                    var layer = new VolumeCloudLayer
                    {
                        BottomKm = earth ? 1.15f : 1.5f, ThicknessKm = earth ? 10f : 6.2f,
                        ShapeSizeKm = earth ? 12f : 5f, Density = 4f, ShadowStrength = .65f,
                        Flat = new FlatCloudLayer { WeatherTypes = true, AnnualWeather = earth, VolumeProxy = true,
                            Coverage = .62f, DetailFrequency = 85, BaseFrequency = 5, Seed = 9.82f, Opacity = .86f }
                    };
                    layer.Flat.ThicknessKm = layer.ThicknessKm;
                    layer.Flat.AltitudeKm = layer.BottomKm + .5f * layer.ThicknessKm;
                    layer.Flat.ShellRadiusM = (pv.RadiusKm + layer.Flat.AltitudeKm) * 1000;
                    try
                    {
                        tables.Build(lutMaterial, air);
                        string prefix = "dynamic-orbit-" + pv.Name + "-";
                        foreach (int percent in new[] { 100, 125, 150 })
                        {
                            float altitude = pv.RadiusKm * (percent * .01f);
                            pv.CameraPosKm = Vector3.up * (pv.RadiusKm + altitude);
                            cam.transform.position = pv.CameraPosKm / pv.UnitsToKm;
                            pv.Clouds.Clear();
                            pv.Volumes.Clear();
                            pv.SunOccluders.Clear();
                            pv.ShadowLayer = null;
                            Color32[] clear = null;
                            if (percent == 100)
                                Render(prefix + "clear" + suffix, cam, pv, capture: image => clear = image);
                            float weight = CloudStepPlan.OrbitalVolumeWeight(altitude, pv.RadiusKm);
                            if (Mathf.Abs(weight - (150 - percent) / 50f) > .0001f)
                                throw new Exception("Orbital cloud handoff " + percent);
                            pv.VolumeWeight = weight;
                            pv.FadeVolumeProxies = weight > 0 && weight < 1;
                            if (weight > 0) pv.Volumes.Add(layer);
                            if (weight < 1) pv.Clouds.Add(layer.Flat);
                            pv.SunOccluders.Add(layer.Flat);
                            configure?.Invoke(pv, layer, percent * .01f);
                            if(storm)
                            {
                                layer.Flat.Coverage=.77f;
                                // Sparse storms can legitimately be dark at a single UT.
                                layer.Regime=new Vector4(.92f,0,.16f,1);
                                Color32[] flash=null;
                                int lit=0,peak=0,leak=0;
                                for(int sample=0;sample<16;sample++)
                                {
                                    // Include separated activity windows even on the flat proxy.
                                    int slot=sample==0 ? 0 : sample==1 ? 10 : sample==2 ? 65 : sample*7;
                                    pv.Time=TyphoonTime+.38+slot*253.117;
                                    pv.CloudLightning=false;
                                    pv.ReflectedLight=new Vector4(.015f,.018f,.03f,1);
                                    pv.ReflectorDirection=new Vector4(.8f,.6f,0,.0046f);
                                    Color32[] dark=null;
                                    Render(prefix+percent+"-dark",cam,pv,capture:image=>dark=image);
                                    pv.CloudLightning=true;
                                    Render(prefix+percent+suffix,cam,pv,capture:image=>flash=image);
                                    lit=peak=0;
                                    for(int i=0;i<flash.Length;i++)
                                    {
                                        int gain=flash[i].b-dark[i].b;
                                        if(gain>5) lit++;
                                        peak=Math.Max(peak,gain);
                                        if(gain>5 && (i<SequenceWidth || i>=flash.Length-SequenceWidth)) leak++;
                                    }
                                    if(lit>=5 && peak>=8) break;
                                }
                                double flashTime=pv.Time;
                                Debug.Log($"[ReAtmoTest] lightning {pv.Name} {percent} UT={flashTime} pixels={lit} peak={peak} edge={leak}");
                                if(leak!=0 || lit<3 || peak<8) throw new Exception("Missing or unbounded cloud lightning");
                                if(percent==100)
                                {
                                    pv.Time+=.32;
                                    Color32[] later=null;
                                    Render(prefix+"later",cam,pv,capture:image=>later=image);
                                    int moved=0;
                                    for(int i=0;i<flash.Length;i++)
                                        if(Math.Abs(later[i].b-flash[i].b)>5) moved++;
                                    if(moved<5) throw new Exception("Frozen lightning");
                                    pv.Time=flashTime;
                                    Color32[] again=null;
                                    Render(prefix+"repeated",cam,pv,capture:image=>again=image);
                                    for(int i=0;i<flash.Length;i++)
                                        if(Math.Abs(again[i].b-flash[i].b)>1) throw new Exception("Lightning moved across identical UT");
                                    // Approach a deep cloud directly above a known local bolt.
                                    // A layer of equal coverage but no convection must stay dark.
                                    pv.CameraPosKm=Vector3.up*(pv.RadiusKm+32);
                                    cam.transform.position=pv.CameraPosKm/pv.UnitsToKm;
                                    pv.CloudStroke=new Vector4(0,1,0,1);
                                    foreach(bool convective in new[]{true,false})
                                    {
                                        layer.Regime=new Vector4(convective ? .92f : .06f,0,.16f,1);
                                        string deck=prefix+(convective?"cell":"sheet");
                                        pv.CloudLightning=false;
                                        Color32[] unlit=null;
                                        Render(deck+"-off",cam,pv,capture:image=>unlit=image);
                                        pv.CloudLightning=true;
                                        Color32[] illuminated=null;
                                        Render(deck+"-on",cam,pv,capture:image=>illuminated=image);
                                        int count=0;
                                        for(int i=0;i<unlit.Length;i++)
                                            if(illuminated[i].b-unlit[i].b>5) count++;
                                        Debug.Log($"[ReAtmoTest] {deck} lit={count}");
                                        if(convective?count<40:count!=0) throw new Exception("Cloud type did not gate local illumination");
                                    }
                                    pv.CloudStroke=Vector4.zero;
                                    layer.Regime=Vector4.zero;
                                }
                                continue;
                            }
                            Color32[] frame = null;
                            Render(prefix + percent + suffix, cam, pv, capture: image => frame = image);
                            if (weight > 0 && (pv.ShadowLayer != layer || pv.ShaftStrength != 0 || layer.LocalTile != null))
                                throw new Exception("Incorrect orbital shadow, shaft or local weather state");
                            if (clear == null) continue;
                            int changed = 0;
                            for (int i = 0; i < frame.Length; ++i)
                                if (Math.Abs(clear[i].r-frame[i].r) + Math.Abs(clear[i].g-frame[i].g) +
                                    Math.Abs(clear[i].b-frame[i].b) > 6) changed++;
                            Debug.Log("[ReAtmoTest] " + pv.Name + " one-radius volume pixels=" + changed);
                            if (changed < frame.Length / 500) throw new Exception("Missing one-radius volume " + pv.Name);
                        }
                    }
                    finally { layer.Release(); tables.Release(); }
                }
            }
            finally { drawFlare = oldFlare; sphere.SetActive(false); light.enabled = false; }
        }

        private static void CloudDeckViews()
        {
            var cam = NewCamera(0.2f, 300000f);
            cam.fieldOfView = 53;
            var view = new PlanetView
            {
                Name = "Kerbin", RadiusKm = medium.GroundRadius,
                UnitsToKm = 0.001f, Medium = medium, Luts = luts, ApplyBackground = true,
                SunDir = new Vector3(0.6f, 0.36f, -0.72f).normalized, Time = 740
            };
            var lower = new VolumeCloudLayer
            {
                Name = "Lower typed deck", BottomKm = 1.5f, ThicknessKm = 3.5f,
                Density = 5.5f, ShadowStrength = 0.8f, Shafts = 0.7f,
                ShapeSizeKm = 4.2f, DetailSizeKm = 0.36f,
                Flat = new FlatCloudLayer
                {
                    AltitudeKm = 3.25f, ThicknessKm = 3.5f, Coverage = 0.98f,
                    WeatherTypes = true, Seed = 9.4f, Evolution = 0.39f,
                    BaseFrequency = 4.3f, Tint = new Color(0.89f, 0.95f, 1)
                }
            };
            var upper = new VolumeCloudLayer
            {
                Name = "Upper untyped deck", BottomKm = 6, ThicknessKm = 1.7f,
                Density = 4.1f, ShadowStrength = 0.85f, Shafts = 0.2f, MinTop = 0.52f,
                ShapeSizeKm = 2.6f, DetailSizeKm = 0.24f,
                Flat = new FlatCloudLayer
                {
                    AltitudeKm = 6.85f, ThicknessKm = 1.7f, Coverage = 0.88f,
                    Seed = 19.7f, Evolution = 1.72f, BaseFrequency = 7.1f,
                    Tint = new Color(1, 0.91f, 0.83f)
                }
            };
            bool previousFlare = drawFlare;
            drawFlare = false;
            try
            {
                void Pair(string name, float altitude, float pitch, float upperBase)
                {
                    cam.transform.position = Vector3.up * (altitude * 1000);
                    cam.transform.rotation = Quaternion.Euler(-pitch, 0, 0);
                    view.CameraPosKm = Vector3.up * (view.RadiusKm + altitude);
                    upper.BottomKm = upperBase;
                    upper.Flat.AltitudeKm = upperBase + upper.ThicknessKm * 0.5f;
                    upper.Flat.ShellRadiusM = (view.RadiusKm + upper.Flat.AltitudeKm) * 1000;
                    lower.Flat.ShellRadiusM = (view.RadiusKm + lower.Flat.AltitudeKm) * 1000;

                    view.Volumes.Clear();
                    Color32[] clear = null;
                    Render("cloud-decks-" + name + "-clear", cam, view, capture: pixels => clear = pixels);
                    view.Volumes.Add(lower);
                    view.Volumes.Add(upper);
                    foreach (string mode in new[] { "global", "tiled" })
                    {
                        Color32[] cloudy = null;
                        Render("cloud-decks-" + name + "-" + mode, cam, view, capture: pixels => cloudy = pixels);
                        int changed = 0;
                        for (int i = 0; i < cloudy.Length; i++)
                        {
                            Color32 a = cloudy[i], b = clear[i];
                            if (Math.Abs(a.r - b.r) + Math.Abs(a.g - b.g) + Math.Abs(a.b - b.b) >= 6) changed++;
                        }
                        Debug.Log($"[ReAtmoTest] cloud-decks {name}/{mode}: {changed} pixels differ from clear sky");
                        if (changed < cloudy.Length / 100)
                            throw new Exception("Cloud decks did not visibly affect the " + name + "/" + mode + " view");
                    }
                }

                Pair("below", 0.2f, 15, 6);
                Pair("between", 5.5f, -7, 6);
                Pair("above", 10, -8, 6);
                Pair("overlap", 5.2f, -5, 4);
            }
            finally
            {
                drawFlare = previousFlare;
                lower.Release();
                upper.Release();
            }
        }

        private static void IcePillarViews(bool animate = false)
        {
            var cam = NewCamera(0.2f, 250000);
            cam.cullingMask = 0;
            cam.fieldOfView = 24;
            var view = new PlanetView
            {
                Name = "Kerbin", RadiusKm = medium.GroundRadius, UnitsToKm = 0.001f,
                Medium = medium, Luts = luts, Time = 0
            };
            var chart = new Texture2D(8, 8, TextureFormat.RGBA32, true, true);
            garbage.Add(chart);
            var cloud = new Color32[64];
            for (int i = 0; i < cloud.Length; i++) cloud[i] = new Color32(194, 148, 0, 255);
            chart.SetPixels32(cloud);
            chart.Apply();
            var shell = new FlatCloudLayer
            {
                Name = "pillar ice", AltitudeKm = 1.15f, ThicknessKm = 0.6f,
                ShellRadiusM = (view.RadiusKm + 1.15f) * 1000, Coverage = 0.53f, Opacity = 0.55f,
                CoverageMap = chart, Cirrus = true, WeatherTypes = true, Erosion = 0, WindSpeed = 0
            };
            var volume = new VolumeCloudLayer
            {
                Name = "pillar ice", Flat = shell, BottomKm = 0.85f, ThicknessKm = 0.6f,
                Density = 1.4f, ShapeSizeKm = 5, DetailSizeKm = 0.65f, Shafts = 0
            };
            var failed = new List<string>();
            Vector3 Bearing(float elevation, float azimuth = 0) =>
                Quaternion.Euler(-elevation, azimuth, 0) * Vector3.forward;
            void CameraView(float altitude, float pitch)
            {
                cam.transform.position = Vector3.up * (altitude * 1000);
                cam.transform.rotation = Quaternion.Euler(-pitch, 0, 0);
                view.CameraPosKm = Vector3.up * (view.RadiusKm + altitude);
            }
            Color32[] Capture(string name)
            {
                Color32[] pixels = null;
                Render("ice-pillars-" + name, cam, view, capture: values => pixels = values);
                return pixels;
            }
            void Pair(string name, Vector3 source, int side)
            {
                Color32[] enabled = Capture(name);
                Color32[] disabled = Capture(name + "-disabled");
                if (side == 0)
                {
                    int maxDelta = 0;
                    for (int i = 0; i < enabled.Length; i++)
                    {
                        Color32 a = enabled[i], b = disabled[i];
                        int delta = Math.Max(Math.Abs(a.r - b.r), Math.Max(Math.Abs(a.g - b.g), Math.Abs(a.b - b.b)));
                        maxDelta = Math.Max(maxDelta, delta);
                    }
                    Debug.Log($"[ReAtmoTest] ice-pillars {name}: control peak difference={maxDelta}");
                    if (maxDelta > 1) failed.Add(name + " changed");
                    return;
                }

                float tanV = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
                float sourceElevation = Mathf.Asin(source.y) * Mathf.Rad2Deg;
                Vector3 across = Vector3.Cross(Vector3.up, source).normalized;
                int lit = 0, rows = 0, peak = 0, offAxisPeak = 0;
                for (int y = 0; y < SequenceHeight; y++)
                {
                    bool rowLit = false;
                    for (int x = 0; x < SequenceWidth; x++)
                    {
                        Vector3 ray = cam.transform.rotation * new Vector3(
                            (2f * (x + 0.5f) - SequenceWidth) / SequenceHeight * tanV,
                            (2f * (y + 0.5f) / SequenceHeight - 1f) * tanV, 1f).normalized;
                        float height = side * (Mathf.Asin(ray.y) * Mathf.Rad2Deg - sourceElevation);
                        if (height < 0.35f || height > 10f) continue;
                        float offset = Mathf.Abs(Vector3.Dot(ray, across));
                        int i = y * SequenceWidth + x;
                        Color32 a = enabled[i], b = disabled[i];
                        int gain = Math.Max(a.r - b.r, Math.Max(a.g - b.g, a.b - b.b));
                        if (offset < 0.0436f)
                        {
                            peak = Math.Max(peak, gain);
                            if (gain >= 2) { lit++; rowLit = true; }
                        }
                        else if (offset > 0.0785f) offAxisPeak = Math.Max(offAxisPeak, gain);
                    }
                    if (rowLit) rows++;
                }
                Debug.Log($"[ReAtmoTest] ice-pillars {name}: {lit} pixels, {rows} rows, peak={peak}, off-axis peak={offAxisPeak}");
                if (lit < 8 || rows < 4 || peak <= offAxisPeak + 1)
                    failed.Add(name + " lacked a localized pillar");
            }

            bool oldFlare = drawFlare;
            drawFlare = false;
            try
            {
                CameraView(0.015f, 4);
                view.SunDir = Bearing(2);
                view.Clouds.Add(shell);
                if (animate)
                {
                    shell.WindSpeed = 11;
                    for (int i = 0; i < 12; i++)
                    {
                        view.Time = i * 42;
                        view.SunDir = Bearing(0.2f + i * 0.48f, -3 + i * 0.36f);
                        Capture($"motion-{i:00}");
                    }
                    return;
                }
                Pair("sun-flat", view.SunDir, 1);
                GameObject obstruction = GameObject.CreatePrimitive(PrimitiveType.Cube);
                garbage.Add(obstruction);
                obstruction.layer = 18;
                obstruction.transform.position = cam.transform.position + cam.transform.forward * 200;
                obstruction.transform.localScale = new Vector3(180, 120, 4);
                cam.cullingMask = 1 << obstruction.layer;
                cam.depthTextureMode = DepthTextureMode.Depth;
                view.UseDepth = true;
                Pair("opaque-foreground", view.SunDir, 0);
                view.UseDepth = false;
                cam.cullingMask = 0;
                shell.Cirrus = false;
                Pair("liquid-flat", view.SunDir, 0);
                shell.Cirrus = true;
                view.SunDir = Bearing(32);
                CameraView(0.015f, 34);
                Pair("high-sun", view.SunDir, 0);
                CameraView(0.015f, 4);
                view.SunDir = Bearing(2);
                view.SunColor = Color.black;
                Pair("zero-light", view.SunDir, 0);
                Vector3 moon = Bearing(3.5f, 1);
                view.SunDir = Bearing(-26, 180);
                view.ReflectorDirection = new Vector4(moon.x, moon.y, moon.z, 0.008f);
                view.ReflectedLight = new Vector4(0.060f, 0.070f, 0.082f, 0.082f);
                Pair("moon-flat", moon, 1);
                view.ReflectorDirection = view.ReflectedLight = Vector4.zero;

                view.SunColor = Color.white;
                view.SunDir = Bearing(2);
                CameraView(2.3f, -4);
                Pair("sun-flat-lower", view.SunDir, -1);

                CameraView(0.015f, 4);
                view.Clouds.Clear();
                view.Volumes.Add(volume);
                Pair("sun-volume", view.SunDir, 1);
                view.SunColor = Color.black;
                view.SunDir = Bearing(-26, 180);
                view.ReflectorDirection = new Vector4(moon.x, moon.y, moon.z, 0.008f);
                view.ReflectedLight = new Vector4(0.060f, 0.070f, 0.082f, 0.082f);
                Pair("moon-volume", moon, 1);
                view.ReflectedLight = view.ReflectorDirection = Vector4.zero;
                view.SunColor = Color.white;
                view.SunDir = Bearing(2);
                shell.Cirrus = false;
                Pair("liquid-volume", view.SunDir, 0);
                if (failed.Count > 0) throw new Exception("Ice pillar checks failed. " + string.Join(", ", failed));
            }
            finally
            {
                drawFlare = oldFlare;
                volume.Release();
            }
        }

        private static void MoonBowViews()
        {
            Vector3 Bearing(float elevation, float azimuth) =>
                Quaternion.Euler(-elevation, azimuth, 0) * Vector3.forward;
            const float eyeKm = 0.018f;
            var cam = NewCamera(0.2f, 250000f);
            cam.cullingMask = 0;
            cam.fieldOfView = 32;
            cam.transform.position = Vector3.up * (eyeKm * 1000);
            cam.transform.rotation = Quaternion.Euler(-13, 0, 0);
            Vector3 moon = Bearing(29, 180);
            Vector3 nightSun = Bearing(-24, -70);
            var view = new PlanetView
            {
                Name = "Kerbin", RadiusKm = medium.GroundRadius, UnitsToKm = 0.001f,
                CameraPosKm = Vector3.up * (medium.GroundRadius + eyeKm),
                Medium = medium, Luts = luts, SunDir = nightSun,
                RainEast = new Vector4(0.08f, 0, 0, 0.5f), RainNorth = new Vector4(0, 0, 0.08f, 0.5f),
                WaterEast = Vector3.right,
                ReflectorDirection = new Vector4(moon.x, moon.y, moon.z, 0.008f),
                ReflectedLight = new Vector4(0.074f, 0.080f, 0.084f, 0.084f)
            };
            const int side = 64;
            var rain = new Texture2D(side, side, TextureFormat.RGBA32, false, true)
                { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            garbage.Add(rain);
            for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                float east = ((x + 0.5f) / side - 0.5f) / 0.08f;
                float forward = ((y + 0.5f) / side - 0.5f) / 0.08f - 2.8f;
                float strength = Mathf.Exp(-0.5f * (east * east / 5.76f + forward * forward / 6.25f));
                rain.SetPixel(x, y, new Color(strength, 0, 0, 0));
            }
            rain.Apply();
            view.RainMap = rain;

            var failed = new List<string>();
            Color32[] Capture(string name, bool enabled)
            {
                view.MoonBow = enabled;
                Color32[] pixels = null;
                Render("moonbow-" + name + (enabled ? "" : "-disabled"), cam, view, capture: values => pixels = values);
                return pixels;
            }
            void Control(string name)
            {
                Color32[] a = Capture(name, true), b = Capture(name, false);
                int peak = 0;
                for (int i = 0; i < a.Length; i++)
                {
                    int difference = Math.Max(Math.Abs(a[i].r - b[i].r),
                        Math.Max(Math.Abs(a[i].g - b[i].g), Math.Abs(a[i].b - b[i].b)));
                    peak = Math.Max(peak, difference);
                }
                Debug.Log($"[ReAtmoTest] moonbow {name}: control peak difference={peak}");
                if (peak > 1) failed.Add(name + " control changed");
            }

            bool oldFlare = drawFlare;
            drawFlare = false;
            try
            {
                Color32[] on = Capture("wet", true), off = Capture("wet", false);
                float tanV = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
                int arcPixels = 0, arcPeak = 0, backgroundPeak = 0;
                for (int y = 0; y < SequenceHeight; y++)
                for (int x = 0; x < SequenceWidth; x++)
                {
                    Vector3 ray = cam.transform.rotation * new Vector3(
                        (2f * (x + 0.5f) - SequenceWidth) / SequenceHeight * tanV,
                        (2f * (y + 0.5f) / SequenceHeight - 1f) * tanV, 1f).normalized;
                    if (ray.y < 0.03f) continue;
                    float angle = Mathf.Acos(Mathf.Clamp(Vector3.Dot(ray, -moon), -1f, 1f)) * Mathf.Rad2Deg;
                    int i = y * SequenceWidth + x;
                    int gain = on[i].r + on[i].g + on[i].b - off[i].r - off[i].g - off[i].b;
                    if (angle >= 40.5f && angle <= 42.7f)
                    {
                        arcPeak = Math.Max(arcPeak, gain);
                        if (gain >= 3) arcPixels++;
                    }
                    else if (angle < 39.5f || (angle > 43.8f && angle < 48))
                        backgroundPeak = Math.Max(backgroundPeak, gain);
                }
                Debug.Log($"[ReAtmoTest] moonbow wet: arc pixels={arcPixels}, arc peak={arcPeak}, background peak={backgroundPeak}");
                if (arcPixels < 16 || arcPeak < backgroundPeak + 3)
                    failed.Add("wet scene lacked a localized primary arc");

                view.RainMap = null;
                Control("dry");
                view.RainMap = rain;
                view.FreezeFraction = 1;
                Control("frozen");
                view.FreezeFraction = 0;
                view.SunDir = Bearing(25, -70);
                Control("daylight");

                view.SunDir = nightSun;
                Vector3 below = Bearing(-14, 180);
                view.ReflectorDirection = new Vector4(below.x, below.y, below.z, 0.008f);
                cam.transform.rotation = Quaternion.Euler(-54, 0, 0);
                Control("moon-below-horizon");
                if (failed.Count > 0) throw new Exception("Moonbow checks failed. " + string.Join(", ", failed));
            }
            finally
            {
                drawFlare = oldFlare;
            }
        }

        private static void CloudPressureViews()
        {
            var cam=NewCamera(.1f,240000f);
            cam.fieldOfView=55;
            cam.transform.rotation=Quaternion.identity;
            var view=new PlanetView { Name="Kerbin",RadiusKm=medium.GroundRadius,CameraPosKm=Vector3.up*(medium.GroundRadius+2.65f),
                Time=320,Medium=medium,Luts=luts,ApplyBackground=true,SunDir=new Vector3(.21f,.74f,-.64f).normalized };
            var deck=new VolumeCloudLayer { Name="Pressure deck",BottomKm=1.5f,ThicknessKm=2.8f,Density=3.5f,
                ShapeSizeKm=1.7f,DetailSizeKm=.22f,Flat=new FlatCloudLayer { Name="Pressure deck",
                    ShellRadiusM=(view.RadiusKm+2.9f)*1000,AltitudeKm=2.9f,ThicknessKm=2.8f,Coverage=.99f,BaseFrequency=7.8f }};
            bool saved=drawFlare;
            drawFlare=false;
            try
            {
                view.Volumes.Add(deck);
                Color32[] Frame(string suffix)
                {
                    Color32[] result=null;
                    Render("dynamic-pressure-"+suffix,cam,view,capture:p=>result=p);
                    return result;
                }
                int Changed(Color32[] a,Color32[] b)
                {
                    int count=0;
                    for(int i=0;i<a.Length;i++)
                        if(Math.Abs(a[i].r-b[i].r)+Math.Abs(a[i].g-b[i].g)+Math.Abs(a[i].b-b[i].b)>3)count++;
                    return count;
                }
                var baseline=Frame("control");
                view.CloudShocks=true;
                // Positive, but below half an ulp at unit density. Keep the same
                // intersections and pressure quadrature with no visible response.
                const float neutral=1e-9f;
                view.PressureFront=new Vector4(0,0,.23f,.085f);
                view.PressureGain=neutral;
                var pulseZero=Frame("pulse-zero");
                view.PressureGain=.013f;
                int weakPulse=Changed(pulseZero,Frame("pulse-tiny"));
                view.PressureGain=.95f;
                int small=Changed(pulseZero,Frame("pulse-a"));
                view.PressureFront.w=.147f;
                int large=Changed(baseline,Frame("pulse-b"));
                view.PressureGain=0;
                BowShockPass.Fit(view,new Vector3(0,0,.17f),new Vector3(.008f,.034f,.008f),Matrix4x4.identity,Vector3.down,2.5f,neutral);
                var bowZero=Frame("bow-zero");
                view.BowShock.w=.019f;
                int weakBow=Changed(bowZero,Frame("bow-tiny"));
                view.BowShock.w=1;
                int bow=Changed(bowZero,Frame("bow"));
                view.CloudShocks=false;
                int disabled=Changed(baseline,Frame("disabled"));
                view.CloudShocks=true;
                view.PressureGain=1;
                view.PressureFront.y=6;
                view.BowShock.y=6;
                int outside=Changed(baseline,Frame("outside-layer"));
                int residual=Changed(baseline,pulseZero)+Changed(baseline,bowZero);
                Debug.Log($"[ReAtmoTest] pressure small={small} large={large} bow={bow} disabled={disabled} outside={outside} neutral={residual} weak={weakPulse}/{weakBow}");
                if(small<10 || large<10 || bow<10 || disabled!=0 || outside!=0 || residual!=0 ||
                   weakPulse*4>=small || weakBow*4>=bow)
                    throw new Exception("Pressure sampling displaced the cloud or obscured the response");

                // A broken deck viewed from its lower edge. Check the raw
                // transmittance as well as the final atmospheric composite.
                deck.Release();
                deck.ThicknessKm=deck.Flat.ThicknessKm=.65f;
                deck.Density=9;
                deck.ShapeSizeKm=.42f;
                deck.DetailSizeKm=.066f;
                deck.Flat.AltitudeKm=1.825f;
                deck.Flat.ShellRadiusM=(view.RadiusKm+deck.Flat.AltitudeKm)*1000;
                deck.Flat.Coverage=.66f;
                view.CameraPosKm=Vector3.up*(medium.GroundRadius+1.52f);
                cam.transform.rotation=Quaternion.Euler(-15,0,0);
                view.PressureFront=new Vector4(0,.091f,.25f,.112f);
                view.BowShock=Vector4.zero;
                view.PressureGain=0;
                var light=new RenderTexture(SequenceWidth/2,SequenceHeight/2,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
                try
                {
                    light.Create();
                    testBeforeAir=cb=>cb.CopyTexture(new RenderTargetIdentifier(ShaderIds.VolBuffer0),new RenderTargetIdentifier(light));
                    var edge=Frame("edge-control");
                    byte[] control=ReadCloudDepthBytes(light,TextureFormat.RGBAHalf);
                    void CheckEdge(string name)
                    {
                        int pixels=Changed(edge,Frame("edge-"+name));
                        byte[] current=ReadCloudDepthBytes(light,TextureFormat.RGBAHalf);
                        int partial=0,clear=0;
                        for(int i=6;i<current.Length;i+=8)
                        {
                            float t=Mathf.HalfToFloat(BitConverter.ToUInt16(control,i));
                            float delta=Mathf.Abs(t-Mathf.HalfToFloat(BitConverter.ToUInt16(current,i)));
                            if(t>0.05f && t<0.98f && delta>.001f) partial++;
                            if(t==1 && delta>.001f) clear++;
                        }
                        Debug.Log($"[ReAtmoTest] edge {name} pixels={pixels} partial={partial} clear={clear}");
                        if(pixels<100 || partial<32 || clear!=0)
                            throw new Exception("Missing cloud edge pressure or pressure in clear air: "+name);
                    }
                    view.PressureGain=1;
                    CheckEdge("pulse");
                    view.PressureGain=0;
                    BowShockPass.Fit(view,(Vector3)view.PressureFront,new Vector3(.012f,.035f,.012f),Matrix4x4.identity,Vector3.down,2.5f,1);
                    CheckEdge("bow");

                    // An elevated cloud deck on a rescaled or custom body.
                    // A 20 km camera is above the local surface-effects cutoff.
                    deck.Release();
                    deck.BottomKm=19;
                    deck.ThicknessKm=deck.Flat.ThicknessKm=3;
                    deck.Flat.AltitudeKm=20.5f;
                    deck.Flat.ShellRadiusM=(view.RadiusKm+20.5f)*1000;
                    deck.Flat.Coverage=.84f;
                    view.CameraPosKm=Vector3.up*(view.RadiusKm+20);
                    view.CloudShocks=false;
                    if(!VolumeCloudPass.WakeInRange(view.Volumes,20,1) ||
                        VolumeCloudPass.WakeInRange(view.Volumes,18,1) ||
                        VolumeCloudPass.WakeInRange(view.Volumes,20,226))
                        throw new Exception("Upper deck wake gate");
                    cam.transform.rotation=Quaternion.identity;
                    var calm=Frame("high-calm");
                    view.WakeNodes[0]=new Vector4(.11f,0,.31f,.064f);
                    view.WakeNodes[1]=new Vector4(-.24f,-.035f,.49f,.078f);
                    view.WakeMotion[0]=new Vector4(.45f,0,.89f,0);
                    view.WakeMotion[1]=new Vector4(.45f,0,.89f,1);
                    view.SetWakeBounds(2);
                    int wakePixels=Changed(calm,Frame("high-wake"));
                    Debug.Log("[ReAtmoTest] upper cloud wake pixels="+wakePixels);
                    if(wakePixels<50) throw new Exception("Missing upper deck wake");
                }
                finally
                {
                    testBeforeAir=null;
                    light.Release();
                    UnityEngine.Object.DestroyImmediate(light);
                }
            }
            finally
            {
                deck.Release();
                drawFlare=saved;
            }
        }

        private static void WindContinuity()
        {
            const int width=513;
            var material=Mat("Hidden/ReAtmo/Test/WindContinuity");
            var target=new RenderTexture(width,1,0,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);
            var cb=new CommandBuffer();
            try
            {
                if(!target.Create()) throw new Exception("Wind continuity target");
                material.SetTexture(ShaderIds.VolShapeTex,CloudNoise.Shape);
                material.SetTexture(ShaderIds.VolDetailTex,CloudNoise.Detail);
                material.SetVector("_RV_Noise",new Vector4(0.25f,3,0,0));
                material.SetVector("_RV_Stream",new Vector4(1,1,0,0));
                int samples=0;
                float seam=0,pole=0,control=0;
                foreach(float radius in new[]{150f,600f,1500f,6371f,10000f})
                foreach(float phase in new[]{0f,.35f,.92f})
                {
                    material.SetVector("_RV_Shell",new Vector4(radius+2,radius+5,0,0));
                    material.SetVector("_RV_Offset",new Vector4(phase,-phase,phase*.43f,0));
                    cb.Clear();
                    cb.SetRenderTarget(target);
                    cb.DrawProcedural(Matrix4x4.identity,material,0,MeshTopology.Triangles,3,1);
                    Graphics.ExecuteCommandBuffer(cb);
                    var bytes=ReadCloudDepthBytes(target,TextureFormat.RGBAFloat);
                    for(int i=0;i<bytes.Length;i+=16)
                    {
                        float a=BitConverter.ToSingle(bytes,i), b=BitConverter.ToSingle(bytes,i+4);
                        float north=BitConverter.ToSingle(bytes,i+8), south=BitConverter.ToSingle(bytes,i+12);
                        if(!(a>=0 && b>=0 && north>=0 && south>=0)) throw new Exception("Invalid wind sample");
                        seam=Mathf.Max(seam,a);
                        control+=b;
                        pole=Mathf.Max(pole,Mathf.Max(north,south));
                        samples++;
                    }
                }
                control/=samples;
                Debug.Log($"[ReAtmoTest] street samples={samples} peak 2 cm gap={seam} polar warp={pole} 1.4 km mean change={control}");
                if (samples!=15*width || seam>0.002f || pole>0.00002f || control<0.002f)
                    throw new Exception("Cloud street seam or insensitive wind control");
            }
            finally
            {
                cb.Release();
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
            }
        }

        private static void CloudClearanceViews()
        {
            var cam = NewCamera(0.2f, 300000f);
            cam.fieldOfView = 46;
            cam.transform.rotation = Quaternion.Euler(90, 0, 0);
            cam.transform.position = Vector3.up * 8000;
            var terrain = new Texture2D(24,24,TextureFormat.RGBA32,false,true)
                { filterMode=FilterMode.Bilinear, wrapMode=TextureWrapMode.Clamp };
            var light = new RenderTexture(SequenceWidth/2,SequenceHeight/2,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);
            var layer = new VolumeCloudLayer
            {
                Name="Local deck", BottomKm=1.5f, ThicknessKm=3.5f, Density=5.5f, Shafts=0.65f,
                ShapeSizeKm=4.2f, DetailSizeKm=0.36f,
                Flat=new FlatCloudLayer { AltitudeKm=3.25f, ThicknessKm=3.5f, Coverage=0.98f,
                    WeatherTypes=true, Seed=9.4f, Evolution=0.39f, BaseFrequency=4.3f, Tint=Color.white }
            };
            bool flare=drawFlare;
            drawFlare=false;
            try
            {
                if (!light.Create()) throw new Exception("Cloud clearance MRT");
                testBeforeAir=cb=>cb.CopyTexture(new RenderTargetIdentifier(ShaderIds.VolBuffer0),new RenderTargetIdentifier(light));
                foreach (bool earth in new[]{false,true})
                {
                    if (earth)
                    {
                        luts.Release();
                        medium=new AtmosphereMedium
                        {
                            GroundRadius=6371, Height=125, RayleighScaleHeight=8, MieScaleHeight=1.2f,
                            RayleighScattering=new Vector3(.0464f,.1085f,.2648f)/8f,
                            MieScattering=Vector3.one*.013f/1.2f, MieExtinction=Vector3.one*.015f/1.2f,
                            Absorption=new Vector3(.00975f,.0282f,.0013f)/15, AbsorptionCenter=25, AbsorptionHalfWidth=15
                        };
                        luts=new AtmosphereLuts();
                        luts.Build(lutMaterial,medium);
                    }
                    var view=new PlanetView
                    {
                        Name=earth?"Earth":"Kerbin", RadiusKm=medium.GroundRadius, Medium=medium, Luts=luts,
                        UnitsToKm=.001f, ApplyBackground=true, Time=740, SunDir=new Vector3(.16f,.98f,.08f).normalized,
                        CameraPosKm=Vector3.up*(medium.GroundRadius+8), Terrain=terrain,
                        TerrainEast=new Vector4(1f/30,0,0,.5f), TerrainNorth=new Vector4(0,0,1f/30,.5f),
                        TerrainRelief=new Vector4(6.9f,0,0,0)
                    };
                    layer.Flat.ShellRadiusM=(view.RadiusKm+3.25f)*1000;
                    view.Volumes.Add(layer);
                    void Survey(bool ridge)
                    {
                        for(int y=0;y<24;y++) for(int x=0;x<24;x++)
                            terrain.SetPixel(x,y,new Color(ridge && x>=12 ? 1 : 0,0,128f/255,0));
                        terrain.Apply(false,false);
                    }
                    byte[] Capture(string name,bool clearance,bool shadows)
                    {
                        view.CloudClearance=clearance;
                        view.TerrainShadows=shadows;
                        Render("dynamic-clearance-"+view.Name+"-"+name,cam,view);
                        return ReadCloudDepthBytes(light,TextureFormat.RGBAHalf);
                    }
                    Survey(true);
                    var off=Capture("off",false,false);
                    var on=Capture("on",true,false);
                    var both=Capture("both",true,true);
                    // An 8x8 central survey spans 10 km at the same 1.25 km
                    // pitch. Compare the overlapping unfeathered interior.
                    var inner=new Texture2D(8,8,TextureFormat.RGBA32,false,true)
                        { filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp };
                    garbage.Add(inner);
                    inner.SetPixels(terrain.GetPixels(8,8,8,8));
                    inner.Apply(false,false);
                    view.Terrain=inner;
                    view.TerrainEast=new Vector4(.1f,0,0,.5f);
                    view.TerrainNorth=new Vector4(0,0,.1f,.5f);
                    var initial=Capture("initial",true,false);
                    int early=0, valley=0, changed=0;
                    for(int sy=light.height/4;sy<light.height*3/4;sy++)
                    for(int sx=light.width/4;sx<light.width*3/4;sx++)
                    {
                        int j=(sy*light.width+sx)*8+6;
                        ushort warm=BitConverter.ToUInt16(initial,j);
                        ushort full=BitConverter.ToUInt16(on,j);
                        ushort bare=BitConverter.ToUInt16(off,j);
                        if(sx>light.width*.61f && warm==0x3c00 && bare<0x3bf0) early++;
                        if(sx<light.width*.39f && warm==bare && bare<0x3bf0) valley++;
                        if(Math.Abs((int)warm-full)>2) changed++;
                    }
                    Debug.Log($"[ReAtmoTest] {view.Name} first survey cleared={early} valley={valley} handoff={changed}");
                    if(early<200 || valley<200 || changed>10) throw new Exception("Early survey handoff");
                    view.Terrain=terrain;
                    view.TerrainEast=new Vector4(1f/30,0,0,.5f);
                    view.TerrainNorth=new Vector4(0,0,1f/30,.5f);
                    Survey(false);
                    view.TerrainRelief=new Vector4(.25f,0,0,0);
                    if(VolumeCloudPass.ClearanceCeiling(view,layer)!=0) throw new Exception("Low terrain did not bypass clearance");
                    var low=Capture("low",true,false);
                    int clipped=0, open=0;
                    for (int k=0;k<off.Length;k+=8)
                    {
                        int x=(k/8) % light.width;
                        ushort a=BitConverter.ToUInt16(off,k+6), b=BitConverter.ToUInt16(on,k+6);
                        if (a!=BitConverter.ToUInt16(low,k+6) || b!=BitConverter.ToUInt16(both,k+6))
                            throw new Exception("Directional mode or low terrain changed cloud coverage");
                        if (x<light.width/4)
                        {
                            if (a!=b) throw new Exception("Clouds clipped on valley side");
                            if (a<0x3bf0) open++;
                        }
                        if (x>light.width*3/4 && a<0x3bf0 && b==0x3c00) clipped++;
                    }
                    Debug.Log($"[ReAtmoTest] {view.Name} clear mountain pixels={clipped}, retained valley pixels={open}");
                    if (clipped<200 || open<200) throw new Exception("Clearance fixture lacked a cloud boundary");

                    // Hold density and sunlight fixed. In the upwind half the
                    // encoded terrain gradient should only increase opacity.
                    view.TerrainRelief=new Vector4(5.8f,0,0,0);
                    layer.Density=1.2f;
                    for(int y=0;y<24;y++) for(int x=0;x<24;x++)
                        terrain.SetPixel(x,y,new Color(.30f+.035f*(x-11.5f),0,x<12?1f/255:128f/255,0));
                    terrain.Apply(false,false);
                    var calm=Capture("calm",true,false);
                    view.TerrainLift=true;
                    var rising=Capture("rising",true,false);
                    int lifted=0;
                    for(int k=6;k<calm.Length;k+=8)
                    {
                        ushort a=BitConverter.ToUInt16(calm,k),b=BitConverter.ToUInt16(rising,k);
                        if(b+2<a) lifted++;
                        if((k/8)%light.width>light.width*.75f && a!=b)
                            throw new Exception("Upwind mask leaked across gradient");
                    }
                    Debug.Log($"[ReAtmoTest] {view.Name} windward samples={lifted}");
                    if(lifted<150) throw new Exception("No windward response");

                    // A 2.8 km ridge penetrates the 1.5-5 km deck, but
                    // leaves the separate 5.25-6.75 km layer untouched.
                    var moments=new RenderTexture(light.width,light.height,0,
                        VolumeCloudPass.MomentFormat(SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf)),
                        RenderTextureReadWrite.Linear);
                    var upperDeck=new VolumeCloudLayer
                    {
                        Name="Separated deck",BottomKm=5.25f,ThicknessKm=1.5f,Density=1.6f,
                        Flat=new FlatCloudLayer { AltitudeKm=6,ThicknessKm=1.5f,Coverage=.94f,WeatherTypes=true,
                            BaseFrequency=3.9f,Seed=2.6f,ShellRadiusM=(view.RadiusKm+6)*1000 }
                    };
                    var oldCopy=testBeforeAir;
                    try
                    {
                        if(!moments.Create()) throw new Exception("Missing mountain cloud moments");
                        testBeforeAir=cb=>
                        {
                            oldCopy(cb);
                            cb.CopyTexture(new RenderTargetIdentifier(ShaderIds.VolBuffer1),new RenderTargetIdentifier(moments));
                        };
                        for(int j=0;j<24;j++) for(int x=0;x<24;x++)
                            terrain.SetPixel(x,j,new Color(x>=12?1:.25f,0,0,0));
                        terrain.Apply(false,false);
                        view.TerrainRelief=new Vector4(2.8f,0,0,0);
                        view.MountainClouds=true;
                        var original=Capture("original-deck",false,false);
                        var beforeDepth=ReadCloudDepthBytes(moments,TextureFormat.RGBAHalf);
                        var raised=Capture("raised-deck",true,false);
                        var afterDepth=ReadCloudDepthBytes(moments,TextureFormat.RGBAHalf);
                        double mass=0, less=0, distance=0, shorter=0;
                        int clearSide=0;
                        for(int k=0;k<original.Length;k+=8)
                        {
                            int x=(k/8)%light.width;
                            if(x<light.width/4 && BitConverter.ToUInt16(original,k+6)!=BitConverter.ToUInt16(raised,k+6))
                                clearSide++;
                            if(x<light.width*3/4) continue;
                            mass+=Mathf.HalfToFloat(BitConverter.ToUInt16(beforeDepth,k+2));
                            distance+=Mathf.HalfToFloat(BitConverter.ToUInt16(beforeDepth,k));
                            less+=Mathf.HalfToFloat(BitConverter.ToUInt16(afterDepth,k+2));
                            shorter+=Mathf.HalfToFloat(BitConverter.ToUInt16(afterDepth,k));
                        }
                        double rise=distance/Math.Max(1,mass)-shorter/Math.Max(1,less);
                        Debug.Log($"[ReAtmoTest] {view.Name} ridge rise={rise:F4} km opacity={less/mass:F4} valley={clearSide}");
                        if(mass<50 || less<5 || less>=mass*.98 || rise<.10 || clearSide!=0)
                            throw new Exception("Low cloud did not lift and thin locally");
                        view.Volumes.Clear();
                        view.Volumes.Add(upperDeck);
                        var highOff=Capture("clear-deck-off",false,false);
                        var highOn=Capture("clear-deck-on",true,false);
                        if(VolumeCloudPass.ClearanceCeiling(view,upperDeck)!=0)
                            throw new Exception("Upper deck unnecessarily sampled terrain");
                        int mismatch=0, occupied=0;
                        for(int k=0;k<highOn.Length;k++)
                        {
                            if(highOn[k]!=highOff[k]) mismatch++;
                            if(k%8==6 && BitConverter.ToUInt16(highOn,k)<0x3bf0) occupied++;
                        }
                        Debug.Log($"[ReAtmoTest] {view.Name} untouched upper pixels={occupied} changed bytes={mismatch}");
                        if(occupied<200 || mismatch!=0) throw new Exception("Upper cloud field changed");
                        view.Volumes.Add(layer);
                        Capture("both-decks",true,false);
                    }
                    finally
                    {
                        view.Volumes.Clear();
                        view.Volumes.Add(layer);
                        testBeforeAir=oldCopy;
                        moments.Release();
                        UnityEngine.Object.DestroyImmediate(moments);
                        upperDeck.Release();
                    }
                    // Cross a ridge using a continuous depth mesh and a much
                    // coarser, camera-relative survey matching the runtime grid.
                    float Height(float x,float z)
                    {
                        float fold=Mathf.PerlinNoise(x*.31f+5,z*.72f+23)-.5f;
                        float bend=x-1.28f*Mathf.Sin(z*.37f)-fold*1.58f;
                        float peak=5.6f*Mathf.Exp(-Mathf.Abs(bend)*.34f-z*z*.008f);
                        float scree=Mathf.PerlinNoise(x*1.87f+34,z*2.17f+7)-.5f;
                        float shoulder=.89f*Mathf.PerlinNoise(x*.63f+6,z*.41f+15);
                        return .30f+peak*(.83f+.12f*Mathf.Cos(z*1.3f)+.06f*scree)+shoulder+.46f*scree;
                    }
                    const int side=245;
                    var land=new Mesh();
                    var ground=GameObject.CreatePrimitive(PrimitiveType.Plane);
                    var stone=new Material(Shader.Find("Standard"));
                    var texture=new Texture2D(side,side,TextureFormat.RGB24,true);
                    var sun=NewLight();
                    try
                    {
                        var vertices=new Vector3[side*side];
                        var uv=new Vector2[vertices.Length];
                        var triangles=new int[6*(side-1)*(side-1)];
                        int cursor=0;
                        for(int j=0;j<side;j++) for(int i=0;i<side;i++)
                        {
                            int k=i+j*side;
                            float x=i*32f/(side-1)-16,z=j*32f/(side-1)-16;
                            float h=Height(x,z);
                            vertices[k]=new Vector3(x,h,z)*1000;
                            uv[k]=new Vector2(i,j)/(side-1);
                            float snow=Mathf.InverseLerp(3.2f,4.8f,h+1.75f*(Mathf.PerlinNoise(x*5+6,z*4+13)-.5f)
                                -.7f*Mathf.Abs(Height(x+.12f,z)-h)/.12f);
                            texture.SetPixel(i,j,Color.Lerp(new Color(.27f,.23f,.17f),new Color(.85f,.91f,.98f),snow));
                            if(i==0 || j==0) continue;
                            triangles[cursor++]=k-side-1; triangles[cursor++]=k-1; triangles[cursor++]=k;
                            triangles[cursor++]=k-side-1; triangles[cursor++]=k; triangles[cursor++]=k-side;
                        }
                        land.vertices=vertices; land.uv=uv; land.triangles=triangles; land.RecalculateNormals();
                        ground.GetComponent<MeshFilter>().sharedMesh=land;
                        texture.Apply(); stone.mainTexture=texture; stone.SetFloat("_Glossiness",.04f);
                        ground.GetComponent<Renderer>().sharedMaterial=stone;
                        for(int j=0;j<24;j++) for(int i=0;i<24;i++)
                        {
                            float x=(i-11.5f)*1.25f,z=(j-11.5f)*1.25f;
                            float h=Height(x,z);
                            float lift=Mathf.Clamp01((Height(x+1.25f,z)-Height(x-1.25f,z))*1.4f);
                            terrain.SetPixel(i,j,new Color(h/6.5f,0,(128-127*lift)/255,0));
                        }
                        terrain.Apply(false,false);
                        view.TerrainRelief=new Vector4(6.5f,0,0,0);
                        view.UseDepth=true;
                        cam.depthTextureMode=DepthTextureMode.Depth;
                        cam.nearClipPlane=8;
                        view.SunDir=new Vector3(-.79f,.52f,-.35f).normalized;
                        sun.transform.rotation=Quaternion.LookRotation(-view.SunDir);
                        layer.Density=3.3f;
                        layer.ShapeSizeKm=1.64f;
                        layer.DetailSizeKm=.24f;
                        layer.Erosion=.52f;
                        layer.Regime=new Vector4(.72f,0,-.1f,.85f);
                        for(int f=0;f<5;f++)
                        {
                            cam.transform.position=new Vector3(-6100+3000*f,7350,-6800+430*f);
                            cam.transform.LookAt(new Vector3(0,3540,0));
                            view.CameraPosKm=Vector3.up*view.RadiusKm+cam.transform.position*.001f;
                            view.TerrainEast.w=.5f+cam.transform.position.x/30000;
                            view.TerrainNorth.w=.5f+cam.transform.position.z/30000;
                            view.Time=740+f*2;
                            view.MountainClouds=false;
                            Capture("flyby-"+f,true,false);
                            view.MountainClouds=true;
                            Capture("lifted-"+f,true,false);
                        }
                    }
                    finally
                    {
                        UnityEngine.Object.DestroyImmediate(ground);
                        UnityEngine.Object.DestroyImmediate(stone);
                        UnityEngine.Object.DestroyImmediate(texture);
                        UnityEngine.Object.DestroyImmediate(land);
                        sun.enabled=false;
                        layer.Density=5.5f;
                        layer.ShapeSizeKm=4.2f;
                        layer.DetailSizeKm=.36f;
                        layer.Erosion=.35f;
                        layer.Regime=Vector4.zero;
                        view.UseDepth=view.TerrainLift=view.MountainClouds=false;
                        view.Time=740;
                        view.CameraPosKm=Vector3.up*(view.RadiusKm+8);
                        cam.transform.rotation=Quaternion.Euler(90,0,0);
                    }

                    // Reuse the same deck at KSP scaled-space units (6 km per unit).
                    // The foreground plateau must occlude it, while a submerged
                    // mesh and disabling scaled depth must preserve its coverage.
                    var slab=GameObject.CreatePrimitive(PrimitiveType.Cube);
                    try
                    {
                        slab.layer=28;
                        slab.transform.localScale=new Vector3(4,.02f,4);
                        cam.cullingMask=1<<28;
                        cam.nearClipPlane=.005f;
                        cam.farClipPlane=100f;
                        cam.depthTextureMode=DepthTextureMode.Depth;
                        cam.transform.position=Vector3.up*(8f/6);
                        view.UnitsToKm=6f;
                        view.Terrain=null;
                        slab.transform.position=Vector3.up*(6.8f/6);
                        var baseline=Capture("scaled-off",false,false);
                        view.UseScaledTerrainDepth=true;
                        var high=Capture("scaled-ridge",true,false);
                        slab.transform.position=Vector3.down*.1f;
                        var sea=Capture("scaled-sea",true,false);
                        int blocked=0;
                        for(int k=6;k<baseline.Length;k+=8)
                        {
                            ushort a=BitConverter.ToUInt16(baseline,k);
                            if (a!=BitConverter.ToUInt16(sea,k))
                                throw new Exception("Submerged scaled mesh clipped clouds");
                            if (a<0x3bf0 && BitConverter.ToUInt16(high,k)==0x3c00) blocked++;
                        }
                        Debug.Log($"[ReAtmoTest] {view.Name} scaled terrain occluded pixels={blocked}");
                        if (blocked<200) throw new Exception("Scaled relief failed to occlude clouds");
                    }
                    finally
                    {
                        UnityEngine.Object.DestroyImmediate(slab);
                        cam.cullingMask=~0;
                        cam.nearClipPlane=.2f;
                        cam.farClipPlane=300000f;
                        cam.depthTextureMode=DepthTextureMode.None;
                        cam.transform.position=Vector3.up*8000;
                    }
                }
            }
            finally
            {
                testBeforeAir=null;
                drawFlare=flare;
                layer.Release();
                light.Release();
                UnityEngine.Object.DestroyImmediate(light);
                UnityEngine.Object.DestroyImmediate(terrain);
            }
        }

        private static void BasinViews()
        {
            var cam=NewCamera(0.12f,300000f);
            cam.fieldOfView=48;
            cam.transform.rotation=Quaternion.Euler(1,0,0);
            bool saved=drawFlare;
            drawFlare=false;
            var map=new Texture2D(24,24,TextureFormat.RGBA32,false,true)
                { filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp };
            try
            {
                foreach(bool earth in new[]{false,true})
                {
                    if(earth)
                    {
                        luts.Release();
                        medium=new AtmosphereMedium
                        {
                            GroundRadius=6371,Height=125,RayleighScaleHeight=8,MieScaleHeight=1.2f,
                            RayleighScattering=new Vector3(.0464f,.1085f,.2648f)/8f,
                            MieScattering=Vector3.one*.013f/1.2f,MieExtinction=Vector3.one*.015f/1.2f,
                            Absorption=new Vector3(.00975f,.0282f,.0013f)/15,AbsorptionCenter=25,AbsorptionHalfWidth=15
                        };
                        luts=new AtmosphereLuts();
                        luts.Build(lutMaterial,medium);
                    }
                    float floor=earth ? 4.2f : 2.4f;
                    var v=new PlanetView { Name=earth ? "Earth" : "Kerbin",RadiusKm=medium.GroundRadius,
                        Medium=medium,Luts=luts,ApplyBackground=true,SunDir=new Vector3(.71f,-.023f,.704f).normalized,
                        CameraPosKm=Vector3.up*(medium.GroundRadius+floor+.088f),RadiationFog=.6f,
                        Terrain=map,TerrainEast=new Vector4(1f/30,0,0,.5f),TerrainNorth=new Vector4(0,0,1f/30,.5f),
                        TerrainRelief=new Vector4(2,floor,floor+.1f,0) };
                    void Map(bool enclosed)
                    {
                        for(int y=0;y<24;y++)for(int x=0;x<24;x++)
                        {
                            float wall=Mathf.SmoothStep(0,1,Mathf.InverseLerp(1.8f,4.5f,Mathf.Abs(x-11.5f)));
                            map.SetPixel(x,y,new Color(wall,wall,enclosed ? (1+127*wall)/255f : 128f/255f,0));
                        }
                        map.Apply(false,false);
                    }
                    Color32[] Capture(string suffix,float enabled)
                    {
                        v.TerrainRelief.w=enabled;
                        Color32[] pixels=null;
                        Render("dynamic-basin-"+v.Name+"-"+suffix,cam,v,capture:p=>pixels=p);
                        return pixels;
                    }
                    int Diff(Color32[] a,Color32[] b)
                    {
                        int count=0;
                        for(int i=0;i<a.Length;i++)
                            if(Math.Abs(a[i].r-b[i].r)+Math.Abs(a[i].g-b[i].g)+Math.Abs(a[i].b-b[i].b)>3)count++;
                        return count;
                    }
                    Map(true);
                    var clear=Capture("off",0);
                    int wet=Diff(clear,Capture("inversion",1));
                    var eye=v.CameraPosKm;
                    var orientation=cam.transform.rotation;
                    v.CameraPosKm=Vector3.up*(medium.GroundRadius+floor+10);
                    cam.transform.rotation=Quaternion.Euler(90,0,0);
                    int overhead=Diff(Capture("overhead",1),Capture("overhead-off",0));
                    Debug.Log($"[ReAtmoTest] {v.Name} overhead pool={overhead}");
                    if(overhead<80) throw new Exception("High camera skipped thin basin fog");
                    v.CameraPosKm=eye;
                    cam.transform.rotation=orientation;
                    v.RadiationFog=0;
                    int wind=Diff(Capture("windy",1),Capture("windy-off",0));
                    v.RadiationFog=.6f;
                    Map(false);
                    int exposed=Diff(Capture("exposed",1),Capture("exposed-off",0));
                    Debug.Log($"[ReAtmoTest] {v.Name} basin fog inversion={wet}, windy={wind}, exposed={exposed}");
                    if(wet<100 || wind>0 || exposed>0) throw new Exception("Basin fog controls failed");
                }
            }
            finally { drawFlare=saved; UnityEngine.Object.DestroyImmediate(map); }
        }

        private static void FogBowViews()
        {
            var cam = NewCamera(0.2f, 250000f);
            cam.fieldOfView = 55;
            cam.transform.rotation = Quaternion.Euler(-8, 0, 0);
            var view = new PlanetView
            {
                Name = "Kerbin",
                RadiusKm = medium.GroundRadius,
                CameraPosKm = Vector3.up * (medium.GroundRadius + 0.015f),
                Medium = medium,
                Luts = luts,
                ApplyBackground = true,
                SunDir = Quaternion.Euler(-22, 180, 0) * Vector3.forward,
                AirOptics = new Vector4(0, 0.65f, 0.06f, 0),
                AirOpticsClimate = new Vector4(0, 0, 0.5f, 0),
                RadiationFog = 0.15f,
            };

            // Keep all scene inputs fixed within each pair. Only the fogbow switch changes.
            bool previousFlare = drawFlare;
            drawFlare = false;
            try
            {
                Color32[] Capture(string name, float fogBow)
                {
                    view.FogBow = fogBow;
                    Color32[] pixels = null;
                    Render(name, cam, view, capture: values => pixels = values);
                    return pixels;
                }

                Color32[] wet = Capture("fogbow-wet", 1);
                Color32[] wetDisabled = Capture("fogbow-wet-disabled", 0);
                view.SunColor = Color.black;
                Color32[] eclipse = Capture("fogbow-eclipse", 1);
                Color32[] eclipseDisabled = Capture("fogbow-eclipse-disabled", 0);
                view.SunColor = Color.white;
                view.AirOptics.y = 0;
                view.RadiationFog = 0;
                Color32[] dry = Capture("fogbow-dry", 1);
                Color32[] dryDisabled = Capture("fogbow-dry-disabled", 0);

                float tanV = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
                int arcPixels = 0;
                int centerPeak = 0;
                int arcPeak = 0;
                for (int y = 0; y < Height; y += 3)
                for (int x = 0; x < Width; x += 3)
                {
                    Vector3 ray = cam.transform.rotation * new Vector3(
                        (2f * (x + 0.5f) - Width) / Height * tanV,
                        (2f * (y + 0.5f) / Height - 1f) * tanV, 1f).normalized;
                    if (ray.y < 0.025f) continue; // Keep the measurement above the ground and horizon.
                    float angle = Mathf.Acos(Mathf.Clamp(Vector3.Dot(ray, -view.SunDir), -1f, 1f)) * Mathf.Rad2Deg;
                    int i = y * Width + x;
                    int increase = wet[i].r + wet[i].g + wet[i].b -
                        wetDisabled[i].r - wetDisabled[i].g - wetDisabled[i].b;
                    if (angle >= 31 && angle <= 45)
                    {
                        arcPeak = Math.Max(arcPeak, increase);
                        if (increase >= 3) arcPixels++;
                    }
                    else if (angle <= 26) centerPeak = Math.Max(centerPeak, increase);
                }
                Debug.Log($"[ReAtmoTest] fogbow angular probe: arc pixels={arcPixels}, arc peak={arcPeak}, center peak={centerPeak}");
                if (arcPixels < 12 || arcPeak <= centerPeak + 2)
                    throw new Exception("Fogbow did not brighten the sky along the expected antisolar arc");

                AssertFogBowControl("eclipse", eclipse, eclipseDisabled);
                AssertFogBowControl("dry", dry, dryDisabled);
            }
            finally
            {
                drawFlare = previousFlare;
            }
        }

        private static void AssertFogBowControl(string condition, Color32[] enabled, Color32[] disabled)
        {
            for (int i = 0; i < enabled.Length; i++)
            {
                Color32 a = enabled[i], b = disabled[i];
                if (Math.Abs(a.r - b.r) > 1 || Math.Abs(a.g - b.g) > 1 || Math.Abs(a.b - b.b) > 1)
                    throw new Exception("Fogbow changed the " + condition + " control image");
            }
        }

        private static void OpticalViews(bool trailsOnly = false)
        {
            if (Mathf.Abs(PlanetPasses.ReflectorPhase(1) - 1) > 0.001f ||
                PlanetPasses.ReflectorPhase(-1) > 0.001f ||
                SunFlarePass.DiscVisibility(0, 0.004, 0.005) > 0.001f ||
                SunFlarePass.DiscVisibility(0.02, 0.004, 0.005) < 0.999f ||
                Mathf.Abs(SunFlarePass.DiscVisibility(0.005, 0.004, 0.005) - 0.59f) > 0.04f)
                throw new Exception("Reflector phase and eclipse geometry");
            if (!TrailMoisture.CanCondense(218, 24500, 1.15f) ||
                TrailMoisture.CanCondense(260, 24500, 1.15f) ||
                TrailMoisture.CanCondense(210, 400, 1.15f))
                throw new Exception("Contrail mixing threshold");
            Debug.Log("[ReAtmoTest] optical geometry and contrail thresholds passed");
            luts.Release();
            medium = new AtmosphereMedium
            {
                GroundRadius = 6371, Height = 125, RayleighScaleHeight = 8, MieScaleHeight = 1.2f,
                RayleighScattering = new Vector3(.0464f,.1085f,.2648f) / 8f,
                MieScattering = Vector3.one * .013f / 1.2f, MieExtinction = Vector3.one * .015f / 1.2f,
                Absorption = new Vector3(.00975f,.0282f,.0013f) / 15,
                AbsorptionCenter = 25, AbsorptionHalfWidth = 15
            };
            luts = new AtmosphereLuts();
            luts.Build(lutMaterial, medium);
            var cam = NewCamera(0.14f, 900000f);
            cam.depthTextureMode = DepthTextureMode.Depth;
            cam.fieldOfView = 46;
            var view = new PlanetView { Name = "Earth", RadiusKm = medium.GroundRadius, Medium = medium,
                Luts = luts, SunDir = new Vector3(0.12f,0.22f,0.97f).normalized, UseDepth = true };
            var cliff = GameObject.CreatePrimitive(PrimitiveType.Cube);
            garbage.Add(cliff);
            cliff.transform.localScale = new Vector3(160,180,35);
            var rock = new Material(Shader.Find("Standard")) {color = new Color(0.12f,0.10f,0.083f)};
            garbage.Add(rock);
            cliff.GetComponent<Renderer>().sharedMaterial = rock;
            var cover = new VolumeCloudLayer { Name = "Lens cumulus", BottomKm = 0.8f, ThicknessKm = 1.6f,
                Density = 5, ShapeSizeKm = 1.2f, DetailSizeKm = 0.15f, ShadowStrength = 0.8f,
                Flat = new FlatCloudLayer { Name = "Broken cumulus", AltitudeKm = 1.6f, ThicknessKm = 1.6f,
                    ShellRadiusM = 6372600f, Coverage = 0.75f, BaseFrequency = 6.5f, Erosion = 0.42f, Seed = 8.41f } };
            try
            {
                if (trailsOnly)
                {
                    view.Volumes.Add(cover);
                    TrailMotionViews(cam, view);
                    return;
                }
                var lamp = NewLight();
                lamp.transform.rotation = Quaternion.LookRotation(-view.SunDir);
                cam.transform.rotation = Quaternion.LookRotation(new Vector3(0,0.13f,1));
                view.CameraPosKm = Vector3.up * (medium.GroundRadius + 0.12f);
                testLens = new SunFlareView { Style = new SunFlareStyle(), Direction = view.SunDir,
                    AngularRadius = 0.00465f, Air = view, UseDepth = true };
                var center = view.SunDir * 410;
                for (int frame = 0; frame < 9; frame++)
                {
                    view.Time = 760 + frame * 2.4f;
                    cliff.SetActive(frame < 4);
                    cliff.transform.position = center + Vector3.right * Mathf.Lerp(0,155,frame / 3f);
                    if (frame == 5)
                    {
                        view.Volumes.Add(cover);
                        testLens.Clouds.Add(view);
                    }
                    if (frame >= 5)
                    {
                        cam.transform.position = new Vector3((frame - 5) * 230, 0, 0);
                        view.CameraPosKm = Vector3.up * (medium.GroundRadius + 0.12f) + cam.transform.position * 0.001f;
                    }
                    Render($"dynamic-lens-{frame:00}", cam, view);
                }
                view.Volumes.Clear();
                testLens.Clouds.Clear();
                cam.transform.rotation = Quaternion.Euler(-2f,0,0);
                for (int i = 0; i < 8; i++)
                {
                    float altitude = Mathf.Lerp(-0.025f,0.105f,i/7f);
                    view.SunDir = new Vector3(-0.15f + i*0.012f,altitude,1).normalized;
                    testLens.Direction = view.SunDir;
                    float apparent = Mathf.Asin((float)(view.RadiusKm / view.CameraPosKm.magnitude));
                    double separation = Math.Acos(Vector3.Dot(-view.CameraPosKm.normalized,view.SunDir));
                    testLens.Visibility = SunFlarePass.DiscVisibility(separation,testLens.AngularRadius,apparent);
                    Render($"dynamic-sunrise-{i:00}",cam,view);
                }
                testLens = null;
                view.Volumes.Clear();
                drawFlare = false;
                cam.transform.position = Vector3.zero;
                cam.transform.rotation = Quaternion.Euler(-17f,0,0);
                view.CameraPosKm = Vector3.up * (medium.GroundRadius + 0.012f);
                view.SunDir = new Vector3(-0.4f,-0.79f,0.25f).normalized;
                Vector3 bearing = new Vector3(0.08f,0.23f,0.97f).normalized;
                view.ReflectorDirection = new Vector4(bearing.x,bearing.y,bearing.z,0.0075f);
                view.WaterEast = Vector3.right;
                view.SeaState = new Vector4(8,4,9,3);
                view.OceanOrigin = new Vector4(0,0,12,1);
                view.Surface = new Vector4(1,0,0,0);
                view.Volumes.Add(cover);
                lamp.intensity = 0;
                var moon = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                var moonMaterial = new Material(Shader.Find("Unlit/Color"));
                moon.GetComponent<Renderer>().sharedMaterial = moonMaterial;
                moon.transform.localScale = Vector3.one * 5350;
                garbage.Add(moon);
                garbage.Add(moonMaterial);
                for (int i = 0; i < 8; i++)
                {
                    view.Time = 841 + i * 0.31f;
                    view.ReflectorDirection.x = bearing.x - i * 0.019f;
                    float light = Mathf.Lerp(0.004f,0.073f,i/7f);
                    view.ReflectedLight = new Vector4(light * 0.76f, light * 0.91f, light, light);
                    moon.transform.position = ((Vector3)view.ReflectorDirection).normalized * 353000;
                    moonMaterial.color = Color.Lerp(new Color(0.29f,0.13f,0.09f),new Color(0.86f,0.90f,0.99f),i/7f);
                    WindSwell.Advance(view.Swell, new Vector2(8,4), 9.81f, Vector2.zero, i > 0 ? 0.31f : 0);
                    Render($"dynamic-moonlight-{i:00}", cam, view);
                }
                view.Surface = Vector4.zero;
                moon.SetActive(false);
                view.ReflectedLight = Vector4.zero;
                TrailMotionViews(cam, view);
            }
            finally
            {
                testLens = null;
                cover.Release();
            }
        }

        private static void TrailMotionViews(Camera cam, PlanetView view)
        {
            drawFlare = false;
            cam.transform.position = Vector3.zero;
            view.CameraPosKm = Vector3.up * (medium.GroundRadius + 1.86f);
            view.SunDir = new Vector3(-0.59f,0.53f,-0.61f).normalized;
            cam.transform.rotation = Quaternion.Euler(3f,0,0);
            view.FlightTrails = new TrailSegments();
            for (int i = 0; i < 10; i++)
            {
                view.Time = 1230 + i * 0.6f;
                view.FlightTrails.Clear();
                for (int port = -1; port <= 1; port++)
                for (int j = 0; j < 12; j++)
                {
                    Vector3 Smoke(float age) => new Vector3(port * 0.034f + 0.56f * Mathf.Pow(age,1.5f),
                        0.91f - age * 2.48f + 0.023f * i, 2.8f + port * 0.05f + age * 2.86f);
                    float age0 = j / 12f, age1 = (j + 1) / 12f;
                    view.FlightTrails.Add(Smoke(age0),Smoke(age1),0.025f + age0 * 0.115f,
                        0.025f + age1 * 0.115f,2.9f - 1.93f*age0,false,age0*21f,port*13+j);
                }
                // One contrail is in front of the cloud deck and one crosses into it.
                for (int port = 0; port < 2; port++)
                for (int j = 0; j < 12; j++)
                {
                    Vector3 Ice(float age) => new Vector3(-1.85f + age * 4.85f,
                        0.47f - port*0.60f + 0.07f * Mathf.Sin(age * 2 + 0.08f*i), 9.3f + age * 3.8f);
                    float age0 = j/12f, age1 = (j+1)/12f;
                    view.FlightTrails.Add(Ice(age0),Ice(age1),0.021f+age0*0.082f,0.021f+age1*0.082f,
                        1.45f-age0*0.50f,true,age0*85,port*3.7f);
                }
                Render($"dynamic-trails-{i:00}", cam, view);
            }
        }

        private static void DynamicViews(string only)
        {
            bool cloud = only == "dynamic" || only == "dynamic-cloud";
            bool wake = only == "dynamic" || only == "dynamic-wake";
            bool waves = only == "dynamic" || only == "dynamic-waves";
            bool tornado = only == "dynamic" || only == "dynamic-tornado";
            bool plasma = only == "dynamic" || only == "dynamic-plasma";
            bool manual = only == "dynamic-work";
            bool shafts = only == "dynamic" || only == "dynamic-shafts" || manual;
            if (!cloud && !wake && !waves && !tornado && !plasma && !shafts) throw new ArgumentException("Unknown dynamic scene: " + only);
            drawFlare = false;
            medium = new AtmosphereMedium
            {
                GroundRadius = 6371f, Height = 140f, RayleighScaleHeight = 8f, MieScaleHeight = 1.2f,
                RayleighScattering = new Vector3(.0464f,.1085f,.2648f) / 8f,
                MieScattering = Vector3.one * .013f / 1.2f, MieExtinction = Vector3.one * .015f / 1.2f,
                Absorption = new Vector3(.00975f,.0282f,.0013f) / 15,
                AbsorptionCenter = 25f, AbsorptionHalfWidth = 15f
            };
            luts.Release();
            luts = new AtmosphereLuts();
            luts.Build(lutMaterial, medium);
            var cam = NewCamera(0.2f, 25000000f);
            cam.depthTextureMode = DepthTextureMode.Depth;
            cam.fieldOfView = 58;
            var baseView = new PlanetView { Name = "Earth", RadiusKm = medium.GroundRadius, Medium = medium,
                Luts = luts, SunDir = new Vector3(0.35f, 0.74f, -0.57f).normalized, UseDepth = true };

            if (cloud)
            {
                var layer = new FlatCloudLayer { Name = "Earth weather", AnnualWeather = true, WeatherTypes = true,
                    Coverage = 0.55f, Opacity = 0.9f, AltitudeKm = 6.1f, ThicknessKm = 10, DetailFrequency = 370f,
                    BaseFrequency = 6.2f, Erosion = 0.55f, Bands = 1.2f, ShellRadiusM = 6377100f, Seed = 9.82f };
                Vector3 centre = EarthWeather.Cyclone(TyphoonTime, 0, out _);
                var terrain = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                garbage.Add(terrain);
                const float unitsToKm = 6f;
                terrain.transform.localScale = Vector3.one * (2f * medium.GroundRadius / unitsToKm);
                terrain.transform.rotation = Quaternion.FromToRotation(centre, Vector3.up);
                baseView.WorldToBody = Matrix4x4.Rotate(Quaternion.Inverse(terrain.transform.rotation));
                var surface = new Material(Shader.Find("Standard")) { color = new Color(.06f, .17f, .30f) };
                surface.SetFloat("_Glossiness", 0.06f);
                garbage.Add(surface);
                terrain.GetComponent<Renderer>().sharedMaterial = surface;
                string blueMarble = Path.Combine(Application.dataPath, "../../build/review/bluemarble-2048.png");
                if (File.Exists(blueMarble))
                {
                    var texture = new Texture2D(2, 2, TextureFormat.RGB24, true);
                    garbage.Add(texture);
                    if (texture.LoadImage(File.ReadAllBytes(blueMarble)))
                    {
                        surface.color = Color.white;
                        surface.mainTexture = texture;
                    }
                }
                var sunLight = NewLight();
                sunLight.transform.rotation = Quaternion.LookRotation(-baseView.SunDir);
                sunLight.intensity = 1f;
                baseView.UnitsToKm = unitsToKm;
                baseView.Clouds.Add(layer);
                for (int i = 0; i < 12; i++)
                {
                    baseView.Time = TyphoonTime + (i - 5) * 7200.0;
                    Vector3 orbit = new Vector3(-0.11f + i * 0.018f, 1.13f, -0.24f).normalized;
                    baseView.CameraPosKm = orbit * (medium.GroundRadius + 1300f);
                    cam.transform.position = baseView.CameraPosKm / unitsToKm;
                    cam.transform.rotation = Quaternion.LookRotation(-orbit + Vector3.forward*0.47f, Vector3.right);
                    Render($"dynamic-cloud-{i:00}", cam, baseView);
                }
                terrain.SetActive(false);
                sunLight.enabled = false;
                baseView.Clouds.Clear();
                baseView.WorldToBody = Matrix4x4.identity;
                baseView.UnitsToKm = 0.001f;
                cam.transform.position = Vector3.zero;
            }
            if (wake)
            {
                var liquid = new VolumeCloudLayer { Name = "Cumulus", BottomKm = 1.5f, ThicknessKm = 2.8f, Density = 3.5f,
                    ShapeSizeKm = 1.7f, DetailSizeKm = 0.22f, Flat = new FlatCloudLayer { Name = "Cumulus",
                        ShellRadiusM = 6373900f, AltitudeKm = 2.9f, ThicknessKm = 2.8f, Coverage = 0.78f, BaseFrequency = 7.8f } };
                try
                {
                    baseView.Volumes.Add(liquid);
                    baseView.CameraPosKm = Vector3.up * (medium.GroundRadius + 2.75f);
                    cam.transform.rotation = Quaternion.Euler(-2f, 0f, 0f);
                    for (int i = 0; i < 10; i++)
                    {
                        baseView.Time = 320 + i * 1.1;
                        Vector3 start = new Vector3(-0.36f + i * 0.075f, 0.18f, 2.1f);
                        for (int j = 0; j < 10; j++)
                        {
                            float age = j * 1.5f;
                            Vector3 pos = start + new Vector3(-0.17f * j, -0.033f * age, 0.18f * j);
                            baseView.WakeNodes[j] = new Vector4(pos.x,pos.y,pos.z,0.08f + 0.013f*age);
                            baseView.WakeMotion[j] = new Vector4(0.68f,0f,0.73f,age);
                        }
                        baseView.SetWakeBounds(10);
                        Render($"dynamic-wake-{i:00}", cam, baseView);
                    }
                }
                finally
                {
                    liquid.Release();
                    baseView.Volumes.Clear();
                    baseView.WakeCount = 0;
                }
            }
            if (waves)
            {
                baseView.CameraPosKm = Vector3.up * (medium.GroundRadius + 0.0058f);
                baseView.OceanOrigin = new Vector4(0, 0, 5.8f, 1f);
                baseView.WaterEast = Vector3.right;
                baseView.SeaState = new Vector4(21, 4, 23, 8);
                cam.transform.rotation = Quaternion.Euler(5f, 0f, 0f);
                for (int i = 0; i < 12; i++)
                {
                    baseView.Time = 310 + i * 0.24;
                    baseView.Surface = new Vector4(1, 0, 0, (float)baseView.Time);
                    WindSwell.Advance(baseView.Swell, new Vector2(21f, 4f), 9.81f, Vector2.zero, i > 0 ? 0.24f : 0f);
                    Render($"dynamic-waves-{i:00}", cam, baseView);
                }
                baseView.Surface = Vector4.zero;
            }
            if (tornado)
            {
                baseView.CameraPosKm = Vector3.up * (medium.GroundRadius + 0.66f);
                cam.transform.rotation = Quaternion.Euler(-4f, 0f, 0f);
                for (int i = 0; i < 12; i++)
                {
                    baseView.Time = 370 + i * 0.55;
                    baseView.TornadoOrigin = new Vector4(-0.52f + i*0.068f,-0.65f,4.15f,2.05f);
                    baseView.TornadoMotion = new Vector4(0.31f,0f,0.19f,Mathf.Lerp(0.46f,0.97f,i/11f));
                    Render($"dynamic-tornado-{i:00}", cam, baseView);
                }
                baseView.TornadoOrigin = Vector4.zero;
            }
            if (shafts)
            {
                var veil = new VolumeCloudLayer { Name = "Sun shafts", BottomKm = 2.7f, ThicknessKm = 1.05f,
                    Shafts = 1f, ShadowStrength = 0.7f, Density = 3.9f, ShapeSizeKm = 2.1f, DetailSizeKm = 0.24f,
                    Flat = new FlatCloudLayer { Name = "Broken cover", BaseFrequency = 8f, Coverage = 0.53f,
                        AltitudeKm = 3.225f, ThicknessKm = 1.05f, ShellRadiusM = 6374225f, Seed = 4.85f } };
                try
                {
                    baseView.Volumes.Add(veil);
                    baseView.SunDir = new Vector3(0.23f,0.31f,0.92f).normalized;
                    cam.transform.rotation = Quaternion.LookRotation(new Vector3(0.02f,0.20f,1f));
                    if (manual)
                    {
                        TestManualCloudWork();
                        cam.transform.position = new Vector3(540f,420f,0);
                        baseView.CameraPosKm = Vector3.up * medium.GroundRadius + 0.001f * cam.transform.position;
                        baseView.Time = 10569;
                        void Sweep(string label)
                        {
                            Color32[] reference = null;
                            foreach (int percent in new[] { 100, 99, 85, 75, 65, 50 })
                            {
                                Color32[] frame = null;
                                Render("dynamic-work-" + label + percent, cam, baseView, false, pixels => frame = pixels);
                                if (reference == null) reference = frame;
                                long error = 0, bias = 0;
                                int outliers = 0;
                                for (int k = 0; k < frame.Length; k++)
                                {
                                    int dr = frame[k].r - reference[k].r;
                                    int dg = frame[k].g - reference[k].g;
                                    int db = frame[k].b - reference[k].b;
                                    error += Math.Abs(dr) + Math.Abs(dg) + Math.Abs(db);
                                    bias += dr + dg + db;
                                    if (Math.Max(Math.Abs(dr), Math.Max(Math.Abs(dg), Math.Abs(db))) > 25) outliers++;
                                }
                                double count = 3.0 * frame.Length;
                                Debug.Log($"[ReAtmoTest] {label}work={percent} mae={error/count:F4} bias={bias/count:F4} outliers={outliers}");
                                if (Math.Abs(bias) > 3 * count || error > 4 * count || outliers > frame.Length / 200)
                                    throw new Exception("Visible cloud exposure shift at " + percent);
                            }
                        }
                        Sweep("");
                        veil.Release();
                        veil.BottomKm = 1.5f;
                        veil.ThicknessKm = 3.5f;
                        veil.Flat.AltitudeKm = 3.25f;
                        veil.Flat.ThicknessKm = 3.5f;
                        veil.Flat.ShellRadiusM = (medium.GroundRadius + 3.25f)*1000;
                        veil.Flat.WeatherTypes = true;
                        veil.Flat.Coverage = 0.92f;
                        veil.ShapeSizeKm = 4.2f;
                        veil.DetailSizeKm = 0.36f;
                        cam.transform.position = new Vector3(540,5700,0);
                        baseView.CameraPosKm = Vector3.up * medium.GroundRadius + 0.001f * cam.transform.position;
                        cam.transform.rotation = Quaternion.Euler(32,0,0);
                        Sweep("deck-");
                    }
                    else for(int i=0; i<8; i++)
                    {
                        cam.transform.position = new Vector3(i*180f,420f,0);
                        baseView.CameraPosKm = Vector3.up*medium.GroundRadius+0.001f*cam.transform.position;
                        baseView.Time = 10500 + i*23.0;
                        Render($"dynamic-shafts-{i:00}",cam,baseView);
                    }
                }
                finally
                {
                    veil.Release();
                    baseView.Volumes.Clear();
                    baseView.SunDir = new Vector3(0.35f, 0.74f, -0.57f).normalized;
                }
            }
            if (plasma)
            {
                if (PlanetPasses.PlasmaHeat(7400,21,0.00009f,4.5f) <= 0.5f ||
                    PlanetPasses.PlasmaHeat(900,3,0.1f,4.5f) > 0.001f)
                    throw new Exception("Reentry heating response");
                if (PlanetPasses.EntryHeat(8000,24,0,3,215,1.4f,680)!=0 ||
                    PlanetPasses.EntryHeat(680,2,1,3,280,1.4f,680)!=0 ||
                    PlanetPasses.EntryHeat(970,3,0.18f,3,280,1.4f,680)<=0 ||
                    PlanetPasses.EntryHeat(970,3,0.18f,3,280,1.4f,1050)!=0 ||
                    PlanetPasses.EntryHeat(7400,21,0.00009f,4.5f,220,1.4f,680)<0.5f)
                    throw new Exception("Speed, atmosphere or reentry response");
                var ship = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                garbage.Add(ship);
                ship.transform.localScale = new Vector3(9.6f,24f,9.6f);
                ship.transform.rotation = Quaternion.Euler(0,0,-52);
                var hull = new Material(Shader.Find("Standard")) { color = new Color(0.27f, 0.31f, 0.34f) };
                hull.SetFloat("_Glossiness",0.64f);
                garbage.Add(hull);
                ship.GetComponent<Renderer>().sharedMaterial = hull;
                var sun = NewLight();
                sun.transform.rotation = Quaternion.LookRotation(-baseView.SunDir);
                sun.intensity = 1f;
                cam.transform.position = new Vector3(48f,39f,-146f);
                cam.transform.LookAt(new Vector3(-8f,27f,12f));
                cam.fieldOfView = 61;
                baseView.CameraPosKm = Vector3.up * (medium.GroundRadius + 82.8f) + 0.001f*cam.transform.position;
                Vector3 fromCamera = -cam.transform.position*0.001f;
                baseView.PlasmaFrame = Matrix4x4.Rotate(Quaternion.Inverse(ship.transform.rotation));
                baseView.PlasmaBounds = new Vector4(0.0052f,0.024f,0.0052f,0);
                baseView.PlasmaWind = new Vector4(0.30f,-0.89f,-0.34f,22f);
                for (int i = 0; i < 12; i++)
                {
                    baseView.Time = 401 + i * 0.13;
                    float heat = PlanetPasses.PlasmaHeat(7410-i*8,22,0.000072f+i*0.0000044f,4.9f);
                    baseView.PlasmaCenter = new Vector4(fromCamera.x,fromCamera.y,fromCamera.z,heat);
                    Render($"dynamic-plasma-{i:00}", cam, baseView);
                }
                var wing = GameObject.CreatePrimitive(PrimitiveType.Cube);
                garbage.Add(wing);
                wing.transform.rotation = Quaternion.Euler(4,-19,0);
                wing.transform.localScale = new Vector3(41f,1.05f,8.8f);
                wing.GetComponent<Renderer>().sharedMaterial = hull;
                ship.transform.rotation = wing.transform.rotation * Quaternion.Euler(90,0,0);
                ship.transform.localScale = new Vector3(7.8f,11.3f,7.8f);
                cam.transform.position = new Vector3(105,27,-96);
                cam.transform.LookAt(new Vector3(0.5f,8.8f,-21));
                baseView.CameraPosKm = Vector3.up * (medium.GroundRadius + 82.8f) + cam.transform.position*0.001f;
                fromCamera = -cam.transform.position*0.001f;
                baseView.PlasmaFrame = Matrix4x4.Rotate(Quaternion.Inverse(wing.transform.rotation));
                baseView.PlasmaBounds = new Vector4(0.0205f,0.0040f,0.0113f,0);
                for (int i=0; i<8; i++)
                {
                    baseView.Time = 405 + i*0.17;
                    Vector3 direction = wing.transform.rotation * new Vector3(0.06f+i*0.04f,0.13f,1).normalized;
                    baseView.PlasmaWind = new Vector4(direction.x,direction.y,direction.z,22);
                    baseView.PlasmaCenter = new Vector4(fromCamera.x,fromCamera.y,fromCamera.z,0.62f+i*0.031f);
                    Render($"dynamic-plasma-wide-{i:00}",cam,baseView);
                }
                // Synthetic wing outline, detached leading arc and short
                // fragments. Compare each layer at identical time and pose.
                baseView.PlasmaSkinK=2000;
                baseView.Entry=new EntryLook { Quality=2, Heat=0.86f };
                baseView.PlasmaProfileCount=16;
                baseView.PlasmaArea=212;
                baseView.PlasmaBluntness=0.58f;
                baseView.PlasmaCenter.w=0.86f;
                baseView.PlasmaPreview=true;
                baseView.Time=408.76;
                foreach (int pitch in new[]{0,35,75})
                {
                    Vector3 d=wing.transform.rotation*Quaternion.Euler(-pitch,0,0)*Vector3.forward;
                    baseView.PlasmaWind=new Vector4(d.x,d.y,d.z,21);
                    for(int k=0;k<16;k++)
                    {
                        float angle=k*Mathf.PI/8;
                        Vector3 pt=wing.transform.rotation*new Vector3(0.0205f*Mathf.Cos(angle),
                            0.0038f*Mathf.Sin(angle),-0.0032f*Mathf.Sin(angle)*pitch/35f);
                        baseView.PlasmaProfile[k]=new Vector4(pt.x,pt.y,pt.z,Mathf.Abs(Mathf.Cos(angle)));
                    }
                    Render("entry-incidence-"+pitch,cam,baseView);
                }
                Color32[] bare=null;
                baseView.Entry.Enabled=false;
                Render("entry-control",cam,baseView,capture:px=>bare=px);
                Action<string,EntryLook> compare=(label,look)=>
                {
                    baseView.Entry=look;
                    Render("entry-"+label,cam,baseView,capture:px=>
                    {
                        int changed=0;
                        for(int k=0;k<px.Length;k++)
                            if(px[k].r-bare[k].r>2 || px[k].b-bare[k].b>2) changed++;
                        Debug.Log("[ReAtmoTest] entry "+label+" lit pixels="+changed);
                        if(changed<12 || changed>px.Length*0.75f) throw new Exception("Invalid entry layer "+label);
                    });
                };
                // Hold speed, brightness and geometry constant. Even a bright
                // gas envelope cannot shed sparks from cold or missing skins.
                var particles=new EntryLook{ Glow=false,Plasma=false,Bow=false,Quality=2,SparkRate=2 };
                baseView.Entry=particles;
                if (PlanetPasses.SparkFraction(float.NaN,1250)!=0 ||
                    PlanetPasses.SparkFraction(float.PositiveInfinity,1250)!=0 ||
                    PlanetPasses.SparkFraction(1249,1250)!=0 ||
                    PlanetPasses.SparkFraction(1500,1600)!=0 ||
                    PlanetPasses.SparkFraction(1525,1250)!=0.5f ||
                    PlanetPasses.SparkFraction(1800,1250)!=1)
                    throw new Exception("Invalid entry spark temperature response");
                baseView.PlasmaSkinK=particles.SparkThresholdK;
                Render("entry-cold",cam,baseView,capture:px=>
                {
                    for (int k=0;k<px.Length;k++)
                        if (px[k].r!=bare[k].r || px[k].g!=bare[k].g || px[k].b!=bare[k].b)
                            throw new Exception("Cold entry emitted sparks");
                });
                int cold=baseView.PlasmaSparkCount;
                baseView.PlasmaSkinK=1400;
                compare("warming",particles);
                int warming=baseView.PlasmaSparkCount;
                baseView.PlasmaSkinK=2000;
                compare("sparks",particles);
                int hot=baseView.PlasmaSparkCount;
                Debug.Log("[ReAtmoTest] spark counts 1250/1400/2000 K = "+cold+"/"+warming+"/"+hot);
                if (cold!=0 || warming<=0 || hot<=warming || hot>384)
                    throw new Exception("Entry spark budget did not follow surface temperature");
                // At a saturated count every fragment keeps its seed, time
                // and path. Only its incandescence should change.
                long lastFlux=0;
                double lastBlue=-1;
                foreach (int skin in new[]{1850,2400,3000})
                {
                    baseView.PlasmaSkinK=skin;
                    Render("entry-tint-"+skin,cam,baseView,capture:px=>
                    {
                        long red=0,green=0,blue=0;
                        for (int k=0;k<px.Length;k++)
                        {
                            red+=Math.Max(0,px[k].r-bare[k].r);
                            green+=Math.Max(0,px[k].g-bare[k].g);
                            blue+=Math.Max(0,px[k].b-bare[k].b);
                        }
                        long flux=red+green+blue;
                        double ratio=(double)blue/Math.Max(1L,red);
                        Debug.Log("[ReAtmoTest] spark tint K="+skin+" count="+baseView.PlasmaSparkCount+
                            " RGB sum="+flux+" blue/red="+ratio);
                        if (baseView.PlasmaSparkCount!=hot || flux<=lastFlux || !(ratio>lastBlue))
                            throw new Exception("Fixed-count spark colour or energy did not follow heat");
                        lastFlux=flux;
                        lastBlue=ratio;
                    });
                }
                baseView.PlasmaSkinK=2000;
                compare("rim",new EntryLook{ Glow=false,Plasma=false,Sparks=false });
                compare("skirt",new EntryLook{ Glow=false,Bow=false,Sparks=false,Bulb=4 });
                compare("warm",new EntryLook{ Palette=0,Intensity=1.2f,Trail=180,Gap=1.5f });
                compare("blue",new EntryLook{ Palette=2,Trail=36,Bulb=4,Width=1.3f });
                // Include the shoulder, diffusing wake and cooling end
                // in one shot, with no colour or exposure change in post.
                cam.transform.position=new Vector3(48,46,-224);
                cam.transform.LookAt(new Vector3(-37,-70,-10));
                cam.fieldOfView=53;
                baseView.CameraPosKm=Vector3.up*(medium.GroundRadius+82.8f)+cam.transform.position*0.001f;
                fromCamera=-cam.transform.position*0.001f;
                baseView.PlasmaCenter=new Vector4(fromCamera.x,fromCamera.y,fromCamera.z,0.84f);
                baseView.Entry=new EntryLook { Trail=32, Palette=0, Quality=2 };
                Color32[] noCore=null;
                baseView.Entry.FarGlow=0;
                Render("entry-core-off",cam,baseView,capture:px=>noCore=px);
                baseView.Entry.FarGlow=1;
                Render("entry-taper",cam,baseView,capture:px=>
                {
                    int extended=0;
                    for(int k=0;k<px.Length;k++)
                        if(px[k].r-noCore[k].r>3) extended++;
                    Debug.Log("[ReAtmoTest] entry distant trail lit pixels="+extended);
                    if (extended<30 || extended>px.Length/4) throw new Exception("Missing or oversized distant plasma");
                });
                // Inspect the same wake across and nearly along the airflow.
                // Keep a fixed pose while the phase advances to catch a
                // detached bright core or a disappearing shoulder in motion.
                Vector3 upwind=((Vector3)baseView.PlasmaWind).normalized;
                Vector3 port=wing.transform.right;
                Vector3 vertical=Vector3.Cross(upwind,port).normalized;
                foreach (bool side in new[] {true,false})
                {
                    cam.transform.position=side ? port*174f-upwind*39f+vertical*37f :
                        port*46f-upwind*172f+vertical*34f;
                    cam.transform.LookAt(-upwind*(side ? 77f : 40f),vertical);
                    baseView.CameraPosKm=Vector3.up*(medium.GroundRadius+82.8f)+cam.transform.position*0.001f;
                    fromCamera=-cam.transform.position*0.001f;
                    baseView.PlasmaCenter=new Vector4(fromCamera.x,fromCamera.y,fromCamera.z,0.84f);
                    if (side)
                    {
                        baseView.Entry.Enabled=false;
                        Render("entry-side-control",cam,baseView);
                        baseView.Entry.Enabled=true;
                    }
                    for(int k=0;k<(side?6:1);k++)
                    {
                        baseView.Time=408.76+k/18.0;
                        Render((side ? "entry-side-" : "entry-aft-")+k,cam,baseView);
                    }
                }
                // A side view perpendicular to the velocity keeps the entire
                // centreline at constant eye depth. Compare exposure and width
                // at the same pose, with fragments isolated from the envelope.
                cam.fieldOfView=22;
                Vector3 middle=-upwind*180f;
                cam.transform.position=middle+port*720f;
                cam.transform.LookAt(middle,vertical);
                baseView.CameraPosKm=Vector3.up*(medium.GroundRadius+82.8f)+cam.transform.position*0.001f;
                fromCamera=-cam.transform.position*0.001f;
                baseView.PlasmaCenter=new Vector4(fromCamera.x,fromCamera.y,fromCamera.z,0.92f);
                baseView.Entry.Enabled=false;
                Render("entry-profile-control",cam,baseView);
                baseView.Entry.Enabled=true;
                foreach (int skin in new[]{950,1400,2000,2800})
                {
                    baseView.PlasmaSkinK=skin;
                    Render("entry-profile-"+skin,cam,baseView);
                }
                // View a long capsule wake from below against the night sky.
                wing.SetActive(false);
                ship.transform.rotation=Quaternion.Euler(0,0,-72);
                ship.transform.localScale=new Vector3(10,24,10);
                baseView.PlasmaProfileCount=0;
                baseView.PlasmaFrame=Matrix4x4.Rotate(Quaternion.Inverse(ship.transform.rotation));
                baseView.PlasmaBounds=new Vector4(0.0052f,0.024f,0.0052f,0);
                Vector3 heading=ship.transform.up;
                baseView.PlasmaWind=new Vector4(heading.x,heading.y,heading.z,23);
                cam.transform.position=new Vector3(-280,-610,-820);
                cam.transform.LookAt(-heading*272f,Vector3.up);
                cam.fieldOfView=22;
                baseView.CameraPosKm=Vector3.up*(medium.GroundRadius+82.8f)+cam.transform.position*0.001f;
                fromCamera=-cam.transform.position*0.001f;
                baseView.PlasmaCenter=new Vector4(fromCamera.x,fromCamera.y,fromCamera.z,0.98f);
                baseView.Entry=new EntryLook {Quality=2};
                Render("entry-below",cam,baseView);
                // Hold the hull, flow and time fixed and isolate the gas.
                baseView.Entry.Sparks=false;
                foreach (float excitation in new[]{0.24f,0.55f,0.96f})
                {
                    baseView.PlasmaCenter.w=excitation;
                    Render("entry-gas-"+Mathf.RoundToInt(excitation*100),cam,baseView);
                }
                baseView.Entry=null;
                baseView.PlasmaPreview=false;
                baseView.PlasmaProfileCount=0;
                wing.SetActive(false);
                ship.SetActive(false);
                EntryDeltaViews(hull,baseView.SunDir);
                sun.enabled = false;
                baseView.PlasmaCenter = Vector4.zero;
            }
        }

        // A closed, tapered body and two airfoils with a long, swept leading
        // edge. The empty triangle between nose and wing exposes a false bow
        // even when the overall projected area happens to be correct.
        private static void EntryDeltaViews(Material hull, Vector3 sunlight)
        {
            var root = new GameObject("Delta entry fixture");
            garbage.Add(root);
            var surfaces = new List<EntrySurface>();
            var cam = NewCamera(0.2f,25000000f);
            cam.depthTextureMode = DepthTextureMode.Depth;
            cam.aspect = (float)Width / Height;
            cam.fieldOfView = 43;
            var view = new PlanetView {
                Name="Earth", RadiusKm=medium.GroundRadius, Medium=medium, Luts=luts,
                SunDir=sunlight, UseDepth=true, Time=408.76, PlasmaPreview=true,
                PlasmaFrame=Matrix4x4.identity, PlasmaBounds=new Vector4(0.0086f,0.00145f,0.011f,0),
                PlasmaProfileCount=16, PlasmaArea=11.6f, PlasmaBluntness=0.175f,
                PlasmaWind=new Vector4(0,0,1,21), PlasmaSkinK=2100,
                Entry=new EntryLook { Geometry=true, Wings=true, Quality=2, Sparks=false }
            };

            // Each section is a ring. Increasing station runs aft to nose
            // on the fuselage and from root to tip on each wing.
            void Loft(string name, int rings, Func<int,float,float,Vector3> point, bool wing, Material skin)
            {
                const int sides=32;
                var vertices=new Vector3[sides*rings];
                var triangles=new List<int>();
                for (int i=0;i<rings;i++)
                for (int k=0;k<sides;k++)
                {
                    float a=2*Mathf.PI*k/sides;
                    int j=i*sides+k, next=i*sides+(k+1)%sides;
                    vertices[j]=point(i,Mathf.Cos(a),Mathf.Sin(a));
                    if (i>0) triangles.AddRange(new[]{j-sides,next-sides,j, j,next-sides,next});
                }
                int last=vertices.Length-sides;
                for (int k=1;k<sides-1;k++)
                    triangles.AddRange(new[]{0,k+1,k, last,last+k,last+k+1});
                var mesh=new Mesh { name=name, vertices=vertices, triangles=triangles.ToArray() };
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                garbage.Add(mesh);
                var part=new GameObject(name);
                part.transform.SetParent(root.transform,false);
                var filter=part.AddComponent<MeshFilter>();
                filter.sharedMesh=mesh;
                part.AddComponent<MeshRenderer>().sharedMaterial=skin;
                surfaces.Add(new EntrySurface(filter,0,wing));
            }

            float Leading(float x) => 6.1f-1.4f*x;
            try
            {
                float[] station={-11,-9,-4,1,4,7,9,10.4f,10.9f,11};
                float[] radius={0.84f,1.05f,1.32f,1.38f,1.16f,0.82f,0.54f,0.27f,0.12f,0.045f};
                Loft("Fuselage",station.Length,(i,c,s)=>
                    new Vector3(radius[i]*c,0.77f*radius[i]*s,station[i]),false,hull);
                var glass=new Material(hull) { color=new Color(0.04f,0.11f,0.19f) };
                garbage.Add(glass);
                Loft("Canopy",13,(i,c,s)=>{
                    float r=Mathf.Sin(Mathf.PI*(i+0.1f)/12.2f);
                    return new Vector3(0.70f*c*r,0.86f+0.59f*s*r,1.8f+i*0.41f);
                },false,glass);
                foreach (int side in new[]{-1,1})
                    Loft("Swept wing "+side,17,(i,c,s)=>{
                        float x=0.6f+i*0.5f;
                        float z=Mathf.Lerp(-8.9f+0.25f*x,Leading(x),0.5f+0.5f*c);
                        return new Vector3(side*x,-side*s*(0.43f-0.04f*x)*(1+0.42f*c),z);
                    },true,hull);
                for (int i=0;i<16;i++)
                {
                    float a=i*Mathf.PI/8;
                    float x=8.6f*Mathf.Cos(a);
                    view.PlasmaProfile[i]=new Vector4(x*0.001f,0.00115f*Mathf.Sin(a),
                        Mathf.Lerp(1,Leading(8.6f),Mathf.Abs(x)/8.6f)*0.001f,Mathf.Abs(x)>2 ? 1 : 0);
                }

                bool failed=false;
                foreach (bool top in new[]{true,false})
                {
                    string key="entry-delta-"+(top ? "top" : "oblique");
                    cam.transform.position=top ? new Vector3(0,36,0) : new Vector3(19,25,19);
                    cam.transform.LookAt(Vector3.zero,top ? Vector3.forward : Vector3.up);
                    Vector3 at=-cam.transform.position*0.001f;
                    view.CameraPosKm=Vector3.up*(medium.GroundRadius+82.8f)-at;
                    view.PlasmaCenter=new Vector4(at.x,at.y,at.z,0.86f);
                    Color32[] control=null, legacy=null, fitted=null;
                    view.PlasmaSurfaces=null;
                    view.Entry.Enabled=false;
                    Render(key+"-control",cam,view,capture:px=>control=px);
                    view.Entry.Enabled=true;
                    Render(key+"-legacy",cam,view,capture:px=>legacy=px);
                    view.PlasmaSurfaces=surfaces;
                    Render(key+"-fitted",cam,view,capture:px=>fitted=px);

                    // SaveRT returns bottom-up pixels. Probe at world-space
                    // landmarks so the same checks apply from either camera.
                    int RedGain(Color32[] frame, float x, float z, int reach)
                    {
                        Vector3 screen=cam.WorldToViewportPoint(new Vector3(x,0,z));
                        int u=(int)(screen.x*Width), v=(int)(screen.y*Height);
                        if (screen.z<=0 || u<reach || u>=Width-reach || v<reach || v>=Height-reach)
                            throw new Exception("Entry probe outside "+key);
                        int peak=0;
                        for (int y=v-reach;y<=v+reach;y++)
                        for (int col=u-reach;col<=u+reach;col++)
                        {
                            int p=y*Width+col;
                            peak=Math.Max(peak,frame[p].r-control[p].r);
                        }
                        return peak;
                    }
                    int nose=RedGain(fitted,0,11,12);
                    foreach (int side in new[]{-1,1})
                    {
                        int lit=0, oldGap=0, newGap=0;
                        for (int k=0;k<20;k++)
                        {
                            float x=2.4f+0.26f*k;
                            if (RedGain(fitted,side*x,Leading(x),8)>5) lit++;
                            for (int j=0;j<10;j++)
                            {
                                float gapX=side*(3+0.12f*k), gapZ=6.6f+0.23f*j;
                                oldGap+=RedGain(legacy,gapX,gapZ,0);
                                newGap+=RedGain(fitted,gapX,gapZ,0);
                            }
                        }
                        Debug.Log($"[ReAtmoTest] {key} side={side} nose={nose} lit={lit}/20 gap={oldGap/200f:F2} -> {newGap/200f:F2}");
                        if (nose<=5 || lit<10 || newGap>4*200 || (oldGap>4*200 && newGap>oldGap/3))
                            failed=true;
                    }
                }
                if (failed) throw new Exception("Delta plasma missed a leading edge or filled open air");
            }
            finally
            {
                view.PlasmaSurfaces=null;
                root.SetActive(false);
            }
        }

        // ------------------------------------------------------------------ helpers

        private static void Render(string name, Camera cam, PlanetView pv, bool warmup=false, Action<Color32[]> capture=null)
        {
            bool oceanFlight = name.StartsWith("sol-scatter-final-");
            bool runtimeCloud = name.StartsWith("runtime-cloud-") || oceanFlight;
            bool adaptivePreview = name == "runtime-cloud-pressure-preview";
            bool stillPhoto=name.StartsWith("capture-");
            bool bankPhoto=name.StartsWith("low-puff-") && name.EndsWith("-capture-hdr");
            bool native=name.StartsWith("native-") || stillPhoto;
            bool cost=name.StartsWith("cost-");
            bool edge=name.StartsWith("edge-");
            bool perf=(runtimeCloud && !oceanFlight) || name.StartsWith("perf-") || cost;
            bool bench=perf || native || name=="fix-water-clear" || name=="fix-water-below" || name=="zoom-move6" ||
                name=="zoom-base-raw" || name=="local-blue" || name=="local-rain" || name=="local-jetty" ||
                name=="local-pools" || name=="aurora-Kerbin" || name=="aurora-control" || name=="orbit-shadow-volume" ||
                name=="climate-kerbin";
            // Record again after the first submission: it can contain a one-time
            // tile bake which should not be repeated for every measured frame.
            if((bench || oceanFlight) && !warmup && pv.Volumes.Count>0) Render(name,cam,pv,true);
            bool hdrCapture = name.EndsWith("-hdr",StringComparison.Ordinal);
            RenderingPath hdrPath = name.StartsWith("sol-scatter-menu-", StringComparison.Ordinal)
                ? RenderingPath.Forward : RenderingPath.DeferredShading;
            bool savedHdr = cam.allowHDR;
            RenderingPath savedPath = cam.renderingPath;
            bool waterProbe = name.StartsWith("water-probe-", StringComparison.Ordinal);
            bool icePillar = name.StartsWith("ice-pillars-", StringComparison.Ordinal);
            bool sequence = name.StartsWith("dynamic-",StringComparison.Ordinal) ||
                name.StartsWith("profile-",StringComparison.Ordinal) || waterProbe || icePillar ||
                name.StartsWith("moonbow-", StringComparison.Ordinal) ||
                name.StartsWith("cloud-decks-", StringComparison.Ordinal) ||
                name.StartsWith("cloud-density-", StringComparison.Ordinal);
            var rt = new RenderTexture(native ? 2560 : adaptivePreview ? 480 : sequence ? SequenceWidth : perf ? 1920 : Width,
                native ? 1440 : adaptivePreview ? 300 : sequence ? SequenceHeight : runtimeCloud && !oceanFlight ? 1200 : perf ? 1080 : Height, 24,
                hdrCapture ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32);
            var cb = new CommandBuffer { name = "ReAtmo test" };
            var flareCb = new CommandBuffer { name = "ReAtmo test flare" };
            try
            {
                // The target decides the camera's aspect ratio, so it has to be in place before the matrices are read.
                cam.targetTexture = rt;
                cam.allowHDR = hdrCapture;
                if (hdrCapture) cam.renderingPath = hdrPath;
                PassSettings s = Settings();
                // Stress only the comparison shots. Normal HDR clouds can sit below the shoulder.
                if (name.StartsWith("highlights-boosted-")) s.Exposure*=4f;
                VolumeSettings nativeSettings=default(VolumeSettings);
                if(native) s.Steps=40;
                if(stillPhoto || bankPhoto) CloudStepPlan.CaptureAtmosphere(ref s);
                bool workProbe = name.StartsWith("dynamic-work-",StringComparison.Ordinal);
                if (workProbe) s.WorkFraction = int.Parse(name.Substring(name.LastIndexOf('-')+1)) * 0.01f;
                if (icePillar)
                    s.DisableIcePillars = name.EndsWith("-disabled", StringComparison.Ordinal);
                if (waterProbe)
                {
                    int variant = name[name.Length - 1] - '0';
                    s.DisableOceanSpectrum = (variant & 1) != 0;
                    s.DisableSeaReflections = (variant & 2) != 0;
                }
                if (hdrCapture)
                {
                    s.HdrTarget = true;
                    if (name == "sol-scatter-flight-cloud-legacy-hdr") s.GammaTarget = false;
                }
                if (name.StartsWith("sol-scatter-water-"))
                {
                    s.DisableSeaReflections = name.EndsWith("-nomirror-hdr");
                    s.CloudShadows = !name.EndsWith("-unshaded-hdr");
                }
                if (runtimeCloud) s.Steps = 40;
                s.AuroraGain=name=="aurora-control" ? 0 : 1;
                if (PlanetPasses.IsVisible(pv, cam))
                {
                    PlanetPasses.SetCamera(cb, cam, s);
                    PlanetPasses.DrawClouds(cb, cloudMaterial, pv, cam, s);
                    if (pv.Volumes.Count > 0)
                    {
                        var vs = new VolumeSettings { Downscale = 2, Steps = 64, LightSteps = 6, Detail = true, NearDetail = true, GroundShadow = true, CoverageSize = 2048 };
                        vs.WeatherSize = name.EndsWith("-16k") ? 16384 : name.EndsWith("-32k") ? 32768 : 65536;
                        if (sequence)
                        {
                            vs.CoverageSize = 512;
                            vs.WeatherSize = 0;
                            vs.Steps = 48;
                            vs.LightSteps = 3;
                        }
                        if (workProbe)
                        {
                            vs.Steps = 52;
                            vs.StepLength = 12;
                            vs.LightSteps = 6;
                            CloudStepPlan.ApplyWork(ref vs, s);
                        }
                        if (icePillar) vs.Downscale = 1;
                        if (name.StartsWith("cloud-top-",StringComparison.Ordinal) || name.StartsWith("low-puff-"))
                        {
                            vs.Downscale=1;
                            vs.Steps=112;
                            vs.LightSteps=8;
                            if(bankPhoto) CloudStepPlan.CaptureClouds(ref vs);
                        }
                        if (name.EndsWith("-tiled", StringComparison.Ordinal) &&
                            (name.StartsWith("cloud-decks-", StringComparison.Ordinal) || name == "cloud-density-typed-tiled"))
                            vs.WeatherSize = 16384;
                        if (runtimeCloud)
                        {
                            vs.Downscale = 1;
                            vs.Steps = 128;
                            vs.LightSteps = 8;
                            vs.StepLength = 12f;
                            vs.CoverageSize = adaptivePreview ? 512 : 4096;
                            if (oceanFlight) vs.WeatherSize = 16384;
                            if (adaptivePreview) vs.WeatherSize = 0;
                            var budget = new CloudFrameBudget();
                            bool underPressure = adaptivePreview || name == "runtime-cloud-pressure";
                            if (underPressure)
                            {
                                float elapsed = adaptivePreview ? 0.36f : 1f / 30f;
                                int samples = adaptivePreview ? 25 : 160;
                                for (int i = 0; i < samples; i++) budget.Observe(elapsed, 60);
                            }
                            CloudStepPlan.Configure(ref vs, pv, cam, false, true, true, budget);
                            int expectedDivisor = underPressure ? 3 : 2;
                            int maxSteps = underPressure ? 80 : 104;
                            int expectedLight = underPressure ? 2 : 4;
                            if (vs.Downscale != expectedDivisor || vs.Steps > maxSteps ||
                                vs.LightSteps != expectedLight || !vs.GroundShadow)
                                throw new Exception("Unexpected automatic flight cloud settings");
                            if (!warmup)
                                Debug.Log($"[ReAtmoTest] {name} divisor={vs.Downscale} steps={vs.Steps} light={vs.LightSteps}");
                            vs.History = history;
                        }
                        if (name=="orbit-shadow-control" || name.EndsWith("-unshaded-hdr")) vs.GroundShadow=false;
                        if (native)
                        {
                            vs.CoverageSize=16384;
                            vs.StepLength=8;
                            vs.Downscale=1;
                            vs.Steps=name.EndsWith("-full-hdr") ? 96 : 160;
                            vs.LightSteps=8;
                            vs.History=history;
                            vs.NativeCycle = name.EndsWith("-16-hdr") ? 16 : name.EndsWith("-32-hdr") ? 32 :
                                name.EndsWith("-64-hdr") || name.EndsWith("-moving-hdr") ? 64 : 0;
                            if(stillPhoto) CloudStepPlan.CaptureClouds(ref vs);
                            nativeSettings=vs;
                        }
                        if (cost || edge)
                        {
                            vs.CoverageSize=4096;
                            vs.StepLength=12;
                            var plan=new CloudFrameBudget();
                            int tier=name.EndsWith("-balanced-hdr") ? 1 : name.EndsWith("-fast-hdr") ? 2 :
                                name.EndsWith("-minimum-hdr") ? 3 : 0;
                            CloudStepPlan.Configure(ref vs,pv,cam,tier==0 && !name.EndsWith("-auto-hdr"),true,true,plan);
                            CloudStepPlan.LimitCost(ref vs,tier);
                            if(name.EndsWith("-third-hdr")) vs.Downscale=3;
                            if(name.EndsWith("-quarter-hdr")) vs.Downscale=4;
                            if(name.EndsWith("-light-hdr")) vs.LightSteps=2;
                            if(name.EndsWith("-steps-hdr")) vs.Steps=36;
                            if(name.EndsWith("-shafts-hdr")) vs.DisableShafts=true;
                            if(name.EndsWith("-detail-hdr")) vs.Detail=false;
                            if(name.EndsWith("-near-hdr")) vs.NearDetail=false;
                            if(name.EndsWith("-shadow-hdr")) vs.GroundShadow=false;
                            if(!name.EndsWith("-taa-hdr")) vs.History=history;
                            if(cost && !warmup)
                                Debug.Log($"[ReAtmoTest] {name} divisor={vs.Downscale} steps={vs.Steps} light={vs.LightSteps}");
                        }
                        if (name.StartsWith("perf-"))
                        {
                            vs.CoverageSize=16384;
                            vs.Downscale=name=="perf-quality"?1:name=="perf-low"?3:2;
                            vs.Steps=name=="perf-quality"?96:name=="perf-low"?40:52;
                            vs.LightSteps=name=="perf-quality"?8:4;
                            if(name=="perf-taa" || name=="perf-warm") vs.History=history;
                            if(name=="perf-low")
                            {
                                var budget=new CloudFrameBudget();
                                for(int f=0;f<160;f++) budget.Observe(1f/30,60);
                                budget.Apply(ref vs);
                                if(vs.WeatherSize!=65536 || vs.Steps!=40 || vs.LightSteps!=2) throw new Exception("Adaptive limits");
                            }
                        }
                        if (name.StartsWith("vol-temporal-")) { vs.History=history; vs.Steps=52; vs.LightSteps=4; vs.CoverageSize=16384; }
                        if (name.StartsWith("horizon-") || name.StartsWith("rimcheck-") || name.StartsWith("fix-") || name.StartsWith("flight-"))
                        {
                            vs.Steps=1280; vs.LightSteps=4; vs.CoverageSize=16384; vs.StepLength=12f;
                        }
                        if (name.StartsWith("zoom-"))
                        {
                            vs.Steps=52; vs.LightSteps=4; vs.CoverageSize=16384;
                            if (!name.EndsWith("-raw")) vs.History=history;
                        }
                        if (name == "vol-map-side" || name == "vol-map-wisps" || name.StartsWith("vol-map-fringe"))
                        {
                            vs.Downscale = 1;
                            vs.Steps = 96;
                            vs.LightSteps = 8;
                            vs.CoverageSize = name.StartsWith("vol-map-fringe") ? 8192 : 4096;
                        }
                        if (name.StartsWith("climate-"))
                        {
                            float altitude = pv.CameraPosKm.magnitude - pv.RadiusKm;
                            float bottom, thickness;
                            CloudStepPlan.NearestLiquid(pv.Volumes, altitude, out bottom, out thickness);
                            float look = Vector3.Dot(cam.transform.forward, pv.CameraPosKm.normalized);
                            vs.Steps = CloudStepPlan.Choose(vs.Steps, altitude, bottom, thickness, look);
                            vs.LightSteps = 4;
                            vs.StepLength = 12f;
                        }
                        foreach (VolumeCloudLayer layer in pv.Volumes) VolumeCloudPass.EnsureCoverage(volumeMaterial, layer, pv.Time, Mathf.Min(vs.CoverageSize,4096));
                        bool cloudsDrawn = VolumeCloudPass.Draw(cb, volumeMaterial, pv, cam, s, vs);
                        if (name.StartsWith("cloud-decks-", StringComparison.Ordinal))
                        {
                            if (!cloudsDrawn || pv.ShadowLayer == null || pv.ShaftStrength <= 0f)
                                throw new Exception("Cloud decks did not record clouds, shadows and shafts");
                            if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8) &&
                                ((pv.Volumes[0].LocalTile != null) != (vs.WeatherSize == 16384) ||
                                 pv.Volumes[1].LocalTile != null))
                                throw new Exception("Cloud decks did not exercise the expected coverage pages");
                        }
                        if ((edge || cost) && (!cloudsDrawn || (vs.History!=null &&
                            !name.EndsWith("-00-hdr") && !warmup && !history.Reused)))
                            throw new Exception("Cloud benchmark missing volume or history for "+name);
                        if (runtimeCloud && (!cloudsDrawn || !pv.PersistentCloudBuffer || (!warmup && !history.Reused)))
                            throw new Exception("Expected flight cloud history for " + name);
                        if (workProbe && (!cloudsDrawn || pv.ShaftStrength <= 0f || pv.ShadowLayer == null ||
                            pv.ShadowSettings.ShaftResolution != vs.ShaftResolution ||
                            pv.ShadowSettings.GroundTaps != Mathf.RoundToInt(8 * s.WorkScale)))
                            throw new Exception("Manual workload did not reach the cloud shadow pass");
                        if (cloudsDrawn && !pv.HasAtmosphere)
                            VolumeCloudPass.Composite(cb, volumeMaterial, pv, cam, s);
                        if (name.StartsWith("climate-"))
                            foreach (VolumeCloudLayer layer in pv.Volumes)
                                if (layer.LocalTile == null || layer.WeatherPage.z * layer.LocalTile.width != vs.WeatherSize)
                                    throw new Exception("Incorrect local weather page for " + name);
                    }
                    testBeforeAir?.Invoke(cb);
                    PlanetPasses.DrawAtmosphere(cb, atmoMaterial, pv, cam, s, trailMaterial);
                    PlanetPasses.DrawTornado(cb, tornadoMaterial, pv, cam, s);
                    PlanetPasses.DrawPlasma(cb, plasmaMaterial, pv, cam, s);
                }
                else Debug.LogWarning("[ReAtmoTest] " + name + ": planet reported as not visible");

                var view = new SunFlareView
                {
                    Style = new SunFlareStyle(),
                    Direction = pv.SunDir.normalized,
                    AngularRadius = 0.0192f,
                    UseDepth = pv.UseDepth,
                    Air = pv.HasAtmosphere ? pv : null
                };
                if (pv.SunOccluders.Count > 0 || pv.Volumes.Count > 0) view.Clouds.Add(pv);
                float dist = pv.CameraPosKm.magnitude;
                double bodyAngle = dist > pv.RadiusKm ? Math.Asin(pv.RadiusKm / dist) : Math.PI * 0.5;
                double separation = Math.Acos(Mathf.Clamp(Vector3.Dot(-pv.CameraPosKm / dist, view.Direction), -1f, 1f));
                view.Visibility = SunFlarePass.DiscVisibility(separation, view.AngularRadius, bodyAngle);
                var fs = new FlareSettings { Intensity = 1f, GhostCount = 8, Spikes = true, Rays = true, Halo = true, Streak = true, DepthTaps = 12, HdrGain = 1f };
                if (testLens != null || drawFlare && pv.Weather.x<0.1f)
                {
                    PlanetPasses.SetCamera(flareCb, cam, s);
                    SunFlarePass.Draw(flareCb, flareMaterial, cloudMaterial, volumeMaterial, testLens ?? view, cam, s, fs);
                }

                cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                cam.AddCommandBuffer(CameraEvent.AfterForwardAlpha, flareCb);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                cam.Render();
                if (hdrCapture)
                {
                    if (cam.actualRenderingPath != hdrPath)
                        throw new Exception("Expected " + hdrPath + " for " + name);
                    Debug.Log("[ReAtmoTest] " + name + " exercised " + hdrPath + " with an HDR target");
                }
                if(name=="plan-storm-bake" || name.StartsWith("snow-bake-"))
                {
                    if(pv.RainMap==null || pv.RainMap.width!=StormField.Side) throw new Exception("Storm chart not baked");
                    if(SystemInfo.supportsAsyncGPUReadback)
                    {
                        AsyncGPUReadback.WaitAllRequests();
                        Vector3 eye=pv.WorldToBody.MultiplyVector(pv.CameraPosKm);
                        Vector4 peak=Vector4.zero;
                        for(int x=-4;x<=4;x++)
                        for(int y=-4;y<=4;y++)
                            peak=Vector4.Max(peak,pv.Storm.Sample(eye+new Vector3(x*6,0,y*6)));
                        if(peak.w<0.05f) throw new Exception("Storm chart did not sample cloud density");
                        if(name.StartsWith("snow-bake-"))
                        {
                            if(name.EndsWith("cold"))
                            {
                                coldPeak=peak.z;
                                coldWet=peak.y;
                                if(coldPeak<0.05f) throw new Exception("No accumulation in freezing precipitation");
                            }
                            if(name.EndsWith("melt"))
                            {
                                if(peak.z>=coldPeak) throw new Exception("No snowmelt");
                                if(peak.y<0.05f || peak.y<=coldWet) throw new Exception("Melt did not become surface water");
                            }
                            Debug.Log("[ReAtmoTest] "+name+" peak cover="+peak.z+" wetness="+peak.y);
                        }
                        Debug.Log("[ReAtmoTest] storm chart readback OK max precipitation="+peak.x.ToString("F3"));
                    }
                }
                if(bench && !warmup && !adaptivePreview && name!="perf-warm")
                {
                    // Re-submit a fixed draw list. Exclude baking, encoding, disk and KSP.
                    var probe=new Texture2D(1,1,TextureFormat.RGBA32,false);
                    var old=RenderTexture.active;
                    try
                    {
                        var rect=new Rect(0,0,1,1);
                        var samples=new double[5];
                        Quaternion startRotation=cam.transform.rotation;
                        bool moving=name.EndsWith("-moving-hdr");
                        int frames=stillPhoto ? 1 : nativeSettings.NativeCycle>0 ? 16 : 8;
                        for(int j=-1;j<5;++j)
                        {
                            var batch=System.Diagnostics.Stopwatch.StartNew();
                            for(int k=0;k<frames;k++)
                            {
                                if (nativeSettings.NativeCycle>0)
                                {
                                    // Record each phase, including the history ping-pong.
                                    // A repeated command buffer would time a single stale tile.
                                    int sample=(j+1)*frames+k;
                                    if (moving) pv.Time=1000.0+(sample-95)/60.0;
                                    if (moving) cam.transform.rotation=startRotation*Quaternion.Euler(0.09f*(sample-95),0,0);
                                    cb.Clear();
                                    PlanetPasses.SetCamera(cb,cam,s);
                                    PlanetPasses.DrawClouds(cb,cloudMaterial,pv,cam,s);
                                    if (!VolumeCloudPass.Draw(cb,volumeMaterial,pv,cam,s,nativeSettings) ||
                                        !pv.PersistentCloudBuffer || (sample>0 && !history.Reused))
                                        throw new Exception("No native history in "+name);
                                    PlanetPasses.DrawAtmosphere(cb,atmoMaterial,pv,cam,s,trailMaterial);
                                    if (moving)
                                    {
                                        flareCb.Clear();
                                        PlanetPasses.SetCamera(flareCb,cam,s);
                                        SunFlarePass.Draw(flareCb,flareMaterial,cloudMaterial,volumeMaterial,view,cam,s,fs);
                                    }
                                }
                                cam.Render();
                            }
                            RenderTexture.active=rt;
                            probe.ReadPixels(rect,0,0,false);
                            RenderTexture.active=old;
                            if(j>=0) samples[j]=batch.Elapsed.TotalMilliseconds/frames;
                        }
                        Array.Sort(samples);
                        Debug.Log("[ReAtmoTest] bench "+name+" median ms="+samples[2].ToString("F3")+" max batch ms="+samples[4].ToString("F3")+" "+rt.width+"x"+rt.height);
                    }
                    finally { RenderTexture.active=old; UnityEngine.Object.DestroyImmediate(probe); }
                }
                cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                cam.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, flareCb);
                cam.targetTexture = null;

                if(warmup) return;
                SaveRT(rt, name + ".png", 1f,cam.fieldOfView,capture);
                if (stillPhoto)
                {
                    // Exercise a real history pair on both sides of the capture.
                    // An old tile must never enter the still, and the next ordinary
                    // frame should be able to use the new full-resolution result.
                    history.Release();
                    cam.targetTexture=rt;
                    cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha,cb);
                    try
                    {
                        for(int frame=0;frame<4;frame++)
                        {
                            bool shutter=frame==2;
                            var live=new VolumeSettings { Downscale=1, NativeCycle=64, History=history,
                                Steps=160, LightSteps=8, StepLength=8, Detail=true, NearDetail=true,
                                GroundShadow=true, CoverageSize=16384, WeatherSize=65536 };
                            var pass=s;
                            pass.Steps=40;
                            if(shutter)
                            {
                                CloudStepPlan.CaptureAtmosphere(ref pass);
                                CloudStepPlan.CaptureClouds(ref live);
                            }
                            cb.Clear();
                            PlanetPasses.SetCamera(cb,cam,pass);
                            PlanetPasses.DrawClouds(cb,cloudMaterial,pv,cam,pass);
                            if(!VolumeCloudPass.Draw(cb,volumeMaterial,pv,cam,pass,live) ||
                                !pv.PersistentCloudBuffer || history.Reused!=(frame==1 || frame==3))
                                throw new Exception("Bad screenshot history at frame "+frame);
                            PlanetPasses.DrawAtmosphere(cb,atmoMaterial,pv,cam,pass,trailMaterial);
                            cam.Render();
                        }
                        Debug.Log("[ReAtmoTest] native capture and resume passed "+name);
                    }
                    finally
                    {
                        cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha,cb);
                        cam.targetTexture=null;
                        history.Release();
                    }
                }
                Debug.Log("[ReAtmoTest] rendered " + name + " (" + watch.ElapsedMilliseconds + " ms incl. readback)");
            }
            finally
            {
                cam.allowHDR = savedHdr;
                cam.renderingPath = savedPath;
                cb.Release();
                flareCb.Release();
                rt.Release();
                UnityEngine.Object.DestroyImmediate(rt);
            }
        }

        private static Camera NewCamera(float near, float far)
        {
            var go = new GameObject("ReAtmo test camera");
            garbage.Add(go);
            Camera cam = go.AddComponent<Camera>();
            cam.enabled = false;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.nearClipPlane = near;
            cam.farClipPlane = far;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            cam.renderingPath = RenderingPath.Forward;
            return cam;
        }

        private static Light NewLight()
        {
            foreach (Light old in UnityEngine.Object.FindObjectsOfType<Light>()) old.enabled = false;
            var go = new GameObject("ReAtmo test sun");
            garbage.Add(go);
            Light l = go.AddComponent<Light>();
            l.type = LightType.Directional;
            l.intensity = 1f;
            l.shadows = LightShadows.None;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.02f, 0.02f, 0.02f);
            return l;
        }

        /// <summary>Blue oceans and green-brown land from layered value noise; just something to look at through the air.</summary>
        private static Texture2D PlanetTexture()
        {
            const int w = 1024, h = 512;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, true);
            garbage.Add(tex);
            var px = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float u = (float)x / w, v = (float)y / h;
                    // Sample noise on a circle in u so the texture wraps without a seam.
                    float a = u * Mathf.PI * 2f;
                    float nx = Mathf.Cos(a) * 1.6f + 5f, nz = Mathf.Sin(a) * 1.6f + 5f, ny = v * 3.2f;
                    float n = 0f, amp = 0.5f, f = 1f;
                    for (int o = 0; o < 5; o++)
                    {
                        n += amp * (Mathf.PerlinNoise(nx * f + ny * f * 0.37f, nz * f + ny * f) - 0.5f);
                        amp *= 0.5f;
                        f *= 2f;
                    }
                    Color c;
                    if (n < 0.02f) c = Color.Lerp(new Color(0.02f, 0.07f, 0.22f), new Color(0.05f, 0.20f, 0.40f), Mathf.InverseLerp(-0.3f, 0.02f, n));
                    else c = Color.Lerp(new Color(0.20f, 0.36f, 0.12f), new Color(0.50f, 0.42f, 0.28f), Mathf.InverseLerp(0.02f, 0.3f, n));
                    px[y * w + x] = c;
                }
            }
            tex.SetPixels(px);
            tex.Apply(true);
            return tex;
        }

        private static readonly float[] ascentLuma=new float[120*120];
        private static bool sampledAscent;
        private static float lastWaterline=float.NaN;
        private static float zoomCentre;
        private static void SaveRT(RenderTexture rt, string file, float gain, float fov=0, Action<Color32[]> capture=null)
        {
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBAFloat, false, true);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
            RenderTexture.active = previous;

            Color[] px = tex.GetPixels();
            var px32 = new Color32[px.Length];
            for (int i = 0; i < px.Length; i++)
            {
                Color c = px[i] * gain;
                if (file.EndsWith("-hdr.png",StringComparison.Ordinal))
                    c = new Color(HdrPreview(c.r),HdrPreview(c.g),HdrPreview(c.b),1);
                px32[i] = new Color32(ToByte(c.r), ToByte(c.g), ToByte(c.b), 255);
            }
            if(file.StartsWith("fix-ascent-"))
            {
                int k=0;
                float change=0;
                for(int y=-60;y<60;y++) for(int x=-60;x<60;x++)
                {
                    var c=px32[(rt.height/2+y)*rt.width+rt.width/2+x];
                    float luma=0.299f*c.r+0.587f*c.g+0.114f*c.b;
                    change+=Mathf.Abs(luma-ascentLuma[k]);
                    ascentLuma[k++]=luma;
                }
                if(sampledAscent && !file.EndsWith("-0.png") && change/k>1.25f)
                    throw new Exception("Unstable vertical cloud column "+file+" delta "+change/k);
                sampledAscent=true;
            }
            if(file=="fix-water-clear.png" || file=="fix-water-pitch.png")
            {
                // Back-project the lower edge of the dry red marker onto
                // its front face, 11 metres from the camera.
                int first=-1;
                for(int y=rt.height-1;y>=0;y--)
                {
                    var c=px32[y*rt.width+rt.width/2];
                    // Shadow strength changes the marker's brightness (152
                    // in shade). The submerged reflection is much less red.
                    if(c.r>96 && c.r>8*Math.Max(c.g,c.b)) first=y;
                    else if(first>=0) break;
                }
                if(first<0) throw new Exception("Dry marker missing");
                float pitch=file=="fix-water-clear.png" ? -20 : -6;
                float rayAngle=pitch*Mathf.Deg2Rad+Mathf.Atan((2f*first/rt.height-1)*Mathf.Tan(28.5f*Mathf.Deg2Rad));
                float waterline=4+11*Mathf.Tan(rayAngle);
                if(pitch==-20) lastWaterline=waterline;
                else if(!float.IsNaN(lastWaterline))
                {
                    float error=Mathf.Abs(lastWaterline-waterline);
                    Debug.Log("[ReAtmoTest] pitch waterline difference m="+error);
                    if(error>0.042f) throw new Exception("Pitch changed water line");
                }
            }
            // Centre ray stays on the same world line during the entire sweep.
            // Report luminance drift separately from camera-history reuse.
            if ((file.StartsWith("zoom-lens") || file.StartsWith("zoom-move")) && file.EndsWith("-raw.png"))
            {
                // The same angular patch covers more pixels through a tighter lens.
                float radius = file.StartsWith("zoom-lens") ?
                    3f*Mathf.Tan(25*Mathf.Deg2Rad)/Mathf.Tan(0.5f*fov*Mathf.Deg2Rad) : 3f;
                int n=Mathf.CeilToInt(radius);
                zoomCentre=0;
                for(int y=-n;y<n;y++)
                    for(int x=-n;x<n;x++)
                    {
                        Color32 c=px32[(rt.height/2+y)*rt.width+rt.width/2+x];
                        float weight=Mathf.Clamp01(radius+0.5f-Mathf.Abs(x+0.5f))*
                                     Mathf.Clamp01(radius+0.5f-Mathf.Abs(y+0.5f));
                        zoomCentre+=weight*(0.299f*c.r+0.587f*c.g+0.114f*c.b);
                    }
                zoomCentre/=4*radius*radius;
            }
            var png = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            png.SetPixels32(px32);
            png.Apply(false);
            File.WriteAllBytes(Path.Combine(outDir, file), png.EncodeToPNG());
            capture?.Invoke(px32);
            UnityEngine.Object.DestroyImmediate(tex);
            UnityEngine.Object.DestroyImmediate(png);
        }

        private static float HdrPreview(float c)
        {
            float linear = Mathf.Max(0, c);
            if (QualitySettings.activeColorSpace == ColorSpace.Gamma) linear = Mathf.Pow(linear, 2.2f);
            return Mathf.Pow(1 - Mathf.Exp(-linear), 1f / 2.2f);
        }

        private static byte ToByte(float v) { return (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255); }
    }
}
