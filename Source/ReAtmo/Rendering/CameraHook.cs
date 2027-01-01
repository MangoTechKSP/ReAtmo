using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Rendering
{
    /// <summary>
    /// Sits on one of the game's cameras. Each frame, just before the camera culls, it clears its command
    /// buffers and lets every active feature refill them. Removing the component restores the camera.
    /// </summary>
    public sealed class CameraHook : MonoBehaviour
    {
        public Camera Cam;
        public CameraKind Kind;

        /// <summary>The camera's depth texture mode before any feature asked for depth.</summary>
        public DepthTextureMode OriginalDepthMode;

        private readonly Dictionary<InjectionPoint, CommandBuffer> buffers = new Dictionary<InjectionPoint, CommandBuffer>();
        private readonly Dictionary<InjectionPoint, CameraEvent> attachedAt = new Dictionary<InjectionPoint, CameraEvent>();
        private readonly FrameContext frame = new FrameContext();
        private RenderContext context;
        private bool depthAdded;
        private bool depthRequested;

        public FrameContext Frame { get { return frame; } }

        public static CameraHook Attach(Camera cam, CameraKind kind)
        {
            CameraHook hook = cam.gameObject.GetComponent<CameraHook>();
            if (hook == null) hook = cam.gameObject.AddComponent<CameraHook>();
            hook.Cam = cam;
            hook.Kind = kind;
            hook.OriginalDepthMode = cam.depthTextureMode;
            return hook;
        }

        /// <summary>Where a logical injection point lands in Unity's built-in pipeline.</summary>
        public static CameraEvent MapEvent(InjectionPoint point)
        {
            switch (point)
            {
                case InjectionPoint.AfterDepth: return CameraEvent.AfterDepthTexture;
                // Just before transparent objects rather than right after opaque ones: this point exists in both the
                // forward and the deferred path, and comes after everything opaque including the ocean.
                case InjectionPoint.VesselDepth:
                case InjectionPoint.VesselLighting:
                case InjectionPoint.VesselCoating:
                case InjectionPoint.AfterOpaque: return CameraEvent.BeforeForwardAlpha;
                case InjectionPoint.AfterTransparent: return CameraEvent.AfterForwardAlpha;
                default: return CameraEvent.BeforeImageEffects;
            }
        }

        public CommandBuffer GetBuffer(InjectionPoint point)
        {
            context?.InvalidateCameraState(point);
            return GetDrawBuffer(point);
        }

        internal CommandBuffer GetDrawBuffer(InjectionPoint point)
        {
            CommandBuffer cb;
            if (buffers.TryGetValue(point, out cb)) return cb;

            // Unity executes buffers at a common event in attachment order.
            // Register the vessel pair before weather even when a cloud feature
            // asks first or shadows become visible halfway through a flight.
            var prerequisite = VesselSurface.Predecessor(Kind, point);
            if (prerequisite.HasValue) GetDrawBuffer(prerequisite.Value);
            cb = new CommandBuffer { name = "ReAtmo " + point };
            CameraEvent evt = MapEvent(point);
            Cam.AddCommandBuffer(evt, cb);
            buffers[point] = cb;
            attachedAt[point] = evt;
            return cb;
        }

        public void RequireDepth()
        {
            depthRequested = true;
            // Other camera effects can replace the flags after the hook is attached.
            DepthTextureMode mode = Cam.depthTextureMode;
            if ((mode & DepthTextureMode.Depth) != 0) return;
            Cam.depthTextureMode = mode | DepthTextureMode.Depth;
            depthAdded = true;
        }

        // Omit only the stock water layer during this camera's cull. Keep
        // PQS, buoyancy, other cameras and the terrain depth pass intact.
        static readonly int waterLayer=LayerMask.NameToLayer("Water");
        int hiddenWater;
        Behaviour stockFog;
        bool restoreFog, checkedFog;
        public void ExposeSeabed(float altitude)
        {
            int water=waterLayer;
            if(water<0 || Cam==null) return;
            hiddenWater|=Cam.cullingMask & (1<<water);
            Cam.cullingMask &= ~hiddenWater;
            if(altitude>5) return;
            if(!checkedFog) { stockFog=Cam.GetComponent<UnderwaterFog>(); checkedFog=true; }
            if(stockFog!=null && stockFog.enabled)
            {
                restoreFog=true;
                stockFog.enabled=false;
            }
        }

        BoosterSmokeMask boosterSmoke;

        internal void CoverBoosterSmoke(EngineWind engines, ulong ports)
        {
            if (boosterSmoke == null) boosterSmoke = new BoosterSmokeMask();
            boosterSmoke.Apply(engines, ports);
        }

        void RestoreCameraOverrides(bool release = false)
        {
            boosterSmoke?.Restore(release);
            if(hiddenWater!=0 && Cam!=null) Cam.cullingMask |= hiddenWater;
            hiddenWater=0;
            if(restoreFog && stockFog!=null) stockFog.enabled=true;
            restoreFog=false;
        }
        // A cancelled render can omit OnPostRender and disable the camera
        // without disabling this component. Release any leftover mask.
        private void LateUpdate() { boosterSmoke?.Restore(); }
        private void OnPostRender() { RestoreCameraOverrides(); }
        private void OnDisable()
        {
            RestoreCameraOverrides(true);
            ReleaseScaledDepth();
            // A disabled hook can still have buffers attached to a live camera.
            foreach (CommandBuffer cb in buffers.Values) cb.Clear();
        }

        // A map zoom or returning to local flight can remove the only
        // consumer of scaled depth. Leave pre-existing depth flags intact.
        private void ReleaseScaledDepth()
        {
            if (!depthAdded || Kind != CameraKind.Scaled || Cam == null ||
                (OriginalDepthMode & DepthTextureMode.Depth) != 0) return;
            Cam.depthTextureMode &= ~DepthTextureMode.Depth;
            depthAdded = false;
        }

        private void OnPreCull()
        {
            RestoreCameraOverrides();
            if (Cam == null) return;

            foreach (CommandBuffer cb in buffers.Values) cb.Clear();
            // A cloned component must never draw the world into an IVA monitor.
            if (Cam.gameObject != gameObject || !ReAtmoScene.Active || failed || !ReAtmoScene.IsWorldCamera(Cam, Kind))
            {
                ReleaseScaledDepth();
                return;
            }
            depthRequested = false;
            ReAtmo.Atmosphere.StockSuppressor.BeforeCamera();

            try
            {
                frame.Update(Cam, Kind);
                if (context == null) context = new RenderContext(this, frame);
                context.ResetCameraState();
                FeatureRegistry.Render(context);
                if (!depthRequested) ReleaseScaledDepth();
            }
            catch (System.Exception e)
            {
                // This runs every frame; one report is enough, then the hook stays quiet until the next scene.
                RestoreCameraOverrides();
                failed = true;
                foreach (CommandBuffer cb in buffers.Values) cb.Clear();
                Log.Exception("camera hook on '" + Cam.name + "' failed and is off until the next scene", e);
            }
        }

        internal void AbortFrame()
        {
            RestoreCameraOverrides();
            foreach (var buffer in buffers.Values) buffer.Clear();
            context?.ResetCameraState();
        }

        private bool failed;

        private void OnDestroy()
        {
            RestoreCameraOverrides(true);
            if (Cam != null)
            {
                foreach (KeyValuePair<InjectionPoint, CommandBuffer> kv in buffers)
                    Cam.RemoveCommandBuffer(attachedAt[kv.Key], kv.Value);
                if (depthAdded && (OriginalDepthMode & DepthTextureMode.Depth) == 0)
                    Cam.depthTextureMode &= ~DepthTextureMode.Depth;
            }
            foreach (CommandBuffer cb in buffers.Values) cb.Release();
            buffers.Clear();
            attachedAt.Clear();
        }
    }
}
