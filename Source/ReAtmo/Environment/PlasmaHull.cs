using UnityEngine;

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

        internal void Clear()
        {
            vessel = null;
            reference = null;
            valid = false;
            nextFit = 0;
        }

        internal bool TryFit(Vessel craft, out Vector3 worldCenter, out Vector3 halfSize)
        {
            Transform frame = craft.ReferenceTransform;
            float now = Time.realtimeSinceStartup;
            if (craft != vessel || frame != reference || partCount != craft.parts.Count || now >= nextFit)
            {
                vessel = craft;
                reference = frame;
                partCount = craft.parts.Count;
                nextFit = now + 0.75f;
                valid = false;
                Quaternion inverse = Quaternion.Inverse(frame.rotation);
                foreach (Part part in craft.parts)
                {
                    if (part == null) continue;
                    foreach (MeshFilter filter in part.FindModelComponents<MeshFilter>())
                    {
                        if (filter == null || !filter.gameObject.activeInHierarchy || filter.sharedMesh == null) continue;
                        MeshRenderer renderer = filter.GetComponent<MeshRenderer>();
                        if (renderer == null || !renderer.enabled || renderer.sharedMaterial == null ||
                            renderer.sharedMaterial.renderQueue > 2500) continue;

                        Bounds mesh = filter.sharedMesh.bounds;
                        Transform model = filter.transform;
                        Vector3 center = inverse * (model.TransformPoint(mesh.center) - frame.position);
                        Vector3 ext = mesh.extents;
                        Vector3 span = Abs(inverse * model.TransformVector(Vector3.right * ext.x))
                                     + Abs(inverse * model.TransformVector(Vector3.up * ext.y))
                                     + Abs(inverse * model.TransformVector(Vector3.forward * ext.z));
                        // Reject invalid bounds and oversized effect meshes.
                        if (!(center.sqrMagnitude < 250f*250f && span.sqrMagnitude < 125f*125f &&
                              span.sqrMagnitude > 1e-8f)) continue;
                        if (!valid) bounds = new Bounds(center, 2f * span);
                        else
                        {
                            bounds.Encapsulate(center - span);
                            bounds.Encapsulate(center + span);
                        }
                        valid = true;
                    }
                }
            }
            worldCenter = frame.position + frame.rotation * bounds.center;
            halfSize = bounds.extents;
            return valid;
        }

        static Vector3 Abs(Vector3 value)
        {
            return new Vector3(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));
        }
    }
}
