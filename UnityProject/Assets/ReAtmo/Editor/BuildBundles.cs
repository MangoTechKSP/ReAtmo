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

            // The Windows bundle carries both D3D11 and OpenGL Core variants, so the OpenGL path
            // can be exercised on Windows with the -force-glcore launch argument.
            ok &= Build(BuildTarget.StandaloneWindows64, "reatmo-windows.bundle",
                new[] { GraphicsDeviceType.Direct3D11, GraphicsDeviceType.OpenGLCore });

            if (BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneLinux64))
                ok &= Build(BuildTarget.StandaloneLinux64, "reatmo-linux.bundle",
                    new[] { GraphicsDeviceType.OpenGLCore });
            else
                Debug.Log("[ReAtmoBuild] Linux build support not installed, skipping reatmo-linux.bundle");

            if (BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneOSX))
                ok &= Build(BuildTarget.StandaloneOSX, "reatmo-macos.bundle",
                    new[] { GraphicsDeviceType.OpenGLCore, GraphicsDeviceType.Metal });
            else
                Debug.Log("[ReAtmoBuild] macOS build support not installed, skipping reatmo-macos.bundle");

            Debug.Log("[ReAtmoBuild] finished, success=" + ok);
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }

        private static bool Build(BuildTarget target, string bundleName, GraphicsDeviceType[] apis)
        {
            try
            {
                PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
                PlayerSettings.SetGraphicsAPIs(target, apis);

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

                string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "../../build/shaders/" + target));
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

                string final = Path.GetFullPath(Path.Combine(outDir, "../" + bundleName));
                File.Copy(built, final, true);
                Debug.Log("[ReAtmoBuild] built " + bundleName + " (" + assets.Count + " assets, "
                    + new FileInfo(final).Length + " bytes) for " + string.Join("+", Array.ConvertAll(apis, a => a.ToString())));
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
