using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Rendering
{
    // A replacement pass cannot reproduce clipping, custom blends or
    // overlay depth rules. Keep those slots under the source shader.
    internal static class VesselSurface
    {
        internal static InjectionPoint? Predecessor(CameraKind kind, InjectionPoint point)
        {
            if (kind != CameraKind.Local) return null;
            if (point == InjectionPoint.AfterOpaque) return InjectionPoint.VesselCoating;
            if (point == InjectionPoint.VesselCoating) return InjectionPoint.VesselLighting;
            if (point == InjectionPoint.VesselLighting) return InjectionPoint.VesselDepth;
            return null;
        }

        // Jet.Glass is kept separate from the ReVehicles paint atlas.
        // This is only queried on the identified walkthrough model.
        internal static bool IsWindow(Color32 paint) =>
            paint.r == 0x17 && paint.g == 0x32 && paint.b == 0x47 && paint.a == 255;

        // The first slot can be glass even if the rest is a solid hull.
        internal static int FirstSolid(MeshRenderer renderer, Mesh mesh, System.Collections.Generic.List<Material> slots)
        {
            if (!renderer || !renderer.enabled || renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                return -1;
            renderer.GetSharedMaterials(slots);
            int count = Mathf.Min(slots.Count, mesh.subMeshCount);
            for (int i = 0; i < count; i++)
                if (IsSolid(slots[i]) && mesh.GetTopology(i) == MeshTopology.Triangles) return i;
            return -1;
        }

        internal static bool IsSolid(Material material)
        {
            if (material == null || material.shader == null) return false;
            return IsSolid(material.renderQueue, material.GetTag("RenderType", false, ""),
                !material.HasProperty("_ZWrite") || material.GetFloat("_ZWrite") != 0,
                material.HasProperty("_ZTest") ? (int)material.GetFloat("_ZTest") : (int)CompareFunction.LessEqual,
                material.HasProperty("_DstBlend") && material.GetFloat("_DstBlend") != 0,
                material.IsKeywordEnabled("_ALPHATEST_ON") || material.IsKeywordEnabled("_ALPHABLEND_ON") ||
                material.IsKeywordEnabled("_ALPHAPREMULTIPLY_ON"));
        }

        internal static bool IsSolid(int queue, string tag, bool writesDepth, int test, bool blended, bool alpha)
        {
            return queue > (int)RenderQueue.Background && queue < (int)RenderQueue.AlphaTest &&
                writesDepth && !blended && !alpha && tag != "Transparent" && tag != "TransparentCutout" &&
                (test == (int)CompareFunction.LessEqual || test == (int)CompareFunction.Less);
        }
    }
}
