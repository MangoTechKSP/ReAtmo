using System;
using System.Collections.Generic;
using ReAtmo.Atmosphere;
using ReAtmo.RenderCore;
using ReAtmo.Rendering;
using ReAtmo.Settings;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo
{
    internal sealed class CryogenicEffects : RenderFeature
    {
        public override string Id => "cryogenics";
        public override int Order => 175;

        private sealed class Tank
        {
            public Part Part;
            public readonly List<FrostSurface> Geometry = new List<FrostSurface>();
            public Bounds Bounds;
            public Transform Vent;
            public float Front, Liquid, Previous, Condensation;
        }

        private struct FrostSurface
        {
            public MeshFilter Filter;
            public MeshRenderer Renderer;
            public int[] Submeshes;
        }

        private readonly List<Tank> tanks = new List<Tank>(8);
        private readonly List<ModuleEngines> ignition = new List<ModuleEngines>();
        private readonly MaterialPropertyBlock props = new MaterialPropertyBlock();
        private BoolSetting frost, vents, ice;
        private Vessel vessel;
        private Material material;
        private int partCount;
        private float nextScan;
        private double lastUpdate, lastObserved, groundTime = double.NegativeInfinity;
        private double ignitionTime = double.NegativeInfinity;
        private bool powered;
        private Vector3 wind;

        public override void DeclareSettings(SettingsBuilder settings)
        {
            frost = settings.Bool("frost", true);
            vents = settings.Bool("vents", true);
            ice = settings.Bool("shedIce", true);
        }

        public override void Create() => material = ShaderLibrary.CreateMaterial(CryogenicPass.ShaderName);

        public override void Destroy()
        {
            Reset();
            if (material != null) UnityEngine.Object.Destroy(material);
            material = null;
        }

        public override void OnShadersReloaded()
        {
            if (material != null) UnityEngine.Object.Destroy(material);
            Create();
        }

        private bool AnyEffect => frost.Value || vents.Value || ice.Value;

        private void Reset()
        {
            if (ReferenceEquals(vessel, null) && tanks.Count == 0) return;
            tanks.Clear();
            ignition.Clear();
            vessel = null;
            partCount = 0;
            nextScan = 0;
            lastObserved = lastUpdate = groundTime = double.NegativeInfinity;
            powered = false;
            ignitionTime = double.NegativeInfinity;
            wind = Vector3.zero;
        }

        private static bool Cryogenic(string name)
        {
            switch (name)
            {
                case "LqdHydrogen": case "LiquidHydrogen":
                case "LqdOxygen": case "LiquidOxygen":
                case "LqdMethane": case "LiquidMethane":
                case "LqdNitrogen": case "LiquidNitrogen":
                    return true;
                default:
                    return false;
            }
        }

        private static float Fraction(Part part, out bool cryogenic)
        {
            double amount = 0, capacity = 0;
            foreach (PartResource resource in part.Resources)
            {
                if (resource == null || !Cryogenic(resource.resourceName) || resource.maxAmount <= 0) continue;
                double scale = Math.Max(0.00005, resource.info?.density ?? 1);
                amount += resource.amount * scale;
                capacity += resource.maxAmount * scale;
            }
            cryogenic = capacity > 0;
            return cryogenic ? Mathf.Clamp01((float)(amount / capacity)) : 0;
        }

        private void Collect(Vessel craft, bool includeNewTanks)
        {
            ignition.Clear();
            tanks.RemoveAll(t => t.Part == null || t.Part.vessel != craft);
            foreach (Part part in craft.parts)
            {
                if (part == null) continue;
                for (int i = 0; i < part.Modules.Count; i++)
                    if (part.Modules[i] is ModuleEngines engine) ignition.Add(engine);
                if (!includeNewTanks || tanks.Count >= 8) continue;
                bool tracked = false;
                foreach (Tank existing in tanks) if (existing.Part == part) { tracked = true; break; }
                if (tracked) continue;
                float liquid = Fraction(part, out bool cryogenic);
                if (!cryogenic) continue;
                var tank = new Tank { Part = part, Previous = liquid, Liquid = liquid,
                    Vent = part.FindModelTransform("ReAtmoVent") };
                bool first = true;
                foreach (MeshFilter filter in part.FindModelComponents<MeshFilter>())
                {
                    if (filter == null || filter.sharedMesh == null) continue;
                    var renderer = filter.GetComponent<MeshRenderer>();
                    if (renderer == null) continue;
                    var materials = renderer.sharedMaterials;
                    var solid = new List<int>();
                    for (int i = 0; i < Mathf.Min(materials.Length,filter.sharedMesh.subMeshCount); i++)
                        if (VesselSurface.IsSolid(materials[i])) solid.Add(i);
                    if (solid.Count == 0) continue;
                    tank.Geometry.Add(new FrostSurface { Filter = filter, Renderer = renderer, Submeshes = solid.ToArray() });
                    Bounds mesh = filter.sharedMesh.bounds;
                    Matrix4x4 local = part.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                    Vector3 center = local.MultiplyPoint3x4(mesh.center);
                    Vector3 ext = mesh.extents;
                    Vector3 span = new Vector3(
                        Mathf.Abs(local.m00)*ext.x+Mathf.Abs(local.m01)*ext.y+Mathf.Abs(local.m02)*ext.z,
                        Mathf.Abs(local.m10)*ext.x+Mathf.Abs(local.m11)*ext.y+Mathf.Abs(local.m12)*ext.z,
                        Mathf.Abs(local.m20)*ext.x+Mathf.Abs(local.m21)*ext.y+Mathf.Abs(local.m22)*ext.z);
                    if (first) tank.Bounds = new Bounds(center,2*span);
                    else { tank.Bounds.Encapsulate(center-span); tank.Bounds.Encapsulate(center+span); }
                    first = false;
                }
                if (!first) tanks.Add(tank);
            }
        }

        public override void FrameUpdate()
        {
            // Switching to map view only hides the local draw. Do not lose the
            // launch-pad tank bindings or the ignition epoch during a camera cut.
            if (!AnyEffect || !HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready)
            {
                Reset();
                return;
            }
            var craft = FlightGlobals.ActiveVessel;
            if (craft == null || !craft.loaded || craft.isEVA || craft.mainBody == null)
            {
                Reset();
                return;
            }
            bool onPad = craft.situation == Vessel.Situations.PRELAUNCH || craft.Landed;
            if (craft != vessel) Reset();
            if (vessel == null && !onPad) return;
            double time = Planetarium.GetUniversalTime();
            if (time < lastObserved) Reset();
            lastObserved = time;
            if (craft.packed) return;
            float now = Time.unscaledTime;
            if (vessel == null)
            {
                if (!onPad) return;
                vessel = craft;
                lastUpdate = time;
                partCount = craft.parts.Count;
                Collect(craft,true);
                nextScan = now + 4;
            }
            else if (partCount != craft.parts.Count)
            {
                partCount = craft.parts.Count;
                Collect(craft,onPad);
            }
            if (tanks.Count == 0 && onPad && now >= nextScan)
            {
                Collect(craft,true);
                nextScan = now + 4;
            }
            // Only the tank discovery throttle uses wall time. Temperature,
            // condensation, launch detection and ice rendering share game UT.
            if (onPad) groundTime = time;
            if (tanks.Count == 0) { lastUpdate = time; return; }
            if (time - lastUpdate < 0.12) return;
            float elapsed = (float)(time - lastUpdate);
            lastUpdate = time;

            var body = craft.mainBody;
            float humidity = body.ocean && body.atmosphereContainsOxygen ? 0.64f : 0.0f;
            float pressure = Mathf.Clamp01((float)craft.staticPressurekPa / 35);
            bool power = false;
            foreach (ModuleEngines engine in ignition)
                if (engine != null && engine.EngineIgnited && engine.finalThrust > 0.5f)
                {
                    power = true;
                    break;
                }
            if (power && !powered && time - groundTime < 0.9) ignitionTime = time;
            powered = power;
            if (!onPad && time - ignitionTime > 14)
            {
                Reset();
                return;
            }

            if (WindField.Enabled && (vents.Value || ice.Value))
            {
                var assets = PlanetAssetCache.Get(body.bodyName,body.Radius,body.atmosphereDepth);
                Quaternion rotation = body.scaledBody != null ? body.scaledBody.transform.rotation : body.transform.rotation;
                wind = EnvironmentFeature.LocalWind(assets, Matrix4x4.Rotate(rotation), craft.upAxis, time,
                    (float)craft.altitude, (float)craft.radarAltitude, body.ocean && craft.terrainAltitude <= 0);
            }
            else wind = Vector3.zero;

            foreach (var tank in tanks)
            {
                if (tank.Part == null) continue;
                float liquid = Fraction(tank.Part,out _);
                float filling = Mathf.Clamp01((liquid - tank.Previous) / Mathf.Max(0.001f,elapsed) * 20);
                tank.Previous = liquid;
                tank.Liquid = liquid;
                float coldWall = Mathf.InverseLerp(0f,0.65f,liquid) * humidity * pressure;
                if (frost.Value || ice.Value)
                {
                    tank.Front = CryogenicPass.FrostLine(tank.Front,liquid,coldWall,elapsed);
                    if (powered) tank.Front = Mathf.Max(0,tank.Front - elapsed * 0.105f);
                }
                if (vents.Value)
                {
                    float venting = onPad && !power ? Mathf.Clamp01(filling + liquid * 0.87f) * pressure * humidity : 0;
                    tank.Condensation = Mathf.MoveTowards(tank.Condensation,venting,elapsed * 0.63f);
                }
            }
        }

        private static void Geometry(Tank tank, out Vector3 bottom, out Vector3 up, out float height, out float radius)
        {
            Transform tr = tank.Part.transform;
            Bounds bounds = tank.Bounds;
            Vector3 localBottom = bounds.center - Vector3.up * bounds.extents.y;
            bottom = tr.TransformPoint(localBottom);
            up = tr.up;
            height = tr.TransformVector(Vector3.up * bounds.size.y).magnitude;
            radius = Mathf.Min(tr.TransformVector(Vector3.right * bounds.extents.x).magnitude,
                tr.TransformVector(Vector3.forward * bounds.extents.z).magnitude);
        }

        public void AddVents(PlanetView view, CelestialBody body, Vector3 cameraPosition)
        {
            if (!IsRunning || !vents.Value || vessel == null || vessel.packed ||
                vessel.mainBody != body || view.BelowWater) return;
            double distance = (vessel.GetWorldPos3D()-(Vector3d)cameraPosition).sqrMagnitude;
            if (distance > 460*460 || view.TrailNearClipKm > 0.060f &&
                distance < Math.Pow(view.TrailNearClipKm*1000f - 60f,2)) return;
            float phase = (float)((view.Time * 1.7) % (2 * Math.PI));
            int ventCount = Mathf.Clamp(TrailSegments.VentReserve / Mathf.Max(1,tanks.Count),2,8);
            foreach (Tank tank in tanks)
            {
                if (tank.Part == null || tank.Part.vessel != vessel || tank.Condensation < 0.03f) continue;
                Geometry(tank,out var basePosition,out var up,out float height,out float radius);
                Vector3 axis = tank.Vent != null ? tank.Vent.forward : tank.Part.transform.right;
                Vector3 port = tank.Vent != null ? tank.Vent.position : basePosition + up * (0.83f * height) + axis * radius;
                view.FlightTrails = view.FlightTrails ?? new TrailSegments();
                float reach = Mathf.Lerp(2.3f,21,radius/4.5f);
                Vector3 drift = Vector3.ClampMagnitude(wind * 0.24f,4);
                Vector3 Curve(float u) => (port - cameraPosition + axis * reach*u + drift * (2.1f*u*u)
                    - up * (radius * 1.1f * u*u + 0.12f * Mathf.Sin(phase+u*8.2f))) * 0.001f;
                for (int segment = 0; segment < ventCount; segment++)
                {
                    float a = segment/(float)ventCount, b = (segment+1f)/ventCount;
                    float width = Mathf.Clamp(0.125f*radius,0.06f,0.7f) * 0.001f;
                    view.FlightTrails.Add(Curve(a),Curve(b),width*(1+3.4f*a),width*(1+3.4f*b),
                        2.8f*tank.Condensation*(1-a*a),true,a*5.5f,radius);
                }
            }
        }

        public override bool AcceptsCamera(CameraKind kind) => kind == CameraKind.Local;

        public override void Render(RenderContext rc)
        {
            if (vessel == null || vessel.packed || vessel != FlightGlobals.ActiveVessel || ReAtmoScene.MapActive ||
                rc.Camera != ReAtmoScene.LocalCamera || material == null || (!frost.Value && !ice.Value)) return;
            var camera = rc.Camera;
            Vector3 eye = camera.transform.position;
            Vector3d offset = vessel.GetWorldPos3D() - (Vector3d)eye;
            if (offset.sqrMagnitude > 360*360 || Vector3.Dot(camera.transform.forward, offset) < -40) return;
            var star = Sun.Instance?.sun;
            Vector3 sun = star == null ? Vector3.up : (Vector3)(star.position - vessel.GetWorldPos3D()).normalized;
            float age = (float)(rc.Frame.UniversalTime - ignitionTime);
            float quality = FeatureRegistry.Get<AtmosphereFeature>()?.BuildSettings(camera).WorkScale ?? 1;
            CommandBuffer draw = null;
            foreach (Tank tank in tanks)
            {
                if (tank.Part == null || tank.Part.vessel != vessel || tank.Front <= 0.02f) continue;
                Geometry(tank,out Vector3 bottom,out Vector3 up,out float height,out float radius);
                if (frost.Value)
                {
                    foreach (FrostSurface surface in tank.Geometry)
                    {
                        MeshFilter filter = surface.Filter;
                        if (filter == null || !filter.gameObject.activeInHierarchy || filter.sharedMesh == null ||
                            surface.Renderer == null || !surface.Renderer.enabled ||
                            surface.Renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly ||
                            (camera.cullingMask & (1 << filter.gameObject.layer)) == 0) continue;
                        draw = draw ?? rc.DrawBuffer(InjectionPoint.VesselCoating);
                        foreach (int submesh in surface.Submeshes)
                            if (submesh < filter.sharedMesh.subMeshCount)
                                CryogenicPass.Frost(draw,material,props,filter.sharedMesh,filter.transform.localToWorldMatrix,submesh,
                                    bottom,up,height,tank.Front,0.86f,sun);
                    }
                }
                if (ice.Value && age >= 0 && age < 6.2f && offset.sqrMagnitude < 175*175)
                {
                    draw = draw ?? rc.DrawBuffer(InjectionPoint.VesselCoating);
                    CryogenicPass.Ice(draw,material,props,bottom,up,tank.Part.transform.right,wind,radius,height,age,
                        Mathf.Clamp01(tank.Liquid),sun,quality,(float)vessel.mainBody.GeeASL * 9.81f);
                }
            }
        }
    }
}
