using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Rendering
{
    // Cache material slots together. Bounds, layers and visibility belong to
    // the renderer and can be shared across all its submeshes.
    internal sealed class VesselGeometry
    {
        struct Group
        {
            internal Renderer Renderer;
            internal Part Part;
            internal int Start, End;
        }

        readonly List<Group> groups = new List<Group>();
        readonly List<int> slots = new List<int>();
        readonly List<Renderer> renderers = new List<Renderer>();
        readonly List<Material> materials = new List<Material>();
        readonly HashSet<Renderer> seen = new HashSet<Renderer>();
        readonly List<Group> casters = new List<Group>();
        readonly List<Group> receivers = new List<Group>();
        readonly Plane[] planes = new Plane[6];

        internal bool HasPanes { get; private set; }

        internal void Clear()
        {
            groups.Clear();
            slots.Clear();
            casters.Clear();
            receivers.Clear();
            HasPanes = false;
        }

        internal void Scan(Vessel vessel, Transform cabinRoot = null)
        {
            Clear();
            if (cabinRoot != null)
            {
                cabinRoot.GetComponentsInChildren(true, renderers);
                Collect(null, true);
            }
            else
            {
                foreach (Part part in vessel.parts)
                {
                    if (part == null) continue;
                    var model = part.transform.Find("model");
                    if (model != null)
                        model.GetComponentsInChildren(true, renderers);
                    else
                        renderers.AddRange(part.FindModelComponents<Renderer>());
                    Collect(part, false);
                }
            }
            materials.Clear();
            seen.Clear();
        }

        void Collect(Part part, bool cabin)
        {
            foreach (var renderer in renderers)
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
                int start = slots.Count;
                for (int i = 0; i < count; ++i)
                {
                    var m = materials[i];
                    if (!VesselSurface.IsSolid(m)) continue;
                    // ReVehicles builds one-sided, opaque exterior glazing as
                    // a dedicated unbatched paint. It is invisible from inside.
                    if (cabin && m.HasProperty("_Color") && VesselSurface.IsWindow(m.GetColor("_Color")))
                    {
                        slots.Add(~i);
                        HasPanes = true;
                    }
                    else slots.Add(i);
                }
                if (start < slots.Count)
                    groups.Add(new Group { Renderer = renderer, Part = part, Start = start, End = slots.Count });
            }
            renderers.Clear();
        }

        internal bool Select(Camera camera, Vessel vessel, int mask, out Bounds box,
            Vector3 centre = default, Vector3 right = default, Vector3 up = default)
        {
            casters.Clear();
            receivers.Clear();
            box = default;
            bool cabin = vessel == null;
            GeometryUtility.CalculateFrustumPlanes(camera, planes);
            foreach (var group in groups)
            {
                var r = group.Renderer;
                if (r == null || !r.enabled || (!cabin && (group.Part == null || group.Part.vessel != vessel))) continue;
                var obj = r.gameObject;
                if (!obj.activeInHierarchy || (mask & (1 << obj.layer)) == 0) continue;
                Bounds b = r.bounds;
                float sq = b.extents.sqrMagnitude;
                if (!(sq > 1e-7f && sq < 1000000f)) continue;
                if (cabin && (Outside(b, centre, right) || Outside(b, centre, up))) continue;
                if (casters.Count == 0) box = b;
                else if (!cabin) box.Encapsulate(b);
                casters.Add(group);
                if (r.shadowCastingMode != ShadowCastingMode.ShadowsOnly && GeometryUtility.TestPlanesAABB(planes, b))
                    receivers.Add(group);
            }
            return receivers.Count != 0;
        }

        // The axes are scaled by inverse map span. A hidden wing outside
        // the camera frustum may still cast into this light-space rectangle.
        static bool Outside(Bounds b, Vector3 centre, Vector3 axis)
        {
            Vector3 e = b.extents;
            return Mathf.Abs(Vector3.Dot(b.center - centre, axis)) >
                .5f + Mathf.Abs(axis.x)*e.x + Mathf.Abs(axis.y)*e.y + Mathf.Abs(axis.z)*e.z;
        }

        internal void Draw(CommandBuffer cb, Material shader, int pass, bool receive = false, bool panes = false)
        {
            foreach (var g in receive ? receivers : casters)
                for (int i = g.Start; i < g.End; ++i)
                {
                    int slot = slots[i];
                    if ((slot < 0) == panes) cb.DrawRenderer(g.Renderer, shader, panes ? ~slot : slot, pass);
                }
        }
    }
}
