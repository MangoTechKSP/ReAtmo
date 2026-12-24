using System;
using UnityEngine;

namespace ReAtmo.RenderCore
{
    // A single spectral-average ray per stellar limb, evaluated once per
    // camera. Integrate an exponential density gradient along the tangent
    // chord, then invert true elevation = apparent elevation - bending.
    public static class SolarRefraction
    {
        // Approximation to exp(x*x)*erfc(x) for x >= 0. This form avoids
        // overflow on a long inward leg from orbit.
        static double ScaledErfc(double x)
        {
            double t = 1.0 / (1 + .3275911 * x);
            return t * (.254829592 + t * (-.284496736 + t * (1.421413741 +
                t * (-1.453152027 + 1.061405429 * t))));
        }

        static double Bend(double elevation, double r, double ground, double scale, double factor)
        {
            double c = Math.Cos(elevation);
            double height = elevation < 0 ? r * c - ground : r - ground;
            if (height >= 18 * scale) return 0;
            double x = Math.Abs(Math.Sin(elevation)) * Math.Sqrt(r / (scale * (1 + c)));
            double chord = ScaledErfc(x);
            if (elevation < 0) chord = 2 - Math.Exp(-x*x) * chord;
            return factor * c * chord * Math.Exp(-Math.Max(0, height) / scale);
        }

        static double Apparent(double trueAngle, double horizon, double r, double ground, double scale, double factor)
        {
            double limit = Bend(horizon, r, ground, scale, factor);
            if (trueAngle <= horizon-limit) return trueAngle + limit;
            double low = Math.Max(trueAngle, horizon), high = trueAngle + limit;
            for (int i=0; i<18 && high-low>1e-8; i++)
            {
                double mid = (low + high) * .5;
                if (mid - Bend(mid, r, ground, scale, factor) < trueAngle) low = mid;
                else high = mid;
            }
            return (low + high) * .5;
        }

        public static bool Apply(SunFlareView star, PlanetView planet, float pressureKPa)
        {
            star.VerticalScale = 1;
            star.ApparentUp = Vector3.zero;
            var m = planet?.Medium;
            if (m == null || m.IsVacuum || !(pressureKPa>0) || !(m.GroundRadius>0) ||
                !(m.RayleighScaleHeight>0) || !(star.AngularRadius>0) || star.EyeDepth>0) return false;
            var frame = planet.AtmosphereFrame;
            Vector3 origin = frame.MultiplyVector(planet.CameraPosKm);
            double ground = m.GroundRadius, r = Math.Max(ground, origin.magnitude);
            Vector3 up = origin.normalized;
            Vector3 ray = frame.MultiplyVector(star.Direction).normalized;
            double elev = Math.Asin(Math.Min(1,Math.Max(-1,Vector3.Dot(up,ray))));
            double horizon = -Math.Acos(ground/r);
            double offset = elev-horizon, half = star.AngularRadius;
            if (offset > .36+half || offset < -.065-half) return false;
            double scale = Math.Max(.01, Math.Min(m.RayleighScaleHeight, m.Height));
            // Earth at 1 atm: about 34 arcminutes at the sea horizon.
            // Limit the approximation in dense or strongly curved atmospheres.
            double factor = Math.Min(.030, .000280 * (pressureKPa/101.325) *
                Math.Sqrt(Math.PI*ground/(2*scale)));
            double top = Apparent(elev+half,horizon,r,ground,scale,factor);
            double bottom = Apparent(elev-half,horizon,r,ground,scale,factor);
            double fade = 1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(.17f,.36f,(float)(offset-half)));
            double lift = ((top+bottom)*.5-elev)*fade;
            if (!(lift > 1e-7)) return false;
            Vector3 vertical = Vector3.ProjectOnPlane(up,ray).normalized;
            Matrix4x4 inverse = frame.inverse;
            Vector3 apparent = inverse.MultiplyVector(ray*(float)Math.Cos(lift)+vertical*(float)Math.Sin(lift)).normalized;
            if (apparent.sqrMagnitude < .9f) return false;
            star.ApparentUp = Vector3.ProjectOnPlane(inverse.MultiplyVector(vertical),apparent).normalized;
            star.VerticalScale = Mathf.Clamp((float)(1+fade*((top-bottom)/(2*half)-1)), .08f, 1f);
            star.Direction = apparent;
            return true;
        }
    }
}
