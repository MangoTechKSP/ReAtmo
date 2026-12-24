using UnityEngine;

namespace ReAtmo.RenderCore
{
    // Tangent-plane metres. Sample terrain as the front advances, not per
    // particle or per frame. The same trajectory drives both camera passes.
    public sealed class AlpineSlide
    {
        public interface ITerrain { float Height(float x, float z); }
        const float Step = 9;
        const int Limit = 30;
        readonly Vector3[] route = new Vector3[Limit];
        readonly double[] reached = new double[Limit];
        int segment;
        double last, start, stop;
        float speed, distance, gravity, mass;
        public bool Active { get; private set; }
        public Vector3 Front { get; private set; }

        public static bool Eligible(float grade, float snow, float temperature, float altitude)
            => grade >= 0.55f && grade <= 1.43f && snow >= 0.42f && temperature > 0 &&
               temperature < 274 && altitude > 3;

        public static float Chance(float grade, float snow)
        {
            // Slabs release most readily on approximately 34-45 degree slopes.
            // Very steep walls shed loose snow before a deep slab can form.
            float angle = Mathf.SmoothStep(0,1,Mathf.InverseLerp(.55f,.76f,grade))
                * (1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(.89f,1.43f,grade)));
            return (.08f+.47f*angle)*Mathf.Lerp(.42f,1,Mathf.InverseLerp(.42f,1,snow));
        }

        public void Begin(ITerrain terrain, Vector3 source, float g, float snow, double time)
        {
            Front = route[0] = source;
            last = start = reached[0] = time;
            stop = double.PositiveInfinity;
            gravity = Mathf.Clamp(g, 0.2f, 40);
            mass = Mathf.Clamp01(snow);
            segment = 0;
            speed = 2;
            distance = 0;
            Active = Extend(terrain);
        }

        bool Extend(ITerrain terrain)
        {
            if (segment >= Limit - 1) return false;
            Vector3 p = route[segment];
            Vector3 slope = new Vector3(p.y - terrain.Height(p.x + Step, p.z), 0,
                p.y - terrain.Height(p.x, p.z + Step));
            if (!(slope.sqrMagnitude < 100*100)) return false;
            if (segment > 0)
            {
                Vector3 inertia = p - route[segment - 1];
                inertia.y = 0;
                slope += inertia * Mathf.Clamp(speed * 0.04f, 0, 0.85f);
            }
            if (slope.sqrMagnitude < 0.001f) return false;
            Vector3 next = p + slope.normalized * Step;
            next.y = terrain.Height(next.x, next.z);
            if (!(next.y > 1 && next.y <= p.y + 0.25f && p.y - next.y < Step * 2.5f)) return false;
            route[segment + 1] = next;
            return true;
        }

        public void Advance(ITerrain terrain, double time)
        {
            if (!Active || time == last) return;
            if (time < last || time - last > 3 || time - start > 32) { Active = false; return; }
            while (last < time && last < stop)
            {
                double delta = System.Math.Min(0.1, time - last);
                last += delta;
                float dt = (float)delta;
                Vector3 run = route[segment + 1] - route[segment];
                float span = run.magnitude;
                // Downslope gravity minus sliding friction and turbulent drag.
                speed += dt * (gravity * (-run.y - 0.36f * Step) / span - 0.009f * speed * speed);
                if (speed <= 0) { stop = last; break; }
                distance += dt * speed;
                if (distance >= span)
                {
                    distance -= span;
                    Front = route[++segment];
                    reached[segment] = last;
                    if (!Extend(terrain)) { stop = last; break; }
                    run = route[segment + 1] - Front;
                    span = run.magnitude;
                }
                Front = route[segment] + run * (distance / span);
            }
            last = time;
            if (time - stop >= 5) Active = false;
        }

        public void Fill(PlanetView view, Vector3 origin, Vector3 east, Vector3 up, Vector3 north)
        {
            if (!Active || view.BelowWater) return;
            float age = (float)(last - start);
            float strength = mass * Mathf.Clamp01(age * 2) * (1 - Mathf.SmoothStep(0, 1, (float)(last - stop) / 5));
            if (!(strength > 0.005f)) return;
            var spans = view.FlightTrails ?? (view.FlightTrails = new TrailSegments());
            Vector3 World(Vector3 p) => origin + east*p.x + up*(p.y-route[0].y) + north*p.z;
            const int budget = TrailSegments.Capacity - TrailSegments.VentReserve;
            Vector3 front = World(Front);
            // A dense, widening leading edge with a thinner powder cloud above.
            float width = 2.5f + Mathf.Min(12, 0.47f*age + 0.18f*speed);
            Vector3 side = Vector3.Cross(up, World(route[segment > 0 ? segment-1 : 0]) - front).normalized;
            if (side.sqrMagnitude < 0.5f) side = east;
            for (int i=-1; i<=1 && spans.Count < budget; i++)
            {
                Vector3 p = front + side*(i*width*0.93f) + up*(width*0.16f);
                float radius = width*(i==0 ? 0.61f : 0.45f);
                spans.Add((p-side*width*0.42f)*0.001f,(p+side*width*0.42f)*0.001f,
                    radius*0.001f,radius*0.00085f,1.3f*strength,true,age,2.6f*i);
            }
            // The dense front follows the bed. Suspended powder gradually
            // picks up the horizontal wind, without moving its release point.
            Vector3 wind=view.WaterAxis;
            wind=Vector3.ClampMagnitude(wind-up*Vector3.Dot(wind,up),18);
            Vector3 end = front;
            Vector3 previousLift = up*(.15f*width);
            for (int i=segment; i>=0 && i>=segment-9 && spans.Count < budget; i--)
            {
                float ago = (float)(last - reached[i]);
                if (ago > 7) break;
                Vector3 p = World(route[i]);
                float radius = 1.7f + width*0.40f + ago*0.85f;
                float opacity = (1 - Mathf.SmoothStep(0,1,ago/7))*strength;
                Vector3 loft = up * (0.25f*radius + 0.47f*ago)
                    + wind*(0.30f*(ago-1.6f*(1-Mathf.Exp(-ago*.625f))));
                if ((end-p).sqrMagnitude > 0.04f)
                    spans.Add((end+previousLift)*0.001f,(p+loft+side*(Mathf.Sin(i*4.2f)*radius*0.34f))*0.001f,
                        radius*0.00086f,radius*0.001f,0.83f*opacity,true,ago,3.7f*i);
                end = p;
                previousLift=loft;
            }
        }
    }
}
