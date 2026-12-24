using System.Globalization;

namespace ReAtmo.Config
{
    // Mono accepts NaN and Infinity as numbers. Keep those sentinels and
    // intermediate overflows out of settings, imported values and GPU data.
    internal static class ConfigNumber
    {
        public static bool Single(string text, out float result)
        {
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out result)
                && !float.IsNaN(result) && !float.IsInfinity(result)) return true;
            result = 0;
            return false;
        }

        public static bool Double(string text, out double result)
        {
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out result)
                && !double.IsNaN(result) && !double.IsInfinity(result)) return true;
            result = 0;
            return false;
        }
    }

    public enum LengthUnit
    {
        Meters,
        /// <summary>Multiples of the body radius, written with the suffix R.</summary>
        BodyRadius,
        /// <summary>Multiples of the body's atmosphere depth, written with the suffix H.</summary>
        AtmosphereHeight
    }

    /// <summary>
    /// A length as written in a config: absolute ("1500", "1500m", "1.5km") or relative to the body
    /// ("0.02R", "0.3H"). Relative lengths are what let one config serve stock, 2.5x and real-scale systems.
    /// </summary>
    public struct Length
    {
        public double Value;
        public LengthUnit Unit;

        public Length(double value, LengthUnit unit)
        {
            Value = value;
            Unit = unit;
        }

        public double ToMeters(double bodyRadius, double atmosphereHeight)
        {
            switch (Unit)
            {
                case LengthUnit.BodyRadius: return Value * bodyRadius;
                case LengthUnit.AtmosphereHeight: return Value * atmosphereHeight;
                default: return Value;
            }
        }

        public static bool TryParse(string text, out Length result)
        {
            result = default(Length);
            if (string.IsNullOrEmpty(text)) return false;
            string s = text.Trim();
            if (s.Length == 0) return false;

            double scale = 1.0;
            LengthUnit unit = LengthUnit.Meters;
            if (s.EndsWith("km", System.StringComparison.OrdinalIgnoreCase)) { scale = 1000.0; s = s.Substring(0, s.Length - 2); }
            else if (s.EndsWith("m", System.StringComparison.OrdinalIgnoreCase)) { s = s.Substring(0, s.Length - 1); }
            else if (s.EndsWith("R", System.StringComparison.OrdinalIgnoreCase)) { unit = LengthUnit.BodyRadius; s = s.Substring(0, s.Length - 1); }
            else if (s.EndsWith("H", System.StringComparison.OrdinalIgnoreCase)) { unit = LengthUnit.AtmosphereHeight; s = s.Substring(0, s.Length - 1); }

            double v;
            if (!ConfigNumber.Double(s.Trim(), out v) || double.IsInfinity(v * scale)) return false;
            result = new Length(v * scale, unit);
            return true;
        }

        public override string ToString()
        {
            string v = Value.ToString("R", CultureInfo.InvariantCulture);
            switch (Unit)
            {
                case LengthUnit.BodyRadius: return v + "R";
                case LengthUnit.AtmosphereHeight: return v + "H";
                default: return v + "m";
            }
        }
    }
}
