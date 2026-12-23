using System;
using System.Collections.Generic;
using System.IO;
using ReAtmo.RenderCore;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ReAtmo.EditorTools
{
    internal static class IceHaloTest
    {
        const int W = 320, H = 180;
        const float Bin = 0.25f;
        sealed class Frame
        {
            public byte[] Raw;
            public Color[] Pixels, Light;
        }

        internal static void Run(string folder, bool reference)
        {
            var resources = new List<Object>();
            var cb = new CommandBuffer { name = "Ice halo HDR comparison" };
            var previous = RenderTexture.active;
            var luts = new AtmosphereLuts();
            var history = new CloudHistory();
            Material Mat(string key)
            {
                Shader shader = Shader.Find(key);
                if (!shader || !shader.isSupported) throw new Exception("Unsupported " + key);
                var m = new Material(shader);
                resources.Add(m);
                return m;
            }
            RenderTexture Target(int w, int h, int depth)
            {
                var rt = new RenderTexture(w, h, depth, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
                resources.Add(rt);
                if (!rt.Create() || rt.format != RenderTextureFormat.ARGBHalf) throw new Exception("Need ARGBHalf");
                return rt;
            }
            try
            {
                var air = Mat(PlanetPasses.AtmosphereShader);
                var flat = Mat(PlanetPasses.FlatCloudShader);
                var volume = Mat(VolumeCloudPass.ShaderName);
                CloudNoise.Build(Mat(CloudNoise.ShaderName));
                if (!CloudNoise.IsValid) throw new Exception("Cloud noise unavailable");
                var medium = new AtmosphereMedium
                {
                    GroundRadius = 600, Height = 70, LimbHaze = 0.021f,
                    RayleighScattering = new Vector3(0.0464f, 0.1085f, 0.2648f) / 5.6f, RayleighScaleHeight = 5.6f,
                    MieScattering = Vector3.one * (0.0048f / 0.84f), MieExtinction = Vector3.one * 0.012f,
                    MieScaleHeight = 0.84f, Absorption = new Vector3(0.00975f, 0.0175f, 0.0026f) / 16.1f,
                    AbsorptionCenter = 17.5f, AbsorptionHalfWidth = 16.1f
                };
                luts.Build(Mat(AtmosphereLuts.ShaderName), medium);
                if (!luts.IsValid) throw new Exception("Missing atmosphere tables");
                var go = new GameObject("Ice halo test camera");
                resources.Add(go);
                var cam = go.AddComponent<Camera>();
                cam.enabled = false;
                cam.cullingMask = 0;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.allowHDR = true;
                cam.allowMSAA = false;
                cam.renderingPath = RenderingPath.Forward;
                cam.fieldOfView = 60;
                cam.nearClipPlane = 0.2f;
                cam.farClipPlane = 250000;
                cam.transform.SetPositionAndRotation(Vector3.up * 200, Quaternion.Euler(-43, 0, 0));
                var target = Target(W, H, 24);
                var light = Target(W, H, 0);
                cam.targetTexture = target;
                var reader = new Texture2D(W, H, TextureFormat.RGBAHalf, false, true);
                resources.Add(reader);
                var source = cam.transform.forward;
                var pv = new PlanetView
                {
                    Name = "Kerbin", Medium = medium, RadiusKm = 600, Luts = luts,
                    CameraPosKm = Vector3.up * 600.2f, SunDir = source, UnitsToKm = 0.001f
                };
                var map = new Texture2D(8, 8, TextureFormat.RGBA32, true, true);
                resources.Add(map);
                var colors = new Color32[64];
                for (int i = 0; i < colors.Length; i++) colors[i] = new Color32(194, 148, 0, 255);
                map.SetPixels32(colors);
                map.Apply();
                var shell = new FlatCloudLayer
                {
                    Name = "thin deck", AltitudeKm = 8.8f, ShellRadiusM = 608800, ThicknessKm = 0.6f,
                    Coverage = 0.53f, Opacity = 0.55f, CoverageMap = map, Cirrus = true, WeatherTypes = true,
                    Erosion = 0, WindSpeed = 0, ShadowStrength = 0
                };
                var cover = Target(256, 256, 0);
                RenderTexture.active = cover;
                GL.Clear(false, true, new Color(194f / 255, 148f / 255, 0, 1));
                RenderTexture.active = previous;
                var deck = new VolumeCloudLayer
                {
                    Name = "thin deck", Flat = shell, BottomKm = 8.5f, ThicknessKm = 0.6f,
                    ShapeSizeKm = 5, DetailSizeKm = 0.65f, Density = 1.4f, Shafts = 0,
                    Coverage = cover, BakedPhase = 0
                };
                Color[] Read(RenderTexture rt)
                {
                    RenderTexture.active = rt;
                    reader.ReadPixels(new Rect(0, 0, W, H), 0, 0, false);
                    reader.Apply(false);
                    RenderTexture.active = previous;
                    return reader.GetPixels();
                }
                Frame Capture(bool enabled, bool temporal = false)
                {
                    var settings = new PassSettings
                    {
                        HdrTarget = true, GammaTarget = false, ExactComposite = true, Steps = 12,
                        Jitter = 0, Exposure = 10, IceHalo = enabled,
                        DisableIcePillars = true, DisableDropletOptics = true
                    };
                    cb.Clear();
                    PlanetPasses.SetCamera(cb, cam, settings);
                    PlanetPasses.DrawClouds(cb, flat, pv, cam, settings);
                    if (pv.Volumes.Count > 0)
                    {
                        var vs = new VolumeSettings
                        {
                            Steps = 16, StepLength = 35, LightSteps = 1, DisableShafts = true,
                            Downscale = temporal ? 2 : 1, History = temporal ? history : null
                        };
                        if (!VolumeCloudPass.Draw(cb, volume, pv, cam, settings, vs))
                            throw new Exception("Volume pass missing");
                        if (!temporal)
                            cb.CopyTexture(new RenderTargetIdentifier(ShaderIds.VolBuffer0), new RenderTargetIdentifier(light));
                    }
                    PlanetPasses.DrawAtmosphere(cb, air, pv, cam, settings);
                    cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                    try { cam.Render(); }
                    finally { cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, cb); }
                    if (temporal) return null;
                    var frame = new Frame { Pixels = Read(target), Raw = reader.GetRawTextureData() };
                    if (frame.Raw.Length != W * H * 8) throw new Exception("Unexpected HDR readback size");
                    if (pv.Volumes.Count > 0) frame.Light = Read(light);
                    return frame;
                }
                void Pair(string name, Vector3 lamp, bool active, bool preview = false)
                {
                    var off = Capture(false);
                    File.WriteAllBytes(Path.Combine(folder, name + "-off.rgba16f"), off.Raw);
                    if (reference) return;
                    var on = Capture(true);
                    File.WriteAllBytes(Path.Combine(folder, name + "-on.rgba16f"), on.Raw);
                    if (!active)
                        for (int i = 0; i < on.Raw.Length; i++)
                            if (on.Raw[i] != off.Raw[i]) throw new Exception(name + " control differs at byte " + i);
                    Compare(name, cam, lamp, off.Pixels, on.Pixels, active, name == "flat-sun");
                    if (on.Light != null)
                        Compare(name + "-native", cam, lamp, off.Light, on.Light, active, false);
                    if (preview) SavePreview(Path.Combine(folder, name + ".png"), on.Pixels);
                }

                pv.Clouds.Add(shell);
                Pair("flat-sun", source, true, true);
                shell.Cirrus = false;
                Pair("flat-liquid", source, false);
                shell.Cirrus = true;
                pv.SunColor = Color.black;
                Pair("flat-eclipse", source, false);
                var moon = (source + 0.14f * cam.transform.right).normalized;
                pv.SunDir = Vector3.down;
                pv.ReflectorDirection = new Vector4(moon.x, moon.y, moon.z, 0.0046f);
                pv.ReflectedLight = new Vector4(0.035f, 0.043f, 0.060f, 1);
                Pair("flat-moon", moon, true);
                pv.Clouds.Clear();
                pv.SunColor = Color.white;
                pv.SunDir = source;
                pv.ReflectedLight = pv.ReflectorDirection = Vector4.zero;
                Pair("clear", source, false);
                pv.Volumes.Add(deck);
                Pair("volume-sun", source, true, true);
                shell.Cirrus = false;
                Pair("volume-liquid", source, false);
                shell.Cirrus = true;
                pv.SunColor = Color.black;
                pv.SunDir = Vector3.down;
                pv.ReflectorDirection = new Vector4(moon.x, moon.y, moon.z, 0.0046f);
                pv.ReflectedLight = new Vector4(0.035f, 0.043f, 0.060f, 1);
                Pair("volume-moon", moon, true, true);
                if (reference)
                {
                    cam.targetTexture = null;
                    Debug.Log("[ReAtmoTest] ice halo reference images captured");
                    return;
                }
                pv.SunColor = Color.white;
                pv.SunDir = source;
                pv.ReflectedLight = pv.ReflectorDirection = Vector4.zero;
                if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf))
                {
                    cam.targetTexture = Target(96, 54, 24);
                    bool[] modes = { false, false, true, true, false };
                    for (int i = 0; i < modes.Length; i++)
                    {
                        Capture(modes[i], true);
                        if (!pv.PersistentCloudBuffer || history.Reused != (i == 1 || i == 3))
                            throw new Exception("Unexpected history reuse at frame " + i);
                    }
                    Debug.Log("[ReAtmoTest] ice halo cirrus history off/off/on/on/off passed");
                }
                else Debug.LogWarning("[ReAtmoTest] ice halo no RGHalf support, history check skipped");
                cam.targetTexture = null;
                Debug.Log("[ReAtmoTest] ice halo all image pairs passed");
            }
            finally
            {
                cb.Release();
                RenderTexture.active = previous;
                history.Release();
                luts.Release();
                CloudNoise.Release();
                foreach (var r in resources) Object.DestroyImmediate(r);
            }
        }

        static void Compare(string name, Camera cam, Vector3 source, Color[] off, Color[] on, bool active, bool checkRed)
        {
            Matrix4x4 inverse = cam.projectionMatrix.inverse;
            Matrix4x4 world = cam.cameraToWorldMatrix;
            var sums = new double[32];
            var counts = new int[32];
            int lit = 0, redCount = 0;
            double red = 0, blue = 0;
            for (int i = 0; i < on.Length; i++)
            {
                Color d = on[i] - off[i];
                if (d.a != 0 || float.IsNaN(d.r + d.g + d.b) || float.IsInfinity(d.r + d.g + d.b))
                    throw new Exception(name + " nonfinite output or changed alpha at " + i);
                // Both light directions lie on the horizontal camera midline, so either
                // API convention for the vertical orientation has the same separation.
                Vector4 v = inverse * new Vector4(2f * (i % W + 0.5f) / W - 1, 2f * (i / W + 0.5f) / H - 1, 0, 1);
                float angle = Mathf.Acos(Mathf.Clamp(Vector3.Dot(world.MultiplyVector(v).normalized, source), -1, 1)) * Mathf.Rad2Deg;
                float peak = Mathf.Max(Mathf.Abs(d.r), Mathf.Max(Mathf.Abs(d.g), Mathf.Abs(d.b)));
                if ((!active || angle < 19.5f || angle > 26.5f) && peak > 0.000001f)
                    throw new Exception(name + " out-of-band difference at " + angle + " degrees");
                if (peak > 0.000001f) lit++;
                int bin = Mathf.FloorToInt((angle - 19) / Bin);
                if ((uint)bin < (uint)counts.Length)
                {
                    sums[bin] += 0.213 * d.r + 0.715 * d.g + 0.072 * d.b;
                    counts[bin]++;
                }
                if (angle >= 21.45f && angle < 21.85f) { red += d.r; blue += d.b; redCount++; }
            }
            if (!active) { Debug.Log("[ReAtmoTest] ice halo " + name + " unchanged"); return; }
            int best = 0;
            for (int j = 0; j < sums.Length; j++)
            {
                if (counts[j] != 0) sums[j] /= counts[j];
                if (sums[j] > sums[best]) best = j;
            }
            float radius = 19 + (best + 0.5f) * Bin;
            if (lit < 64 || sums[best] < 0.000001 || radius < 21.5f || radius > 22.75f)
                throw new Exception(name + " weak/misplaced ring, peak=" + radius + " lit=" + lit + " gain=" + sums[best]);
            if (checkRed && (redCount < 10 || !(red > 1.25 * blue && red > 0)))
                throw new Exception(name + " missing red fringe");
            Debug.Log("[ReAtmoTest] ice halo " + name + " peak radius=" + radius + " mean gain=" + sums[best] + " changed=" + lit);
        }

        static void SavePreview(string path, Color[] data)
        {
            var png = new Texture2D(W, H, TextureFormat.RGBA32, false, true);
            try
            {
                float Show(float c) => Mathf.LinearToGammaSpace(1 - Mathf.Exp(-2.0f * Mathf.Max(0, c)));
                var pixels = new Color32[data.Length];
                for (int i = 0; i < pixels.Length; i++)
                    pixels[i] = new Color(Show(data[i].r), Show(data[i].g), Show(data[i].b), 1);
                png.SetPixels32(pixels);
                png.Apply(false);
                File.WriteAllBytes(path, png.EncodeToPNG());
            }
            finally { Object.DestroyImmediate(png); }
        }
    }
}
