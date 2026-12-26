using System.Collections.Generic;
using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo
{
    // Visual condensation only. Never changes forces, part drag or control inputs.
    internal sealed class WingVortices
    {
        const int Samples = (TrailSegments.WingReserve - 6) / 2;
        struct Tip
        {
            public Transform Model;
            public Vector3 Point;
            public Vector3 World => Model.TransformPoint(Point);
        }
        struct Pair
        {
            public Vector3d Left, Right;
            public Vector3 Drift;
            public double Time;
            public float Life, Strength, Radius;
            public int Run;
        }

        readonly Pair[] path = new Pair[Samples];
        readonly List<Vector3> vertices = new List<Vector3>();
        Vessel craft;
        CelestialBody body;
        Transform reference;
        Tip left, right;
        int parts, head, count, run;
        bool fitted, emitting;
        double updated, lastKnot;
        float canopy, filament;

        public void Clear()
        {
            craft = null;
            body = null;
            reference = null;
            left = right = default;
            head = count = run = 0;
            canopy = filament = 0;
            updated = lastKnot = double.NegativeInfinity;
            fitted = emitting = false;
        }

        // Locate the outer trailing edges once per assembly. Keep them in the
        // model frame so folding or swept wings can still move after binding.
        void Fit()
        {
            float low = 0, high = 0;
            Quaternion inverse = Quaternion.Inverse(reference.rotation);
            Vector3 origin = reference.position;
            foreach (Part part in craft.parts)
            {
                if (part == null || part.ShieldedFromAirstream) continue;
                bool wing = false;
                for (int i = 0; i < part.Modules.Count; i++)
                {
                    var m = part.Modules[i];
                    if (m is ModuleLiftingSurface || m.moduleName == "FARWingAerodynamicModel" ||
                        m.moduleName == "FARControllableSurface") { wing = true; break; }
                }
                if (!wing) continue;
                foreach (MeshFilter mesh in part.FindModelComponents<MeshFilter>())
                {
                    if (!mesh || !mesh.gameObject.activeInHierarchy || !mesh.sharedMesh) continue;
                    var renderer = mesh.GetComponent<MeshRenderer>();
                    if (!renderer || !renderer.enabled) continue;
                    var model = mesh.transform;
                    Mesh geometry = mesh.sharedMesh;
                    Bounds box = geometry.bounds;
                    // Prefer real vertices on swept or delta wings. Non-readable
                    // models still have local bounds, including their scale.
                    vertices.Clear();
                    if (geometry.isReadable && geometry.vertexCount <= 50000) geometry.GetVertices(vertices);
                    if (vertices.Count == 0)
                        for (int k=0; k<8; k++)
                            vertices.Add(box.center + Vector3.Scale(box.extents,
                                new Vector3((k&1)==0?-1:1,(k&2)==0?-1:1,(k&4)==0?-1:1)));
                    var toAircraft = Matrix4x4.TRS(Vector3.zero,inverse,Vector3.one)
                        * Matrix4x4.Translate(-origin) * model.localToWorldMatrix;
                    foreach (Vector3 point in vertices)
                    {
                        Vector3 local = toAircraft.MultiplyPoint3x4(point);
                        if (!(local.sqrMagnitude < 250*250)) continue;
                        // A slight aft bias selects the end of the tip chord.
                        float bias = Mathf.Clamp(-local.y*0.012f,-0.13f,0.13f);
                        if (local.x-bias < low) { low=local.x-bias; left=new Tip { Model=model, Point=point }; }
                        if (local.x+bias > high) { high=local.x+bias; right=new Tip { Model=model, Point=point }; }
                    }
                }
            }
            fitted = low < -0.75f && high > 0.75f && high-low >= 2.2f && high-low <= 180f;
        }

        public bool NeedsSample(Vessel vessel, double time)
        {
            if (vessel == null || vessel.packed || !vessel.loaded || vessel.isEVA ||
                vessel.Landed || vessel.Splashed || vessel.ReferenceTransform == null ||
                vessel.mainBody == null || !vessel.mainBody.atmosphereContainsOxygen || !vessel.mainBody.ocean ||
                vessel.atmDensity < 0.026 || vessel.staticPressurekPa < 1.6 || vessel.srfSpeed < 37 ||
                vessel.mach > 2.5)
            {
                if (!ReferenceEquals(craft,null)) Clear();
                return false;
            }
            if (craft != vessel || body != vessel.mainBody || parts != vessel.parts.Count ||
                reference != vessel.ReferenceTransform || time < updated ||
                (fitted && (!left.Model || !right.Model)))
            {
                Clear();
                craft=vessel;
                body=vessel.mainBody;
                parts=vessel.parts.Count;
                reference=vessel.ReferenceTransform;
                Fit();
            }
            return fitted && time-updated >= 0.032;
        }

        public void Record(QuaternionD rotation, Vector3 wind, float humidity, double time, bool sheets, bool tips)
        {
            if (time-updated > 0.40)
            {
                count=head=0;
                emitting=false;
                canopy=filament=0;
            }
            float dt=Mathf.Min(0.10f,(float)(time-updated));
            updated=time;
            Vector3 airspeed=(Vector3)craft.srf_velocity-wind;
            float speed=airspeed.magnitude;
            Vector3 normal=-reference.forward;
            float incidence=Mathf.Atan2(-Vector3.Dot(airspeed,normal), Vector3.Dot(airspeed,reference.up))*Mathf.Rad2Deg;
            float load=(float)craft.geeForce;
            float pressure=0.5f*(float)craft.atmDensity*speed*speed;
            Vector2 target=Strength(speed,pressure,incidence,load,humidity,(float)craft.atmosphericTemperature);
            canopy=sheets ? SheetResponse(canopy,target.x,dt) : 0;
            filament=tips ? Smooth(filament,target.y,dt) : 0;
            if (!tips) count=0;
            if (filament < 0.015f) { emitting=false; return; }
            float life=Mathf.Lerp(0.35f,1.55f,Mathf.InverseLerp(0.35f,1.03f,humidity));
            if (emitting && time-lastKnot < life/Samples) return;
            if (!emitting) run++;
            lastKnot=time;
            emitting=true;
            Vector3 a=left.World, b=right.World;
            float span=(b-a).magnitude;
            QuaternionD inverse=QuaternionD.Inverse(rotation);
            path[head]=new Pair {
                Left=inverse*((Vector3d)a-body.position), Right=inverse*((Vector3d)b-body.position),
                Time=time, Life=life, Strength=filament, Run=run,
                Radius=Mathf.Clamp(span*(0.006f+0.005f*filament),0.048f,0.39f)*0.001f,
                Drift=(Vector3)(inverse*(Vector3d)(wind-normal*Mathf.Clamp(span*0.13f,0.35f,4.5f)))
            };
            head=(head+1)%Samples;
            count=Mathf.Min(Samples,count+1);
        }

        // The pressure drop over a wing follows a pull-up much faster
        // than a trailing vortex dissipates. Keep the tip history separate.
        internal static float SheetResponse(float current,float target,float dt)
            => Mathf.Lerp(current,target,1-Mathf.Exp(-dt*(target>current ? 36f : 23f)));

        static float Smooth(float current,float target,float dt)
            => Mathf.Lerp(current,target,1-Mathf.Exp(-dt*(target>current?16:6.5f)));

        // Estimate local cooling from airspeed and lift demand. An intense tip
        // core can condense while the much broader upper surface stays clear.
        internal static Vector2 Strength(float speed, float pressure, float angle, float load, float humidity, float kelvin)
        {
            if (!(angle > 0 && angle < 82 && kelvin > 178 && kelvin < 339 && humidity > 0.22f)) return Vector2.zero;
            float ramp(float a,float b,float x) => Mathf.SmoothStep(0,1,Mathf.InverseLerp(a,b,x));
            float lift=Mathf.Max(ramp(3,18,angle),ramp(1.6f,5.3f,load)*ramp(0,6,angle));
            float demand=ramp(41,81,speed)*ramp(850,4600,pressure)*(1-ramp(43,82,angle));
            float depression=-Mathf.Log(Mathf.Clamp(humidity,0.22f,1))*kelvin*kelvin/5400f;
            float cooling=Mathf.Min(30,speed*speed/2008f)*(0.26f+1.24f*lift);
            float moist=ramp(0.22f,0.57f,humidity);
            float sheet=ramp(0.14f,0.86f,lift)*ramp(-1,5,cooling-depression);
            float tips=ramp(0.015f,0.60f,lift)*ramp(-1,4,1.65f*cooling-depression);
            return new Vector2(sheet,tips)*(moist*demand);
        }

        public void Fill(PlanetView view, CelestialBody planet, Vector3d camera, bool sheets, bool tips)
        {
            if (!fitted || craft == null || craft != FlightGlobals.ActiveVessel || planet != body ||
                reference == null || !left.Model || !right.Model || view.Time < updated-0.05 ||
                view.Time-updated > 0.4 || (canopy < 0.002f && count == 0)) return;
            Vector3 a=(Vector3)((Vector3d)left.World-camera)*0.001f;
            Vector3 b=(Vector3)((Vector3d)right.World-camera)*0.001f;
            if (a.sqrMagnitude > 16 || (a-b).sqrMagnitude < 1e-6f) return;
            view.FlightTrails = view.FlightTrails ?? new TrailSegments();
            var trails=view.FlightTrails;
            if (sheets && canopy > 0.002f)
            {
                float half=(b-a).magnitude*0.5f;
                trails.WingSheets((a+b)*0.5f+reference.up*(0.47f*half),reference.up,reference.right,half,canopy);
            }
            if (!tips || count == 0) return;
            QuaternionD rotation=body.scaledBody!=null?body.scaledBody.transform.rotation:body.transform.rotation;
            Vector3d eye=QuaternionD.Inverse(rotation)*(camera-body.position);
            int previous=emitting ? run : -1;
            float radius=0, strength=filament;
            for(int i=0;i<count;i++)
            {
                Pair p=path[(head-1-i+Samples)%Samples];
                float age=Mathf.Max(0,(float)(view.Time-p.Time));
                float t=age/p.Life;
                if(t>=1) { previous=-1; continue; }
                Vector3d shift=(Vector3d)p.Drift*age;
                Vector3 x=(Vector3)(rotation*(p.Left-eye+shift))*0.001f;
                Vector3 y=(Vector3)(rotation*(p.Right-eye+shift))*0.001f;
                float width=p.Radius*(1+2.2f*t);
                float fade=p.Strength*(1-t*t)/(1+1.2f*t);
                if (p.Run==previous && (a-x).sqrMagnitude < 0.05f && (b-y).sqrMagnitude < 0.05f)
                {
                    float r=radius>0?radius:p.Radius;
                    float opacity=0.5f*(strength+fade);
                    if ((a-x).sqrMagnitude>1e-8f) trails.AddVapour(a,x,r,width,opacity,false,age,-1);
                    if ((b-y).sqrMagnitude>1e-8f) trails.AddVapour(b,y,r,width,opacity,false,age,1);
                }
                a=x; b=y; radius=width; strength=fade; previous=p.Run;
            }
        }
    }
}
