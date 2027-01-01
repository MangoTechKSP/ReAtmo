using System.Collections.Generic;
using ReAtmo.RenderCore;
using ReAtmo.Rendering;
using ReAtmo.Settings;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Atmosphere
{
    /// <summary>
    /// Atmospheric scattering: sky, aerial perspective on terrain, and the atmosphere of planets seen from
    /// space, all from one pass that marches each pixel's view ray through the air.
    /// </summary>
    public sealed class AtmosphereFeature : RenderFeature
    {
        public override string Id { get { return "atmosphere"; } }
        public override int Order { get { return 200; } }

        private IntSetting steps, gpuBudget;
        private BoolSetting screenshotQuality, vesselShadows, cabinLight, cabinHaze;
        private readonly CabinSun cabinSun = new CabinSun();
        private readonly CanopyLight canopy = new CanopyLight();
        private BoolSetting canopyLight;
        internal bool CabinLight => cabinLight.Value;
        internal bool CabinHaze => cabinHaze.Value;
        private readonly VesselShadow vesselShadow = new VesselShadow();
        private int checkedFrame = -1, captureFrame = -1;

        // Stock ScreenShot.Update requests a capture on this key-down. Read the
        // same binding once before drawing, without consuming it or saving a file.
        internal bool CaptureFrame
        {
            get
            {
                if (screenshotQuality == null || !screenshotQuality.Value) return false;
                int frame = Time.frameCount;
                if (checkedFrame != frame)
                {
                    checkedFrame = frame;
                    var binding = GameSettings.TAKE_SCREENSHOT;
                    if (binding != null && binding.GetKeyDown(false)) captureFrame = frame;
                }
                return captureFrame == frame;
            }
        }
        private FloatSetting exposure;
        private BoolSetting aurora, auroraArcs, moonlight, moonShadows, eclipseLighting, oceanSpectrum, oceanReflections, dropletOptics, icePillars, iceHalo, cloudCorona, cloudGlory;
        private bool externalAurora;
        private FloatSetting auroraBrightness;
        private readonly AuroraDischarge discharge = new AuroraDischarge();
        private FloatSetting jitter;
        private ChoiceSetting composite;
        private BoolSetting flipRays;
        private BoolSetting flipCopy;

        private Material lutMaterial;
        private Material material, tornadoMaterial, plasmaMaterial, trailMaterial, blastMaterial;
        private PlanetView vacuumBlasts;
        private FloatSetting reflectedLight;
        internal readonly PlanetLighting Lighting = new PlanetLighting();
        internal float ReflectedLightGain => moonlight.Value ? reflectedLight.Value : 0;
        internal bool MoonShadows => moonShadows.Value;
        internal bool EclipseLighting => eclipseLighting.Value;
        internal int WorkBudget => gpuBudget.Value;
        private readonly Compat.StockEntryEffects stockEntry = new Compat.StockEntryEffects();
        private int lastPlasmaFrame = -100;
#if DEBUG
        private readonly HashSet<CameraKind> reportedEarthCameras = new HashSet<CameraKind>();
        private bool reportedMap;
#endif

        public override void DeclareSettings(SettingsBuilder settings)
        {
            steps = settings.Int("steps", 24, 8, 64, 12, 16, 24, 40);
            steps.SliderMax = 64;
            gpuBudget = settings.Int("gpuBudget", 100, 50, 100);
            screenshotQuality = settings.Bool("screenshotQuality", true);
            reflectedLight = settings.Float("reflectedLight", 1f, 0f, 2f);
            moonlight = settings.Bool("moonlight", true);
            moonShadows = settings.Bool("moonShadows", false);
            vesselShadows = settings.Bool("vesselShadows", true);
            cabinLight = settings.Bool("cabinLight", true);
            cabinHaze = settings.Bool("cabinHaze", true);
            canopyLight = settings.Bool("canopyLight", true);
            eclipseLighting = settings.Bool("eclipseLighting", true);
            oceanSpectrum = settings.Bool("oceanSpectrum", true);
            oceanReflections = settings.Bool("oceanReflections", true);
            dropletOptics = settings.Bool("dropletOptics", true);
            const string gloryKey = "atmosphere.cloudGlory";
            if (!SettingsStore.Has(gloryKey)) SettingsStore.SetBool(gloryKey, dropletOptics.Value);
            cloudGlory = settings.Bool("cloudGlory", true);
            icePillars = settings.Bool("icePillars", true);
            iceHalo = settings.Bool("iceHalo", false);
            cloudCorona = settings.Bool("cloudCorona", false);
            exposure = settings.Float("exposure", 10f, 2f, 30f);
            aurora = settings.Bool("aurora",true);
            auroraArcs = settings.Bool("auroraArcs",true);
            auroraBrightness = settings.Float("auroraBrightness",1f,0f,2f);
            jitter = settings.Float("jitter", 0.6f, 0f, 1f);
            composite = settings.Choice("composite", new[] { "opt_composite_exact", "opt_composite_blend" }, 0);
            flipRays = settings.Bool("flipRays", false);
            flipCopy = settings.Bool("flipCopy", false);
        }

        internal bool CanReplaceSky => IsRunning && material != null && lutMaterial != null;
        public bool CanDraw(PlanetView view) { return CanReplaceSky && view.HasAtmosphere; }

        public override void Create()
        {
            externalAurora = Compat.ConflictDetector.Has("RealisticVolumetricAurorae");
            CreateMaterials();
        }

        public override void OnShadersReloaded()
        {
            StockSuppressor.RestoreAtmosphere();
            DestroyMaterials();
            CreateMaterials();
            // Tables were rendered with the old shader.
            foreach (PlanetAssets a in PlanetAssetCache.All) a.Release();
        }

        public override void Destroy()
        {
            stockEntry.Restore();
            Lighting.Release();
            lastPlasmaFrame = -100;
            PlanetPasses.SetOceanSpectrum(null);
            PlanetPasses.ReleaseWater();
            DestroyMaterials();
#if DEBUG
            reportedEarthCameras.Clear();
            reportedMap = false;
#endif
        }

        private void CreateMaterials()
        {
            if (PlatformCaps.FloatRenderTargets)
                lutMaterial = ShaderLibrary.CreateMaterial(AtmosphereLuts.ShaderName);
            material = ShaderLibrary.CreateMaterial(PlanetPasses.AtmosphereShader);
            tornadoMaterial = ShaderLibrary.CreateMaterial(PlanetPasses.TornadoShader);
            plasmaMaterial = ShaderLibrary.CreateMaterial(PlanetPasses.PlasmaShader);
            blastMaterial = ShaderLibrary.CreateMaterial(PlanetPasses.BlastShader);
            trailMaterial = ShaderLibrary.CreateMaterial(FlightTrailPass.ShaderName);
            PlanetPasses.SetOceanSpectrum(ShaderLibrary.FindCompute("OceanSpectrum"));
            vesselShadow.Create();
            cabinSun.Create(this);
            canopy.Create();
        }

        private void DestroyMaterials()
        {
            cabinSun.Release();
            canopy.Release();
            vesselShadow.Release();
            discharge.Clear();
            if (lutMaterial != null) Object.Destroy(lutMaterial);
            if (material != null) Object.Destroy(material);
            if (tornadoMaterial != null) Object.Destroy(tornadoMaterial);
            tornadoMaterial = null;
            if (plasmaMaterial != null) Object.Destroy(plasmaMaterial);
            plasmaMaterial = null;
            if (blastMaterial != null) Object.Destroy(blastMaterial);
            blastMaterial = null;
            if (trailMaterial != null) Object.Destroy(trailMaterial);
            trailMaterial = null;
            lutMaterial = null;
            material = null;
        }

        /// <summary>Options shared by every planet pass on this camera; the cloud passes use them too so both expose alike.</summary>
        public PassSettings BuildSettings(Camera cam)
        {
            bool hdr = cam.allowHDR;
            int budget = WorkBudget;
            var pass = new PassSettings
            {
                Steps = Mathf.Max(8, Mathf.RoundToInt(steps.Value * budget * 0.01f)),
                WorkFraction = budget * 0.01f,
                Jitter = jitter.Value,
                Exposure = exposure.Value,
                AuroraGain = aurora.Value && !externalAurora ? auroraBrightness.Value : 0,
                DisableOceanSpectrum = !oceanSpectrum.Value,
                DisableSeaReflections = !oceanReflections.Value,
                DisableDropletOptics = !dropletOptics.Value,
                DisableIcePillars = !icePillars.Value,
                IceHalo = iceHalo.Value,
                CloudCorona = cloudCorona.Value,
                CloudGlory = cloudGlory.Value,
                GammaTarget = QualitySettings.activeColorSpace == ColorSpace.Gamma,
                HdrTarget = hdr,
                ExactComposite = composite.Value == 0,
                FlipRays = flipRays.Value,
                FlipCopy = flipCopy.Value,
                CloudShadows = true,
                CloudDetail = true
            };
            if (CaptureFrame) CloudStepPlan.CaptureAtmosphere(ref pass);
            return pass;
        }

        internal void SyncEntry(bool active)
        {
            if (!active || !IsRunning || !ReAtmoScene.LocalPassActive || externalAurora || !aurora.Value ||
                !auroraArcs.Value || auroraBrightness.Value<=0) discharge.Clear();
            if (!active || !IsRunning || !ReAtmoScene.LocalPassActive || Time.frameCount - lastPlasmaFrame > 1)
                stockEntry.Restore();
        }

        public override void FrameUpdate()
        {
            // Tables are built here, outside camera rendering, the frame after a body is first needed.
            cabinSun.Prune();
            canopy.Prune();
            if (!vesselShadows.Value || !HighLogic.LoadedSceneIsFlight || ReAtmoScene.MapActive ||
                ReAtmoScene.View.InCabin) vesselShadow.Clear();
            if (!CanReplaceSky) return;
            foreach (PlanetAssets a in PlanetAssetCache.All)
            {
                if (a.Medium == null || a.LutsReady) continue;
                if (a.Luts != null) StockSuppressor.RestoreAtmosphere();
                a.EnsureLuts(lutMaterial);
                if (a.LutsReady) StockSuppressor.RefreshAtmospheres();
            }
        }

        public override bool AcceptsCamera(CameraKind kind)
        {
            return kind == CameraKind.Menu || kind == CameraKind.Scaled || kind == CameraKind.Local || kind == CameraKind.LocalFar;
        }

        public override void Render(RenderContext rc)
        {
            if (material == null) return;
            if (vesselShadows.Value) vesselShadow.Draw(rc, WorkBudget);
            if (canopyLight.Value) canopy.Draw(rc, this);
            List<PlanetView> views = PlanetCollector.For(rc);
            if (rc.Kind == CameraKind.Local || rc.Kind == CameraKind.LocalFar)
            {
                var env = FeatureRegistry.Get<EnvironmentFeature>();
                PlanetView local = views.Count != 0 ? views[0] : null;
                if (local == null || local.Aurora.Top<=0) discharge.Clear();
                if (local != null) local.BlastCount = 0;
                if (env != null && env.IsRunning && env.Blasts.Active && blastMaterial != null && blastMaterial.shader.isSupported)
                {
                    // An airless moon can have no configured atmosphere or collector entry.
                    if (local == null) local = vacuumBlasts ?? (vacuumBlasts = new PlanetView());
                    env.Blasts.Fill(local, rc);
                    if (views.Count == 0 && local.BlastCount != 0)
                    {
                        rc.RequireDepth();
                        var settings = BuildSettings(rc.Camera);
                        PlanetPasses.DrawBlast(rc.CameraBuffer(InjectionPoint.AfterOpaque, settings),
                            blastMaterial, local, rc.Camera, settings);
                    }
                }
            }
            if (views.Count == 0) return;

            PassSettings s = BuildSettings(rc.Camera);
            s.ScissorDistantBodies = rc.Kind == CameraKind.Menu || rc.Kind == CameraKind.Scaled;
            CommandBuffer cb = null;
            var run = new PlanetPasses.SceneCopyRun(rc.Camera, s, views.Count);
            try
            {
                for (int i = 0; i < views.Count; i++)
                {
                    PlanetView pv = views[i];
                    if (pv.BlastCount == 0 && !pv.HasAtmosphere && (pv.Aurora.Top<=0 || s.AuroraGain<=0)) continue;
#if DEBUG
                    if (pv.MapView && pv.HasAtmosphere && !reportedMap && (pv.Name == "Earth" || pv.Name == "Kerbin"))
                    {
                        reportedMap = true;
                        Log.Info($"Map scattering on '{rc.Camera.name}' for {pv.Name}, HDR={s.HdrTarget}, " +
                            $"exact={s.ExactComposite}, terrainDepth={pv.UseScaledTerrainDepth}, radius={pv.RadiusKm:F1} km");
                    }
                    if (pv.HasAtmosphere && pv.Name == "Earth" && reportedEarthCameras.Add(rc.Kind))
                    {
                        string depth = pv.UseMeshSurface ? "Mirage surface" : pv.UseScaledTerrainDepth ? "scaled terrain" : pv.UseDepth ? "camera" : "sphere";
                        Log.Info($"Earth scattering on '{rc.Camera.name}': {rc.Kind}, path={rc.Camera.actualRenderingPath}, " +
                            $"HDR={s.HdrTarget}, exact={s.ExactComposite}, depth={depth}, background={pv.ApplyBackground}, " +
                            $"radius={pv.RadiusKm:F1} km, height={pv.Medium.Height:F1} km");
                    }
#endif
                    if (pv.UseDepth || pv.UseScaledTerrainDepth) rc.RequireDepth();
                    if (cb == null) cb = rc.CameraBuffer(InjectionPoint.AfterOpaque, s);
                    bool localOcean = (rc.Kind == CameraKind.Local || rc.Kind == CameraKind.LocalFar) &&
                        pv.Surface.x > 0 && pv.OceanOrigin.w > 0 && pv.UseDepth && material.shader.isSupported;
                    PassSettings current = s;
                    // Remote snow needs the underlying land colour, including
                    // scaled surfaces that have no local depth attachment.
                    if (pv.SnowSurface.x>0 && pv.StormLayer!=null && pv.StormLayer.CoverageReady)
                        current.ExactComposite = true;
                    if (localOcean)
                    {
                        // The approximate atmosphere compositor itself remains
                        // selectable. A local ocean needs depth and scene color.
                        current.ExactComposite = true;
                        rc.Hook.ExposeSeabed(Mathf.Min(pv.OceanOrigin.z,pv.WaterClearance));
                    }
                    bool refract = (rc.Kind == CameraKind.Local || rc.Kind == CameraKind.LocalFar) &&
                        (pv.BowShock.w > 0 || (pv.BlastRefraction && pv.RefractionGain > 0.025f));
                    PlanetPasses.DrawAtmosphere(cb, material, pv, rc.Camera, current, trailMaterial, ref run,
                        blastMaterial, refract ? plasmaMaterial : null);
                    if ((rc.Kind == CameraKind.Local || rc.Kind == CameraKind.LocalFar) && pv.HasAtmosphere &&
                        !pv.BelowWater && pv.FlightTrails != null && pv.FlightTrails.BoosterPorts != 0 &&
                        trailMaterial != null && trailMaterial.shader.isSupported)
                        rc.Hook.CoverBoosterSmoke(FeatureRegistry.Get<EnvironmentFeature>()?.ActiveEngines,
                            pv.FlightTrails.BoosterPorts);
                    PlanetPasses.DrawTornado(cb, tornadoMaterial, pv, rc.Camera, current);
                    if ((rc.Kind == CameraKind.Local || rc.Kind == CameraKind.LocalFar) && pv.PlasmaCenter.w > 0 && plasmaMaterial != null && plasmaMaterial.shader.isSupported)
                    {
                        if (rc.Kind == CameraKind.Local && !pv.PlasmaPreview && !(pv.Entry?.KeepStock ?? false))
                        {
                            stockEntry.Suppress();
                            lastPlasmaFrame = Time.frameCount;
                        }
                        PlanetPasses.DrawPlasma(cb, plasmaMaterial, pv, rc.Camera, s);
                        if (rc.Kind == CameraKind.Local) EntryWake.Record(pv);
                    }
                    if (auroraArcs.Value && s.AuroraGain>0 && pv.Aurora.Top>0 &&
                        (rc.Kind==CameraKind.Local || rc.Kind==CameraKind.LocalFar))
                        discharge.Render(rc,cb,trailMaterial,pv,s.AuroraGain);
                }
            }
            finally { run.Close(cb); }
        }
    }
}
