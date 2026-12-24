using System;
using System.Collections.Generic;

namespace ReAtmo.Compat
{
    /// <summary>
    /// Looks at the plugins the game has loaded. ReAtmo replaces the atmosphere and clouds outright, so it
    /// refuses to run next to another mod doing the same. Config-only folders of those mods are fine;
    /// they are import sources, not conflicts.
    /// </summary>
    public static class ConflictDetector
    {
        private struct Rule
        {
            public string Label;
            public string AssemblyName;
            public string PathContains;
        }

        private static readonly Rule[] ConflictRules =
        {
            new Rule { Label = "Scatterer", AssemblyName = "scatterer" },
            new Rule { Label = "Environmental Visual Enhancements", AssemblyName = "EVEManager", PathContains = "EnvironmentalVisualEnhancements" },
        };

        // Assembly names below are best guesses until each mod has been installed and checked against the
        // assembly list in the diagnostics report. They only feed logging and the status panel for now.
        private static readonly Rule[] KnownMods =
        {
            new Rule { Label = "Kopernicus", AssemblyName = "Kopernicus" },
            new Rule { Label = "Principia", AssemblyName = "ksp_plugin_adapter", PathContains = "Principia" },
            new Rule { Label = "TUFX", AssemblyName = "TUFX" },
            new Rule { Label = "ProceduralPyrotechnics", AssemblyName = "ProceduralPyrotechnics", PathContains = "ProceduralPyrotechnics" },
            new Rule { Label = "ProceduralPyrotechnics", AssemblyName = "Procedural Pyrotechnics", PathContains = "Procedural Pyrotechnics" },
            new Rule { Label = "Firefly", AssemblyName = "Firefly", PathContains = "Firefly" },
            new Rule { Label = "Mirage", AssemblyName = "Mirage", PathContains = "Mirage" },
            new Rule { Label = "ShineFix", PathContains = "000_ShineFix" },
            new Rule { Label = "ShineFix", PathContains = "000_ShineFixDynamic" },
            new Rule { Label = "Deferred", AssemblyName = "Deferred" },
            new Rule { Label = "Parallax", AssemblyName = "Parallax" },
            new Rule { Label = "Parallax", AssemblyName = "ParallaxContinued", PathContains = "ParallaxContinued" },
            new Rule { Label = "Waterfall", AssemblyName = "Waterfall" },
            new Rule { Label = "RaymarchedPlumeTrails", AssemblyName = "RaymarchedPlumeTrails", PathContains = "RaymarchedPlumeTrails" },
            new Rule { Label = "ModuleManager", AssemblyName = "ModuleManager" },
            new Rule { Label = "Harmony", AssemblyName = "0Harmony" },
        };

        /// <summary>Mods ReAtmo cannot run alongside. Non-empty means ReAtmo stays off.</summary>
        public static readonly List<string> Conflicts = new List<string>();

        /// <summary>Other mods that were recognised, for the compatibility adapters and the status panel.</summary>
        public static readonly List<string> Detected = new List<string>();

        public static readonly List<string> AllAssemblies = new List<string>();

        public static bool Has(string label) { return Detected.Contains(label); }

        public static void Scan()
        {
            Conflicts.Clear();
            Detected.Clear();
            AllAssemblies.Clear();

            foreach (AssemblyLoader.LoadedAssembly a in AssemblyLoader.loadedAssemblies)
            {
                string name = a.name ?? "";
                string path = (a.path ?? "").Replace('\\', '/');
                AllAssemblies.Add(name);

                foreach (Rule r in ConflictRules)
                    if (Matches(r, name, path) && !Conflicts.Contains(r.Label)) Conflicts.Add(r.Label);
                foreach (Rule r in KnownMods)
                    if (Matches(r, name, path) && !Detected.Contains(r.Label)) Detected.Add(r.Label);
            }
        }

        private static bool Matches(Rule r, string name, string path)
        {
            if (r.AssemblyName != null && string.Equals(name, r.AssemblyName, StringComparison.OrdinalIgnoreCase)) return true;
            if (r.PathContains != null && path.IndexOf("/" + r.PathContains + "/", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
    }
}
