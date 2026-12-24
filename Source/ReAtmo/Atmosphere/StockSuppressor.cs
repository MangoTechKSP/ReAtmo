using System.Collections.Generic;
using ReAtmo.Flares;
using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo.Atmosphere
{
    /// <summary>
    /// Switches the game's own atmosphere and sun flare visuals off where ReAtmo draws its own, and back on.
    /// Every change is recorded, so the game is left exactly as found when ReAtmo is disabled or the scene ends.
    ///
    /// Covered so far: the stock scattering shell (AtmosphereFromGround), the coloured rim on scaled-space
    /// planets, and the sun flare. The distance fog built into the stock terrain shaders is not touched yet.
    /// </summary>
    public static class StockSuppressor
    {
        private static readonly int RimRamp = Shader.PropertyToID("_rimColorRamp");

        private static readonly Dictionary<Renderer, bool> savedRenderers = new Dictionary<Renderer, bool>();
        private static readonly Dictionary<Material, Texture> savedRamps = new Dictionary<Material, Texture>();
        private static readonly Dictionary<global::SunFlare, float> savedFlareGains = new Dictionary<global::SunFlare, float>();
        private static readonly Dictionary<LensFlare, bool> savedLensFlares = new Dictionary<LensFlare, bool>();
        private static readonly Dictionary<LensFlare, float> savedBrightness = new Dictionary<LensFlare, float>();
        private static readonly List<global::SunFlare> flares = new List<global::SunFlare>();
        private static Texture2D noRim;
        private const string MirageAtmosphere = "MIRAGE_ATMOSPHERE";
        private static readonly HashSet<Material> mirageMaterials = new HashSet<Material>();
        // Only the public, local directional sunlight drives vessel specular.
        // Never touch the scaled light, IVA lights or reflection cameras.
        static Light localSun;
        static float sourceIntensity, writtenIntensity;
        static void RestoreSun()
        {
            if(localSun!=null && Mathf.Approximately(localSun.intensity,writtenIntensity))
                localSun.intensity=sourceIntensity;
            localSun=null;
        }

        public static void UpdateSun()
        {
            if(!AtmosphereApplied || !ReAtmoScene.LocalPassActive ||
               (!HighLogic.LoadedSceneIsFlight && HighLogic.LoadedScene!=GameScenes.SPACECENTER))
            { RestoreSun(); return; }
            Sun star=Sun.Instance;
            CelestialBody planet=FlightGlobals.currentMainBody;
            if(star==null || star.sun==null || planet==null || star.sun==planet ||
               !Rendering.PlanetAssetCache.HasReadyAtmosphere(planet.bodyName))
            { RestoreSun(); return; }
            Light light=star.sunLight;
            if(light==null || light.type!=LightType.Directional || (light.cullingMask & 1)==0)
            { RestoreSun(); return; }
            Vector3d origin;
            var ship=FlightGlobals.ActiveVessel;
            if(HighLogic.LoadedSceneIsFlight && ship!=null && ship.mainBody==planet) origin=ship.GetWorldPos3D();
            else if(ReAtmoScene.LocalCamera!=null) origin=ReAtmoScene.LocalCamera.transform.position;
            else { RestoreSun(); return; }
            Vector3d position=origin-planet.position;
            Vector3d toSun=star.sun.position-origin;
            double dist=toSun.magnitude;
            if(dist<1 || position.sqrMagnitude<1) { RestoreSun(); return; }
            float fraction=SunFlarePass.LocalSunlight(position.magnitude,planet.Radius,
                Vector3d.Dot(position.normalized,toSun)/dist,star.sun.Radius/dist);
            if (fraction > 0f && Rendering.FeatureRegistry.Get<AtmosphereFeature>()?.EclipseLighting == true)
                fraction *= PlanetLighting.StarVisibility(origin, star.sun, planet);
            if(fraction>=1) { RestoreSun(); return; }
            if(light!=localSun)
            {
                RestoreSun();
                localSun=light;
                sourceIntensity=light.intensity;
            }
            else if(!Mathf.Approximately(light.intensity,writtenIntensity))
                sourceIntensity=light.intensity;
            writtenIntensity=sourceIntensity*fraction;
            light.intensity=writtenIntensity;
        }

        private static float nextApply;
        private static float nextFlareScan;

        public static bool AtmosphereApplied { get; private set; }
        public static bool FlareApplied { get; private set; }

#if DEBUG
        public static bool KeepStock;
#endif

        /// <summary>Called every frame with what should currently be hidden.</summary>
        public static void Sync(bool atmosphere, bool sunFlare)
        {
#if DEBUG
            if (KeepStock)
            {
                atmosphere = false;
                sunFlare = false;
            }
#endif

            if (!atmosphere) RestoreAtmosphere();
            else SuppressAtmosphere();

            if (!sunFlare) RestoreFlares();
            else SuppressFlares();
        }

        // ------------------------------------------------------------------ atmosphere

        // A newly built table can become drawable between the periodic scene scans.
        internal static void RefreshAtmospheres() => nextApply = 0f;

        private static void SuppressAtmosphere()
        {
            // Re-applied now and then: bodies load and unload, and the game re-enables some of these itself.
            if (AtmosphereApplied && Time.unscaledTime < nextApply) return;
            nextApply = Time.unscaledTime + 1f;
            AtmosphereApplied = true;

            IList<BodyBinding> bodies = BodyRegistry.All;
            for (int i = 0; i < bodies.Count; i++)
            {
                BodyBinding b = bodies[i];
                if (b.Body == null || !Rendering.PlanetAssetCache.HasReadyAtmosphere(b.Name)) continue;

                if (b.Afg != null)
                    foreach (Renderer r in b.Afg.GetComponents<Renderer>()) Hide(r);
                if (b.ScaledRenderer != null)
                {
                    SuppressRim(b.ScaledRenderer);
                    SuppressMirageAtmosphere(b.ScaledRenderer.sharedMaterial);
                }
                var pqs = b.Body.pqsController;
                if (pqs != null && pqs.isActive)
                {
                    SuppressMirageAtmosphere(pqs.surfaceMaterial);
                    SuppressMirageAtmosphere(pqs.lowQualitySurfaceMaterial);
                }
            }

            foreach (MenuPlanet p in MenuScene.Planets)
                if (p.Renderer != null && Rendering.PlanetAssetCache.HasReadyAtmosphere(p.BodyName))
                {
                    SuppressRim(p.Renderer);
                    SuppressMirageAtmosphere(p.Renderer.sharedMaterial);
                }
        }

        // Mirage can bind its own optical atlas, while retaining emissive VT
        // and tessellated depth as independent material features.
        private static void SuppressMirageAtmosphere(Material material)
        {
            if (material == null || material.shader == null ||
                !material.shader.name.StartsWith("Mirage/", System.StringComparison.Ordinal) ||
                !material.IsKeywordEnabled(MirageAtmosphere)) return;
            mirageMaterials.Add(material);
            material.DisableKeyword(MirageAtmosphere);
        }

        private static void Hide(Renderer r)
        {
            if (r == null || !r.enabled) return;
            if (!savedRenderers.ContainsKey(r)) savedRenderers[r] = true;
            r.enabled = false;
        }

        /// <summary>The scaled-planet shader adds a rim colour looked up from a ramp texture; an empty ramp removes it.</summary>
        private static void SuppressRim(Renderer r)
        {
            if (r == null) return;
            Material m = r.sharedMaterial;
            if (m == null || !m.HasProperty(RimRamp)) return;

            if (noRim == null)
            {
                noRim = new Texture2D(4, 1, TextureFormat.ARGB32, false) { name = "ReAtmo no rim", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                noRim.SetPixels(new[] { Color.clear, Color.clear, Color.clear, Color.clear });
                noRim.Apply(false, true);
            }

            Texture current = m.GetTexture(RimRamp);
            if (current == noRim) return;
            if (!savedRamps.ContainsKey(m)) savedRamps[m] = current;
            m.SetTexture(RimRamp, noRim);
        }

        internal static void RestoreAtmosphere()
        {
            RestoreSun();
            if (!AtmosphereApplied) return;
            foreach (KeyValuePair<Renderer, bool> kv in savedRenderers)
                if (kv.Key != null) kv.Key.enabled = kv.Value;
            savedRenderers.Clear();

            foreach (KeyValuePair<Material, Texture> kv in savedRamps)
                if (kv.Key != null) kv.Key.SetTexture(RimRamp, kv.Value);
            savedRamps.Clear();
            foreach (var material in mirageMaterials)
                if (material != null) material.EnableKeyword(MirageAtmosphere);
            mirageMaterials.Clear();

            AtmosphereApplied = false;
        }

        // ------------------------------------------------------------------ sun flare

        private static void SuppressFlares()
        {
            FlareApplied = true;

            // The game's flare objects are looked up now and then; silencing them is done every frame,
            // because the game sets their brightness every frame too.
            if (Time.unscaledTime >= nextFlareScan)
            {
                nextFlareScan = Time.unscaledTime + 1f;
                flares.Clear();
                flares.AddRange(Object.FindObjectsOfType<global::SunFlare>());

                // The main menu backdrop has plain lens flares instead; they go only when ours is drawn there.
                if (HighLogic.LoadedScene == GameScenes.MAINMENU && MenuScene.SunLight != null && SunFlareStyles.Primary() != null)
                {
                    foreach (LensFlare f in Object.FindObjectsOfType<LensFlare>())
                    {
                        if (f == null || !f.enabled) continue;
                        if (!savedLensFlares.ContainsKey(f)) savedLensFlares[f] = true;
                        f.enabled = false;
                    }
                }
            }

            for (int i = 0; i < flares.Count; i++)
            {
                global::SunFlare f = flares[i];
                if (f == null || f.sun == null) continue;
                BodyBinding star = BodyRegistry.Get(f.sun);
                if (star == null || SunFlareStyles.For(star.Config) == null) continue;

                if (!savedFlareGains.ContainsKey(f)) savedFlareGains[f] = f.brightnessMultiplier;
                f.brightnessMultiplier = 0f;
                if (f.sunFlare != null)
                {
                    if (!savedBrightness.ContainsKey(f.sunFlare)) savedBrightness[f.sunFlare] = f.sunFlare.brightness;
                    f.sunFlare.brightness = 0f;
                }
            }
        }

        /// <summary>
        /// Called just before a camera renders, after all of the game's own per-frame updates: whatever
        /// brightness the game gave its flare this frame is taken away again.
        /// </summary>
        public static void BeforeCamera()
        {
            foreach (var material in mirageMaterials)
                if (material != null && material.IsKeywordEnabled(MirageAtmosphere)) material.DisableKeyword(MirageAtmosphere);
            if(localSun!=null && !Mathf.Approximately(localSun.intensity,writtenIntensity)) UpdateSun();
            if (!FlareApplied || savedBrightness.Count == 0) return;
            foreach (KeyValuePair<LensFlare, float> kv in savedBrightness)
                if (kv.Key != null && kv.Key.brightness != 0f) kv.Key.brightness = 0f;
        }

        private static void RestoreFlares()
        {
            if (!FlareApplied) return;
            foreach (KeyValuePair<global::SunFlare, float> kv in savedFlareGains)
                if (kv.Key != null) kv.Key.brightnessMultiplier = kv.Value;
            savedFlareGains.Clear();

            foreach (KeyValuePair<LensFlare, float> kv in savedBrightness)
                if (kv.Key != null) kv.Key.brightness = kv.Value;
            savedBrightness.Clear();

            foreach (KeyValuePair<LensFlare, bool> kv in savedLensFlares)
                if (kv.Key != null) kv.Key.enabled = kv.Value;
            savedLensFlares.Clear();

            flares.Clear();
            nextFlareScan = 0f;
            FlareApplied = false;
        }

        public static void RestoreAll()
        {
            RestoreAtmosphere();
            RestoreFlares();
        }
    }
}
