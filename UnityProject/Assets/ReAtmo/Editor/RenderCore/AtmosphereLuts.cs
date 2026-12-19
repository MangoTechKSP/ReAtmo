using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    /// <summary>
    /// The two precomputed tables of one atmosphere: transmittance and multiple scattering.
    /// They depend only on the medium, so they are built once and reused until the config changes.
    /// </summary>
    public sealed class AtmosphereLuts
    {
        public const int TransmittanceWidth = 256;
        public const int TransmittanceHeight = 64;
        public const int MultiScatterSize = 32;

        public const string ShaderName = "ReAtmo/Atmosphere/Lut";

        public RenderTexture Transmittance { get; private set; }
        public RenderTexture MultiScatter { get; private set; }

        private static readonly Vector4 LutSize =
            new Vector4(TransmittanceWidth, TransmittanceHeight, MultiScatterSize, MultiScatterSize);

        /// <summary>False before the first build and after the graphics device dropped the textures.</summary>
        public bool IsValid
        {
            get
            {
                return Transmittance != null && Transmittance.IsCreated()
                    && MultiScatter != null && MultiScatter.IsCreated();
            }
        }

        public void Build(Material lutMaterial, AtmosphereMedium medium)
        {
            if (Transmittance == null) Transmittance = Create(TransmittanceWidth, TransmittanceHeight, "ReAtmo transmittance");
            if (MultiScatter == null) MultiScatter = Create(MultiScatterSize, MultiScatterSize, "ReAtmo multiple scattering");
            if (!Transmittance.IsCreated()) Transmittance.Create();
            if (!MultiScatter.IsCreated()) MultiScatter.Create();

            RenderTexture previous = RenderTexture.active;
            var cb = new CommandBuffer { name = "ReAtmo atmosphere tables" };
            try
            {
                var first = new MaterialPropertyBlock();
                medium.Apply(first, 1f);
                first.SetVector(ShaderIds.LutSize, LutSize);
                cb.SetRenderTarget(Transmittance);
                cb.DrawProcedural(Matrix4x4.identity, lutMaterial, 0, MeshTopology.Triangles, 3, 1, first);

                var second = new MaterialPropertyBlock();
                medium.Apply(second, 1f);
                second.SetVector(ShaderIds.LutSize, LutSize);
                second.SetTexture(ShaderIds.TransLut, Transmittance);
                cb.SetRenderTarget(MultiScatter);
                cb.DrawProcedural(Matrix4x4.identity, lutMaterial, 1, MeshTopology.Triangles, 3, 1, second);

                Graphics.ExecuteCommandBuffer(cb);
            }
            finally
            {
                cb.Release();
                RenderTexture.active = previous;
            }
        }

        public void Apply(MaterialPropertyBlock block)
        {
            block.SetVector(ShaderIds.LutSize, LutSize);
            block.SetTexture(ShaderIds.TransLut, Transmittance);
            block.SetTexture(ShaderIds.MsLut, MultiScatter);
        }

        /// <summary>Tables of empty space: full transmittance, no scattering.</summary>
        public static void ApplyVacuum(MaterialPropertyBlock block)
        {
            block.SetVector(ShaderIds.LutSize, new Vector4(4f, 4f, 4f, 4f));
            block.SetTexture(ShaderIds.TransLut, Texture2D.whiteTexture);
            block.SetTexture(ShaderIds.MsLut, Texture2D.blackTexture);
        }

        public void Release()
        {
            Destroy(Transmittance);
            Destroy(MultiScatter);
            Transmittance = null;
            MultiScatter = null;
        }

        private static RenderTexture Create(int width, int height, string name)
        {
            var rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                useMipMap = false,
                autoGenerateMips = false,
                hideFlags = HideFlags.HideAndDontSave
            };
            rt.Create();
            return rt;
        }

        private static void Destroy(RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            if (Application.isPlaying) Object.Destroy(rt);
            else Object.DestroyImmediate(rt);
        }
    }
}
