using System;
using System.Reflection;
using ReAtmo.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ReAtmo.Atmosphere
{
    // ReCivil already animates and alpha-tests its instanced tree casters.
    // Reuse Unity's visibility result. Never enumerate scenery or draw a tree.
    internal sealed class CanopyLight
    {
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const LightEvent Stage = LightEvent.AfterScreenspaceMask;
        static readonly int Shadow = Shader.PropertyToID("_RCL_Shadow");
        static readonly int Ready = Shader.PropertyToID("_RCL_Ready");
        static readonly int Crowns = Shader.PropertyToID("_RCL_Crowns");
        static readonly int SunVector = Shader.PropertyToID("_RCL_Sun");
        static readonly int Info = Shader.PropertyToID("_RCL_Info");
        readonly Vector4[] centres = new Vector4[3];
        readonly Plane[] frustum = new Plane[6];
        Type flightType;
        FieldInfo groveField, activeField, modeField, selectedField, posesField, typesField, meshesField;
        MonoBehaviour flight;
        Material material;
        CommandBuffer copy;
        RenderTexture mask;
        Light attached;
        Camera camera;
        float nextSearch, lastUse;

        internal void Create()
        {
            if (!HighLogic.LoadedSceneIsFlight || !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8)) return;
            foreach (var a in AssemblyLoader.loadedAssemblies)
                if (a != null && a.name == "ReCivil") { flightType = a.assembly.GetType("ReCivil.Flight"); break; }
            if (flightType == null || !typeof(MonoBehaviour).IsAssignableFrom(flightType)) return;
            // Optional read-only bridge for the existing nearest-specimen batch.
            // If its layout changes leave native shading untouched.
            groveField = flightType.GetField("grove", Fields);
            activeField = flightType.GetField("active", Fields);
            modeField = flightType.GetField("mode", Fields);
            Type grove = groveField?.FieldType;
            if (grove == null || activeField?.FieldType != typeof(bool) || modeField?.FieldType != typeof(int)) return;
            selectedField = grove.GetField("selected", Fields);
            posesField = grove.GetField("crowns", Fields);
            typesField = grove.GetField("types", Fields);
            meshesField = grove.GetField("models", Fields);
            if (selectedField?.FieldType != typeof(int) || posesField?.FieldType != typeof(Matrix4x4[]) ||
                typesField?.FieldType != typeof(int[]) || meshesField?.FieldType != typeof(Mesh[])) return;
            material = ShaderLibrary.CreateMaterial("ReAtmo/Lighting/CanopyLight");
            if (material == null || !material.shader.isSupported) return;
            copy = new CommandBuffer { name = "ReAtmo nearby canopy visibility" };
            Camera.onPostRender += EndCamera;
        }

        void EndCamera(Camera cam)
        {
            if (cam == camera) Detach();
        }

        void Detach()
        {
            if (attached != null) attached.RemoveCommandBuffer(Stage, copy);
            attached = null;
            camera = null;
        }

        internal void Prune()
        {
            if (copy == null) return;
            // Also handle interrupted cameras for which OnPostRender did not run.
            Detach();
            if (mask != null && Time.unscaledTime - lastUse > 2) FreeMask();
        }

        void FreeMask()
        {
            copy?.Clear();
            if (mask != null) { mask.Release(); Object.Destroy(mask); }
            mask = null;
        }

        internal void Release()
        {
            Camera.onPostRender -= EndCamera;
            Detach();
            FreeMask();
            copy?.Release();
            copy = null;
            if (material != null) Object.Destroy(material);
            material = null;
            flight = null;
            flightType = null;
            nextSearch = 0;
        }

        int Select(Camera view, Vector3 sun, float range)
        {
            if (flight == null)
            {
                if (Time.unscaledTime < nextSearch) return 0;
                nextSearch = Time.unscaledTime + 5;
                flight = Object.FindObjectOfType(flightType) as MonoBehaviour;
            }
            if (flight == null || !flight.isActiveAndEnabled || !(bool)activeField.GetValue(flight) ||
                (int)modeField.GetValue(flight) == 0) return 0;
            object grove = groveField.GetValue(flight);
            if (grove == null) return 0;
            int count = (int)selectedField.GetValue(grove);
            if (count <= 0 || count > centres.Length) return 0;
            var poses = (Matrix4x4[])posesField.GetValue(grove);
            var types = (int[])typesField.GetValue(grove);
            var models = (Mesh[])meshesField.GetValue(grove);
            if (poses == null || types == null || models == null || poses.Length < count || types.Length < count) return 0;
            Vector3 eye = view.transform.position;
            GeometryUtility.CalculateFrustumPlanes(view, frustum);
            int used = 0;
            for (int i = 0; i < count; ++i)
            {
                int slot = types[i] + 8;
                if (slot < 8 || slot > 9 || slot >= models.Length || !models[slot]) continue;
                Bounds b = models[slot].bounds;
                Vector3 p = poses[i].MultiplyPoint3x4(b.center + Vector3.up*(.25f*b.extents.y)) - eye;
                float scale = poses[i].MultiplyVector(Vector3.up).magnitude;
                float radius = scale*Mathf.Max(b.extents.x, b.extents.z);
                if (!(radius > .3f && radius < 18 && p.sqrMagnitude < range*range)) continue;
                // Bound the whole downstream segment, not the visible tree.
                // A crown behind the camera can cast onto a road ahead.
                Vector3 crown = p + eye;
                Vector3 end = crown - 40*sun;
                bool visible = true;
                for (int j = 0; j < frustum.Length; j++)
                    if (frustum[j].GetDistanceToPoint(crown) < -radius &&
                        frustum[j].GetDistanceToPoint(end) < -radius)
                    {
                        visible = false;
                        break;
                    }
                if (!visible) continue;
                centres[used++] = new Vector4(p.x, p.y, p.z, 1/(radius*radius));
            }
            return used;
        }

        internal void Draw(RenderContext rc, AtmosphereFeature owner)
        {
            if (copy == null || rc.Kind != CameraKind.Local || rc.Camera != ReAtmoScene.LocalCamera ||
                ReAtmoScene.MapActive || ReAtmoScene.View.InCabin || rc.Camera.orthographic ||
                (rc.Camera.cullingMask & (1 << 15)) == 0 || QualitySettings.shadows == ShadowQuality.Disable ||
                !rc.Frame.HasSun) return;
            try
            {
                var vessel = FlightGlobals.ActiveVessel;
                float range = Mathf.Min(48, QualitySettings.shadowDistance);
                if (vessel == null || vessel.heightFromTerrain > 150 || range < 4 ||
                    !VesselShadow.TrySun(vessel, out var sun, out var axis, out float daylight, allowEva: true) ||
                    sun.type != LightType.Directional || sun.shadows == LightShadows.None ||
                    sun.shadowStrength <= 0 || (sun.cullingMask & (1 << 15)) == 0) return;
                int count = Select(rc.Camera, axis, range);
                if (count == 0) return;
                Record(rc, owner, sun, axis, daylight, range, count);
            }
            catch (Exception e)
            {
                Release();
                Log.Exception("ReCivil canopy lighting disabled for this scene", e);
            }
        }

        void Record(RenderContext rc, AtmosphereFeature owner, Light sun, Vector3 axis, float daylight, float range, int count)
        {
            Detach();
            int cap = owner.WorkBudget < 70 ? 480 : 720;
            float scale = Mathf.Min(1, Mathf.Min((cap*16/9f)/rc.Camera.pixelWidth, (float)cap/rc.Camera.pixelHeight));
            int w = Mathf.Max(1, Mathf.RoundToInt(rc.Camera.pixelWidth*scale));
            int h = Mathf.Max(1, Mathf.RoundToInt(rc.Camera.pixelHeight*scale));
            if (mask == null || !mask.IsCreated() || mask.width != w || mask.height != h)
            {
                FreeMask();
                mask = new RenderTexture(w,h,0,RenderTextureFormat.R8,RenderTextureReadWrite.Linear)
                {
                    name = "ReAtmo canopy visibility", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
                };
                if (!mask.Create()) { Release(); return; }
                copy.Blit(BuiltinRenderTextureType.CurrentActive, mask);
                copy.SetGlobalFloat(Ready, 1);
            }
            lastUse = Time.unscaledTime;
            camera = rc.Camera;
            attached = sun;
            // No mask event on this backend or this frame? Never reuse old light.
            Shader.SetGlobalFloat(Ready, 0);
            attached.AddCommandBuffer(Stage, copy);
            rc.RequireDepth();
            var cb = rc.CameraBuffer(InjectionPoint.VesselCoating, owner.BuildSettings(camera));
            cb.SetGlobalTexture(Shadow, mask);
            cb.SetGlobalVectorArray(Crowns, centres);
            float gain = QualitySettings.activeColorSpace == ColorSpace.Linear ? .44f : .22f;
            gain *= Mathf.Min(daylight, Mathf.Clamp01(sun.intensity));
            cb.SetGlobalVector(SunVector, new Vector4(axis.x,axis.y,axis.z,gain));
            cb.SetGlobalVector(Info, new Vector4(2.5f/w,2.5f/h,count,range));
            cb.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3);
            cb.SetGlobalFloat(Ready, 0);
        }
    }
}
