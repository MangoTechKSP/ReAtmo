using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;

namespace ReAtmo.RenderCore
{
    // Two short-wave cascades complement the long gravity swell used for buoyancy.
    internal sealed class OceanSpectrum
    {
        const int Side = 64;
        const int Cascades = 2;
        ComputeShader shader;
        ComputeBuffer rows, field;
        RenderTexture surface;
        int horizontal, vertical, unpack;
        double lastTime;
        Vector4 lastWind;
        float lastGravity;

        public void Configure(ComputeShader program)
        {
            if (program == shader) return;
            Release();
            shader = program;
            if (shader == null) return;
            horizontal = shader.FindKernel("Rows");
            vertical = shader.FindKernel("Columns");
            unpack = shader.FindKernel("Surface");
        }

        public RenderTexture Update(CommandBuffer commands, Vector4 wind, double time, float gravity)
        {
            if (shader == null || !SystemInfo.supportsComputeShaders || !SystemInfo.supports2DArrayTextures ||
                !SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, FormatUsage.LoadStore)) return null;

            bool fresh = surface == null || !surface.IsCreated();
            if (fresh)
            {
                Release();
                surface = new RenderTexture(Side, Side, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
                {
                    name = "ReAtmo short ocean waves",
                    dimension = TextureDimension.Tex2DArray,
                    volumeDepth = Cascades,
                    enableRandomWrite = true,
                    useMipMap = true,
                    autoGenerateMips = false,
                    filterMode = FilterMode.Trilinear,
                    wrapMode = TextureWrapMode.Repeat,
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (!surface.Create()) { Release(); return null; }
                rows = new ComputeBuffer(Side * Side * Cascades, 32);
                field = new ComputeBuffer(Side * Side * Cascades, 32);
            }

            double elapsed = time - lastTime;
            if (!fresh && elapsed >= 0 && elapsed < 1.0 / 48.0 &&
                (wind-lastWind).sqrMagnitude < 0.0001f && gravity == lastGravity) return surface;
            bool reset = fresh || elapsed < 0 || elapsed > 0.5 || gravity != lastGravity;
            lastTime = time;
            lastWind = wind;
            lastGravity = gravity;
            commands.SetComputeVectorParam(shader, "_Wind", wind);
            commands.SetComputeVectorParam(shader, "_OceanTime", new Vector4(
                (float)(time % 256.0), Mathf.Clamp(gravity, 0.1f, 32f),
                reset ? 1f / 30f : (float)elapsed, reset ? 1f : 0f));
            commands.SetComputeBufferParam(shader, horizontal, "_Rows", rows);
            commands.DispatchCompute(shader, horizontal, Side, Cascades, 1);
            commands.SetComputeBufferParam(shader, vertical, "_Rows", rows);
            commands.SetComputeBufferParam(shader, vertical, "_Field", field);
            commands.DispatchCompute(shader, vertical, Side, Cascades, 1);
            commands.SetComputeBufferParam(shader, unpack, "_Field", field);
            commands.SetComputeTextureParam(shader, unpack, "_Ocean", surface);
            commands.DispatchCompute(shader, unpack, Side / 8, Side / 8, Cascades);
            commands.GenerateMips(surface);
            return surface;
        }

        public void Release()
        {
            rows?.Release();
            field?.Release();
            rows = field = null;
            CloudNoise.DestroyTexture(surface);
            surface = null;
        }
    }
}
