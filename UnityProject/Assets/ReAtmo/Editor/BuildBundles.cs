using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.EditorTools
{
    /// <summary>
    /// Builds one shader bundle per platform into ../build/shaders.
    /// Batch mode entry point: -executeMethod ReAtmo.EditorTools.BuildBundles.BuildAll
    /// </summary>
    public static class BuildBundles
    {
        private const string ShaderRoot = "Assets/ReAtmo/Shaders";

        [MenuItem("ReAtmo/Build Shader Bundles")]
        public static void BuildAll()
        {
            bool ok = true;

            ok &= Build(BuildTarget.StandaloneWindows64, "reatmo-windows.bundle",
                new[] { GraphicsDeviceType.Direct3D11, GraphicsDeviceType.OpenGLCore, GraphicsDeviceType.Vulkan });
            ok &= Build(BuildTarget.StandaloneLinux64, "reatmo-linux.bundle",
                new[] { GraphicsDeviceType.OpenGLCore, GraphicsDeviceType.Vulkan });
            ok &= Build(BuildTarget.StandaloneOSX, "reatmo-macos.bundle",
                new[] { GraphicsDeviceType.Metal, GraphicsDeviceType.OpenGLCore });

            Debug.Log("[ReAtmoBuild] finished, success=" + ok);
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }

        private static bool Build(BuildTarget target, string bundleName, GraphicsDeviceType[] apis)
        {
            try
            {
                string output = Path.GetFullPath(Path.Combine(Application.dataPath, "../../build/shaders"));
                string final = Path.Combine(output, bundleName);
                // deploy.ps1 copies top-level bundles, so retire unsupported targets here too.
                if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, target))
                {
                    File.Delete(final);
                    Debug.Log("[ReAtmoBuild] missing build support for " + target + ", skipping " + bundleName);
                    return target != BuildTarget.StandaloneWindows64;
                }

                PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
                PlayerSettings.SetGraphicsAPIs(target, apis);
                var configured = PlayerSettings.GetGraphicsAPIs(target);
                foreach (var api in apis)
                    if (Array.IndexOf(configured, api) < 0)
                        throw new InvalidOperationException(target + " did not accept " + api);
                string backends = string.Join("+", Array.ConvertAll(configured, a => a.ToString()));
                Debug.Log("[ReAtmoBuild] building " + target + " for " + backends);

                var assets = new List<string>();
                foreach (string guid in AssetDatabase.FindAssets("", new[] { ShaderRoot }))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if(Environment.GetEnvironmentVariable("REATMO_DEV_SHADERS")!="1" &&
                        path.StartsWith(ShaderRoot+"/Debug/",StringComparison.Ordinal)) continue;
                    string ext = Path.GetExtension(path).ToLowerInvariant();
                    if (ext == ".shader" || ext == ".compute" || ext == ".shadervariants")
                        assets.Add(path);
                }
                if (assets.Count == 0)
                {
                    Debug.LogError("[ReAtmoBuild] no shaders found under " + ShaderRoot);
                    return false;
                }

                string outDir = Path.Combine(output, target.ToString());
                Directory.CreateDirectory(outDir);

                var build = new AssetBundleBuild { assetBundleName = bundleName, assetNames = assets.ToArray() };
                AssetBundleManifest manifest = BuildPipeline.BuildAssetBundles(
                    outDir,
                    new[] { build },
                    BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.ForceRebuildAssetBundle,
                    target);

                string built = Path.Combine(outDir, bundleName);
                if (manifest == null || !File.Exists(built))
                {
                    Debug.LogError("[ReAtmoBuild] build failed for " + bundleName);
                    return false;
                }

                File.Copy(built, final, true);
                Debug.Log("[ReAtmoBuild] built " + target + " " + bundleName + " " + backends
                    + " (" + assets.Count + " assets, " + new FileInfo(final).Length + " bytes)");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError("[ReAtmoBuild] exception building " + bundleName + ": " + e);
                return false;
            }
        }
    }
}
