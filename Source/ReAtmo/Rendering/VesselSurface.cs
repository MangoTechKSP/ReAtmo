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
            if (point == InjectionPoint.AfterOpaque) return InjectionPoint.VesselLighting;
            if (point == InjectionPoint.VesselLighting) return InjectionPoint.VesselDepth;
            return null;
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
