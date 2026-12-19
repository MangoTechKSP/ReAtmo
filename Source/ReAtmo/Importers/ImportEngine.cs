using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ReAtmo.Importers
{
    /// <summary>
    /// Turns the foreign configs in an <see cref="ImportSource"/> into ReAtmo body configs filed under one
    /// profile. Importing the same source twice with different options (as written, or moved onto other
    /// bodies) simply yields two profiles the player can switch between.
    /// </summary>
    public static class ImportEngine
    {
        public const int ConfigVersion = 1;

        public static ImportResult Run(ImportSource src, ImportOptions opt)
        {
            var result = new ImportResult();
            var report = new ImportReport { SourceName = src.Name, Profile = opt.Profile, SkippedPatchNodes = src.SkippedPatchNodes };
            result.Report = report;
            foreach (string e in src.ReadErrors) report.General.Add("could not read " + e);

            // Group the source by the body each node was written for, keeping first-seen order.
            var order = new List<string>();
            var clouds = new Dictionary<string, List<ConfigNode>>();
            var atmos = new Dictionary<string, ConfigNode>();
            foreach (ConfigNode obj in src.CloudObjects)
            {
                string body = Cfg.Value(obj, "body");
                if (body == null) { report.General.Add("a cloud layer without a body was skipped: " + (Cfg.Value(obj, "name") ?? "?")); continue; }
                if (!clouds.ContainsKey(body)) clouds[body] = new List<ConfigNode>();
                clouds[body].Add(obj);
                if (!order.Contains(body)) order.Add(body);
            }
            foreach (ConfigNode atmo in src.AtmoNodes)
            {
                string body = Cfg.Value(atmo, "name");
                if (body == null) continue;
                if (atmos.ContainsKey(body)) report.General.Add("more than one atmosphere for " + body + "; the last one is used");
                atmos[body] = atmo;
                if (!order.Contains(body)) order.Add(body);
            }

            var mapBySource = new Dictionary<string, BodyMapping>();
            foreach (BodyMapping m in opt.Mappings) mapBySource[m.Source] = m;
            var usedTargets = new HashSet<string>();

            foreach (string sourceBody in order)
            {
                BodyMapping mapping;
                mapBySource.TryGetValue(sourceBody, out mapping);
                if (mapping == null && opt.OnlyMapped) continue;

                string target = mapping != null ? mapping.Target : sourceBody;
                if (!usedTargets.Add(target))
                {
                    report.General.Add(sourceBody + " also maps to " + target + ", which is already taken; skipped");
                    continue;
                }

                var rep = new BodyReport { SourceBody = sourceBody, TargetBody = target };
                rep.Scale = ResolveScale(mapping, sourceBody, target, opt, rep);

                var node = new ConfigNode("REATMO_BODY");
                node.AddValue("name", target);
                node.AddValue("profile", opt.Profile);
                node.AddValue("version", ConfigVersion.ToString());
                node.AddValue("importedFrom", src.Name + (target != sourceBody ? " (" + sourceBody + ")" : ""));

                ConfigNode atmo;
                if (atmos.TryGetValue(sourceBody, out atmo))
                {
                    node.AddNode(ScattererAtmoConverter.Convert(atmo, rep.Scale, rep));
                    rep.HasAtmosphere = true;
                }

                List<ConfigNode> layers;
                if (clouds.TryGetValue(sourceBody, out layers))
                {
                    var names = new HashSet<string>();
                    foreach (ConfigNode obj in layers)
                    {
                        ConfigNode layer = EveCloudConverter.Convert(obj, src, rep.Scale, rep);
                        if (layer == null) continue;
                        // Layer names identify layers when configs inherit from each other, so they must be unique.
                        string baseName = layer.GetValue("name"), unique = baseName;
                        for (int i = 2; !names.Add(unique); i++) unique = baseName + "-" + i;
                        if (unique != baseName) layer.SetValue("name", unique);
                        node.AddNode(layer);
                    }
                }

                rep.Seal();
                result.Bodies.Add(node);
                report.Bodies.Add(rep);
            }

            var profile = new ConfigNode("REATMO_PROFILE");
            profile.AddValue("name", opt.Profile);
            profile.AddValue("title", string.IsNullOrEmpty(opt.Title) ? opt.Profile : opt.Title);
            profile.AddValue("source", src.Name);
            profile.AddValue("priority", opt.Priority.ToString());
            result.Profile = profile;
            return result;
        }

        private static double ResolveScale(BodyMapping mapping, string sourceBody, string target, ImportOptions opt, BodyReport rep)
        {
            if (mapping == null) return 1.0;
            if (mapping.LengthScale > 0)
            {
                rep.ScaleOrigin = "set in the body mapping";
                return mapping.LengthScale;
            }

            BodyDims s = opt.SourceDims != null ? opt.SourceDims(sourceBody) : null;
            BodyDims t = opt.TargetDims != null ? opt.TargetDims(target) : null;
            if (s != null && t != null && s.AtmosphereHeight > 0 && t.AtmosphereHeight > 0)
            {
                rep.ScaleOrigin = "atmosphere depth " + Cfg.Num(t.AtmosphereHeight / 1000.0) + " km on " + target
                    + " / " + Cfg.Num(s.AtmosphereHeight / 1000.0) + " km on " + sourceBody;
                return t.AtmosphereHeight / s.AtmosphereHeight;
            }

            rep.ScaleOrigin = "sizes of " + (s == null ? sourceBody : target) + " unknown, so lengths were left unscaled";
            rep.Note("no length scale could be derived for " + sourceBody + " -> " + target + "; add the missing body size to the import rules or set lengthScale in the mapping");
            return 1.0;
        }

        // ------------------------------------------------------------------ output

        /// <summary>
        /// Writes one cfg per body plus the profile and the report into <paramref name="dir"/>. Files whose
        /// content did not change are left untouched, so re-importing an unchanged source does not cause the
        /// game to rebuild its config cache. Returns the number of files written.
        /// </summary>
        public static int Write(ImportResult result, string dir)
        {
            Directory.CreateDirectory(dir);
            int written = 0;
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string header = "// Generated by the ReAtmo importer from: " + result.Report.SourceName + "\n"
                + "// Re-running the import overwrites this file. To customise, copy it into another profile\n"
                + "// or write a config that uses  inherit = <Body>@" + result.Report.Profile + "\n";

            string profilePath = Path.Combine(dir, "_profile.cfg");
            if (WriteIfChanged(profilePath, header + Wrap(result.Profile))) written++;
            keep.Add(profilePath);

            foreach (ConfigNode body in result.Bodies)
            {
                string path = Path.Combine(dir, SafeFileName(body.GetValue("name")) + ".cfg");
                if (WriteIfChanged(path, header + Wrap(body))) written++;
                keep.Add(path);
            }

            // Bodies that are no longer produced by this source must not linger from an earlier import.
            foreach (string old in Directory.GetFiles(dir, "*.cfg"))
            {
                if (keep.Contains(old)) continue;
                File.Delete(old);
                written++;
            }

            // The report is a .txt so the game does not try to load it as a config.
            File.WriteAllText(Path.Combine(dir, "import-report.txt"), result.Report.ToText(), new UTF8Encoding(false));
            return written;
        }

        private static string Wrap(ConfigNode node)
        {
            // ConfigNode.ToString() prints the node with its own name and braces.
            return node.ToString().Replace("\r\n", "\n") + "\n";
        }

        private static bool WriteIfChanged(string path, string content)
        {
            if (File.Exists(path) && File.ReadAllText(path) == content) return false;
            File.WriteAllText(path, content, new UTF8Encoding(false));
            return true;
        }

        private static string SafeFileName(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name ?? "body")
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            return sb.Length > 0 ? sb.ToString() : "body";
        }
    }
}
