using ReAtmo.Atmosphere;
using ReAtmo.Config;
using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo.Clouds
{
    public static class VolumeLayerBuilder
    {
        public static VolumeCloudLayer Build(CloudLayerConfig cfg, string owner, double radiusM, double atmosphereHeightM)
        {
            FlatCloudLayer flat = FlatLayerBuilder.Build(cfg, owner, radiusM, atmosphereHeightM);
            if (flat == null) return null;

            double h = atmosphereHeightM > 0.0 ? atmosphereHeightM : radiusM * 0.1;
            ConfigNode node = cfg.Node;
            ConfigNode volume = node.GetNode("VOLUME");
            var layer = new VolumeCloudLayer
            {
                Name = cfg.Name,
                Flat = flat,
                Regime = flat.WeatherTypes ? CloudForms.Regime(node.GetValue("form")) : Vector4.zero,
                BottomKm = flat.AltitudeKm - 0.5f * flat.ThicknessKm,
                ThicknessKm = flat.ThicknessKm,
                ShadowStrength = flat.ShadowStrength
            };
            // Translated layers describe vertical extent on each type.
            // Use their union when no explicit thickness overrides it.
            var types = node.GetNode("TYPES");
            if (types != null && !node.HasValue("thickness"))
            {
                double low = double.PositiveInfinity, high = 0.0;
                foreach (var item in types.GetNodes("TYPE"))
                {
                    double lo = MediumBuilder.LengthOr(item, "bottom", 0, radiusM, h);
                    double hi = MediumBuilder.LengthOr(item, "top", 0, radiusM, h);
                    if (hi <= lo) continue;
                    low = System.Math.Min(low, lo);
                    high = System.Math.Max(high, hi);
                }
                if (high > low)
                {
                    layer.BottomKm = (float)(low * 0.001);
                    flat.ThicknessKm = layer.ThicknessKm = (float)((high - low) * 0.001);
                    flat.AltitudeKm = layer.BottomKm + layer.ThicknessKm * 0.5f;
                }
            }
            layer.Density = Mathf.Max(0f, MediumBuilder.Float(node.GetValue("density"), layer.Density));
            if (volume != null)
            {
                layer.ShapeSizeKm = (float)(MediumBuilder.LengthOr(volume, "shapeSize", layer.ShapeSizeKm * 1000.0, radiusM, h) / 1000.0);
                layer.DetailSizeKm = (float)(MediumBuilder.LengthOr(volume, "detailSize", layer.DetailSizeKm * 1000.0, radiusM, h) / 1000.0);
                layer.Erosion = Mathf.Clamp01(MediumBuilder.Float(volume.GetValue("erosion"), layer.Erosion));
                layer.Shafts = Mathf.Clamp01(MediumBuilder.Float(volume.GetValue("shafts"), layer.Shafts));
                layer.Wisps = Mathf.Clamp01(MediumBuilder.Float(volume.GetValue("wisps"), layer.Wisps));
                layer.Waves = Mathf.Clamp01(MediumBuilder.Float(volume.GetValue("waves"), layer.Waves));
                layer.MinTop = Mathf.Clamp01(MediumBuilder.Float(volume.GetValue("minTop"), layer.MinTop));
                layer.Brightness = Mathf.Max(0f, MediumBuilder.Float(volume.GetValue("brightness"), layer.Brightness));
                layer.Ambient = Mathf.Max(0f, MediumBuilder.Float(volume.GetValue("ambient"), layer.Ambient));
            }

            return layer.Density > 0f && flat.Opacity > 0f ? layer : null;
        }
    }
}
