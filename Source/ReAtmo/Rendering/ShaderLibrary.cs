using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ReAtmo.Rendering
{
    /// <summary>Loads the platform shader bundle and hands out shaders and materials by name.</summary>
    public static class ShaderLibrary
    {
        private static readonly Dictionary<string, Shader> shaders = new Dictionary<string, Shader>();
        private static readonly Dictionary<string, ComputeShader> computeShaders = new Dictionary<string, ComputeShader>();

        public static bool Loaded { get; private set; }
        public static string Status { get; private set; } = "not loaded";
        public static int Generation { get; private set; }
        internal static int UnsupportedCount { get; private set; }

        /// <summary>Raised after a (re)load so features can rebuild their materials.</summary>
        public static event Action Reloaded;

        public static bool Load()
        {
            shaders.Clear();
            computeShaders.Clear();
            Loaded = false;
            UnsupportedCount = 0;

            string path = Path.Combine(Paths.Shaders, "reatmo-" + PlatformCaps.BundleSuffix + ".bundle");
            if (!File.Exists(path))
            {
                Status = "bundle missing: " + path;
                Log.Error(Status);
                return false;
            }

            AssetBundle bundle = null;
            try
            {
                bundle = AssetBundle.LoadFromFile(path);
                if (bundle == null)
                {
                    Status = "bundle failed to load: " + path;
                    Log.Error(Status);
                    return false;
                }

                foreach (Shader s in bundle.LoadAllAssets<Shader>())
                {
                    shaders[s.name] = s;
                    if (!s.isSupported)
                    {
                        UnsupportedCount++;
                        Log.Warn("shader not supported on this device: " + s.name);
                    }
                }
                foreach (ComputeShader c in bundle.LoadAllAssets<ComputeShader>())
                    computeShaders[c.name] = c;

                Loaded = shaders.Count > 0;
                Status = shaders.Count + " shaders, " + computeShaders.Count + " compute"
                    + (UnsupportedCount > 0 ? ", " + UnsupportedCount + " unsupported" : "");
                Log.Info("shader bundle loaded (" + Path.GetFileName(path) + "): " + Status);
            }
            catch (Exception e)
            {
                Status = "bundle exception: " + e.Message;
                Log.Exception("ShaderLibrary.Load", e);
            }
            finally
            {
                // Keep the loaded shader objects, release the bundle file itself so it can be replaced on disk.
                if (bundle != null) bundle.Unload(false);
            }

            Generation++;
            if (Reloaded != null) Reloaded();
            return Loaded;
        }

        public static Shader Find(string name)
        {
            Shader s;
            return shaders.TryGetValue(name, out s) ? s : null;
        }

        public static ComputeShader FindCompute(string name)
        {
            ComputeShader c;
            return computeShaders.TryGetValue(name, out c) ? c : null;
        }

        public static Material CreateMaterial(string shaderName)
        {
            Shader s = Find(shaderName);
            if (s == null)
            {
                Log.Error("shader not found in bundle: " + shaderName);
                return null;
            }
            if (!s.isSupported) return null;
            return new Material(s) { hideFlags = HideFlags.HideAndDontSave };
        }

        public static IEnumerable<string> ShaderNames { get { return shaders.Keys; } }
    }
}
