using ReAtmo.RenderCore;
using Mode = CameraManager.CameraMode;

namespace ReAtmo
{
    // KSP keeps the flight cameras for the view through the windows. A seat
    // or window change can reuse the very same camera and projection.
    internal sealed class FlightViewState
    {
        Mode mode;
        object vessel, seat, mount;

        internal bool InCabin => IsCabin(mode);
        internal int Revision { get; private set; }
        internal float DropClearance => InCabin ? 1.5f : 0f;

        internal static bool IsCabin(Mode value) => value == Mode.IVA || value == Mode.Internal;

        internal bool Update(Mode next, object craft, object occupant, object viewpoint)
        {
            if (!IsCabin(next)) occupant = viewpoint = null;
            if (mode == next && ReferenceEquals(vessel, craft) &&
                ReferenceEquals(seat, occupant) && ReferenceEquals(mount, viewpoint)) return false;
            mode = next;
            vessel = craft;
            seat = occupant;
            mount = viewpoint;
            Revision++;
            return true;
        }

        // An instrument camera can copy the flight camera's name. Match the
        // actual stack even when a screenshot redirects it to a render texture.
        internal static bool OwnsLocal<T>(T camera, T main, T[] stack) where T : class
        {
            if (ReferenceEquals(camera, main)) return true;
            if (stack == null || stack.Length == 0) return ReferenceEquals(main, null);
            for (int i = 0; i < stack.Length; ++i)
                if (ReferenceEquals(camera, stack[i])) return true;
            return false;
        }

        internal void FilterLens(ref FlareSettings lens)
        {
            if (!InCabin) return;
            // The star disc, its atmospheric glow and occlusion remain visible.
            lens.GhostCount = 0;
            lens.Spikes = lens.Rays = lens.Halo = lens.Streak = false;
        }
    }
}
