using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace ReAtmo.RenderCore
{
    // RAV2: gzip-compressed, delta-coded isolines. Each level is an even/odd
    // compound path, so holes, islands and paths touching the dateline survive.
    // Rasterize directly into a linear RG texture, never a frame-by-frame SVG.
    public static class VectorWeatherMap
    {
        public static Texture2D Decode(byte[] data, string name, int maxWidth = 16384)
        {
            using (var input = new BinaryReader(new BufferedStream(
                new GZipStream(new MemoryStream(data), CompressionMode.Decompress), 65536)))
            {
                uint version = input.ReadUInt32();
                if (version != 0x32564152 && version != 0x31564152) throw new InvalidDataException("Invalid RAV header");
                int grid = input.ReadUInt16(), levels = input.ReadByte();
                if (grid < 64 || grid > 16384 || levels < 2 || levels > 32)
                    throw new InvalidDataException("Invalid vector weather dimensions");
                int width = Mathf.Min(maxWidth, SystemInfo.maxTextureSize, grid);
                if (width < 2 || !SystemInfo.SupportsTextureFormat(TextureFormat.RG16))
                    throw new NotSupportedException("RG16 weather textures unavailable");
                int height = width / 2;
                float scale = (float)width / grid;
                var rows = new List<int>[height];
                for (int i = 0; i < height; i++) rows[i] = new List<int>();
                var pixels = new byte[width * height * 2];
                int vertices = 0, crossings = 0;
                for (int level = 0; level < levels; level++)
                {
                    int channel = input.ReadByte(), value = input.ReadByte(), count = input.ReadInt32();
                    if (channel > 1 || count < 0 || count > 500000) throw new InvalidDataException("Invalid vector level");
                    for (int j = 0; j < count; j++)
                    {
                        int n = input.ReadInt32();
                        if (n < 3 || n > 24000000 - vertices) throw new InvalidDataException("Invalid vector path");
                        vertices += n;
                        int x0 = 0, y0 = 0, firstX = 0, firstY = 0;
                        for (int k = 0; k <= n; k++)
                        {
                            int x, y;
                            if (k == n) { x = firstX; y = firstY; }
                            else
                            {
                                int code = k == 0 || version == 0x31564152 ? 255 : input.ReadByte();
                                if (code == 255) { x = input.ReadUInt16(); y = input.ReadUInt16(); }
                                else if (code < 225) { x = x0 + code / 15 - 7; y = y0 + code % 15 - 7; }
                                else throw new InvalidDataException("Invalid vector displacement");
                            }
                            if (x < 0 || y < 0 || x > grid || y > grid / 2) throw new InvalidDataException("Vector outside map");
                            if (k == 0) { firstX = x; firstY = y; }
                            else if (y != y0)
                            {
                                // Coordinates denote source pixel edges. Scan at
                                // destination pixel centres, with half-open edges.
                                float ax = x0 * scale - 0.5f;
                                float ay = y0 * scale - 0.5f;
                                float by = y * scale - 0.5f;
                                int lo = Mathf.CeilToInt(Mathf.Min(ay, by)), hi = Mathf.CeilToInt(Mathf.Max(ay, by));
                                crossings += hi - lo;
                                if (crossings > 46000000) throw new InvalidDataException("Vector map too complex");
                                float slope = (float)(x - x0) / (y - y0);
                                for (int row = lo; row < hi; row++)
                                    rows[row].Add(Mathf.Clamp(Mathf.CeilToInt(ax + slope * (row - ay)), 0, width));
                            }
                            x0 = x; y0 = y;
                        }
                    }
                    for (int y = 0; y < height; y++)
                    {
                        var spans = rows[y];
                        if ((spans.Count & 1) != 0) throw new InvalidDataException("Open vector path");
                        spans.Sort();
                        int start = (height - 1 - y) * width * 2 + channel;
                        for (int i = 0; i < spans.Count; i += 2)
                            for (int x = spans[i]; x < spans[i + 1]; x++)
                                pixels[start + x * 2] = (byte)value;
                        spans.Clear();
                    }
                }
                if (input.BaseStream.ReadByte() != -1) throw new InvalidDataException("Trailing vector data");
                // Vector contours are simplified separately at the two ends
                // of a row. Share a quarter of their difference before mip
                // generation so the wrap has no preferred contour direction.
                // Preserve the exact row sum in both liquid and ice channels.
                for (int row = 0; row < pixels.Length; row += width * 2)
                    for (int c = row; c < row + 2; ++c)
                    {
                        int last = c + (width - 1) * 2;
                        int transfer = (pixels[last] - pixels[c]) / 4;
                        pixels[c] = (byte)(pixels[c] + transfer);
                        pixels[last] = (byte)(pixels[last] - transfer);
                    }

                var map = new Texture2D(width, height, TextureFormat.RG16, true, true)
                {
                    name = name, wrapModeU = TextureWrapMode.Repeat, wrapModeV = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave
                };
                try
                {
                    map.SetPixelData(pixels, 0);
                    map.Apply(true, true);
                    return map;
                }
                catch
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(map);
                    else UnityEngine.Object.DestroyImmediate(map);
                    throw;
                }
            }
        }
    }
}
