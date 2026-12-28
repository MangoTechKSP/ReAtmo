using System.Collections.Generic;
using System.Globalization;
using ReAtmo.Atmosphere;
using ReAtmo.Clouds;
using ReAtmo.Compat;
using ReAtmo.Config;
#if DEBUG
using ReAtmo.Diagnostics;
#endif
using ReAtmo.Importers;
using ReAtmo.Rendering;
using ReAtmo.RenderCore;
using ReAtmo.Settings;
using UnityEngine;

namespace ReAtmo.UI
{
    /// <summary>
    /// The in-game panel. Feature options are generated from what each feature declared, so adding a
    /// feature never requires touching this file.
    /// </summary>
    public sealed class SettingsWindow : MonoBehaviour
    {
        private const int WindowId = 0x52654174;
        private const string LockId = "ReAtmoSettingsWindow";
        private const string FeatureFilterControl = "ReAtmoFeatureFilter";
        private const int DefaultWindowHeight = 620;

        private static bool visible;
        public static bool Visible
        {
            get { return visible; }
            set
            {
                if (visible == value) return;
                visible = value;
                AppButton.SyncState(value);
                if (!value) SettingsStore.SaveIfDirty();
            }
        }

        private Rect rect = new Rect(140f, 90f, 606f, DefaultWindowHeight);
        private int layoutScreenHeight;
        private GUILayoutOption[] compactWindowOptions;
        private int tab;
        private bool tunnelPage;
        private string featureFilter = "";
        private readonly FeatureQuery featureQuery = new FeatureQuery();
        private bool textFocused;
        private Vector2 scroll;
        private bool uiHidden;
        private bool locked;
        private GUIStyle headerStyle;
        private GUIStyle dimStyle;

        private static readonly string[] TabKeys = {
            "tab_overview", "tab_features", "tab_profiles", "tab_import"
#if DEBUG
            , "tab_debug"
#endif
        };

        private void Awake()
        {
            GameEvents.onHideUI.Add(OnHideUI);
            GameEvents.onShowUI.Add(OnShowUI);
        }

        private void OnDestroy()
        {
            GameEvents.onHideUI.Remove(OnHideUI);
            GameEvents.onShowUI.Remove(OnShowUI);
            SetTunnelPage(false);
            SetLock(false);
        }

        private void OnHideUI() { uiHidden = true; }
        private void OnShowUI() { uiHidden = false; }

        // ------------------------------------------------------------------ hotkeys

        private const string AltF9Key = "core.hotkeyAltF9";
        private const string SecondKey = "core.hotkey";
        private static readonly Hotkey DefaultSecond = new Hotkey { Key = KeyCode.F8, Ctrl = true };

        private bool hotkeysLoaded;
        private bool altF9;
        private Hotkey second;
        private string secondName;
        private void SetSecond(Hotkey binding)
        {
            second = binding;
            secondName = binding.ToString();
        }
        private bool capturing;

        private void LoadHotkeys()
        {
            hotkeysLoaded = true;
            altF9 = SettingsStore.GetBool(AltF9Key, true);
            SetSecond(Hotkey.Parse(SettingsStore.GetString(SecondKey, null), DefaultSecond));
        }

        private void Update()
        {
            if (!ReAtmoLoader.Ready) return;
            if (!hotkeysLoaded) LoadHotkeys();
            if (!Visible || uiHidden || tab != 1)
            {
                textFocused = false;
                SetTunnelPage(false);
            }
            if (capturing || textFocused) return;

            // Hotkeys work in every scene, including the main menu where there is no application bar.
            // Alt+F9 is the original binding; the second one exists because Alt+F9 is also used by other software.
            bool toggle = altF9 && Input.GetKeyDown(KeyCode.F9) && Hotkey.AltHeld && !Hotkey.CtrlHeld && !Hotkey.ShiftHeld;
            if (second.Pressed()) toggle = true;
            if (toggle) Visible = !Visible;
            if (!Visible) SetTunnelPage(false);
        }

        /// <summary>While rebinding, the next key press (with whatever modifiers are held) becomes the second hotkey.</summary>
        private void CaptureHotkey()
        {
            Event e = Event.current;
            if (e == null || e.type != EventType.KeyDown || e.keyCode == KeyCode.None || Hotkey.IsModifier(e.keyCode)) return;

            if (e.keyCode != KeyCode.Escape)
            {
                SetSecond(new Hotkey { Key = e.keyCode, Ctrl = e.control, Alt = e.alt, Shift = e.shift });
                SettingsStore.SetString(SecondKey, secondName);
            }
            capturing = false;
            e.Use();
        }

        private void DrawHotkeys()
        {
            GUILayout.Label(Loc.T("ov_hotkeys"), headerStyle);
            GUILayout.BeginHorizontal();
            bool wanted = GUILayout.Toggle(altF9, " Alt+F9");
            GUILayout.FlexibleSpace();
            if (ResetButton.Draw(!wanted)) wanted = true;
            GUILayout.EndHorizontal();
            if (wanted != altF9)
            {
                altF9 = wanted;
                SettingsStore.SetBool(AltF9Key, altF9);
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label(Loc.T("ov_hotkey_second"), GUILayout.Width(150f));
            GUILayout.Label(capturing ? Loc.T("ov_hotkey_press") : secondName, GUILayout.Width(170f));
            if (GUILayout.Button(capturing ? Loc.T("ov_hotkey_cancel") : Loc.T("ov_hotkey_change"), GUILayout.Width(90f))) capturing = !capturing;
            GUILayout.FlexibleSpace();
            if (ResetButton.Draw(capturing || second.Key != DefaultSecond.Key || second.Ctrl != DefaultSecond.Ctrl || second.Alt || second.Shift))
            {
                capturing = false;
                SetSecond(DefaultSecond);
                SettingsStore.Remove(SecondKey);
            }
            GUILayout.EndHorizontal();
            GUILayout.Label(Loc.T("ov_hotkey_hint"), dimStyle);
        }

        private void OnGUI()
        {
            if (!Visible || uiHidden || !ReAtmoLoader.Ready)
            {
                capturing = false;
                ReleaseTextFocus();
                SetTunnelPage(false);
                SetLock(false);
                return;
            }
            if (!hotkeysLoaded) LoadHotkeys();
            if (capturing) CaptureHotkey();

            GUI.skin = HighLogic.Skin;
            if (headerStyle == null)
            {
                headerStyle = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold };
                headerStyle.normal.textColor = new Color(0.62f, 0.85f, 1f);
                dimStyle = new GUIStyle(GUI.skin.label) { wordWrap = true };
                dimStyle.normal.textColor = new Color(0.75f, 0.75f, 0.75f);
            }

            int screenHeight = Screen.height;
            if (Event.current.type == EventType.Layout && layoutScreenHeight != screenHeight)
            {
                layoutScreenHeight = screenHeight;
                compactWindowOptions = screenHeight < DefaultWindowHeight
                    ? new[] { GUILayout.Height(screenHeight) }
                    : null;
            }

            rect.y = Mathf.Clamp(rect.y, 0f, Mathf.Max(0f, screenHeight - rect.height));
            rect = GUILayout.Window(WindowId, rect, DrawWindow, "ReAtmo " + BuildInfo.Version, compactWindowOptions);
            rect.x = Mathf.Clamp(rect.x, 40f - rect.width, Screen.width - 40f);
            rect.y = Mathf.Clamp(rect.y, 0f, Mathf.Max(0f, screenHeight - rect.height));

            if (!Visible)
            {
                ReleaseTextFocus();
                SetTunnelPage(false);
            }

            // Block game input while the pointer is over the window or a text input has keyboard focus.
            Vector2 mouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            SetLock(Visible && (textFocused || rect.Contains(mouse)));
        }

        private void SetLock(bool on)
        {
            if (on == locked) return;
            locked = on;
            if (on) InputLockManager.SetControlLock(ControlTypes.ALLBUTCAMERAS | ControlTypes.CAMERACONTROLS, LockId);
            else InputLockManager.RemoveControlLock(LockId);
        }

        private void DrawWindow(int id)
        {
            GUILayout.BeginHorizontal();
            for (int i = 0; i < TabKeys.Length; i++)
            {
                bool selected = tab == i;
                if (GUILayout.Toggle(selected, Loc.T(TabKeys[i]), GUI.skin.button) && !selected)
                {
                    tab = i;
                    scroll = Vector2.zero;
                }
            }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("X", GUILayout.Width(28f))) Visible = false;
            GUILayout.EndHorizontal();

            if (tab == 1) DrawFeatureFilter();
            else
            {
                ReleaseTextFocus();
                SetTunnelPage(false);
            }

            float preferredHeight = tab == 1 ? 512f : 540f;
            // In a short window, leave the tab bar and filter at their normal height.
            scroll = GUILayout.BeginScrollView(scroll, compactWindowOptions != null
                ? GUILayout.MaxHeight(preferredHeight)
                : GUILayout.Height(preferredHeight));
            switch (tab)
            {
                case 0: DrawOverview(); break;
                case 1: DrawFeatures(); break;
                case 2: DrawProfiles(); break;
                case 3: DrawImport(); break;
#if DEBUG
                case 4: DrawDebug(); break;
#endif
            }
            GUILayout.EndScrollView();
            GUI.DragWindow(new Rect(0f, 0f, 10000f, 24f));
        }

        // ------------------------------------------------------------------ overview

        private FlatCloudLayer stormLayer;
        private double stormMinute = double.NaN;
        private string stormReport, stormLanguage;

        // Use the same chart clock and body frame as the cloud renderer. Do
        // not allocate a new planet, change the camera or warp the player's UT.
        private void DrawStorms()
        {
            if (!ReAtmoLoader.MasterEnabled.Value || HighLogic.LoadedScene == GameScenes.MAINMENU) return;
            foreach (var planet in PlanetAssetCache.All)
            {
                if (planet.Body != "Earth") continue;
                foreach (var volume in planet.VolumeLayers)
                {
                    var layer = volume.Flat;
                    if (layer == null || !layer.AnnualWeather || layer.Cirrus) continue;
                    double ut = Planetarium.GetUniversalTime();
                    double minute = System.Math.Floor(ut / 60);
                    string language = Loc.Language;
                    if (stormLayer != layer || stormMinute != minute || stormLanguage != language)
                    {
                        stormReport = StormReport(layer, ut);
                        stormMinute = minute;
                        stormLayer = layer;
                        stormLanguage = language;
                    }
                    GUILayout.Label(Loc.T("ov_storms"), headerStyle);
                    GUILayout.Label(stormReport, dimStyle);
                    GUILayout.Space(8f);
                    return;
                }
            }
            stormLayer = null;
        }

        private static string StormReport(FlatCloudLayer layer, double ut)
        {
            string Position(Vector4 c)
            {
                float lat = Mathf.Asin(Mathf.Clamp(c.y, -1f, 1f)) * Mathf.Rad2Deg;
                float lon = Mathf.Atan2(c.z, c.x) * Mathf.Rad2Deg;
                return Mathf.Abs(lat).ToString("0.0") + (lat < 0 ? "°S  " : "°N  ") +
                       Mathf.Abs(lon).ToString("0.0") + (lon < 0 ? "°W" : "°E");
            }
            double forecast = layer.ForecastTime(ut);
            var text = new System.Text.StringBuilder();
            int count = EarthWeather.CycloneCount(forecast);
            int pacific = EarthWeather.PacificCount(forecast);
            for (int i = 0; i < count; i++)
            {
                var c = EarthWeather.Cyclone(forecast, i, out _);
                if (c.w < 17) continue;
                string label = i < pacific && c.w >= 33 ? "ov_typhoon" : "ov_cyclone";
                text.Append(Loc.T(label)).Append("  ").Append(Position(c)).Append("  ·  ")
                    .Append(Mathf.RoundToInt(c.w)).AppendLine(" m/s");
            }
            if (text.Length == 0) text.AppendLine(Loc.T("ov_quiet"));
            double wait = EarthWeather.NextTyphoon(forecast, out Vector4 next);
            if (layer.NativeAtlas) wait *= layer.YearSeconds / EarthWeather.Year;
            text.Append(Loc.T("ov_next_typhoon", (wait / 3600).ToString("0.0"), Position(next)));
            return text.ToString();
        }

        private void DrawOverview()
        {
            var master = ReAtmoLoader.MasterEnabled;
            GUILayout.BeginHorizontal();
            master.DrawToggle(Loc.T("ov_enabled"));
            GUILayout.FlexibleSpace();
            if (ResetButton.Draw(!master.IsDefault)) master.ResetToDefault();
            GUILayout.EndHorizontal();

            int language = Loc.Selected;
            GUILayout.BeginHorizontal();
            GUILayout.Label(Loc.T("ov_language"), GUILayout.Width(150));
            if (GUILayout.Button("<", GUILayout.Width(28))) language = (language + Loc.Names.Length - 1) % Loc.Names.Length;
            GUILayout.Label(language == 0 ? Loc.T("ov_follow") : Loc.Names[language], GUILayout.Width(185));
            if (GUILayout.Button(">", GUILayout.Width(28))) language = (language + 1) % Loc.Names.Length;
            GUILayout.FlexibleSpace();
            if (ResetButton.Draw(language != 0)) language = 0;
            GUILayout.EndHorizontal();
            Loc.Selected = language;
            GUILayout.Space(8f);

            int current = SettingsRegistry.ActivePreset();
            GUILayout.Label(current < 0 ? Loc.T("ov_preset") + " · " + Loc.T("preset_custom") : Loc.T("ov_preset"), headerStyle);
            GUILayout.BeginHorizontal();
            DrawPresetButton(PresetLevel.Low, "preset_low", current);
            DrawPresetButton(PresetLevel.Medium, "preset_mid", current);
            DrawPresetButton(PresetLevel.High, "preset_high", current);
            DrawPresetButton(PresetLevel.Ultra, "preset_ultra", current);
            if (GUILayout.Button(Loc.T("reset_quality"))) SettingsRegistry.ResetQuality();
            GUILayout.EndHorizontal();
            GUILayout.Label(Loc.T("ov_preset_hint"), dimStyle);
            GUILayout.Space(8f);

            string localWeather = FeatureRegistry.Get<EnvironmentFeature>()?.CurrentWeather;
            if (localWeather != null) GUILayout.Label(Loc.T("ov_weather") + " · " + Loc.T(localWeather), headerStyle);
            DrawStorms();
            DrawHotkeys();
            GUILayout.Space(8f);

            GUILayout.Label(Loc.T("ov_status"), headerStyle);
            GUILayout.Label(Loc.T(ShaderLibrary.Loaded ? "status_shader_ready" : "status_shader_unavailable"), dimStyle);
            if (ShaderLibrary.Loaded && ShaderLibrary.UnsupportedCount > 0)
                GUILayout.Label(Loc.T("status_shader_unsupported") + " (" + ShaderLibrary.UnsupportedCount + ")", dimStyle);
            GUILayout.Label(Loc.T("ov_platform") + ": " + PlatformCaps.Api + " · " +
                Loc.T(PlatformCaps.ComputeShaders ? "status_compute_on" : "status_compute_off"), dimStyle);
            var atmosphere = FeatureRegistry.Get<AtmosphereFeature>();
            if (atmosphere != null)
                GUILayout.Label(Loc.T("ov_workBudget") + " " + atmosphere.WorkBudget + "%", dimStyle);
            var clouds = FeatureRegistry.Get<VolumeCloudFeature>();
            if (clouds != null && clouds.TryGetBudgetStatus(out VolumeCloudFeature.BudgetStatus status))
            {
                GUILayout.Label(Loc.T("ov_cloud_sampling", status.Divisor, status.ViewSteps, status.LightSteps), dimStyle);
                if (status.FrameMs > 0)
                    GUILayout.Label(Loc.T("ov_cloud_feedback", status.TargetFps, status.FrameMs.ToString("0.0")), dimStyle);
            }
            GUILayout.Label(Loc.T("ov_mods") + ": "
                + (ConflictDetector.Detected.Count > 0 ? string.Join(", ", ConflictDetector.Detected) : Loc.T("none")), dimStyle);

            if (ConflictDetector.Has("TUFX")) GUILayout.Label(Loc.T("compat_tufx"), dimStyle);
            if (ConflictDetector.Overlaps.Count != 0) GUILayout.Label(Loc.T("compat_overlap"), dimStyle);
            foreach (var item in ConflictDetector.Overlaps)
                GUILayout.Label(item.Key + " / " + Loc.T(item.Value), dimStyle);
            foreach (var item in ConflictDetector.Delegated)
                GUILayout.Label(Loc.T(item.Value) + " → " + item.Key, dimStyle);

            int configured = 0;
            foreach (BodyBinding b in BodyRegistry.All) if (b.Config != null) configured++;
            GUILayout.Label(Loc.T("ov_bodies") + ": " + configured + " / " + BodyRegistry.All.Count, dimStyle);

            foreach (RenderFeature f in FeatureRegistry.All)
                if (f.Faulted) GUILayout.Label(Loc.T("ov_faulted") + ": " + f.Id, dimStyle);

            if (ConfigDatabase.Problems.Count > 0)
            {
                GUILayout.Space(6f);
                GUILayout.Label(Loc.T("ov_problems") + " (" + ConfigDatabase.Problems.Count + ")", headerStyle);
                foreach (string p in ConfigDatabase.Problems) GUILayout.Label(p, dimStyle);
            }
        }

        private void DrawPresetButton(PresetLevel level, string key, int current)
        {
            bool selected = current == (int)level;
            if (GUILayout.Toggle(selected, Loc.T(key), GUI.skin.button) && !selected)
                SettingsRegistry.ApplyPreset(level);
        }

        // ------------------------------------------------------------------ features

        private void DrawFeatureFilter()
        {
            Event e = Event.current;
            // Every event using this layout must draw the same controls.
            if (e.type == EventType.Layout && featureQuery.Set(featureFilter))
                scroll = Vector2.zero;
            if (GUI.GetNameOfFocusedControl() == FeatureFilterControl &&
                e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                ReleaseTextFocus();
                e.Use();
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label(Loc.T("features_filter"), headerStyle);
            GUI.SetNextControlName(FeatureFilterControl);
            featureFilter = GUILayout.TextField(featureFilter, GUILayout.ExpandWidth(true));
            GUILayout.EndHorizontal();
        }

        private static bool EditingSetting()
        {
            string name = GUI.GetNameOfFocusedControl();
            return name == FeatureFilterControl || (name != null && name.StartsWith(NumericField.Prefix, System.StringComparison.Ordinal));
        }

        private void ReleaseTextFocus()
        {
            if (EditingSetting()) GUI.FocusControl(null);
            textFocused = false;
        }

        private void SetTunnelPage(bool shown)
        {
            if (tunnelPage && !shown) FeatureRegistry.Get<EnvironmentFeature>()?.ClosePanel();
            tunnelPage = shown;
        }

        private sealed class FeatureQuery
        {
            private string text = "";
            private string[] terms = System.Array.Empty<string>();
            private readonly Dictionary<string, bool> matches = new Dictionary<string, bool>();

            public bool Active => terms.Length != 0;

            public bool Set(string input)
            {
                string query = input.Trim();
                if (query == text) return false;
                text = query;
                terms = query.Split((char[])null, System.StringSplitOptions.RemoveEmptyEntries);
                matches.Clear();
                return true;
            }

            public bool Matches(string label)
            {
                if (matches.TryGetValue(label, out bool match)) return match;
                var compare = CultureInfo.InvariantCulture.CompareInfo;
                match = true;
                foreach (string word in terms)
                    if (compare.IndexOf(label, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) < 0)
                    {
                        match = false;
                        break;
                    }
                matches[label] = match;
                return match;
            }
        }

        private void DrawFeatures()
        {
            bool filtering = featureQuery.Active;
            bool any = false, showTunnel = false;
            foreach (SettingsGroup group in SettingsRegistry.Groups)
            {
                if (group.Id == "core") continue;
                string title = Loc.T(group.TitleKey);
                bool wholeGroup = !filtering || featureQuery.Matches(title);
                bool environment = group.Id == "environment";
                bool tunnel = environment && (wholeGroup ||
                    featureQuery.Matches(Loc.T("tunnel_open")) || featureQuery.Matches(Loc.T("tunnel_close")));
                bool header = wholeGroup || tunnel;
                if (header) GUILayout.Label(title, headerStyle);

                foreach (SettingDef def in group.Items)
                {
                    if (!wholeGroup && !featureQuery.Matches(Loc.T(def.TitleKey))) continue;
                    if (!header)
                    {
                        GUILayout.Label(title, headerStyle);
                        header = true;
                    }
                    def.DrawRow();
                }

                if (header && group.Id == "clouds.volume")
                {
                    var clouds = FeatureRegistry.Get<VolumeCloudFeature>();
                    if (clouds != null && clouds.TryGetBudgetStatus(out var status))
                    {
                        GUILayout.Label(Loc.T("ov_cloud_sampling", status.Divisor, status.ViewSteps, status.LightSteps), dimStyle);
                        int cycle=clouds.NativeStatus;
                        if (cycle<0) GUILayout.Label(Loc.T("ov_native_idle"), dimStyle);
                        else if (cycle>0) GUILayout.Label(Loc.T("set_clouds_volume_nativeCycle")+" 1/"+cycle, dimStyle);
                    }
                }

                if (tunnel)
                {
                    showTunnel = true;
                    FeatureRegistry.Get<EnvironmentFeature>()?.Panel();
                }
                if (header)
                {
                    any = true;
                    GUILayout.Space(8f);
                }
            }
            textFocused = EditingSetting();
            SetTunnelPage(showTunnel);
            if (filtering && !any) GUILayout.Label(Loc.T("features_filter_empty"), dimStyle);
        }

        // ------------------------------------------------------------------ profiles

        private readonly ProfileChoices profileChoices = new ProfileChoices();

        private sealed class ProfileChoices
        {
            private readonly List<string> global = new List<string>();
            private readonly Dictionary<string, List<string>> bodies = new Dictionary<string, List<string>>();
            private int generation;

            public List<string> Refresh()
            {
                IList<string> names = ConfigDatabase.ProfileNames;
                int loaded = ConfigDatabase.ProfileGeneration;
                // ProfileNames is a public mutable list. Detect direct edits as well as config reloads.
                bool changed = loaded != generation || global.Count != names.Count + 1;
                for (int i = 0; !changed && i < names.Count; i++)
                    changed = names[i] != global[i + 1];
                if (changed)
                {
                    generation = loaded;
                    global.Clear();
                    global.Add(ConfigDatabase.Auto);
                    global.AddRange(names);
                    bodies.Clear();
                }
                return global;
            }

            public List<string> ForBody(string name)
            {
                if (name == null) return null;
                if (!bodies.TryGetValue(name, out List<string> options))
                {
                    options = ConfigDatabase.ProfilesFor(name);
                    if (options.Count != 0) options.Insert(0, "");
                    bodies.Add(name, options);
                }
                return options;
            }
        }

        private void DrawProfiles()
        {
            GUILayout.Label(Loc.T("pf_hint"), dimStyle);
            GUILayout.Space(4f);

            var globalOptions = profileChoices.Refresh();
            string global = ConfigDatabase.GlobalProfile;
            string picked = DrawCycler(Loc.T("pf_global"), globalOptions, global, "pf_auto");
            if (picked != global) ConfigDatabase.GlobalProfile = picked;

            GUILayout.Space(8f);
            GUILayout.Label(Loc.T("pf_bodies"), headerStyle);

            foreach (BodyBinding b in BodyRegistry.All)
            {
                List<string> options = profileChoices.ForBody(b.Name);
                if (options == null || options.Count == 0) continue;

                string current = ConfigDatabase.GetBodyOverride(b.Name) ?? "";
                if (!options.Contains(current)) current = "";

                string effective = b.Config != null ? ProfileTitle(b.Config.Profile) : Loc.T("pf_none");
                string choice = DrawCycler(b.Name, options, current, "pf_follow", effective);
                if (choice != current) ConfigDatabase.SetBodyOverride(b.Name, choice.Length == 0 ? null : choice);
            }
        }

        private static string ProfileTitle(string name)
        {
            ProfileInfo p = ConfigDatabase.GetProfile(name);
            return p != null && !string.IsNullOrEmpty(p.Title) ? p.Title : name;
        }

        private static string DrawCycler(string label, List<string> options, string current, string defaultLabelKey, string effective = null)
        {
            int index = Mathf.Max(0, options.IndexOf(current));
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(130f));
            if (GUILayout.Button("<", GUILayout.Width(28f))) index = (index + options.Count - 1) % options.Count;
            string option = options[index];
            string display = option == options[0] ? Loc.T(defaultLabelKey) : ProfileTitle(option);
            if (option == options[0] && effective != null) display += " (" + effective + ")";
            GUILayout.Label(display, GUILayout.Width(250f));
            if (GUILayout.Button(">", GUILayout.Width(28f))) index = (index + 1) % options.Count;
            GUILayout.FlexibleSpace();
            if (ResetButton.Draw(index != 0)) index = 0;
            GUILayout.EndHorizontal();
            return options[index];
        }

        // ------------------------------------------------------------------ import

        private bool importScanned;

        private void DrawImport()
        {
            if (!importScanned)
            {
                importScanned = true;
                ImportRunner.Scan();
            }

            GUILayout.Label(Loc.T("imp_hint"), dimStyle);
            if (GUILayout.Button(Loc.T("imp_rescan"), GUILayout.Width(160f))) ImportRunner.Scan();
            GUILayout.Space(6f);

            if (ImportRunner.Sources.Count == 0) GUILayout.Label(Loc.T("imp_no_sources"), dimStyle);

            foreach (ImportSource src in ImportRunner.Sources)
            {
                string title = src.Name == ImportRunner.InstalledSourceName ? Loc.T("imp_title_installed") : src.Name;
                GUILayout.Label(title, headerStyle);
                GUILayout.Label(Loc.T("imp_source_stats", src.CloudObjects.Count, src.AtmoNodes.Count), dimStyle);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(Loc.T("imp_as_written"))) ImportRunner.Import(src, false);
                if (GUILayout.Button(Loc.T("imp_moved"))) ImportRunner.Import(src, true);
                GUILayout.EndHorizontal();
                GUILayout.Space(6f);
            }

            if (!string.IsNullOrEmpty(ImportRunner.LastSummary))
            {
                GUILayout.Space(4f);
                GUILayout.Label(Loc.T("imp_last"), headerStyle);
                GUILayout.Label(ImportRunner.LastSummary, dimStyle);
                if (!string.IsNullOrEmpty(ImportRunner.LastOutputDir)) GUILayout.Label(ImportRunner.LastOutputDir, dimStyle);
            }
        }

#if DEBUG
        // ------------------------------------------------------------------ debug

        private void DrawDebug()
        {
            ReAtmoScene scene = ReAtmoScene.Instance;

            GUILayout.Label(Loc.T("dbg_diag"), headerStyle);
            GUI.enabled = scene != null && scene.Diagnostics != null && !DiagRunner.Running;
            if (GUILayout.Button(DiagRunner.Running ? Loc.T("dbg_running") : Loc.T("dbg_run")) && scene != null)
                scene.Diagnostics.RunManual();
            GUI.enabled = true;
            if (!string.IsNullOrEmpty(DiagRunner.LastOutput)) GUILayout.Label(DiagRunner.LastOutput, dimStyle);

            GUILayout.Space(8f);
            GUILayout.Label(Loc.T("dbg_reload"), headerStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Loc.T("dbg_reload_shaders"))) ShaderLibrary.Load();
            if (GUILayout.Button(Loc.T("dbg_reload_configs"))) ConfigDatabase.Load(true);
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);
            GUILayout.Label(Loc.T("dbg_stock"), headerStyle);
            GUILayout.BeginHorizontal();
            StockSuppressor.KeepStock = GUILayout.Toggle(StockSuppressor.KeepStock, " " + Loc.T("dbg_keep_stock"));
            GUILayout.FlexibleSpace();
            if (ResetButton.Draw(StockSuppressor.KeepStock)) StockSuppressor.KeepStock = false;
            GUILayout.EndHorizontal();
        }
#endif
    }
}
