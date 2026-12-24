using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo
{
    // Keep impacts in rotating body coordinates. Physics deposits the heat once;
    // both local cameras can then read it without advancing the simulation.
    internal sealed class JetHeatHistory
    {
        struct Spot
        {
            public Vector3d Center;
            public double Time;
            public float Radius, Heat, Steam;
        }

        readonly Spot[] spots = new Spot[PlanetView.HeatCapacity];
        CelestialBody body;
        int count;
        double last = double.NegativeInfinity;

        internal void Clear()
        {
            body = null;
            count = 0;
            last = double.NegativeInfinity;
        }

        static QuaternionD Rotation(CelestialBody b) =>
            b.scaledBody != null ? b.scaledBody.transform.rotation : b.transform.rotation;

        internal void Record(Vessel craft, EngineWind engines, double now)
        {
            if (craft == null || engines.Owner != craft || engines.Count == 0 || craft.mainBody == null) return;
            var planet = craft.mainBody;
            if (planet.ocean && craft.terrainAltitude <= 0) return;
            if (body != planet || now < last || now - last > 40) Clear();
            double elapsed = now - last;
            if (elapsed < 0.05) return;
            // The existing jet snapshot already accounts for incidence, thrust,
            // entrainment and range. Do not project a plume past its impact.
            float dt = elapsed > 0.25 ? 0.05f : (float)elapsed;
            Vector3d origin = default;
            QuaternionD inverse = default;
            bool ready = false;
            for (int i = 0; i < engines.Count; i++)
            {
                var jet = engines.Jets[i];
                if (!(jet.GroundSpeed > 4) || !engines.IsOwnerPort(i) ||
                    engines.Plumes[i].Fuel == EngineWind.PlumeFuel.Ion) continue;
                if (!ready)
                {
                    body = planet;
                    last = now;
                    inverse = QuaternionD.Inverse(Rotation(body));
                    origin = craft.GetWorldPos3D() - body.position;
                    ready = true;
                }
                float power = Mathf.InverseLerp(4, 72, jet.GroundSpeed);
                float radius = Mathf.Clamp((jet.Width + 0.16f * jet.Impact) * (1.3f + power), 0.65f, 12);
                Deposit(inverse * (origin + (Vector3d)jet.Ground), now, dt, radius, power);
            }
        }

        static float Remaining(Spot spot, double now)
        {
            float age = (float)(now - spot.Time);
            return spot.Heat * (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0.25f, 32, age)));
        }

        void Deposit(Vector3d center, double now, float dt, float radius, float power)
        {
            int index = -1, oldest = 0;
            for (int i = 0; i < count; i++)
            {
                float merge = 0.42f * Mathf.Min(radius, spots[i].Radius);
                if ((spots[i].Center - center).sqrMagnitude < merge * merge) { index = i; break; }
                if (spots[i].Time < spots[oldest].Time) oldest = i;
            }
            float heat = 0;
            if (index >= 0 && now - spots[index].Time < 32)
            {
                heat = Remaining(spots[index], now);
                // Keep the footprint fixed during gimbal jitter.
                center = spots[index].Center;
            }
            if (index < 0)
            {
                if (count == spots.Length && spots[oldest].Time == now) return;
                index = count < spots.Length ? count++ : oldest;
            }
            float added = 1 - Mathf.Exp(-2.8f * power * dt);
            spots[index] = new Spot { Center = center, Time = now, Radius = radius,
                Heat = heat + (1 - heat) * added, Steam = Mathf.Sqrt(power) * (1 - 0.83f * heat) };
        }

        internal void Fill(PlanetView view, CelestialBody planet, Vector3 camera)
        {
            if (count == 0) return;
            if (body != planet || view.Time < last || view.Time - last >= 32) { Clear(); return; }
            QuaternionD rotation = Rotation(planet);
            Vector3d eye = QuaternionD.Inverse(rotation) * ((Vector3d)camera - planet.position);
            for (int i = 0; i < count; i++)
            {
                Spot spot = spots[i];
                Vector3d offset = spot.Center - eye;
                if (offset.sqrMagnitude > 300 * 300) continue;
                float heat = Remaining(spot, view.Time);
                if (heat < 0.001f) continue;
                float steam = spot.Steam * Mathf.Clamp01(1 - (float)(view.Time - spot.Time) / 1.25f);
                view.AddJetHeat((Vector3)(rotation * offset), spot.Radius, heat, steam);
            }
        }
    }
}
