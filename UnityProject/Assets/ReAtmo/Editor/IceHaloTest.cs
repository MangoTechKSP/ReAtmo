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
        static int W, H;
        const float Bin = 0.25f;
        sealed class Frame
        {
            public byte[] Raw, Native, Moments;
            public Color[] Pixels, Light;
        }

        internal enum Mode { IceHalo, Corona, LightingHistory, Glory, GloryMotion }

        internal static void Run(string folder, bool reference, Mode mode = Mode.IceHalo)
        {
            bool lightingHistory = mode == Mode.LightingHistory;
            bool corona = mode == Mode.Corona || lightingHistory;
            bool gloryMotion = mode == Mode.GloryMotion;
            bool glory = mode == Mode.Glory || gloryMotion;
            bool nativeBuffers = corona || glory;
            W = gloryMotion ? 384 : nativeBuffers ? 192 : 320;
            H = gloryMotion ? 216 : nativeBuffers ? 108 : 180;
            string effect = glory ? "cloud glory" : lightingHistory ? "cloud lighting history" : corona ? "cloud corona" : "ice halo";
            var resources = new List<Object>();
            var cb = new CommandBuffer { name = effect + " HDR comparison" };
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
            RenderTexture Target(int w, int h, int depth, RenderTextureFormat format = RenderTextureFormat.ARGBHalf)
            {
                var rt = new RenderTexture(w, h, depth, format, RenderTextureReadWrite.Linear);
                resources.Add(rt);
                if (!rt.Create() || rt.format != format) throw new Exception("Need " + format);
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
                var go = new GameObject(effect + " test camera");
                resources.Add(go);
                var cam = go.AddComponent<Camera>();
                cam.enabled = false;
                cam.cullingMask = 0;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.allowHDR = true;
                cam.allowMSAA = false;
                cam.renderingPath = RenderingPath.Forward;
                cam.fieldOfView = nativeBuffers ? 18 : 60;
                cam.nearClipPlane = 0.2f;
                cam.farClipPlane = 250000;
                cam.transform.SetPositionAndRotation(Vector3.up * 200, Quaternion.Euler(-43, 0, 0));
                var target = Target(W, H, 24);
                var light = Target(W, H, 0);
                var moments = nativeBuffers ? Target(W, H, 0,
                    VolumeCloudPass.MomentFormat(SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf))) : null;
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
                        Jitter = 0, Exposure = 10, IceHalo = !corona && !glory && enabled,
                        DisableIcePillars = true, DisableDropletOptics = true
                    };
                    settings.CloudCorona = corona && enabled;
                    settings.CloudGlory = glory && enabled;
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
                        {
                            cb.CopyTexture(new RenderTargetIdentifier(ShaderIds.VolBuffer0), new RenderTargetIdentifier(light));
                            if (nativeBuffers) cb.CopyTexture(new RenderTargetIdentifier(ShaderIds.VolBuffer1), new RenderTargetIdentifier(moments));
                        }
                    }
                    if (!corona || shell.Tint != Color.black)
                        PlanetPasses.DrawAtmosphere(cb, air, pv, cam, settings);
                    cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, cb);
                    try { cam.Render(); }
                    finally { cam.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, cb); }
                    if (temporal) return null;
                    var frame = new Frame { Pixels = Read(target), Raw = reader.GetRawTextureData() };
                    if (frame.Raw.Length != W * H * 8) throw new Exception("Unexpected HDR readback size");
                    if (pv.Volumes.Count > 0) frame.Light = Read(light);
                    if (nativeBuffers && frame.Light != null)
                    {
                        frame.Native = reader.GetRawTextureData();
                        Read(moments);
                        frame.Moments = reader.GetRawTextureData();
                    }
                    return frame;
                }
                if (glory)
                {
                    shell.Cirrus = false;
                    shell.AltitudeKm = 2.1f;
                    shell.ShellRadiusM = 602100;
                    deck.BottomKm = 1.8f;
                    deck.Regime = new Vector4(0.04f, 0, 0.5f, 1);
                    deck.Density = 1.1f;
                    pv.SunDir = Vector3.up;
                    pv.SunColor = Color.white;
                    const float earth = 0.00465f, wide = 0.0192f;

                    void AboveDeck(bool above)
                    {
                        float altitude = above ? 4000 : 200;
                        Vector3 look = above ? Vector3.down : Vector3.up;
                        cam.transform.SetPositionAndRotation(Vector3.up * altitude, Quaternion.LookRotation(look, Vector3.forward));
                        pv.CameraPosKm = Vector3.up * (pv.RadiusKm + altitude * 0.001f);
                    }

                    void Save(string name, Frame frame, bool active)
                    {
                        File.WriteAllBytes(Path.Combine(folder, name + ".rgba16f"), frame.Raw);
                        if (frame.Moments != null)
                        {
                            File.WriteAllBytes(Path.Combine(folder, name + "-native.rgba16f"), frame.Native);
                            File.WriteAllBytes(Path.Combine(folder, name + "-moments.rgba16f"), frame.Moments);
                        }
                        if (active) SavePreview(Path.Combine(folder, name + ".png"), frame.Pixels);
                    }

                    void EqualFrame(string name, Frame a, Frame b)
                    {
                        EqualBytes(name, a.Raw, b.Raw);
                        if (a.Native == null) return;
                        EqualBytes(name + " native", a.Native, b.Native);
                        EqualBytes(name + " moments", a.Moments, b.Moments);
                    }

                    float GloryPair(string label, bool active, bool repeatDisabled = false)
                    {
                        string name = "glory-" + label;
                        var off = Capture(false);
                        Save(name + "-off", off, false);
                        if (reference) return 0;
                        var on = Capture(true);
                        Save(name + "-on", on, active);
                        if (!active)
                        {
                            EqualFrame(name, off, on);
                            Debug.Log("[ReAtmoTest] " + name + " exact control");
                            return 0;
                        }

                        void EqualAlpha(string channel, byte[] a, byte[] b)
                        {
                            for (int i = 6; i < a.Length; i += 8)
                                if (a[i] != b[i] || a[i + 1] != b[i + 1])
                                    throw new Exception(channel + " changed transmission at pixel " + i / 8);
                        }

                        EqualAlpha(name, off.Raw, on.Raw);
                        float peak = CheckGlory(name, cam, -pv.SunDir, off.Pixels, on.Pixels);
                        if (off.Native != null)
                        {
                            EqualAlpha(name + " native", off.Native, on.Native);
                            EqualBytes(name + " moments", off.Moments, on.Moments);
                            peak = CheckGlory(name + " native", cam, -pv.SunDir, off.Light, on.Light);
                        }
                        if (repeatDisabled) EqualFrame(name + " disabled repeat", off, Capture(false));
                        return peak;
                    }

                    AboveDeck(true);
                    pv.SunDiscRadius = earth;
                    if (gloryMotion)
                    {
                        pv.Volumes.Add(deck);
                        for (int frame = 0; frame < 9; frame++)
                        {
                            float tilt = Mathf.Lerp(-5f, 5f, frame / 8f);
                            Vector3 look = Quaternion.AngleAxis(tilt, Vector3.forward) * Vector3.down;
                            cam.transform.rotation = Quaternion.LookRotation(look, Vector3.forward);
                            pv.Time = frame * 0.12;
                            Frame shot = Capture(true);
                            SavePreview(Path.Combine(folder, $"cloud-glory-motion-{frame:00}.png"), shot.Pixels);
                        }
                        Debug.Log("[ReAtmoTest] overhead cloud glory motion captured");
                        return;
                    }
                    GloryPair("clear", false);

                    foreach (bool volumetric in new[] { false, true })
                    {
                        string kind = volumetric ? "volume" : "flat";
                        if (volumetric) pv.Volumes.Add(deck);
                        else pv.Clouds.Add(shell);
                        float narrowPeak = GloryPair(kind + "-solar", true, true);
                        pv.SunDiscRadius = wide;
                        float widePeak = GloryPair(kind + "-wide", true);
                        if (!reference && !(widePeak > 0.17f * narrowPeak && widePeak < 0.83f * narrowPeak))
                            throw new Exception($"{kind} glory did not soften with a wider source ({widePeak / narrowPeak:F3})");

                        pv.SunDiscRadius = earth;
                        shell.Cirrus = true;
                        GloryPair(kind + "-cirrus", false);
                        shell.Cirrus = false;
                        AboveDeck(false);
                        GloryPair(kind + "-below", false);
                        AboveDeck(true);
                        pv.SunColor = Color.black;
                        GloryPair(kind + "-eclipse", false);
                        pv.SunColor = Color.white;
                        pv.Clouds.Clear();
                        pv.Volumes.Clear();
                    }

                    if (!reference)
                    {
                        AboveDeck(true);
                        pv.Volumes.Add(deck);
                        history.Release();
                        for (int frame = 0; frame < 5; frame++)
                        {
                            Capture(frame == 2 || frame == 3, true);
                            if (history.Reused != (frame == 1 || frame == 3))
                                throw new Exception("Cloud glory switch used incompatible cloud history");
                        }
                        pv.Volumes.Clear();
                        Debug.Log("[ReAtmoTest] glory history off/off/on/on/off passed");
                    }
                    cam.targetTexture = null;
                    Debug.Log("[ReAtmoTest] " + effect + (reference ? " reference images captured" : " all image pairs passed"));
                    return;
                }
                float flatCore = 0;
                void Pair(string name, Vector3 lamp, bool active, bool preview = false)
                {
                    if (corona) name = "corona-" + name;
                    var off = Capture(false);
                    if (name == "corona-flat-transmission" && !(off.Pixels[W*H/2 + W/2].r > 0.05f && off.Pixels[W*H/2 + W/2].r < 0.95f))
                        throw new Exception("Missing translucent shell");
                    if (name == "corona-volume-thick" && off.Light[W*H/2 + W/2].a != 0)
                        throw new Exception("Opaque volume control did not saturate");
                    if (off.Moments != null)
                    {
                        File.WriteAllBytes(Path.Combine(folder, name + "-moments-off.rgba16f"), off.Moments);
                        File.WriteAllBytes(Path.Combine(folder, name + "-native-off.rgba16f"), off.Native);
                    }
                    File.WriteAllBytes(Path.Combine(folder, name + "-off.rgba16f"), off.Raw);
                    if (reference) return;
                    var on = Capture(true);
                    File.WriteAllBytes(Path.Combine(folder, name + "-on.rgba16f"), on.Raw);
                    if (!active)
                        for (int i = 0; i < on.Raw.Length; i++)
                            if (on.Raw[i] != off.Raw[i]) throw new Exception(name + " control differs at byte " + i);
                    if (corona)
                    {
                        float core = CheckCorona(name, cam, lamp, off.Pixels, on.Pixels, active);
                        if (name == "corona-flat-sun") flatCore = core;
                        if (name == "corona-flat-wide" && !(core > 0.35f * flatCore && core < 0.90f * flatCore))
                            throw new Exception("Larger solar disc did not soften the corona");
                        if (on.Light != null)
                        {
                            for (int i = 0; i < on.Moments.Length; i++)
                                if (on.Moments[i] != off.Moments[i]) throw new Exception(name + " changed depth moments at " + i);
                            CheckCorona(name + "-native", cam, lamp, off.Light, on.Light, active);
                        }
                        if (preview) SavePreview(Path.Combine(folder, name + ".png"), on.Pixels);
                        return;
                    }
                    Compare(name, cam, lamp, off.Pixels, on.Pixels, active, name == "flat-sun");
                    if (on.Light != null)
                        Compare(name + "-native", cam, lamp, off.Light, on.Light, active, false);
                    if (preview) SavePreview(Path.Combine(folder, name + ".png"), on.Pixels);
                }

                if (corona)
                {
                    shell.Cirrus = false;
                    shell.AltitudeKm = 2.1f;
                    shell.ShellRadiusM = 602100;
                    deck.BottomKm = 1.8f;
                    // Suppress development, inversion and holes in this uniform liquid sheet.
                    deck.Regime = new Vector4(0.04f, 0, 0.5f, 1);
                    deck.Density = 1.1f;
                    if (lightingHistory)
                    {
                        pv.Volumes.Add(deck);
                        var small = new Texture2D(W/2, H/2, TextureFormat.RGBAHalf, false, true);
                        resources.Add(small);
                        byte[] ReadHistory(RenderTexture buffer)
                        {
                            RenderTexture active = RenderTexture.active;
                            try
                            {
                                RenderTexture.active = buffer;
                                small.ReadPixels(new Rect(0, 0, small.width, small.height), 0, 0, false);
                                return small.GetRawTextureData();
                            }
                            finally { RenderTexture.active = active; }
                        }
                        void CheckReuse()
                        {
                            Capture(false, true);
                            if (!pv.PersistentCloudBuffer || !history.Reused)
                                throw new Exception("Lost the steady cloud history");
                        }
                        int glowingBlackFrames = 0;
                        int LitPixels(byte[] data)
                        {
                            int lit = 0;
                            for (int i = 0; i < data.Length; i += 8)
                            {
                                bool bright = false;
                                for (int channel = 0; channel < 6; channel += 2)
                                {
                                    int half = (data[i + channel] | (data[i + channel + 1] << 8)) & 0x7fff;
                                    if (half >= 0x7c00) throw new Exception("Nonfinite cloud light");
                                    bright |= half != 0;
                                }
                                if (bright) lit++;
                            }
                            return lit;
                        }
                        void CheckFresh(string label, bool dark = false)
                        {
                            Capture(false, true);
                            bool reused = history.Reused;
                            byte[] live = ReadHistory(history.Light), depth = ReadHistory(history.Moments);
                            history.Release();
                            Capture(false, true);
                            byte[] clean = ReadHistory(history.Light), cleanDepth = ReadHistory(history.Moments);
                            int differences = 0;
                            for (int i = 0; i < live.Length; i++) if (live[i] != clean[i]) differences++;
                            for (int i = 0; i < depth.Length; i++) if (depth[i] != cleanDepth[i]) differences++;
                            if (dark)
                            {
                                int lit = LitPixels(live);
                                if (LitPixels(clean) != 0 || (!reference && lit != 0))
                                    throw new Exception(label + " unexpectedly lit cloud pixels");
                                if (lit != 0) glowingBlackFrames++;
                                Debug.Log("[ReAtmoTest] cloud " + label + " lit pixels=" + lit);
                            }
                            if (!reference && (reused || differences != 0))
                                throw new Exception(label + " used a stale light buffer");
                            File.WriteAllBytes(Path.Combine(folder, label + "-transition.rgba16f"), live);
                            File.WriteAllBytes(Path.Combine(folder, label + "-fresh.rgba16f"), clean);
                            Debug.Log("[ReAtmoTest] cloud " + label + " reused=" + reused + " differing bytes=" + differences);
                            CheckReuse();
                        }
                        pv.SunColor = Color.white;
                        Capture(false, true);
                        CheckReuse();
                        pv.SunColor = Color.white * 0.99f;
                        CheckReuse();
                        pv.SunColor = Color.white * 0.61f;
                        CheckFresh("partial-eclipse");
                        pv.SunColor = Color.black;
                        CheckFresh("total-eclipse", true);
                        pv.SunColor = Color.white;
                        CheckFresh("sun-return");
                        pv.SunColor = Color.black;
                        pv.SunDir = Vector3.down;
                        pv.ReflectedLight = new Vector4(0.016f, 0.019f, 0.024f, 0.024f);
                        pv.ReflectorDirection = new Vector4(source.x, source.y, source.z, 0.0062f);
                        Capture(false, true);
                        CheckReuse();
                        pv.ReflectedLight *= 0.99f;
                        CheckReuse();
                        pv.ReflectedLight *= 0.53f;
                        CheckFresh("moon-dimming");
                        Vector3 other = (source + cam.transform.right * 0.19f).normalized;
                        pv.ReflectorDirection = new Vector4(other.x, other.y, other.z, 0.0062f);
                        CheckFresh("moon-direction");
                        pv.ReflectedLight = Vector4.zero;
                        CheckFresh("moon-occlusion", true);
                        if (reference && glowingBlackFrames == 0) throw new Exception("The reference did not reproduce stale cloud light");
                        return;
                    }
                    var lamp = (source + 0.055f * cam.transform.right).normalized;
                    void Moon(bool active)
                    {
                        pv.SunDir = active ? Vector3.down : source;
                        pv.SunColor = active ? Color.black : Color.white;
                        pv.ReflectorDirection = active ? new Vector4(lamp.x,lamp.y,lamp.z,0.00465f) : Vector4.zero;
                        pv.ReflectedLight = active ? new Vector4(0.035f,0.043f,0.060f,0.060f) : Vector4.zero;
                    }

                    Pair("clear", source, false);
                    pv.Clouds.Add(shell);
                    Pair("flat-sun", source, true, true);
                    pv.SunDiscRadius = 0.0192f;
                    Pair("flat-wide", source, true);
                    pv.SunDiscRadius = 0.00465f;
                    // The shell preserves destination alpha. Its actual transmission
                    // is the RGB left from a white background behind a black deck.
                    cam.backgroundColor = Color.white;
                    shell.Tint = Color.black;
                    Pair("flat-transmission", source, false);
                    shell.Tint = Color.white;
                    cam.backgroundColor = Color.black;
                    shell.Coverage = shell.Opacity = 1;
                    Pair("flat-thick", source, false);
                    shell.Coverage = 0.53f;
                    shell.Opacity = 0.55f;
                    shell.Cirrus = true;
                    Pair("flat-ice", source, false);
                    shell.Cirrus = false;
                    pv.SunColor = Color.black;
                    Pair("flat-eclipse", source, false);
                    Moon(true);
                    Pair("flat-moon", lamp, true);
                    Moon(false);
                    pv.Clouds.Clear();
                    pv.Volumes.Add(deck);
                    Pair("volume-sun", source, true, true);
                    deck.Density = 200;
                    Pair("volume-thick", source, false);
                    deck.Density = 1.1f;
                    shell.Cirrus = true;
                    Pair("volume-ice", source, false);
                    shell.Cirrus = false;
                    pv.SunColor = Color.black;
                    Pair("volume-eclipse", source, false);
                    Moon(true);
                    Pair("volume-moon", lamp, true);
                    Moon(false);
                }
                else
                {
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
                }
                if (reference)
                {
                    cam.targetTexture = null;
                    Debug.Log("[ReAtmoTest] " + effect + " reference images captured");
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
                    Debug.Log("[ReAtmoTest] " + effect + " history off/off/on/on/off passed");
                }
                else Debug.LogWarning("[ReAtmoTest] " + effect + " no RGHalf support, history check skipped");
                cam.targetTexture = null;
                Debug.Log("[ReAtmoTest] " + effect + " all image pairs passed");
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

        static void EqualBytes(string name, byte[] expected, byte[] actual)
        {
            if (expected.Length != actual.Length) throw new Exception(name + " buffer sizes differ");
            for (int i = 0; i < expected.Length; i++)
                if (expected[i] != actual[i]) throw new Exception(name + " differs at byte " + i);
        }

        static float CheckGlory(string name, Camera cam, Vector3 axis, Color[] off, Color[] on)
        {
            const float step = 0.2f;
            const int count = 40;
            var sum = new Vector3[count];
            var samples = new int[count];
            float maxOutside = 0;
            Matrix4x4 projection = cam.projectionMatrix.inverse, world = cam.cameraToWorldMatrix;
            for (int i = 0; i < on.Length; i++)
            {
                Color delta = on[i] - off[i];
                float finite = delta.r + delta.g + delta.b;
                if (delta.a != 0 || float.IsNaN(finite) || float.IsInfinity(finite))
                    throw new Exception(name + " invalid cloud light or changed alpha at " + i);
                // The antisolar axis is the exact image centre on either backend orientation.
                Vector4 plane = projection * new Vector4(2f * (i % W + 0.5f) / W - 1,
                    2f * (i / W + 0.5f) / H - 1, 0, 1);
                float cosine = Vector3.Dot(world.MultiplyVector(plane).normalized, axis);
                float angle = Mathf.Acos(Mathf.Clamp(cosine, -1, 1)) * Mathf.Rad2Deg;
                if (angle >= 8.3f)
                    maxOutside = Mathf.Max(maxOutside,
                        Mathf.Max(Mathf.Abs(delta.r), Mathf.Max(Mathf.Abs(delta.g), Mathf.Abs(delta.b))));
                int bin = (int)(angle / step);
                if (bin >= count) continue;
                sum[bin] += new Vector3(delta.r, delta.g, delta.b);
                samples[bin]++;
            }
            if (maxOutside != 0) throw new Exception(name + " leaked outside the 8° glory cone, peak " + maxOutside);
            var peak = Vector3.zero;
            var radii = Vector3.zero;
            for (int bin = 0; bin < count; bin++)
            {
                float radius = (bin + 0.5f) * step;
                if (radius < 1.3f || radius > 3.3f || samples[bin] < 8) continue;
                Vector3 mean = sum[bin] / samples[bin];
                for (int channel = 0; channel < 3; channel++)
                    if (mean[channel] > peak[channel])
                    {
                        peak[channel] = mean[channel];
                        radii[channel] = radius;
                    }
            }
            Debug.Log($"[ReAtmoTest] {name} peaks B/G/R={radii.z:F2}/{radii.y:F2}/{radii.x:F2}°, RGB gain={peak}");
            if (!(radii.z < radii.y && radii.y < radii.x && Mathf.Min(peak.x, Mathf.Min(peak.y, peak.z)) > 1e-5f))
                throw new Exception(name + " missing resolved B/G/R first-ring order");
            return (peak.x + peak.y + peak.z) / 3;
        }

        static float CheckCorona(string name, Camera cam, Vector3 lamp, Color[] off, Color[] on, bool active)
        {
            Matrix4x4 inverse = cam.projectionMatrix.inverse, world = cam.cameraToWorldMatrix;
            Color centre = Color.clear, rim = Color.clear;
            double skirt = 0;
            int n = 0, m = 0, k = 0;
            for (int i = 0; i < on.Length; i++)
            {
                Color d = on[i] - off[i];
                if (d.a != 0 || float.IsNaN(d.r + d.g + d.b) || float.IsInfinity(d.r + d.g + d.b))
                    throw new Exception(name + " invalid pixel or changed transmission at " + i);
                Vector4 v = inverse * new Vector4(2f * (i % W + 0.5f) / W - 1, 2f * (i / W + 0.5f) / H - 1, 0, 1);
                float angle = Mathf.Acos(Mathf.Clamp(Vector3.Dot(world.MultiplyVector(v).normalized, lamp), -1, 1)) * Mathf.Rad2Deg;
                if ((!active || angle > 8.3f) && (d.r != 0 || d.g != 0 || d.b != 0))
                    throw new Exception(name + " unexpected signal at " + angle + " degrees");
                if (angle < 0.5f) { centre += d; n++; }
                if (angle > 1.22f && angle < 1.55f) { rim += d; m++; }
                if (angle > 2.9f && angle < 3.55f) { skirt += d.g; k++; }
            }
            if (!active) return 0;
            // Normalize each wavelength by its own central gain to remove the
            // coloured moonlight, atmospheric extinction and source spectrum.
            if (n < 12 || m < 30 || k < 50 || Mathf.Min(centre.r, Mathf.Min(centre.g, centre.b)) < n * 1e-6f)
                throw new Exception(name + " missing forward-scattered core");
            float r = rim.r * n / (centre.r * m), g = rim.g * n / (centre.g * m), b = rim.b * n / (centre.b * m);
            if (!(r > g && g > b && r - b > 0.045f && r > 0.04f && r < 0.85f && skirt < 0))
                throw new Exception($"{name} incorrect rim {r}/{g}/{b} or skirt {skirt/k}");
            Debug.Log($"[ReAtmoTest] {name} centre G={centre.g/n}, normalized rim={r}/{g}/{b}, skirt G={skirt/k}");
            return centre.g / n;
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
