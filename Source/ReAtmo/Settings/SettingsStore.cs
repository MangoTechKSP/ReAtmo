using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace ReAtmo.Settings
{
    /// <summary>
    /// Flat key/value player settings, saved to PluginData/settings.cfg.
    /// That folder is not part of the game database, so saving never invalidates the ModuleManager cache.
    /// </summary>
    public static class SettingsStore
    {
        private const string NodeName = "REATMO_SETTINGS";
        private static readonly Dictionary<string, string> values = new Dictionary<string, string>();
        private static bool dirty;

        public static void Load()
        {
            values.Clear();
            dirty = false;
            try
            {
                if (!File.Exists(Paths.SettingsFile)) return;
                ConfigNode root = ConfigNode.Load(Paths.SettingsFile);
                ConfigNode node = root != null ? root.GetNode(NodeName) : null;
                if (node == null) return;
                foreach (ConfigNode.Value v in node.values)
                    values[v.name] = v.value;
            }
            catch (Exception e)
            {
                Log.Exception("SettingsStore.Load", e);
            }
        }

        public static void SaveIfDirty()
        {
            if (!dirty) return;
            try
            {
                Paths.EnsureDir(Paths.PluginData);
                var root = new ConfigNode();
                ConfigNode node = root.AddNode(NodeName);
                var keys = new List<string>(values.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string k in keys) node.AddValue(k, values[k]);
                root.Save(Paths.SettingsFile);
                dirty = false;
            }
            catch (Exception e)
            {
                Log.Exception("SettingsStore.Save", e);
            }
        }

        public static bool Has(string key) { return values.ContainsKey(key); }

        public static string GetString(string key, string fallback)
        {
            string v;
            return values.TryGetValue(key, out v) ? v : fallback;
        }

        public static void SetString(string key, string value)
        {
            string old;
            if (values.TryGetValue(key, out old) && old == value) return;
            values[key] = value;
            dirty = true;
        }

        public static void Remove(string key)
        {
            if (values.Remove(key)) dirty = true;
        }

        public static bool GetBool(string key, bool fallback)
        {
            string v;
            bool r;
            return values.TryGetValue(key, out v) && bool.TryParse(v, out r) ? r : fallback;
        }

        public static int GetInt(string key, int fallback)
        {
            string v;
            int r;
            return values.TryGetValue(key, out v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out r) ? r : fallback;
        }

        public static float GetFloat(string key, float fallback)
        {
            string v;
            float r;
            return values.TryGetValue(key, out v) && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out r) ? r : fallback;
        }

        public static void SetBool(string key, bool value) { SetString(key, value ? "True" : "False"); }
        public static void SetInt(string key, int value) { SetString(key, value.ToString(CultureInfo.InvariantCulture)); }
        public static void SetFloat(string key, float value) { SetString(key, value.ToString("R", CultureInfo.InvariantCulture)); }
    }
}
