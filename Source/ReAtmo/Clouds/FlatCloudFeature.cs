using System.Collections.Generic;
using ReAtmo.Atmosphere;
using ReAtmo.RenderCore;
using ReAtmo.Rendering;
using ReAtmo.Settings;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Clouds
{
    /// <summary>
    /// 2D cloud layers: thin shells around a planet, drawn without geometry. Covers layers declared as 2D in
    /// every scene, and stands in for all cloud layers at the main menu.
    /// Runs before the atmosphere so the air in front of the clouds is added on top of them.
    /// </summary>
    public sealed class FlatCloudFeature : RenderFeature
    {
        public override string Id { get { return "clouds.flat"; } }
        public override int Order { get { return 100; } }

        private BoolSetting shadows;
        private BoolSetting detail;
        private Material material;
        private Material noise;

        public bool CanDraw { get { return IsRunning && material != null; } }

        public override void DeclareSettings(SettingsBuilder settings)
        {
            shadows = settings.Bool("shadows", true, false, true, true, true);
            detail = settings.Bool("detail", true, false, true, true, true);
        }

        public override void Create()
        {
            material = ShaderLibrary.CreateMaterial(PlanetPasses.FlatCloudShader);
            noise = ShaderLibrary.CreateMaterial(CloudNoise.ShaderName);
        }

        public override void OnShadersReloaded()
        {
            Destroy();
            Create();
        }

        public override void Destroy()
        {
            if (material != null) Object.Destroy(material);
            if (noise != null) Object.Destroy(noise);
            CloudNoise.ReleaseIce();
            noise = null;
            material = null;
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

            AtmosphereFeature atmosphere = FeatureRegistry.Get<AtmosphereFeature>();
            PassSettings s = atmosphere != null
                ? atmosphere.BuildSettings(rc.Camera)
                : new PassSettings { Steps = 16, Exposure = 10f, GammaTarget = QualitySettings.activeColorSpace == ColorSpace.Gamma };
            s.CloudShadows = shadows.Value;
            s.CloudDetail = detail.Value;
            s.ScissorDistantBodies = rc.Kind == CameraKind.Menu || rc.Kind == CameraKind.Scaled;

            CommandBuffer cb = null;
            for (int i = 0; i < views.Count; i++)
            {
                PlanetView pv = views[i];
                if (pv.Clouds.Count == 0) continue;
                foreach (var layer in pv.Clouds)
                    if (layer.NativeAtlas && layer.Cirrus) { CloudNoise.EnsureIce(noise); break; }
                if (pv.UseDepth || pv.UseScaledTerrainDepth) rc.RequireDepth();
                if (cb == null) cb = rc.CameraBuffer(InjectionPoint.AfterOpaque, s);
                PlanetPasses.DrawClouds(cb, material, pv, rc.Camera, s,
                    atmosphere != null && atmosphere.CanDraw(pv));
            }
        }
    }
}
