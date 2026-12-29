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

        // Keep the shape on the style. The same view is reused for stars,
        // nozzles and lamps, but each nozzle group supplies its own tint.
        internal bool HorizontalPlume { get; private set; }
        public static SunFlareStyle CreatePlume() => new SunFlareStyle
        {
            HorizontalPlume = true, Color = new Color(1, 0.64f, 0.39f),
            Glow = 0.82f, Size = 0.48f, Streak = 0.15f,
            Ghosts = 0, SpikeIntensity = 0, Halo = 0, Rays = 0
        };
    }

    public sealed partial class SunFlareView
    {
        public SunFlareStyle Style;
        public Vector3 Direction;
        // Apparent vertical in the tangent plane of Direction. Only the
        // photosphere and its depth probes follow atmospheric flattening.
        public Vector3 ApparentUp;
        public float VerticalScale = 1f;
        public float AngularRadius, Visibility = 1, Brightness = 1;
        public bool UseDepth;
        // Forward depth in camera world units. Zero means an astronomical source.
        public float EyeDepth;
        public float SourceDistance;
        public PlanetView Air;
        internal Texture FarMask;
        internal Vector4 FarTile;
        public readonly List<PlanetView> Clouds = new List<PlanetView>();
        // Angular plane in stellar radii, with +Y towards camera up. The
        // constant is factored on the CPU to keep a planet-sized limb stable.
        // Beyond the shader limit the exact CPU union still controls flux.
        internal readonly Vector4[] Limbs = new Vector4[8];
        internal int LimbCount;
        public void ResetLimbs()
        {
            LimbCount = 0;
            HasCurves = false;
            overflow?.Clear();
        }

        public void AddLimb(Vector2 tangent, double separation, double radius)
        {
            if (!(radius > 0)) return;
            double norm = 0.5 / Math.Max(1e-6, radius);
            double slope = -2 * separation * norm;
            AppendMask(new Vector4((float)(slope * tangent.x), (float)(slope * tangent.y),
                (float)((separation - radius) * (separation + radius) * norm), (float)norm), Vector4.zero, Vector4.zero);
        }
    }

    public struct FlareSettings
    {
        public float Intensity, HdrGain;
        public int GhostCount, DepthTaps;
        public bool Spikes, Rays, Halo, Streak, ResolveDisc;
    }

    public static class SunFlarePass
    {
        public const string FlareShader = "ReAtmo/Optics/Lens";
        // Keep geometry queries independent of the graphics device.
        private static class LensTargets
        {
            internal static readonly int Sensor = Shader.PropertyToID("_RL_Sensor");
            internal static readonly int CloudMask = Shader.PropertyToID("_RL_CloudMask");
        }

        // Thin spherical surfaces in millimetres, traced once per domain. Each
        // selected path reflects at the rear surface, then a front surface,
        // and exits towards the same sensor as the unreflected image.
        private static class Objective
        {
            static readonly double[] z = { 0, 5, 10, 12.5, 20, 25 };
            static readonly double[] curvature = { 35, -65, -38, 42, 30, -50 };
            static readonly double[] glass = { 1, 1.52, 1, 1.68, 1, 1.52, 1 };
            static readonly double[] coating = { 500, 566, 605, 455, 535, 630 };
            static readonly int[] pairs = { 5,0, 2,1, 4,3, 3,0, 5,2, 4,0, 5,3, 2,0 };
            internal static readonly Vector4[] Image = new Vector4[8], Tint = new Vector4[8];

            static Objective()
            {
                Trace(1, 0, -1, -1, out double h, out double slope);
                double film = -h / slope;
                double Sensor(double y, double angle, int rear, int front)
                {
                    Trace(y, angle, rear, front, out double height, out double tangent);
                    return height + tangent * film;
                }
                double focal = Sensor(0, 1, -1, -1);
                for (int i = 0; i < Image.Length; i++)
                {
                    int rear = pairs[2*i], front = pairs[2*i+1];
                    float scale = (float)(Sensor(0, 1, rear, front) / focal);
                    float blur = (float)(Math.Abs(Sensor(1, 0, rear, front)) * 0.9 / 36);
                    // Display gain and finite pupil falloff are artistic exposure
                    // controls. The spectral ratios come from the two films.
                    float power = 65f / (1 + 320 * blur * blur);
                    float Band(double nm) => (float)(Reflectance(rear, nm) * Reflectance(front, nm));
                    Image[i] = new Vector4(scale, blur, power, 0);
                    Tint[i] = new Vector4(Band(650), Band(550), Band(450), 0);
                }
            }

            static void Trace(double height, double angle, int rear, int front, out double h, out double slope)
            {
                int step = 1;
                h = height;
                slope = angle;
                double last = 0;
                for (int i = 0; i < z.Length; i += step)
                {
                    h += slope * (z[i] - last);
                    last = z[i];
                    double normal = -h / curvature[i];
                    if (step > 0 ? i == rear : i == front)
                    {
                        slope = 2 * normal - slope;
                        step = -step;
                        if (step > 0) rear = -1;
                    }
                    else
                    {
                        double ratio = glass[i] / glass[i+1];
                        slope = normal + (slope - normal) * (step > 0 ? ratio : 1 / ratio);
                    }
                }
            }

            static double Reflectance(int i, double nm)
            {
                const double film = 1.38;
                double n = Math.Max(glass[i], glass[i+1]);
                double a = (1 - film) / (1 + film), b = (film - n) / (film + n);
                double phase = 2 * a * b * Math.Cos(Math.PI * coating[i] / nm);
                return (a*a + b*b + phase) / (1 + a*a*b*b + phase);
            }
        }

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
            if (!(radius > 0)) return 1;
            double ratio = radius / Math.Max(radius, distance);
            double horizon = -Math.Sqrt(Math.Max(0, 1 - ratio * ratio));
            double half = Math.Asin(Math.Min(1, Math.Max(discSin, 1e-10)));
            // |sin(a) - sin(b)| <= |a-b|. Only resolve the narrow partial band.
            if (elevationSin >= horizon + half) return 1;
            if (elevationSin <= horizon - half) return 0;
            return DiscVisibility(Math.Acos(Math.Max(-1, Math.Min(1, -elevationSin))), half, Math.Asin(ratio));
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

        public static PlanetView FindAir(List<PlanetView> planets, Vector3 direction) =>
            FindAir(planets, direction, 0);

        public static PlanetView FindAir(List<PlanetView> planets, Vector3 direction, float distance)
        {
            PlanetView intersected = null;
            float first = distance > 0 ? distance * 0.001f : float.PositiveInfinity;
            foreach (PlanetView planet in planets)
            {
                if (!planet.HasAtmosphere) continue;
                // Both endpoints must use the same frame as PathTransmission.
                Vector3 ray = planet.AtmosphereFrame.MultiplyVector(direction);
                float scale = ray.magnitude;
                if (!(scale > 1e-6f)) continue;
                ray /= scale;
                Vector3 origin = planet.AtmosphereFrame.MultiplyVector(planet.CameraPosKm);
                float along = -Vector3.Dot(ray, origin);
                float impact = Vector3.Cross(ray, origin).sqrMagnitude;
                float top = planet.Medium.TopRadius;
                if (impact > top * top) continue;
                float reach = Mathf.Sqrt(top * top - impact);
                // Compare path lengths in world km even between different spheroids.
                float entry = Mathf.Max(0, along - reach) / scale;
                if (along + reach <= 0 || entry >= first) continue;
                first = entry;
                intersected = planet;
            }
            return intersected;
        }

        public static bool CloudsInRange(PlanetView planet, Vector3 direction, float distance) =>
            CloudsInRange(planet, direction, distance, float.PositiveInfinity);

        // Reject unrelated bodies before allocating the lens mask. Preserve
        // grazing discs, including all four rays sampled by the cloud shaders.
        public static bool CloudsInRange(PlanetView planet, Vector3 direction, float distance, float disc)
        {
            if (planet.Volumes.Count == 0 && planet.SunOccluders.Count == 0) return false;
            Vector3 eye = planet.AtmosphereFrame.MultiplyVector(planet.CameraPosKm);
            Vector3 ray = planet.AtmosphereFrame.MultiplyVector(direction);
            float radius = eye.magnitude;
            if (distance <= 0)
            {
                float outer = planet.RadiusKm;
                foreach (var layer in planet.Volumes)
                    outer = Mathf.Max(outer, planet.RadiusKm + layer.BottomKm + Mathf.Max(0.05f, layer.ThicknessKm) + VolumeCloudPass.CrownKm(planet.Volumes,layer));
                foreach (var layer in planet.SunOccluders)
                    outer = Mathf.Max(outer, layer.OuterRadiusKm(planet.RadiusKm));
                if (radius <= outer + 0.003f) return true;
                float margin = radius * (disc + 0.000002f) + 0.003f;
                float size = ray.magnitude;
                if (Vector3.Dot(eye, ray) > margin * size) return false;
                float limit = (outer + margin) * size;
                return Vector3.Cross(eye, ray).sqrMagnitude <= limit * limit;
            }
            float altitude = Mathf.Max(0.0005f, radius - planet.RadiusKm);
            float reach = distance * 0.001f * ray.magnitude + 0.003f;
            foreach (var layer in planet.Volumes)
                if (layer.CoverageReady && altitude + reach >= layer.BottomKm &&
                    altitude - reach <= layer.BottomKm + Mathf.Max(0.05f, layer.ThicknessKm) + VolumeCloudPass.CrownKm(planet.Volumes,layer)) return true;
            foreach (var layer in planet.SunOccluders)
                if (Mathf.Abs(altitude - layer.AltitudeKm) <= reach + layer.ShellHalfDepthKm) return true;
            return false;
        }

        public static void Draw(CommandBuffer cb, Material lens, Material flat, Material volume,
            SunFlareView view, Camera cam, PassSettings settings, FlareSettings controls)
        {
            if (lens == null || view.Style == null || view.Visibility <= 0 ||
                !Project(cam, view.Direction, out Vector2 ndc)) return;
            DrawProjected(cb, lens, flat, volume, view, cam, settings, controls, ndc, EdgeFade(ndc));
        }

        public static Vector3 CameraUp(Camera cam) =>
            cam.cameraToWorldMatrix.MultiplyVector(Vector3.up).normalized;

        internal static float DiscRadius(SunFlareView view, Camera cam)
        {
            float facing = Mathf.Max(0.2f, -cam.worldToCameraMatrix.MultiplyVector(view.Direction).z);
            return Mathf.Max(0.75f / cam.pixelHeight,
                0.5f * Mathf.Tan(view.AngularRadius) * Mathf.Abs(cam.projectionMatrix.m11) / facing);
        }

        // Map tangent-plane stellar radii to offsets in units of the lens
        // radius. Subtract the projected centre before division to retain
        // precision for small stars far from the optical axis.
        internal static float BindDisc(MaterialPropertyBlock block, SunFlareView view, Camera cam, Vector2 centre)
        {
            float radius = DiscRadius(view, cam);
            block.SetVector(ShaderIds.RL_Source, new Vector4(centre.x, centre.y, radius, cam.aspect));
            block.SetVector(ShaderIds.RL_Perspective, Vector4.zero);
            if (view.EyeDepth > 0 || view.Style?.HorizontalPlume == true || radius * cam.pixelHeight < 2) return radius;
            Vector3 axis = view.Direction.normalized;
            SunFlareView.DiscAxes(axis, CameraUp(cam), out Vector3 right, out Vector3 up);
            if (view.VerticalScale != 1f && view.ApparentUp.sqrMagnitude > 1e-8f)
            {
                Vector3 vertical = Vector3.ProjectOnPlane(view.ApparentUp, axis).normalized;
                float change = Mathf.Clamp(view.VerticalScale, .05f, 1f) - 1f;
                right += vertical * (change * Vector3.Dot(vertical, right));
                up += vertical * (change * Vector3.Dot(vertical, up));
            }
            Matrix4x4 vp = cam.projectionMatrix * cam.worldToCameraMatrix;
            Vector4 origin = vp * new Vector4(axis.x, axis.y, axis.z, 0);
            if (origin.w <= .0001f) return radius;
            float scale = Mathf.Tan(view.AngularRadius) / origin.w;
            Vector4 x = (vp * new Vector4(right.x, right.y, right.z, 0)) * scale;
            Vector4 y = (vp * new Vector4(up.x, up.y, up.z, 0)) * scale;
            float a = (x.x - centre.x * x.w) * cam.aspect / (2 * radius);
            float b = (y.x - centre.x * y.w) * cam.aspect / (2 * radius);
            float c = (x.y - centre.y * x.w) / (2 * radius);
            float d = (y.y - centre.y * y.w) / (2 * radius);
            float det = a * d - b * c;
            if (Mathf.Abs(det) < 1e-6f) return radius;
            float support = 1.12f * Mathf.Sqrt(Mathf.Max(a*a+b*b, c*c+d*d));
            float denominator = Mathf.Max(.01f, 1f - 1.12f * Mathf.Sqrt(x.w*x.w + y.w*y.w));
            block.SetVector(ShaderIds.RL_DiscMap, new Vector4(a,b,c,d));
            block.SetVector(ShaderIds.RL_DiscInverse, new Vector4(d,-b,-c,a) / det);
            block.SetVector(ShaderIds.RL_Perspective, new Vector4(x.w, y.w, radius * support / denominator, 1));
            return radius;
        }

        internal static void DrawProjected(CommandBuffer cb, Material lens, Material flat, Material volume,
            SunFlareView view, Camera cam, PassSettings settings, FlareSettings controls, Vector2 ndc, float edge)
        {
            float weight = controls.Intensity * view.Style.Intensity * view.Brightness * edge;
            if (weight <= 0.0001f) return;

            int sensor = LensTargets.Sensor, cloudMask = LensTargets.CloudMask;
            bool masked = (volume != null || flat != null) && view.Clouds.Count > 0;
            if (masked)
            {
                cb.GetTemporaryRT(cloudMask, 2, 2, 0, FilterMode.Bilinear, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                cb.SetRenderTarget(cloudMask);
                cb.ClearRenderTarget(false, true, Color.white);
                foreach (PlanetView planet in view.Clouds)
                    PlanetPasses.DrawCloudOcclusion(cb, flat, volume, planet, cam, settings, view.Direction, view.AngularRadius,
                        view.SourceDistance > 0 ? view.SourceDistance * 0.001f *
                            planet.AtmosphereFrame.MultiplyVector(view.Direction).magnitude : 0);
                cb.SetGlobalTexture(cloudMask, cloudMask);
            }

            var props = PlanetPasses.block;
            if (view.Air != null) PlanetPasses.FillCommon(view.Air, cam, settings);
            else props.Clear();
            float radius = BindDisc(props, view, cam, ndc);
            if (view.FarMask != null)
            {
                props.SetVector(ShaderIds.RL_FarTile,view.FarTile);
                props.SetTexture(ShaderIds.RL_FarMask,view.FarMask);
            }
            bool resolve = controls.ResolveDisc && radius * cam.pixelHeight >= 2;
            int limbs = resolve && view.EyeDepth <= 0 && view.LimbCount <= view.Limbs.Length ? view.LimbCount : 0;
            props.SetVector(ShaderIds.RL_Disc, new Vector4(limbs, resolve ? 1 : 0,
                0.5f / (radius * Mathf.Max(1, cam.pixelHeight)), view.EyeDepth <= 0 ? 1 : 0));
            if (limbs > 0)
            {
                props.SetVectorArray(ShaderIds.RL_Limbs, view.Limbs);
                props.SetFloat(ShaderIds.RL_Shaped, view.HasCurves ? 1 : 0);
                if (view.HasCurves)
                {
                    props.SetVectorArray(ShaderIds.RL_Curves, view.Curves);
                    props.SetVectorArray(ShaderIds.RL_Fronts, view.Fronts);
                }
            }
            var tint = view.Style.Color;
            props.SetVector(ShaderIds.RL_Ray, new Vector4(view.Direction.x, view.Direction.y, view.Direction.z, view.EyeDepth));
            props.SetFloat(ShaderIds.RL_DistanceKm, view.SourceDistance * 0.001f);
            props.SetVector(ShaderIds.RL_Transmission, new Vector4(view.UseDepth ? controls.DepthTaps : 0,
                view.Air != null ? 1 : 0, masked ? 1 : 0, view.Visibility));
            props.SetVector(ShaderIds.RL_Emission, new Vector4(tint.r * weight, tint.g * weight, tint.b * weight,
                settings.GammaTarget ? 1 : 0));
            cb.GetTemporaryRT(sensor, 1, 1, 0, FilterMode.Point, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            cb.SetRenderTarget(sensor);
            cb.DrawProcedural(Matrix4x4.identity, lens, 0, MeshTopology.Triangles, 3, 1, props);
            cb.SetGlobalTexture(sensor, sensor);
            cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);

            var style = view.Style;
            float size = Mathf.Max(0.05f, style.Size);
            props.SetVector(ShaderIds.RL_Lens, new Vector4(size, style.Glow, controls.Rays ? style.Rays : 0, style.Blades));
            int arms = controls.Spikes && style.SpikeIntensity > 0 ? Mathf.Clamp(style.Spikes, 0, 32) : 0;
            props.SetVector(ShaderIds.RL_Diffraction, new Vector4(arms, style.SpikeIntensity,
                style.SpikeLength * size, style.SpikeRotation * Mathf.Deg2Rad));
            props.SetVector(ShaderIds.RL_Internal, new Vector4(style.GhostSize * size, style.Ghosts,
                controls.Halo ? style.Halo : 0, style.HaloRadius * size));
            props.SetVector(ShaderIds.RL_SensorBloom, new Vector4(controls.Streak ? style.Streak : 0,
                style.StreakLength * size, settings.HdrTarget ? controls.HdrGain : 1, style.HorizontalPlume ? 1 : 0));
            int returns = style.Ghosts > 0 ? Mathf.Clamp(controls.GhostCount, 0, 8) : 0;
            if (returns != 0)
            {
                props.SetVectorArray(ShaderIds.RL_Image, Objective.Image);
                props.SetVectorArray(ShaderIds.RL_Tint, Objective.Tint);
            }
            // A nozzle only needs the horizontal response, with no disc, halo or reflections.
            // With only the solar disc and glow, skip both empty lens quads.
            bool discOnly = arms == 0 && returns == 0 && !controls.Halo && !controls.Streak;
            int elements = style.HorizontalPlume || discOnly ? 1 : 3 + arms + returns;
            cb.DrawProcedural(Matrix4x4.identity, lens, 1, MeshTopology.Triangles, 6 * elements, 1, props);
            cb.ReleaseTemporaryRT(sensor);
            if (masked) cb.ReleaseTemporaryRT(cloudMask);
        }
    }
}
