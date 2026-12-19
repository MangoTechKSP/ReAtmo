using System;
using System.Collections.Generic;
using System.IO;

namespace ReAtmo
{
    /// <summary>
    /// Developer switches, read from PluginData/dev.cfg when that file exists. Kept apart from player
    /// settings so a release install simply has no such file and none of this is active.
    ///
    ///   REATMO_DEV
    ///   {
    ///       autoDiag = true                 // write a diagnostics bundle once per scene type
    ///       autoImport = true               // run every import at the main menu
    ///       importSource = Name|C:/path     // extra folder of cfg files to import from (outside GameData); repeatable
    ///   }
    /// </summary>
    public static class DevConfig
    {
        public static bool AutoDiag;
        public static bool AutoImport;
        public static readonly List<KeyValuePair<string, string>> ImportSources = new List<KeyValuePair<string, string>>();

        public static string FilePath { get { return Path.Combine(Paths.PluginData, "dev.cfg"); } }

        public static void Load()
        {
            AutoDiag = false;
            AutoImport = false;
            ImportSources.Clear();
            try
            {
                if (!File.Exists(FilePath)) return;
                ConfigNode root = ConfigNode.Load(FilePath);
                ConfigNode node = root != null ? root.GetNode("REATMO_DEV") : null;
                if (node == null) return;

                bool b;
                if (bool.TryParse(node.GetValue("autoDiag"), out b)) AutoDiag = b;
                if (bool.TryParse(node.GetValue("autoImport"), out b)) AutoImport = b;
                foreach (string raw in node.GetValues("importSource"))
                {
                    if (string.IsNullOrEmpty(raw)) continue;
                    string s = raw.Trim();
                    int bar = s.IndexOf('|');
                    string path = bar >= 0 ? s.Substring(bar + 1).Trim() : s;
                    string name = bar > 0 ? s.Substring(0, bar).Trim() : Path.GetFileName(path.TrimEnd('/', '\\'));
                    if (name.Length > 0 && path.Length > 0) ImportSources.Add(new KeyValuePair<string, string>(name, path));
                }
                Log.Info("dev.cfg: autoDiag=" + AutoDiag + " autoImport=" + AutoImport + " importSources=" + ImportSources.Count);
            }
            catch (Exception e)
            {
                Log.Exception("DevConfig.Load", e);
            }
        }
    }
}
