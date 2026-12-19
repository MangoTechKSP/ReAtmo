using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using ReAtmo.Rendering;
using ReAtmo.Settings;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Diagnostics
{
    /// <summary>
    /// Debug feature built on the camera depth texture. It can draw a small depth overlay per camera, and it
    /// can capture each camera's depth into a float target for the diagnostics report.
    /// It also serves as the end-to-end check of bundle loading and command-buffer injection.
    /// </summary>
    public sealed class DepthProbeFeature : RenderFeature
    {
        private const string ShaderName = "ReAtmo/Debug/DepthProbe";

        public override string Id { get { return "debug.depth"; } }
        public override int Order { get { return 9000; } }

        private BoolSetting overlay;
        private Material material;
        private readonly Dictionary<Camera, RenderTexture> captures = new Dictionary<Camera, RenderTexture>();

        /// <summary>Diagnostics: keep the depth texture requested even while the overlay is off.</summary>
        public bool Armed;
        /// <summary>Diagnostics: capture depth on the frame being rendered.</summary>
        public bool CaptureThisFrame;
        /// <summary>Diagnostics: force the overlay on regardless of the setting.</summary>
        public bool ForceOverlay;

        public override void DeclareSettings(SettingsBuilder settings)
        {
            overlay = settings.Bool("overlay", false);
        }

        public override void Create() { material = ShaderLibrary.CreateMaterial(ShaderName); }

        public override void OnShadersReloaded()
        {
            if (material != null) UnityEngine.Object.Destroy(material);
            material = ShaderLibrary.CreateMaterial(ShaderName);
        }

        public override void Destroy()
        {
            ReleaseCaptures();
            if (material != null) UnityEngine.Object.Destroy(material);
            material = null;
        }

        public override bool AcceptsCamera(CameraKind kind)
        {
            return kind == CameraKind.Scaled || kind == CameraKind.Local || kind == CameraKind.LocalFar || kind == CameraKind.Menu;
        }

        public override void Render(RenderContext rc)
        {
            bool showOverlay = overlay.Value || ForceOverlay;
            if (material == null || !(showOverlay || Armed || CaptureThisFrame)) return;

            rc.RequireDepth();
            Camera cam = rc.Camera;

            if (CaptureThisFrame)
            {
                int w = Mathf.Max(1, cam.pixelWidth / 2), h = Mathf.Max(1, cam.pixelHeight / 2);
                RenderTexture rt;
                if (!captures.TryGetValue(cam, out rt) || rt == null || rt.width != w || rt.height != h)
                {
                    if (rt != null) rt.Release();
                    rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear)
                    {
                        name = "ReAtmo depth capture " + cam.name,
                        filterMode = FilterMode.Point,
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    rt.Create();
                    captures[cam] = rt;
                }

                CommandBuffer cb = rc.Buffer(InjectionPoint.AfterOpaque);
                cb.SetRenderTarget(rt);
                cb.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3, 1);
                cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            }

            if (showOverlay)
            {
                // One third of the screen per camera along the bottom edge: scaled left, far middle, local right.
                int slot = rc.Kind == CameraKind.Scaled ? 0 : rc.Kind == CameraKind.LocalFar ? 1 : 2;
                float w = cam.pixelWidth / 3f, h = cam.pixelHeight / 3f;
                CommandBuffer cb = rc.Buffer(InjectionPoint.AfterTransparent);
                cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                cb.SetViewport(new Rect(slot * w, 0f, w, h));
                cb.DrawProcedural(Matrix4x4.identity, material, 1, MeshTopology.Triangles, 3, 1);
                cb.SetViewport(new Rect(0f, 0f, cam.pixelWidth, cam.pixelHeight));
            }
        }

        public void ReleaseCaptures()
        {
            foreach (RenderTexture rt in captures.Values)
                if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); }
            captures.Clear();
        }

        /// <summary>
        /// Reads the captured depth back, writes one PNG per camera and returns a text summary.
        /// Call at end of frame, on the frame where <see cref="CaptureThisFrame"/> was set.
        /// </summary>
        public string ReadbackAndSave(string dir)
        {
            var sb = new StringBuilder();
            foreach (KeyValuePair<Camera, RenderTexture> kv in captures)
            {
                Camera cam = kv.Key;
                RenderTexture rt = kv.Value;
                if (cam == null || rt == null) continue;

                Texture2D tex = null;
                Texture2D vis = null;
                try
                {
                    tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBAFloat, false, true);
                    RenderTexture prev = RenderTexture.active;
                    RenderTexture.active = rt;
                    tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
                    RenderTexture.active = prev;
                    Color[] px = tex.GetPixels();

                    bool reversed = SystemInfo.usesReversedZBuffer;
                    float rawMin = float.MaxValue, rawMax = float.MinValue;
                    float eyeMin = float.MaxValue, eyeMax = float.MinValue;
                    int farCount = 0, invalid = 0;
                    var decades = new int[12]; // eye depth 10^-2 .. 10^9 m
                    var colors = new Color32[px.Length];

                    for (int i = 0; i < px.Length; i++)
                    {
                        float raw = px[i].r, eye = px[i].b;
                        if (float.IsNaN(raw) || float.IsInfinity(raw) || float.IsNaN(eye) || float.IsInfinity(eye))
                        {
                            invalid++;
                            colors[i] = new Color32(255, 0, 255, 255);
                            continue;
                        }
                        if (raw < rawMin) rawMin = raw;
                        if (raw > rawMax) rawMax = raw;

                        bool isFar = reversed ? raw <= 0f : raw >= 1f;
                        if (isFar)
                        {
                            farCount++;
                            colors[i] = new Color32(0, 0, 80, 255);
                            continue;
                        }
                        if (eye < eyeMin) eyeMin = eye;
                        if (eye > eyeMax) eyeMax = eye;

                        float lg = Mathf.Log10(Mathf.Max(eye, 1e-3f));
                        int bin = Mathf.Clamp(Mathf.FloorToInt(lg) + 2, 0, decades.Length - 1);
                        decades[bin]++;
                        byte g = (byte)Mathf.Clamp(Mathf.RoundToInt((lg + 1f) / 9f * 255f), 0, 255);
                        colors[i] = new Color32(g, g, g, 255);
                    }

                    string safe = cam.name.Replace(' ', '_');
                    vis = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
                    vis.SetPixels32(colors);
                    vis.Apply(false);
                    File.WriteAllBytes(Path.Combine(dir, "depth-" + safe + ".png"), vis.EncodeToPNG());

                    CultureInfo ci = CultureInfo.InvariantCulture;
                    sb.AppendLine("[" + cam.name + "] " + rt.width + "x" + rt.height + " near=" + cam.nearClipPlane.ToString("G6", ci)
                        + " far=" + cam.farClipPlane.ToString("G9", ci) + " depthTextureMode=" + cam.depthTextureMode);
                    sb.AppendLine("  raw depth min=" + rawMin.ToString("G9", ci) + " max=" + rawMax.ToString("G9", ci)
                        + "  far-plane pixels=" + (100.0 * farCount / px.Length).ToString("0.00", ci) + "%  invalid=" + invalid);
                    if (farCount + invalid < px.Length)
                    {
                        sb.AppendLine("  eye depth (geometry only) min=" + eyeMin.ToString("G6", ci) + " m  max=" + eyeMax.ToString("G9", ci) + " m");
                        sb.Append("  pixels per decade of eye depth:");
                        for (int b = 0; b < decades.Length; b++)
                            if (decades[b] > 0) sb.Append("  1e" + (b - 2) + ":" + decades[b]);
                        sb.AppendLine();
                    }
                }
                catch (Exception e)
                {
                    sb.AppendLine("[" + cam.name + "] readback failed: " + e.Message);
                }
                finally
                {
                    if (tex != null) UnityEngine.Object.Destroy(tex);
                    if (vis != null) UnityEngine.Object.Destroy(vis);
                }
            }
            if (sb.Length == 0) sb.AppendLine("no depth captures (no hooked camera rendered, or the shader is missing)");
            return sb.ToString();
        }
    }
}
