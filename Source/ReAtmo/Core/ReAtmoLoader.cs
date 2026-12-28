using System;
using ReAtmo.Atmosphere;
using ReAtmo.Clouds;
using ReAtmo.Compat;
using ReAtmo.Flares;
using ReAtmo.Config;
#if DEBUG
using ReAtmo.Diagnostics;
#endif
using ReAtmo.Rendering;
using ReAtmo.Settings;
using ReAtmo.UI;
using UnityEngine;

namespace ReAtmo
{
    /// <summary>
    /// Created once when the game starts and kept for the whole session. Performs one-time setup the first
    /// time a supported scene asks for it (the main menu, by which point configs and bodies exist).
    /// </summary>
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public sealed class ReAtmoLoader : MonoBehaviour
    {
        public static ReAtmoLoader Instance { get; private set; }

        /// <summary>True once setup has completed and ReAtmo is allowed to run.</summary>
        public static bool Ready { get; private set; }

        /// <summary>Set when ReAtmo must stay off; the text says why.</summary>
        public static string DisabledReason { get; private set; }

        public static BoolSetting MasterEnabled { get; private set; }

        private static bool initialized;
        private bool conflictDialogShown;

        private void Awake()
        {
            if (Instance != null)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            DontDestroyOnLoad(gameObject);

            PlatformCaps.Detect();
            Log.Info("version " + BuildInfo.Version + (BuildInfo.IsDebug ? " (debug)" : "") + " | " + PlatformCaps.Summary);
        }

        /// <summary>Runs one-time setup if needed. Returns whether ReAtmo may run.</summary>
        public static bool EnsureInitialized()
        {
            if (initialized) return Ready;
            initialized = true;

            try
            {
                ConflictDetector.Scan();
                if (ConflictDetector.Detected.Count > 0)
                    Log.Info("recognised mods: " + string.Join(", ", ConflictDetector.Detected.ToArray()));

                if (ConflictDetector.Conflicts.Count > 0)
                {
                    DisabledReason = string.Join(", ", ConflictDetector.Conflicts.ToArray());
                    Log.Warn("disabled: incompatible mods are installed: " + DisabledReason);
                    return false;
                }

                if (ConflictDetector.Has("TUFX")) Log.Warn(Loc.T("compat_tufx"));
                foreach (var item in ConflictDetector.Overlaps)
                    Log.Warn(Loc.T("compat_overlap") + " " + item.Key + " / " + Loc.T(item.Value));
                foreach (var item in ConflictDetector.Delegated)
                    Log.Info(Loc.T(item.Value) + " -> " + item.Key);

                SettingsStore.Load();
                UI.Loc.LoadLanguage();
#if DEBUG
                DevConfig.Load();
#endif

                MasterEnabled = SettingsRegistry.CreateGroup("core").Bool("enabled", true);

                ShaderLibrary.Load();
                ShaderLibrary.Reloaded += FeatureRegistry.ShadersReloaded;

                ConfigDatabase.Load(false);
                ConfigDatabase.ActiveConfigsChanged += OnConfigsChanged;

                FeatureRegistry.Register(new FlatCloudFeature());
                FeatureRegistry.Register(new VolumeCloudFeature());
                FeatureRegistry.Register(new EnvironmentFeature());
                FeatureRegistry.Register(new CryogenicEffects());
                FeatureRegistry.Register(new AtmosphereFeature());
                FeatureRegistry.Register(new VesselReflections());
                FeatureRegistry.Register(new SunFlareFeature());
#if DEBUG
                FeatureRegistry.Register(new DepthProbeFeature());
#endif

                if (Instance != null)
                {
                    if (Instance.GetComponent<SettingsWindow>() == null) Instance.gameObject.AddComponent<SettingsWindow>();
                    // The button is a convenience; failing to add it must not take rendering down with it.
                    try { AppButton.Init(Instance.gameObject); }
                    catch (Exception e) { Log.Exception("application bar button", e); }
                }

                Ready = true;
                Log.Info("initialised");
            }
            catch (Exception e)
            {
                DisabledReason = "initialisation failed: " + e.Message;
                Log.Exception("initialisation", e);
                Ready = false;
            }
            return Ready;
        }

        private static void OnConfigsChanged()
        {
            // Anything built from the old configs is stale: per-body render data and what was hidden of the stock visuals.
            PlanetAssetCache.Clear();
            SunFlareStyles.Clear();
            StockSuppressor.RestoreAll();
            BodyRegistry.Rebind();
        }

        /// <summary>One main-menu warning per launch. Routine handoffs stay in the overview.</summary>
        public void ShowConflictDialogOnce()
        {
            bool blocked = ConflictDetector.Conflicts.Count != 0;
            bool tufx = ConflictDetector.Has("TUFX");
            if (conflictDialogShown || (!blocked && (!Ready || (!tufx && ConflictDetector.Overlaps.Count == 0)))) return;
            string message = blocked ? Loc.T("conflict_msg") + "\n\n" + DisabledReason
                                     : (tufx ? Loc.T("compat_tufx") : "");
            if (!blocked && ConflictDetector.Overlaps.Count != 0)
            {
                if (tufx) message += "\n\n";
                message += Loc.T("compat_overlap") + "\n" +
                    string.Join(", ", ConflictDetector.Overlaps.ConvertAll(o => o.Key).ToArray());
            }
            conflictDialogShown = true;
            PopupDialog.SpawnPopupDialog(
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                "ReAtmoConflict",
                blocked ? Loc.T("conflict_title") : "ReAtmo",
                message,
                "OK", true, HighLogic.UISkin);
        }

        private void OnApplicationQuit()
        {
            PlanetAssetCache.Clear();
            SettingsStore.SaveIfDirty();
        }
    }
}
