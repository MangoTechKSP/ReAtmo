using ReAtmo.RenderCore;
using ReAtmo.Settings;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Rendering
{
    /// <summary>Which of the game's cameras a pass is running on.</summary>
    public enum CameraKind
    {
        Unknown,
        /// <summary>Star background.</summary>
        Galaxy,
        /// <summary>Scaled space: planets from orbit, map view, tracking station.</summary>
        Scaled,
        /// <summary>Local scene. The only local camera on Direct3D; the near camera when two are used.</summary>
        Local,
        /// <summary>Far local camera, present only when the game splits the local scene across two cameras.</summary>
        LocalFar,
        /// <summary>Cockpit interior.</summary>
        Internal,
        /// <summary>The camera that draws the main menu backdrop.</summary>
        Menu
    }

    /// <summary>Logical points in a camera's frame where features may add work.</summary>
    public enum InjectionPoint
    {
        AfterDepth,
        AfterOpaque,
        AfterTransparent,
        BeforePost,
        // Keep existing numeric values for extensions. These buffers
        // precede AfterOpaque on the local flight camera only.
        VesselDepth,
        VesselLighting,
        VesselCoating
    }

    /// <summary>What a feature gets when asked to render on one camera for one frame.</summary>
    public sealed class RenderContext
    {
        public readonly CameraHook Hook;
        public readonly FrameContext Frame;

        public RenderContext(CameraHook hook, FrameContext frame)
        {
            Hook = hook;
            Frame = frame;
        }

        public Camera Camera { get { return Hook.Cam; } }
        public CameraKind Kind { get { return Hook.Kind; } }

        /// <summary>The command buffer for an injection point. It is cleared and refilled every frame.</summary>
        public CommandBuffer Buffer(InjectionPoint point)
        {
            // An extension can record arbitrary globals into this buffer.
            InvalidateCameraState(point);
            return Hook.GetBuffer(point);
        }

        // One nibble per injection point. Zero means unprepared, bit 2 marks
        // valid globals and the low two bits hold the current flip settings.
        private int cameraState;
        internal void ResetCameraState() => cameraState = 0;
        internal void InvalidateCameraState(InjectionPoint point) => cameraState &= ~(0xf << (4 * (int)point));

        // For internal draws that leave the camera globals untouched.
        internal CommandBuffer DrawBuffer(InjectionPoint point) => Hook.GetDrawBuffer(point);

        internal CommandBuffer CameraBuffer(InjectionPoint point, PassSettings settings)
        {
            CommandBuffer buffer = Hook.GetDrawBuffer(point);
            int shift = 4 * (int)point;
            int state = 4 | (settings.FlipRays ? 1 : 0) | (settings.FlipCopy ? 2 : 0);
            if (((cameraState >> shift) & 0xf) != state)
            {
                PlanetPasses.SetCamera(buffer, Camera, settings);
                cameraState = (cameraState & ~(0xf << shift)) | (state << shift);
            }
            return buffer;
        }

        /// <summary>Asks the camera to produce a depth texture from now on.</summary>
        public void RequireDepth() { Hook.RequireDepth(); }
    }

    /// <summary>
    /// One independently switchable piece of rendering: the atmosphere, a kind of cloud, a kind of shadow,
    /// a debug view. New effects are added by writing a new feature; the core does not change.
    /// </summary>
    public abstract class RenderFeature
    {
        /// <summary>Stable id, also the prefix of the feature's setting keys, e.g. "clouds.volumetric".</summary>
        public abstract string Id { get; }

        /// <summary>Features run in ascending order within each injection point.</summary>
        public virtual int Order { get { return 0; } }

        public virtual bool EnabledByDefault { get { return true; } }

        /// <summary>The per-feature on/off switch; created by the registry.</summary>
        public BoolSetting Enabled;

        /// <summary>Set when the feature threw while rendering. It stays off until the next scene; the player's setting is untouched.</summary>
        public bool Faulted;

        public bool IsRunning { get { return Enabled.Value && !Faulted; } }

        /// <summary>Declare user-facing options. Called once at startup.</summary>
        public virtual void DeclareSettings(SettingsBuilder settings) { }

        /// <summary>Scene start: create materials and render targets.</summary>
        public virtual void Create() { }

        /// <summary>Scene end: release everything created in <see cref="Create"/> and undo any changes to game state.</summary>
        public virtual void Destroy() { }

        /// <summary>Shader bundle was reloaded; rebuild materials.</summary>
        public virtual void OnShadersReloaded() { }

        /// <summary>Once per frame, before any camera renders. Camera-independent work goes here.</summary>
        public virtual void FrameUpdate() { }

        public virtual bool AcceptsCamera(CameraKind kind) { return false; }

        /// <summary>Per camera, per frame: append commands to the injection points.</summary>
        public abstract void Render(RenderContext rc);
    }
}
