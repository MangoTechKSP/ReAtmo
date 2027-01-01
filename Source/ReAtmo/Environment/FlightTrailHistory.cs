using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo
{
    internal sealed class FlightTrailHistory
    {
        private const int StreamLimit = 12;
        private const int History = 100;
        private readonly Stream[] streams = new Stream[StreamLimit];
        private CelestialBody body;
        private Vessel owner;
        internal bool HasOwner => !ReferenceEquals(owner, null);
        private double lastUpdate = double.NegativeInfinity;
        private double previousUpdate;

        private struct Knot
        {
            public Vector3d Origin;
            public Vector3 Wind, Exit;
            public double Time;
            // Number of earlier knots reachable without crossing a break.
            public int Continuous;
            public float Radius, Opacity, Life;
        }

        private sealed class Stream
        {
            public readonly Knot[] Knots = new Knot[History];
            public int Id, Count, Head;
            public bool Ice;
            public double Last;
            public double LastFed;
            public Vector3 Course;
            public int Port;
            public JetContrail Tip;
            public bool Provisional;
            public Knot At(int ago) => Knots[(Head + History - 1 - ago) % History];

            public bool Expired(int ago, double now)
            {
                int index = (Head + History - 1 - ago) % History;
                return now - Knots[index].Time >= Knots[index].Life;
            }

            // Humidity and density vary along the flight path. Trim either
            // end independently: a short-lived new sample can die first.
            public void Trim(double now)
            {
                while (Count > 0 && Expired(Count - 1, now)) Count--;
                if (Count == 0 || !Expired(0, now)) return;
                do
                {
                    Head = (Head + History - 1) % History;
                    Count--;
                } while (Expired(0, now)); // The oldest retained knot is alive.
                Last = At(0).Time;
                Provisional = false;
            }

            public void Add(Knot knot, bool continuous, bool provisional)
            {
                // The newest knot is refreshed at the physics sampling rate.
                // If the engine stops it stays at the actual end of the trail
                // instead of losing the final cruise interval.
                if (continuous && Provisional && Count > 1)
                {
                    Head = (Head + History - 1) % History;
                    Count--;
                    Last = At(0).Time;
                }
                Provisional = provisional;
                // Test adjacent samples before a distant camera decimates them.
                // Otherwise several short intervals can hide one engine shutdown.
                double gap = knot.Time - Last;
                knot.Continuous = continuous && Count != 0 && gap >= 0 && gap <= (Ice ? 3.6 : 0.60)
                    ? Mathf.Min(History - 1, At(0).Continuous + 1) : 0;
                Knots[Head] = knot;
                Head = (Head + 1) % History;
                Count = Mathf.Min(History, Count + 1);
                Last = knot.Time;
            }
        }

        public void Clear()
        {
            if (ReferenceEquals(owner, null)) return;
            foreach (Stream stream in streams)
                if (stream != null) stream.Count = stream.Head = 0;
            body = null;
            owner = null;
            lastUpdate = double.NegativeInfinity;
        }

        public void Retain(bool smoke, bool ice)
        {
            if (ReferenceEquals(owner, null)) return;
            // A rewind in map view must also invalidate samples from the
            // abandoned future while physics sampling is suspended.
            double now = Planetarium.GetUniversalTime();
            if ((!smoke && !ice) || now < lastUpdate || now - lastUpdate > 420) { Clear(); return; }
            if (smoke && ice) return;
            foreach (Stream stream in streams)
                if (stream != null && (stream.Ice ? !ice : !smoke)) stream.Count = stream.Head = 0;
        }

        public bool NeedsSample(Vessel vessel, double time, EngineWind engines)
        {
            if (vessel != owner || vessel.mainBody != body || time < lastUpdate || time - lastUpdate > 420)
            {
                Clear();
                owner = vessel;
                body = vessel.mainBody;
            }
            if (time - lastUpdate < 0.11)
            {
                // A stop and restart can both fall between two history samples.
                // Break the live span on the first missing physics tick.
                foreach (var stream in streams)
                {
                    if (stream == null || stream.Ice || stream.Count == 0 || stream.LastFed != lastUpdate) continue;
                    if (engines.Owner != vessel || vessel.atmDensity < 0.005f ||
                        engines.TrailPort(stream.Port, stream.Id, 1) < 0)
                        stream.LastFed = double.NegativeInfinity;
                }
                return false;
            }
            previousUpdate = lastUpdate;
            lastUpdate = time;
            return true;
        }

        private Stream Find(int id, bool ice, double now)
        {
            int free = -1;
            for (int i = 0; i < streams.Length; i++)
            {
                var stream = streams[i];
                if (stream != null && stream.Count > 0 && stream.Id == id && stream.Ice == ice) return stream;
                if (free >= 0) continue;
                stream?.Trim(now);
                if (stream == null || stream.Count == 0) free = i;
            }
            if (free < 0) return null;
            var channel = streams[free] ?? (streams[free] = new Stream());
            channel.Id = id;
            channel.Head = channel.Count = 0;
            channel.Ice = ice;
            channel.LastFed = double.NegativeInfinity;
            return channel;
        }

        public void Record(Vessel vessel, EngineWind engines, QuaternionD rotation, Vector3 wind, float humidity,
            double time, bool smoke, bool contrails)
        {
            if (engines.Owner != vessel || engines.Count == 0) return;
            float pressure = (float)vessel.staticPressurekPa * 1000;
            float kelvin = (float)vessel.atmosphericTemperature;
            float density = (float)vessel.atmDensity;
            float speed = (float)vessel.srf_velocity.magnitude;
            float airspeed = ((Vector3)vessel.srf_velocity - wind).magnitude;
            bool freezing = contrails && body.atmosphereContainsOxygen && !vessel.Landed && !vessel.Splashed &&
                JetContrail.CanForm(kelvin, pressure, density, humidity, speed, airspeed);
            if (!freezing && !smoke) return;
            var inverse = QuaternionD.Inverse(rotation);
            Vector3 gravityUp = (Vector3)(inverse * (Vector3d)vessel.upAxis);
            Vector3d origin = inverse * (vessel.GetWorldPos3D() - body.position);
            Vector3 localWind = (Vector3)(inverse * (Vector3d)wind);
            Vector3 localVelocity = (Vector3)(inverse * vessel.srf_velocity);
            Vector3 course = freezing ? (localVelocity - localWind).normalized : Vector3.zero;
            for (int j = 0; j < engines.Count; j++)
            {
                if (!engines.IsOwnerPort(j)) continue;
                byte fuel = engines.Fuels[j];
                bool ice = fuel == 2;
                if (ice ? !freezing : !smoke || fuel != 1 || density < 0.005f) continue;
                var plume = ice ? new JetContrail(engines.Plumes[j].Thrust, airspeed, humidity, kelvin) : default;
                if (ice && plume.Opacity <= 0.001f) continue;
                var stream = Find(engines.PortIds[j], ice, time);
                if (stream == null) continue;
                ExhaustJet jet = engines.Jets[j];
                // Check every emission tick, including those between stored
                // knots. A shutdown or a warm pocket breaks the next segment.
                bool continuous = stream.LastFed == previousUpdate && time - previousUpdate <= 0.60;
                stream.LastFed = time;
                stream.Port = j;
                bool provisional = false;
                if (ice)
                {
                    stream.Tip = plume;
                    // Capture a turn or throttle change before the ordinary
                    // cruise interval elapses. The ring buffer stays bounded.
                    if (continuous && stream.Count > 0)
                    {
                        var anchor = stream.At(stream.Provisional && stream.Count > 1 ? 1 : 0);
                        provisional = time - anchor.Time < plume.Interval &&
                            Vector3.Dot(stream.Course, course) > 0.9986f &&
                            Mathf.Abs(anchor.Opacity - plume.Opacity) < 0.10f;
                    }
                    if (!provisional) stream.Course = course;
                }
                else if (continuous && stream.Count > 0 &&
                    time - stream.Last + 1e-6 < Mathf.Lerp(0.30f, 0.12f, speed / 260f)) continue;
                Vector3 axis = (Vector3)(inverse * (Vector3d)jet.Axis);
                float tail = TrailGap(jet, ice, plume);
                Vector3d point = origin + inverse * (Vector3d)jet.Origin + (Vector3d)(axis * tail);
                float radius = ice ? plume.Radius : jet.Width * 1.25f + 0.3f;
                Vector3 exit;
                if (ice)
                {
                    // By first condensation most of the engine jet has mixed
                    // with ambient air. Residual momentum decays rapidly.
                    exit = localWind + Vector3.ClampMagnitude((localVelocity-localWind)*0.06f,21) +
                        axis*(3+jet.Width*8);
                }
                else
                {
                    exit = localVelocity + axis * Mathf.Lerp(14, 41, Mathf.Clamp01(jet.Momentum / 90));
                    float ambientKelvin = Mathf.Max(120, kelvin);
                    float groundLimit = Mathf.Max(1, Mathf.Min(jet.Impact - tail, 1000));
                    MixSmoke(ref exit, ref radius, localWind, gravityUp, density, pressure, ambientKelvin,
                        (float)body.GeeASL * 9.81f, groundLimit);
                }

                float life = ice ? plume.Lifetime : Mathf.Lerp(21, 57, Mathf.Clamp01(density));
                float opacity = ice ? plume.Opacity : Mathf.Lerp(0.70f, 3.1f, Mathf.Clamp01(density));
                stream.Add(new Knot { Origin = point, Wind = localWind, Exit = exit - localWind,
                    Time = time, Radius = radius, Opacity = opacity, Life = life }, continuous, provisional);
            }
        }

        private static float TrailGap(ExhaustJet jet, bool ice, JetContrail plume)
        {
            float gap = ice ? plume.Gap : Mathf.Clamp(jet.Reach * 0.19f, 2.5f, 14);
            return Mathf.Min(gap, Mathf.Max(0.5f, jet.Impact - jet.Width));
        }

        // The ideal-gas mixture and first entrainment step are adapted from
        // deltaaero's PuffPhysics. Early expansion is integrated at emission,
        // allowing the remaining parcel motion to be evaluated only when visible.
        private static void MixSmoke(ref Vector3 velocity, ref float radius, Vector3 wind, Vector3 up,
            float density, float pressure, float ambient, float gravity, float groundLimit)
        {
            float temperature = Mathf.Lerp(ambient, 710, 0.52f);
            float warmDensity = Mathf.Max(0.0001f, pressure / (354f * temperature));
            float volume = 4f * Mathf.PI / 3f * radius * radius * radius;
            float exhaust = volume * warmDensity;
            float speed = (velocity - wind).magnitude;
            float buoyantVelocity = Mathf.Sqrt(gravity * Mathf.Abs(density - warmDensity) / warmDensity * radius);
            float alpha = Mathf.Lerp(0.25f, 0.055f, speed / (speed + buoyantVelocity + 0.001f));
            const float step = 0.065f;
            float entrained = density * 4f * Mathf.PI * radius * radius * (alpha * speed + 0.15f) * step;
            float effectiveMass = exhaust + 0.5f * density * volume;
            Vector3 buoyancy = (density - warmDensity) * volume * gravity * up;
            velocity = (effectiveMass * velocity + entrained * wind + buoyancy * step) /
                Mathf.Max(0.0001f, effectiveMass + entrained);
            float mass = exhaust + entrained;
            float mixtureR = (354f * exhaust + 287.05f * entrained) / Mathf.Max(mass, 1e-6f);
            float mixedTemperature = (exhaust * temperature + entrained * ambient) / Mathf.Max(mass, 1e-6f);
            float mixedDensity = pressure / Mathf.Max(1, mixtureR * mixedTemperature);
            radius = Mathf.Pow(3f * mass / (4f * Mathf.PI * Mathf.Max(mixedDensity, 1e-5f)), 1f / 3f);
            float vertical = Vector3.Dot(velocity, up);
            if (groundLimit < 15 && vertical < 0)
                velocity -= up * vertical * (1 - groundLimit / 15);
        }

        public void Fill(PlanetView view, CelestialBody planet, Vector3d camera, QuaternionD rotation,
            bool smoke, bool ice, EngineWind engines)
        {
            view.FlightTrails?.Clear();
            if (body != planet || view.BelowWater || owner == null) return;
            Vector3d cameraBody = QuaternionD.Inverse(rotation) * (camera - planet.position);
            int active = 0;
            foreach (var stream in streams)
            {
                if (stream == null || stream.Count == 0 || (stream.Ice ? !ice : !smoke)) continue;
                stream.Trim(view.Time);
                if (stream.Count >= 2 || (stream.Count == 1 && stream.LastFed == lastUpdate)) active++;
            }
            if (active == 0) return;
            int allowance = Mathf.Clamp((TrailSegments.Capacity - TrailSegments.VentReserve -
                TrailSegments.WingReserve) / active, 1, 24);
            foreach (var stream in streams)
            {
                if (stream == null || stream.Count == 0 || (stream.Ice ? !ice : !smoke)) continue;
                view.FlightTrails = view.FlightTrails ?? new TrailSegments();
                int segments = 0;
                // The previous end is this span's start, even after a visibility
                // rejection. A time gap advances to a different, uncached slot.
                int cachedSlot = -1;
                Vector3 b = default;
                float rb = 0;
                // A new span follows the live nozzle between stored knots.
                // An inactive engine loses only this span, leaving its old
                // trail in the moving atmosphere. Never join a reused port.
                int port = -1;
                int before = view.FlightTrails.Count;
                bool liveSmoke = false;
                if (stream.LastFed == lastUpdate && view.Time >= lastUpdate && view.Time - lastUpdate <= 0.35 &&
                    engines.Owner == owner && (stream.Ice || owner.atmDensity >= 0.005f))
                    port = engines.TrailPort(stream.Port, stream.Id, stream.Ice ? (byte)2 : (byte)1);
                if (port >= 0)
                {
                    Knot knot = stream.At(0);
                    float age = (float)(view.Time-knot.Time);
                    Transform nozzle = engines.Plumes[port].Transform;
                    float gap = TrailGap(engines.Jets[port], stream.Ice, stream.Tip);
                    Vector3 tip = ((Vector3)((Vector3d)nozzle.position-camera) + nozzle.forward*gap)*0.001f;
                    float range = stream.Ice ? 100 : 28;
                    if (age >= 0 && age < (stream.Ice ? 3.6f : 0.60f) && tip.sqrMagnitude < range*range)
                    {
                        b = Position(knot,age,stream.Ice,cameraBody,rotation,out rb);
                        cachedSlot = 0;
                        float lengthSq = (tip-b).sqrMagnitude;
                        // Bound the bridge on both time and distance. At 1 km/s
                        // the normal 120 ms sampling interval spans 120 metres.
                        if (lengthSq < 9)
                        {
                            liveSmoke = !stream.Ice;
                            if (lengthSq > rb*rb*0.16f)
                            {
                                // The stored radius includes entrainment. Match it at
                                // birth so sampling a new knot cannot pulse the width.
                                float radius = stream.Ice ? stream.Tip.Radius : knot.Radius;
                                float opacity = stream.Ice ? stream.Tip.Opacity : knot.Opacity;
                                view.FlightTrails.Add(tip,b,radius*0.001f,rb,opacity,stream.Ice,0,
                                    (stream.Id & 1023)*0.123f);
                                segments++;
                            }
                            // Reserve the same slot on sampling frames. Otherwise
                            // the far end changes stride whenever the tip shrinks.
                            else if (liveSmoke) segments++;
                        }
                    }
                }
                for (int slot = 0; slot < stream.Count - 1 && segments < allowance;)
                {
                    Knot young = stream.At(slot);
                    float age = (float)(view.Time - young.Time);
                    if (age < 0) break;
                    if (age >= young.Life) { slot++; continue; }
                    if (young.Continuous == 0) { slot++; continue; }
                    float ra = rb;
                    Vector3 a = cachedSlot == slot ? b :
                        Position(young, age, stream.Ice, cameraBody, rotation, out ra);
                    int stride = Mathf.Clamp(Mathf.FloorToInt(a.magnitude * (stream.Ice ? 0.35f : 2.8f)), 1, 18);
                    if (slot >= 3) stride = Mathf.Max(stride, (stream.Count - 1 - slot) / Mathf.Max(1,allowance - segments));
                    if (slot < 3) stride = 1;
                    // A distant camera may skip an entire dissipated section.
                    // Stop at the last live endpoint before such a gap.
                    int end = Mathf.Min(slot + Mathf.Min(stride, young.Continuous), stream.Count - 1);
                    int start = slot;
                    while (slot < end && !stream.Expired(slot + 1, view.Time)) slot++;
                    if (slot == start) { slot++; continue; }
                    Knot past = stream.At(slot);
                    float older = (float)(view.Time - past.Time);
                    b = Position(past, older, stream.Ice, cameraBody, rotation, out rb);
                    cachedSlot = slot;
                    float range = stream.Ice ? 100 : 28;
                    if (Mathf.Min(a.sqrMagnitude,b.sqrMagnitude) > range*range) continue;
                    if (view.TrailNearClipKm > 0 && Mathf.Max(a.magnitude,b.magnitude) + Mathf.Max(ra,rb)*1.6f < view.TrailNearClipKm) continue;
                    if ((a-b).sqrMagnitude > (stream.Ice ? 100f : 9f)) continue;
                    float life = 0.5f * (young.Life + past.Life);
                    float fade = 1 - Mathf.SmoothStep(0,1,Mathf.InverseLerp(life * 0.35f, life, (age + older) * 0.5f));
                    float dilution = young.Radius / Mathf.Max(young.Radius, ra * 1000);
                    float thickness = young.Opacity * fade * (stream.Ice ? Mathf.Sqrt(dilution) : Mathf.Pow(dilution, 1.6f));
                    view.FlightTrails.Add(a,b,ra,rb,thickness,stream.Ice,age,(stream.Id & 1023) * 0.123f);
                    segments++;
                }
                if (liveSmoke && view.FlightTrails.Count > before)
                    view.FlightTrails.BoosterPorts |= 1UL << port;
            }
        }

        private static Vector3 Position(Knot knot, float age, bool ice, Vector3d camera, QuaternionD rotation, out float radius)
        {
            // Ice remains in the spreading wake once the velocity deficit has
            // decayed. Warm smoke rises and entrains surrounding air.
            float relax, lift;
            if (ice)
            {
                relax = 0.72f * (1 - Mathf.Exp(-age / 0.72f));
                lift = -22f * (1 - Mathf.Exp(-age / 15));
            }
            else
            {
                relax = (1 - Mathf.Exp(-0.63f * age)) / 0.63f;
                lift = 0.58f * Mathf.Pow(age, 1.12f);
            }
            Vector3 downwind = knot.Wind * age + knot.Exit * relax;
            radius = (knot.Radius + (ice ? JetContrail.Spread(age) : 1.25f * Mathf.Sqrt(age))) * 0.001f;
            Vector3d center = knot.Origin + (Vector3d)downwind + knot.Origin.normalized * lift;
            return (Vector3)(rotation * (center - camera)) * 0.001f;
        }
    }
}
