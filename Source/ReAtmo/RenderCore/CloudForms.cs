using UnityEngine;

namespace ReAtmo.RenderCore
{
    // Optional fixed meteorological inputs for authoring and render comparisons.
    // Auto (the default) derives the same variables continuously from the two
    // weather channels and the local inversion, without a pass per species.
    public static class CloudForms
    {
        // Shells share the terrestrial weather year and the current body's
        // radius. Keep the mesopause inside shorter stock atmospheres.
        public static Vector4 PolarLayers(string body, float radiusKm, float heightKm, double phase)
        {
            if ((body != "Earth" && body != "Kerbin" && body != "Laythe") ||
                !(heightKm > 0 && radiusKm > 0) || double.IsNaN(phase) || double.IsInfinity(phase))
                return Vector4.zero;
            float reference = body == "Earth" ? 6371f : body == "Kerbin" ? 600f : 500f;
            float scale = radiusKm/reference;
            float winter = Mathf.Min(23f*scale,0.33f*heightKm);
            float summer = Mathf.Min(83f*scale,0.86f*heightKm);
            phase -= System.Math.Floor(phase);
            double drift = WindField.Enabled ? (phase*47.0)%1.0 : 0;
            return new Vector4(radiusKm+winter, radiusKm+summer, EarthWeather.Summer(phase),
                (float)(2.0*System.Math.PI*drift));
        }

        public static Vector4 Regime(string name)
        {
            // development, inversion height / wave regime, moisture bias, override
            switch (name)
            {
                case "stratus":         return new Vector4(0.04f, 0, -0.04f, 1);
                case "stratocumulus":   return new Vector4(0.29f, 0, 0, 1);
                case "humilis":         return new Vector4(0.41f, 0, -0.02f, 1);
                case "cumulus":
                case "mediocris":       return new Vector4(0.56f, 0, 0, 1);
                case "congestus":       return new Vector4(0.74f, 0, 0.04f, 1);
                case "cumulonimbus":    return new Vector4(0.91f, 0, 0.18f, 1);
                case "nimbostratus":    return new Vector4(0.04f, 0, 0.27f, 1);
                case "altocumulus":     return new Vector4(0.31f, 0.68f, 0, 1);
                case "altostratus":     return new Vector4(0.09f, 0.68f, 0.04f, 1);
                case "lenticular":      return new Vector4(0.18f, 1, 0.06f, 1);
                case "anvil":           return new Vector4(1, 0, 0.05f, 1);
                case "cirrus":          return new Vector4(0.09f, 0, 0, 1);
                case "cirrocumulus":    return new Vector4(0.48f, 0, 0.06f, 1);
                case "cirrostratus":    return new Vector4(0.92f, 0, 0.11f, 1);
                default:                return Vector4.zero;
            }
        }
    }
}
