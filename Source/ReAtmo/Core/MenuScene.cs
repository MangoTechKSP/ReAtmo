using System.Collections.Generic;
#if DEBUG
using System.Text;
#endif
using ReAtmo.Config;
using ReAtmo.Rendering;
using UnityEngine;

namespace ReAtmo
{
    /// <summary>A planet model in the main menu backdrop that matches a configured body.</summary>
    public sealed class MenuPlanet
    {
        public string BodyName;
        public Renderer Renderer;
        public double RadiusM;
        public float RadiusUnits;
        public Matrix4x4 AtmosphereFrame = Matrix4x4.identity;
        public double AtmosphereHeightM;
    }

    /// <summary>
    /// The main menu builds its backdrop from ordinary scene objects, not from the planetary system, so the
    /// planets shown there are found by name among the backdrop's models and drawn at whatever size they have.
    /// </summary>
    public static class MenuScene
    {
        public static Camera Camera { get; private set; }
        public static Light SunLight { get; private set; }
        public static readonly List<MenuPlanet> Planets = new List<MenuPlanet>();

#if DEBUG
        private static bool described;
#endif

        public static void Reset()
        {
            Camera = null;
            SunLight = null;
            Planets.Clear();
#if DEBUG
            described = false;
#endif
        }

        /// <summary>Looks at the backdrop again. Cheap enough to call a couple of times per second.</summary>
        public static void Refresh()
        {
            Planets.Clear();
            MainMenuEnvLogic logic = Object.FindObjectOfType<MainMenuEnvLogic>();
            if (logic == null || logic.areas == null) return;

            foreach (GameObject area in logic.areas)
            {
                if (area == null || !area.activeInHierarchy) continue;
                foreach (MeshRenderer r in area.GetComponentsInChildren<MeshRenderer>(false))
                {
                    if (r == null || !r.enabled) continue;
                    Material surface = r.sharedMaterial;
                    if (surface == null || surface.shader == null ||
                        surface.shader.name == "AtmosphereFromGround" ||
                        r.GetComponent<AtmosphereFromGround>() != null) continue;
                    string body = MatchBody(r.transform);
                    if (body == null) continue;

                    double radius, depth;
                    BodyDimensions(body, out radius, out depth);
                    // World-space AABBs expand as a mesh rotates, even for a sphere.
                    MeshFilter filter = r.GetComponent<MeshFilter>();
                    Vector3 extents = filter != null && filter.sharedMesh != null
                        ? Vector3.Scale(filter.sharedMesh.bounds.extents, r.transform.lossyScale)
                        : r.bounds.extents;
                    float radiusUnits = Mathf.Max(Mathf.Abs(extents.x), Mathf.Max(Mathf.Abs(extents.y), Mathf.Abs(extents.z)));
                    var frame = Matrix4x4.identity;
                    if (filter != null && filter.sharedMesh != null && radiusUnits > 0 &&
                        Mathf.Min(Mathf.Abs(extents.x), Mathf.Abs(extents.y), Mathf.Abs(extents.z)) > radiusUnits * 0.5f)
                    {
                        // Mirage's backdrop can use a flattened planet model. Make
                        // the analytic limb use the same axial lengths as the mesh.
                        var rotation = Matrix4x4.Rotate(r.transform.rotation);
                        var normalizeAxes = Matrix4x4.Scale(new Vector3(radiusUnits / Mathf.Abs(extents.x),
                            radiusUnits / Mathf.Abs(extents.y), radiusUnits / Mathf.Abs(extents.z)));
                        frame = rotation * normalizeAxes * rotation.transpose;
                    }
                    Planets.Add(new MenuPlanet
                    {
                        BodyName = body, Renderer = r, RadiusM = radius, RadiusUnits = radiusUnits, AtmosphereHeightM = depth, AtmosphereFrame = frame
                    });
                }
            }

            Camera = PickCamera(logic);
            SunLight = PickLight();

#if DEBUG
            if (!described)
            {
                described = true;
                Describe(logic);
            }
#endif
        }

        /// <summary>The model's own name, or its parent's, when that is the name of a body that has a config.</summary>
        private static string MatchBody(Transform t)
        {
            for (int i = 0; i < 2 && t != null; i++, t = t.parent)
                if (BodyRegistry.Get(t.name)?.Config != null || ConfigDatabase.Resolve(t.name) != null) return t.name;
            return null;
        }

        private static void BodyDimensions(string name, out double radiusM, out double atmosphereM)
        {
            // Kerbin's figures, used only if the planetary system is not available to ask.
            radiusM = 600000.0;
            atmosphereM = 70000.0;
            List<CelestialBody> bodies = FlightGlobals.fetch != null ? FlightGlobals.Bodies : null;
            if (bodies == null) return;
            foreach (CelestialBody b in bodies)
            {
                if (b == null || b.bodyName != name) continue;
                radiusM = b.Radius;
                atmosphereM = b.atmosphere ? b.atmosphereDepth : 0.0;
                return;
            }
        }

        private static Camera PickCamera(MainMenuEnvLogic logic)
        {
            int layer = Planets.Count > 0 ? Planets[0].Renderer.gameObject.layer : -1;
            Camera preferred = logic.landscapeCamera;
            if (preferred != null && preferred.isActiveAndEnabled && (layer < 0 || (preferred.cullingMask & (1 << layer)) != 0))
                return preferred;
            if (layer < 0) return preferred;

            foreach (Camera c in Camera.allCameras)
                if (c != null && c.isActiveAndEnabled && (c.cullingMask & (1 << layer)) != 0) return c;
            return preferred;
        }

        private static Light PickLight()
        {
            int layer = Planets.Count > 0 ? Planets[0].Renderer.gameObject.layer : -1;
            Light best = null;
            float bestScore = float.NegativeInfinity;
            foreach (Light l in Object.FindObjectsOfType<Light>())
            {
                if (l == null || !l.isActiveAndEnabled || l.type != LightType.Directional) continue;
                if (layer >= 0 && (l.cullingMask & (1 << layer)) == 0) continue;
                float score = l.intensity;
                if (l.name.IndexOf("sun", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    l.name.IndexOf("key", System.StringComparison.OrdinalIgnoreCase) >= 0) score += 10f;
                if (l.name.IndexOf("fill", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    l.name.IndexOf("rim", System.StringComparison.OrdinalIgnoreCase) >= 0) score -= 10f;
                if (score <= bestScore) continue;
                best = l;
                bestScore = score;
            }
            return best;
        }

#if DEBUG
        /// <summary>Writes what the backdrop is made of to the log, once per visit to the menu.</summary>
        private static void Describe(MainMenuEnvLogic logic)
        {
            var sb = new StringBuilder("main menu backdrop:");
            sb.Append("\n  camera: ").Append(Camera != null ? "'" + Camera.name + "' depth=" + Camera.depth + " near=" + Camera.nearClipPlane
                + " far=" + Camera.farClipPlane + " path=" + Camera.actualRenderingPath + " hdr=" + Camera.allowHDR + " clear=" + Camera.clearFlags : "none");
            sb.Append("\n  sun light: ").Append(SunLight != null ? "'" + SunLight.name + "' intensity=" + SunLight.intensity + " dir=" + (-SunLight.transform.forward) : "none");
            foreach (Camera c in Camera.allCameras)
                if (c != null) sb.Append("\n  active camera '").Append(c.name).Append("' depth=").Append(c.depth).Append(" mask=0x").Append(c.cullingMask.ToString("X8"));

            for (int i = 0; i < logic.areas.Length; i++)
            {
                GameObject area = logic.areas[i];
                if (area == null) continue;
                sb.Append("\n  area[").Append(i).Append("] '").Append(area.name).Append("' active=").Append(area.activeInHierarchy);
                int shown = 0;
                foreach (MeshRenderer r in area.GetComponentsInChildren<MeshRenderer>(true))
                {
                    // Only big objects can be planets; this keeps the list short.
                    float size = r.bounds.extents.magnitude;
                    if (size < 5f || shown++ >= 24) continue;
                    Material m = r.sharedMaterial;
                    sb.Append("\n    '").Append(r.name).Append("' parent='").Append(r.transform.parent != null ? r.transform.parent.name : "")
                        .Append("' layer=").Append(r.gameObject.layer).Append(" active=").Append(r.gameObject.activeInHierarchy)
                        .Append(" extents=").Append(r.bounds.extents.ToString("F1")).Append(" centre=").Append(r.bounds.center.ToString("F1"))
                        .Append(" shader='").Append(m != null && m.shader != null ? m.shader.name : "none").Append("'");
                }
            }
            sb.Append("\n  matched planets: ").Append(Planets.Count);
            foreach (MenuPlanet p in Planets) sb.Append(" ").Append(p.BodyName);
            Log.Info(sb.ToString());
        }
#endif
    }
}
