using System.Collections.Generic;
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

        protected static T Pick<T>(T[] presets, PresetLevel level, T fallback)
        {
            if (presets == null || presets.Length == 0) return fallback;
            int i = Mathf.Clamp((int)level, 0, presets.Length - 1);
            return presets[i];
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
        public override void ResetToDefault() { Value = Default; }
        public override void DrawGUI() { Value = GUILayout.Toggle(Value, " " + Loc.T(TitleKey)); }
    }

    public sealed class IntSetting : SettingDef
    {
        private static readonly GUILayoutOption[] labelWidth = { GUILayout.Width(190) };
        private static readonly GUILayoutOption[] sliderWidth = { GUILayout.Width(170) };
        private static readonly GUILayoutOption[] valueWidth = { GUILayout.Width(60) };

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
        public override void ResetToDefault() { Value = Default; }

        public override void DrawGUI()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(Loc.T(TitleKey), labelWidth);
            Value = Mathf.RoundToInt(GUILayout.HorizontalSlider(Value, Min, Max, sliderWidth));
            GUILayout.Label(Value.ToString(), valueWidth);
            GUILayout.EndHorizontal();
        }
    }

    public sealed class FloatSetting : SettingDef
    {
        private static readonly GUILayoutOption[] labelWidth = { GUILayout.Width(190) };
        private static readonly GUILayoutOption[] sliderWidth = { GUILayout.Width(170) };
        private static readonly GUILayoutOption[] valueWidth = { GUILayout.Width(60) };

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
                if (Mathf.Approximately(current, v)) return;
                current = v;
                SettingsStore.SetFloat(Key, v);
            }
        }

        public void LoadFromStore() { current = Mathf.Clamp(SettingsStore.GetFloat(Key, Default), Min, Max); }
        public override void ApplyPreset(PresetLevel level) { if (Presets != null) Value = Pick(Presets, level, Default); }
        internal override bool MatchesPreset(PresetLevel level) =>
            Presets == null || Mathf.Approximately(Value, Mathf.Clamp(Pick(Presets, level, Default), Min, Max));
        public override void ResetToDefault() { Value = Default; }

        public override void DrawGUI()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(Loc.T(TitleKey), labelWidth);
            Value = GUILayout.HorizontalSlider(Value, Min, Max, sliderWidth);
            GUILayout.Label(Value.ToString("0.###"), valueWidth);
            GUILayout.EndHorizontal();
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
        public override void ResetToDefault() { Value = Default; }

        public override void DrawGUI()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(Loc.T(TitleKey), labelWidth);
            if (GUILayout.Button("<", buttonWidth)) Value = (Value + OptionKeys.Length - 1) % OptionKeys.Length;
            GUILayout.Label(Loc.T(OptionKeys[Value]), valueWidth);
            if (GUILayout.Button(">", buttonWidth)) Value = (Value + 1) % OptionKeys.Length;
            GUILayout.EndHorizontal();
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

        public static void ApplyPreset(PresetLevel level)
        {
            foreach (SettingsGroup g in Groups)
                foreach (SettingDef d in g.Items)
                    d.ApplyPreset(level);
            SettingsStore.SetInt("core.preset", (int)level);
        }
    }
}
