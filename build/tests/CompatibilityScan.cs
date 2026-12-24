// Compile alongside Source/ReAtmo/Compat/ConflictDetector.cs without KSP assemblies.
using System;
using System.Collections.Generic;
using System.IO;
using ReAtmo.Compat;

static class AssemblyLoader
{
    public sealed class LoadedAssembly { public string name, path; }
    public static readonly List<LoadedAssembly> loadedAssemblies = new List<LoadedAssembly>();
}

static class KSPUtil
{
    public static readonly string ApplicationRootPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
}

static class CompatibilityScan
{
    static void Add(string name, string path = null)
    {
        AssemblyLoader.loadedAssemblies.Add(new AssemblyLoader.LoadedAssembly { name = name, path = path });
    }

    static void Expect(int blocked, int handedOff, int warnings)
    {
        ConflictDetector.Scan();
        if (ConflictDetector.Conflicts.Count != blocked || ConflictDetector.Delegated.Count != handedOff ||
            ConflictDetector.Overlaps.Count != warnings) throw new Exception("Unexpected compatibility classification");
        AssemblyLoader.loadedAssemblies.Clear();
    }

    static void Main()
    {
        Add("FireflyAPI", @"C:\KSP\GameData\FireflyAPI\Plugins\FireflyAPI.dll");
        Add("FireflyInstallChecker", "GameData/Firefly/Plugins/FireflyInstallChecker.dll");
        Add("Kopernicus"); Add("ScattererConfig"); Add("EVEManagerHelper"); Add("FARPart");
        Add("TUFX"); Add("TUFX");
        Expect(0,0,0);
        if (!ConflictDetector.Has("TUFX") || ConflictDetector.Has("Firefly") || ConflictDetector.Has("FAR"))
            throw new Exception("Partial mod or companion library misclassified");
        Add("SCATTERER"); Add("scatterer"); Add("EVEManager");
        Add("Atmosphere", @"GameData\environmentalvisualenhancements\Plugins\Atmosphere.dll");
        Expect(2,0,0);
        Add("Clouds", "GameData/EnvironmentalVisualEnhancements/Plugins/Clouds.dll");
        Expect(1,0,0);
        foreach (string mod in new[] { "FerramAerospaceResearch", "Firefly", "ShineFix", "RaymarchedPlumeTrails",
            "ProceduralPyrotechnics", "RealisticVolumetricAurorae", "VolumetricExplosionFX", "VolumetricSmoke",
            "Contrails", "WakeSplashEffects" }) { Add(mod); Add(mod); }
        Expect(0,10,0);
        if (!ConflictDetector.Has("FAR")) throw new Exception("FAR missing");
        foreach (string mod in new[] { "LowEndVolumetricCloudsMod", "JebRaymarchClouds", "PlanetShine", "Windy",
            "KerbalWeatherProject", "KerbalWeatherProject_Lite", "KerbalDynamicsSuite", "AdvancedAtmosphereTools",
            "PlanetFallEffects", "WingtipVortex", "GroundEffect", "ReentryParticleEffectRenewed", "GroundBlastFx",
            "KerbalFX.ImpactPuffs", "KerbalFX.RoverDust" }) { Add(mod); Add(mod); }
        Expect(0,0,15);
        Expect(0,0,0);
        if (ConflictDetector.Detected.Count != 0) throw new Exception("Stale scan");
        Console.WriteLine("Compatibility cases passed");
    }
}
