using System.Collections.Generic;
using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo
{
    // Fit a fuselage, two wings and two stabilizers in the control frame.
    // Only the rigid transform and the camera offset change each draw.
    internal sealed class AircraftCloudShadow
    {
        readonly Vector4[] a=new Vector4[PlanetView.AircraftShadowCapacity];
        readonly Vector4[] b=new Vector4[PlanetView.AircraftShadowCapacity];
        readonly List<Bounds> surfaces=new List<Bounds>();
        readonly List<Material> materials=new List<Material>(8);
        Vessel owner;
        Transform frame;
        int parts, count;
        Vector3 center;
        float radius, nextFit;

        public void Clear()
        {
            owner=null;
            frame=null;
            count=0;
            surfaces.Clear();
        }

        public void Populate(PlanetView view,Vessel craft,Vector3 camera,List<VolumeCloudLayer> layers)
        {
            if (craft.isEVA || craft.Landed || craft.Splashed || craft.ReferenceTransform==null ||
                view.SunColor.maxColorComponent < 0.001f) return;
            float sun=Vector3.Dot(craft.upAxis,view.SunDir);
            if (!(sun>0)) return;
            float altitude=(float)craft.altitude*0.001f;
            bool near=false;
            foreach (var layer in layers)
            {
                if (altitude+0.15f < layer.BottomKm) continue;
                float top=layer.BottomKm+Mathf.Max(0.05f,layer.ThicknessKm)+VolumeCloudPass.CrownKm(layers,layer);
                if (altitude <= top+6*sun+0.15f) { near=true; break; }
            }
            if (!near) return;
            float now=Time.realtimeSinceStartup;
            if (owner!=craft || frame!=craft.ReferenceTransform || parts!=craft.parts.Count ||
                (now>=nextFit && Time.timeScale>0))
            {
                owner=craft;
                frame=craft.ReferenceTransform;
                parts=craft.parts.Count;
                nextFit=now+1.5f;
                Fit();
            }
            if (count==0) return;
            Vector3 origin=frame.position-camera;
            Quaternion rotation=frame.rotation;
            Vector4 World(Vector3 p,float r)
            {
                Vector3 v=origin+rotation*p;
                return new Vector4(v.x,v.y,v.z,r)*0.001f;
            }
            view.AircraftShadowBounds=World(center,radius);
            for(int i=0;i<count;i++)
            {
                view.AircraftShadowA[i]=World(a[i],a[i].w);
                view.AircraftShadowB[i]=World(b[i],b[i].w);
            }
            view.AircraftShadowCount=count;
        }

        static bool Lifting(Part part)
        {
            for(int i=0;i<part.Modules.Count;i++)
            {
                var m=part.Modules[i];
                if (m is ModuleLiftingSurface || m.moduleName=="FARWingAerodynamicModel" ||
                    m.moduleName=="FARControllableSurface") return true;
            }
            return false;
        }

        static Vector3 Abs(Vector3 v) => new Vector3(Mathf.Abs(v.x),Mathf.Abs(v.y),Mathf.Abs(v.z));

        void Fit()
        {
            count=0;
            surfaces.Clear();
            Quaternion inverse=Quaternion.Inverse(frame.rotation);
            Vector3 origin=frame.position;
            Bounds hull=default, all=default;
            bool hasHull=false, any=false;
            foreach(var part in owner.parts)
            {
                if(part==null || part.ShieldedFromAirstream) continue;
                bool lifting=Lifting(part);
                foreach(var mesh in part.FindModelComponents<MeshFilter>())
                {
                    if (!mesh || !mesh.sharedMesh || !mesh.gameObject.activeInHierarchy) continue;
                    var renderer=mesh.GetComponent<MeshRenderer>();
                    if (Rendering.VesselSurface.FirstSolid(renderer,mesh.sharedMesh,materials)<0) continue;
                    Bounds box=mesh.sharedMesh.bounds;
                    var model=mesh.transform;
                    Vector3 c=inverse*(model.TransformPoint(box.center)-origin);
                    Vector3 e=Abs(inverse*model.TransformVector(Vector3.right*box.extents.x))
                             +Abs(inverse*model.TransformVector(Vector3.up*box.extents.y))
                             +Abs(inverse*model.TransformVector(Vector3.forward*box.extents.z));
                    if (!(e.sqrMagnitude>0.01f && e.sqrMagnitude<125*125 && c.sqrMagnitude<250*250)) continue;
                    var bounds=new Bounds(c,e*2);
                    if (!any) all=bounds; else all.Encapsulate(bounds);
                    any=true;
                    if (lifting)
                    {
                        if (e.x>0.5f*e.z) surfaces.Add(bounds);
                        continue;
                    }
                    if (!hasHull) hull=bounds; else hull.Encapsulate(bounds);
                    hasHull=true;
                }
            }
            materials.Clear();
            if (!any) return;
            if (!hasHull) hull=all;
            center=all.center;
            radius=0;
            // The control frame's +Y points toward the nose, +X to starboard.
            Vector3 body=hull.center;
            float width=Mathf.Max(0.12f,Mathf.Min(hull.extents.x,hull.extents.z*1.25f));
            float length=Mathf.Max(0.05f,hull.extents.y-0.8f*width);
            Add(body-Vector3.up*length,width,body+Vector3.up*length,width*0.71f);
            for(int side=-1;side<=1;side+=2)
            for(int tail=0;tail<=1;tail++)
            {
                bool found=false;
                Bounds foil=default;
                foreach(var wing in surfaces)
                {
                    if ((wing.center.x-body.x)*side+wing.extents.x < width*0.65f) continue;
                    bool aft=wing.center.y<body.y-hull.extents.y*0.54f;
                    if (aft!=(tail==1)) continue;
                    if (!found) foil=wing; else foil.Encapsulate(wing);
                    found=true;
                }
                if (!found) continue;
                float outboard=(foil.center.x-body.x)*side+foil.extents.x;
                float chord=Mathf.Clamp(foil.extents.y,0.08f,0.42f*outboard);
                Vector3 root=new Vector3(body.x+side*width*0.64f,foil.center.y+chord*0.19f,foil.center.z);
                Vector3 tip=new Vector3(body.x+side*(outboard-chord*0.23f),foil.center.y-chord*0.56f,foil.center.z);
                Add(root,chord*0.87f,tip,chord*0.26f);
            }
        }

        void Add(Vector3 p,float r,Vector3 q,float s)
        {
            a[count]=new Vector4(p.x,p.y,p.z,r);
            b[count]=new Vector4(q.x,q.y,q.z,s);
            radius=Mathf.Max(radius,Mathf.Max((p-center).magnitude+r,(q-center).magnitude+s));
            count++;
        }
    }
}
