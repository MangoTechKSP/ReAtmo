using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    /// <summary>How one star's flare looks. Sizes are in screen heights; strengths are relative, 1 = as designed.</summary>
    public sealed class SunFlareStyle
    {
        public Color Color = new Color(1f, 0.96f, 0.90f);
        public float Intensity = 1f;
        /// <summary>Scales every element except the star's own disc.</summary>
        public float Size = 1f;

        public float Glow = 1f;
        public float Rays = 0.35f;

        public int Spikes = 6;
        public float SpikeIntensity = 0.5f;
        public float SpikeLength = 0.34f;
        /// <summary>Degrees.</summary>
        public float SpikeRotation = 12f;

        public float Ghosts = 1f;
        public float GhostSize = 1f;
        /// <summary>Aperture blades, which give the ghosts their polygon shape; 0 = round.</summary>
        public int Blades = 6;

        public float Halo = 0.5f;
        public float HaloRadius = 0.34f;

        public float Streak = 0.25f;
        public float StreakLength = 0.5f;

        /// <summary>
        /// How the flare weakens with distance from the star: 0 = not at all, 1 = like the light itself
        /// (inverse square). Measured against the home planet's distance.
        /// </summary>
        public float DistanceFalloff = 0.5f;
    }

    /// <summary>One star as seen by one camera in one frame.</summary>
    public sealed class SunFlareView
    {
        public SunFlareStyle Style;
        /// <summary>Unit vector from the camera to the star, world orientation.</summary>
        public Vector3 Direction;
        /// <summary>Radians.</summary>
        public float AngularRadius;
        /// <summary>Fraction of the star's disc not hidden by bodies the script knows about, 0..1.</summary>
        public float Visibility = 1f;
        /// <summary>Brightness relative to the star seen from the reference distance.</summary>
        public float Brightness = 1f;
        /// <summary>Test the camera depth texture for geometry in front of the star.</summary>
        public bool UseDepth;
        /// <summary>The planet whose air the light crosses on its way to the camera, if any.</summary>
        public PlanetView Air;
        /// <summary>Planets whose 2D cloud layers may be in front of the star.</summary>
        public readonly List<PlanetView> Clouds = new List<PlanetView>();
    }

    /// <summary>Per-frame options of the flare pass.</summary>
    public struct FlareSettings
    {
        public float Intensity;
        /// <summary>0..8.</summary>
        public int GhostCount;
        public bool Spikes;
        public bool Rays;
        public bool Halo;
        public bool Streak;
        /// <summary>Depth samples across the star's disc, 1..16.</summary>
        public int DepthTaps;
        public float HdrGain;
    }

    /// <summary>Appends a star's flare to a command buffer: one fullscreen pass, plus a 2 x 2 pixel pass per cloud layer.</summary>
    public static class SunFlarePass
    {
        public const string FlareShader = "ReAtmo/Sun/Flare";

        private static RenderTexture cloudVisibility;
        private static readonly AtmosphereMedium NoAir = AtmosphereMedium.Vacuum(1f);

        /// <summary>Where a direction lands on screen. False when it is behind the camera.</summary>
        /// <param name="ndc">Clip-space position, camera up.</param>
        public static bool Project(Camera cam, Vector3 direction, out Vector2 ndc)
        {
            ndc = Vector2.zero;
            Vector3 v = cam.worldToCameraMatrix.MultiplyVector(direction);
            Vector4 c = cam.projectionMatrix * new Vector4(v.x, v.y, v.z, 0f);
            if (c.w <= 1e-5f) return false;
            ndc = new Vector2(c.x / c.w, c.y / c.w);
            return true;
        }

        /// <summary>1 while the star is on screen, falling to 0 as it moves away past the edge.</summary>
        public static float EdgeFade(Vector2 ndc)
        {
            float over = Mathf.Max(Mathf.Abs(ndc.x), Mathf.Abs(ndc.y)) - 1f;
            return 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(over / 0.65f));
        }

        // Elevation relative to the *visible* limb, including horizon dip.
        // The centre must clear it before the directional proxy lights a surface.
        public static float LocalSunlight(double distance,double radius,double elevationSin,double discSin)
        {
            double r=System.Math.Max(distance,radius);
            double dip=System.Math.Sqrt((r-radius)*(r+radius))/System.Math.Max(r,1);
            float h=(float)((elevationSin+dip)/System.Math.Max(discSin,1e-6));
            return Mathf.SmoothStep(0,1,Mathf.Clamp01(h));
        }

        /// <summary>
        /// Fraction of a star's disc left visible by a body's disc in front of it. All arguments are angles
        /// in radians as seen from the camera: separation of the two centres and the two radii.
        /// </summary>
        public static float DiscVisibility(double separation, double starRadius, double bodyRadius)
        {
            double rs = System.Math.Max(starRadius, 1e-9), rb = bodyRadius, d = separation;
            if (d >= rs + rb) return 1f;
            if (d <= rb - rs) return 0f;
            if (d <= rs - rb) return (float)(1.0 - (rb * rb) / (rs * rs));

            if (rb > 20.0 * rs)
            {
                // The body's edge is practically straight at the scale of the star: a circle cut by a line.
                double h = System.Math.Max(-1.0, System.Math.Min(1.0, (d - rb) / rs));
                return (float)(0.5 + (h * System.Math.Sqrt(1.0 - h * h) + System.Math.Asin(h)) / System.Math.PI);
            }

            double a = rs * rs * System.Math.Acos(Clamp1((d * d + rs * rs - rb * rb) / (2.0 * d * rs)));
            double b = rb * rb * System.Math.Acos(Clamp1((d * d + rb * rb - rs * rs) / (2.0 * d * rb)));
            double c = 0.5 * System.Math.Sqrt(System.Math.Max(0.0, (-d + rs + rb) * (d + rs - rb) * (d - rs + rb) * (d + rs + rb)));
            double covered = (a + b - c) / (System.Math.PI * rs * rs);
            return (float)System.Math.Max(0.0, System.Math.Min(1.0, 1.0 - covered));
        }

        private static double Clamp1(double x) { return System.Math.Max(-1.0, System.Math.Min(1.0, x)); }

        /// <summary>The planet whose air the star's light crosses first on its way to the camera, or null.</summary>
        public static PlanetView FindAir(List<PlanetView> planets, Vector3 direction)
        {
            PlanetView best = null;
            float bestT = float.MaxValue;
            for (int i = 0; i < planets.Count; i++)
            {
                PlanetView pv = planets[i];
                if (!pv.HasAtmosphere) continue;

                float top = pv.Medium.TopRadius;
                Vector3 o = pv.CameraPosKm;
                float along = Vector3.Dot(o, direction);
                float disc = top * top - (o - along * direction).sqrMagnitude;
                if (disc < 0f) continue;
                float root = Mathf.Sqrt(disc);
                if (-along + root <= 0f) continue;      // the air is entirely behind the camera
                float t = Mathf.Max(-along - root, 0f);
                if (t < bestT)
                {
                    bestT = t;
                    best = pv;
                }
            }
            return best;
        }

        public static void Draw(CommandBuffer cb, Material flare, Material cloud, SunFlareView view, Camera cam, PassSettings s, FlareSettings fs)
        {
            Draw(cb, flare, cloud, null, view, cam, s, fs);
        }

        public static void Draw(CommandBuffer cb, Material flare, Material cloud, Material volume, SunFlareView view, Camera cam, PassSettings s, FlareSettings fs)
        {
            if (flare == null || view.Style == null || view.Visibility <= 0f) return;

            Vector2 ndc;
            if (!Project(cam, view.Direction, out ndc)) return;
            float fade = EdgeFade(ndc);
            if (fade <= 0f) return;

            SunFlareStyle style = view.Style;
            float strength = style.Intensity * fs.Intensity * view.Brightness;
            if (strength <= 0f) return;

            // Clouds first: they are drawn into their own small target, after which the camera target is restored.
            bool clouds = false;
            if (cloud != null || volume != null)
            {
                for (int i = 0; i < view.Clouds.Count; i++)
                {
                    PlanetView pv = view.Clouds[i];
                    if (pv.SunOccluders.Count == 0 && pv.Volumes.Count == 0) continue;
                    if (!clouds)
                    {
                        clouds = true;
                        EnsureTarget();
                        cb.SetRenderTarget(cloudVisibility);
                        cb.ClearRenderTarget(false, true, Color.white);
                    }
                    PlanetPasses.DrawCloudOcclusion(cb, cloud, volume, pv, cam, s, view.Direction, view.AngularRadius);
                }
                if (clouds) cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            }

            MaterialPropertyBlock block = PlanetPasses.block;
            if (view.Air != null) PlanetPasses.FillCommon(view.Air, cam, s);
            else
            {
                block.Clear();
                NoAir.Apply(block, 1f);
                AtmosphereLuts.ApplyVacuum(block);
                block.SetVector(ShaderIds.CamPos, new Vector4(0f, 1e6f, 0f, 0f));
                block.SetVector(ShaderIds.Flags, new Vector4(0f, 1f, s.GammaTarget ? 1f : 0f, s.HdrTarget ? 1f : 0f));
            }

            Matrix4x4 proj = cam.projectionMatrix;
            float aspect = cam.aspect;
            // Half the clip-space height is one screen height times 0.5, hence the factor.
            float axial = Vector3.Dot(cam.transform.forward, view.Direction);
            float discRadius = Mathf.Tan(Mathf.Min(view.AngularRadius, 1.2f)) * proj.m11 * 0.5f;
            // Off-axis perspective stretches the projected source radially.
            Vector2 radial = new Vector2(ndc.x * aspect, ndc.y);
            float radialLength = radial.magnitude;
            radial = radialLength > 1e-4f ? radial / radialLength : Vector2.up;
            float stretch = 1f / Mathf.Max(axial, 0.2f);
            block.SetVector("_RS_DiscProjection", new Vector4(radial.x, radial.y, stretch, 0f));
            float pixel = 1f / Mathf.Max(1, cam.pixelHeight);
            float testRadius = Mathf.Max(discRadius * stretch, 0.75f * pixel) * 2f;
            int taps = view.UseDepth ? Mathf.Clamp(fs.DepthTaps, 1, 16) : 0;

            Color c = style.Color;
            block.SetVector(ShaderIds.StarDir, new Vector4(view.Direction.x, view.Direction.y, view.Direction.z, view.AngularRadius));
            block.SetVector(ShaderIds.StarScreen, new Vector4(ndc.x * aspect * 0.5f, ndc.y * 0.5f, discRadius, aspect));
            block.SetVector(ShaderIds.StarNdc, new Vector4(ndc.x, ndc.y, testRadius, taps));
            block.SetVector(ShaderIds.StarColor, new Vector4(c.r * strength, c.g * strength, c.b * strength, Mathf.Clamp01(view.Visibility) * fade));
            block.SetVector(ShaderIds.StarGlow, new Vector4(style.Glow, style.Size, fs.Rays ? style.Rays : 0f, fs.HdrGain));
            block.SetVector(ShaderIds.StarSpikes, new Vector4(fs.Spikes ? style.Spikes : 0, style.SpikeIntensity, style.SpikeLength, style.SpikeRotation * Mathf.Deg2Rad));
            block.SetVector(ShaderIds.StarGhosts, new Vector4(Mathf.Clamp(fs.GhostCount, 0, 8), style.Ghosts, style.GhostSize * style.Size, style.Blades));
            block.SetVector(ShaderIds.StarExtra, new Vector4(fs.Halo ? style.Halo : 0f, style.HaloRadius, fs.Streak ? style.Streak : 0f, style.StreakLength));
            block.SetVector(ShaderIds.StarAtmo, new Vector4(view.Air != null ? 1f : 0f, clouds ? 1f : 0f, 0f, 0f));
            block.SetTexture(ShaderIds.StarCloudVis, clouds ? (Texture)cloudVisibility : Texture2D.whiteTexture);

            cb.DrawProcedural(Matrix4x4.identity, flare, s.HdrTarget ? 1 : 0, MeshTopology.Triangles, 3, 1, block);
        }

        private static void EnsureTarget()
        {
            if (cloudVisibility != null && cloudVisibility.IsCreated()) return;
            if (cloudVisibility == null)
            {
                cloudVisibility = new RenderTexture(2, 2, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                {
                    name = "ReAtmo star cloud visibility",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    useMipMap = false,
                    hideFlags = HideFlags.HideAndDontSave
                };
            }
            cloudVisibility.Create();
        }

        public static void Release()
        {
            if (cloudVisibility == null) return;
            cloudVisibility.Release();
            if (Application.isPlaying) Object.Destroy(cloudVisibility);
            else Object.DestroyImmediate(cloudVisibility);
            cloudVisibility = null;
        }
    }
}
