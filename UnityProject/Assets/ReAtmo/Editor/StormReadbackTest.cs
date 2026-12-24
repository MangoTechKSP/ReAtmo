using System;
using ReAtmo.RenderCore;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ReAtmo.EditorTools
{
    internal static class StormReadbackTest
    {
        internal static void TestFunnelCells()
        {
            // Fixed opportunities at two different scales, plus a custom
            // large planet and a retrograde world across the longitude seam.
            void At(string name, double radius, double period, double time, double longitude, double meridian)
            {
                var cells = new TornadoCells(name, radius, period, time, 0, longitude, meridian);
                if (!cells.Next(out var hit) || !(hit.z > 0.6f)) throw new Exception("No funnel candidate for " + name);
                var wrapped = new TornadoCells(name, radius, period, time, 0, longitude - 360, meridian);
                if (!wrapped.Next(out var repeat) || !hit.Equals(repeat))
                    throw new Exception("Wrapped longitude changed a funnel");
                var later = new TornadoCells(name, radius, period, time + 601, 0, longitude, meridian);
                if (later.Next(out _)) throw new Exception("Expected a quiet interval after the funnel");
                var replay = new TornadoCells(name, radius, period, time, 0, longitude, meridian);
                if (!replay.Next(out var restored) || !hit.Equals(restored))
                    throw new Exception("Rewind changed a funnel");
            }
            At("Kerbin", 600, 21600, 303000, 0, -60);
            At("Laythe", 500, 52980, 157860, 0, -60);
            At("Scaled", 6000, 86400, 14220, 0, -60);
            At("Retro", 140, -3200, 27300, 179.9, 239.9);
            var morning = new TornadoCells("Kerbin", 600, 21600, 303000, 0, 0, 60);
            if (morning.Next(out _)) throw new Exception("Expected a weaker morning window");
            if (TornadoCells.Strength(Vector4.one, 280) != 1 ||
                TornadoCells.Strength(new Vector4(0.46f,1,0,1), 280) != 0 ||
                TornadoCells.Strength(new Vector4(1,1,0,0.4f), 280) != 0 ||
                TornadoCells.Strength(Vector4.one, 274) != 0 ||
                TornadoCells.Height(1.5f,6.2f,0) != 0 || TornadoCells.Height(1.5f,6.2f,2700) != 0 ||
                TornadoCells.Height(1.5f,6.2f,1850) != 0 || TornadoCells.Height(1.05f,6.2f,100) < 1)
                throw new Exception("Invalid storm, temperature or lowland filter");

            // RGBA8 rain scales with thickness. A broad rain sheet must fail
            // even at maximal precipitation, as must missing wind and edge taps.
            var laythe = new Vector4(148f/255,0,0,1);
            if (TornadoCells.ProxyCore(laythe,2.34f) != 1 || TornadoCells.ProxyCore(laythe,3.96f) != 0 ||
                TornadoCells.ProxyCore(new Vector4(125f/255,0,0,1),2.34f) != 0 ||
                TornadoCells.ProxyCore(new Vector4(126f/255,0,0,1),2.34f) <= 0 ||
                TornadoCells.ProxyCore(new Vector4(0.45f,0,0,1),2) != 0 ||
                TornadoCells.ProxyCore(new Vector4(1,0,0,0.52f),3.96f) != 0 ||
                TornadoCells.ProxyCore(Vector4.one,3.96f) != 1 ||
                TornadoCells.ProxyGain(0.16f,0) != 0 || TornadoCells.ProxyGain(0.16f,5) != 0 ||
                TornadoCells.ProxyGain(0.06f,8) != 0 || TornadoCells.ProxyGain(0.16f,8) != 1)
                throw new Exception("Invalid Default funnel rain or speed shear");
            const int side = StormField.Side;
            var chart = new Color32[side*side];
            for (int i=0; i<chart.Length; i++) chart[i] = new Color32(255,0,0,255);
            if (StormField.DepthContrast(chart,31.5f,31.5f,1) != 0)
                throw new Exception("Uniform storm read as a localized core");
            // One dark tap in a 2x2 footprint contributes 1/16 of the mean.
            chart[31*side+34].a = 0;
            chart[32*side+5].a = chart[(side-7)*side+32].a = 0;
            if (StormField.DepthContrast(chart,31.5f,31.5f,1) != 0.0625f ||
                StormField.DepthContrast(chart,2.99f,32,1) != 0 ||
                StormField.DepthContrast(chart,32,side-4,1) != 0)
                throw new Exception("Incorrect storm contrast or chart boundary");
        }

        internal static void Run(Material volume, Material atmosphere, AtmosphereMedium medium, string output)
        {
            TestFunnelCells();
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
                if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLCore || SystemInfo.supportsAsyncGPUReadback)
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
                field.Bake(commands, atmosphere, view);
                if (view.RainMap == null) throw new Exception("Native storm bake missing");
                float recorded = Time.realtimeSinceStartup;
                if (field.Recent(layer, view.Time, recorded, view.CameraPosKm)) throw new Exception("Unsubmitted chart accepted");
                Graphics.ExecuteCommandBuffer(commands);
                if (SystemInfo.supportsAsyncGPUReadback)
                {
                    AsyncGPUReadback.WaitAllRequests();
                    float delay = Time.realtimeSinceStartup - recorded;
                    Debug.Log("[ReAtmoTest] Initial chart completion after " + delay + " s");
                    // Cold software Vulkan may spend the lifetime of a chart
                    // compiling the first dispatch. Check expiry, then demand
                    // a fresh readback from the same field without clearing it.
                    if (delay > 4)
                    {
                        field.AdvanceTime(view.Time, Time.realtimeSinceStartup);
                        if (field.Recent(layer, view.Time, Time.realtimeSinceStartup, view.CameraPosKm))
                            throw new Exception("Stale cold-start chart accepted");
                        commands.Clear();
                        field.Bake(commands, atmosphere, view);
                        Graphics.ExecuteCommandBuffer(commands);
                        AsyncGPUReadback.WaitAllRequests();
                    }
                    recorded = Time.realtimeSinceStartup;
                }
                else field.UpdateSynchronousReadback(true, view.Time, Time.frameCount + 1, recorded);
                if (!field.Recent(layer, view.Time, recorded, view.CameraPosKm) ||
                    field.Recent(new VolumeCloudLayer(), view.Time, recorded, view.CameraPosKm) ||
                    field.Recent(layer, view.Time - 1, recorded, view.CameraPosKm) ||
                    field.Recent(layer, view.Time + 13, recorded, view.CameraPosKm) ||
                    field.Recent(layer, view.Time, recorded + 5, view.CameraPosKm) ||
                    field.Recent(layer, view.Time, recorded, -view.CameraPosKm))
                    throw new Exception("Wrong weather chart freshness, layer or location");
                Graphics.Blit(view.RainMap, chart);
                RenderTexture.active = chart;
                pixels.ReadPixels(new Rect(0, 0, StormField.Side, StormField.Side), 0, 0, false);
                var expected = pixels.GetRawTextureData<Color32>();
                int wetCells = 0;
                Vector3 wetPoint = Vector3.zero;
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
                        if (raw.r > 2) { wetCells++; wetPoint = point; }
                        if (field.Sample(-point) != Vector4.zero || field.DepthContrast(-point, 1) != 0)
                            throw new Exception("Weather chart wrapped onto the far hemisphere");
                    }
                if (wetCells == 0) throw new Exception("Expected native storm precipitation");
                if (!field.DropDrawRequired(-view.CameraPosKm) ||
                    !field.DropDrawRequired(view.CameraPosKm + Vector3.right * StormField.Span))
                    throw new Exception("An unrelated chart culled precipitation");
                void CheckInvalid(string reason)
                {
                    if (field.Recent(layer, view.Time, recorded, view.CameraPosKm) ||
                        !field.DropDrawRequired(view.CameraPosKm)) throw new Exception("Stale precipitation after " + reason);
                    if (field.Sample(wetPoint) != Vector4.zero) throw new Exception("Stale sample after " + reason);
                }
                field.AdvanceTime(view.Time + 1, recorded + 5);
                CheckInvalid("readback expiration");
                if (SystemInfo.supportsAsyncGPUReadback)
                {
                    // Drop an unsubmitted request, then rewind while the older
                    // request is still outstanding. The next bake must not wait for it.
                    commands.Clear();
                    view.Time += 2;
                    field.Bake(commands, atmosphere, view);
                    commands.Clear();
                    view.Time -= 1;
                    field.Prepare(layer, view.Time, Time.realtimeSinceStartup);
                    field.Bake(commands, atmosphere, view);
                    Graphics.ExecuteCommandBuffer(commands);
                    AsyncGPUReadback.WaitAllRequests();
                    recorded = Time.realtimeSinceStartup;
                    if (!field.Recent(layer, view.Time, recorded, view.CameraPosKm))
                        throw new Exception("Abandoned readback blocked the new timeline");
                    field.AdvanceTime(view.Time + 121, recorded);
                    CheckInvalid("forward jump");
                }
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(output, "storm-readback-weather.png"), pixels.EncodeToPNG());
                // At 60 degrees north on Earth the seasonal term should change the
                // precipitation phase, even with the same local thermometer.
                field.Clear();
                view.Name = "Earth";
                view.RadiusKm = 6371;
                view.Medium = new AtmosphereMedium { GroundRadius = view.RadiusKm, Height = 125 };
                view.CameraPosKm = new Vector3(0.5f, 0.8660254f, 0) * (view.RadiusKm + 1.7f);
                layer.Flat.ShellRadiusM = (view.RadiusKm + layer.Flat.AltitudeKm) * 1000f;
                layer.Release();
                VolumeCloudPass.EnsureCoverage(volume, layer, view.Time, 512);
                view.GroundKelvin = 300;
                int Accumulated(bool winter, bool checkSnow)
                {
                    view.Season = new Vector4(winter ? -0.398f : 0.398f, 1, 1.7f, 0);
                    view.Time += 60;
                    commands.Clear();
                    field.Bake(commands, atmosphere, view);
                    Graphics.ExecuteCommandBuffer(commands);
                    if (SystemInfo.supportsAsyncGPUReadback) AsyncGPUReadback.WaitAllRequests();
                    Graphics.Blit(view.RainMap, chart);
                    RenderTexture.active = chart;
                    pixels.ReadPixels(new Rect(0, 0, StormField.Side, StormField.Side), 0, 0, false);
                    var data = pixels.GetRawTextureData<Color32>();
                    int count = 0;
                    for (int i = 0; i < data.Length; i++)
                        if ((checkSnow ? data[i].b : data[i].g) > 2) count++;
                    return count;
                }
                Accumulated(false, false); // The first bake only initializes the chart.
                int summerWater = Accumulated(false, false);
                int summerSnow = Accumulated(false, true);
                int winterSnow = Accumulated(true, true);
                Debug.Log($"[ReAtmoTest] seasonal storm summer water={summerWater}, summer snow={summerSnow}, winter snow={winterSnow}");
                if (summerWater == 0 || summerSnow != 0 || winterSnow == 0)
                    throw new Exception("Missing seasonal rain or snow accumulation");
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
            var layer = new VolumeCloudLayer();
            var centre = new Vector3(16, 240, -12);
            Vector3 Point(int x, int y) => centre + new Vector3(x + 0.5f - StormField.Side / 2f, 0,
                y + 0.5f - StormField.Side / 2f) * (StormField.Span / StormField.Side);
            bool Stage(double time, int frame, float now) => field.StageSynchronousReadback(commands, source,
                centre, Vector3.right, Vector3.forward, time, frame, now, layer);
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
                if (!field.Recent(layer, 92, 3.1f, centre)) throw new Exception("Opt-in chart not available to funnels");
                foreach (int x in new[] { 2, 27, 53 })
                    foreach (int y in new[] { 4, 16, 59 })
                    {
                        var expected = new Vector4(x < 8 ? 0 : 3*x, 3*y + 1, (x + 2*y) % 67 + 50, 249 - y) / 255f;
                        Vector4 actual = field.Sample(Point(x, y));
                        if ((actual - expected).sqrMagnitude > 4f / (255 * 255))
                            throw new Exception($"{format} storm chart mismatch at {x},{y}: {actual}, expected {expected}");
                    }
                if (!field.DropDrawRequired(Point(2, 4))) throw new Exception("Sync chart culled GPU rain");
                if (field.Sample(Point(27, 16) - Vector3.up * 480) != Vector4.zero)
                    throw new Exception("Sync chart wrapped to the far hemisphere");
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
                if (field.Recent(layer, 302, 9.2f, centre)) throw new Exception("Opt-out retained a chart");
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
