using System.Collections.Generic;
using ReAtmo.Atmosphere;
#if DEBUG
using ReAtmo.Diagnostics;
using ReAtmo.Importers;
#endif
using ReAtmo.Rendering;
using ReAtmo.Settings;
using ReAtmo.Flares;
using UnityEngine;

namespace ReAtmo
{
    /// <summary>
    /// One instance per scene. Finds the game's cameras, attaches hooks, drives per-frame feature updates,
    /// and puts everything back when the scene ends.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.EveryScene, false)]
    public sealed class ReAtmoScene : MonoBehaviour
    {
        public static ReAtmoScene Instance { get; private set; }

        /// <summary>True while a supported scene is running and ReAtmo is switched on.</summary>
        public static bool Active { get; private set; }

#if DEBUG
        public DiagRunner Diagnostics { get; private set; }
        private static bool autoImported;
#endif

        private readonly List<CameraHook> hooks = new List<CameraHook>();
        private Camera[] scannedCameras = System.Array.Empty<Camera>();
        private float nextScan;
        private bool running;

        private static bool IsSupported(GameScenes scene)
        {
            return scene == GameScenes.MAINMENU || scene == GameScenes.SPACECENTER
                || scene == GameScenes.FLIGHT || scene == GameScenes.TRACKSTATION;
        }

        private void Start()
        {
            if (!IsSupported(HighLogic.LoadedScene))
            {
                Destroy(this);
                return;
            }
            bool ready = ReAtmoLoader.EnsureInitialized();
            if (HighLogic.LoadedScene == GameScenes.MAINMENU && ReAtmoLoader.Instance != null)
                ReAtmoLoader.Instance.ShowConflictDialogOnce();
            if (!ready)
            {
                Destroy(this);
                return;
            }

            Instance = this;
            running = true;

#if DEBUG
            // Convert every configured source once per session.
            if (DevConfig.AutoImport && !autoImported)
            {
                autoImported = true;
                ImportRunner.Scan();
                foreach (ImportSource src in ImportRunner.Sources)
                {
                    ImportRunner.Import(src, false);
                    ImportRunner.Import(src, true);
                }
            }
#endif

            BodyRegistry.Rebind();
            FeatureRegistry.CreateAll();
#if DEBUG
            Diagnostics = gameObject.AddComponent<DiagRunner>();
#endif
            Log.Info("scene started: " + HighLogic.LoadedScene);
        }

        /// <summary>
        /// True while the local camera is drawing the scene. The body the camera is at is then handled there,
        /// and only the other bodies are left to the scaled-space camera.
        /// </summary>
        internal static Camera LocalCamera { get; private set; }
        internal static Camera FarCamera { get; private set; }
        public static bool LocalPassActive { get; private set; }
        public static bool MapActive { get; private set; }

        /// <summary>True when the game splits the local scene across a near and a far camera.</summary>
        public static bool FarCameraActive { get; private set; }

#if DEBUG
        /// <summary>Temporarily suspend ReAtmo for comparison captures.</summary>
        public static bool ForceOff;
#endif

        private void FixedUpdate()
        {
            if (!running || !Active || !HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || Time.timeScale<=0) return;
            var env = FeatureRegistry.Get<EnvironmentFeature>();
            if (env == null || env.Faulted) return;
            bool nozzle = FeatureRegistry.Get<SunFlareFeature>()?.NeedsEngineSnapshot == true;
            try
            {
                if (env.IsRunning) env.Physics(FlightGlobals.ActiveVessel,nozzle);
                else
                {
                    env.ReleaseFlight();
                    env.UpdateEngines(FlightGlobals.ActiveVessel,nozzle,false);
                }
            }
            catch (System.Exception e) { env.ReleaseFlight(); env.Faulted=true; Log.Exception("environment physics", e); }
        }

        private void OnDisable()
        {
            if (running) FeatureRegistry.Get<EnvironmentFeature>()?.ReleaseFlight();
        }

        private void LateUpdate()
        {
            if (!running) return;
            StockSuppressor.UpdateSun();
            var air = FeatureRegistry.Get<AtmosphereFeature>();
            if (air != null) air.Lighting.UpdateLocal(Active && LocalPassActive && air.CanReplaceSky,
                air.ReflectedLightGain, air.EclipseLighting, air.MoonShadows);
        }

        private void Update()
        {
            if (!running) return;
            Active = ReAtmoLoader.MasterEnabled.Value;
#if DEBUG
            Active &= !ForceOff;
#endif

            if (Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + 0.5f;
                ScanCameras();
            }

            bool map = HighLogic.LoadedScene == GameScenes.TRACKSTATION
                || (MapView.fetch != null && MapView.MapIsEnabled);
            MapActive = map;
            LocalCamera=map ? null : RenderingCamera(CameraKind.Local);
            LocalPassActive = LocalCamera!=null;
            FarCamera = map ? null : RenderingCamera(CameraKind.LocalFar);
            FarCameraActive = FarCamera != null;

            FeatureRegistry.Get<Clouds.VolumeCloudFeature>()?.Trim();
            var flare = FeatureRegistry.Get<SunFlareFeature>();
            FeatureRegistry.Get<EnvironmentFeature>()?.Sync(Active,flare?.NeedsEngineSnapshot == true);
            var reflections = FeatureRegistry.Get<Compat.VesselReflections>();
            try { reflections?.Sync(Active); }
            catch (System.Exception e)
            {
                reflections.Faulted = true;
                reflections.Destroy();
                Log.Exception("vessel reflections", e);
            }
            if (Active) FeatureRegistry.FrameUpdate();

            var atmosphere = FeatureRegistry.Get<AtmosphereFeature>();
            atmosphere?.SyncEntry(Active);
            StockSuppressor.Sync(Active && atmosphere?.CanReplaceSky == true, Active && flare?.CanReplaceFlare == true);
        }

        private Camera RenderingCamera(CameraKind kind)
        {
            for (int i = 0; i < hooks.Count; i++)
            {
                CameraHook h = hooks[i];
                if (h != null && h.Kind == kind && h.Cam != null && h.Cam.isActiveAndEnabled) return h.Cam;
            }
            return null;
        }

        /// <summary>The game creates and replaces cameras at its own pace, so this is polled rather than done once.</summary>
        private void ScanCameras()
        {
            hooks.RemoveAll(h => h == null);

            if (HighLogic.LoadedScene == GameScenes.MAINMENU)
            {
                // The menu backdrop is ordinary scene content drawn by its own camera.
                MenuScene.Refresh();
                Camera menu = MenuScene.Camera;
                if (menu != null && menu.GetComponent<CameraHook>() == null)
                {
                    hooks.Add(CameraHook.Attach(menu, CameraKind.Menu));
                    Log.Info("hooked camera '" + menu.name + "' as " + CameraKind.Menu);
                }
                return;
            }

            int cameraCount = Camera.allCamerasCount;
            if (cameraCount == 0) return;
            if (scannedCameras.Length < cameraCount)
                scannedCameras = new Camera[Mathf.NextPowerOfTwo(cameraCount)];
            int found = Camera.GetAllCameras(scannedCameras);
            for (int i = 0; i < found; i++)
            {
                Camera cam = scannedCameras[i];
                scannedCameras[i] = null;
                if (cam == null) continue;
                CameraKind kind = Classify(cam);
                if (kind != CameraKind.Scaled && kind != CameraKind.Local && kind != CameraKind.LocalFar) continue;
                if (cam.GetComponent<CameraHook>() != null) continue;
                hooks.Add(CameraHook.Attach(cam, kind));
                Log.Info("hooked camera '" + cam.name + "' as " + kind);
            }
        }
        public static CameraKind Classify(Camera cam)
        {
            switch (cam.name)
            {
                case "GalaxyCamera": return CameraKind.Galaxy;
                case "Camera ScaledSpace": return CameraKind.Scaled;
                case "Camera 00": return CameraKind.Local;
                case "Camera 01": return CameraKind.LocalFar;
                case "InternalCamera": return CameraKind.Internal;
                default: return CameraKind.Unknown;
            }
        }

        private void OnDestroy()
        {
            if (!running) return;
            running = false;
            Active = false;
            if (Instance == this) Instance = null;

            foreach (CameraHook h in hooks)
                if (h != null) Destroy(h);
            hooks.Clear();

            FeatureRegistry.DestroyAll();
            StockSuppressor.RestoreAll();
            PlanetAssetCache.Clear(changingScene: true);
            PlanetCollector.Clear();
            MenuScene.Reset();
            LocalCamera=null;
            FarCamera=null;
            LocalPassActive = false;
            MapActive = false;
            FarCameraActive = false;
#if DEBUG
            ForceOff = false;
#endif
            SettingsStore.SaveIfDirty();
        }
    }
}
