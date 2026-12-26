using System;

namespace ReAtmo.RenderCore
{
    /// <summary>
    /// A visual climate for rainy worlds. Coordinates use the rendered body's
    /// own north axis, so a tilted planet needs no separate calendar or DLL.
    /// This never replaces KSP's thermodynamics.
    /// </summary>
    public static class SeasonalClimate
    {
        // Integral of max(0, sin(latitude)*sin(declination) +
        // cos(latitude)*cos(declination)*cos(hour angle)) over a rotation.
        // Keep this curve in step with SeasonalClimate.hlsl.
        public static float SeaLevelKelvin(float sineLatitude, float sineDeclination)
        {
            double y = Math.Max(-1,Math.Min(1,sineLatitude));
            double d = Math.Max(-1,Math.Min(1,sineDeclination));
            double a = y*d;
            double c = Math.Sqrt(1-y*y);
            double b = c*Math.Sqrt(1-d*d);
            double sunset = Math.Acos(Math.Max(-1,Math.Min(1,-a/Math.Max(1e-6,b))));
            double mean = (a*sunset+Math.Sqrt(Math.Max(0,b*b-a*a)))/Math.PI;
            return (float)(292-38*y*y+46*(mean-c/Math.PI)+7*a);
        }

        public static float SurfaceKelvin(float sineLatitude, float sineDeclination, float groundKm)
            => SeaLevelKelvin(sineLatitude,sineDeclination)-6.5f*Math.Max(0,groundKm);

        public static float Frozen(float kelvin) => Math.Min(1, Math.Max(0, (275-kelvin)/6));
    }
}
