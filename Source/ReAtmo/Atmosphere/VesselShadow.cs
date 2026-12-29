using System.Collections.Generic;
using ReAtmo.RenderCore;
using ReAtmo.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Atmosphere
{
    // A close-up map of the active vessel alone. Use current draw transforms
    // even for a single mesh so the wing can shade its own fuselage.
    internal sealed class VesselShadow
    {
        static readonly int Origin = Shader.PropertyToID("_RVS_Origin");
        static readonly int SunVector = Shader.PropertyToID("_RVS_Sun");
        static readonly int Right = Shader.PropertyToID("_RVS_Right");
        static readonly int Up = Shader.PropertyToID("_RVS_Up");
        static readonly int Depth = Shader.PropertyToID("_RVS_Depth");

        struct Surface
        {
            internal Renderer Renderer;
            internal int Slot;
        }

        readonly List<Surface> surfaces = new List<Surface>();
        readonly List<Surface> active = new List<Surface>();
        readonly HashSet<Renderer> seen = new HashSet<Renderer>();
        readonly List<Material> materials = new List<Material>();
        readonly Plane[] planes = new Plane[6];
        Material shader;
        Vessel owner;
        int parts;
        float refresh;

        internal void Create() => shader = ShaderLibrary.CreateMaterial("ReAtmo/Lighting/VesselShadow");

        internal void Clear()
        {
            owner = null;
            surfaces.Clear();
            active.Clear();
            seen.Clear();
            materials.Clear();
        }

        internal void Release()
        {
            Clear();
            if (shader != null) Object.Destroy(shader);
            shader = null;
        }

        void Scan(Vessel vessel)
        {
            Clear();
            owner = vessel;
            parts = vessel.parts.Count;
            refresh = Time.unscaledTime + 2;
            foreach (Part part in vessel.parts)
            {
                if (part == null) continue;
                foreach (Renderer renderer in part.FindModelComponents<Renderer>())
                {
                    if (renderer == null || !seen.Add(renderer)) continue;
                    Mesh mesh;
                    if (renderer is SkinnedMeshRenderer skin) mesh = skin.sharedMesh;
                    else if (renderer is MeshRenderer)
                    {
                        var filter = renderer.GetComponent<MeshFilter>();
                        mesh = filter == null ? null : filter.sharedMesh;
                    }
                    else continue;
                    if (mesh == null) continue;
                    renderer.GetSharedMaterials(materials);
                    int count = Mathf.Min(materials.Count, mesh.subMeshCount);
                    for (int i = 0; i < count; ++i)
                    {
                        var m = materials[i];
                        // A replacement depth shader cannot evaluate alpha masks.
                        if (!VesselSurface.IsSolid(m)) continue;
                        surfaces.Add(new Surface { Renderer = renderer, Slot = i });
                    }
                }
            }
            materials.Clear();
            seen.Clear();
        }

        internal void Draw(RenderContext rc, int budget)
        {
            if (rc.Kind != CameraKind.Local || rc.Camera != ReAtmoScene.LocalCamera ||
                !HighLogic.LoadedSceneIsFlight || ReAtmoScene.MapActive || ReAtmoScene.View.InCabin ||
                !rc.Frame.HasSun || shader == null || !shader.shader.isSupported ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RFloat)) return;

            var vessel = FlightGlobals.ActiveVessel;
            var sun = Sun.Instance;
            if (vessel == null || !vessel.loaded || vessel.packed || vessel.isEVA ||
                sun == null || sun.sun == null || vessel.mainBody == null || vessel.mainBody == sun.sun) return;
            var light = sun.sunLight;
            if (light == null || !light.isActiveAndEnabled || light.intensity <= 0.001f) return;
            var origin = vessel.GetWorldPos3D();
            Vector3d radial = origin - vessel.mainBody.position;
            Vector3d toSun = sun.sun.position - origin;
            double distance = toSun.magnitude;
            if (distance < 1 || radial.sqrMagnitude < 1) return;
            float daylight = SunFlarePass.LocalSunlight(radial.magnitude, vessel.mainBody.Radius,
                Vector3d.Dot(radial.normalized, toSun) / distance, sun.sun.Radius / distance);
            if (daylight < 0.001f) return;

            var camera = rc.Camera;
            if (owner != vessel || parts != vessel.parts.Count || Time.unscaledTime >= refresh) Scan(vessel);
            int mask = camera.cullingMask & light.cullingMask;
            active.Clear();
            Bounds box = default;
            foreach (var surface in surfaces)
            {
                var r = surface.Renderer;
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy ||
                    r.shadowCastingMode == ShadowCastingMode.ShadowsOnly || (mask & (1 << r.gameObject.layer)) == 0) continue;
                Bounds bounds = r.bounds;
                if (!(bounds.extents.sqrMagnitude > 1e-7f && bounds.extents.sqrMagnitude < 1000000f)) continue;
                if (active.Count == 0) box = bounds;
                else box.Encapsulate(bounds);
                active.Add(surface);
            }
            if (active.Count == 0) return;
            GeometryUtility.CalculateFrustumPlanes(camera, planes);
            if (!GeometryUtility.TestPlanesAABB(planes, box)) return;

            float radius = box.extents.magnitude;
            float range = (camera.transform.position - box.center).magnitude;
            float pixels = radius * camera.pixelHeight * Mathf.Abs(camera.projectionMatrix.m11) / Mathf.Max(range, .01f);
            float visibility = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(30, 92, pixels));
            if (!(visibility > 0)) return;
            int size = pixels < 240 || budget < 70 ? 512 : 1024;
            Vector3 axis = rc.Frame.SunDirection.normalized;
            Vector3 right = Vector3.Cross(Mathf.Abs(axis.y) < .95f ? Vector3.up : Vector3.right, axis).normalized;
            Vector3 up = Vector3.Cross(axis, right);
            float span = Mathf.Max(.5f, 2.04f * radius);
            // Keep ambient fill in shadow. The stock sun may already capture
            // some of this silhouette, especially in the closest cascade.
            float stock = 0;
            if (light.shadows != LightShadows.None && QualitySettings.shadows != ShadowQuality.Disable)
                stock = light.shadowStrength * Mathf.Clamp01((QualitySettings.shadowDistance - range) / Mathf.Max(1, radius));
            float gain = Mathf.Lerp(.42f, .20f, stock);
            if (QualitySettings.activeColorSpace == ColorSpace.Linear) gain = 1 - (1 - gain) * (1 - gain);
            gain *= visibility * Mathf.Min(daylight, Mathf.Clamp01(light.intensity));

            // A separate command buffer lets Unity restore the precise colour,
            // depth and viewport of this camera, including intermediate targets.
            var cb = rc.DrawBuffer(InjectionPoint.VesselDepth);
            cb.GetTemporaryRT(Depth, size, size, 24, FilterMode.Point, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);
            cb.SetRenderTarget(Depth);
            cb.ClearRenderTarget(true, true, Color.white);
            cb.SetGlobalVector(Origin, new Vector4(box.center.x, box.center.y, box.center.z, 1 / span));
            cb.SetGlobalVector(SunVector, new Vector4(axis.x, axis.y, axis.z, gain));
            cb.SetGlobalVector(Right, new Vector4(right.x, right.y, right.z, 1f / size));
            cb.SetGlobalVector(Up, up);
            foreach (var s in active) cb.DrawRenderer(s.Renderer, shader, s.Slot, 0);
            // Inherit the original camera attachments. Never select a new
            // scene target, clear scene depth or draw over composited weather.
            cb = rc.DrawBuffer(InjectionPoint.VesselLighting);
            foreach (var s in active) cb.DrawRenderer(s.Renderer, shader, s.Slot, 1);
            cb.ReleaseTemporaryRT(Depth);
        }
    }
}
