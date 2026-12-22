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

        private IntSetting steps;
        private FloatSetting exposure;
        private BoolSetting aurora;
        private FloatSetting auroraBrightness;
        private FloatSetting jitter;
        private ChoiceSetting composite;
        private BoolSetting flipRays;
        private BoolSetting flipCopy;

        private Material lutMaterial;
        private Material material;
        private readonly HashSet<CameraKind> reportedEarthCameras = new HashSet<CameraKind>();

        public override void DeclareSettings(SettingsBuilder settings)
        {
            steps = settings.Int("steps", 24, 8, 64, 12, 16, 24, 40);
            exposure = settings.Float("exposure", 10f, 2f, 30f);
            aurora = settings.Bool("aurora",true);
            auroraBrightness = settings.Float("auroraBrightness",1f,0f,2f);
            jitter = settings.Float("jitter", 0.6f, 0f, 1f);
            composite = settings.Choice("composite", new[] { "opt_composite_exact", "opt_composite_blend" }, 0);
            flipRays = settings.Bool("flipRays", false);
            flipCopy = settings.Bool("flipCopy", false);
        }

        public bool CanDraw(PlanetView view) { return IsRunning && material != null && view.HasAtmosphere; }

        public override void Create() { CreateMaterials(); }

        public override void OnShadersReloaded()
        {
            DestroyMaterials();
            CreateMaterials();
            // Tables were rendered with the old shader.
            foreach (PlanetAssets a in PlanetAssetCache.All) a.Release();
        }

        public override void Destroy()
        {
            PlanetPasses.SetOceanSpectrum(null);
            PlanetPasses.ReleaseWater();
            DestroyMaterials();
            reportedEarthCameras.Clear();
        }

        private void CreateMaterials()
        {
            lutMaterial = ShaderLibrary.CreateMaterial(AtmosphereLuts.ShaderName);
            material = ShaderLibrary.CreateMaterial(PlanetPasses.AtmosphereShader);
            PlanetPasses.SetOceanSpectrum(ShaderLibrary.FindCompute("OceanSpectrum"));
        }

        private void DestroyMaterials()
        {
            if (lutMaterial != null) Object.Destroy(lutMaterial);
            if (material != null) Object.Destroy(material);
            lutMaterial = null;
            material = null;
        }

        /// <summary>Options shared by every planet pass on this camera; the cloud passes use them too so both expose alike.</summary>
        public PassSettings BuildSettings(Camera cam)
        {
            bool hdr = cam.allowHDR;
            return new PassSettings
            {
                Steps = steps.Value,
                Jitter = jitter.Value,
                Exposure = exposure.Value,
                AuroraGain = aurora.Value ? auroraBrightness.Value : 0,
                GammaTarget = QualitySettings.activeColorSpace == ColorSpace.Gamma,
                HdrTarget = hdr,
                ExactComposite = composite.Value == 0,
                FlipRays = flipRays.Value,
                FlipCopy = flipCopy.Value,
                CloudShadows = true,
                CloudDetail = true
            };
        }

        public override void FrameUpdate()
        {
            // Tables are built here, outside camera rendering, the frame after a body is first needed.
            if (lutMaterial == null) return;
            foreach (PlanetAssets a in PlanetAssetCache.All) a.EnsureLuts(lutMaterial);
        }

        public override bool AcceptsCamera(CameraKind kind)
        {
            return kind == CameraKind.Menu || kind == CameraKind.Scaled || kind == CameraKind.Local || kind == CameraKind.LocalFar;
        }

        public override void Render(RenderContext rc)
        {
            if (material == null) return;
            List<PlanetView> views = PlanetCollector.For(rc);
            if (views.Count == 0) return;

            PassSettings s = BuildSettings(rc.Camera);
            CommandBuffer cb = null;
            for (int i = 0; i < views.Count; i++)
            {
                PlanetView pv = views[i];
                if (!pv.HasAtmosphere && (pv.Aurora.Top<=0 || s.AuroraGain<=0)) continue;
                if (pv.HasAtmosphere && pv.Name == "Earth" && reportedEarthCameras.Add(rc.Kind))
                {
                    string depth = pv.UseMeshSurface ? "Mirage surface" : pv.UseDepth ? "camera" : "sphere";
                    Log.Info($"Earth scattering on '{rc.Camera.name}': {rc.Kind}, path={rc.Camera.actualRenderingPath}, " +
                        $"HDR={s.HdrTarget}, exact={s.ExactComposite}, depth={depth}, background={pv.ApplyBackground}, " +
                        $"radius={pv.RadiusKm:F1} km, height={pv.Medium.Height:F1} km");
                }
                if (pv.UseDepth) rc.RequireDepth();
                if (cb == null)
                {
                    cb = rc.Buffer(InjectionPoint.AfterOpaque);
                    PlanetPasses.SetCamera(cb, rc.Camera, s);
                }
                PlanetPasses.DrawAtmosphere(cb, material, pv, rc.Camera, s);
                if(rc.Kind == CameraKind.Local && s.ExactComposite && material.shader.isSupported && pv.Surface.x>0 &&
                   pv.OceanOrigin.w>0 && pv.UseDepth && pv.ApplyBackground && !ReAtmoScene.FarCameraActive)
                    rc.Hook.ExposeSeabed(pv.OceanOrigin.z);
            }
        }
    }
}
