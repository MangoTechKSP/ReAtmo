using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo.Flares
{
    // Select in projected space, but retain one real nozzle per group for
    // depth testing. Two boosters must not create a light inside the fuselage.
    internal sealed class PlumeFlares
    {
        struct Source
        {
            public Vector3 Direction;
            public Vector2 Screen;
            public Color Tint;
            public float Depth, Distance, Angle, Brightness, Edge;
            public float Score => Brightness * Edge;
        }

        readonly Source[] candidates = new Source[EngineWind.Capacity];
        readonly Source[] groups = new Source[2];

        static Color Spectrum(EngineWind.PlumeFuel fuel, out float gain)
        {
            // Approximate visible emission, not an estimate of exhaust temperature.
            switch (fuel)
            {
                case EngineWind.PlumeFuel.Solid: gain = 1.10f; return new Color(1, .57f, .28f);
                case EngineWind.PlumeFuel.Hydrogen: gain = .38f; return new Color(.63f, .79f, 1);
                case EngineWind.PlumeFuel.Methane: gain = .70f; return new Color(.67f, .77f, 1);
                case EngineWind.PlumeFuel.Ion: gain = .06f; return new Color(.40f, .73f, 1);
                default: gain = 1; return new Color(1, .64f, .39f);
            }
        }

        internal int Collect(EngineWind engines, FrameContext frame, float budget, PlanetView sea = null, bool paired = false)
        {
            if (engines == null || engines.Count == 0 || !(engines.Thrust >= 2) ||
                !HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready) return 0;
            Vessel owner = engines.Owner;
            if (owner == null || owner != FlightGlobals.ActiveVessel || !owner.loaded || owner.packed ||
                owner.isEVA || owner.mainBody == null || frame.Camera.orthographic) return 0;
            var manager = CameraManager.Instance;
            if (manager != null && (manager.currentCameraMode == CameraManager.CameraMode.IVA ||
                manager.currentCameraMode == CameraManager.CameraMode.Internal ||
                manager.currentCameraMode == CameraManager.CameraMode.Map)) return 0;
            bool ocean = owner.mainBody.ocean;
            if (ocean && frame.MainBody == owner.mainBody && (sea == null ? frame.CameraAltitude < 0 : sea.BelowWater)) return 0;
            float near = frame.Camera.nearClipPlane, far = frame.Camera.farClipPlane;
            if (paired) near = ReAtmoScene.LocalCamera.nearClipPlane;
            else if (ReAtmoScene.FarCamera != null) far = Mathf.Min(far, ReAtmoScene.FarCamera.nearClipPlane);
            int count = 0;
            for (int i = 0; i < engines.Count; i++)
            {
                // A separated booster may still be present in the shared jet
                // snapshot. Check current ownership and follow interpolated gimbals.
                if (!engines.IsOwnerPort(i)) continue;
                EngineWind.PlumePort port = engines.Plumes[i];
                // Skip jets before projection so they cannot compete with rocket nozzles.
                if (port.Fuel == EngineWind.PlumeFuel.Jet) continue;
                Transform tr = port.Transform;
                if (tr == null || !tr.gameObject.activeInHierarchy || !(port.Thrust > 0)) continue;
                Vector3 nozzle = tr.position, axis = tr.forward;
                float aperture = Mathf.Clamp(Mathf.Sqrt(port.Thrust) * .036f, .025f, 2.1f);
                Vector3 point = nozzle + axis * Mathf.Clamp(1.6f * aperture, .12f, 2.2f);
                Vector3 offset = point - frame.WorldPosition;
                float d2 = offset.sqrMagnitude;
                if (!(d2 >= .64f && d2 < 5000f*5000f)) continue;
                float depth = -frame.View.MultiplyVector(offset).z;
                if (!(depth > near && depth < far)) continue;
                float distance = Mathf.Sqrt(d2);
                Vector3 direction = offset / distance;
                float facing = -Vector3.Dot(axis, direction);
                if (!(facing > -.62f)) continue;
                if (!SunFlarePass.Project(frame.View, frame.Projection, direction, out Vector2 screen)) continue;
                // Outside the camera image no opaque depth sample can be trusted.
                float edge = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.94f, 1,
                    Mathf.Max(Mathf.Abs(screen.x), Mathf.Abs(screen.y))));
                if (edge <= 0) continue;
                if (ocean && frame.CameraAltitude <= distance + 14.2f)
                {
                    double portHeight = owner.mainBody.GetAltitude(nozzle);
                    double plumeHeight = owner.mainBody.GetAltitude(point);
                    if (sea == null ? portHeight < 0 || plumeHeight < 0 :
                        sea.SubmergedSource(nozzle-frame.WorldPosition, portHeight) ||
                        sea.SubmergedSource(offset, plumeHeight)) continue;
                }
                Color tint = Spectrum(port.Fuel, out float gain);
                float visibility = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(-.62f, .72f, facing));
                float power = .72f * gain * visibility * port.Thrust / (port.Thrust + d2 * .06f);
                power *= 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(3600, 5000, distance));
                if (!(power * edge > .001f)) continue;
                candidates[count++] = new Source {
                    Direction = direction, Screen = screen, Depth = depth, Distance = distance,
                    Angle = Mathf.Clamp(aperture / distance, .00035f, .05f),
                    Tint = tint, Brightness = power, Edge = edge
                };
            }
            if (count == 0) return 0;
            return Select(count, budget < .8f ? 1 : 2, PlanetPasses.PixelAngle(frame.Camera));
        }

        int Select(int count, int limit, float pixel)
        {
            // At most two linear scans for anchors, without sorting or allocating.
            int selected = 0;
            while (selected < limit)
            {
                int best = -1;
                for (int i = 0; i < count; i++)
                    if (candidates[i].Score > 0 && (best < 0 || candidates[i].Score > candidates[best].Score)) best = i;
                if (best < 0) break;
                Source anchor = candidates[best];
                candidates[best].Brightness = 0;
                float sum = anchor.Brightness;
                for (int i = 0; i < count; i++)
                {
                    Source other = candidates[i];
                    if (other.Brightness <= 0) continue;
                    float span = Mathf.Max(1.6f * pixel, .72f * (anchor.Angle + other.Angle));
                    if ((anchor.Direction - other.Direction).sqrMagnitude > span * span) continue;
                    // Co-projected but widely separated stages must not brighten
                    // each other through an intervening opaque nozzle or heat shield.
                    float depthBand = .15f + anchor.Angle*anchor.Distance + other.Angle*other.Distance;
                    if (Mathf.Abs(anchor.Depth - other.Depth) > depthBand) continue;
                    candidates[i].Brightness = 0;
                    sum += other.Brightness;
                    anchor.Tint = Color.Lerp(anchor.Tint, other.Tint, other.Brightness / sum);
                }
                anchor.Brightness = Mathf.Min(.82f, sum);
                groups[selected++] = anchor;
            }
            return selected;
        }

        internal void SetSource(int index, SunFlareStyle style, SunFlareView view, out Vector2 screen, out float edge)
        {
            Source s = groups[index];
            style.Color = s.Tint;
            view.Style = style;
            view.UseDepth = true;
            view.Direction = s.Direction;
            view.EyeDepth = s.Depth;
            view.SourceDistance = s.Distance;
            view.AngularRadius = s.Angle;
            view.Brightness = s.Brightness;
            view.Visibility = 1;
            screen = s.Screen;
            edge = s.Edge;
        }
    }
}
