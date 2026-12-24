using System;
using System.IO;
using System.Collections.Generic;
using ReAtmo.RenderCore;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ReAtmo.EditorTools
{
    internal static class CloudUniformTest
    {
        internal static void Run(string output, Material flat, Material volume)
        {
            var owned = new List<Object>();
            var cb = new CommandBuffer { name = "Cloud uniform isolation" };
            var previous = RenderTexture.active;
            RenderTexture Target(int w, int h, RenderTextureFormat fmt, Color color)
            {
                var t = new RenderTexture(w, h, 0, fmt, RenderTextureReadWrite.Linear);
                owned.Add(t);
                if (!t.Create()) throw new Exception("RT allocation");
                RenderTexture.active = t;
                GL.Clear(false, true, color);
                RenderTexture.active = previous;
                return t;
            }
            byte[] Read(RenderTexture rt, TextureFormat fmt)
            {
                var pixels = new Texture2D(rt.width, rt.height, fmt, false, true);
                try
                {
                    RenderTexture.active = rt;
                    pixels.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
                    pixels.Apply(false);
                    return pixels.GetRawTextureData();
                }
                finally { RenderTexture.active = previous; Object.DestroyImmediate(pixels); }
            }
            try
            {
                var go = new GameObject("Cloud uniform camera");
                owned.Add(go);
                var cam = go.AddComponent<Camera>();
                cam.enabled = false;
                cam.cullingMask = 0;
                cam.allowHDR = true;
                cam.allowMSAA = false;
                cam.fieldOfView = 44;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.014f, 0.076f, 0.13f, 1);
                var color = Target(241, 137, RenderTextureFormat.ARGBHalf, Color.black);
                cam.targetTexture = color;
                var mask = Target(2, 2, RenderTextureFormat.ARGB32, Color.white);
                var gray = Target(64, 64, RenderTextureFormat.ARGB32, new Color(0.56f, 0.38f, 0, 1));
                var dark = Target(64, 64, RenderTextureFormat.ARGB32, Color.black);
                var full = Target(64, 64, RenderTextureFormat.ARGB32, Color.white);
                var pv = new PlanetView { Name = "Kerbin", RadiusKm = 600, Medium = AtmosphereMedium.Vacuum(600),
                    CameraPosKm = Vector3.forward * 600.2f, SunDir = Vector3.forward, Time = 0 };
                var s = new PassSettings { Steps = 16, Exposure = 8, HdrTarget = true, CloudDetail = true, CloudShadows = true };
                var high = new FlatCloudLayer { AltitudeKm = 10, ShellRadiusM = 610000, WeatherTypes = true,
                    AnnualWeather = true, Cirrus = true, BakedWeather = gray, Tint = Color.cyan, Opacity = 0.44f, Erosion = 0 };
                var low = new FlatCloudLayer { AltitudeKm = 4, ShellRadiusM = 604000, CoverageMap = Texture2D.whiteTexture,
                    BakedWeather = gray, BakedWeatherTime = -120, Erosion = 0, Opacity = 0.47f, Tint = Color.red };
                var surface = new FlatCloudLayer { AltitudeKm = 2, ShellRadiusM = 602000, WeatherTypes = true,
                    SurfaceClimate = true, SurfaceColor = Texture2D.whiteTexture, Opacity = 0.12f };
                var absent = new FlatCloudLayer { AltitudeKm = 1, ShellRadiusM = 601000, WeatherTypes = true,
                    Opacity = 0.13f, Seed = 2 };
                var proxy = new FlatCloudLayer { VolumeProxy = true, CoverageMap = Texture2D.whiteTexture, Erosion = 0 };
                var tiled = new VolumeCloudLayer { Flat = low, Coverage = full, BakedPhase = 0, LocalTile = dark,
                    TileFrame = Matrix4x4.identity, BottomKm = 1, ThicknessKm = 2, ShapeSizeKm = 0.12f, Density = 0.8f };
                var plain = new VolumeCloudLayer { Flat = high, Coverage = full, BakedPhase = 0,
                    BottomKm = 4, ThicknessKm = 2, ShapeSizeKm = 0.12f, Density = 0.9f };
                var skip = new VolumeCloudLayer { Flat = absent };
                var layers = new[] { high, low, surface, absent };
                void ClearLists() { pv.Clouds.Clear(); pv.Volumes.Clear(); pv.SunOccluders.Clear(); }
                void Occlude() => PlanetPasses.DrawCloudOcclusion(cb, flat, volume, pv, cam, s, Vector3.forward, 0.00465f);
                void Prepare()
                {
                    ClearLists();
                    pv.Clouds.AddRange(layers);
                    pv.Volumes.Add(skip);
                    pv.Volumes.Add(tiled);
                    pv.Volumes.Add(plain);
                    pv.SunOccluders.Add(proxy);
                    pv.SunOccluders.AddRange(layers);
                }
                byte[][] Capture(bool grouped)
                {
                    cb.Clear();
                    PlanetPasses.SetCamera(cb, cam, s);
                    if (grouped) { Prepare(); PlanetPasses.DrawClouds(cb, flat, pv, cam, s); }
                    else foreach (var layer in layers)
                    {
                        ClearLists(); pv.Clouds.Add(layer);
                        PlanetPasses.DrawClouds(cb, flat, pv, cam, s);
                    }
                    cb.SetRenderTarget(mask);
                    cb.ClearRenderTarget(false, true, Color.white);
                    if (grouped) Occlude();
                    else
                    {
                        ClearLists(); pv.Volumes.Add(tiled); Occlude();
                        ClearLists(); pv.Volumes.Add(plain); Occlude();
                        foreach (var layer in layers) { ClearLists(); pv.SunOccluders.Add(layer); Occlude(); }
                    }
                    cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                    cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                    try { cam.Render(); }
                    finally { cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, cb); }
                    return new[] { Read(color, TextureFormat.RGBAHalf), Read(mask, TextureFormat.RGBA32) };
                }
                bool Same(byte[] a, byte[] b)
                {
                    if (a.Length != b.Length) return false;
                    for (int i = 0; i < a.Length; ++i) if (a[i] != b[i]) return false;
                    return true;
                }
                var solo = Capture(false);
                var batch = Capture(true);
                if (batch[0].Length != 241 * 137 * 8 || batch[1].Length != 16 ||
                    !Same(solo[0], batch[0]) || !Same(solo[1], batch[1])) throw new Exception("Batch differs from isolated draws");
                low.BakedWeatherTime = 0;
                var stale = Capture(true);
                low.BakedWeatherTime = -120;
                if (Same(batch[0], stale[0]) || Same(batch[1], stale[1])) throw new Exception("Insensitive baked-weather control");
                plain.LocalTile = dark; plain.TileFrame = Matrix4x4.identity;
                var wrongTile = Capture(true);
                plain.LocalTile = null;
                if (Same(batch[1], wrongTile[1])) throw new Exception("Insensitive tile control");
                proxy.VolumeProxy = false;
                var wrongProxy = Capture(true);
                proxy.VolumeProxy = true;
                if (Same(batch[1], wrongProxy[1])) throw new Exception("Insensitive proxy control");
                File.WriteAllBytes(Path.Combine(output, "cloud-uniforms.rgba16f"), batch[0]);
                File.WriteAllBytes(Path.Combine(output, "cloud-mask.rgba8"), batch[1]);
                Debug.Log("[ReAtmoTest] cloud-uniforms: exact colour and flare mask, controls passed");
                if (VolumeCloudPass.MomentFormat(false) != RenderTextureFormat.ARGBHalf ||
                    VolumeCloudPass.MomentFormat(true) != RenderTextureFormat.RGHalf)
                    throw new Exception("Cloud moment format fallback");
                if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf))
                {
                    // Compare the actual march pass on both MRT layouts. The far
                    // layer must be attenuated by the near fragment's source alpha.
                    var light = Target(241, 137, RenderTextureFormat.ARGBHalf, Color.black);
                    var wide = Target(241, 137, VolumeCloudPass.MomentFormat(false), Color.black);
                    var compact = Target(241, 137, VolumeCloudPass.MomentFormat(true), Color.black);
                    var vs = new VolumeSettings { Steps = 36, Downscale = 1, LightSteps = 2 };
                    tiled.LocalTile = null;
                    low.Coverage = high.Coverage = 1;
                    plain.Density = tiled.Density = 1.5f;
                    // Compare two live blocks, keeping wake uploads active on the
                    // camera path. Density consumers must see identical fields.
                    var cameraInputs = new MaterialPropertyBlock();
                    var densityInputs = new MaterialPropertyBlock();
                    pv.WakeCount = pv.WakeNodes.Length;
                    VolumeCloudPass.FillLayer(cameraInputs, pv, tiled, vs);
                    VolumeCloudPass.FillDensityLayer(densityInputs, pv, tiled, vs);
                    if (cameraInputs.GetInt("_RV_WakeCount") != pv.WakeCount ||
                        densityInputs.GetInt("_RV_WakeCount") != 0 ||
                        cameraInputs.GetVector(ShaderIds.VolMarch).w <= 0 ||
                        densityInputs.GetVector(ShaderIds.VolMarch).w != 0 ||
                        cameraInputs.GetVector(ShaderIds.VolMarch).z != densityInputs.GetVector(ShaderIds.VolMarch).z ||
                        cameraInputs.GetVector(ShaderIds.VolShell) != densityInputs.GetVector(ShaderIds.VolShell) ||
                        cameraInputs.GetVector(ShaderIds.VolNoise) != densityInputs.GetVector(ShaderIds.VolNoise) ||
                        cameraInputs.GetTexture(ShaderIds.VolCoverageMap) != densityInputs.GetTexture(ShaderIds.VolCoverageMap) ||
                        cameraInputs.GetMatrix(ShaderIds.VolWorldToLayer) != densityInputs.GetMatrix(ShaderIds.VolWorldToLayer))
                        throw new Exception("Cloud density inputs or camera-only bindings diverged");

                    // Alternate the order after warmup. Timings are diagnostic
                    // only, so contention on a shared machine cannot fail CI.
                    const int bindingCount = 2048;
                    long TimeBindings(bool camera)
                    {
                        var block = camera ? cameraInputs : densityInputs;
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        for (int j = 0; j < bindingCount; j++)
                        {
                            if (camera) VolumeCloudPass.FillLayer(block, pv, tiled, vs);
                            else VolumeCloudPass.FillDensityLayer(block, pv, tiled, vs);
                        }
                        return clock.ElapsedTicks;
                    }
                    TimeBindings(true);
                    TimeBindings(false);
                    long[] fullTimes = new long[9], densityTimes = new long[9];
                    for (int run = 0; run < fullTimes.Length; run++)
                    {
                        bool first = (run & 1) == 0;
                        (first ? fullTimes : densityTimes)[run] = TimeBindings(first);
                        (first ? densityTimes : fullTimes)[run] = TimeBindings(!first);
                    }
                    Array.Sort(fullTimes);
                    Array.Sort(densityTimes);
                    double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                    Debug.Log($"[ReAtmoTest] {bindingCount} layer bindings median full={fullTimes[4]*ms:F3}ms density={densityTimes[4]*ms:F3}ms");
                    pv.WakeCount = 0;
                    byte[] March(RenderTexture target, bool far, bool near)
                    {
                        cb.Clear();
                        PlanetPasses.SetCamera(cb, cam, s);
                        PlanetPasses.FillCommon(pv, cam, s);
                        cb.SetRenderTarget(new RenderTargetIdentifier[] { light, target }, light);
                        cb.ClearRenderTarget(false, true, Color.black);
                        void Draw(VolumeCloudLayer layer)
                        {
                            VolumeCloudPass.FillLayer(PlanetPasses.block, pv, layer, vs);
                            cb.DrawProcedural(Matrix4x4.identity, volume, 1, MeshTopology.Triangles, 3, 1, PlanetPasses.block);
                        }
                        if (far) Draw(plain);
                        if (near) Draw(tiled);
                        cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                        cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                        try { cam.Render(); }
                        finally { cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, cb); }
                        return Read(target, TextureFormat.RGBAHalf);
                    }
                    var farOnly = March(wide, true, false);
                    var nearOnly = March(wide, false, true);
                    var both = March(wide, true, true);
                    var packed = March(compact, true, true);
                    int mixed = 0;
                    for (int i = 0; i < both.Length; i += 8)
                    {
                        for (int j = i; j < i + 4; j++)
                            if (both[j] != packed[j]) throw new Exception("RGHalf cloud moment mismatch at byte " + j);
                        if (BitConverter.ToUInt16(nearOnly, i + 2) > 0 && BitConverter.ToUInt16(farOnly, i + 2) > 0 &&
                            BitConverter.ToUInt16(both, i + 2) > BitConverter.ToUInt16(nearOnly, i + 2) &&
                            BitConverter.ToUInt16(nearOnly, i + 6) < 0x3c00) mixed++;
                    }
                    if (mixed < 100) throw new Exception("Insufficient overlapping cloud fragments: " + mixed);
                    Debug.Log("[ReAtmoTest] cloud moments exact, mixed pixels=" + mixed);
                }
                cam.targetTexture = null;
            }
            finally
            {
                cb.Release();
                RenderTexture.active = previous;
                foreach (var item in owned) Object.DestroyImmediate(item);
            }
        }
    }
}
