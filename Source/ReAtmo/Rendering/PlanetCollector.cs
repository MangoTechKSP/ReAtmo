using System.Collections.Generic;
using ReAtmo.Clouds;
using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo.Rendering
{
    /// <summary>
    /// Works out which planets a camera should draw this frame and describes each one relative to that camera.
    ///
    /// The body the camera is at is drawn by the local camera whenever that camera is rendering, so its
    /// atmosphere and clouds cover local terrain and the scaled-space planet in one pass with no seam.
    /// All other bodies are drawn by the scaled-space camera. The main menu has its own backdrop planets.
    /// </summary>
    public static class PlanetCollector
    {
        private sealed class Entry
        {
            public int Frame = -1;
            public readonly List<PlanetView> Views = new List<PlanetView>();
            public readonly ScaledOcclusion Occlusion = new ScaledOcclusion();
            public readonly Dictionary<string, PlanetView> Pool = new Dictionary<string, PlanetView>();
        }

        private static readonly Dictionary<Camera, Entry> entries = new Dictionary<Camera, Entry>();

        /// <summary>Speeds cloud drift up at the main menu, where nothing else shows the passage of time.</summary>
        private const double MenuTimeScale = 120.0;

        private static readonly CityLightBridge cities = new CityLightBridge();

        public static void Clear() { entries.Clear(); cities.Clear(); }

        /// <summary>Planets for this camera, furthest first. Computed once per camera per frame and shared by all features.</summary>
        public static List<PlanetView> For(RenderContext rc)
        {
            Entry e;
            if (!entries.TryGetValue(rc.Camera, out e)) entries[rc.Camera] = e = new Entry();
            if (e.Frame == rc.Frame.FrameIndex) return e.Views;
            e.Frame = rc.Frame.FrameIndex;
            e.Views.Clear();

            switch (rc.Kind)
            {
                case CameraKind.Menu: CollectMenu(rc, e); break;
                case CameraKind.Scaled: CollectScaled(rc, e); break;
                case CameraKind.Local:
                case CameraKind.LocalFar: CollectLocal(rc, e); break;
            }

            if (e.Views.Count > 1)
                e.Views.Sort((a, b) => b.CameraPosKm.sqrMagnitude.CompareTo(a.CameraPosKm.sqrMagnitude));
            return e.Views;
        }

        // Read only the views already selected by the render hook, without collecting a new frame.
        internal static void Describe(Camera camera, System.Text.StringBuilder report)
        {
            Entry entry;
            if (!entries.TryGetValue(camera, out entry)) return;
            report.AppendLine("  collected frame=" + entry.Frame + " localActive=" + ReAtmoScene.LocalPassActive);
            foreach (PlanetView view in entry.Views)
                report.AppendLine("    " + view.Name + " atmosphere=" + view.HasAtmosphere
                    + " shells=" + view.Clouds.Count + " volumes=" + view.Volumes.Count
                    + " distanceKm=" + view.CameraPosKm.magnitude);
        }

        private static PlanetView Rent(Entry e, PlanetAssets a)
        {
            PlanetView pv;
            if (!e.Pool.TryGetValue(a.Body, out pv)) e.Pool[a.Body] = pv = new PlanetView { Name = a.Body };
            pv.Cities=default(CityLighting);
            pv.ForegroundCount=0;
            pv.Terrain = pv.FogTerrain = pv.Ripples = pv.WaterTrail = null;
            pv.PatchAtEye = pv.TrailAtEye = 0;
            pv.EyeClearance = null;
            pv.PatchSamples = pv.TrailSamples = null;
            if (pv.WashCount>0) System.Array.Clear(pv.SprayVelocity,0,pv.SprayVelocity.Length);
            pv.WakeCount=pv.JetCount=pv.WashCount=pv.JetHeatCount=0;
            pv.AircraftShadowCount=0;
            pv.AircraftShadowBounds=Vector4.zero;
            pv.Weather = pv.Surface = pv.WaterOrigin = pv.OceanOrigin = Vector4.zero;
            pv.Storm=null; pv.StormLayer=null; pv.RainMap=null;
            pv.AirOptics=pv.AirOpticsClimate=Vector4.zero;
            pv.RadiationFog=0;
            pv.CloudShocks=pv.BlastRefraction=false;
            pv.RefractionGain=0;
            pv.RefractionFront=Vector4.zero;
            pv.PressureGain=0;
            pv.PressureFront=Vector4.zero;
            pv.FogBow=0;
            pv.MoonBow=false;
            pv.CloudLightning=false;
            pv.CloudStroke=Vector4.zero;
            pv.Season=pv.SnowSurface=pv.SnowExclusion=Vector4.zero;
            pv.GroundKelvin=pv.FreezeFraction=pv.Moisture=0;
            pv.WeatherEvents=pv.Suspension=pv.WeatherAdvection=Vector4.zero;
            pv.Lens=pv.SurfaceFlow=pv.CamMotion=pv.Strike=Vector4.zero;
            pv.RadiusKm = (float)(a.RadiusM / 1000.0);
            pv.Aurora = a.AtmosphereHeightM>0 || a.HasAtmosphere ? Aurora.For(a.Body) : default(Aurora);
            pv.Medium = a.Medium;
            pv.Luts = null;
            pv.SunColor = Color.white;
            pv.SunDiscRadius = pv.GloryFallbackDiscRadius = 0;
            pv.ReflectorDirection = pv.ReflectedLight = Vector4.zero;
            pv.AtmosphereFrame = Matrix4x4.identity;
            pv.UseMeshSurface = false;
            pv.UseScaledTerrainDepth = false;
            pv.TerrainLift=pv.MountainClouds=false;
            pv.RestoreMenuDaylight = false;
            pv.MapView = false;
            pv.FlightView = false;
            pv.TornadoOrigin = pv.TornadoMotion = Vector4.zero;
            pv.PlasmaCenter = Vector4.zero;
            pv.Entry=null;
            pv.PlasmaProfileCount=0;
            pv.PlasmaSurfaces=null;
            pv.PlasmaPreview=false;
            pv.PlasmaSkinK=pv.PlasmaArea=pv.PlasmaBluntness=pv.PlasmaActualHeat=0;
            pv.BowShock = pv.BowFlow = Vector4.zero;
            pv.BowSlope = 0;
            pv.FlightTrails?.Clear();
            pv.TrailNearClipKm = pv.TrailFarClipKm = 0;
            pv.Clouds.Clear();
            pv.Volumes.Clear();
            pv.SunOccluders.Clear();
            pv.CloudBuffer = pv.FadeVolumeProxies = false;
            pv.ForegroundIce = null;
            pv.ForegroundCloudMaterial = null;
            pv.FlatShadows = pv.FlatDetail = false;
            pv.InlandMask=null;
            pv.InlandState=pv.InlandEast=pv.InlandNorth=Vector4.zero;
            pv.VolumeWeight = 1f;
            pv.ShadowLayer = null;
            pv.ShadowSettings = default(VolumeSettings);
            return pv;
        }

        private static void CollectMenu(RenderContext rc, Entry e)
        {
            Camera cam = rc.Camera;
            bool drawFlat = FeatureRegistry.Get<FlatCloudFeature>().CanDraw;
            foreach (MenuPlanet mp in MenuScene.Planets)
            {
                Renderer renderer = mp.Renderer;
                if (renderer == null) continue;
                PlanetAssets a = PlanetAssetCache.Get(mp.BodyName, mp.RadiusM, mp.AtmosphereHeightM);
                if (a == null) continue;

                float radiusUnits = mp.RadiusUnits;
                if (radiusUnits <= 0f) continue;

                PlanetView pv = Rent(e, a);
                pv.Luts = a.LutsReady ? a.Luts : null;
                pv.UnitsToKm = pv.RadiusKm / radiusUnits;
                pv.AtmosphereFrame = mp.AtmosphereFrame;
                pv.CameraPosKm = (rc.Frame.WorldPosition - renderer.bounds.center) * pv.UnitsToKm;
                pv.SunDir = MenuScene.SunLight != null ? -MenuScene.SunLight.transform.forward : cam.transform.up;
                pv.SunDiscRadius = 0.0192f;
                pv.WorldToBody = Matrix4x4.Rotate(Quaternion.Inverse(renderer.transform.rotation));
                pv.UseDepth = true;
                Material surface = renderer.sharedMaterial;
                ScaledMaterial kind = ClassifyScaledMaterial(surface);
                pv.UseMeshSurface = UsesMirageScaledSurface(renderer, cam, kind);
                pv.RestoreMenuDaylight = kind == ScaledMaterial.Mirage;
                if (pv.UseMeshSurface) BindScaledShape(pv, surface, kind);
                pv.ApplyBackground = true;
                pv.Time = Time.time * MenuTimeScale;
                var layers = drawFlat ? a.MenuLayers : null;
                if (!PlanetPasses.IsVisible(pv,cam,FlatRadius(pv,layers))) continue;
                a.BindSurface(renderer);
                if (layers != null)
                {
                    a.BindScaledMap(renderer, surface);
                    AddFlatLayers(pv,layers);
                }
                e.Views.Add(pv);
            }
        }

        private static void CollectScaled(RenderContext rc, Entry e)
        {
            if (ScaledSpace.Instance == null) return;
            Camera cam = rc.Camera;
            Vector3d camLocal = rc.Frame.LocalPosition;
            bool localDrawsMain = ReAtmoScene.LocalPassActive;
            bool drawFlat = FeatureRegistry.Get<FlatCloudFeature>().CanDraw;

            e.Occlusion.Clear();
            IList<BodyBinding> bodies = BodyRegistry.All;
            for (int i = 0; i < bodies.Count; i++)
            {
                BodyBinding b = bodies[i];
                if ((b.Config == null && b.AuroraOnly == null) || b.Body == null) continue;
                if (localDrawsMain && b.Body == rc.Frame.MainBody) continue;

                PlanetAssets a = b.AuroraOnly ?? PlanetAssetCache.Get(b.Name, b.Radius, b.AtmosphereHeight);
                if (a == null) continue;

                PlanetView pv = Rent(e, a);
                SetBodyPosition(pv, b.Body, camLocal);
                pv.MapView = ReAtmoScene.MapActive;
                pv.FlightView = !pv.MapView;
                pv.UnitsToKm = (float)(ScaledSpace.ScaleFactor / 1000.0);
                pv.ApplyBackground = true;
                Renderer renderer = b.ScaledRenderer;
                Material surface = renderer != null ? renderer.sharedMaterial : null;
                ScaledMaterial kind = ClassifyScaledMaterial(surface);
                bool mirageGasGiant = kind == ScaledMaterial.MirageGasGiant;
                if (mirageGasGiant) pv.WorldToBody = BodyRotation(b);
                BindScaledShape(pv, surface, kind);

                var layers = drawFlat ? a.MenuLayers : null;
                // Visibility uses Medium.TopRadius even before the LUT textures are ready.
                if (!PlanetPasses.IsVisible(pv,cam,FlatRadius(pv,layers))) continue;
                pv.Luts = a.LutsReady ? a.Luts : null;
                SetBodySun(pv, b.Body);
                if (!mirageGasGiant) pv.WorldToBody = BodyRotation(b);
                pv.Time = rc.Frame.UniversalTime;
                if (!localDrawsMain && b.Body == rc.Frame.MainBody)
                    CollectVolumes(rc, pv, a);
                if (layers != null)
                {
                    a.BindScaledMap(renderer, surface);
                    AddCloudShells(pv, a);
                }

                pv.UseMeshSurface = UsesMirageScaledSurface(renderer, cam, kind);
                pv.UseDepth = pv.UseMeshSurface;
                // Map depth may belong to a marker or another body. Accept only
                // front-facing relief near the map planet, otherwise use its
                // analytic sphere. Gas giants keep their oblate mesh.
                if (pv.MapView && pv.UseMeshSurface && kind == ScaledMaterial.Mirage)
                    pv.UseScaledTerrainDepth = true;
                if (b.Body == rc.Frame.MainBody)
                {
                    var lighting = FeatureRegistry.Get<Atmosphere.AtmosphereFeature>();
                    if (lighting != null && lighting.IsRunning)
                        lighting.Lighting.Apply(pv,b.Body,camLocal,lighting.ReflectedLightGain,lighting.EclipseLighting);

                    if (!localDrawsMain && b.AuroraOnly == null)
                    {
                        var environment = FeatureRegistry.Get<EnvironmentFeature>();
                        if (environment != null && environment.IsRunning)
                        {
                            // Native scaled terrain is not a Mirage displacement surface.
                            // Only consume depth from an active main-body renderer; the
                            // shader validates that each hit belongs to nearby relief.
                            if (!pv.UseMeshSurface && environment.TerrainClearanceEnabled &&
                                (pv.Volumes.Count != 0 || pv.Clouds.Count != 0) && b.Body.pqsController != null &&
                                // Subpixel peaks cannot usefully refine a distant disc.
                                pv.CameraPosKm.magnitude * PlanetPasses.PixelAngle(cam) < pv.RadiusKm * .05f &&
                                renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy &&
                                (cam.cullingMask & (1 << renderer.gameObject.layer)) != 0)
                                pv.UseScaledTerrainDepth = true;
                            try { environment.Populate(pv, b.Body, a, (Vector3)camLocal, cam); }
                            catch (System.Exception ex) { environment.Faulted=true; Log.Exception("environment",ex); }
                        }
                    }
                }
                cities.Collect(pv,b);
                e.Views.Add(pv);
                e.Occlusion.AddTarget(i, pv);
            }

            // Blockers include unconfigured bodies and the locally drawn main body.
            // Registry order also determines which equal-sized masks survive.
            if (!e.Occlusion.HasTargets) return;
            for (int j = 0; j < bodies.Count; j++)
            {
                var other = bodies[j];
                if (other.Body == null || other.ScaledTransform == null ||
                    !other.ScaledTransform.gameObject.activeInHierarchy) continue;
                e.Occlusion.AddBlocker(j, (Vector3)((other.Body.position - camLocal) * 0.001),
                    (float)(other.Radius * 0.001));
            }
        }

        private static float FlatRadius(PlanetView pv,List<FlatCloudLayer> layers)
        {
            float radius = 0;
            if (layers != null)
                foreach (FlatCloudLayer layer in layers) radius = Mathf.Max(radius,layer.OuterRadiusKm(pv.RadiusKm));
            return radius;
        }

        private enum ScaledMaterial { Other, Mirage, MirageGasGiant }
        private static readonly int Oblateness = Shader.PropertyToID("_Oblateness");

        private static ScaledMaterial ClassifyScaledMaterial(Material material)
        {
            Shader shader = material != null ? material.shader : null;
            switch (shader != null ? shader.name : null)
            {
                case "Mirage/Scaled": return ScaledMaterial.Mirage;
                case "Mirage/ScaledGasGiant":
                case "Mirage/ScaledGasGiantSimple": return ScaledMaterial.MirageGasGiant;
                default: return ScaledMaterial.Other;
            }
        }

        private static void BindScaledShape(PlanetView view, Material material, ScaledMaterial kind)
        {
            if (kind != ScaledMaterial.MirageGasGiant || !material.HasProperty(Oblateness)) return;
            view.AtmosphereFrame = SpheroidFrame(material, view.WorldToBody);
        }

        private static Matrix4x4 SpheroidFrame(Material material, Matrix4x4 rotation)
        {
            float polar = 1f - Mathf.Clamp(material.GetFloat(Oblateness), 0f, 0.25f);
            if (polar == 1) return Matrix4x4.identity;
            var stretch = Matrix4x4.Scale(new Vector3(polar, 1f, polar));
            return rotation.transpose * stretch * rotation;
        }

        // The local lens can see a gas giant drawn by the scaled camera.
        // Resolve its current material only for geometrically plausible transits.
        internal static Matrix4x4 LensFrame(BodyBinding body)
        {
            var renderer = body.ScaledRenderer;
            if (renderer == null) return Matrix4x4.identity;
            var surface = renderer.sharedMaterial;
            return surface != null && surface.HasProperty(Oblateness) && ClassifyScaledMaterial(surface) == ScaledMaterial.MirageGasGiant
                ? SpheroidFrame(surface, BodyRotation(body)) : Matrix4x4.identity;
        }

        private static bool UsesMirageScaledSurface(Renderer renderer, Camera cam, ScaledMaterial kind)
        {
            if (kind == ScaledMaterial.Other || renderer == null || !renderer.enabled) return false;
            GameObject surface = renderer.gameObject;
            return surface.activeInHierarchy && (cam.cullingMask & (1 << surface.layer)) != 0;
        }

        private static void CollectLocal(RenderContext rc, Entry e)
        {
            if (!ReAtmoScene.LocalPassActive) return;
            BodyBinding b = rc.Frame.MainBinding;
            if (b == null || (b.Config == null && b.AuroraOnly == null) || b.Body == null) return;

            PlanetAssets a = b.AuroraOnly ?? PlanetAssetCache.Get(b.Name, b.Radius, b.AtmosphereHeight);
            if (a == null) return;

            PlanetView pv = Rent(e, a);
            pv.Luts = a.LutsReady ? a.Luts : null;
            SetBodyPosition(pv, b.Body, rc.Frame.LocalPosition);
            pv.FlightView = true;
            SetBodySun(pv, b.Body);
            pv.WorldToBody = BodyRotation(b);
            pv.Time = rc.Frame.UniversalTime;
            pv.UnitsToKm = 0.001f;
            pv.UseDepth = true;
            var farCamera = ReAtmoScene.FarCamera;
            if (farCamera != null)
            {
                float split = farCamera.nearClipPlane * pv.UnitsToKm;
                if (rc.Kind == CameraKind.LocalFar) pv.TrailNearClipKm = split;
                else pv.TrailFarClipKm = split;
            }
            var atmosphere = FeatureRegistry.Get<Atmosphere.AtmosphereFeature>();
            if (atmosphere != null && atmosphere.IsRunning)
                atmosphere.Lighting.Apply(pv,b.Body,rc.Frame.LocalPosition,atmosphere.ReflectedLightGain,atmosphere.EclipseLighting);
            var env = FeatureRegistry.Get<EnvironmentFeature>();
            if (env != null && env.IsRunning && b.AuroraOnly == null)
            {
                try
                {
                    env.Populate(pv, b.Body, a, rc.Frame.WorldPosition, rc.Camera);
                }
                catch (System.Exception ex) { env.Faulted=true; Log.Exception("environment",ex); }
            }
            FeatureRegistry.Get<CryogenicEffects>()?.AddVents(pv,b.Body,rc.Frame.WorldPosition);
            // When the local scene is split across two cameras, the far one handles the sky and everything
            // without local geometry; the near one only treats what it drew itself.
            pv.ApplyBackground = rc.Kind == CameraKind.LocalFar || !ReAtmoScene.FarCameraActive;
            CollectVolumes(rc, pv, a);
            // Select after the current camera's ready cloud decks have been assigned.
            if (env != null && env.IsRunning && env.Blasts.Active &&
                (pv.BlastRefraction || (pv.CloudShocks && pv.Volumes.Count != 0)))
            {
                try { env.Blasts.CloudFront(pv, rc, b.Body); }
                catch (System.Exception ex) { env.Faulted=true; Log.Exception("pressure front", ex); }
            }
            if (b.Body.pqsController == null || a.NeedsScaledMap)
            {
                Renderer renderer = b.ScaledRenderer;
                Material surface = renderer != null ? renderer.sharedMaterial : null;
                BindScaledShape(pv, surface, ClassifyScaledMaterial(surface));
                a.BindScaledMap(renderer, surface);
            }
            AddCloudShells(pv, a);
            cities.Collect(pv,b);
            e.Views.Add(pv);
        }

        // Map and tracking cameras use the full set of flat proxy layers.
        // A scaled flight camera still follows the normal altitude transition.
        private static void CollectVolumes(RenderContext rc, PlanetView pv, PlanetAssets a)
        {
            if (ReAtmoScene.MapActive) return;
            var volume = FeatureRegistry.Get<VolumeCloudFeature>();
            var flat = FeatureRegistry.Get<FlatCloudFeature>();
            float altitudeKm = (float)(rc.Frame.CameraAltitude * 0.001);
            bool hasVolumes = a.VolumeLayers.Count != 0;
            float blend = flat.CanDraw ? CloudStepPlan.OrbitalVolumeWeight(altitudeKm, pv.RadiusKm) : 1f;
            if (hasVolumes && blend > 0 && volume != null && volume.IsRunning)
            {
                a.LastVolumeRequest = Time.frameCount;
                bool ready = volume.CanDraw;
                foreach (var layer in a.VolumeLayers) ready &= layer.CoverageReady;
                if (ready)
                {
                    pv.VolumeWeight = blend;
                    pv.FadeVolumeProxies = blend < 1f;
                    pv.Volumes.AddRange(a.VolumeLayers);
                    foreach (var layer in a.VolumeLayers) pv.SunOccluders.Add(layer.Flat);
                }
            }
        }

        private static void AddCloudShells(PlanetView pv, PlanetAssets a)
        {
            bool proxy = pv.Volumes.Count == 0;
            AddFlatLayers(pv, proxy || pv.FadeVolumeProxies ? a.MenuLayers : a.FlatLayers, proxy);
        }

        private static void AddFlatLayers(PlanetView pv, List<FlatCloudLayer> layers, bool addProxyOccluders = true)
        {
            if (!FeatureRegistry.Get<FlatCloudFeature>().CanDraw) return;
            foreach (var layer in layers)
            {
                if (!layer.HasCoverage) continue;
                pv.Clouds.Add(layer);
                if (addProxyOccluders || !layer.VolumeProxy) pv.SunOccluders.Add(layer);
            }
        }

        /// <param name="camLocal">Camera position in the local (unscaled) world, metres.</param>
        private static void SetBodyPosition(PlanetView pv, CelestialBody body, Vector3d camLocal)
        {
            Vector3d rel = camLocal - body.position;
            pv.CameraPosKm = new Vector3((float)(rel.x / 1000.0), (float)(rel.y / 1000.0), (float)(rel.z / 1000.0));
        }

        private static void SetBodySun(PlanetView pv, CelestialBody body)
        {
            Sun sun = Sun.Instance;
            if (sun != null && sun.sun != null && sun.sun != body)
            {
                Vector3d offset = sun.sun.position - body.position;
                double distance = offset.magnitude;
                Vector3d toSun = distance > 1 ? offset / distance : offset.normalized;
                pv.SunDir = new Vector3((float)toSun.x, (float)toSun.y, (float)toSun.z);
                if (distance > sun.sun.Radius) pv.GloryFallbackDiscRadius = (float)(sun.sun.Radius / distance);
            }
            else pv.SunDir = Vector3.up;
        }

        private static Matrix4x4 BodyRotation(BodyBinding b) => b.ScaledTransform != null
            ? Matrix4x4.Rotate(Quaternion.Inverse(b.ScaledTransform.rotation))
            : Matrix4x4.identity;
    }
}
