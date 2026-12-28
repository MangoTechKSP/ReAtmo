using System;
using UnityEngine;

namespace ReAtmo
{
    // Visual estimates only. These weights never change KSP flight or thermal state.
    internal static class WeatherEvents
    {
        static float Ramp(float lo, float hi, float value)
        {
            float t = Math.Min(1f, Math.Max(0f, (value - lo) / (hi - lo)));
            return t * t * (3f - 2f * t);
        }

        // Rain, surface water, snowpack and cloud optical depth come from the
        // same chart used for ground shading. Do not assume unreadable land is dry.
        internal static Vector4 Suspension(Vector4 column, float temperature, float speed,
            float sun, float humidity, bool ocean, bool snowCover, bool readable)
        {
            float quiet = 1f - Ramp(0.04f, 0.38f, column.x);
            if (ocean)
            {
                // Open water is assumed to remain at least near the freezing point.
                float steam = (1f - Ramp(261, 272, temperature)) * (1f - Ramp(4, 11, speed)) * quiet;
                float spray = Ramp(11, 24, speed) * (0.45f + 0.55f * quiet);
                return new Vector4(0, 0, steam, spray);
            }
            if (!readable) return Vector4.zero;
            float powder = snowCover ? Ramp(0.025f, 0.24f, column.z) * (1f - Ramp(268, 274, temperature))
                * Ramp(6, 16, speed) * (1f - Ramp(0.04f, 0.32f, column.y)) : 0;
            float dust = Ramp(9, 20, speed) * Ramp(273, 288, temperature) * Ramp(-0.08f, 0.35f, sun)
                * (1f - Ramp(0.48f, 0.79f, humidity)) * quiet
                * (1f - Ramp(0.005f, 0.11f, column.y + column.z));
            return new Vector4(powder, dust, 0, 0);
        }

        internal static float DryAir(float humidity, float surfaceWater, bool ocean)
            => ocean ? 0 : (1f - Ramp(0.52f, 0.79f, humidity)) * (1f - Ramp(0.06f, 0.45f, surfaceWater));

        // Name the dominant local event. Individual drops can represent several
        // phases at once, particularly around freezing and near a shower's edge.
        internal static string Describe(Vector4 chart, Vector4 layer, float temperature, float speed, float dry)
        {
            if (chart.x > 0.55f && speed > 11) return temperature < 273 ? "wx_snowSquall" : "wx_rainSquall";
            if (chart.x > 0.72f && chart.w > 0.69f && temperature > 276 && temperature < 299) return "wx_hail";
            if (chart.x > 0.33f && chart.w > 0.43f && temperature < 274) return "wx_graupel";
            if (layer.x > 0.15f) return "wx_blowingSnow";
            if (layer.y > 0.15f) return "wx_dust";
            if (layer.z > 0.15f) return "wx_steam";
            if (layer.w > 0.15f) return "wx_spray";
            if (chart.x > 0.025f)
            {
                if (temperature < 270) return "wx_snow";
                if (temperature < 275) return "wx_wetSnow";
                return chart.x < 0.22f && temperature > 276 ? "wx_drizzle" : "wx_rain";
            }
            return dry > 0.35f && chart.w > 0.10f ? "wx_virga" : null;
        }
    }
}
