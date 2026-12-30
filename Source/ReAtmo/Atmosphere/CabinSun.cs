using ReAtmo.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Atmosphere
{
    // ReVehicles renders a disabled camera manually while its cabin and crew
    // meshes are active. It must never enter the world-camera post stack.
    internal sealed class CabinSun
    {
        const CameraEvent Stage = CameraEvent.BeforeForwardAlpha;
        static readonly int Map = Shader.PropertyToID("_RCS_Map");
        static readonly int Centre = Shader.PropertyToID("_RCS_Centre");
        static readonly int Right = Shader.PropertyToID("_RCS_Right");
        static readonly int Up = Shader.PropertyToID("_RCS_Up");
        static readonly int SunVector = Shader.PropertyToID("_RCS_Sun");
        static readonly int Axis = Shader.PropertyToID("_RCS_Axis");
        static readonly int Tint = Shader.PropertyToID("_RCS_Tint");

        readonly VesselGeometry geometry = new VesselGeometry();
        Material shader;
        AtmosphereFeature feature;
        Camera camera;
        Transform root, cabin;
        Part part;
        CommandBuffer depth, lighting;
        float refresh;
        int children;

        internal void Create(AtmosphereFeature owner)
        {
            if (!HighLogic.LoadedSceneIsFlight || !Compat.ConflictDetector.AllAssemblies.Contains("ReVehicles") ||
                !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGFloat)) return;
            shader = ShaderLibrary.CreateMaterial("ReAtmo/Lighting/CabinSun");
            if (shader == null || !shader.shader.isSupported) return;
            feature = owner;
            Camera.onPreCull += Prepare;
        }

        internal void Release()
        {
            Camera.onPreCull -= Prepare;
            Detach();
            if (shader != null) Object.Destroy(shader);
            shader = null;
            feature = null;
        }

        internal void Prune()
        {
            if (depth != null && (camera == null || root == null || !feature.CabinLight)) Detach();
        }

        void Detach()
        {
            if (camera != null)
            {
                if (depth != null) camera.RemoveCommandBuffer(Stage, depth);
                if (lighting != null) camera.RemoveCommandBuffer(Stage, lighting);
            }
            depth?.Release();
            lighting?.Release();
            depth = lighting = null;
            camera = null;
            cabin = root = null;
            part = null;
            geometry.Clear();
        }

        void Prepare(Camera cam)
        {
            if (cam != camera && (cam.enabled || cam.targetTexture == null || cam.name != "ReVehicles walkthrough")) return;
            try
            {
                if (cam == camera)
                {
                    depth.Clear();
                    lighting.Clear();
                }
                if (!ReAtmoScene.Active || !feature.IsRunning || !feature.CabinLight || !HighLogic.LoadedSceneIsFlight ||
                    ReAtmoScene.MapActive || cam.targetTexture == null || cam.orthographic) return;

                if (cam != camera || root != cam.transform.parent)
                {
                    Detach();
                    var model = cam.transform.parent;
                    if (model == null || model.Find("Pressure vessel") == null) return;
                    var interior = model.Find("Cabin");
                    var owner = model.GetComponentInParent<Part>();
                    if (interior == null || owner == null || !owner.Modules.Contains("RVJet")) return;
                    camera = cam;
                    root = model;
                    part = owner;
                    cabin = interior;
                    depth = new CommandBuffer { name = "ReAtmo cabin panes and blockers" };
                    lighting = new CommandBuffer { name = "ReAtmo cabin sunlight" };
                    camera.AddCommandBuffer(Stage, depth);
                    camera.AddCommandBuffer(Stage, lighting);
                    refresh = 0;
                }
                if (part == null || cabin == null || !cabin.gameObject.activeInHierarchy ||
                    part.vessel != FlightGlobals.ActiveVessel) return;
                if (!VesselShadow.TrySun(part.vessel, out Light light, out Vector3 sun, out float daylight)) return;
                if (Time.unscaledTime >= refresh || children != root.childCount)
                {
                    geometry.Scan(null, root);
                    children = root.childCount;
                    refresh = Time.unscaledTime + 2;
                }
                if (geometry.HasPanes) Record(light, sun, daylight);
            }
            catch (System.Exception e)
            {
                // Never interrupt the other mod's manual Camera.Render call.
                Release();
                Log.Exception("ReVehicles cabin sunlight disabled for this scene", e);
            }
        }

        static Vector4 Pack(Vector3 a, float w) => new Vector4(a.x, a.y, a.z, w);

        void Record(Light light, Vector3 sun, float daylight)
        {
            Vector3 axis = root.forward;
            Vector3 centre = root.position + axis * Vector3.Dot(camera.transform.position - root.position, axis);
            Vector3 up = Vector3.Cross(sun, axis);
            if (up.sqrMagnitude < .0001f) up = Vector3.Cross(sun, root.up);
            up.Normalize();
            Vector3 right = Vector3.Cross(up, sun) / 16;
            up /= 8;
            if (!geometry.Select(camera, null, camera.cullingMask & light.cullingMask, out _, centre, right, up)) return;

            int width = feature.WorkBudget < 70 ? 1024 : 1536;
            int height = width / 2;
            depth.GetTemporaryRT(Map, width, height, 24, FilterMode.Point, RenderTextureFormat.RGFloat, RenderTextureReadWrite.Linear);
            depth.SetRenderTarget(Map);
            depth.ClearRenderTarget(true, true, Color.white);
            depth.SetGlobalVector(Centre, Pack(centre, 1f / 96));
            depth.SetGlobalVector(Right, Pack(right, 1f / width));
            depth.SetGlobalVector(Up, Pack(up, 1f / height));
            depth.SetGlobalVector(SunVector, Pack(sun, Mathf.Min(daylight, Mathf.Clamp01(light.intensity))));
            depth.SetGlobalVector(Axis, Pack(axis, QualitySettings.activeColorSpace == ColorSpace.Linear ? 1.7f : 1));
            Color c = light.color;
            depth.SetGlobalVector(Tint, new Vector4(c.r, c.g*.97f, c.b*.91f, feature.CabinHaze ? 1 : 0));
            geometry.Draw(depth, shader, 0);
            geometry.Draw(depth, shader, 1, panes: true);
            geometry.Draw(lighting, shader, 2, receive: true);
            lighting.ReleaseTemporaryRT(Map);
        }
    }
}
