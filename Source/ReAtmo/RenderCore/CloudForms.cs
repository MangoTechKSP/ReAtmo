using UnityEngine;

namespace ReAtmo.RenderCore
{
    // Optional fixed meteorological inputs for authoring and render comparisons.
    // Auto (the default) derives the same variables continuously from the two
    // weather channels and the local inversion, without a pass per species.
    public static class CloudForms
    {
        public static Vector4 Regime(string name)
        {
            // development, inversion height / wave regime, moisture bias, override
            switch (name)
            {
                case "stratus":         return new Vector4(0.04f, 0, -0.04f, 1);
                case "stratocumulus":   return new Vector4(0.29f, 0, 0, 1);
                case "humilis":         return new Vector4(0.41f, 0, -0.02f, 1);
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
