using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using ReAtmo;
using ReAtmo.Settings;
using ReAtmo.UI;
using UnityEngine;

internal static class SettingsWeatherTest
{
    const BindingFlags Internal = BindingFlags.Static | BindingFlags.NonPublic;

    public static void Run()
    {
        var group = new SettingsGroup { Id = "offline" };
        var builder = new SettingsBuilder(group);
        var toggle = builder.Bool("toggle", true);
        var count = builder.Int("steps", 64, 1, 128, 20, 40, 70, 100);
        var scale = builder.Float("scale", 1.25f, 1, 4, 4, 3, 2, 1);
        var choice = builder.Choice("choice", new[] { "a", "b", "c" }, 1);
        toggle.Value = false;
        count.Value = 81;
        scale.Value = 2.5f;
        choice.Value = 2;
        scale.ResetToDefault();
        if (scale.Value != 1.25f || count.Value != 81 || toggle.Value || choice.Value != 2 ||
            SettingsStore.GetFloat(scale.Key, 0) != 1.25f) throw new Exception("Reset isolation");
        SettingsRegistry.Groups.Add(group);
        SettingsRegistry.ApplyPreset(PresetLevel.Ultra);
        typeof(SettingsRegistry).GetMethod("ResetQuality", Internal).Invoke(null, null);
        if (count.Value != 64 || scale.Value != 1.25f || toggle.Value || choice.Value != 2 ||
            SettingsStore.Has("core.preset")) throw new Exception("Preset defaults");
        choice.ResetToDefault();
        toggle.ResetToDefault();
        if (!toggle.Value || choice.Value != 1) throw new Exception("Toggle or choice reset");
        SettingsRegistry.Groups.Remove(group);
        Console.WriteLine("PASS individual and quality resets preserve unrelated settings");

        var languages = (string[])typeof(Loc).GetField("Languages", Internal).GetValue(null);
        var selected = typeof(Loc).GetProperty("Selected", Internal);
        var table = typeof(Loc).Assembly.GetType("ReAtmo.UI.SettingsLabels");
        var labels = (Dictionary<string, string[]>)table.GetField("labels", Internal).GetValue(null);
        var tokens = new Regex(@"<<[0-9]+>>");
        for (int i = 1; i < languages.Length; i++)
        {
            selected.SetValue(null, i);
            if (SettingsStore.GetString("core.language", "") != languages[i]) throw new Exception("Language preference");
            foreach (var item in labels)
            {
                var row = item.Value;
                var text = Loc.T(item.Key);
                if (string.IsNullOrWhiteSpace(text) || text != row[row.Length == 1 ? 0 : i-1])
                    throw new Exception("Missing translation " + item.Key + " " + languages[i]);
                foreach (Match m in tokens.Matches(row[0]))
                    if (!text.Contains(m.Value)) throw new Exception("Missing placeholder " + item.Key + " " + languages[i]);
            }
        }
        selected.SetValue(null, 0);
        if (SettingsStore.Has("core.language")) throw new Exception("Follow game language");
        Console.WriteLine("PASS {0} labels across {1} languages and language reset", labels.Count, languages.Length - 1);

        Vector4 clear = Vector4.zero;
        Vector4 powder = new Vector4(0, 0, 0.5f, 0);
        Vector4 wet = new Vector4(0.6f, 0.5f, 0, 0.9f);
        if (WeatherEvents.Suspension(powder, 261, 17, 0, 0.6f, false, true, true).x < 0.9f ||
            WeatherEvents.Suspension(powder, 261, 17, 0, 0.6f, false, false, true).x != 0 ||
            WeatherEvents.Suspension(clear, 294, 21, 1, 0.46f, false, true, true).y < 0.9f ||
            WeatherEvents.Suspension(clear, 294, 21, 1, 0.46f, false, true, false).y != 0 ||
            WeatherEvents.Suspension(wet, 294, 21, 1, 0.46f, false, true, true).y != 0 ||
            WeatherEvents.Suspension(clear, 260, 2, 0, 1, true, true, true).z < 0.9f ||
            WeatherEvents.Suspension(clear, 290, 26, 1, 1, true, true, true).w < 0.9f)
            throw new Exception("Land, ocean and snowpack gates");
        if (WeatherEvents.DryAir(0.45f, 0, false) != 1 || WeatherEvents.DryAir(1, 0, false) != 0 ||
            WeatherEvents.DryAir(0.4f, 0, true) != 0 || WeatherEvents.DryAir(0.4f, 1, false) != 0)
            throw new Exception("Virga humidity");
        var kinds = new HashSet<string>();
        foreach (float temperature in new[] { 260f, 272, 282, 295 })
        foreach (float wind in new[] { 1f, 12, 26 })
        foreach (float rate in new[] { 0f, 0.1f, 0.4f, 0.95f })
        foreach (bool ocean in new[] { true, false })
        foreach (float snow in new[] { 0f, 1f })
        {
            var chart = new Vector4(rate, 0, snow, 0.16f + rate * 0.8f);
            var air = WeatherEvents.Suspension(chart, temperature, wind, 1, 0.46f, ocean, true, true);
            var key = WeatherEvents.Describe(chart, air, temperature, wind, WeatherEvents.DryAir(0.46f, 0, ocean));
            if (key == null) continue;
            if (!labels.ContainsKey(key)) throw new Exception("Missing weather label " + key);
            kinds.Add(key);
        }
        if (kinds.Count != 13) throw new Exception("Weather coverage " + string.Join(", ", kinds));
        Console.WriteLine("PASS 13 local weather reports and environmental gates");
    }
}
