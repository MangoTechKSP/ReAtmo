using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Rendering
{
    /// <summary>Graphics capabilities, read once at startup. Features branch on these instead of on the OS.</summary>
    public static class PlatformCaps
    {
        public static GraphicsDeviceType Api;
        public static bool IsDirect3D;
        public static bool IsOpenGL;
        public static bool IsMetal;
        public static bool ReversedZ;
        public static bool ComputeShaders;
        public static bool Textures3D;
        public static bool TextureArrays;
        public static bool FloatRenderTargets;
        public static int MaxTextureSize;
        public static int GraphicsMemoryMB;
        public static ColorSpace ColorSpace;

        public static void Detect()
        {
            Api = SystemInfo.graphicsDeviceType;
            IsDirect3D = Api == GraphicsDeviceType.Direct3D11 || Api == GraphicsDeviceType.Direct3D12;
            IsOpenGL = Api == GraphicsDeviceType.OpenGLCore;
            IsMetal = Api == GraphicsDeviceType.Metal;
            ReversedZ = SystemInfo.usesReversedZBuffer;
            ComputeShaders = SystemInfo.supportsComputeShaders;
            Textures3D = SystemInfo.supports3DTextures;
            TextureArrays = SystemInfo.supports2DArrayTextures;
            FloatRenderTargets = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf);
            MaxTextureSize = SystemInfo.maxTextureSize;
            GraphicsMemoryMB = SystemInfo.graphicsMemorySize;
            ColorSpace = QualitySettings.activeColorSpace;
        }

        /// <summary>Suffix of the shader bundle built for this platform.</summary>
        public static string BundleSuffix
        {
            get
            {
                switch (Application.platform)
                {
                    case RuntimePlatform.LinuxPlayer: return "linux";
                    case RuntimePlatform.OSXPlayer: return "macos";
                    default: return "windows";
                }
            }
        }

        public static string Summary
        {
            get
            {
                return Api + ", reversedZ=" + ReversedZ + ", compute=" + ComputeShaders + ", tex3D=" + Textures3D
                    + ", texArray=" + TextureArrays + ", halfRT=" + FloatRenderTargets + ", maxTex=" + MaxTextureSize
                    + ", vram=" + GraphicsMemoryMB + "MB, colorSpace=" + ColorSpace;
            }
        }
    }
}
