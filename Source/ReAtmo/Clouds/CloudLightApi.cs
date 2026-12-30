using System;
using ReAtmo.RenderCore;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo
{
    /// <summary>Optional flight light bridge. Submit active vessel emitters in LateUpdate.</summary>
    public static class CloudLightApi
    {
        private struct Sample
        {
            internal Transform Anchor;
            internal int Slot;
            internal Vector3 Position, Forward, Energy;
            internal float Range, Angle;
        }

        private const int Capacity = 6, MaxVisible = 4;
        private static readonly Sample[] samples = new Sample[Capacity];
        private static readonly Plane[] planes = new Plane[6];
        private static readonly Vector4[] positions = new Vector4[MaxVisible];
        private static readonly Vector4[] axes = new Vector4[MaxVisible];
        private static readonly Vector4[] colours = new Vector4[MaxVisible];
        private static readonly float[] ranks = new float[MaxVisible];
        private static readonly int window = Shader.PropertyToID("_RV_LampWindow");
        private static readonly int positionId = Shader.PropertyToID("_RV_LampPos");
        private static readonly int axisId = Shader.PropertyToID("_RV_LampAxis");
        private static readonly int colourId = Shader.PropertyToID("_RV_LampRGB");
        private static Vessel owner;
        private static int frame = -1, count;

        private static bool Finite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);
        private static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);

        internal static void Reset()
        {
            Array.Clear(samples, 0, count);
            count = 0;
            frame = -1;
            owner = null;
        }

        public static bool SubmitV1(Transform anchor, int slot, Vector3 localPosition, Vector3 localForward,
            Color linearColor, float intensity, float rangeMetres, float fullConeDegrees)
        {
            if (!HighLogic.LoadedSceneIsFlight || !anchor || slot < 0 || !Finite(intensity) || intensity < 0)
                return false;
            var vessel = FlightGlobals.ActiveVessel;
            if (vessel == null || !vessel.loaded || vessel.packed) return false;
            var part = anchor.GetComponentInParent<Part>();
            if (part == null || part.vessel != vessel) return false;
            int now = Time.frameCount;
            if (frame != now || owner != vessel)
            {
                Reset();
                frame = now;
                owner = vessel;
            }
            int i = 0;
            while (i < count && (samples[i].Slot != slot || samples[i].Anchor != anchor)) ++i;
            if (intensity == 0)
            {
                if (i < count)
                {
                    samples[i] = samples[--count];
                    samples[count] = default;
                }
                return true;
            }
            Vector3 rgb = new Vector3(linearColor.r, linearColor.g, linearColor.b);
            if (i == Capacity || !Finite(localPosition) || !Finite(rgb) || rgb.x < 0 || rgb.y < 0 || rgb.z < 0 ||
                !Finite(rangeMetres) || rangeMetres <= 0 || !Finite(fullConeDegrees) ||
                fullConeDegrees < 0 || fullConeDegrees >= 180 || !Finite(localForward)) return false;
            Vector3 direction = fullConeDegrees == 0 ? Vector3.zero : localForward.normalized;
            if (fullConeDegrees > 0 && (!Finite(direction) || direction.sqrMagnitude < 0.99f)) return false;
            // Keep extreme third-party HDR inputs in the half-float cloud buffer's range.
            Vector3 energy = Vector3.Min(rgb * (0.12f * intensity), Vector3.one * 64f);
            if (energy == Vector3.zero) return false;
            samples[i] = new Sample { Anchor = anchor, Slot = slot, Position = localPosition,
                Forward = direction, Range = rangeMetres * 0.001f, Angle = fullConeDegrees, Energy = energy };
            if (i == count) ++count;
            return true;
        }

        private static bool ReachesDeck(PlanetView view, Vector3 offset, float range)
        {
            Vector3 lamp = view.AtmosphereFrame.MultiplyVector(view.CameraPosKm) + offset;
            float height = lamp.magnitude - view.RadiusKm;
            float scale = view.RadiusKm / 6371f;
            for (int i = 0; i < view.Volumes.Count; ++i)
            {
                var layer = view.Volumes[i];
                if (layer == null) continue;
                float top = layer.BottomKm + Mathf.Max(0.05f, layer.ThicknessKm)
                    + VolumeCloudPass.CrownKm(view.Volumes, layer);
                if (height + range >= layer.BottomKm - 0.002f && height - range <= top + 0.002f) return true;
                // Only local rainbands can lower the base or raise the top.
                // Do not force a history refresh on every clear runway.
                var flat = layer.Flat;
                if (!flat.NativeAtlas || !flat.AnnualWeather || flat.Cirrus ||
                    height + range < 0.12f * scale - 0.002f || height - range > 20.3f * scale + 0.002f) continue;
                double time = flat.ForecastTime(view.Time);
                Vector3 local = PlanetPasses.LayerMatrix(view, flat).MultiplyVector(lamp);
                int storms = EarthWeather.CycloneCount(time);
                for (int j = 0; j < storms; ++j)
                {
                    Vector4 c = EarthWeather.Cyclone(time, j, out Vector4 data);
                    if (c.w <= 18) continue;
                    float radius = Mathf.Max(710 * scale, 4.5f * data.x * view.RadiusKm + 28 * scale);
                    float bound = radius + range + 12 * scale;
                    if ((local - (Vector3)c * (6381 * scale)).sqrMagnitude <= bound * bound) return true;
                }
            }
            return false;
        }

        internal static bool Bind(CommandBuffer cb, Camera camera, PlanetView view, int budget)
        {
            if (count == 0) return false;
            if (frame != Time.frameCount || owner == null || owner != FlightGlobals.ActiveVessel ||
                !owner.loaded || owner.packed)
            {
                Reset();
                return false;
            }
            int limit = budget < 70 ? 2 : MaxVisible;
            int used = 0;
            GeometryUtility.CalculateFrustumPlanes(camera, planes);
            Vector3 eye = camera.transform.position;
            for (int i = 0; i < count; ++i)
            {
                var s = samples[i];
                if (!s.Anchor || !s.Anchor.gameObject.activeInHierarchy) continue;
                Vector3 point = s.Anchor.TransformPoint(s.Position);
                Vector3 relative = view.AtmosphereFrame.MultiplyVector((point - eye) * 0.001f);
                if (!Finite(relative) || !ReachesDeck(view, relative, s.Range)) continue;
                // The far camera owns sky even inside its near plane. Use side planes only.
                bool outside = false;
                for (int j = 0; j < 4; ++j)
                    if (planes[j].GetDistanceToPoint(point) < -1000f * s.Range) { outside = true; break; }
                if (outside) continue;
                Vector3 axis = view.AtmosphereFrame.MultiplyVector(s.Anchor.TransformDirection(s.Forward)).normalized;
                if (!Finite(axis)) continue;
                float distance = relative.magnitude;
                float rank = s.Range / (distance + s.Range) + (s.Angle == 0 ? 2 : 0);
                int at = 0;
                while (at < used && ranks[at] >= rank) ++at;
                if (at == limit) continue;
                if (used < limit) ++used;
                for (int k = used - 1; k > at; --k)
                {
                    ranks[k] = ranks[k - 1];
                    positions[k] = positions[k - 1];
                    axes[k] = axes[k - 1];
                    colours[k] = colours[k - 1];
                }
                ranks[at] = rank;
                float half = 0.5f * Mathf.Deg2Rad * s.Angle;
                float outer = s.Angle == 0 ? -1 : Mathf.Cos(half);
                float edge = 1f / Mathf.Max(1e-6f, Mathf.Cos(half * 0.76f) - outer);
                positions[at] = new Vector4(relative.x, relative.y, relative.z, s.Range);
                axes[at] = new Vector4(axis.x, axis.y, axis.z, outer);
                colours[at] = new Vector4(s.Energy.x, s.Energy.y, s.Energy.z, edge);
            }
            if (used == 0) return false;
            float near = float.MaxValue, far = 0;
            for (int i = 0; i < used; ++i)
            {
                float d = ((Vector3)positions[i]).magnitude;
                near = Mathf.Min(near, d - positions[i].w);
                far = Mathf.Max(far, d + positions[i].w);
            }
            cb.SetGlobalVectorArray(positionId, positions);
            cb.SetGlobalVectorArray(axisId, axes);
            cb.SetGlobalVectorArray(colourId, colours);
            cb.SetGlobalVector(window, new Vector4(near, far, used, 0));
            return true;
        }

        internal static void Unbind(CommandBuffer cb) => cb.SetGlobalVector(window, Vector4.zero);
    }
}
