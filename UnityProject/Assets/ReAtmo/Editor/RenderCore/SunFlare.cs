using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    public sealed class SunFlareStyle
    {
        public Color Color = new Color(1, 0.96f, 0.90f);
        public float Intensity = 1, Size = 1, Glow = 1, Rays = 0.35f;
        public int Spikes = 6, Blades = 6;
        public float SpikeIntensity = 0.5f, SpikeLength = 0.34f, SpikeRotation = 12;
        public float Ghosts = 1, GhostSize = 1, Halo = 0.5f, HaloRadius = 0.34f;
        public float Streak = 0.25f, StreakLength = 0.5f, DistanceFalloff = 0.5f;
    }

    public sealed class SunFlareView
    {
        public SunFlareStyle Style;
        public Vector3 Direction;
        public float AngularRadius, Visibility = 1, Brightness = 1;
        public bool UseDepth;
        // Forward depth in camera world units. Zero means an astronomical source.
        public float EyeDepth;
        public float SourceDistance;
        public PlanetView Air;
        public readonly List<PlanetView> Clouds = new List<PlanetView>();
    }

    public struct FlareSettings
    {
        public float Intensity, HdrGain;
        public int GhostCount, DepthTaps;
        public bool Spikes, Rays, Halo, Streak;
    }

    public static class SunFlarePass
    {
        public const string FlareShader = "ReAtmo/Optics/Lens";
        private static readonly int sensor = Shader.PropertyToID("_RL_Sensor");
        private static readonly int cloudMask = Shader.PropertyToID("_RL_CloudMask");

        public static bool Project(Camera cam, Vector3 direction, out Vector2 ndc) =>
            Project(cam.worldToCameraMatrix, cam.projectionMatrix, direction, out ndc);

        internal static bool Project(Matrix4x4 view, Matrix4x4 projection, Vector3 direction, out Vector2 ndc)
        {
            Vector3 local = view.MultiplyVector(direction);
            Vector4 clip = projection * new Vector4(local.x, local.y, local.z, 0);
            ndc = clip.w > 0.0001f ? new Vector2(clip.x, clip.y) / clip.w : Vector2.zero;
            return clip.w > 0.0001f;
        }

        public static float EdgeFade(Vector2 ndc)
        {
            float edge = Mathf.Max(Mathf.Abs(ndc.x), Mathf.Abs(ndc.y));
            return 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0.96f, 1.48f, edge));
        }

        public static float LocalSunlight(double distance, double radius, double elevationSin, double discSin)
        {
            double ratio = radius / Math.Max(radius, distance);
            double geometricHorizon = -Math.Sqrt(1 - ratio * ratio);
            return Mathf.SmoothStep(0f, 1f, (float)((elevationSin - geometricHorizon) / Math.Max(discSin, 1e-6)));
        }

        public static float DiscVisibility(double separation, double starRadius, double bodyRadius)
        {
            double a = Math.Max(1e-10, starRadius);
            double b = Math.Max(0, bodyRadius);
            if (separation >= a + b) return 1;
            if (separation <= Math.Abs(a - b))
                return b >= a ? 0 : (float)(1 - b * b / (a * a));

            double chord = 0.5 * (separation + (a - b) * (a + b) / separation);
            double cover = Segment(a, chord) + Segment(b, separation - chord);
            return Mathf.Clamp01((float)(1 - cover / (Math.PI * a * a)));
        }

        private static double Segment(double radius, double offset)
        {
            double cosine = Math.Max(-1, Math.Min(1, offset / radius));
            double angle = Math.Acos(cosine);
            // Series avoids cancellation for a minute chord cap, including
            // near the horizon where the occulting disc is much larger.
            double fraction = angle < 0.01 ? (2.0 / 3.0) * angle * angle * angle
                : angle - 0.5 * Math.Sin(2 * angle);
            return radius * radius * fraction;
        }

        public static PlanetView FindAir(List<PlanetView> planets, Vector3 direction)
        {
            PlanetView intersected = null;
            float first = float.PositiveInfinity;
            foreach (PlanetView planet in planets)
            {
                if (!planet.HasAtmosphere) continue;
                Vector3 ray = planet.AtmosphereFrame.MultiplyVector(direction).normalized;
                Vector3 origin = planet.CameraPosKm;
                float along = -Vector3.Dot(ray, origin);
                float impact = Vector3.Cross(ray, origin).sqrMagnitude;
                float top = planet.Medium.TopRadius;
                if (impact > top * top) continue;
                float reach = Mathf.Sqrt(top * top - impact);
                float entry = Mathf.Max(0, along - reach);
                if (along + reach <= 0 || entry >= first) continue;
                first = entry;
                intersected = planet;
            }
            return intersected;
        }

        public static void Draw(CommandBuffer cb, Material lens, Material flat, Material volume,
            SunFlareView view, Camera cam, PassSettings settings, FlareSettings controls)
        {
            if (lens == null || view.Style == null || view.Visibility <= 0 ||
                !Project(cam, view.Direction, out Vector2 ndc)) return;
            DrawProjected(cb, lens, flat, volume, view, cam, settings, controls, ndc, EdgeFade(ndc));
        }

        internal static void DrawProjected(CommandBuffer cb, Material lens, Material flat, Material volume,
            SunFlareView view, Camera cam, PassSettings settings, FlareSettings controls, Vector2 ndc, float edge)
        {
            float weight = controls.Intensity * view.Style.Intensity * view.Brightness * edge;
            if (weight <= 0.0001f) return;

            bool masked = (volume != null || flat != null) && view.Clouds.Count > 0;
            if (masked)
            {
                cb.GetTemporaryRT(cloudMask, 2, 2, 0, FilterMode.Bilinear, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                cb.SetRenderTarget(cloudMask);
                cb.ClearRenderTarget(false, true, Color.white);
                foreach (PlanetView planet in view.Clouds)
                    PlanetPasses.DrawCloudOcclusion(cb, flat, volume, planet, cam, settings, view.Direction, view.AngularRadius);
                cb.SetGlobalTexture(cloudMask, cloudMask);
            }

            var props = PlanetPasses.block;
            if (view.Air != null) PlanetPasses.FillCommon(view.Air, cam, settings);
            else props.Clear();
            float facing = Mathf.Max(0.2f, Vector3.Dot(cam.transform.forward, view.Direction));
            float radius = Mathf.Max(0.75f / cam.pixelHeight,
                0.5f * Mathf.Tan(view.AngularRadius) * cam.projectionMatrix.m11 / facing);
            var tint = view.Style.Color;
            props.SetVector("_RL_Source", new Vector4(ndc.x, ndc.y, radius, cam.aspect));
            props.SetVector("_RL_Ray", new Vector4(view.Direction.x, view.Direction.y, view.Direction.z, view.EyeDepth));
            props.SetFloat("_RL_DistanceKm", view.SourceDistance * 0.001f);
            props.SetVector("_RL_Transmission", new Vector4(view.UseDepth ? controls.DepthTaps : 0,
                view.Air != null ? 1 : 0, masked ? 1 : 0, view.Visibility));
            props.SetVector("_RL_Emission", new Vector4(tint.r * weight, tint.g * weight, tint.b * weight,
                settings.GammaTarget ? 1 : 0));
            cb.GetTemporaryRT(sensor, 1, 1, 0, FilterMode.Point, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            cb.SetRenderTarget(sensor);
            cb.DrawProcedural(Matrix4x4.identity, lens, 0, MeshTopology.Triangles, 3, 1, props);
            cb.SetGlobalTexture(sensor, sensor);
            cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);

            var style = view.Style;
            float size = Mathf.Max(0.05f, style.Size);
            props.SetVector("_RL_Lens", new Vector4(size, style.Glow, controls.Rays ? style.Rays : 0, style.Blades));
            props.SetVector("_RL_Diffraction", controls.Spikes
                ? new Vector4(style.Spikes, style.SpikeIntensity, style.SpikeLength * size, style.SpikeRotation * Mathf.Deg2Rad)
                : Vector4.zero);
            props.SetVector("_RL_Internal", new Vector4(style.GhostSize * size, style.Ghosts,
                controls.Halo ? style.Halo : 0, style.HaloRadius * size));
            props.SetVector("_RL_SensorBloom", new Vector4(controls.Streak ? style.Streak : 0,
                style.StreakLength * size, settings.HdrTarget ? controls.HdrGain : 1, 0));
            int returns = style.Ghosts > 0 ? Mathf.Clamp(controls.GhostCount, 0, 8) : 0;
            cb.DrawProcedural(Matrix4x4.identity, lens, 1, MeshTopology.Triangles, 6 * (3 + returns), 1, props);
            cb.ReleaseTemporaryRT(sensor);
            if (masked) cb.ReleaseTemporaryRT(cloudMask);
        }
    }
}
