using System;
using ReAtmo.RenderCore;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ReAtmo.EditorTools
{
    internal static class StormReadbackTest
    {
        internal static void Run(Material volume, Material atmosphere, AtmosphereMedium medium, string output)
        {
            Shader shader = Shader.Find("Hidden/ReAtmo/Test/StormReadback");
            if (shader == null || !shader.isSupported) throw new Exception("Missing storm readback test shader");
            var material = new Material(shader);
            var commands = new CommandBuffer { name = "ReAtmo storm readback test" };
            RenderTexture previous = RenderTexture.active;
            try
            {
                TestFormat(material, commands, RenderTextureFormat.ARGB32);
                if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf))
                    TestFormat(material, commands, RenderTextureFormat.ARGBHalf);
                if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLCore && !SystemInfo.supportsAsyncGPUReadback)
                    TestWeatherBake(volume, atmosphere, medium, output);
                Debug.Log($"[ReAtmoTest] storm readback passed on {SystemInfo.graphicsDeviceType}, async support {SystemInfo.supportsAsyncGPUReadback}");
            }
            finally
            {
                RenderTexture.active = previous;
                commands.Release();
                Object.DestroyImmediate(material);
            }
        }

        private static void TestWeatherBake(Material volume, Material atmosphere, AtmosphereMedium medium, string output)
        {
            var field = new StormField();
            var layer = new VolumeCloudLayer
            {
                ShapeSizeKm = 4.2f, DetailSizeKm = 0.36f, Density = 5f,
                Flat = new FlatCloudLayer { AltitudeKm = 4, ThicknessKm = 3.5f, Coverage = 0.94f,
                    WeatherTypes = true, Seed = 3.4f, Evolution = 0.4f, BaseFrequency = 6.5f }
            };
            var chart = new RenderTexture(StormField.Side, StormField.Side, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var pixels = new Texture2D(StormField.Side, StormField.Side, TextureFormat.RGBA32, false, true);
            var commands = new CommandBuffer { name = "ReAtmo native storm chart" };
            RenderTexture previous = RenderTexture.active;
            try
            {
                float radius = medium.GroundRadius;
                var view = new PlanetView
                {
                    Name = "Kerbin", RadiusKm = radius, Medium = medium,
                    CameraPosKm = Vector3.up * (radius + 1.7f), WorldToBody = Matrix4x4.identity,
                    Time = 390, GroundKelvin = 286, SunDir = new Vector3(0.31f, 0.9f, 0.3f).normalized,
                    StormLayer = layer
                };
                layer.Flat.ShellRadiusM = (radius + layer.Flat.AltitudeKm) * 1000f;
                VolumeCloudPass.EnsureCoverage(volume, layer, view.Time, 512);
                field.UpdateSynchronousReadback(true, view.Time);
                float beforeBake = Time.realtimeSinceStartup;
                field.Bake(commands, atmosphere, view);
                if (view.RainMap == null) throw new Exception("Native storm bake missing");
                Graphics.ExecuteCommandBuffer(commands);
                field.UpdateSynchronousReadback(true, view.Time, Time.frameCount + 1, beforeBake + 0.1f);
                Graphics.Blit(view.RainMap, chart);
                RenderTexture.active = chart;
                pixels.ReadPixels(new Rect(0, 0, StormField.Side, StormField.Side), 0, 0, false);
                var expected = pixels.GetRawTextureData<Color32>();
                int wetCells = 0;
                for (int y = 1; y < StormField.Side - 1; y++)
                    for (int x = 1; x < StormField.Side - 1; x++)
                    {
                        var point = new Vector3(y + 0.5f - StormField.Side / 2f, 0, x + 0.5f - StormField.Side / 2f)
                            * (StormField.Span / StormField.Side) + Vector3.up * radius;
                        Color32 raw = expected[y * StormField.Side + x];
                        var target = new Vector4(raw.r, raw.g, raw.b, raw.a) / 255f;
                        Vector4 sample = field.Sample(point);
                        if ((target - sample).sqrMagnitude > 4f / (255 * 255))
                            throw new Exception($"Native storm chart differs at {x},{y}: expected {target}, read {sample}");
                        if (raw.r > 2) wetCells++;
                    }
                if (wetCells == 0) throw new Exception("Expected native storm precipitation");
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(output, "storm-readback-weather.png"), pixels.EncodeToPNG());
                Debug.Log($"[ReAtmoTest] native storm bake field matched {(StormField.Side - 2) * (StormField.Side - 2)} cells, wet={wetCells}");
            }
            finally
            {
                RenderTexture.active = previous;
                commands.Release();
                field.Clear();
                layer.Release();
                Object.DestroyImmediate(chart);
                Object.DestroyImmediate(pixels);
            }
        }

        private static void TestFormat(Material material, CommandBuffer commands, RenderTextureFormat format)
        {
            var source = new RenderTexture(StormField.Side, StormField.Side, 0, format, RenderTextureReadWrite.Linear);
            var field = new StormField();
            var centre = new Vector3(16, 240, -12);
            Vector3 Point(int x, int y) => centre + new Vector3(x + 0.5f - StormField.Side / 2f, 0,
                y + 0.5f - StormField.Side / 2f) * (StormField.Span / StormField.Side);
            bool Stage(double time, int frame, float now) => field.StageSynchronousReadback(commands, source,
                centre, Vector3.right, Vector3.forward, time, frame, now);
            void Execute()
            {
                RenderTexture previous = RenderTexture.active;
                try { Graphics.ExecuteCommandBuffer(commands); }
                finally { RenderTexture.active = previous; commands.Clear(); }
            }

            try
            {
                if (!source.Create()) throw new Exception("Cannot create storm chart in " + format);
                if (Stage(91, 10, 3)) throw new Exception("Readback staged without demand");
                field.UpdateSynchronousReadback(true, 91, 10, 3);
                commands.SetRenderTarget(source);
                commands.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3);
                if (!Stage(91, 10, 3) || Stage(91, 10, 3)) throw new Exception("Invalid staging count");
                Execute();
                field.UpdateSynchronousReadback(true, 91, 10, 3);
                if (field.Sample(Point(27, 16)) != Vector4.zero) throw new Exception("Same-frame storm readback");

                var watch = System.Diagnostics.Stopwatch.StartNew();
                field.UpdateSynchronousReadback(true, 92, 11, 3.1f);
                watch.Stop();
                foreach (int x in new[] { 2, 27, 53 })
                    foreach (int y in new[] { 4, 16, 59 })
                    {
                        var expected = new Vector4(x < 8 ? 0 : 3*x, 3*y + 1, (x + 2*y) % 67 + 50, 249 - y) / 255f;
                        Vector4 actual = field.Sample(Point(x, y));
                        if ((actual - expected).sqrMagnitude > 4f / (255 * 255))
                            throw new Exception($"{format} storm chart mismatch at {x},{y}: {actual}, expected {expected}");
                    }
                if (!field.DropDrawRequired(Point(2, 4))) throw new Exception("Sync chart culled GPU rain");
                if (Stage(92, 11, 3.1f)) throw new Exception("Readback cadence ignored");
                if (!Stage(93, 12, 5)) throw new Exception("No subsequent readback staged");
                Execute();
                field.UpdateSynchronousReadback(true, 80, 13, 5.1f);
                if (field.Sample(Point(27, 16)) != Vector4.zero) throw new Exception("Rewind used a stale chart");
                if (!Stage(100, 20, 7)) throw new Exception("No chart staged after rewind");
                Execute();
                field.UpdateSynchronousReadback(true, 300, 21, 7.1f);
                if (field.Sample(Point(27, 16)) != Vector4.zero) throw new Exception("Time jump used a stale chart");

                if (!Stage(301, 22, 9)) throw new Exception("No chart staged after time jump");
                Execute();
                field.Clear();
                field.UpdateSynchronousReadback(true, 302, 23, 9.1f);
                if (field.Sample(Point(27, 16)) != Vector4.zero) throw new Exception("Clear retained a pending chart");
                field.UpdateSynchronousReadback(false, 302, 24, 9.2f);
                if (Stage(302, 24, 9.2f)) throw new Exception("Readback staged after demand ended");
                Debug.Log($"[ReAtmoTest] storm readback {format} orientation matched; synchronous read {watch.Elapsed.TotalMilliseconds:F2} ms");
            }
            finally
            {
                field.Clear();
                Object.DestroyImmediate(source);
            }
        }
    }
}
