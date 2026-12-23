using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo
{
    internal sealed class CloudWake
    {
        const int HistoryLength = PlanetView.WakeCapacity - 2;
        readonly Vector3d[] positions = new Vector3d[HistoryLength];
        readonly double[] times = new double[HistoryLength];
        readonly Vector3[] axes=new Vector3[HistoryLength], winds=new Vector3[HistoryLength];
        readonly float[] radii=new float[HistoryLength];
        int count, head;
        Vessel source;
        double lastTime;
        public void Clear()
        {
            count = head = 0;
            source = null;
        }

        public void Fill(PlanetView view, Vessel vessel, Vector3d camera, Vector3 air, EngineWind engines)
        {
            if (vessel != source || view.Time < lastTime || view.Time - lastTime > 5)
            {
                Clear();
                source = vessel;
            }
            lastTime = view.Time;
            var body = vessel.mainBody;
            Quaternion orientation = body.scaledBody != null ? body.scaledBody.transform.rotation : body.transform.rotation;
            QuaternionD toWorld = orientation;
            QuaternionD toBody = QuaternionD.Inverse(toWorld);
            Vector3d at = toBody * (vessel.GetWorldPos3D() - body.position);
            Vector3d cameraLocal = toBody * (camera - body.position);
            Vector3 relativeWind = (Vector3)vessel.srf_velocity - air;
            float speed = relativeWind.magnitude;
            bool ready=engines.Owner==vessel;
            float thrust=ready ? engines.Thrust : 0;
            Vector3 nozzle=ready ? engines.Nozzle : Vector3.zero;
            Vector3 jet=ready ? engines.Direction : -vessel.ReferenceTransform.up;
            float heat = Mathf.Clamp01(Mathf.Sqrt(Mathf.Max(0, thrust)) / 32f);
            if (speed < 8 && heat < 0.05f) { count = 0; return; }

            Vector3 backward = speed > 8 ? -relativeWind / speed : jet;
            Vector3 plume = Vector3.Slerp(backward,jet,heat*0.80f).normalized;
            at+=toBody*(Vector3d)(nozzle*heat);
            Vector3 origin = (Vector3)(toWorld * (at-cameraLocal)) * 0.001f;
            // Dynamic pressure drives entrainment. Size the vortex pair
            // to the displaced cross-section rather than just airspeed.
            float pressure = Mathf.Clamp01((float)vessel.atmDensity*speed*speed/24000f);
            float spanM = Mathf.Clamp(Mathf.Max(vessel.vesselSize.x,vessel.vesselSize.z),2,65);
            float radius = Mathf.Clamp((0.009f+spanM*0.00115f+0.039f*Mathf.Sqrt(pressure)+0.027f*heat),0.014f,0.105f);
            var nodes = view.WakeNodes;
            var motion = view.WakeMotion;
            Vector3 span=vessel.ReferenceTransform.right;
            motion[0]=span;
            motion[1]=span;
            motion[1].w=0.26f;
            nodes[0] = new Vector4(origin.x,origin.y,origin.z,radius);
            Vector3 plumeStart = origin + plume * Mathf.Lerp(0.09f,0.19f,heat);
            nodes[1] = new Vector4(plumeStart.x,plumeStart.y,plumeStart.z,radius*1.18f);
            int used = 2;

            // Store in metres in the rotating body frame, away from floating-
            // origin shifts. Drift older samples in the same wind as the craft.
            for(int i=0; i<count; i++)
            {
                int slot=(head+HistoryLength-1-i)%HistoryLength;
                float age=(float)(view.Time-times[slot]);
                if(age>18f) break;
                Vector3 center=(Vector3)(toWorld*(positions[slot]-cameraLocal+(Vector3d)winds[slot]*age))*0.001f;
                // The two vortices descend together, slowing as they diffuse.
                center-=(Vector3)vessel.upAxis*(radii[slot]*0.49f*(1-Mathf.Exp(-0.44f*age)));
                Vector3 previous=nodes[used-1];
                if(used==2 && (age<0.27f || Vector3.Dot(center-plumeStart,plume)<0.004f)) continue;
                if((center-previous).sqrMagnitude>3.2f*3.2f) break;
                motion[used]=(Vector3)(toWorld*(Vector3d)axes[slot]);
                motion[used].w=age;
                nodes[used++]=new Vector4(center.x,center.y,center.z,radii[slot]*Mathf.Sqrt(1.25f+age*0.39f));
            }

            if(count==0 || view.Time-times[(head+HistoryLength-1)%HistoryLength]>=Mathf.Lerp(1.6f,0.82f,Mathf.Clamp01(speed/800f)))
            {
                positions[head]=at;
                axes[head]=(Vector3)(toBody*(Vector3d)span);
                winds[head]=(Vector3)(toBody*(Vector3d)air);
                radii[head]=radius;
                times[head]=view.Time;
                head=(head+1)%HistoryLength;
                count=Mathf.Min(count+1,HistoryLength);
            }
            view.SetWakeBounds(used);
        }
    }
}
