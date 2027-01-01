using UnityEngine;

namespace ReAtmo.RenderCore
{
    /// <summary>
    /// Picks a view-ray step count from the camera's place in the cloud layer.
    /// Close, grazing decks need a dense march; distant or steep views do not.
    /// The frame budget may still lower the result when the frame is late.
    /// </summary>
    public static class CloudStepPlan
    {
        public const int MinSteps = 16;
        public const int MaxSteps = 8192;

        // Match the render target exactly when calculating the memory budget.
        public static int BufferSize(int pixels, float divisor) =>
            Mathf.Max(8, (int)(pixels / Mathf.Clamp(divisor, 1f, 8f)));

        // Record the adaptive step count before manual scaling, so a single
        // slider tick cannot halve both axes of the shaft map.
        public static void ApplyWork(ref VolumeSettings settings, PassSettings pass)
        {
            float work = pass.WorkScale;
            if (work >= 1f) return;
            settings.UnscaledSteps = settings.Steps;
            settings.Steps = Mathf.Max(MinSteps, Mathf.RoundToInt(settings.Steps * work));
            int limit = Mathf.RoundToInt(Mathf.Lerp(2f, 8f, work * 2f - 1f));
            settings.LightSteps = Mathf.Clamp(Mathf.RoundToInt(settings.LightSteps * work), 1, limit);
            settings.StepLength = (settings.StepLength >= 0.5f ? settings.StepLength : 12f) / work;
        }

        // Height above sea level, not distance from the centre. Keep the entire
        // volume through one body radius and hand off over the next half-radius.
        public static float OrbitalVolumeWeight(float altitudeKm, float radiusKm)
        {
            return 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(radiusKm, 1.5f * radiusKm, altitudeKm));
        }

        /// <param name="baseline">Manual step setting, used as the floor for ordinary views.</param>
        /// <param name="altitudeKm">Camera altitude above the ground radius.</param>
        /// <param name="bottomKm">Bottom of the liquid cloud layer.</param>
        /// <param name="thicknessKm">Layer thickness.</param>
        /// <param name="lookRadial">Camera forward dotted with the local up axis. Looking down is negative.</param>
        public static int Choose(int baseline, float altitudeKm, float bottomKm, float thicknessKm, float lookRadial)
        {
            baseline = Mathf.Clamp(baseline, MinSteps, MaxSteps);
            float thickness = Mathf.Max(thicknessKm, 0.2f);
            float top = bottomKm + thickness;
            float gap = altitudeKm < bottomKm ? bottomKm - altitudeKm
                : altitudeKm > top ? altitudeKm - top : 0f;
            // 1 when the view runs along the deck, 0 when it looks steeply through it.
            float across = 1f - Mathf.Clamp01((-lookRadial - 0.12f) / 0.72f);

            int need = baseline;
            if (gap <= 0.20f)
                need = Mathf.Max(need, across > 0.32f ? 160 : 128);
            else if (gap < 2.8f)
                need = Mathf.Max(need, across > 0.38f ? 160 : 112);
            else if (gap < 9f)
                need = Mathf.Max(need, across > 0.42f ? 96 : 80);
            else if (gap < 28f)
                need = Mathf.Max(need, Mathf.Min(Mathf.Max(baseline, 72), MaxSteps));

            return Mathf.Clamp(need, MinSteps, MaxSteps);
        }

        // Only change per-camera value copies. Do not rebuild weather maps or
        // persist a different quality preset for a single stock screenshot.
        public static void CaptureAtmosphere(ref PassSettings s)
        {
            s.WorkFraction = 1f;
            s.Steps = 64;
            s.ExactComposite = true;
        }

        public static void CaptureClouds(ref VolumeSettings s)
        {
            s.Downscale = 1;
            // These select the sampling density of one local page. The
            // underlying weather field and physical page size stay unchanged.
            s.CoverageSize = 16384;
            s.WeatherSize = 65536;
            s.Steps = Mathf.Max(640, s.Steps);
            s.StepLength = 0.5f;
            s.LightSteps = 8;
            s.Detail = s.NearDetail = true;
            s.LowCost = false;
            s.ShadowWork = 1;
            // Seed the usual native buffers with the independent full march.
            // Ordinary lower-resolution histories are left alone.
            s.Adaptive = Vector4.zero;
            s.FullCapture = true;
            if (s.NativeCycle == 0) s.History = null;
        }

        // Optional ceilings are applied after adaptive selection. They never
        // raise a lower manual setting, or enable a feature the player disabled.
        public static void LimitCost(ref VolumeSettings s, int tier)
        {
            if (tier <= 0) return;
            s.Downscale = Mathf.Max(s.Downscale, tier == 1 ? 2 : tier == 2 ? 3 : 4);
            s.Steps = Mathf.Min(s.Steps, tier == 1 ? 72 : tier == 2 ? 52 : 36);
            s.LightSteps = Mathf.Min(s.LightSteps, tier == 1 ? 3 : tier == 2 ? 2 : 1);
            s.LowCost = true;
            if (tier >= 3)
            {
                s.DisableShafts = true;
                s.NearDetail = false;
            }
        }

        // Shared with the editor regression views. Manual mode keeps the requested
        // divisor, including full resolution, when no automatic target is active.
        public static void Configure(ref VolumeSettings settings, PlanetView view, Camera camera,
            bool efficient, bool automatic, bool hasTarget, CloudFrameBudget budget)
        {
            if (efficient)
            {
                settings.Downscale = Mathf.Max(settings.Downscale, 2);
                settings.LowCost = true;
                settings.Steps = Mathf.Min(settings.Steps, 52);
                settings.LightSteps = Mathf.Min(settings.LightSteps, 4);
            }
            else if (automatic)
            {
                float altitude = view.CameraPosKm.magnitude - view.RadiusKm;
                NearestLiquid(view.Volumes, altitude, out float bottom, out float thickness);
                float look = Vector3.Dot(camera.transform.forward, view.CameraPosKm.normalized);
                settings.Steps = Choose(settings.Steps, altitude, bottom, thickness, look);
                if (hasTarget)
                {
                    settings.Downscale = Mathf.Max(settings.Downscale, 2);
                    // The shader reserves extra intervals for long grazing rays.
                    int viewCap = Mathf.RoundToInt(Mathf.Lerp(96, 104, 1 - Mathf.Abs(look)));
                    settings.Steps = Mathf.Min(settings.Steps, viewCap);
                    settings.LightSteps = Mathf.Min(settings.LightSteps, 4);
                }
            }

            if (efficient || automatic && hasTarget)
            {
                while (settings.Downscale < 4 &&
                    (long)BufferSize(camera.pixelWidth, settings.Downscale) * BufferSize(camera.pixelHeight, settings.Downscale) * 24 > 32L * 1024 * 1024)
                    settings.Downscale = Mathf.Min(4f, settings.Downscale + 0.25f);
                budget.Apply(ref settings, automatic && !efficient);
                if (budget.Level >= 2) settings.LowCost = true;
                if (budget.Level == 3) settings.Downscale = Mathf.Max(settings.Downscale, 3);
            }
        }

        /// <summary>Nearest liquid layer, ignoring thin ice decks whose march is already short.</summary>
        public static void NearestLiquid(System.Collections.Generic.IList<VolumeCloudLayer> layers, float altitudeKm,
            out float bottomKm, out float thicknessKm)
        {
            bottomKm = 1.5f;
            thicknessKm = 3.5f;
            if (layers == null) return;
            float best = 1e9f;
            for (int i = 0; i < layers.Count; i++)
            {
                VolumeCloudLayer layer = layers[i];
                if (layer == null || (layer.Flat != null && layer.Flat.Cirrus)) continue;
                float depth = layer.ThicknessKm + VolumeCloudPass.CrownKm(layers,layer);
                float top = layer.BottomKm + depth;
                float gap = altitudeKm < layer.BottomKm ? layer.BottomKm - altitudeKm
                    : altitudeKm > top ? altitudeKm - top : 0f;
                if (gap >= best) continue;
                best = gap;
                bottomKm = layer.BottomKm;
                thicknessKm = depth;
            }
        }
    }
}
