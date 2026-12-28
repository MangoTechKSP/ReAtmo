using System;
using System.Globalization;
using System.IO;
using ReAtmo.Compat;
using ReAtmo.RenderCore;
using ReAtmo.Rendering;
using ReAtmo.Settings;
using UnityEngine;

namespace ReAtmo
{
    /// <summary>Read-only flight signal. Only a live plasma trail counts.</summary>
    public static class EntryWake
    {
        static int lastFrame = -100;
        static Vessel vessel;
        static bool live;
        internal static float SkinK;
#if DEBUG
        internal static float Area, Length, Bluntness;
        internal static int Sparks;
#endif
        internal static bool Fresh => Time.frameCount-lastFrame<=1 && vessel!=null &&
            FlightGlobals.ActiveVessel==vessel && ReAtmoScene.LocalPassActive;
        public static bool Active => live && Fresh && !EntryControls.Preview &&
            EntryControls.Current.Enabled && EntryControls.Current.Plasma;
        internal static void Record(PlanetView view)
        {
            lastFrame=Time.frameCount;
            vessel=FlightGlobals.ActiveVessel;
#if DEBUG
            Length=view.PlasmaLength;
            Area=view.PlasmaArea;
            Sparks=view.PlasmaSparkCount;
            Bluntness=view.PlasmaBluntness;
#endif
            SkinK=view.PlasmaSkinK;
            live=!view.PlasmaPreview && view.PlasmaLength>0 && view.PlasmaCenter.w>0;
        }
        internal static void Clear() { lastFrame=-100; live=false; vessel=null; }
    }

    // Flight settings are shared by all builds. Only Debug can substitute a simulated entry.
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    internal sealed class EntryControls : MonoBehaviour
    {
        const string Lock = "ReAtmo.EntryControls";
        const string Node = "REATMO_ENTRY_LOOK";
        static string FileName => Path.Combine(Paths.PluginData, "entry-look.cfg");
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        internal static EntryLook Current { get; private set; } = new EntryLook();
#if DEBUG
        static Vessel target;
        static float angle = 35, slip, swingUntil;
        static bool tailFirst;
        internal static bool Preview => target != null && target == FlightGlobals.ActiveVessel && CanPreview(target);
#else
        internal const bool Preview = false;
#endif

        static bool Conflict => ConflictDetector.Has("Emberwake") || ConflictDetector.Has("Firefly");
        static bool Ready => ReAtmoScene.Active && !Conflict &&
            FeatureRegistry.Get<EnvironmentFeature>()?.IsRunning == true &&
            FeatureRegistry.Get<Atmosphere.AtmosphereFeature>()?.CanReplaceSky == true &&
            SettingsStore.GetBool("environment.reentryPlasma", true);

#if DEBUG
        static bool CanPreview(Vessel v) => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready &&
            v != null && v.loaded && !v.packed && !v.isEVA && v.ReferenceTransform != null &&
            CameraManager.Instance != null && CameraManager.Instance.currentCameraMode == CameraManager.CameraMode.Flight &&
            !(MapView.fetch != null && MapView.MapIsEnabled) && Current.Enabled && Ready;

        internal static Vector3 PreviewWind(Vessel craft)
        {
            Transform frame = craft != null ? craft.ReferenceTransform : null;
            if (frame == null) return Vector3.forward;
            // KSP control frame has +Y along the nose, +X to starboard and +Z ventral.
            float left = Mathf.Clamp(swingUntil - Time.realtimeSinceStartup, 0, 5);
            float sweep = Mathf.Sin(left * 3.77f) * Mathf.Sin(left * Mathf.PI / 5);
            float pitch = Mathf.Clamp(angle + 12 * sweep, -85, 85) * Mathf.Deg2Rad;
            float yaw = (slip + 9 * sweep) * Mathf.Deg2Rad;
            Vector3 forward = tailFirst ? -frame.up : frame.up;
            return (forward * Mathf.Cos(yaw) + frame.right * Mathf.Sin(yaw)) * Mathf.Cos(pitch)
                + frame.forward * Mathf.Sin(pitch);
        }
#endif

        readonly EntryLook[] slots = new EntryLook[5];
        readonly string[] titles = new string[5];
        Rect window = new Rect(32, 76, 620, 460);
        Vector2 scroll;
        int page;
        bool open, hidden, locked, typing, dirty, failed, recovered;
        float saveAt;
        // F7 follows the main panel until a local override is chosen.
        static readonly EntryLook Defaults = new EntryLook();
        static readonly string[] LanguageNames = { "Auto", "EN", "简中", "繁中", "RU", "JA", "DE", "FR", "ES", "PT", "IT" };
        int language;
        int cachedIndex = -1;
        string cachedLocale;
        readonly System.Collections.Generic.Dictionary<string, string> captions =
            new System.Collections.Generic.Dictionary<string, string>();

        string ResetLabel => Caption("reset_one");
        string Label(string name) => Caption(name);
        string Caption(string name)
        {
            string locale = UI.Loc.Languages[language] ?? UI.Loc.Language;
            if (cachedIndex != language || locale != cachedLocale)
            {
                captions.Clear();
                cachedLocale = locale;
                cachedIndex = language;
            }
            if (captions.TryGetValue(name, out string text)) return text;
            string key = name == "reset_one" ? name : "entry_" + name;
            text = language == 0 ? UI.Loc.T(key) : UI.SettingsLabels.Get(key, locale);
            return captions[name] = text;
        }
#if DEBUG
        bool chinese => (UI.Loc.Languages[language] ?? UI.Loc.Language ?? "")
            .StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        string T(string zh, string en) => chinese ? zh : en;
#endif

        void Awake()
        {
#if DEBUG
            StopPreview();
#endif
            Current = new EntryLook();
            for (int i = 0; i < titles.Length; i++) titles[i] = Label("Look") + " " + (i + 1);
            if (!Read(FileName))
            {
                recovered = Read(FileName + ".bak");
                failed = !recovered && (File.Exists(FileName) || File.Exists(FileName + ".bak"));
            }
        }

        void OnEnable()
        {
            GameEvents.onHideUI.Add(Hide);
            GameEvents.onShowUI.Add(Show);
        }

        void OnDisable()
        {
            EntryWake.Clear();
            GameEvents.onHideUI.Remove(Hide);
            GameEvents.onShowUI.Remove(Show);
#if DEBUG
            StopPreview();
#endif
            SetOpen(false);
        }

        void Hide() { hidden = true; SetLock(false); }
        void Show() { hidden = false; }
#if DEBUG
        static void StopPreview() { target = null; swingUntil = 0; }
#endif
        void SetOpen(bool show)
        {
            open = show;
            if (open) return;
            typing = false;
            SetLock(false);
            Save();
        }

        void SetLock(bool value)
        {
            if (value == locked) return;
            if (value) InputLockManager.SetControlLock(ControlTypes.ALLBUTCAMERAS | ControlTypes.CAMERACONTROLS, Lock);
            else InputLockManager.RemoveControlLock(Lock);
            locked = value;
        }

        void Update()
        {
#if DEBUG
            if (!ReferenceEquals(target, null) && !Preview) StopPreview();
#endif
            if (dirty && Time.realtimeSinceStartup >= saveAt) Save();
            if (!HighLogic.LoadedSceneIsFlight || !ReAtmoLoader.Ready || hidden) return;
            if (Input.GetKeyDown(KeyCode.F7) && !Input.GetKey(KeyCode.LeftAlt) && !Input.GetKey(KeyCode.RightAlt))
            {
                if (Conflict)
                {
                    ScreenMessages.PostScreenMessage(Label("Conflict"), 3f, ScreenMessageStyle.UPPER_CENTER);
                    return;
                }
                SetOpen(!open);
            }
        }

        void OnGUI()
        {
            if (hidden || !HighLogic.LoadedSceneIsFlight || !ReAtmoLoader.Ready || (!open && !Preview))
            {
                SetLock(false);
                return;
            }
            var previous = GUI.skin;
            GUI.skin = HighLogic.Skin;
            try
            {
                Rect area = new Rect((Screen.width - 240) / 2f, 72, 240, 32);
                if (open)
                {
                    window.width = Mathf.Min(455, Screen.width);
                    window.height = Mathf.Min(460, Screen.height);
                    window.x = Mathf.Clamp(window.x, 0, Screen.width - window.width);
                    window.y = Mathf.Clamp(window.y, 0, Screen.height - window.height);
                    window = GUILayout.Window(GetInstanceID(), window, Draw, "ReAtmo   " + Label("Title") + "   F7");
                    area = window;
                }
#if DEBUG
                else if (GUI.Button(area, T("结束再入预览", "Stop entry preview"))) StopPreview();
#endif
                SetLock((open || Preview) && ((open && typing) ||
                    area.Contains(new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y))));
            }
            finally { GUI.skin = previous; }
        }

        void Draw(int id)
        {
            GUILayout.BeginHorizontal();
            Toggle(ref Current.Enabled, Label("Enable"), Defaults.Enabled);
            if (GUILayout.Button(language == 0 ? Label("Auto") : LanguageNames[language], GUILayout.Width(72)))
                language = (language + 1) % UI.Loc.Languages.Length;
            if (ResetButton.Draw(language != 0, ResetLabel)) language = 0;
            if (GUILayout.Button(Label("Hide"), GUILayout.Width(76))) SetOpen(false);
            GUILayout.EndHorizontal();
#if DEBUG
            string firstTab = T("预览", "Preview");
#else
            string firstTab = Label("General");
#endif
            int tab = GUILayout.Toolbar(page, new[] { firstTab, Label("Glow"), Label("Wake"), Label("Sparks"), Label("Looks") });
            if (page != tab) { page = tab; scroll = Vector2.zero; GUI.FocusControl(null); }
            if (!Ready)
                GUILayout.Label(Label("Required"));
#if DEBUG
            else if (!Current.Enabled || !CanPreview(FlightGlobals.ActiveVessel))
                GUILayout.Label(T("预览需要开启特效，并选择已加载飞行器的外部视角。",
                    "For preview, enable effects and use a loaded vessel in external view."));
#endif
            scroll = GUILayout.BeginScrollView(scroll);
#if DEBUG
            if (page == 0) PreviewOptions();
#endif
            if (page < 4) Fields(Current, null, null);
            else Library();
            GUILayout.EndScrollView();
            typing = open && page == 4 && GUI.GetNameOfFocusedControl()?.StartsWith("EntrySlot", StringComparison.Ordinal) == true;
            if (failed) GUILayout.Label(Label("File"));
            else if (recovered) GUILayout.Label(Label("Recovered"));
#if DEBUG
            if (EntryWake.Fresh)
                GUILayout.Label(string.Format(Invariant,T("迎风 {0:0.0} m²  ·  钝度 {1:0%}  ·  尾迹 {2:0} m  ·  火花 {3}",
                    "Face {0:0.0} m²  ·  Bluntness {1:0%}  ·  Trail {2:0} m  ·  Sparks {3}"),
                    EntryWake.Area, EntryWake.Bluntness, EntryWake.Length, EntryWake.Sparks));
            bool old = GUI.enabled;
            GUI.enabled = old && (Preview || CanPreview(FlightGlobals.ActiveVessel));
            if (GUILayout.Button(Preview ? T("结束预览", "Stop preview") : T("开始预览", "Start preview")))
            {
                if (Preview) StopPreview();
                else target = FlightGlobals.ActiveVessel;
            }
            GUI.enabled = old;
#endif
            GUI.DragWindow(new Rect(0, 0, window.width, 25));
        }

#if DEBUG
        void PreviewOptions()
        {
            GUILayout.Label(T("预览仅改变画面，不影响飞行或温度。", "Preview changes visuals only. Flight and heating are unaffected."));
            GUILayout.BeginHorizontal();
            tailFirst = GUILayout.Toolbar(tailFirst ? 1 : 0, chinese ? new[] { "机头朝前", "尾端朝前" } :
                new[] { "Nose first", "Tail first" }) == 1;
            if (ResetButton.Draw(tailFirst, ResetLabel)) tailFirst = false;
            GUILayout.EndHorizontal();
            angle = Slider(T("迎角 °", "Angle of attack °"), angle, -85, 85, 35);
            slip = Slider(T("侧滑 °", "Sideslip °"), slip, -90, 90, 0);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("0°")) angle = slip = 0;
            if (GUILayout.Button("35°")) angle = 35;
            if (GUILayout.Button("75°")) angle = 75;
            if (GUILayout.Button(T("摆动 5 秒", "Sweep 5 s")) && CanPreview(FlightGlobals.ActiveVessel))
            {
                target = FlightGlobals.ActiveVessel;
                swingUntil = Time.realtimeSinceStartup + 5;
            }
            GUILayout.EndHorizontal();
        }
#endif

        void Library()
        {
            GUILayout.Label(Label("PresetHint"));
            int style = GUILayout.Toolbar(-1, new[] { Label("Natural"), Label("Violet"), Label("Ice") });
            if (GUILayout.Button(Label("Reset")))
            {
                Current = new EntryLook { Enabled=Current.Enabled, Threshold=Current.Threshold, KeepStock=Current.KeepStock };
                Changed();
            }
            if (style >= 0)
            {
                Current = new EntryLook { Enabled = Current.Enabled, Quality = Current.Quality, Palette = style,
                    Threshold = Current.Threshold, KeepStock = Current.KeepStock, Geometry = Current.Geometry };
                if (style == 1) { Current.Intensity = 1.55f; Current.Trail = 130; Current.Spread = 1.3f; Current.Rim = 1.7f; }
                if (style == 2) { Current.Trail = 28; Current.Breakup = 0.24f; Current.Width = 0.82f; Current.SparkRate = 0.45f; }
                Changed();
            }
            for (int i = 0; i < slots.Length; i++)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label((i + 1).ToString(), GUILayout.Width(18));
                GUI.SetNextControlName("EntrySlot" + i);
                string title = GUILayout.TextField(titles[i], 32, GUILayout.Width(190));
                if (title != titles[i]) { titles[i] = title; Changed(); }
                if (GUILayout.Button(Label("Save"))) { slots[i] = Current.Copy(); Changed(); Save(); }
                bool old = GUI.enabled;
                GUI.enabled = old && slots[i] != null;
                if (GUILayout.Button(Label("Load")))
                {
                    EntryLook loaded = slots[i].Copy();
                    loaded.Threshold=Current.Threshold;
                    loaded.Enabled=Current.Enabled;
                    loaded.KeepStock=Current.KeepStock;
                    Current=loaded;
                    Changed();
                }
                GUI.enabled = old;
                GUILayout.EndHorizontal();
            }
        }

        void Toggle(ref bool value, string text, bool initial)
        {
            GUILayout.BeginHorizontal();
            bool next = GUILayout.Toggle(value, text);
            GUILayout.FlexibleSpace();
            if (ResetButton.Draw(next != initial, ResetLabel)) next = initial;
            GUILayout.EndHorizontal();
            if (value != next) { value = next; Changed(); }
        }

        float Slider(string label, float value, float min, float max, float initial)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(188));
            float next = GUILayout.HorizontalSlider(value, min, max);
            GUILayout.Label(next.ToString(max > 10 ? "0" : "0.00", Invariant), GUILayout.Width(56));
            if (ResetButton.Draw(next != initial, ResetLabel)) next = initial;
            GUILayout.EndHorizontal();
            return next;
        }

        // Use one definition of each range for both the controls and the file reader.
        void Fields(EntryLook e, ConfigNode read, ConfigNode write)
        {
            bool show = read == null && write == null;
            void Flag(string key, ref bool field, bool initial, string title)
            {
                if (show) Toggle(ref field, title, initial);
                else if (write != null) write.AddValue(key, field.ToString());
                else if (read.HasValue(key)) field = bool.Parse(read.GetValue(key));
            }
            void Range(string key, ref float field, float initial, string title, float min, float max)
            {
                if (show)
                {
                    float next = Slider(title, field, min, max, initial);
                    if (next != field) { field = next; Changed(); }
                }
                else if (write != null) write.AddValue(key, field.ToString("R", Invariant));
                else if (read.HasValue(key))
                {
                    float number = float.Parse(read.GetValue(key), NumberStyles.Float, Invariant);
                    if (float.IsInfinity(number) || float.IsNaN(number)) throw new InvalidDataException(key);
                    field = Mathf.Clamp(number, min, max);
                }
            }
            void Choices(string key, ref int field, int initial, string[] labels)
            {
                if (show)
                {
                    GUILayout.BeginHorizontal();
                    int next = GUILayout.Toolbar(field, labels);
                    if (ResetButton.Draw(next != initial, ResetLabel)) next = initial;
                    GUILayout.EndHorizontal();
                    if (field != next) { field = next; Changed(); }
                }
                else if (write != null) write.AddValue(key, field.ToString(Invariant));
                else if (read.HasValue(key)) field = Mathf.Clamp(int.Parse(read.GetValue(key), Invariant), 0, labels.Length - 1);
            }
            if (!show) Flag("Enabled", ref e.Enabled, Defaults.Enabled, "");
            if (!show || page == 0) Flag("KeepStock",ref e.KeepStock, Defaults.KeepStock, Label("Stock"));
            if (!show || page == 0)
            {
#if DEBUG
                Range("Heat", ref e.Heat, Defaults.Heat, T("预览热度", "Preview heat"), 0, 1);
#endif
                Range("Threshold", ref e.Threshold, Defaults.Threshold, Label("Onset"), 400, 2000);
                Choices("Quality", ref e.Quality, Defaults.Quality, new[] { Label("Low"), Label("Mid"), Label("High") });
            }
            if (!show || page == 1)
            {
                Choices("Palette", ref e.Palette, Defaults.Palette, new[] { Label("Thermal"), Label("Violet"), Label("Ice") });
                Flag("Glow", ref e.Glow, Defaults.Glow, Label("Glow"));
                Flag("Bow", ref e.Bow, Defaults.Bow, Label("Bow"));
                Flag("Fill", ref e.Fill, Defaults.Fill, Label("Fill"));
                Range("Intensity", ref e.Intensity, Defaults.Intensity, Label("Intensity"), 0, 3);
                Range("Bulb", ref e.Bulb, Defaults.Bulb, Label("Envelope"), 1, 6);
                Range("Rim", ref e.Rim, Defaults.Rim, Label("Rim"), 0, 3);
                Range("FillLight", ref e.FillLight, Defaults.FillLight, Label("FillLevel"), 0, 2);
                Range("Wrap", ref e.Wrap, Defaults.Wrap, Label("Wrap"), 0, 2);
                Range("FarGlow", ref e.FarGlow, Defaults.FarGlow, Label("FarGlow"), 0, 4);
            }
            if (!show || page == 2)
            {
                Flag("LongTrail",ref e.LongTrail, Defaults.LongTrail, Label("Extend"));
                Flag("Plasma", ref e.Plasma, Defaults.Plasma, Label("Plasma"));
                Flag("Geometry", ref e.Geometry, Defaults.Geometry, Label("Hull"));
                Flag("Wings", ref e.Wings, Defaults.Wings, Label("Wings"));
                Range("Trail", ref e.Trail, Defaults.Trail, Label("Length"), 0.5f, 360);
                Range("Near", ref e.Near, Defaults.Near, Label("Near"), 0.4f, 3);
                Range("Taper", ref e.Taper, Defaults.Taper, Label("Hold"), 0, 2);
                Range("Width", ref e.Width, Defaults.Width, Label("Width"), 0.5f, 3);
                Range("Spread", ref e.Spread, Defaults.Spread, Label("Spread"), 0, 2);
                Range("Speed", ref e.Speed, Defaults.Speed, Label("Flow"), 0.25f, 3);
                Range("Breakup", ref e.Breakup, Defaults.Breakup, Label("Breakup"), 0, 1);
                Range("Drift", ref e.Drift, Defaults.Drift, Label("Drift"), 0, 2);
            }
            if (!show || page == 3)
            {
                Flag("Sparks", ref e.Sparks, Defaults.Sparks, Label("Sparks"));
                Range("SparkThresholdK", ref e.SparkThresholdK, Defaults.SparkThresholdK, Label("SparkOnset"), 600, 2500);
                if (show && EntryWake.Fresh && EntryWake.SkinK>0)
                {
                    string label = Label("Skin") + " ";
#if DEBUG
                    if (Preview) label = T("模拟表面温度 ", "Simulated skin ");
#endif
                    GUILayout.Label(label + EntryWake.SkinK.ToString("0",Invariant) + " K");
                }
                Range("SparkRate", ref e.SparkRate, Defaults.SparkRate, Label("Rate"), 0, 3);
                Range("SparkSpeed", ref e.SparkSpeed, Defaults.SparkSpeed, Label("Speed"), 0.25f, 3);
                Range("Gap", ref e.Gap, Defaults.Gap, Label("Gap"), 0.15f, 3);
                Range("Curve", ref e.Curve, Defaults.Curve, Label("Curve"), 0, 2);
            }
        }

        bool Read(string file)
        {
            if (!File.Exists(file)) return false;
            try
            {
                ConfigNode node = ConfigNode.Load(file)?.GetNode(Node);
                if (node == null || !node.HasValue("Enabled") || !node.HasValue("FarGlow"))
                    throw new InvalidDataException("Incomplete entry look");
                var active = new EntryLook();
                var saved = new EntryLook[slots.Length];
                var names = (string[])titles.Clone();
                Fields(active, node, null);
                for (int i = 0; i < slots.Length; i++)
                {
                    string key = "Slot" + i;
                    string title = node.GetValue(key + "Name");
                    if (!string.IsNullOrEmpty(title)) names[i] = Uri.UnescapeDataString(title);
                    ConfigNode slot = node.GetNode(key);
                    if (slot == null) continue;
                    if (!slot.HasValue("FarGlow")) throw new InvalidDataException(key);
                    saved[i] = new EntryLook();
                    Fields(saved[i], slot, null);
                }
                Array.Copy(saved, slots, saved.Length);
                Array.Copy(names, titles, names.Length);
                Current = active;
                return true;
            }
            catch (Exception error) { Log.Exception("Loading entry look", error); return false; }
        }

        void Changed() { dirty = true; saveAt = Time.realtimeSinceStartup + 0.8f; }

        void Save()
        {
            if (!dirty) return;
            try
            {
                Paths.EnsureDir(Paths.PluginData);
                var root = new ConfigNode();
                ConfigNode node = root.AddNode(Node);
                Fields(Current, null, node);
                for (int i = 0; i < slots.Length; i++)
                {
                    string key = "Slot" + i;
                    node.AddValue(key + "Name", Uri.EscapeDataString(titles[i]));
                    if (slots[i] != null) Fields(slots[i], null, node.AddNode(key));
                }
                string file = FileName, temp = file + ".tmp", backup = file + ".bak";
                root.Save(temp);
                if (ConfigNode.Load(temp)?.GetNode(Node)?.HasValue("FarGlow") != true)
                    throw new IOException("Incomplete entry look write");
                // Keep the known good backup if the original failed to load.
                if (File.Exists(file)) File.Replace(temp, file, recovered ? null : backup);
                else File.Move(temp, file);
                if (!File.Exists(backup)) File.Copy(file, backup);
                dirty = failed = recovered = false;
            }
            catch (Exception error)
            {
                if (!failed) Log.Exception("Saving entry look", error);
                failed = true;
                saveAt = Time.realtimeSinceStartup + 15;
            }
        }
    }
}
