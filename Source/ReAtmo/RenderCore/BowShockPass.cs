using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    public static class BowShockPass
    {
        public static float Strength(float mach, float speed, float density)
        {
            return Strength(mach, speed, density, out _);
        }

        public static float Strength(float mach, float speed, float density, out float pressurePa)
        {
            pressurePa = 0;
            if (!(mach > 1 && density > 0 && speed > 0)) return 0;
            pressurePa = 0.5f * density * speed * speed;
            // A weak transonic front and highly rarefied air are optically thin.
            float gain = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(1, 1.65f, mach))
                * Mathf.Clamp01(Mathf.Sqrt(pressurePa / 24000f))
                * Mathf.Clamp01(Mathf.Sqrt(density / 0.007f));
            return gain > 0.018f ? gain : 0;
        }

        // All lengths are camera relative, in kilometres. The support point of
        // the fitted ellipsoid moves towards the leading flank at incidence.
        public static void Fit(PlanetView view, Vector3 centre, Vector3 radii, Matrix4x4 worldToHull,
            Vector3 upstream, float mach, float strength, float pressurePa = 0)
        {
            if (!(mach > 1))
            {
                view.BowShock = view.BowFlow = Vector4.zero;
                view.BowSlope = 0;
                return;
            }
            Vector3 n = worldToHull.MultiplyVector(upstream);
            Vector3 scaled = Vector3.Scale(n, radii);
            Vector3 nose = worldToHull.transpose.MultiplyVector(Vector3.Scale(scaled.normalized, radii));
            Vector3 inverse = new Vector3(n.x / radii.x, n.y / radii.y, n.z / radii.z);
            // Equal-area radius of the projected ellipse.
            float radius = Mathf.Sqrt(radii.x * radii.y * radii.z * inverse.magnitude);
            float offset = Mathf.Lerp(1f, 0.60f, Mathf.InverseLerp(1.2f, 5f, mach));
            Vector3 tip = centre + nose + upstream * (offset * radius);
            view.BowShock = new Vector4(tip.x, tip.y, tip.z, strength);
            view.BowFlow = new Vector4(upstream.x, upstream.y, upstream.z, radius);

            // The Mach angle bounds the visible half-angle from below. The
            // projected aspect ratio estimates the extra near-field opening.
            // At fixed Mach, q weights how much of that shoulder is visible,
            // with half the additional contrast at 12 kPa, independent of heat.
            float mu = Mathf.Asin(1f / mach);
            float bluntness = radius / (radius + scaled.magnitude);
            float visible = Mathf.Lerp(0.30f, 1f, pressurePa / (pressurePa + 12000f));
            float angle = Mathf.Lerp(mu, Mathf.PI * 0.5f, 0.5f * bluntness * visible);
            view.BowSlope = Mathf.Tan(angle);
        }

        static readonly int Scene = Shader.PropertyToID("_RB_Scene");

        // Enclose the finite bow in a camera-space box. Include both vertical
        // conventions so the same cropped copy also works with ray/copy flips.
        static bool Bounds(PlanetView view, Camera cam, bool pulse, out Rect rect)
        {
            int w = cam.pixelWidth, h = cam.pixelHeight;
            rect = new Rect(0, 0, w, h);
            if (w < 1 || h < 1 || cam.orthographic) return false;
            float radius = pulse ? view.RefractionFront.w : view.BowFlow.w;
            Vector3 axis = view.BowFlow;
            Vector3 mid = pulse ? (Vector3)view.RefractionFront : (Vector3)view.BowShock - axis * (4.5f * radius);
            Vector3 v = cam.worldToCameraMatrix.MultiplyVector(mid);
            float reach = pulse ? radius * 1.24f : radius * (Mathf.Sqrt(4.5f * 4.5f + 7.4f * 9 + 81 * view.BowSlope * view.BowSlope) + 0.4f);
            float z = -v.z;
            float pixel = PlanetPasses.PixelAngle(cam);
            if (pulse)
            {
                // At any tangent both t and the perpendicular distance are at most
                // the distance to the centre. Skip even the copy inside the shell.
                float distance = mid.magnitude;
                float width = Mathf.Max(0.001f + 0.038f * radius, 1.05f * pixel * distance);
                if (distance + 2.6f * width < radius) return false;
                reach = Mathf.Max(reach, radius + 2.6f * width);
            }
            if (z + reach <= view.TrailNearClipKm || (view.TrailFarClipKm > 0 && z - reach >= view.TrailFarClipKm) ||
                radius < (z - reach) * pixel * 0.7f) return false;
            if (z <= reach || cam.stereoEnabled || cam.allowDynamicResolution ||
                !cam.rect.Equals(new Rect(0, 0, 1, 1))) return true;
            Matrix4x4 p = cam.projectionMatrix;
            if (p.m01 != 0 || p.m10 != 0 || p.m32 != -1 || p.m33 != 0) return true;
            float x = (1 + p.m00 * v.x / z - p.m02) * 0.5f * w;
            float dx = 0.5f * w * p.m00 * reach * (1 + Mathf.Abs(v.x / z)) / (z - reach);
            float dy = 0.5f * h * (p.m11 * (Mathf.Abs(v.y) + reach) / (z - reach) + Mathf.Abs(p.m12));
            int left = Mathf.Max(0, Mathf.FloorToInt(x - dx - 13));
            int right = Mathf.Min(w, Mathf.CeilToInt(x + dx + 13));
            int bottom = Mathf.Max(0, Mathf.FloorToInt(0.5f * h - dy - 13));
            rect = new Rect(left, bottom, right - left, h - 2 * bottom);
            return right > left && h > 2 * bottom;
        }

        public static bool Draw(CommandBuffer cb, Material material, PlanetView view, Camera cam, PassSettings settings)
        {
            if (view.BelowWater || !view.UseDepth || material == null || !material.shader.isSupported || material.passCount < 2) return false;
            bool drew = false;
            if (view.BowShock.w > 0) drew = DrawFront(cb, material, view, cam, settings, false);
            if (view.BlastRefraction && view.RefractionGain > 0.025f && view.RefractionFront.w>0)
                drew |= DrawFront(cb, material, view, cam, settings, true);
            return drew;
        }

        static bool DrawFront(CommandBuffer cb, Material material, PlanetView view, Camera cam, PassSettings settings, bool pulse)
        {
            if (!Bounds(view,cam,pulse,out Rect rect)) return false;
            float iw = 1f / cam.pixelWidth, ih = 1f / cam.pixelHeight;
            Vector2 scale = new Vector2(rect.width * iw, rect.height * ih);
            Vector2 offset = new Vector2(rect.x * iw, rect.y * ih);
            PlanetPasses.FillCommon(view, cam, settings);
            var block = PlanetPasses.block;
            block.SetVector(ShaderIds.RB_Tip, pulse ? view.RefractionFront : view.BowShock);
            block.SetVector(ShaderIds.RB_Axis, view.BowFlow);
            block.SetVector(ShaderIds.RB_Clip, new Vector4(view.TrailNearClipKm, view.TrailFarClipKm,
                view.CloudBuffer ? view.VolumeWeight : 0, 0));
            block.SetVector(ShaderIds.RB_Crop, new Vector4(offset.x, offset.y, 1 / scale.x, 1 / scale.y));
            block.SetVector(ShaderIds.RB_Pixel, new Vector4(iw, ih, view.BowSlope, pulse ? view.RefractionGain : 0));
            block.SetVector(ShaderIds.RB_Heat, new Vector4(pulse ? 0 : view.PlasmaPreview ? view.PlasmaActualHeat : view.PlasmaCenter.w, (float)(view.Time % 512), 0, 0));
            cb.GetTemporaryRT(Scene, (int)rect.width, (int)rect.height, 0, FilterMode.Bilinear,
                settings.HdrTarget ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default);
            cb.Blit(BuiltinRenderTextureType.CurrentActive, Scene, scale, offset);
            cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            cb.EnableScissorRect(rect);
            cb.DrawProcedural(Matrix4x4.identity, material, 1, MeshTopology.Triangles, 3, 1, block);
            cb.DisableScissorRect();
            cb.ReleaseTemporaryRT(Scene);
            return true;
        }
    }
}
