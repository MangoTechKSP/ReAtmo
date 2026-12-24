using System;
using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo.Atmosphere
{
    internal sealed class PlanetLighting
    {
        CelestialBody cachedPlanet;
        Vector3d cachedOrigin;
        int cachedFrame = -1;
        float cachedGain;
        bool cachedEclipses;
        Vector4 direction, reflected;
        float direct = 1f, sunDisc;
        Light localLight;

        public void Apply(PlanetView view, CelestialBody planet, Vector3d observer, float gain, bool eclipses)
        {
            Read(planet, observer, gain, eclipses);
            view.SunColor = Color.white * direct;
            view.SunDiscRadius = sunDisc;
            view.ReflectorDirection = direction;
            view.ReflectedLight = reflected;
        }

        void Read(CelestialBody planet, Vector3d observer, float gain, bool eclipses)
        {
            if (cachedFrame == Time.frameCount && cachedPlanet == planet && cachedGain == gain && cachedEclipses == eclipses &&
                (cachedOrigin - observer).sqrMagnitude < 64) return;
            cachedFrame = Time.frameCount;
            cachedPlanet = planet;
            cachedOrigin = observer;
            cachedGain = gain;
            cachedEclipses = eclipses;
            direct = 1f;
            sunDisc = 0;
            reflected = direction = Vector4.zero;
            var star = Sun.Instance?.sun;
            if (star == null || planet == null || star == planet) return;

            Vector3d relative = observer - planet.position;
            Vector3d toStar = star.position - observer;
            double starDistance = toStar.magnitude;
            double distance = relative.magnitude;
            if (distance < 1 || starDistance < star.Radius) return;
            // sin(radius) is sufficiently accurate in the narrow corona cone.
            sunDisc = (float)(star.Radius / starDistance);
            Vector3d up = relative / distance;
            Vector3d sun = toStar / starDistance;
            float elevation = (float)Vector3d.Dot(up, sun);
            double dip = Math.Sqrt(Math.Max(0, 1 - planet.Radius*planet.Radius / (distance*distance)));
            if (eclipses && elevation + dip > -0.018)
                direct = StarVisibility(observer, star, planet);
            float darkness = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(-0.13f, -0.035f, elevation + (float)dip));
            if (gain <= 0 || darkness <= 0.0001f) return;

            double best = 0;
            CelestialBody reflector = null;
            Vector3d reflectedDirection = Vector3d.zero;
            float angularRadius = 0;
            var bodies = BodyRegistry.All;
            for (int i = 0, count = bodies.Count; i < count; i++)
            {
                CelestialBody candidate = bodies[i].Body;
                if (candidate == null || candidate == planet || candidate == star || candidate.Radius < 100 || candidate.gravParameter <= 0)
                    continue;
                Vector3d offset = candidate.position-observer;
                double range2 = offset.sqrMagnitude, radius2 = candidate.Radius * candidate.Radius;
                if (range2 <= radius2) continue;
                double albedo = candidate.albedo > 0 && candidate.albedo <= 1 ? candidate.albedo : 0.12;
                // Reflected irradiance can gain up to four times the local sunlight.
                // The uncorrected angular area alone is not an upper bound.
                const double maxGain = 4;
                double limit = Math.Max(best, 8e-9);
                if (maxGain * albedo * radius2 <= limit * range2) continue;
                double range = Math.Sqrt(range2);
                Vector3d bearing = offset/range;
                float altitude = (float)Vector3d.Dot(bearing,up) + (float)dip;
                if (altitude <= 0) continue;
                double angular = candidate.Radius/range;
                Vector3d lightToStar = star.position-candidate.position;
                double sourceRange2 = lightToStar.sqrMagnitude;
                if (sourceRange2 < star.Radius*star.Radius) continue;
                double flux = albedo * angular * angular * Math.Min(maxGain, toStar.sqrMagnitude/sourceRange2);
                flux *= Mathf.SmoothStep(0,1,Mathf.InverseLerp(0f,0.11f,altitude));
                if (flux <= limit) continue;
                double distanceToStar = Math.Sqrt(sourceRange2);
                Vector3d illumination = lightToStar / distanceToStar;
                flux *= PlanetPasses.ReflectorPhase((float)-Vector3d.Dot(illumination,bearing));
                if (flux <= limit) continue;
                bool refracts = false;
                float visible = 1;
                if (eclipses)
                {
                    // The return path may be occulted independently of the star.
                    // Only the illumination path contributes refracted umbra light.
                    flux *= DiscVisibility(observer, candidate, planet, bearing, range, out _);
                    if (flux <= limit) continue;
                    visible = DiscVisibility(candidate.position, star, candidate, illumination, distanceToStar, out refracts);
                    flux *= Mathf.Lerp(refracts ? 0.012f : 0, 1f, visible);
                    if (flux <= best) continue;
                }
                best = flux;
                reflector = candidate;
                reflectedDirection = bearing;
                angularRadius = (float)Math.Asin(Math.Min(1, angular));
                // In umbra only a dim, warm approximation of the atmosphere's
                // refracted light remains. Airless blockers do not cast red light.
                Vector3 tint = visible < 0.22f && refracts
                    ? Vector3.Lerp(new Vector3(0.96f,0.29f,0.12f),new Vector3(0.85f,0.91f,1),visible/0.22f)
                    : new Vector3(0.85f,0.91f,1);
                float intensity = Mathf.Min(0.12f,0.026f*Mathf.Sqrt((float)(flux/0.00000245))) * darkness * gain;
                reflected = new Vector4(tint.x*intensity,tint.y*intensity,tint.z*intensity,intensity);
            }
            if (reflector == null) return;
            direction = new Vector4((float)reflectedDirection.x,(float)reflectedDirection.y,
                (float)reflectedDirection.z,angularRadius);
        }

        internal static float StarVisibility(Vector3d observer, CelestialBody star, CelestialBody exclude)
        {
            Vector3d toStar = star.position - observer;
            double distance = toStar.magnitude;
            return distance <= star.Radius ? 1f : DiscVisibility(observer, star, exclude, toStar / distance, distance, out _);
        }

        static float DiscVisibility(Vector3d observer, CelestialBody source, CelestialBody exclude,
            Vector3d axis, double distance, out bool refracts)
        {
            refracts = false;
            double sourceSin = Math.Min(1, source.Radius/distance);
            double sourceRadius = Math.Asin(sourceSin);
            // A blocker can meet the cone when transverse*cos(alpha) <=
            // radius + along*sin(alpha). Pad only this rejection test.
            double coneSin = Math.Min(1, sourceSin + 1e-8);
            double coneCos2 = 1 - coneSin*coneSin;
            float clear = 1f;
            int first = -1;
            EclipseUnion eclipse = null;
            var bodies = BodyRegistry.All;
            for (int i = 0, count = bodies.Count; i < count; i++)
            {
                CelestialBody blocker = bodies[i].Body;
                if (blocker == null || blocker == source || blocker == exclude || blocker.Radius < 10 || blocker.gravParameter <= 0)
                    continue;
                Vector3d offset = blocker.position-observer;
                double along = Vector3d.Dot(axis,offset);
                if (along <= 0 || along >= distance) continue;
                Vector3d cross = offset-axis*along;
                double limit = blocker.Radius + along*coneSin;
                double across2 = cross.sqrMagnitude;
                if (across2*coneCos2 > limit*limit) continue;
                double range = offset.magnitude;
                double angle = Math.Atan2(Math.Sqrt(across2),along);
                double radius = Math.Asin(Math.Min(1,blocker.Radius/Math.Max(1,range)));
                float candidate = SunFlarePass.DiscVisibility(angle,sourceRadius,radius);
                // Keep the strongest single blocker for the refraction estimate.
                if (candidate < clear)
                {
                    clear = candidate;
                    refracts = blocker.atmosphere;
                    if (clear <= 0) return 0;
                }
                if (candidate >= 1) continue;
                if (first < 0) { first = i; continue; }
                if (eclipse == null)
                {
                    var initial = bodies[first].Body;
                    eclipse = EclipseUnion.Begin(axis, sourceRadius);
                    eclipse.Add(initial.position-observer, initial.Radius);
                }
                eclipse.Add(offset, blocker.Radius);
            }
            return eclipse == null ? clear : eclipse.Visible(clear);
        }

        public void UpdateLocal(bool active, float gain, bool eclipses, bool shadows)
        {
            var camera = ReAtmoScene.LocalCamera;
            var planet = FlightGlobals.currentMainBody;
            if (!active || gain <= 0 || camera == null || planet == null)
            {
                if (localLight != null) localLight.enabled = false;
                return;
            }
            Read(planet, camera.transform.position, gain, eclipses);
            if (reflected.w < 0.0003f)
            {
                if (localLight != null) localLight.enabled = false;
                return;
            }
            if (localLight == null)
            {
                var lamp = new GameObject("ReAtmo reflected celestial light") { hideFlags = HideFlags.HideAndDontSave };
                localLight = lamp.AddComponent<Light>();
                localLight.type = LightType.Directional;
                localLight.shadowCustomResolution = 512;
                localLight.shadowStrength = 0.78f;
            }
            localLight.transform.rotation = Quaternion.LookRotation(-(Vector3)direction);
            localLight.color = new Color(reflected.x/reflected.w,reflected.y/reflected.w,reflected.z/reflected.w);
            localLight.intensity = reflected.w;
            localLight.shadows = shadows ? LightShadows.Hard : LightShadows.None;
            localLight.renderMode = shadows ? LightRenderMode.ForcePixel : LightRenderMode.Auto;
            var sunlight = Sun.Instance?.sunLight;
            localLight.cullingMask = sunlight != null ? sunlight.cullingMask & camera.cullingMask : camera.cullingMask;
            localLight.enabled = true;
        }

        public void Release()
        {
            if (localLight != null) UnityEngine.Object.Destroy(localLight.gameObject);
            localLight = null;
            cachedFrame = -1;
            cachedPlanet = null;
        }
    }
}
