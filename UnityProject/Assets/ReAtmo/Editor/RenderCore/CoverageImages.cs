using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    // No CPU readback or changes to the sampler state of shared game textures.
    public static class CoverageImages
    {
        public const string ShaderName = "ReAtmo/Clouds/MapImport";

        public static Texture2D Decode(byte[] data, string name)
        {
            Texture2D tex = null;
            try
            {
                if (name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
                {
                    if (data.Length < 128 || BitConverter.ToUInt32(data, 0) != 0x20534444 ||
                        BitConverter.ToInt32(data, 4) != 124) throw new InvalidDataException("Invalid DDS header");
                    uint code = BitConverter.ToUInt32(data, 84);
                    if (code != 0x31545844 && code != 0x35545844)
                        throw new InvalidDataException("Loose DDS requires DXT1 or DXT5");
                    int w = BitConverter.ToInt32(data, 16), h = BitConverter.ToInt32(data, 12);
                    int limit = Mathf.Min(16384, SystemInfo.maxTextureSize);
                    if (w < 1 || h < 1 || w > limit || h > limit) throw new InvalidDataException("Invalid DDS dimensions");
                    bool dxt1 = code == 0x31545844;
                    int size = ((w + 3) / 4) * ((h + 3) / 4) * (dxt1 ? 8 : 16);
                    if (size > data.Length - 128) throw new InvalidDataException("Truncated DDS");
                    // Upload directly from the payload without a second managed allocation.
                    tex = new Texture2D(w, h, dxt1 ? TextureFormat.DXT1 : TextureFormat.DXT5, false, true);
                    var pin=System.Runtime.InteropServices.GCHandle.Alloc(data,System.Runtime.InteropServices.GCHandleType.Pinned);
                    try { tex.LoadRawTextureData(IntPtr.Add(pin.AddrOfPinnedObject(),128),size); }
                    finally { pin.Free(); }
                    tex.Apply(false, true);
                }
                else
                {
                    tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, true);
                    if (!tex.LoadImage(data, true)) throw new InvalidDataException("Invalid PNG/JPEG coverage");
                }
                tex.name = name;
                tex.wrapModeU = TextureWrapMode.Repeat;
                tex.wrapModeV = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Trilinear;
                return tex;
            }
            catch
            {
                if (tex != null)
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(tex);
                    else UnityEngine.Object.DestroyImmediate(tex);
                }
                throw;
            }
        }

        public static Vector4 Mask(char channel)
        {
            switch (channel)
            {
                case 'G': return new Vector4(0, 1, 0, 0);
                case 'B': return new Vector4(0, 0, 1, 0);
                case 'A': return new Vector4(0, 0, 0, 1);
                default: return new Vector4(1, 0, 0, 0);
            }
        }

        // Tiles are ordered from the north-west corner, one row at a time.
        // The result has one data channel regardless of the source format.
        public static RenderTexture Assemble(Material material, Texture[] parts, int columns, int rows,
            bool cube, char channel, bool clamp)
        {
            if (material == null || parts.Length == 0 || columns < 1 || rows < 1 ||
                (cube ? parts.Length != 6 : (long)columns * rows != parts.Length))
                throw new InvalidDataException("Invalid coverage grid");
            int w = parts[0].width, h = parts[0].height;
            foreach (var tex in parts)
                if (tex.width != w || tex.height != h || (cube && w != h))
                    throw new InvalidDataException("Inconsistent tile dimensions or non-square cube face");
            int maxSize = Mathf.Min(16384, SystemInfo.maxTextureSize);
            int width = checked(w * (cube ? 4 : columns));
            int height = checked(h * (cube ? 2 : rows));
            float scale = Mathf.Min(1f, (float)maxSize / Mathf.Max(width, height));
            width = Mathf.Max(1, Mathf.RoundToInt(width * scale));
            height = Mathf.Max(1, Mathf.RoundToInt(height * scale));
            var format = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8)
                ? RenderTextureFormat.R8 : RenderTextureFormat.ARGB32;
            var output = new RenderTexture(width, height, 0, format, RenderTextureReadWrite.Linear)
            {
                name = "ReAtmo imported coverage", useMipMap = true, autoGenerateMips = false,
                wrapModeU = clamp ? TextureWrapMode.Clamp : TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
            var previous = RenderTexture.active;
            var cb = new CommandBuffer { name = "ReAtmo assemble coverage" };
            try
            {
                if (!output.Create()) throw new InvalidDataException("Coverage texture allocation failed");
                cb.SetRenderTarget(output);
                cb.ClearRenderTarget(false, true, Color.black);
                var props = new MaterialPropertyBlock();
                props.SetVector(ShaderIds.Channel, Mask(channel));
                for (int i = 0; i < parts.Length; i++)
                {
                    if (!cube)
                    {
                        int x = i % columns, y = rows - 1 - i / columns;
                        int left = x * width / columns, bottom = y * height / rows;
                        cb.SetViewport(new Rect(left, bottom, (x + 1) * width / columns - left, (y + 1) * height / rows - bottom));
                    }
                    props.SetTexture(ShaderIds.InputMap, parts[i]);
                    props.SetFloat(ShaderIds.Face, cube ? i : -1);
                    cb.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3, 1, props);
                }
                cb.GenerateMips(output);
                Graphics.ExecuteCommandBuffer(cb);
                return output;
            }
            catch
            {
                CloudNoise.DestroyTexture(output);
                throw;
            }
            finally
            {
                cb.Release();
                RenderTexture.active = previous;
            }
        }
    }
}
