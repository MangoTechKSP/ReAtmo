using System;
using System.Collections.Generic;
using System.IO;
using ReAtmo.Config;
using ReAtmo.UI;

namespace ReAtmo.Importers
{
    /// <summary>
    /// The in-game side of importing: finds sources, runs the converters, writes the result under
    /// GameData/ReAtmo/Imported/&lt;profile&gt;/ and reloads configs so the new profile is usable at once.
    /// </summary>
    public static class ImportRunner
    {
        /// <summary>Name of the source made of whatever EVE and Scatterer configs the game itself has loaded.</summary>
        public const string InstalledSourceName = "Installed";

        public static readonly List<ImportSource> Sources = new List<ImportSource>();
        public static string LastSummary { get; private set; }
        public static string LastOutputDir { get; private set; }

        public static string ImportedRoot { get { return Path.Combine(Paths.Root, "Imported"); } }

        /// <summary>Looks for importable configs: those loaded by the game, plus any extra folders named in dev.cfg.</summary>
        public static void Scan()
        {
            Sources.Clear();

            // Everything the game database holds, after ModuleManager has applied its patches. This is the
            // same data the original mods would see, whichever packs it came from.
            var installed = new ImportSource(InstalledSourceName);
            try
            {
                foreach (string type in new[] { "EVE_CLOUDS", "Scatterer_atmosphere", "EVE_TEXTURE_CONFIG" })
                {
                    foreach (ConfigNode n in GameDatabase.Instance.GetConfigNodes(type))
                        installed.AddTopLevel(n);
                }
            }
            catch (Exception e)
            {
                installed.ReadErrors.Add(e.Message);
                Log.Exception("ImportRunner.Scan", e);
            }
            if (!installed.IsEmpty) Sources.Add(installed);

#if DEBUG
            foreach (KeyValuePair<string, string> extra in DevConfig.ImportSources)
            {
                ImportSource src = ImportSource.FromDirectory(extra.Key, extra.Value);
                foreach (string err in src.ReadErrors) Log.Warn("import source " + extra.Key + ": " + err);
                if (!src.IsEmpty) Sources.Add(src);
            }
#endif

            Log.Info("import sources found: " + Sources.Count);
        }

        public static ImportRules LoadRules()
        {
            var rules = new ImportRules();
            try
            {
                foreach (ConfigNode n in GameDatabase.Instance.GetConfigNodes(ImportRules.NodeName)) rules.Add(n);
            }
            catch (Exception e)
            {
                Log.Exception("ImportRunner.LoadRules", e);
            }
            return rules;
        }

        /// <summary>
        /// Imports one source. As written: every body keeps its name and scale. Moved: bodies are renamed and
        /// rescaled through the body mappings in the import rules, for use in a different planet system.
        /// </summary>
        public static string Import(ImportSource src, bool moveToThisSystem)
        {
            try
            {
                ImportRules rules = LoadRules();
                var opt = new ImportOptions();
                if (moveToThisSystem)
                {
                    opt.Profile = src.Name + "-Moved";
                    opt.Title = src.Name + " " + Loc.T("imp_suffix_moved");
                    opt.OnlyMapped = true;
                    opt.Mappings.AddRange(rules.Mappings);
                    opt.Priority = 40;
                }
                else
                {
                    opt.Profile = src.Name;
                    opt.Title = src.Name == InstalledSourceName ? Loc.T("imp_title_installed") : src.Name;
                }
                opt.TargetDims = GameBodyDims;
                opt.SourceDims = name => GameBodyDims(name) ?? rules.GetSourceBody(name);

                ImportResult result = ImportEngine.Run(src, opt);

                if (moveToThisSystem)
                {
                    // Only keep bodies that actually exist here; the point of moving is to land on real bodies.
                    result.Bodies.RemoveAll(b => GameBodyDims(b.GetValue("name")) == null);
                    result.Report.Bodies.RemoveAll(b => GameBodyDims(b.TargetBody) == null);
                }
                if (result.Bodies.Count == 0)
                {
                    LastSummary = Loc.T("imp_nothing", src.Name);
                    Log.Info("import " + opt.Profile + ": nothing to import");
                    return LastSummary;
                }

                string dir = Path.Combine(ImportedRoot, opt.Profile);
                int written = ImportEngine.Write(result, dir);
                LastOutputDir = dir;
                LastSummary = Loc.T("imp_done", opt.Profile, result.Bodies.Count, result.Report.LayerCount);
                Log.Info("import " + opt.Profile + ": " + result.Bodies.Count + " bodies, " + result.Report.LayerCount
                    + " layers, " + written + " files changed -> " + dir);

                ConfigDatabase.Load(false);
            }
            catch (Exception e)
            {
                LastSummary = Loc.T("imp_failed") + " " + e.Message;
                Log.Exception("import " + src.Name, e);
            }
            return LastSummary;
        }

        private static BodyDims GameBodyDims(string name)
        {
            if (FlightGlobals.fetch == null || FlightGlobals.Bodies == null) return null;
            CelestialBody b = FlightGlobals.GetBodyByName(name);
            if (b == null) return null;
            return new BodyDims { Radius = b.Radius, AtmosphereHeight = b.atmosphere ? b.atmosphereDepth : 0.0 };
        }
    }
}
