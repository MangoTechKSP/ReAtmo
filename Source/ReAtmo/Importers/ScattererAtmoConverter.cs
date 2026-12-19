using System.Collections.Generic;

namespace ReAtmo.Importers
{
    /// <summary>
    /// Converts a Scatterer "Atmo" node into a ReAtmo ATMOSPHERE node.
    ///
    /// Scatterer states scattering as a coefficient per kilometre plus a scale height in kilometres. ReAtmo
    /// states the same medium as its zenith optical depth (coefficient x scale height, dimensionless) plus a
    /// scale height. Optical depth does not change when a planet is rescaled, which is why rescaling packs
    /// multiply the coefficient by the same factor they divide the scale height by. With this form only the
    /// scale height needs rescaling.
    /// </summary>
    internal static class ScattererAtmoConverter
    {
        private const double Km = 1000.0;

        // Values that tune Scatterer's own rendering and have nothing to map onto.
        private static readonly string[] TuningKeys =
        {
            "rimBlend", "rimpower", "specR", "specG", "specB", "shininess", "flattenScaledSpaceMesh",
            "cloudColorMultiplier", "cloudScatteringMultiplier", "cloudSkyIrradianceMultiplier", "volumetricsColorMultiplier",
            "EVEIntegration_preserveCloudColors", "adjustScaledTexture", "noonSunlightExtinctionStrength",
            "scaledLandBrightnessAdjust", "scaledLandContrastAdjust", "scaledLandSaturationAdjust",
            "scaledOceanBrightnessAdjust", "scaledOceanContrastAdjust", "scaledOceanSaturationAdjust"
        };

        public static ConfigNode Convert(ConfigNode atmo, double scale, BodyReport rep)
        {
            var result = new ConfigNode("ATMOSPHERE");

            double albedo;
            if (Cfg.TryDouble(Cfg.Value(atmo, "averageGroundReflectance"), out albedo))
                result.AddValue("groundAlbedo", Cfg.Num(albedo));

            // Rayleigh
            double hr;
            double[] betaR = Cfg.Numbers(Cfg.Value(atmo, "m_betaR"));
            if (betaR != null && betaR.Length >= 3 && Cfg.TryDouble(Cfg.Value(atmo, "HR"), out hr) && hr > 0)
            {
                ConfigNode r = result.AddNode("RAYLEIGH");
                r.AddValue("zenithOpticalDepth", Cfg.Join(new[] { betaR[0] * hr, betaR[1] * hr, betaR[2] * hr }));
                r.AddValue("scaleHeight", Cfg.Meters(hr * Km * scale));
            }
            else rep.Dropped("Rayleigh scattering: m_betaR or HR missing or unreadable");

            // Mie
            double hm;
            double[] betaM = Cfg.Numbers(Cfg.Value(atmo, "BETA_MSca"));
            if (betaM != null && betaM.Length >= 1 && Cfg.TryDouble(Cfg.Value(atmo, "HM"), out hm) && hm > 0)
            {
                if (betaM.Length < 3) betaM = new[] { betaM[0], betaM[0], betaM[0] };
                ConfigNode m = result.AddNode("MIE");
                m.AddValue("zenithOpticalDepth", Cfg.Join(new[] { betaM[0] * hm, betaM[1] * hm, betaM[2] * hm }));
                m.AddValue("scaleHeight", Cfg.Meters(hm * Km * scale));
                Cfg.Copy(atmo, "m_mieG", m, "anisotropy");
                m.AddValue("absorptionRatio", "0.11");
                rep.Note("Mie absorption is not stated in the source; absorption = 0.11 x scattering is assumed");
            }
            else rep.Dropped("Mie scattering: BETA_MSca or HM missing or unreadable");

            // Ozone
            string useOzone = Cfg.Value(atmo, "useOzone");
            double[] ozone = Cfg.Numbers(Cfg.Value(atmo, "ozoneAbsorption"));
            double height, falloff;
            bool ozoneOn = useOzone == null || string.Equals(useOzone, "True", System.StringComparison.OrdinalIgnoreCase);
            if (ozoneOn && ozone != null && ozone.Length >= 3
                && Cfg.TryDouble(Cfg.Value(atmo, "ozoneHeight"), out height) && Cfg.TryDouble(Cfg.Value(atmo, "ozoneFalloff"), out falloff) && falloff > 0)
            {
                ConfigNode o = result.AddNode("OZONE");
                o.AddValue("zenithOpticalDepth", Cfg.Join(new[] { ozone[0] * falloff, ozone[1] * falloff, ozone[2] * falloff }));
                o.AddValue("center", Cfg.Meters(height * Km * scale));
                o.AddValue("halfWidth", Cfg.Meters(falloff * Km * scale));
                rep.Note("ozone is modelled as a tent-shaped layer; ozoneFalloff is read as its half-width, which is an assumption");
            }

            // Exposure hints from the lowest config point.
            ConfigNode points = atmo.GetNode("configPoints");
            if (points != null)
            {
                ConfigNode[] items = points.GetNodes("Item");
                ConfigNode lowest = null;
                double lowestAlt = double.MaxValue;
                foreach (ConfigNode item in items)
                {
                    double alt;
                    if (!Cfg.TryDouble(Cfg.Value(item, "altitude"), out alt)) alt = 0;
                    if (alt < lowestAlt) { lowestAlt = alt; lowest = item; }
                }
                if (lowest != null)
                {
                    var l = new ConfigNode("LIGHTING");
                    Cfg.Copy(lowest, "skyExposure", l, "skyExposureHint");
                    Cfg.Copy(lowest, "scatteringExposure", l, "scatteringExposureHint");
                    Cfg.AddIfNotEmpty(result, l);
                    rep.Note("exposure values are kept as hints only; ReAtmo has its own exposure and tone mapping");
                    if (items.Length > 1)
                        rep.Dropped((items.Length - 1) + " altitude-dependent exposure points (only the lowest is kept)");
                }
            }
            if (Cfg.Value(atmo, "godrayStrength") != null)
                Cfg.Copy(atmo, "godrayStrength", result.GetNode("LIGHTING") ?? result.AddNode("LIGHTING"), "godrayStrength");

            double startScale;
            if (Cfg.TryDouble(Cfg.Value(atmo, "atmosphereStartRadiusScale"), out startScale) && startScale != 1.0)
                rep.Dropped("atmosphereStartRadiusScale = " + Cfg.Num(startScale) + " (ReAtmo starts the atmosphere at the body's sea level)");

            var present = new List<string>();
            foreach (string k in TuningKeys) if (Cfg.Value(atmo, k) != null) present.Add(k);
            if (present.Count > 0)
                rep.Dropped("renderer tuning values with no counterpart: " + string.Join(", ", present.ToArray()));

            return result;
        }
    }
}
