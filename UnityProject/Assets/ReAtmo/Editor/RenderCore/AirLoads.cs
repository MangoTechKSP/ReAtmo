using UnityEngine;

namespace ReAtmo.RenderCore
{
    // SI inputs. The returned force is in kN, matching KSP's tonne mass unit.
    public static class AirLoads
    {
        // The stock correction must vanish with the wind. Limit its impulse
        // on very light parts and at large physics steps, in tonne*m/s.
        public static Vector3 LimitWindDelta(Vector3 delta, Vector3 wind, float mass, float dt)
        {
            float maxAcceleration = Mathf.Min(6f, 0.12f * wind.magnitude / Mathf.Max(0.001f, dt));
            return Vector3.ClampMagnitude(delta, mass * maxAcceleration);
        }

        // Normalised, three-axis velocity at a flight probe. Preserve local
        // rotation and jet wash while applying the resolved change in flow.
        public static float ApplyFlight(ref Vector3 velocity, Vector3 inlet, float speed,
            float soundSpeed, Vector3 relative, float cp, float blend)
        {
            float along=Vector3.Dot(velocity,inlet);
            if (along<=0 || speed<0.01f) return 0;
            float share=Mathf.Min(1,along/speed);
            float weight=Mathf.Min(blend,Mathf.InverseLerp(1.05f,0.6f,speed/soundSpeed))*share*share;
            float axial=Vector3.Dot(relative,inlet);
            Vector3 turn=Vector3.ClampMagnitude(relative-inlet*axial,0.23f);
            velocity+=(inlet*((Mathf.Clamp(axial,0.35f,1.24f)-1)*0.55f)+turn)*(along*weight);
            return weight*cp*0.16f;
        }

        // The 2D preview grid has no information about crosswind. Only correct the
        // velocity aligned with its inlet, including local rotation and jet wash.
        public static float ApplyTunnel(ref Vector3 velocity, Vector3 inlet, Vector3 up,
            float speed, float soundSpeed, Vector3 flow, float blend)
        {
            float along = Vector3.Dot(velocity, inlet);
            if (along <= 0 || speed < 0.01f) return 0;
            float share = Mathf.Min(1, along / speed);
            float weight = Mathf.Min(blend, Mathf.InverseLerp(1.05f, 0.6f, speed / soundSpeed)) * share * share;
            Vector3 vertical = up - inlet * Vector3.Dot(inlet, up);
            float axial = (Mathf.Clamp(flow.x, 0.35f, 1.24f) - 1) * 0.55f;
            float turn = Mathf.Clamp(flow.y, -0.23f, 0.23f);
            velocity += (inlet * axial - vertical * turn) * (along * weight);
            return weight * flow.z * 0.16f;
        }

        // A probe reports Cp relative to inlet dynamic pressure. ApplyTunnel
        // already accounts for the in-plane share. Evaluate uses the corrected
        // local speed, so change the reference of just this coefficient.
        internal static float LocalPressureCoefficient(float coefficient, float inletSpeed, Vector3 localVelocity)
        {
            float localSpeed2 = localVelocity.sqrMagnitude;
            if (localSpeed2 < 0.0001f) return 0; // Same low-speed cutoff as Evaluate.
            return coefficient * (inletSpeed * inletSpeed / localSpeed2);
        }

        public static Vector3 Evaluate(Vector3 velocity, float density, float soundSpeed,
            float area, float exposed, Vector3 normal, float wingArea, float pressure)
        {
            float speed2 = velocity.sqrMagnitude;
            if (speed2 < 0.0001f || density <= 0) return Vector3.zero;
            float speed = Mathf.Sqrt(speed2);
            Vector3 direction = velocity / speed;
            float mach = speed / Mathf.Max(1, soundSpeed);
            float sonic = (mach - 1.08f) * 3.4f;
            float waveDrag = 0.32f / (1 + sonic * sonic);
            float drag = area * ((0.21f + waveDrag) * exposed + 0.012f + pressure);
            Vector3 force = -direction * Mathf.Max(0, drag);
            if (wingArea > 0)
            {
                float sin = Mathf.Clamp(Vector3.Dot(normal, direction), -1, 1);
                float stall = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0.21f, 0.48f, Mathf.Abs(sin)));
                float lift = Mathf.Lerp(4.6f, 1.35f, stall) * sin / Mathf.Max(1, mach);
                float induced = 0.012f + 0.065f * lift * lift + sin * sin * (1.1f + waveDrag);
                force -= ((normal - direction * sin) * lift + direction * induced) * wingArea;
            }
            return force * (0.0005f * density * speed2);
        }
    }

    // Orthographic wind tunnel. Each sample retains the first exposed part
    // along the airflow. Reuse the same arrays for successive orientations.
    public sealed class ExposureGrid
    {
        const int Side = 64;
        readonly int[] owner = new int[Side*Side];
        readonly float[] front = new float[Side*Side];
        int[] visible = new int[0], total = new int[0];
        float gridScale;

        public void Begin(int parts, float extent)
        {
            if (visible.Length < parts)
            {
                visible = new int[parts];
                total = new int[parts];
            }
            System.Array.Clear(visible, 0, parts);
            System.Array.Clear(total, 0, parts);
            System.Array.Clear(owner, 0, owner.Length);
            gridScale = (Side/2-1)/Mathf.Max(0.01f,extent);
        }

        public void Project(int index, Vector3 centre, Vector3 size)
        {
            float x = Side*0.5f + centre.x*gridScale;
            float y = Side*0.5f + centre.y*gridScale;
            float rx = Mathf.Max(0.72f,size.x*0.5f*gridScale);
            float ry = Mathf.Max(0.72f,size.y*0.5f*gridScale);
            int x0 = Mathf.Max(0,Mathf.CeilToInt(x-rx)), y0 = Mathf.Max(0,Mathf.CeilToInt(y-ry));
            for (int v=y0; v<Side && v<=y+ry; v++)
            for (int u=x0; u<Side && u<=x+rx; u++)
            {
                float dx=(u-x)/rx, dy=(v-y)/ry;
                float radius2 = dx*dx+dy*dy;
                if (radius2 > 1) continue;
                total[index]++;
                float depth = centre.z + size.z*0.5f*Mathf.Sqrt(1-radius2);
                int slot = v*Side+u;
                if (owner[slot] != 0)
                {
                    if (depth <= front[slot]) continue;
                    visible[owner[slot]-1]--;
                }
                owner[slot] = index+1;
                front[slot] = depth;
                visible[index]++;
            }
        }

        public float Fraction(int index)
        {
            return total[index] == 0 ? 1f : (float)visible[index]/total[index];
        }
    }
}
