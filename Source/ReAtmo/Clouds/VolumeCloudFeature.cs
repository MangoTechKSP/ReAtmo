using System.Collections.Generic;
using ReAtmo.Atmosphere;
using ReAtmo.RenderCore;
using ReAtmo.Rendering;
using ReAtmo.Settings;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Clouds
{
    public sealed class VolumeCloudFeature : RenderFeature
    {
        public override string Id { get { return "clouds.volume"; } }
        public override int Order { get { return 150; } }

        private BoolSetting efficient, temporal, autoSteps;
        private readonly CloudHistory history = new CloudHistory();
        private int historyRevision;
        private int lastLampHistory = -2;
        private readonly CloudFrameBudget budget = new CloudFrameBudget();
        private static readonly int[] targets = { 0, 30, 45, 60, 90, 120 };
        private ChoiceSetting targetFps, costLimit, nativeCycle;
        // In native mode the selected refresh cycle takes the place of the
        // automatic resolution drop. Explicit quality ceilings still win.
        private bool NativeRequested => nativeCycle.Value>0 && downscale.Value==1 &&
            temporal.Value && !efficient.Value && costLimit.Value==0;
        private int lastDrawFrame = -100, lastCaptureFrame = -100;
        private int lastNative;
        internal int NativeStatus => nativeCycle.Value==0 ? 0 : lastNative>0 && NativeRequested ? lastNative : -1;
        private int inactiveSince=-1, lastSteps, lastLight;
        private float lastDivisor;

        internal readonly struct BudgetStatus
        {
            internal readonly int ViewSteps, LightSteps, TargetFps;
            internal readonly float Divisor, FrameMs;

            internal BudgetStatus(float divisor, int viewSteps, int lightSteps, int targetFps, float frameMs)
            {
                Divisor = divisor;
                ViewSteps = viewSteps;
                LightSteps = lightSteps;
                TargetFps = targetFps;
                FrameMs = frameMs;
            }
        }

        internal bool TryGetBudgetStatus(out BudgetStatus status)
        {
            status = default(BudgetStatus);
            if (!IsRunning || !ReAtmoScene.Active ||
                Time.frameCount - lastDrawFrame > 1 || lastDivisor <= 0) return false;
            int fps = NativeStatus>0 ? 0 : targets[targetFps.Value];
            bool feedback = fps > 0 && (efficient.Value || autoSteps.Value) && budget.ObservedFps == fps &&
                Application.isFocused && Time.timeScale > 0;
            status = new BudgetStatus(lastDivisor, lastSteps, lastLight, fps, feedback ? budget.MeanMs : 0);
            return true;
        }

#if DEBUG
        private float averageMs;
        internal void Describe(System.Text.StringBuilder sb)
        {
            long coverageBytes=0;
            foreach (var a in PlanetAssetCache.All)
                foreach (var cloud in a.VolumeLayers)
                    if (cloud.CoverageReady)
                    {
                        var map=cloud.Coverage;
                        int bytes = map.format == RenderTextureFormat.R8 ? 1 : map.format == RenderTextureFormat.RG16 ? 2 : 4;
                        if(cloud.LocalTile!=null) coverageBytes+=2048L*2048*bytes*4/3;
                        coverageBytes+=(long)map.width*map.height*bytes*4/3;
                    }
            sb.AppendLine("localVolume=" + (Time.frameCount-lastDrawFrame<=1) + " economy=" + efficient.Value
                + " lastDivisor=" + lastDivisor + " lastSteps=" + lastSteps + "/" + lastLight
                + " historyBytes=" + history.Bytes + " lastReused=" + history.Reused
                + " requestedMap=" + (512<<coverageSize.Value) + " coverageBytesApprox=" + coverageBytes + " wholeFrameEMAms=" + averageMs.ToString("F2")
                + " targetFps=" + targets[targetFps.Value] + " budgetLevel=" + budget.Level);
        }
#endif

        public void Trim()
        {
#if DEBUG
            float delta=Time.unscaledDeltaTime*1000;
            averageMs=averageMs==0 ? delta : Mathf.Lerp(averageMs,delta,0.035f);
#endif
            bool inactive=ReAtmoScene.MapActive || !IsRunning || !ReAtmoScene.Active ||
                (!ReAtmoScene.LocalPassActive && Time.frameCount - lastDrawFrame > 2);
            bool adapt = (efficient != null && efficient.Value) || (autoSteps != null && autoSteps.Value);
            if (inactive || !adapt || NativeStatus>0 || Time.frameCount - lastDrawFrame > 2) budget.Reset();
            // A deliberately slow still should not lower the normal flying budget.
            else if (Time.frameCount - lastCaptureFrame > 1 && Application.isFocused && Time.timeScale > 0)
                budget.Observe(Time.unscaledDeltaTime, targets[targetFps.Value]);
            if (history.Bytes > 0 && (inactive || !temporal.Value || Time.frameCount - lastDrawFrame > 2)) history.Release();
            // Avoid a new coverage bake on short excursions into map view.
            if (!inactive) inactiveSince=-1;
            else if (inactiveSince<0) inactiveSince=Time.frameCount;
            else if (inactiveSince!=int.MaxValue && (!IsRunning || !ReAtmoScene.Active || Time.frameCount-inactiveSince>=180))
            {
                foreach (var a in PlanetAssetCache.All)
                    foreach (var cloud in a.VolumeLayers) cloud.Release();
                CloudNoise.Release();
                inactiveSince=int.MaxValue;
            }
        }
        private FloatSetting downscale;
        private IntSetting steps;
        private FloatSetting stepLength;
        private IntSetting lightSteps;
        private IntSetting peripheralQuality, focusAngle, obscuredQuality, interiorQuality;
        private BoolSetting detail;
        private BoolSetting nearDetail;
        private BoolSetting groundShadow, shafts;
        private ChoiceSetting coverageSize, weatherResolution;
        private Material volumeMaterial;
        private Material noiseMaterial;

        public bool CanDraw { get { return IsRunning && volumeMaterial != null && CloudNoise.IsValid; } }

        public override void DeclareSettings(SettingsBuilder settings)
        {
            temporal = settings.Bool("temporal", true);
            efficient = settings.Bool("efficient", false);
            costLimit = settings.Choice("costLimit", new[] { "opt_fps_off", "opt_cloud_balanced",
                "opt_cloud_fast", "opt_cloud_minimum" }, 0);
            nativeCycle = settings.Choice("nativeCycle", new[] { "opt_fps_off", "opt_native_16",
                "opt_native_32", "opt_native_64" }, 0);
            autoSteps = settings.Bool("autoSteps", true);
            targetFps = settings.Choice("targetFps", new[] { "opt_fps_off", "opt_fps_30", "opt_fps_45", "opt_fps_60", "opt_fps_90", "opt_fps_120" }, 3);
            downscale = settings.Float("downscale", 2, 1, 4, 4, 3, 2, 1);
            steps = settings.Int("steps", 64, 16, 8192, 32, 48, 64, 96);
            stepLength = settings.Float("stepLength", 12f, 0.5f, 800f, 32f, 20f, 12f, 8f);
            lightSteps = settings.Int("lightSteps", 6, 1, 8, 2, 4, 6, 8);
            peripheralQuality = settings.Int("peripheralQuality", 80, 40, 100, 60, 70, 80, 100);
            focusAngle = settings.Int("focusAngle", 24, 10, 80, 18, 20, 24, 30);
            obscuredQuality = settings.Int("obscuredQuality", 55, 40, 100, 40, 50, 55, 100);
            interiorQuality = settings.Int("interiorQuality", 75, 40, 100, 55, 65, 75, 100);
            // Preserve advanced values in existing saves and direct entry.
            downscale.SliderMax = 4;
            steps.SliderMax = 160;
            stepLength.SliderMax = 64;
            lightSteps.SliderMax = 8;
            detail = settings.Bool("detail", true, false, true, true, true);
            nearDetail = settings.Bool("nearDetail", true, false, true, true, true);
            groundShadow = settings.Bool("groundShadow", true, false, true, true, true);
            shafts = settings.Bool("lightShafts", true, false, true, true, true);
            coverageSize = settings.Choice("coverageSize", new[] { "opt_coverage_512", "opt_coverage_1024", "opt_coverage_2048", "opt_coverage_4096", "opt_coverage_8192", "opt_coverage_16384" }, 5, 0, 1, 3, 5);
            weatherResolution = settings.Choice("weatherResolution", new[] { "opt_weather_16", "opt_weather_32", "opt_weather_64" }, 2, 0, 0, 1, 2);
        }

        public override void Create()
        {
            if (!PlatformCaps.Textures3D || !SystemInfo.supports3DRenderTextures || !PlatformCaps.FloatRenderTargets || SystemInfo.supportedRenderTargetCount < 2)
                return;

            volumeMaterial = ShaderLibrary.CreateMaterial(VolumeCloudPass.ShaderName);
            noiseMaterial = ShaderLibrary.CreateMaterial(CloudNoise.ShaderName);
            if ((volumeMaterial != null && !volumeMaterial.shader.isSupported)
                || (noiseMaterial != null && !noiseMaterial.shader.isSupported))
            {
                Destroy();
            }
        }

        public override void OnShadersReloaded()
        {
            Destroy();
            foreach (PlanetAssets assets in PlanetAssetCache.All)
                foreach (VolumeCloudLayer layer in assets.VolumeLayers)
                    layer.Release();
            Create();
        }

        public override void Destroy()
        {
            inactiveSince=-1; lastDrawFrame=-100;
            CloudLightApi.Reset();
            lastLampHistory = -2;
#if DEBUG
            averageMs=0;
#endif
            budget.Reset();
            history.Release();
            CloudNoise.Release();
            if (volumeMaterial != null) Object.Destroy(volumeMaterial);
            if (noiseMaterial != null) Object.Destroy(noiseMaterial);
            volumeMaterial = null;
            noiseMaterial = null;
        }

        public override void FrameUpdate()
        {
            if (ReAtmoScene.MapActive || volumeMaterial == null || noiseMaterial == null) return;

            double time = Planetarium.fetch != null ? Planetarium.GetUniversalTime() : 0.0;
            int size = Mathf.Min(coverageSize.Value==5 ? 4096 : 512 << coverageSize.Value, PlatformCaps.MaxTextureSize);
            if (efficient.Value) size = Mathf.Min(size, 4096);
            if (efficient.Value && !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8))
                size=Mathf.Min(size,2048);
            foreach (PlanetAssets assets in PlanetAssetCache.All)
            {
                if (assets.VolumeLayers.Count == 0) continue;
                int perLayer=size;
                if (efficient.Value)
                    while (perLayer>512 && (long)perLayer*perLayer*assets.VolumeLayers.Count>4096L*4096)
                        perLayer/=2;
                // Only the main body in a flight view requests volumes.
                if (Time.frameCount - assets.LastVolumeRequest > 180)
                {
                    foreach (var old in assets.VolumeLayers)
                        if (old.CoverageReady) old.Release();
                    continue;
                }
                // Keep a short grace window for orbit or map transitions,
                // without rebaking weather when nothing currently uses it.
                if (Time.frameCount - assets.LastVolumeRequest > 3) continue;
                if (!CloudNoise.IsValid) CloudNoise.Build(noiseMaterial);
                if (!CloudNoise.IsValid) return;

                foreach (VolumeCloudLayer layer in assets.VolumeLayers)
                    VolumeCloudPass.EnsureCoverage(volumeMaterial, layer, time, perLayer);
            }
        }

        public override bool AcceptsCamera(CameraKind kind)
        {
            return kind == CameraKind.Local || kind == CameraKind.LocalFar ||
                (kind == CameraKind.Scaled && !ReAtmoScene.LocalPassActive);
        }

        public override void Render(RenderContext rc)
        {
            if (ReAtmoScene.MapActive || volumeMaterial == null) return;
            // Collect first so even a volume-only setup can request its first bake.
            List<PlanetView> views = PlanetCollector.For(rc);
            if (!CanDraw) return;
            AtmosphereFeature air = FeatureRegistry.Get<AtmosphereFeature>();
            PassSettings settings = air.BuildSettings(rc.Camera);
            bool capture = air.CaptureFrame;
            if (capture) lastCaptureFrame = Time.frameCount;
            var volume = new VolumeSettings
            {
                CoverageSize=512 << coverageSize.Value,
                WeatherSize=16384 << weatherResolution.Value,
                Downscale = downscale.Value,
                Steps = steps.Value,
                StepLength = stepLength.Value,
                LightSteps = lightSteps.Value,
                Adaptive = new Vector4((100-peripheralQuality.Value)*0.01f, (100-obscuredQuality.Value)*0.01f,
                    (100-interiorQuality.Value)*0.01f, Mathf.Cos(focusAngle.Value*Mathf.Deg2Rad)),
                Detail = detail.Value,
                NearDetail = nearDetail.Value,
                GroundShadow = groundShadow.Value,
                DisableShafts = !shafts.Value
            };

            foreach (PlanetView view in views)
            {
                if (view.Volumes.Count == 0) continue;
                var current = volume;
                // On split cameras the far pass owns the sky. The geometry-only
                // camera must not discard its history on the same game frame.
                bool native = NativeRequested && view.ApplyBackground && view.Volumes.Count==1 &&
                    VolumeCloudPass.CanInterleave(rc.Camera,view,volumeMaterial);
                current.NativeCycle = native ? 8 << nativeCycle.Value : 0;
                current.History = temporal.Value && (NativeRequested ? view.ApplyBackground :
                    rc.Kind != CameraKind.LocalFar) ? history : null;
                if (capture)
                    CloudStepPlan.CaptureClouds(ref current);
                else
                {
                    CloudStepPlan.Configure(ref current, view, rc.Camera, efficient.Value, autoSteps.Value,
                        !native && targets[targetFps.Value] > 0, budget);
                    CloudStepPlan.LimitCost(ref current, costLimit.Value);
                    CloudStepPlan.ApplyWork(ref current, settings);
                }
                // Refresh every tile on the first view after a cut. Retain the
                // render targets, weather atlas and normal sampling settings.
                if (current.History != null && historyRevision != ReAtmoScene.View.Revision)
                {
                    current.FullCapture = true;
                    historyRevision = ReAtmoScene.View.Revision;
                }
                if (view.UseDepth || view.UseScaledTerrainDepth) rc.RequireDepth();
                CommandBuffer cb = rc.CameraBuffer(InjectionPoint.AfterOpaque, settings);

                bool lit = rc.Kind != CameraKind.Scaled && CloudLightApi.Bind(cb, rc.Camera, view, air.WorkBudget);
                // The history stores combined RGB. Refresh it on the pulse and
                // once on removal, including native tiles that would otherwise linger.
                if (current.History != null)
                {
                    if (lit || lastLampHistory == Time.frameCount - 1) current.FullCapture = true;
                    if (lit) lastLampHistory = Time.frameCount;
                }
                bool drawn;
                try { drawn = VolumeCloudPass.Draw(cb, volumeMaterial, view, rc.Camera, settings, current); }
                finally { if (lit) CloudLightApi.Unbind(cb); }
                if (!drawn)
                {
                    if (!air.CanDraw(view)) PlanetPasses.DrawForegroundIce(cb, view, rc.Camera, settings);
                    continue;
                }
                if (!capture && (view.ApplyBackground || !NativeRequested))
                {
                    lastNative = view.PersistentCloudBuffer
                        ? (history.InMotion ? Mathf.Min(32, current.NativeCycle) : current.NativeCycle) : 0;
                    lastDivisor = current.Downscale;
                    lastSteps = current.Steps;
                    lastLight = current.LightSteps;
                }
                lastDrawFrame = Time.frameCount;
                if (!air.CanDraw(view))
                    VolumeCloudPass.Composite(cb, volumeMaterial, view, rc.Camera, settings);
            }
        }
    }
}
