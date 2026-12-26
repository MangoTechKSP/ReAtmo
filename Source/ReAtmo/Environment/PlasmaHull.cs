using UnityEngine;
using ReAtmo.RenderCore;
using System.Collections.Generic;

namespace ReAtmo
{
    // Cache in the control frame, never in camera or floating-origin coordinates.
    internal sealed class PlasmaHull
    {
        Vessel vessel;
        Transform reference;
        int partCount;
        float nextFit;
        bool valid;
        Bounds bounds;
        readonly System.Collections.Generic.List<Transform> canopies = new System.Collections.Generic.List<Transform>(2);
        struct HullBox
        {
            public Vector3 Center, X, Y, Z;
            public bool Wing;
        }
        // The bounding boxes are still useful for area, sparks and fallback.
        // Only the first opaque intersection along each stream emits a bow.
        public readonly List<EntrySurface> Surfaces = new List<EntrySurface>(64);
        readonly List<Material> materials = new List<Material>(8);
        bool haveSurfaces;
        const int Points = 16;
        const int Normals = Points * 2;
        readonly System.Collections.Generic.List<HullBox> boxes = new System.Collections.Generic.List<HullBox>(64);
        readonly Vector4[] outline = new Vector4[Normals];
        readonly float[] supports = new float[Normals];
        readonly Vector4[] contacts = new Vector4[Points];
        static readonly Vector2[] circle = Circle();
        Vector3 lastWind;
        bool lastWings, profileReady;
        float area, blunt;

        static Vector2[] Circle()
        {
            var directions = new Vector2[Normals];
            for (int j = 0; j < Normals; j++)
            {
                float angle = (2 * Mathf.PI / Normals) * j;
                directions[j] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            }
            return directions;
        }

        bool IsCanopy(Transform model)
        {
            for (int i = 0; i < canopies.Count; i++)
                if (model.IsChildOf(canopies[i])) return true;
            return false;
        }

        internal void Clear()
        {
            canopies.Clear();
            boxes.Clear();
            Surfaces.Clear();
            haveSurfaces = false;
            profileReady = false;
            vessel = null;
            reference = null;
            valid = false;
            nextFit = 0;
        }

        internal bool TryFit(Vessel craft, out Vector3 worldCenter, out Vector3 halfSize, bool needSurfaces)
        {
            if (craft == null || craft.ReferenceTransform == null)
            {
                Clear();
                worldCenter = halfSize = Vector3.zero;
                return false;
            }
            Transform frame = craft.ReferenceTransform;
            float now = Time.realtimeSinceStartup;
            if (craft != vessel || frame != reference || partCount != craft.parts.Count || (needSurfaces && !haveSurfaces) ||
                (now >= nextFit && Time.timeScale > 0))
            {
                vessel = craft;
                reference = frame;
                partCount = craft.parts.Count;
                nextFit = now + 0.75f;
                valid = false;
                profileReady = false;
                boxes.Clear();
                Surfaces.Clear();
                haveSurfaces = needSurfaces;
                canopies.Clear();
                bounds = default;
                Quaternion inverse = Quaternion.Inverse(frame.rotation);
                foreach (Part part in craft.parts)
                {
                    if (part == null) continue;
                    // The canopy trails the capsule. Keep its housing but exclude
                    // the fabric and suspension lines from the rigid hull.
                    var modules = part.Modules;
                    bool wing = false;
                    for (int i = 0; i < modules.Count; i++)
                    {
                        var module = modules[i];
                        if (module == null) continue;
                        if (module is ModuleLiftingSurface || module.moduleName == "FARWingAerodynamicModel" ||
                            module.moduleName == "FARControllableSurface") wing = true;
                        var chute = module as ModuleParachute;
                        if (chute == null || string.IsNullOrEmpty(chute.canopyName) ||
                            (chute.deploymentState != ModuleParachute.deploymentStates.SEMIDEPLOYED &&
                             chute.deploymentState != ModuleParachute.deploymentStates.DEPLOYED)) continue;
                        Transform canopy = part.FindModelTransform(chute.canopyName);
                        if (canopy != null) canopies.Add(canopy);
                    }
                    foreach (MeshFilter filter in part.FindModelComponents<MeshFilter>())
                    {
                        if (filter == null || !filter.gameObject.activeInHierarchy || filter.sharedMesh == null) continue;
                        MeshRenderer renderer = filter.GetComponent<MeshRenderer>();
                        if (renderer == null || !renderer.enabled || renderer.sharedMaterial == null ||
                            renderer.sharedMaterial.renderQueue > 2500) continue;

                        Bounds mesh = filter.sharedMesh.bounds;
                        Transform model = filter.transform;
                        if (IsCanopy(model)) continue;
                        Vector3 center = inverse * (model.TransformPoint(mesh.center) - frame.position);
                        Vector3 ext = mesh.extents;
                        Vector3 x = inverse * model.TransformVector(Vector3.right * ext.x);
                        Vector3 y = inverse * model.TransformVector(Vector3.up * ext.y);
                        Vector3 z = inverse * model.TransformVector(Vector3.forward * ext.z);
                        Vector3 span = Abs(x) + Abs(y) + Abs(z);
                        // Reject invalid bounds and oversized effect meshes.
                        if (!(center.sqrMagnitude < 250f*250f && span.sqrMagnitude < 125f*125f &&
                              span.sqrMagnitude > 1e-8f)) continue;
                        if (!part.ShieldedFromAirstream)
                        {
                            boxes.Add(new HullBox { Center = center, X = x, Y = y, Z = z, Wing = wing });
                            if (needSurfaces)
                            {
                                renderer.GetSharedMaterials(materials);
                                int count = Mathf.Min(materials.Count, filter.sharedMesh.subMeshCount);
                                for (int sub = 0; sub < count; sub++)
                                    if (materials[sub] != null && materials[sub].renderQueue <= 2500 &&
                                        filter.sharedMesh.GetTopology(sub) == MeshTopology.Triangles)
                                        Surfaces.Add(new EntrySurface(filter, sub, wing));
                                materials.Clear();
                            }
                        }
                        if (!valid) bounds = new Bounds(center, 2f * span);
                        else
                        {
                            bounds.Encapsulate(center - span);
                            bounds.Encapsulate(center + span);
                        }
                        valid = true;
                    }
                    canopies.Clear();
                }
                // Prefer large surfaces over small fittings on highly detailed craft.
                if (Surfaces.Count > 128) Surfaces.Sort(BySize);
            }
            worldCenter = frame.position + frame.rotation * bounds.center;
            halfSize = bounds.extents;
            return valid;
        }

        static int BySize(EntrySurface a, EntrySurface b) =>
            b.Renderer.bounds.size.sqrMagnitude.CompareTo(a.Renderer.bounds.size.sqrMagnitude);

        // The first radial direction is projected starboard. The second basis
        // axis completes a right-handed frame with the upstream direction.
        // Output offsets are in world axes, relative to the TryFit centre, in km.
        internal int Profile(Vector3 worldWind, Vector4[] output, bool includeWings, out float areaM2, out float bluntness)
        {
            areaM2 = bluntness = 0;
            float speed2 = worldWind.sqrMagnitude;
            if (!valid || reference == null || boxes.Count == 0 || output == null || output.Length < Points ||
                !(speed2 > 1e-10f && speed2 < float.PositiveInfinity)) return 0;
            Quaternion rotation = reference.rotation;
            Vector3 wind = Quaternion.Inverse(rotation) * (worldWind / Mathf.Sqrt(speed2));
            if (!(wind.sqrMagnitude > 0.99f && wind.sqrMagnitude < 1.01f)) return 0;
            // Multiple cameras, translations and pure changes in world attitude
            // can reuse the same body-relative silhouette.
            if (!profileReady || lastWings != includeWings || (lastWind - wind).sqrMagnitude > 1e-8f)
            {
                profileReady = Project(wind, includeWings);
                if (!profileReady) return 0;
                lastWind = wind;
                lastWings = includeWings;
            }
            for (int j = 0; j < Points; j++)
            {
                Vector4 p = contacts[j];
                Vector3 q = rotation * (Vector3)p;
                output[j] = new Vector4(q.x, q.y, q.z, p.w);
            }
            areaM2 = area;
            bluntness = blunt;
            return Points;
        }

        static Vector3 Axes(Vector3 v, Vector3 x, Vector3 y, Vector3 w) =>
            new Vector3(Vector3.Dot(v, x), Vector3.Dot(v, y), Vector3.Dot(v, w));

        // Support of a rounded oriented box. The ellipsoid term smooths
        // cylindrical stacks, while thin lifting surfaces retain their edges.
        // On a face parallel to the flow prefer the upstream contact.
        static float Weight(float projection, float axial, float box, float ellipse)
        {
            float side = projection == 0 ? Mathf.Sign(axial) : Mathf.Sign(projection);
            return box * side + ellipse * projection;
        }

        // Close to axial flow, a tiny change of attitude would otherwise
        // swap the contact from one end of a long tank to the other.
        // Bias depth only. Keep the orthographic footprint unchanged.
        static float Depth(float projection, float axial, float weight, float box)
        {
            float z = axial * weight;
            if (z >= 0 || Mathf.Abs(projection) >= 0.025f * Mathf.Abs(axial)) return z;
            float t = Mathf.Abs(projection / axial) * 40f;
            return Mathf.Lerp(box * Mathf.Abs(axial), z, t*t*(3f-2f*t));
        }

        bool Project(Vector3 w, bool includeWings)
        {
            Vector3 x = Vector3.ProjectOnPlane(Vector3.right, w);
            if (x.sqrMagnitude < 1e-4f) x = Vector3.ProjectOnPlane(Vector3.forward, w);
            x.Normalize();
            Vector3 y = Vector3.Cross(w, x);
            for (int j = 0; j < Normals; j++) supports[j] = float.NegativeInfinity;
            float front = float.NegativeInfinity, rear = float.PositiveInfinity;
            for (int i = 0; i < boxes.Count; i++)
            {
                HullBox b = boxes[i];
                if (b.Wing && !includeWings) continue;
                Vector3 c = Axes(b.Center - bounds.center, x, y, w);
                Vector3 u = Axes(b.X, x, y, w), v = Axes(b.Y, x, y, w), t = Axes(b.Z, x, y, w);
                float depth = Mathf.Abs(u.z) + Mathf.Abs(v.z) + Mathf.Abs(t.z);
                front = Mathf.Max(front, c.z + depth);
                rear = Mathf.Min(rear, c.z - depth);
                float box = b.Wing ? 0.86f : 0.36f;
                for (int k = 0; k < Normals; k++)
                {
                    Vector2 d = circle[k];
                    float a = d.x * u.x + d.y * u.y;
                    float e = d.x * v.x + d.y * v.y;
                    float f = d.x * t.x + d.y * t.y;
                    float r = Mathf.Sqrt(a*a + e*e + f*f);
                    float h = d.x*c.x + d.y*c.y + box * (Mathf.Abs(a) + Mathf.Abs(e) + Mathf.Abs(f)) + (1-box) * r;
                    if (h < supports[k] - 1e-5f) continue;
                    float ellipse = (1-box) / Mathf.Max(1e-6f, r);
                    float du = Weight(a, u.z, box, ellipse), dv = Weight(e, v.z, box, ellipse);
                    float dt = Weight(f, t.z, box, ellipse);
                    Vector3 p = c + u * du + v * dv + t * dt;
                    p.z = c.z + Depth(a, u.z, du, box) + Depth(e, v.z, dv, box) + Depth(f, t.z, dt, box);
                    if (h <= supports[k] + 1e-5f && p.z <= outline[k].z) continue;
                    supports[k] = h;
                    outline[k] = new Vector4(p.x, p.y, p.z, b.Wing ? 1f : 0f);
                }
            }
            if (!(front >= rear)) return false;

            // Support normals and polar angles differ for a swept wing.
            // Intersect the ordered outline with equally spaced radial rays.
            Vector2 anchor = Vector2.zero;
            bool centred = true;
            float twiceArea = 0;
            for (int j = 0; j < Normals; j++)
            {
                Vector4 a = outline[j], b = outline[(j+1) % Normals];
                float cross = a.x*b.y - a.y*b.x;
                twiceArea += cross;
                if (cross < 0) centred = false;
                anchor += new Vector2(a.x, a.y);
            }
            if (!(twiceArea > 1e-6f && twiceArea < float.PositiveInfinity)) return false;
            // After dropping asymmetric wings the original centre may be
            // outside the remaining polygon. Keep offsets about TryFit.
            anchor = centred ? Vector2.zero : anchor / Normals;
            for (int j = 0; j < Points; j++)
            {
                Vector2 d = circle[2*j];
                float best = -1f;
                Vector4 hit = default;
                for (int k = 0; k < Normals; k++)
                {
                    Vector4 a = outline[k], b = outline[(k+1) % Normals];
                    float ca = d.x*(a.y-anchor.y) - d.y*(a.x-anchor.x);
                    float cb = d.x*(b.y-anchor.y) - d.y*(b.x-anchor.x);
                    if (ca > 0 || cb < 0 || cb-ca < 1e-8f) continue;
                    Vector4 p = Vector4.Lerp(a, b, -ca / (cb-ca));
                    float radius = d.x*(p.x-anchor.x) + d.y*(p.y-anchor.y);
                    if (radius > best) { best = radius; hit = p; }
                }
                if (!(best >= 0)) return false;
                Vector3 q = (x*hit.x + y*hit.y + w*hit.z) * 0.001f;
                contacts[j] = new Vector4(q.x, q.y, q.z, hit.w);
            }
            area = 0.5f * twiceArea;
            blunt = Mathf.Clamp01(2 * Mathf.Sqrt(area / Mathf.PI) / Mathf.Max(0.001f, front - rear));
            return true;
        }

        static Vector3 Abs(Vector3 value)
        {
            return new Vector3(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));
        }
    }
}
