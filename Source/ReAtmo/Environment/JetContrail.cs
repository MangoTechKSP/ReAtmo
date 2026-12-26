using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo
{
    // Schmidt–Appleman decides whether ice can form. These subsequent
    // visual scales approximate a kerosene jet, in metres and seconds.
    internal readonly struct JetContrail
    {
        internal readonly float Gap, Radius, Opacity, Lifetime, Interval;

        internal static bool CanForm(float kelvin, float pressurePa, float density,
            float humidity, float groundSpeed, float airspeed)
        {
            return density > 0.005f && groundSpeed > 45 && airspeed > 55 &&
                TrailMoisture.CanCondense(kelvin, pressurePa, humidity);
        }

        internal JetContrail(float thrustKN, float airspeed, float humidity, float kelvin)
        {
            // Each nozzle contributes independently. At a given exhaust
            // rate a faster pass leaves less water per metre of flight.
            float power = Mathf.Clamp01(Mathf.Sqrt(Mathf.Max(0,thrustKN)) / 11);
            float loading = power * Mathf.Sqrt(225 / Mathf.Max(80,airspeed));
            float wet = Mathf.InverseLerp(0.2f,1,humidity);
            float persistent = Mathf.SmoothStep(0,1,Mathf.InverseLerp(1,1.13f,humidity));
            float cold = Mathf.InverseLerp(235,211,kelvin);
            // Leave a clear mixing gap between the hot nozzle and first ice.
            Gap = Mathf.Clamp((8 + 0.055f*airspeed + 14*power) * (1.32f-0.55f*cold),7,65);
            Radius = 0.52f + 1.15f*power + 0.009f*Gap;
            Opacity = Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.1f,3,thrustKN)) *
                Mathf.InverseLerp(55,105,airspeed) * (0.20f+loading) *
                (0.52f+0.48f*wet) * (1+0.45f*persistent);
            Lifetime = Mathf.Lerp(5+23*wet,245,persistent);
            // Cover a full persistent wake at cruise. Limit distance per
            // knot so decimated spans remain within the range guard.
            Interval = Mathf.Min(Mathf.Lerp(0.34f,2.6f,persistent),480/Mathf.Max(80,airspeed));
        }

        internal static float Spread(float age)
        {
            // Slow initial growth preserves the twin streams behind a jet.
            // Older ice spreads faster as the wake loses coherence.
            return age * (0.32f + 0.43f * age/(age+26));
        }
    }
}
