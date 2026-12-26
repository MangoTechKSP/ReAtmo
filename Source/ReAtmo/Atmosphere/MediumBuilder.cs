using System.Collections.Generic;
using ReAtmo.Config;
using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo.Atmosphere
{
    /// <summary>
    /// Turns an ATMOSPHERE config node into physical values for one body. The config is scale-free
    /// (optical depths and relative lengths); the body's radius and atmosphere depth come from the game.
    /// </summary>
    public static class MediumBuilder
    {
        /// <returns>Null when the node is missing or the body has no atmosphere depth to scale by.</returns>
        public static AtmosphereMedium Build(ConfigNode atmo, double radiusM, double atmosphereHeightM, List<string> problems)
        {
            if (atmo == null) return null;

            // A config may give its own depth, which also lets a body the game treats as airless have an atmosphere.
            double heightM = LengthOr(atmo, "height", atmosphereHeightM, radiusM, atmosphereHeightM);
            float radiusKm = (float)(radiusM / 1000.0), heightKm = (float)(heightM / 1000.0);
            if (!(radiusKm > 0 && heightKm > 0 && radiusKm + heightKm > radiusKm &&
                (radiusKm + heightKm) * (radiusKm + heightKm) < float.PositiveInfinity))
            {
                if (problems != null) problems.Add("ATMOSPHERE needs a finite positive radius and a resolvable height");
                return null;
            }

            var m = new AtmosphereMedium
            {
                GroundRadius = radiusKm,
                Height = heightKm,
                LimbHaze = Mathf.Clamp(Float(atmo.GetValue("limbHaze"), 0), 0f, 0.08f),
                OceanDaylight = Mathf.Clamp01(Float(atmo.GetValue("oceanDaylight"), 0f)),
                HighSurfaceGain = Mathf.Clamp(Float(atmo.GetValue("highSurfaceGain"), 1f), 1f, 4f),
                HdrDaylightGain = Mathf.Clamp(Float(atmo.GetValue("hdrDaylightGain"), 1f), 1f, 10f),
                SkyGain = Mathf.Clamp(Float(atmo.GetValue("skyGain"), 1f), 0.25f, 4f),
                HdrSkyGain = Mathf.Clamp(Float(atmo.GetValue("hdrSkyGain"), 1f), 0.25f, 10f),
                GroundAlbedo = Vec3(atmo.GetValue("groundAlbedo"), new Vector3(0.3f, 0.3f, 0.3f))
            };

            ConfigNode rayleigh = atmo.GetNode("RAYLEIGH");
            if (rayleigh != null)
            {
                double scale = LengthOr(rayleigh, "scaleHeight", 0.08 * heightM, radiusM, heightM) / 1000.0;
                m.RayleighScaleHeight = (float)scale;
                m.RayleighScattering = Vec3(rayleigh.GetValue("zenithOpticalDepth"), Vector3.zero) / (float)scale;
            }

            ConfigNode mie = atmo.GetNode("MIE");
            if (mie != null)
            {
                double scale = LengthOr(mie, "scaleHeight", 0.012 * heightM, radiusM, heightM) / 1000.0;
                m.MieScaleHeight = (float)scale;
                m.MieScattering = Vec3(mie.GetValue("zenithOpticalDepth"), Vector3.zero) / (float)scale;
                m.MieExtinction = m.MieScattering * (1f + Mathf.Max(0f, Float(mie.GetValue("absorptionRatio"), 0.11f)));
                m.MieAnisotropy = Mathf.Clamp(Float(mie.GetValue("anisotropy"), 0.8f), -0.95f, 0.95f);
            }

            ConfigNode ozone = atmo.GetNode("OZONE");
            if (ozone != null)
            {
                double half = LengthOr(ozone, "halfWidth", 0.15 * heightM, radiusM, heightM) / 1000.0;
                m.AbsorptionHalfWidth = (float)half;
                m.AbsorptionCenter = (float)(LengthOr(ozone, "center", 0.25 * heightM, radiusM, heightM) / 1000.0);
                // A tent of half width w and unit peak has area w, so peak absorption = optical depth / w.
                m.Absorption = Vec3(ozone.GetValue("zenithOpticalDepth"), Vector3.zero) / (float)half;
            }

            if (!ValidOptics(m.RayleighScattering) || !ValidOptics(m.MieScattering)
                || !ValidOptics(m.MieExtinction) || !ValidOptics(m.Absorption))
            {
                problems?.Add("ATMOSPHERE contains a negative or non-finite optical coefficient");
                return null;
            }
            if (m.RayleighScattering == Vector3.zero && m.MieScattering == Vector3.zero)
            {
                if (problems != null) problems.Add("ATMOSPHERE has neither RAYLEIGH nor MIE scattering");
                return null;
            }
            return m;
        }

        private static bool ValidOptics(Vector3 v) =>
            v.x >= 0 && v.y >= 0 && v.z >= 0 && v.sqrMagnitude < float.PositiveInfinity;

        public static double LengthOr(ConfigNode node, string key, double fallbackM, double radiusM, double atmosphereHeightM)
            => LengthOr(node, key, fallbackM, radiusM, atmosphereHeightM, false);

        internal static double LengthOr(ConfigNode node, string key, double fallbackM, double radiusM, double atmosphereHeightM, bool allowZero)
        {
            Length l;
            if (node != null && Length.TryParse(node.GetValue(key), out l))
            {
                if (allowZero && l.Value == 0) return 0;
                double v = l.ToMeters(radiusM, atmosphereHeightM);
                // Cloud radii use float metres and optical scales use float km.
                const double minNormalKm = 1.17549435e-38;
                if (v <= float.MaxValue && v * 0.001 >= minNormalKm) return v;
            }
            return fallbackM;
        }

        public static float Float(string text, float fallback)
        {
            float v;
            return !string.IsNullOrEmpty(text) && ConfigNumber.Single(text.Trim(), out v) ? v : fallback;
        }

        /// <summary>"a, b, c" or a single number applied to all three channels.</summary>
        public static Vector3 Vec3(string text, Vector3 fallback)
        {
            if (string.IsNullOrEmpty(text)) return fallback;
            string[] parts = text.Split(new[] { ',', ' ', '\t' }, System.StringSplitOptions.RemoveEmptyEntries);
            var v = new float[3];
            int n = 0;
            for (int i = 0; i < parts.Length && n < 3; i++)
            {
                float f;
                if (!ConfigNumber.Single(parts[i], out f)) return fallback;
                v[n++] = f;
            }
            if (n == 1) return new Vector3(v[0], v[0], v[0]);
            return n == 3 ? new Vector3(v[0], v[1], v[2]) : fallback;
        }
    }
}
