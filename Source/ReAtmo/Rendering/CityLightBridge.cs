using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo.Rendering
{
    // Optional, read-only integrations. Never keep a reference to a streamed
    // district, modify a Mirage material or ask the streamer for new tiles.
    internal sealed class CityLightBridge
    {
        Type flightType;
        MonoBehaviour flight;
        FieldInfo world, active, areas, roads, blocks, level, night;
        FieldInfo grid, lamps, buildings, destroyed, lat, lon, size;
        bool scanned, incompatible;
        float nextSearch, nextUpdate;
        CelestialBody owner;
        Texture2D districts;
        Color32[] pixels;
        Vector3 east, north;
        float strength;

        internal void Clear()
        {
            if (districts != null) UnityEngine.Object.Destroy(districts);
            districts=null;
            flight=null;
            owner=null;
            strength=nextSearch=nextUpdate=0;
        }

        internal void Collect(PlanetView pv, BodyBinding body)
        {
            if (pv.Volumes.Count==0 && pv.Clouds.Count==0) return;
            // The visible shell may cross the terminator even in local daylight.
            float r=pv.RadiusKm;
            float h=Mathf.Max(0,pv.CameraPosKm.magnitude-r);
            if (Vector3.Dot(pv.CameraPosKm.normalized,pv.SunDir) >
                0.09f+Mathf.Sqrt(2*h/r)+Mathf.Sqrt(48/r)) return;
            if (Compat.ConflictDetector.Has("Mirage"))
            {
                var renderer=body.ScaledRenderer;
                if (!pv.Cities.SetMirage(renderer!=null ? renderer.sharedMaterial : null) &&
                    body.Body.pqsController!=null)
                    pv.Cities.SetMirage(body.Body.pqsController.surfaceMaterial);
            }
            if (incompatible || !HighLogic.LoadedSceneIsFlight || body.Name!="Earth") return;
            try
            {
                float now=Time.realtimeSinceStartup;
                if (!scanned) Discover();
                if (flightType==null) return;
                if (flight==null)
                {
                    if (now<nextSearch) return;
                    nextSearch=now+4;
                    flight=UnityEngine.Object.FindObjectOfType(flightType) as MonoBehaviour;
                    if (flight==null) return;
                    nextUpdate=0;
                }
                if (owner!=body.Body || now>=nextUpdate)
                {
                    owner=body.Body;
                    nextUpdate=now+0.5f;
                    Refresh(pv);
                }
                if (strength<=0 || !flight.isActiveAndEnabled || districts==null) return;
                pv.Cities.East=east;
                pv.Cities.North=north;
                pv.Cities.Districts=districts;
                pv.Cities.DistrictGain=strength;
            }
            catch (Exception ex)
            {
                // Changes to an optional mod must never take out the cloud renderer.
                incompatible=true;
                Clear();
                Debug.LogWarning("[ReAtmo] ReCity light data unavailable ("+ex.GetType().Name+").");
            }
        }

        static FieldInfo Member(Type type,string name)
        {
            var field=type.GetField(name,BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
            if (field==null) throw new MissingFieldException(type.FullName,name);
            return field;
        }

        void Discover()
        {
            scanned=true;
            foreach (var plugin in AssemblyLoader.loadedAssemblies)
            {
                if (plugin==null || plugin.name!="ReCity") continue;
                flightType=plugin.assembly.GetType("ReCity.Flight");
                if (flightType==null || !typeof(MonoBehaviour).IsAssignableFrom(flightType))
                    throw new TypeLoadException();
                world=Member(flightType,"earth");
                active=Member(flightType,"active");
                areas=Member(flightType,"areas");
                roads=Member(flightType,"roads");
                blocks=Member(flightType,"blocks");
                level=Member(flightType,"level");
                night=Member(flightType,"nightLight");
                var area=plugin.assembly.GetType("ReCity.Area",true);
                grid=Member(area,"G");
                lamps=Member(area,"Lamps");
                buildings=Member(area,"Buildings");
                destroyed=area.GetField("Destroyed");
                lat=Member(grid.FieldType,"Lat");
                lon=Member(grid.FieldType,"Lon");
                size=Member(grid.FieldType,"Size");
                return;
            }
        }

        void Refresh(PlanetView pv)
        {
            strength=0;
            if (!flight.isActiveAndEnabled || (CelestialBody)world.GetValue(flight)!=owner ||
                !(bool)active.GetValue(flight)) return;
            var loaded=areas.GetValue(flight) as IList;
            if (loaded==null || loaded.Count==0) return;
            bool street=(bool)roads.GetValue(flight), windows=(bool)blocks.GetValue(flight);
            float gain=Mathf.Clamp((float)level.GetValue(flight),0,3);
            if ((!street && !windows) || gain<=0 || (float)night.GetValue(flight)<=0) return;
            const int side=CityLighting.Pixels;
            if (pixels==null) pixels=new Color32[side*side];
            else Array.Clear(pixels,0,pixels.Length);
            // Anchor to the streamed area, independent of the viewing camera.
            // Surface normals bypass KSP's floating origin and longitude wrap.
            Vector3 sum=Vector3.zero;
            for (int i=0;i<loaded.Count;i++) sum+=Direction(pv,grid.GetValue(loaded[i]));
            Vector3 up=sum.normalized;
            east=Vector3.Cross(Vector3.up,up).normalized;
            north=Vector3.Cross(up,east);
            if (north.sqrMagnitude<0.99f) return;
            bool any=false;
            for (int i=0;i<loaded.Count;i++)
            {
                object area=loaded[i], tile=grid.GetValue(area);
                int count=windows ? (int)buildings.GetValue(area) : 0;
                if (count>0 && destroyed?.GetValue(area) is HashSet<int> ruins) count-=ruins.Count;
                Vector3 point=Direction(pv,tile)*pv.RadiusKm;
                any |= CityLighting.AddDistrict(pixels,Vector3.Dot(east,point),Vector3.Dot(north,point),
                    (float)size.GetValue(tile)*0.001f,street ? (int)lamps.GetValue(area) : 0,count);
            }
            if (!any) return;
            if (districts==null)
                districts=new Texture2D(side,side,TextureFormat.RGBA32,true,true) {
                    name="ReAtmo district light", hideFlags=HideFlags.HideAndDontSave,
                    filterMode=FilterMode.Trilinear,wrapMode=TextureWrapMode.Clamp };
            districts.SetPixels32(pixels);
            districts.Apply(true,false);
            strength=gain;
        }

        Vector3 Direction(PlanetView pv,object tile)
        {
            var n=owner.GetSurfaceNVector((double)lat.GetValue(tile),(double)lon.GetValue(tile));
            return pv.WorldToBody.MultiplyVector((Vector3)n);
        }
    }
}
