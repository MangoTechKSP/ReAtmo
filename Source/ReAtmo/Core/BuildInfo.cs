using System.IO;

[assembly: KSPAssembly("ReAtmo", 1, 0)]

namespace ReAtmo
{
    public static class BuildInfo
    {
        public const string Version = "1.3.25";

#if DEBUG
        public const bool IsDebug = true;
#else
        public const bool IsDebug = false;
#endif
    }

    /// <summary>All on-disk locations the mod touches. Everything lives under GameData/ReAtmo.</summary>
    public static class Paths
    {
        private static string root;

        public static string Root
        {
            get
            {
                if (root == null)
                    root = Path.Combine(Path.Combine(KSPUtil.ApplicationRootPath, "GameData"), "ReAtmo");
                return root;
            }
        }

        public static string Shaders { get { return Path.Combine(Root, "Shaders"); } }

        /// <summary>Not scanned by the game database, so writing here never invalidates the ModuleManager cache.</summary>
        public static string PluginData { get { return Path.Combine(Root, "PluginData"); } }

#if DEBUG
        public static string Diag { get { return Path.Combine(PluginData, "diag"); } }
#endif
        public static string SettingsFile { get { return Path.Combine(PluginData, "settings.cfg"); } }

        public static string EnsureDir(string path)
        {
            if (!Directory.Exists(path)) Directory.CreateDirectory(path);
            return path;
        }
    }
}
