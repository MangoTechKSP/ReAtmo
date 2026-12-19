using System;
using System.Collections.Generic;
using ReAtmo.Atmosphere;
using ReAtmo.Clouds;
using ReAtmo.Config;
using ReAtmo.RenderCore;
using ReAtmo.Rendering;
using ReAtmo.Settings;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Flares
{
    /// <summary>Reads the SUN_FLARE node of a star's config.</summary>
    public static class SunFlareStyles
    {
        private static readonly Dictionary<BodyConfig, SunFlareStyle> cache = new Dictionary<BodyConfig, SunFlareStyle>();

        public static void Clear() { cache.Clear(); }

        /// <returns>Null when the body's active config does not describe a flare.</returns>
        public static SunFlareStyle For(BodyConfig cfg)
        {
            if (cfg == null) return null;
            SunFlareStyle style;
            if (cache.TryGetValue(cfg, out style)) return style;

            ConfigNode n = cfg.SunFlare;
            if (n != null)
            {
                style = new SunFlareStyle();
                Vector3 c = MediumBuilder.Vec3(n.GetValue("color"), new Vector3(style.Color.r, style.Color.g, style.Color.b));
                style.Color = new Color(c.x, c.y, c.z);
                style.Intensity = Math.Max(0f, MediumBuilder.Float(n.GetValue("intensity"), style.Intensity));
                style.Size = Mathf.Clamp(MediumBuilder.Float(n.GetValue("size"), style.Size), 0.05f, 10f);
                style.DistanceFalloff = Mathf.Clamp01(MediumBuilder.Float(n.GetValue("distanceFalloff"), style.DistanceFalloff));

                ConfigNode glow = n.GetNode("GLOW");
                if (glow != null)
                {
                    style.Glow = Math.Max(0f, MediumBuilder.Float(glow.GetValue("strength"), style.Glow));
                    style.Rays = Math.Max(0f, MediumBuilder.Float(glow.GetValue("rays"), style.Rays));
                }
                ConfigNode spikes = n.GetNode("SPIKES");
                if (spikes != null)
                {
                    style.Spikes = Mathf.Clamp(Mathf.RoundToInt(MediumBuilder.Float(spikes.GetValue("count"), style.Spikes)), 0, 32);
                    style.SpikeIntensity = Math.Max(0f, MediumBuilder.Float(spikes.GetValue("strength"), style.SpikeIntensity));
                    style.SpikeLength = Math.Max(0.01f, MediumBuilder.Float(spikes.GetValue("length"), style.SpikeLength));
                    style.SpikeRotation = MediumBuilder.Float(spikes.GetValue("rotation"), style.SpikeRotation);
                }
                ConfigNode ghosts = n.GetNode("GHOSTS");
                if (ghosts != null)
                {
                    style.Ghosts = Math.Max(0f, MediumBuilder.Float(ghosts.GetValue("strength"), style.Ghosts));
                    style.GhostSize = Mathf.Clamp(MediumBuilder.Float(ghosts.GetValue("size"), style.GhostSize), 0.05f, 10f);
                    style.Blades = Mathf.Clamp(Mathf.RoundToInt(MediumBuilder.Float(ghosts.GetValue("blades"), style.Blades)), 0, 16);
                }
                ConfigNode halo = n.GetNode("HALO");
                if (halo != null)
                {
                    style.Halo = Math.Max(0f, MediumBuilder.Float(halo.GetValue("strength"), style.Halo));
                    style.HaloRadius = Mathf.Clamp(MediumBuilder.Float(halo.GetValue("radius"), style.HaloRadius), 0.02f, 2f);
                }
                ConfigNode streak = n.GetNode("STREAK");
                if (streak != null)
                {
                    style.Streak = Math.Max(0f, MediumBuilder.Float(streak.GetValue("strength"), style.Streak));
                    style.StreakLength = Mathf.Clamp(MediumBuilder.Float(streak.GetValue("length"), style.StreakLength), 0.02f, 5f);
                }
            }
            cache[cfg] = style;
            return style;
        }

        /// <summary>The flare of the system's main star, for scenes that have no planetary system (the main menu).</summary>
        public static SunFlareStyle Primary()
        {
            if (Planetarium.fetch != null && Planetarium.fetch.Sun != null)
            {
                SunFlareStyle s = For(ConfigDatabase.Resolve(Planetarium.fetch.Sun.bodyName));
                if (s != null) return s;
            }
            return For(ConfigDatabase.Resolve("Sun"));
        }
    }

    /// <summary>
    /// The glare of the stars: replaces the game's sun flare with one that reddens at sunset, dims behind
    /// clouds and is cut off by terrain, vessels, planets and moons (eclipses included).
    /// Any body whose config has a SUN_FLARE node gets one, so systems with several stars work.
    /// </summary>
    public sealed class SunFlareFeature : RenderFeature
    {
        public override string Id { get { return "sunflare"; } }
        public override int Order { get { return 900; } }

        /// <summary>The main star's angular radius seen from Kerbin, used where no planetary system exists.</summary>
        private const float MenuAngularRadius = 0.0192f;

        private FloatSetting intensity;
        private ChoiceSetting ghosts;
        private BoolSetting spikes;
        private BoolSetting rays;
        private BoolSetting halo;
        private BoolSetting streak;
        private BoolSetting cloudOcclusion;
        private IntSetting depthTaps;

        private Material material;
        private Material cloudMaterial;
        private Material volumeMaterial;
        private readonly List<SunFlareView> pool = new List<SunFlareView>();

        public override void DeclareSettings(SettingsBuilder settings)
        {
            intensity = settings.Float("intensity", 1f, 0.1f, 2.5f);
            ghosts = settings.Choice("ghosts", new[] { "opt_ghosts_off", "opt_ghosts_few", "opt_ghosts_all" }, 2, 0, 1, 2, 2);
            spikes = settings.Bool("spikes", true);
            rays = settings.Bool("rays", true, false, true, true, true);
            halo = settings.Bool("halo", true, false, true, true, true);
            streak = settings.Bool("streak", true, false, false, true, true);
            cloudOcclusion = settings.Bool("cloudOcclusion", true, false, true, true, true);
            depthTaps = settings.Int("depthTaps", 12, 1, 16, 4, 8, 12, 16);
        }

        public override void Create()
        {
            material = ShaderLibrary.CreateMaterial(SunFlarePass.FlareShader);
            cloudMaterial = ShaderLibrary.CreateMaterial(PlanetPasses.FlatCloudShader);
            volumeMaterial = ShaderLibrary.CreateMaterial(VolumeCloudPass.ShaderName);
        }

        public override void OnShadersReloaded()
        {
            DestroyMaterials();
            Create();
        }

        public override void Destroy()
        {
            DestroyMaterials();
            SunFlarePass.Release();
            SunFlareStyles.Clear();
        }

        private void DestroyMaterials()
        {
            if (material != null) UnityEngine.Object.Destroy(material);
            if (cloudMaterial != null) UnityEngine.Object.Destroy(cloudMaterial);
            if (volumeMaterial != null) UnityEngine.Object.Destroy(volumeMaterial);
            material = null;
            cloudMaterial = null;
            volumeMaterial = null;
        }

        public override bool AcceptsCamera(CameraKind kind)
        {
            return kind == CameraKind.Menu || kind == CameraKind.Scaled || kind == CameraKind.Local;
        }

        public override void Render(RenderContext rc)
        {
            // The flare goes on top of the finished scene, so it belongs to whichever camera draws last.
            if (rc.Kind == CameraKind.Local && !ReAtmoScene.LocalPassActive) return;
            if (rc.Kind == CameraKind.Scaled && ReAtmoScene.LocalPassActive) return;

            List<PlanetView> planets = PlanetCollector.For(rc);
            bool underwater = rc.Kind == CameraKind.Local && planets.Count > 0 && planets[0].BelowWater;
            int count = 0;
            if (material != null && !underwater)
                count = rc.Kind == CameraKind.Menu ? CollectMenu(rc, planets) : CollectStars(rc, planets);

            if (count == 0) return;

            AtmosphereFeature atmosphere = FeatureRegistry.Get<AtmosphereFeature>();
            PassSettings s = atmosphere != null
                ? atmosphere.BuildSettings(rc.Camera)
                : new PassSettings { Steps = 16, Exposure = 10f, GammaTarget = QualitySettings.activeColorSpace == ColorSpace.Gamma && !rc.Camera.allowHDR, HdrTarget = rc.Camera.allowHDR };
            bool airRunning = atmosphere != null && atmosphere.IsRunning;

            bool cloudsRunning = cloudOcclusion.Value && (cloudMaterial != null || volumeMaterial != null);

            var fs = new FlareSettings
            {
                Intensity = intensity.Value,
                GhostCount = ghosts.Value == 0 ? 0 : (ghosts.Value == 1 ? 4 : 8),
                Spikes = spikes.Value,
                Rays = rays.Value,
                Halo = halo.Value,
                Streak = streak.Value,
                DepthTaps = depthTaps.Value,
                HdrGain = 1f
            };

            CommandBuffer cb = rc.Buffer(InjectionPoint.AfterTransparent);
            PlanetPasses.SetCamera(cb, rc.Camera, s);

            for (int i = 0; i < count; i++)
            {
                SunFlareView view = pool[i];
                Vector2 ndc;
                if (view.Visibility <= 0f || !SunFlarePass.Project(rc.Camera, view.Direction, out ndc) || SunFlarePass.EdgeFade(ndc) <= 0f) continue;

                view.Air = airRunning ? SunFlarePass.FindAir(planets, view.Direction) : null;
                view.Clouds.Clear();
                if (cloudsRunning)
                    for (int p = 0; p < planets.Count; p++)
                        if (planets[p].SunOccluders.Count > 0) view.Clouds.Add(planets[p]);

                if (view.UseDepth) rc.RequireDepth();
                SunFlarePass.Draw(cb, material, cloudsRunning ? cloudMaterial : null, cloudsRunning ? volumeMaterial : null, view, rc.Camera, s, fs);
            }
        }

        private SunFlareView Rent(int index)
        {
            while (pool.Count <= index) pool.Add(new SunFlareView());
            SunFlareView v = pool[index];
            v.Visibility = 1f;
            v.Brightness = 1f;
            v.Air = null;
            v.Clouds.Clear();
            return v;
        }

        /// <summary>The main menu has no planetary system: the star is wherever the backdrop's sunlight comes from.</summary>
        private int CollectMenu(RenderContext rc, List<PlanetView> planets)
        {
            Light sun = MenuScene.SunLight;
            SunFlareStyle style = SunFlareStyles.Primary();
            if (sun == null || style == null) return 0;

            SunFlareView v = Rent(0);
            v.Style = style;
            v.Direction = -sun.transform.forward;
            v.AngularRadius = MenuAngularRadius;
            v.UseDepth = true;

            // The backdrop planets may or may not be in the depth texture, so they are also tested by shape.
            for (int i = 0; i < planets.Count && v.Visibility > 0f; i++)
            {
                PlanetView planet = planets[i];
                Vector3 centre = planet.AtmosphereFrame.MultiplyVector(-planet.CameraPosKm);
                Vector3 direction = planet.AtmosphereFrame.MultiplyVector(v.Direction).normalized;
                v.Visibility *= BodyVisibility(centre, planet.RadiusKm, direction, v.AngularRadius);
            }
            return 1;
        }

        private int CollectStars(RenderContext rc, List<PlanetView> planets)
        {
            IList<BodyBinding> bodies = BodyRegistry.All;
            if (bodies.Count == 0) return 0;

            bool scaled = rc.Kind == CameraKind.Scaled && ScaledSpace.Instance != null;
            Vector3d cam = scaled
                ? ScaledSpace.ScaledToLocalSpace(rc.Camera.transform.position)
                : (Vector3d)rc.Camera.transform.position;
            double reference = ReferenceDistance();

            int count = 0;
            for (int i = 0; i < bodies.Count; i++)
            {
                BodyBinding star = bodies[i];
                if (star.Body == null) continue;
                SunFlareStyle style = SunFlareStyles.For(star.Config);
                if (style == null) continue;

                Vector3d toStar = star.Body.position - cam;
                double dist = toStar.magnitude;
                if (dist <= star.Radius * 1.02) continue;       // inside the star

                SunFlareView v = Rent(count);
                v.Style = style;
                Vector3d dir = toStar / dist;
                v.Direction = new Vector3((float)dir.x, (float)dir.y, (float)dir.z);
                v.AngularRadius = (float)Math.Asin(Math.Min(1.0, star.Radius / dist));
                // Depth is only meaningful on the local camera; in scaled space bodies are tested by shape below.
                v.UseDepth = rc.Kind == CameraKind.Local;

                if (reference > 0.0 && style.DistanceFalloff > 0f)
                    v.Brightness = Mathf.Clamp((float)Math.Pow(reference / dist, 2.0 * style.DistanceFalloff), 0.02f, 6f);

                // Every other body that is nearer than the star can cover it: the ground at sunset, a moon in an eclipse.
                for (int j = 0; j < bodies.Count && v.Visibility > 0f; j++)
                {
                    BodyBinding other = bodies[j];
                    if (j == i || other.Body == null) continue;
                    Vector3d rel = other.Body.position - cam;
                    double d = rel.magnitude;
                    if (d >= dist) continue;

                    double bodyAngle = d > other.Radius ? Math.Asin(other.Radius / d) : Math.PI * 0.5;
                    double cos = Vector3d.Dot(rel, toStar) / Math.Max(d * dist, 1e-9);
                    double separation = Math.Acos(Math.Max(-1.0, Math.Min(1.0, cos)));
                    v.Visibility *= SunFlarePass.DiscVisibility(separation, v.AngularRadius, bodyAngle);
                }
                count++;
            }
            return count;
        }

        /// <param name="toBody">Body centre relative to the camera, any length unit shared with radius.</param>
        private static float BodyVisibility(Vector3 toBody, float radius, Vector3 starDirection, float starAngle)
        {
            float d = toBody.magnitude;
            if (d <= 1e-6f) return 1f;
            double bodyAngle = d > radius ? Math.Asin(radius / d) : Math.PI * 0.5;
            double separation = Math.Acos(Mathf.Clamp(Vector3.Dot(toBody / d, starDirection), -1f, 1f));
            return SunFlarePass.DiscVisibility(separation, starAngle, bodyAngle);
        }

        /// <summary>How far the home planet is from the system's main star: the distance at which a flare has its designed brightness.</summary>
        private static double ReferenceDistance()
        {
            CelestialBody home = FlightGlobals.GetHomeBody();
            CelestialBody root = Planetarium.fetch != null ? Planetarium.fetch.Sun : null;
            if (home == null || root == null || home == root) return 0.0;
            return (home.position - root.position).magnitude;
        }
    }
}
