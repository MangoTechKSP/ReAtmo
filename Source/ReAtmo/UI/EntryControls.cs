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
        Rect window = new Rect(32, 76, 455, 460);
        Vector2 scroll;
        int page;
        bool open, hidden, locked, typing, chinese, dirty, failed, recovered;
        float saveAt;
        string T(string zh, string en) => chinese ? zh : en;

        void Awake()
        {
#if DEBUG
            StopPreview();
#endif
            Current = new EntryLook();
            chinese = KSP.Localization.Localizer.CurrentLanguage?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true;
            for (int i = 0; i < titles.Length; i++) titles[i] = T("外观 ", "Look ") + (i + 1);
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
                    ScreenMessages.PostScreenMessage(T("ReAtmo 再入特效已交由其他模组控制。",
                        "Another mod controls reentry effects."), 3f, ScreenMessageStyle.UPPER_CENTER);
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
                    window = GUILayout.Window(GetInstanceID(), window, Draw, T("ReAtmo  再入外观   F7", "ReAtmo  Entry effects   F7"));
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
            Toggle(ref Current.Enabled, T("启用再入特效", "Enable entry effects"));
            if (GUILayout.Button(chinese ? "EN" : "中文", GUILayout.Width(60))) chinese = !chinese;
            if (GUILayout.Button(T("收起", "Hide"), GUILayout.Width(76))) SetOpen(false);
            GUILayout.EndHorizontal();
#if DEBUG
            string firstTab = T("预览", "Preview");
#else
            string firstTab = T("常规", "General");
#endif
            int tab = GUILayout.Toolbar(page, chinese ? new[] { firstTab, "辉光", "尾迹", "火花", "外观库" }
                : new[] { firstTab, "Glow", "Wake", "Sparks", "Looks" });
            if (page != tab) { page = tab; scroll = Vector2.zero; GUI.FocusControl(null); }
            if (!Ready)
                GUILayout.Label(T("请启用 ReAtmo 大气散射、风场与局地环境及再入等离子体。",
                    "Enable ReAtmo atmosphere, local environment and Reentry plasma."));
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
            if (failed) GUILayout.Label(T("外观文件读写失败，请检查 PluginData。", "Check the entry look file in PluginData."));
            else if (recovered) GUILayout.Label(T("已从备份恢复。", "Restored the backup."));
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
            tailFirst = GUILayout.Toolbar(tailFirst ? 1 : 0, chinese ? new[] { "机头朝前", "尾端朝前" } :
                new[] { "Nose first", "Tail first" }) == 1;
            angle = Slider(T("迎角 °", "Angle of attack °"), angle, -85, 85);
            slip = Slider(T("侧滑 °", "Sideslip °"), slip, -90, 90);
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
            GUILayout.Label(T("套用预设后可继续调整。已保存的外观保持不变。", "Presets replace the current look. Saved looks are kept."));
            int style = GUILayout.Toolbar(-1, chinese ? new[] { "自然热色", "紫蓝流光", "冰蓝短焰" } :
                new[] { "Natural", "Violet", "Ice blue" });
            if (GUILayout.Button(T("重置效果参数", "Reset appearance")))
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
                if (GUILayout.Button(T("保存", "Save"))) { slots[i] = Current.Copy(); Changed(); Save(); }
                bool old = GUI.enabled;
                GUI.enabled = old && slots[i] != null;
                if (GUILayout.Button(T("载入", "Load")))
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

        void Toggle(ref bool value, string text)
        {
            bool next = GUILayout.Toggle(value, text);
            if (value != next) { value = next; Changed(); }
        }

        static float Slider(string label, float value, float min, float max)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(145));
            float next = GUILayout.HorizontalSlider(value, min, max);
            GUILayout.Label(next.ToString(max > 10 ? "0" : "0.00", Invariant), GUILayout.Width(56));
            GUILayout.EndHorizontal();
            return next;
        }

        // Use one definition of each range for both the controls and the file reader.
        void Fields(EntryLook e, ConfigNode read, ConfigNode write)
        {
            bool show = read == null && write == null;
            void Flag(string key, ref bool field, string title)
            {
                if (show) Toggle(ref field, title);
                else if (write != null) write.AddValue(key, field.ToString());
                else if (read.HasValue(key)) field = bool.Parse(read.GetValue(key));
            }
            void Range(string key, ref float field, string title, float min, float max)
            {
                if (show)
                {
                    float next = Slider(title, field, min, max);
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
            void Choices(string key, ref int field, string[] labels)
            {
                if (show)
                {
                    int next = GUILayout.Toolbar(field, labels);
                    if (field != next) { field = next; Changed(); }
                }
                else if (write != null) write.AddValue(key, field.ToString(Invariant));
                else if (read.HasValue(key)) field = Mathf.Clamp(int.Parse(read.GetValue(key), Invariant), 0, labels.Length - 1);
            }
            if (!show) Flag("Enabled", ref e.Enabled, "");
            if (!show || page == 0) Flag("KeepStock",ref e.KeepStock,T("保留原版再入效果","Keep stock entry effects"));
            if (!show || page == 0)
            {
#if DEBUG
                Range("Heat", ref e.Heat, T("预览热度", "Preview heat"), 0, 1);
#endif
                Range("Threshold", ref e.Threshold, T("起效速度 m/s", "Onset m/s"), 400, 2000);
                Choices("Quality", ref e.Quality, chinese ? new[] { "节能", "均衡", "精细" } : new[] { "Low", "Balanced", "High" });
            }
            if (!show || page == 1)
            {
                Choices("Palette", ref e.Palette, chinese ? new[] { "随温度", "紫蓝", "冰蓝" } : new[] { "Thermal", "Violet", "Ice" });
                Flag("Glow", ref e.Glow, T("辉光", "Glow"));
                Flag("Bow", ref e.Bow, T("弓形激波", "Bow shock"));
                Flag("Fill", ref e.Fill, T("补光", "Fill light"));
                Range("Intensity", ref e.Intensity, T("整体亮度", "Intensity"), 0, 3);
                Range("Bulb", ref e.Bulb, T("近端发光长度", "Envelope length"), 1, 6);
                Range("Rim", ref e.Rim, T("边缘亮度", "Rim light"), 0, 3);
                Range("FillLight", ref e.FillLight, T("补光强度", "Fill strength"), 0, 2);
                Range("Wrap", ref e.Wrap, T("包裹程度", "Wrap"), 0, 2);
                Range("FarGlow", ref e.FarGlow, T("远端辉光", "Far glow"), 0, 4);
            }
            if (!show || page == 2)
            {
                Flag("LongTrail",ref e.LongTrail,T("延伸远尾迹","Extend distant trail"));
                Flag("Plasma", ref e.Plasma, T("等离子尾迹", "Plasma wake"));
                Flag("Geometry", ref e.Geometry, T("贴合机体", "Follow hull"));
                Flag("Wings", ref e.Wings, T("机翼效果", "Wings"));
                Range("Trail", ref e.Trail, T("尾迹长度", "Trail length"), 0.5f, 360);
                Range("Near", ref e.Near, T("近端长度", "Near wake"), 0.4f, 3);
                Range("Taper", ref e.Taper, T("维持长度", "Hold length"), 0, 2);
                Range("Width", ref e.Width, T("宽度", "Width"), 0.5f, 3);
                Range("Spread", ref e.Spread, T("扩散", "Spread"), 0, 2);
                Range("Speed", ref e.Speed, T("流速", "Flow speed"), 0.25f, 3);
                Range("Breakup", ref e.Breakup, T("破碎程度", "Breakup"), 0, 1);
                Range("Drift", ref e.Drift, T("漂移", "Drift"), 0, 2);
            }
            if (!show || page == 3)
            {
                Flag("Sparks", ref e.Sparks, T("火花", "Sparks"));
                Range("SparkThresholdK", ref e.SparkThresholdK, T("起火花温度 K", "Spark onset K"), 600, 2500);
                if (show && EntryWake.Fresh && EntryWake.SkinK>0)
                {
                    string label = T("最高外露表面温度 ", "Hottest exposed skin ");
#if DEBUG
                    if (Preview) label = T("模拟表面温度 ", "Simulated skin ");
#endif
                    GUILayout.Label(label + EntryWake.SkinK.ToString("0",Invariant) + " K");
                }
                Range("SparkRate", ref e.SparkRate, T("产生速率", "Emission rate"), 0, 3);
                Range("SparkSpeed", ref e.SparkSpeed, T("火花速度", "Spark speed"), 0.25f, 3);
                Range("Gap", ref e.Gap, T("间距", "Gap"), 0.15f, 3);
                Range("Curve", ref e.Curve, T("弯曲程度", "Curvature"), 0, 2);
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
