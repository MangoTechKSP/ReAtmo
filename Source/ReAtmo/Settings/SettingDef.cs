using System.Collections.Generic;
using System.Globalization;
using ReAtmo.UI;
using UnityEngine;

namespace ReAtmo.Settings
{
    /// <summary>Quality presets. Each setting may carry one value per level.</summary>
    public enum PresetLevel { Low = 0, Medium = 1, High = 2, Ultra = 3 }

    /// <summary>
    /// One user-tunable option. Features declare these; the settings window draws them without knowing the feature.
    /// </summary>
    public abstract class SettingDef
    {
        public string Key;
        public string TitleKey;

        public abstract void ApplyPreset(PresetLevel level);
        public abstract void ResetToDefault();
        public abstract void DrawGUI();
        internal virtual bool MatchesPreset(PresetLevel level) => true;
        internal virtual bool HasPresets => false;
        internal virtual bool IsDefault => false;

        // Extension settings may implement DrawGUI only. Built-in numeric
        // and choice fields share the row instead of nesting layout groups.
        internal virtual void DrawFields() => DrawGUI();
        internal void DrawRow()
        {
            GUILayout.BeginHorizontal();
            DrawFields();
            GUILayout.FlexibleSpace();
            if (ResetButton.Draw(!IsDefault)) ResetToDefault();
            GUILayout.EndHorizontal();
        }

        protected static T Pick<T>(T[] presets, PresetLevel level, T fallback)
        {
            if (presets == null || presets.Length == 0) return fallback;
            int i = Mathf.Clamp((int)level, 0, presets.Length - 1);
            return presets[i];
        }
    }

    internal static class ResetButton
    {
        private static readonly GUILayoutOption[] width = { GUILayout.Width(96f) };
        internal static bool Draw(bool available, string label = null)
        {
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && available;
            bool pressed = GUILayout.Button(label ?? Loc.T("reset_one"), width);
            GUI.enabled = enabled;
            if (pressed) GUI.FocusControl(null);
            return pressed;
        }
    }

    public sealed class BoolSetting : SettingDef
    {
        public bool Default;
        public bool[] Presets;
        private bool current;

        public bool Value
        {
            get { return current; }
            set
            {
                if (current == value) return;
                current = value;
                SettingsStore.SetBool(Key, value);
            }
        }

        public void LoadFromStore() { current = SettingsStore.GetBool(Key, Default); }
        public override void ApplyPreset(PresetLevel level) { if (Presets != null) Value = Pick(Presets, level, Default); }
        internal override bool MatchesPreset(PresetLevel level) => Presets == null || Value == Pick(Presets, level, Default);
        internal override bool HasPresets => Presets != null;
        internal override bool IsDefault => Value == Default;
        public override void ResetToDefault() { Value = Default; }
        private string title, caption;
        internal void DrawToggle(string label)
        {
            if (title != label) { title = label; caption = " " + label; }
            Value = GUILayout.Toggle(Value, caption);
        }
        public override void DrawGUI() => DrawToggle(Loc.T(TitleKey));
    }

    // Keep partial input (e.g. "1" while entering "128") separate from
    // the clamped setting. Never push a saved value through the shorter slider.
    internal sealed class NumericField
    {
        internal const string Prefix = "ReAtmoNumeric.";
        string control, draft;
        float lastValue;
        bool wasEditing;
        internal bool Editing => wasEditing;
        internal void Cancel() { wasEditing = false; draft = null; }

        public float Draw(string key, float value, float min, float max, bool integer, GUILayoutOption[] width)
        {
            if (control == null) control = Prefix + key;
            bool focused = GUI.GetNameOfFocusedControl() == control;
            if (draft == null || lastValue != value)
            {
                draft = value.ToString(integer ? "0" : "0.###", CultureInfo.InvariantCulture);
            }
            Event e = Event.current;
            bool cancel = focused && e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape;
            bool enter = focused && e.type == EventType.KeyDown &&
                (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter);
            if (cancel || enter) e.Use();
            GUI.SetNextControlName(control);
            string input = GUILayout.TextField(draft, 9, width);
            bool editing = GUI.GetNameOfFocusedControl() == control;
            // Commit once. A partial number must not reconfigure the renderer.
            if (!cancel && (enter || (wasEditing && !editing)) && (input != draft || wasEditing))
            {
                if (float.TryParse(input.Replace(',', '.'), integer ? NumberStyles.None : NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out float number) && !float.IsNaN(number) && !float.IsInfinity(number)
                    && number >= min && number <= max)
                    value = number;
            }
            if (cancel || enter) GUI.FocusControl(null);
            bool leaving = wasEditing && !editing;
            wasEditing = editing && !cancel && !enter;
            // Keep the formatted value across layout/repaint events. Discard
            // partial text on every edit exit, even after invalid input.
            draft = wasEditing ? input : (leaving || cancel || enter || focused || input != draft ? null : draft);
            lastValue = value;
            return value;
        }
    }

    public sealed class IntSetting : SettingDef
    {
        private static readonly GUILayoutOption[] labelWidth = { GUILayout.Width(190) };
        private static readonly GUILayoutOption[] sliderWidth = { GUILayout.Width(170) };
        private static readonly GUILayoutOption[] valueWidth = { GUILayout.Width(60) };

        private string display;
        private int displayed;
        internal int SliderMax;
        private NumericField field;
        public int Default, Min, Max;
        public int[] Presets;
        private int current;

        public int Value
        {
            get { return current; }
            set
            {
                int v = Mathf.Clamp(value, Min, Max);
                if (current == v) return;
                current = v;
                SettingsStore.SetInt(Key, v);
            }
        }

        public void LoadFromStore() { current = Mathf.Clamp(SettingsStore.GetInt(Key, Default), Min, Max); }
        public override void ApplyPreset(PresetLevel level) { if (Presets != null) Value = Pick(Presets, level, Default); }
        internal override bool MatchesPreset(PresetLevel level) =>
            Presets == null || Value == Mathf.Clamp(Pick(Presets, level, Default), Min, Max);
        internal override bool HasPresets => Presets != null;
        internal override bool IsDefault => Value == Default && field?.Editing != true;
        public override void ResetToDefault() { field?.Cancel(); Value = Default; }

        public override void DrawGUI()
        {
            GUILayout.BeginHorizontal();
            DrawFields();
            GUILayout.EndHorizontal();
        }

        internal override void DrawFields()
        {
            GUILayout.Label(Loc.T(TitleKey), labelWidth);
            int end = SliderMax > 0 ? SliderMax : Max;
            int position = Mathf.Min(Value, end);
            int slid = Mathf.RoundToInt(GUILayout.HorizontalSlider(position, Min, end, sliderWidth));
            if (slid != position) Value = slid;
            if (SliderMax > 0)
            {
                if (field == null) field = new NumericField();
                Value = Mathf.RoundToInt(field.Draw(Key, Value, Min, Max, true, valueWidth));
            }
            else
            {
                if (display == null || displayed != Value)
                {
                    displayed = Value;
                    display = displayed.ToString();
                }
                GUILayout.Label(display, valueWidth);
            }
        }
    }

    public sealed class FloatSetting : SettingDef
    {
        private static readonly GUILayoutOption[] labelWidth = { GUILayout.Width(190) };
        private static readonly GUILayoutOption[] sliderWidth = { GUILayout.Width(170) };
        private static readonly GUILayoutOption[] valueWidth = { GUILayout.Width(60) };

        private string display;
        private float displayed;
        internal float SliderMax;
        private NumericField field;
        public float Default, Min, Max;
        public float[] Presets;
        private float current;

        public float Value
        {
            get { return current; }
            set
            {
                if (float.IsNaN(value) || float.IsInfinity(value)) return;
                float v = Mathf.Clamp(value, Min, Max);
                if (current == v || (v != Default && Mathf.Approximately(current, v))) return;
                current = v;
                SettingsStore.SetFloat(Key, v);
            }
        }

        public void LoadFromStore() { current = Mathf.Clamp(SettingsStore.GetFloat(Key, Default), Min, Max); }
        public override void ApplyPreset(PresetLevel level) { if (Presets != null) Value = Pick(Presets, level, Default); }
        internal override bool MatchesPreset(PresetLevel level) =>
            Presets == null || Mathf.Approximately(Value, Mathf.Clamp(Pick(Presets, level, Default), Min, Max));
        internal override bool HasPresets => Presets != null;
        internal override bool IsDefault => Value == Default && field?.Editing != true;
        public override void ResetToDefault() { field?.Cancel(); Value = Default; }

        public override void DrawGUI()
        {
            GUILayout.BeginHorizontal();
            DrawFields();
            GUILayout.EndHorizontal();
        }

        internal override void DrawFields()
        {
            GUILayout.Label(Loc.T(TitleKey), labelWidth);
            float end = SliderMax > 0 ? SliderMax : Max;
            float position = Mathf.Min(Value, end);
            float slid = GUILayout.HorizontalSlider(position, Min, end, sliderWidth);
            if (slid != position) Value = slid;
            if (SliderMax > 0)
            {
                if (field == null) field = new NumericField();
                Value = field.Draw(Key, Value, Min, Max, false, valueWidth);
            }
            else
            {
                if (display == null || displayed != Value)
                {
                    displayed = Value;
                    display = displayed.ToString("0.###");
                }
                GUILayout.Label(display, valueWidth);
            }
        }
    }

    /// <summary>A pick-one option. Option labels are localisation keys.</summary>
    public sealed class ChoiceSetting : SettingDef
    {
        private static readonly GUILayoutOption[] labelWidth = { GUILayout.Width(190) };
        private static readonly GUILayoutOption[] buttonWidth = { GUILayout.Width(28) };
        private static readonly GUILayoutOption[] valueWidth = { GUILayout.Width(120) };

        public string[] OptionKeys;
        public int Default;
        public int[] Presets;
        private int current;

        public int Value
        {
            get { return current; }
            set
            {
                int v = Mathf.Clamp(value, 0, OptionKeys.Length - 1);
                if (current == v) return;
                current = v;
                SettingsStore.SetInt(Key, v);
            }
        }

        public void LoadFromStore() { current = Mathf.Clamp(SettingsStore.GetInt(Key, Default), 0, OptionKeys.Length - 1); }
        public override void ApplyPreset(PresetLevel level) { if (Presets != null) Value = Pick(Presets, level, Default); }
        internal override bool MatchesPreset(PresetLevel level) =>
            Presets == null || Value == Mathf.Clamp(Pick(Presets, level, Default), 0, OptionKeys.Length - 1);
        internal override bool HasPresets => Presets != null;
        internal override bool IsDefault => Value == Default;
        public override void ResetToDefault() { Value = Default; }

        public override void DrawGUI()
        {
            GUILayout.BeginHorizontal();
            DrawFields();
            GUILayout.EndHorizontal();
        }

        internal override void DrawFields()
        {
            GUILayout.Label(Loc.T(TitleKey), labelWidth);
            if (GUILayout.Button("<", buttonWidth)) Value = (Value + OptionKeys.Length - 1) % OptionKeys.Length;
            GUILayout.Label(Loc.T(OptionKeys[Value]), valueWidth);
            if (GUILayout.Button(">", buttonWidth)) Value = (Value + 1) % OptionKeys.Length;
        }
    }

    /// <summary>The options of one feature, shown as one block in the settings window.</summary>
    public sealed class SettingsGroup
    {
        public string Id;
        public string TitleKey;
        public readonly List<SettingDef> Items = new List<SettingDef>();
    }

    /// <summary>Handed to a feature so it can declare its options. Keys are prefixed with the feature id.</summary>
    public sealed class SettingsBuilder
    {
        private readonly SettingsGroup group;

        public SettingsBuilder(SettingsGroup group) { this.group = group; }

        private string FullKey(string key) { return group.Id + "." + key; }
        private string Title(string key) { return "set_" + group.Id.Replace('.', '_') + "_" + key; }

        public BoolSetting Bool(string key, bool defaultValue, params bool[] presets)
        {
            var s = new BoolSetting { Key = FullKey(key), TitleKey = Title(key), Default = defaultValue, Presets = presets.Length > 0 ? presets : null };
            s.LoadFromStore();
            group.Items.Add(s);
            return s;
        }

        public IntSetting Int(string key, int defaultValue, int min, int max, params int[] presets)
        {
            var s = new IntSetting { Key = FullKey(key), TitleKey = Title(key), Default = defaultValue, Min = min, Max = max, Presets = presets.Length > 0 ? presets : null };
            s.LoadFromStore();
            group.Items.Add(s);
            return s;
        }

        public FloatSetting Float(string key, float defaultValue, float min, float max, params float[] presets)
        {
            var s = new FloatSetting { Key = FullKey(key), TitleKey = Title(key), Default = defaultValue, Min = min, Max = max, Presets = presets.Length > 0 ? presets : null };
            s.LoadFromStore();
            group.Items.Add(s);
            return s;
        }

        public ChoiceSetting Choice(string key, string[] optionKeys, int defaultValue, params int[] presets)
        {
            var s = new ChoiceSetting { Key = FullKey(key), TitleKey = Title(key), OptionKeys = optionKeys, Default = defaultValue, Presets = presets.Length > 0 ? presets : null };
            s.LoadFromStore();
            group.Items.Add(s);
            return s;
        }
    }

    public static class SettingsRegistry
    {
        public static readonly List<SettingsGroup> Groups = new List<SettingsGroup>();

        internal static int ActivePreset()
        {
            int stored = SettingsStore.GetInt("core.preset", -1);
            if (stored < (int)PresetLevel.Low || stored > (int)PresetLevel.Ultra) return -1;
            foreach (SettingsGroup group in Groups)
                foreach (SettingDef setting in group.Items)
                    if (!setting.MatchesPreset((PresetLevel)stored)) return -1;
            return stored;
        }

        public static SettingsBuilder CreateGroup(string id)
        {
            var g = new SettingsGroup { Id = id, TitleKey = "grp_" + id.Replace('.', '_') };
            Groups.Add(g);
            return new SettingsBuilder(g);
        }

        internal static void ResetQuality()
        {
            foreach (SettingsGroup group in Groups)
                foreach (SettingDef item in group.Items)
                    if (item.HasPresets) item.ResetToDefault();
            SettingsStore.Remove("core.preset");
        }

        public static void ApplyPreset(PresetLevel level)
        {
            foreach (SettingsGroup g in Groups)
                foreach (SettingDef d in g.Items)
                    d.ApplyPreset(level);
            SettingsStore.SetInt("core.preset", (int)level);
        }
    }
}
