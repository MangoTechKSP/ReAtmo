using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

// The importer is deliberately free of Unity and game-runtime calls (it only uses ConfigNode), so the same
// code runs inside the game and in the offline test tool under Tools/ImportTest.

namespace ReAtmo.Importers
{
    /// <summary>Size of a body, needed to rescale a config when it is moved onto a different body.</summary>
    public sealed class BodyDims
    {
        public double Radius;
        public double AtmosphereHeight;
    }

    /// <summary>"Use the config written for Source on Target". LengthScale 0 means derive it from the two atmospheres.</summary>
    public sealed class BodyMapping
    {
        public string Source;
        public string Target;
        public double LengthScale;
    }

    public sealed class ImportOptions
    {
        /// <summary>Name of the profile the imported configs are filed under.</summary>
        public string Profile = "Imported";
        public string Title;
        public int Priority = 50;

        /// <summary>Empty: every body keeps its name and scale. Otherwise bodies are renamed and rescaled per entry.</summary>
        public readonly List<BodyMapping> Mappings = new List<BodyMapping>();

        /// <summary>With mappings present, leave out bodies that have no mapping.</summary>
        public bool OnlyMapped;

        /// <summary>Size of a body named in the source configs. May return null when unknown.</summary>
        public Func<string, BodyDims> SourceDims;

        /// <summary>Size of a body in the system the configs are imported into. May return null when unknown.</summary>
        public Func<string, BodyDims> TargetDims;
    }

    /// <summary>The foreign configs found in one place (the game database, or a folder of cfg files).</summary>
    public sealed class ImportSource
    {
        public string Name;
        public readonly List<ConfigNode> CloudObjects = new List<ConfigNode>();
        public readonly List<ConfigNode> AtmoNodes = new List<ConfigNode>();
        public readonly Dictionary<string, ConfigNode> Textures = new Dictionary<string, ConfigNode>();
        public int SkippedPatchNodes;
        public int FilesRead;
        public readonly List<string> ReadErrors = new List<string>();

        public bool IsEmpty { get { return CloudObjects.Count == 0 && AtmoNodes.Count == 0; } }

        public ImportSource(string name) { Name = name; }

        /// <summary>Adds one top-level node as found in a cfg file or in the game database.</summary>
        public void AddTopLevel(ConfigNode node)
        {
            if (node == null) return;
            string n = node.name ?? "";
            if (n.Length > 0 && ("@+%!$-".IndexOf(n[0]) >= 0 || n.IndexOf(':') >= 0 || n.IndexOf('[') >= 0))
            {
                // ModuleManager patch. Patches only take effect when read through the game database.
                if (n.IndexOf("EVE_", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Scatterer", StringComparison.OrdinalIgnoreCase) >= 0)
                    SkippedPatchNodes++;
                return;
            }

            switch (n)
            {
                case "EVE_CLOUDS":
                    foreach (ConfigNode obj in node.GetNodes("OBJECT")) CloudObjects.Add(obj);
                    break;
                case "Scatterer_atmosphere":
                    foreach (ConfigNode atmo in node.GetNodes("Atmo")) AtmoNodes.Add(atmo);
                    break;
                case "EVE_TEXTURE_CONFIG":
                    foreach (ConfigNode obj in node.GetNodes("OBJECT"))
                    {
                        string name = obj.GetValue("name");
                        if (!string.IsNullOrEmpty(name)) Textures[name.Trim()] = obj;
                    }
                    break;
            }
        }

        /// <summary>Reads every cfg file under a folder that is not part of the game database.</summary>
        public static ImportSource FromDirectory(string name, string dir)
        {
            var src = new ImportSource(name);
            src.AddDirectory(dir);
            return src;
        }

        /// <summary>Adds every cfg file under a folder. A source may span several folders (clouds in one, atmospheres in another).</summary>
        public void AddDirectory(string dir)
        {
            if (!Directory.Exists(dir))
            {
                ReadErrors.Add("folder not found: " + dir);
                return;
            }
            string[] files = Directory.GetFiles(dir, "*.cfg", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                try
                {
                    ConfigNode root = ConfigNode.Load(file);
                    if (root == null) continue;
                    FilesRead++;
                    foreach (ConfigNode top in root.nodes) AddTopLevel(top);
                }
                catch (Exception e)
                {
                    ReadErrors.Add(file + ": " + e.Message);
                }
            }
        }
    }

    public sealed class ImportResult
    {
        public ConfigNode Profile;
        public readonly List<ConfigNode> Bodies = new List<ConfigNode>();
        public ImportReport Report;
    }

    /// <summary>Small parsing and formatting helpers shared by the converters.</summary>
    internal static class Cfg
    {
        private static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        private static readonly char[] Separators = { ',', ' ', '\t' };

        /// <summary>The value for a key, trimmed; null when missing or empty.</summary>
        public static string Value(ConfigNode node, string key)
        {
            if (node == null) return null;
            string v = node.GetValue(key);
            if (v == null) return null;
            v = v.Trim();
            return v.Length == 0 ? null : v;
        }

        public static bool TryDouble(string s, out double v)
        {
            v = 0;
            return s != null && double.TryParse(s.Trim(), NumberStyles.Float, CI, out v);
        }

        public static double[] Numbers(string s)
        {
            if (s == null) return null;
            string[] parts = s.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
            var result = new double[parts.Length];
            for (int i = 0; i < parts.Length; i++)
                if (!double.TryParse(parts[i], NumberStyles.Float, CI, out result[i])) return null;
            return result.Length > 0 ? result : null;
        }

        public static string Num(double v)
        {
            if (v == 0) return "0";
            double a = Math.Abs(v);
            return v.ToString(a < 1e-3 ? "0.##########" : a < 1 ? "0.######" : "0.####", CI);
        }

        public static string Join(double[] v)
        {
            var parts = new string[v.Length];
            for (int i = 0; i < v.Length; i++) parts[i] = Num(v[i]);
            return string.Join(", ", parts);
        }

        public static string Meters(double v) { return Num(v) + "m"; }

        /// <summary>Copies a value under a new key when it is present.</summary>
        public static bool Copy(ConfigNode from, string key, ConfigNode to, string outKey)
        {
            string v = Value(from, key);
            if (v == null) return false;
            to.AddValue(outKey, v);
            return true;
        }

        /// <summary>Copies a length given in metres, applying the rescale factor.</summary>
        public static bool CopyLength(ConfigNode from, string key, ConfigNode to, string outKey, double scale)
        {
            double v;
            if (!TryDouble(Value(from, key), out v)) return false;
            to.AddValue(outKey, Meters(v * scale));
            return true;
        }

        /// <summary>
        /// Copies an "r,g,b,a" colour as 0-1 values. The source configs use both a 0-255 and a 0-1 scale;
        /// any component above 1 marks the 0-255 scale.
        /// </summary>
        public static bool CopyColor(ConfigNode from, string key, ConfigNode to, string outKey)
        {
            double[] c = Numbers(Value(from, key));
            if (c == null || c.Length < 3) return false;
            bool byteScale = false;
            foreach (double v in c) if (v > 1.0) byteScale = true;
            if (byteScale)
                for (int i = 0; i < c.Length; i++) c[i] /= 255.0;
            to.AddValue(outKey, Join(c));
            return true;
        }

        /// <summary>Copies every value of a node unchanged, under the same keys.</summary>
        public static void CopyAll(ConfigNode from, ConfigNode to)
        {
            foreach (ConfigNode.Value v in from.values)
                if (!string.IsNullOrEmpty(v.value)) to.AddValue(v.name, v.value.Trim());
        }

        public static void AddIfNotEmpty(ConfigNode parent, ConfigNode child)
        {
            if (child != null && (child.values.Count > 0 || child.nodes.Count > 0)) parent.AddNode(child);
        }
    }
}
