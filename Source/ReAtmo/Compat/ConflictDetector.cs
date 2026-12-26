using System;
using System.Collections.Generic;
using System.IO;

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
            new Rule { Label = "Environmental Visual Enhancements (EVE / Blackrack Volumetric Clouds)", AssemblyName = "EVEManager", PathContains = "EnvironmentalVisualEnhancements" },
        };

        // Optional integrations never block the renderer. Match the loaded
        // plugin, not a config folder or a companion library like FireflyAPI.
        private static readonly Rule[] KnownMods =
        {
            new Rule { Label = "RealisticVolumetricAurorae", AssemblyName = "RealisticVolumetricAurorae" },
            new Rule { Label = "VolumetricExplosionFX", AssemblyName = "VolumetricExplosionFX" },
            new Rule { Label = "VolumetricSmoke", AssemblyName = "VolumetricSmoke" },
            new Rule { Label = "Contrails", AssemblyName = "Contrails" },
            new Rule { Label = "WakeSplashEffects", AssemblyName = "WakeSplashEffects" },
            new Rule { Label = "LowEndVolumetricCloudsMod", AssemblyName = "LowEndVolumetricCloudsMod" },
            new Rule { Label = "JebRaymarchClouds", AssemblyName = "JebRaymarchClouds" },
            new Rule { Label = "PlanetShine", AssemblyName = "PlanetShine" },
            new Rule { Label = "Windy", AssemblyName = "Windy" },
            new Rule { Label = "KerbalWeatherProject", AssemblyName = "KerbalWeatherProject" },
            new Rule { Label = "KerbalWeatherProject_Lite", AssemblyName = "KerbalWeatherProject_Lite" },
            new Rule { Label = "KerbalDynamicsSuite", AssemblyName = "KerbalDynamicsSuite" },
            new Rule { Label = "AdvancedAtmosphereTools", AssemblyName = "AdvancedAtmosphereTools" },
            new Rule { Label = "PlanetFallEffects", AssemblyName = "PlanetFallEffects" },
            new Rule { Label = "WingtipVortex", AssemblyName = "WingtipVortex" },
            new Rule { Label = "GroundEffect", AssemblyName = "GroundEffect" },
            new Rule { Label = "ReentryParticleEffectRenewed", AssemblyName = "ReentryParticleEffectRenewed" },
            new Rule { Label = "GroundBlastFx", AssemblyName = "GroundBlastFx" },
            new Rule { Label = "KerbalFX.ImpactPuffs", AssemblyName = "KerbalFX.ImpactPuffs" },
            new Rule { Label = "KerbalFX.RoverDust", AssemblyName = "KerbalFX.RoverDust" },
            new Rule { Label = "Kopernicus", AssemblyName = "Kopernicus" },
            new Rule { Label = "Principia", AssemblyName = "ksp_plugin_adapter", PathContains = "Principia" },
            new Rule { Label = "TUFX", AssemblyName = "TUFX" },
            new Rule { Label = "FAR", AssemblyName = "FerramAerospaceResearch" },
            new Rule { Label = "ProceduralPyrotechnics", AssemblyName = "ProceduralPyrotechnics", PathContains = "ProceduralPyrotechnics" },
            new Rule { Label = "ProceduralPyrotechnics", AssemblyName = "Procedural Pyrotechnics", PathContains = "Procedural Pyrotechnics" },
            new Rule { Label = "Firefly", AssemblyName = "Firefly" },
            new Rule { Label = "Emberwake", AssemblyName = "Emberwake" },
            new Rule { Label = "Mirage", AssemblyName = "Mirage", PathContains = "Mirage" },
            new Rule { Label = "ShineFix", AssemblyName = "ShineFix", PathContains = "000_ShineFix" },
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

        // Cache the affected settings so UI and logs describe the same scan.
        public static readonly List<KeyValuePair<string,string>> Delegated = new List<KeyValuePair<string,string>>();
        public static readonly List<KeyValuePair<string,string>> Overlaps = new List<KeyValuePair<string,string>>();
        static void WarnIfPresent(string mod, string label)
        {
            if (Has(mod)) Overlaps.Add(new KeyValuePair<string,string>(mod,label));
        }

        static void DelegateIfPresent(string mod, string label)
        {
            if (Has(mod)) Delegated.Add(new KeyValuePair<string,string>(mod,label));
        }

        public static void Scan()
        {
            Overlaps.Clear();
            Delegated.Clear();
            Conflicts.Clear();
            Detected.Clear();
            AllAssemblies.Clear();

            foreach (AssemblyLoader.LoadedAssembly a in AssemblyLoader.loadedAssemblies)
            {
                if (a == null) continue;
                string name = a.name ?? "";
                string path = (a.path ?? "").Replace('\\', '/');
                AllAssemblies.Add(name);

                foreach (Rule r in ConflictRules)
                    if (Matches(r, name, path) && !Conflicts.Contains(r.Label)) Conflicts.Add(r.Label);
                foreach (Rule r in KnownMods)
                    if (Matches(r, name, path) && !Detected.Contains(r.Label)) Detected.Add(r.Label);
            }

            // ShineFix also ships material-only installs without a plugin.
            string root = Path.Combine(KSPUtil.ApplicationRootPath, "GameData");
            if (!Has("ShineFix") && (Directory.Exists(Path.Combine(root, "000_ShineFix")) ||
                Directory.Exists(Path.Combine(root, "000_ShineFixDynamic")))) Detected.Add("ShineFix");
            DelegateIfPresent("RealisticVolumetricAurorae", "set_atmosphere_aurora");
            DelegateIfPresent("VolumetricExplosionFX", "set_environment_explosions");
            DelegateIfPresent("VolumetricSmoke", "set_environment_trailSmoke");
            DelegateIfPresent("Contrails", "set_environment_contrails");
            DelegateIfPresent("WakeSplashEffects", "set_environment_shipFoam");
            WarnIfPresent("LowEndVolumetricCloudsMod", "grp_clouds_volume");
            WarnIfPresent("JebRaymarchClouds", "grp_clouds_volume");
            WarnIfPresent("PlanetShine", "set_atmosphere_moonlight");
            WarnIfPresent("Windy", "set_environment_wind");
            WarnIfPresent("KerbalWeatherProject", "set_environment_wind");
            WarnIfPresent("KerbalWeatherProject_Lite", "set_environment_wind");
            WarnIfPresent("KerbalDynamicsSuite", "set_environment_wind");
            WarnIfPresent("AdvancedAtmosphereTools", "set_environment_wind");
            WarnIfPresent("PlanetFallEffects", "set_environment_weather");
            DelegateIfPresent("WingtipVortex", "set_environment_tipVortices");
            WarnIfPresent("GroundEffect", "set_environment_aeroMode");
            WarnIfPresent("ReentryParticleEffectRenewed", "set_environment_reentryPlasma");
            WarnIfPresent("GroundBlastFx", "set_environment_interaction");
            WarnIfPresent("KerbalFX.ImpactPuffs", "set_environment_interaction");
            WarnIfPresent("KerbalFX.RoverDust", "set_environment_interaction");
            DelegateIfPresent("FAR", "compat_air");
            DelegateIfPresent("Firefly", "set_environment_reentryPlasma");
            DelegateIfPresent("Emberwake", "set_environment_reentryPlasma");
            DelegateIfPresent("ShineFix", "grp_reflections");
            DelegateIfPresent("RaymarchedPlumeTrails", "set_environment_trailSmoke");
            DelegateIfPresent("ProceduralPyrotechnics", "set_environment_explosions");
        }

        private static bool Matches(Rule r, string name, string path)
        {
            if (r.AssemblyName != null && string.Equals(name, r.AssemblyName, StringComparison.OrdinalIgnoreCase)) return true;
            if (r.PathContains != null && path.IndexOf("/" + r.PathContains + "/", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
    }
}
