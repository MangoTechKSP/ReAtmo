using ReAtmo.RenderCore;
using ReAtmo.Rendering;
using UnityEngine;

namespace ReAtmo
{
    // Purely visual, with no pooled GameObjects or surviving Part references.
    internal sealed class BlastHistory
    {
        struct Burst
        {
            public Vector3d Anchor;
            public Vector3 Velocity, Wind;
            public double Start;
            public float Radius, Fuel, Density, Gravity, Seed, Clearance, SoundSpeed;
            public float Life => Mathf.Lerp(Mathf.Clamp(0.6f + Radius * 0.04f, 0.6f, 2f),
                Mathf.Clamp(2.8f + Radius * 0.28f + 2 * Fuel, 3, 16), Mathf.Sqrt(Density));
        }

        readonly Burst[] bursts = new Burst[BlastView.Capacity];
        int count, reactionFrame = -1;
        double pressureUntil;
        float distance, magnitude;
        bool listening;
        CelestialBody body;
        public bool Active => count > 0;

        internal void Sync(bool enabled)
        {
            // Tick once per game update, including map view and missing shader bundles.
            if (enabled && count != 0) Expire(Planetarium.GetUniversalTime());
            if (enabled == listening) return;
            listening = enabled;
            if (enabled)
            {
                GameEvents.onPartExplode.Add(Reaction);
                GameEvents.onPartWillDie.Add(WillDie);
            }
            else
            {
                GameEvents.onPartExplode.Remove(Reaction);
                GameEvents.onPartWillDie.Remove(WillDie);
                reactionFrame = -1;
                count = 0;
                body = null;
            }
        }

        // Stock Part.explode sends a camera reaction without a Part, then
        // immediately calls Die. Match the first WillDie only, before parts
        // detach or resources disappear. Die alone never starts a fireball.
        void Reaction(GameEvents.ExplosionReaction reaction)
        {
            reactionFrame = Time.frameCount;
            distance = reaction.distance;
            magnitude = reaction.magnitude;
        }

        void WillDie(Part part)
        {
            int frame = reactionFrame;
            reactionFrame = -1;
            if (frame != Time.frameCount || !FlightGlobals.ready || part == null ||
                part.explosionPotential != magnitude || part.transform == null) return;
            try
            {
                Vessel vessel = part.vessel, active = FlightGlobals.ActiveVessel;
                if (vessel == null || vessel.packed || !vessel.loaded || vessel.mainBody == null ||
                    active == null || active.mainBody != vessel.mainBody || active.vesselTransform == null) return;
                Vector3 position = part.transform.position;
                if (!(Mathf.Abs(Vector3.Distance(position, active.vesselTransform.position) - distance) < 0.1f)) return;
                Capture(part, vessel, position);
            }
            catch (System.Exception e) { Log.Exception("explosion snapshot", e); }
        }

        static float Propellant(Part part)
        {
            double tonnes = 0;
            var resources = part.Resources;
            if (resources == null) return 0;
            for (int i = 0; i < resources.Count; i++)
            {
                var r = resources[i];
                if (r == null || r.info == null || !(r.amount > 0)) continue;
                switch (r.resourceName)
                {
                    case "LiquidFuel": case "SolidFuel": case "MonoPropellant":
                    case "Kerosene": case "LqdHydrogen": case "LqdMethane":
                    case "Hydrazine": case "Aerozine50": case "UDMH": case "MMH":
                    case "Ethanol": case "HTPB": case "PBAN": case "PSPC":
                        tonnes += r.amount * r.info.density;
                        break;
                }
            }
            return Mathf.Clamp((float)tonnes, 0, 400);
        }

        static QuaternionD Rotation(CelestialBody planet) =>
            planet.scaledBody != null ? planet.scaledBody.transform.rotation : planet.transform.rotation;

        void Capture(Part part, Vessel vessel, Vector3 position)
        {
            double time = Planetarium.GetUniversalTime();
            CelestialBody planet = vessel.mainBody;
            if (body != planet) { body = planet; count = 0; }
            Expire(time);
            QuaternionD rotation = Rotation(planet);
            QuaternionD inverse = QuaternionD.Inverse(rotation);
            Vector3d anchor = inverse * ((Vector3d)position - planet.position);
            Vector3 velocity = (Vector3)vessel.srf_velocity;
            if (!(anchor.sqrMagnitude > 1 && velocity.sqrMagnitude < 1e12f)) return;
            float density = Mathf.Clamp01((float)vessel.atmDensity / 1.225f);
            float fuel = Propellant(part);
            float speed = Mathf.Min(velocity.magnitude, 1200);
            // Visual size in metres. Sublinear scaling keeps a stack of tanks
            // from blotting out the scene, even in a single physics tick.
            float size = 0.7f + Mathf.Pow(Mathf.Max(0, part.mass) * (1 + speed * speed / 25000f)
                + fuel * 13f + Mathf.Max(0, magnitude), 1f / 3f) * 2.8f;
            if (!(size > 0 && density >= 0)) return;
            Vector3 wind = Vector3.zero;
            if (density > 0 && WindField.Enabled)
            {
                var assets = PlanetAssetCache.Get(planet.bodyName, planet.Radius, planet.atmosphereDepth);
                wind = EnvironmentFeature.LocalWind(assets, Matrix4x4.Rotate((Quaternion)rotation), vessel.upAxis,
                    time, (float)vessel.altitude, (float)vessel.radarAltitude, planet.ocean && vessel.terrainAltitude <= 0);
            }
            Insert(new Burst {
                Anchor = anchor, Start = time, Velocity = (Vector3)(inverse * (Vector3d)velocity),
                Wind = (Vector3)(inverse * (Vector3d)wind), Density = density,
                SoundSpeed = (float)vessel.speedOfSound,
                Gravity = Mathf.Clamp((float)(planet.gravParameter / anchor.sqrMagnitude / 9.81), 0, 12),
                Clearance = Mathf.Max(0, (float)(vessel.radarAltitude + anchor.magnitude - planet.Radius - vessel.altitude)),
                Radius = Mathf.Clamp(size, 0.8f, 65), Fuel = fuel / (fuel + 0.25f),
                Seed = (part.flightID % 65521) * (100f / 65521)
            });
        }

        void Expire(double time)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                double age = time - bursts[i].Start;
                if (!(age >= 0 && age < bursts[i].Life)) bursts[i] = bursts[--count];
            }
        }

        void Insert(Burst b)
        {
            // Avoid camera matrix reads while only long-lived smoke remains.
            if (count == 0) pressureUntil = b.Start;
            if (b.Density > 0.001f && b.SoundSpeed > 1) pressureUntil = b.Start + 4;
            int weakest = 0;
            float score = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                Burst old = bursts[i];
                float age = (float)(b.Start - old.Start);
                float reach = Mathf.Clamp(0.65f * (old.Radius + b.Radius), 3, 32);
                if (age <= 0.16f && (old.Anchor - b.Anchor).sqrMagnitude < reach * reach)
                {
                    float ratio = b.Radius / old.Radius;
                    float volume = ratio * ratio * ratio;
                    float weight = volume / (1 + volume);
                    old.Anchor += (b.Anchor - old.Anchor) * weight;
                    old.Fuel = Mathf.Lerp(old.Fuel, b.Fuel, weight);
                    old.Clearance = Mathf.Lerp(old.Clearance, b.Clearance, weight);
                    old.Velocity = Vector3.Lerp(old.Velocity, b.Velocity, weight);
                    old.Radius = Mathf.Min(65, old.Radius * Mathf.Pow(1 + volume, 1f / 3f));
                    bursts[i] = old;
                    return;
                }
                float remaining = old.Radius * (1 - age / old.Life);
                if (remaining < score) { weakest = i; score = remaining; }
            }
            if (count < bursts.Length) bursts[count++] = b;
            else if (b.Radius > score) bursts[weakest] = b;
        }

        // Visual proxy only. The source radius already scales with dry mass,
        // kinetic energy, propellant and stock explosion potential. A large
        // source drives a longer supersonic phase before relaxing to sound speed.
        static float Pressure(Burst b, float age, out float radius)
        {
            radius = 0;
            if (!(age > 0 && age < 4 && b.Density > 0.001f && b.SoundSpeed > 1)) return 0;
            float air = Mathf.Sqrt(b.Density);
            float source = b.Radius * (0.45f + 0.55f * air) * (0.85f + 0.15f * b.Fuel);
            float life = Mathf.Min(4, 0.30f + 0.095f * source + 0.35f * b.Fuel) * (0.48f + 0.52f * air);
            if (age >= life) return 0;
            float travel = b.SoundSpeed * age;
            float excess = 1.8f * source * (1 - Mathf.Exp(-travel / source));
            radius = (travel + excess) * 0.001f;
            float amplitude = air * (0.72f + 0.28f * b.Fuel) * source / (source + 2);
            return amplitude * source / (source + 0.12f * travel) * (1 - Mathf.SmoothStep(0, 1, age / life));
        }

        static bool InDeck(PlanetView view, Vector3 offset, float radius)
        {
            float height = (view.CameraPosKm + offset).magnitude - view.RadiusKm;
            // The march stops outside the outer shock shell. Allow one metre
            // for float rounding when the camera is at an Earth-scale radius.
            float margin = radius * 1.038f + 0.007f;
            foreach (var layer in view.Volumes)
                if (height + margin >= layer.BottomKm && height - margin <= layer.BottomKm + layer.ThicknessKm + VolumeCloudPass.CrownKm(view.Volumes,layer))
                    return true;
            return false;
        }

        // A shell may compress clouds all around the eye even when its tangent
        // ring is no longer visible. Pick the two strongest eligible pulses separately.
        internal void CloudFront(PlanetView view, RenderContext rc, CelestialBody planet)
        {
            if (count == 0 || planet != body || view.BelowWater || rc.Frame.UniversalTime >= pressureUntil) return;
            bool clouds = view.CloudShocks && view.Volumes.Count != 0;
            double now = rc.Frame.UniversalTime;
            QuaternionD rotation = Rotation(planet);
            Vector3d camera = QuaternionD.Inverse(rotation) * (rc.Frame.LocalPosition - planet.position);
            Matrix4x4 toEye = rc.Camera.worldToCameraMatrix, p = rc.Camera.projectionMatrix;
            float pixel = PlanetPasses.PixelAngle(rc.Camera);
            // Conservative bounds include off-centre perspectives. Skip the side
            // planes for custom projections whose horizontal/vertical axes mix.
            bool perspective = p.m32 == -1 && p.m33 == 0 && p.m01 == 0 && p.m10 == 0 && p.m00 > 0 && p.m11 > 0;
            float sx = perspective ? (1 + Mathf.Abs(p.m02)) / p.m00 : 0;
            float sy = perspective ? (1 + Mathf.Abs(p.m12)) / p.m11 : 0;
            float nx = Mathf.Sqrt(1 + sx*sx), ny = Mathf.Sqrt(1 + sy*sy);
            float diagonal = perspective ? Mathf.Sqrt((sx*sx + sy*sy) / (1 + sx*sx + sy*sy)) : 1;
            for (int i = 0; i < count; i++)
            {
                Burst b = bursts[i];
                float age = (float)(now - b.Start);
                float gain = Pressure(b, age, out float radius);
                bool cloud = clouds && gain > Mathf.Max(0.012f, view.PressureGain);
                bool ring = view.BlastRefraction && gain > Mathf.Max(0.025f, view.RefractionGain);
                if ((!ring && !cloud) || !(radius >= 0.002f)) continue;
                Vector3 offset = (Vector3)(rotation * (b.Anchor - camera + (Vector3d)(b.Wind * age))) * 0.001f;
                if (offset.sqrMagnitude > 36) continue;
                Vector3 eye = toEye.MultiplyVector(offset);
                float z = -eye.z;
                float distanceKm = offset.magnitude;
                float width = Mathf.Max(0.001f + 0.038f * radius, 1.05f * pixel * distanceKm);
                float reach = Mathf.Max(1.24f * radius, radius + 2.6f * width);
                float required = -z;
                if (perspective)
                    required = Mathf.Max(required, Mathf.Max((Mathf.Abs(eye.x) - sx*z) / nx, (Mathf.Abs(eye.y) - sy*z) / ny));
                Vector4 front = new Vector4(offset.x, offset.y, offset.z, radius);
                if (cloud && required <= radius * 1.038f + 0.007f && InDeck(view, offset, radius))
                {
                    view.PressureFront = front;
                    view.PressureGain = gain;
                }
                if (!ring || required > reach || z + reach <= view.TrailNearClipKm ||
                    (view.TrailFarClipKm > 0 && z - reach >= view.TrailFarClipKm) ||
                    radius < 0.7f * pixel * (z - reach)) continue;
                // Bound the maximum distance from the centre to any camera ray.
                // Match the refractor's finite edge width, including minification.
                float maxGap = Mathf.Min(distanceKm, Mathf.Sqrt(eye.x*eye.x + eye.y*eye.y) + Mathf.Abs(z)*diagonal);
                if (maxGap + 2.6f * width < radius) continue;
                view.RefractionFront = front;
                view.RefractionGain = gain;
            }
        }

        internal void Fill(PlanetView view, RenderContext rc)
        {
            view.BlastCount = 0;
            double now = rc.Frame.UniversalTime;
            if (count == 0 || body == null || view.BelowWater) return;
            QuaternionD rotation = Rotation(body);
            Vector3d camera = QuaternionD.Inverse(rotation) * (rc.Frame.LocalPosition - body.position);
            for (int i = 0; i < count; i++)
            {
                Burst b = bursts[i];
                float age = (float)(now - b.Start);
                Vector3 up = (Vector3)b.Anchor.normalized;
                // In vacuum the flash keeps the vessel's orbital motion. Dense
                // air arrests it quickly. Never advect a ground impact underground.
                float drag = 5 * Mathf.Sqrt(b.Density);
                if (b.Clearance < b.Radius && Vector3.Dot(b.Velocity, up) < -1)
                    drag = Mathf.Max(drag, b.Velocity.magnitude / b.Radius);
                float travel = drag > 0.001f ? (1 - Mathf.Exp(-age * drag)) / drag : age;
                Vector3 shift = b.Velocity * travel - up * (4.905f * b.Gravity * travel * travel);
                shift += up * Mathf.Max(0, -b.Clearance - Vector3.Dot(shift, up));
                Vector3 center = (Vector3)(rotation * (b.Anchor - camera + (Vector3d)shift)) * 0.001f;
                Vector3 wind = (Vector3)(rotation * (Vector3d)b.Wind) * ((age - travel) * 0.001f);
                float radius = b.Radius * 0.001f;
                float extent = radius * 5.5f + wind.magnitude * 0.5f;
                Vector3 mid = center + wind * 0.5f;
                if (mid.sqrMagnitude > (6 + extent) * (6 + extent) ||
                    Vector3.Dot(mid, rc.Camera.transform.forward) < -extent) continue;
                Vector3 vertical = (Vector3)(rotation * (Vector3d)up);
                Vector3 axis = b.Velocity.sqrMagnitude > 0.01f ?
                    (Vector3)(rotation * (Vector3d)b.Velocity.normalized) : vertical;
                int index = view.BlastCount++;
                while (index > 0 && ((Vector3)view.Blasts[index - 1].Center).sqrMagnitude < center.sqrMagnitude)
                {
                    view.Blasts[index] = view.Blasts[index - 1];
                    index--;
                }
                view.Blasts[index] = new BlastView {
                    Center = new Vector4(center.x, center.y, center.z, age),
                    Axis = new Vector4(axis.x, axis.y, axis.z, Mathf.Clamp01(b.Velocity.magnitude / 320)),
                    Up = new Vector4(vertical.x, vertical.y, vertical.z, b.Gravity),
                    Parameters = new Vector4(radius, b.Density, b.Fuel, b.Seed),
                    Motion = new Vector4(wind.x, wind.y, wind.z, age / b.Life)
                };
            }
            if (view.BlastCount == 0) return;
            view.UseDepth = true;
            view.UnitsToKm = 0.001f;
            if (view.RadiusKm <= 0 || view.Name == null) view.RadiusKm = (float)(body.Radius * 0.001);
            float split = ReAtmoScene.FarCamera != null ? ReAtmoScene.FarCamera.nearClipPlane * 0.001f : 0;
            view.TrailNearClipKm = rc.Kind == CameraKind.LocalFar ? split : 0;
            view.TrailFarClipKm = rc.Kind == CameraKind.Local ? split : 0;
        }
    }
}
