using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    // One lottery per dark-to-bright transition. Entering flight, loading
    // a save or skipping a stretch of orbit establishes a new baseline.
    internal struct AuroraCrossing
    {
        bool sampled, inside;
        double last, cooldown;

        internal bool Enter(double time, float flux, System.Random random)
        {
            if (!sampled || time < last || time-last > 2)
            {
                if (time < last) cooldown = 0;
                sampled = true;
                inside = flux > 0.045f;
                last = time;
                return false;
            }
            last = time;
            if (flux <= 0.045f) inside = false;
            if (inside || flux < 0.18f) return false;
            inside = true;
            if (time < cooldown || random.NextDouble() >= 0.12) return false;
            cooldown = time + 20;
            return true;
        }
    }

    // A short surface path in one rigid part's space. No scene objects,
    // per-frame mesh creation or changes to the collider are needed.
    internal sealed class AuroraArc
    {
        const int Segments = 12;
        readonly Vector3[] local = new Vector3[Segments+1];
        readonly Vector4[] eye = new Vector4[Segments+1];
        readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        Collider surface;
        float core;

        internal void Clear() => surface = null;

        internal bool Fit(Collider candidate, Vector3 camera, System.Random random)
        {
            Clear();
            if (candidate == null || !candidate.enabled || candidate.isTrigger ||
                !candidate.gameObject.activeInHierarchy) return false;
            Bounds bounds = candidate.bounds;
            Vector3 aim = bounds.center-camera;
            float distance = aim.magnitude;
            if (distance < 0.2f || distance > 300 || bounds.extents.sqrMagnitude < 0.01f ||
                !candidate.Raycast(new Ray(camera,aim.normalized),out RaycastHit hit,distance+1)) return false;
            Vector3 normal = hit.normal;
            Vector3 basis = Mathf.Abs(normal.y)<0.85f ? Vector3.up : Vector3.right;
            Vector3 tangent = Quaternion.AngleAxis(180f*(float)random.NextDouble(),normal) *
                Vector3.Cross(normal,basis).normalized;
            Vector3 side = Vector3.Cross(normal,tangent);
            Vector3 centre = hit.point;
            float length = Mathf.Clamp(bounds.extents.magnitude*0.7f,0.15f,2.2f);
            Transform frame = candidate.transform;
            for (int attempt=0; attempt<3; attempt++, length*=0.56f)
            {
                if (length < 0.10f) break;
                float lift = Mathf.Clamp(length*0.022f,0.006f,0.032f);
                Vector3 previous = centre;
                for (int i=0; i<=Segments; i++)
                {
                    float u = (float)i/Segments;
                    float jitter = ((float)random.NextDouble()-0.5f)*0.115f;
                    Vector3 start = centre + length*((u-0.5f)*tangent + jitter*side + 0.25f*normal);
                    if (!candidate.Raycast(new Ray(start,-normal),out hit,0.46f*length) ||
                        Vector3.Dot(hit.normal,normal)<0.48f ||
                        (i>0 && (hit.point-previous).sqrMagnitude>0.04f*length*length)) break;
                    previous = hit.point;
                    local[i] = frame.InverseTransformPoint(hit.point + hit.normal*lift);
                    if (i==Segments)
                    {
                        core = Mathf.Clamp(length*0.007f,0.0015f,0.012f);
                        surface = candidate;
                        return true;
                    }
                }
            }
            return false;
        }

        internal void Draw(CommandBuffer cb, Material material, Camera camera, PlanetView view, float gain)
        {
            if (surface==null || !surface.enabled || !surface.gameObject.activeInHierarchy || gain<=0 ||
                material==null || material.passCount<2 || !material.shader.isSupported || !view.UseDepth) return;
            Matrix4x4 toEye = camera.worldToCameraMatrix;
            Transform frame = surface.transform;
            for (int i=0; i<=Segments; i++)
                eye[i] = toEye.MultiplyPoint3x4(frame.TransformPoint(local[i]));
            properties.SetVectorArray(ShaderIds.AA_Eye,eye);
            properties.SetVector(ShaderIds.AA_Params,new Vector4(core,gain,
                view.TrailNearClipKm*1000f,view.TrailFarClipKm*1000f));
            cb.DrawProcedural(Matrix4x4.identity,material,1,MeshTopology.Triangles,6*Segments,1,properties);
        }
    }
}
