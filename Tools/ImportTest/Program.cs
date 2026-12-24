using System;
using System.Collections.Generic;
using System.IO;
using ReAtmo.Config;
using ReAtmo.Importers;

namespace ReAtmo.Tools
{
    /// <summary>
    /// Runs the importer outside the game.
    ///   ImportTest &lt;outDir&gt; &lt;rules.cfg&gt; &lt;name&gt;=&lt;folder&gt;[|&lt;folder&gt;...] [&lt;name&gt;=...]
    /// Each source is imported twice: as written (profile &lt;name&gt;) and moved onto the stock system through
    /// the body mappings in the rules file (profile &lt;name&gt;-Stock). The output is then re-read and checked.
    /// </summary>
    internal static class Program
    {
        // The stock system, standing in for the running game when deriving length scales.
        private static readonly Dictionary<string, BodyDims> Stock = new Dictionary<string, BodyDims>
        {
            { "Kerbin", new BodyDims { Radius = 600000, AtmosphereHeight = 70000 } },
            { "Eve", new BodyDims { Radius = 700000, AtmosphereHeight = 90000 } },
            { "Duna", new BodyDims { Radius = 320000, AtmosphereHeight = 50000 } },
            { "Jool", new BodyDims { Radius = 6000000, AtmosphereHeight = 200000 } },
            { "Laythe", new BodyDims { Radius = 500000, AtmosphereHeight = 50000 } },
        };

        private static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--numbers") return CheckNumbers();
            if (args.Length < 3)
            {
                Console.WriteLine("usage: ImportTest <outDir> <rules.cfg> <name>=<folder> ...");
                return 2;
            }
            string outDir = args[0];
            var rules = new ImportRules();
            ConfigNode rulesRoot = ConfigNode.Load(args[1]);
            if (rulesRoot != null)
                foreach (ConfigNode n in rulesRoot.GetNodes(ImportRules.NodeName)) rules.Add(n);
            Console.WriteLine("rules: " + rules.SourceBodies.Count + " source bodies, " + rules.Mappings.Count + " mappings");

            int failures = 0;
            for (int i = 2; i < args.Length; i++)
            {
                int eq = args[i].IndexOf('=');
                if (eq <= 0) { Console.WriteLine("bad source argument: " + args[i]); return 2; }
                string name = args[i].Substring(0, eq);

                // Several folders may be joined with '|' when one source keeps clouds and atmospheres apart.
                var src = new ImportSource(name);
                foreach (string dir in args[i].Substring(eq + 1).Split('|')) src.AddDirectory(dir);
                Console.WriteLine();
                Console.WriteLine("#### " + name + ": " + src.FilesRead + " files, " + src.CloudObjects.Count + " cloud layers, "
                    + src.AtmoNodes.Count + " atmospheres, " + src.Textures.Count + " texture declarations, "
                    + src.SkippedPatchNodes + " patch nodes skipped, " + src.ReadErrors.Count + " read errors");
                if (src.IsEmpty) { failures++; continue; }

                var asWritten = new ImportOptions { Profile = name, Title = name };
                failures += RunOne(src, asWritten, Path.Combine(outDir, name));

                var moved = new ImportOptions { Profile = name + "-Stock", Title = name + " (moved to stock bodies)", OnlyMapped = true };
                moved.Mappings.AddRange(rules.Mappings);
                moved.SourceDims = rules.GetSourceBody;
                moved.TargetDims = b => { BodyDims d; return Stock.TryGetValue(b, out d) ? d : null; };
                failures += RunOne(src, moved, Path.Combine(outDir, name + "-Stock"));
            }

            Console.WriteLine();
            Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : failures + " CHECK(S) FAILED");
            return failures == 0 ? 0 : 1;
        }

        private static int CheckNumbers()
        {
            foreach (string bad in new[] { "NaN", "Infinity", "-Infinity", "1e999" })
            {
                if (Cfg.TryDouble(bad, out _) || Cfg.Numbers("1, " + bad + ", 3") != null ||
                    ConfigNumber.Single(bad, out _) || Length.TryParse(bad + "km", out _))
                    throw new InvalidDataException("Invalid config value accepted: " + bad);
            }
            if (Length.TryParse("1e307km", out _) ||
                !Length.TryParse("0.25H", out var h) || h.ToMeters(600000,70000) != 17500 ||
                !Length.TryParse("0.02R", out var r) || r.ToMeters(6371000,140000) != 127420 ||
                !Length.TryParse("1.5 km", out var km) || km.Value != 1500 ||
                !ConfigNumber.Single("-2.5e-3", out var f) || f != -0.0025f)
                throw new InvalidDataException("Config units or finite scientific notation");
            Console.WriteLine("Finite numeric inputs and unit conversions passed.");
            return 0;
        }

        private static int RunOne(ImportSource src, ImportOptions opt, string dir)
        {
            ImportResult result = ImportEngine.Run(src, opt);
            int written = ImportEngine.Write(result, dir);
            int rewritten = ImportEngine.Write(result, dir);
            Console.WriteLine("-- profile " + opt.Profile + ": " + result.Bodies.Count + " bodies, " + result.Report.LayerCount
                + " layers, " + written + " files written -> " + dir);

            int failures = 0;
            if (rewritten != 0) { Console.WriteLine("   FAIL: writing the same result again changed " + rewritten + " files"); failures++; }
            if (result.Bodies.Count == 0) Console.WriteLine("   (no bodies; nothing in this source matches the mappings)");

            // Read every generated file back the way the game would and check that it holds together.
            foreach (string file in Directory.GetFiles(dir, "*.cfg"))
            {
                ConfigNode root = ConfigNode.Load(file);
                if (root == null) { Console.WriteLine("   FAIL: unreadable " + file); failures++; continue; }
                foreach (ConfigNode body in root.GetNodes("REATMO_BODY"))
                    failures += CheckBody(body, Path.GetFileName(file));
            }
            return failures;
        }

        private static int CheckBody(ConfigNode body, string file)
        {
            int failures = 0;
            var problems = new List<string>();
            string name = body.GetValue("name");
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(body.GetValue("profile"))) problems.Add("missing name or profile");

            ConfigNode atmo = body.GetNode("ATMOSPHERE");
            if (atmo != null)
            {
                foreach (string medium in new[] { "RAYLEIGH", "MIE" })
                {
                    ConfigNode m = atmo.GetNode(medium);
                    if (m == null) { problems.Add("atmosphere without " + medium); continue; }
                    CheckLength(m, "scaleHeight", problems, medium);
                    if (m.GetValue("zenithOpticalDepth") == null) problems.Add(medium + " without zenithOpticalDepth");
                }
            }

            var layerNames = new HashSet<string>();
            foreach (ConfigNode layer in body.GetNodes("CLOUD_LAYER"))
            {
                string ln = layer.GetValue("name") ?? "?";
                if (!layerNames.Add(ln)) problems.Add("duplicate layer name " + ln);
                bool volumetric = layer.GetValue("type") == "Volumetric";

                foreach (string mapNode in new[] { "COVERAGE", "TYPE_MAP", "COLOR_MAP" })
                {
                    ConfigNode m = layer.GetNode(mapNode);
                    if (m == null) continue;
                    MapSourceConfig parsed = MapSourceConfig.Parse(m, ln + "/" + mapNode, problems);
                    if (!parsed.IsValid) problems.Add(ln + "/" + mapNode + " does not resolve to a texture");
                }

                ConfigNode types = layer.GetNode("TYPES");
                if (volumetric && (types == null || types.GetNodes("TYPE").Length == 0)) problems.Add(ln + ": volumetric layer without cloud types");
                if (types != null)
                {
                    foreach (ConfigNode t in types.GetNodes("TYPE"))
                    {
                        string tn = ln + "/" + (t.GetValue("name") ?? "?");
                        double bottom = CheckLength(t, "bottom", problems, tn), top = CheckLength(t, "top", problems, tn);
                        if (!double.IsNaN(bottom) && !double.IsNaN(top) && top <= bottom) problems.Add(tn + ": top is not above bottom");
                    }
                }
            }

            // Inheritance must be able to overlay a generated config onto itself without changing it.
            ConfigNode merged = ConfigMerge.Merge(body, body);
            if (merged.ToString() != body.ToString()) problems.Add("merging the config with itself changes it");

            foreach (string p in problems)
            {
                Console.WriteLine("   FAIL [" + file + "] " + p);
                failures++;
            }
            return failures;
        }

        private static double CheckLength(ConfigNode node, string key, List<string> problems, string context)
        {
            string raw = node.GetValue(key);
            Length l;
            if (raw == null) { problems.Add(context + ": missing " + key); return double.NaN; }
            if (!Length.TryParse(raw, out l)) { problems.Add(context + ": " + key + " = '" + raw + "' is not a length"); return double.NaN; }
            return l.ToMeters(600000, 70000);
        }
    }
}
