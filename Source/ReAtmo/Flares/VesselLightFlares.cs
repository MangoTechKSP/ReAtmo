using System.Collections.Generic;
using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo.Flares
{
    // Only lights bound by an exterior part's ModuleLight are candidates.
    // The component list is stable across dimming, blinking and gimbal motion.
    internal sealed class VesselLightFlares
    {
        struct Lamp
        {
            public ModuleLight Module;
            public Light Light;
            public Transform Transform;
        }

        struct Source
        {
            public Vector3 Offset, Direction;
            public Vector2 Screen;
            public Color Tint;
            public float Range, Depth, Angle, Power, Edge;
            public float Score => Power * Edge;
        }

        readonly List<Lamp> lamps = new List<Lamp>(8);
        readonly Source[] sources = new Source[2];
        readonly SunFlareStyle optics = new SunFlareStyle
        {
            Size = 0.32f, Glow = 0.63f, Rays = 0.10f, SpikeIntensity = 0.11f,
            Ghosts = 0.055f, Halo = 0.035f, Streak = 0.08f
        };
        Vessel owner;
        int parts, count;
        float refresh;

        internal void Clear()
        {
            lamps.Clear();
            owner = null;
            parts = count = 0;
        }

        void Add(ModuleLight module, Light light)
        {
            if (light == null) return;
            var tr = light.transform;
            Part part = module.part;
            if (part == null || !tr.IsChildOf(part.transform) ||
                (part.internalModel != null && tr.IsChildOf(part.internalModel.transform))) return;
            for (int i = 0; i < lamps.Count; i++)
                if (lamps[i].Light == light) return;
            lamps.Add(new Lamp { Module = module, Light = light, Transform = tr });
        }

        void Refresh(Vessel craft)
        {
            if (owner == craft && parts == craft.parts.Count && Time.unscaledTime < refresh) return;
            owner = craft;
            parts = craft.parts.Count;
            refresh = Time.unscaledTime + 1.5f;
            lamps.Clear();
            for (int i = 0; i < parts; i++)
            {
                var part = craft.parts[i];
                if (part == null) continue;
                var modules = part.Modules;
                for (int j = 0; j < modules.Count; j++)
                {
                    if (!(modules[j] is ModuleLight module) || module == null) continue;
                    var lights = module.lights;
                    if (lights != null)
                        for (int k = 0; k < lights.Count; k++) Add(module, lights[k]);
                    // Multi-colour fixtures can have individually named light transforms.
                    var extra = module.lightsList;
                    if (extra == null) continue;
                    for (int k = 0; k < extra.Count; k++)
                    {
                        Transform tr = extra[k]?.lightTransform;
                        if (tr != null) Add(module, tr.GetComponent<Light>());
                    }
                }
            }
        }

        // Keep the resolved bulb position for the depth probe. Averaging two
        // adjacent transforms could put the probe inside an opaque support.
        void Consider(Source source, int limit, float pixel)
        {
            int weakest = 0;
            for (int i = 0; i < count; i++)
            {
                Source old = sources[i];
                float separation = Mathf.Min(0.24f, 0.055f + pixel * source.Range);
                float angle = Mathf.Max(1.5f * pixel, source.Angle + old.Angle);
                if ((source.Offset - old.Offset).sqrMagnitude < separation * separation &&
                    (source.Direction - old.Direction).sqrMagnitude < angle * angle)
                {
                    Source group = source.Score > old.Score ? source : old;
                    float sum = source.Power + old.Power;
                    group.Tint = Color.Lerp(old.Tint, source.Tint, source.Power / sum);
                    group.Power = Mathf.Min(0.55f, sum);
                    sources[i] = group;
                    return;
                }
                if (old.Score < sources[weakest].Score) weakest = i;
            }
            if (count < limit) sources[count++] = source;
            else if (source.Score > sources[weakest].Score) sources[weakest] = source;
        }

        internal int Collect(FrameContext frame, float budget, PlanetView sea = null, bool paired = false)
        {
            count = 0;
            var camera = frame.Camera;
            Vessel craft = FlightGlobals.ActiveVessel;
            if (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || craft == null || !craft.loaded ||
                craft.packed || craft.isEVA || craft.mainBody == null || camera.orthographic)
            {
                if (lamps.Count != 0 || owner != null) Clear();
                return 0;
            }
            var manager = CameraManager.Instance;
            if (manager != null && (manager.currentCameraMode == CameraManager.CameraMode.IVA ||
                manager.currentCameraMode == CameraManager.CameraMode.Internal ||
                manager.currentCameraMode == CameraManager.CameraMode.Map)) return 0;
            bool ocean = craft.mainBody.ocean;
            if (ocean && frame.MainBody == craft.mainBody && (sea == null ? frame.CameraAltitude < 0 : sea.BelowWater)) return 0;
            Refresh(craft);
            if (lamps.Count == 0) return 0;
            float near = Mathf.Max(camera.nearClipPlane, 0.16f);
            float far = Mathf.Min(camera.farClipPlane, 420f);
            if (paired) near = Mathf.Max(ReAtmoScene.LocalCamera.nearClipPlane,0.16f);
            else if (ReAtmoScene.FarCamera != null) far = Mathf.Min(far, ReAtmoScene.FarCamera.nearClipPlane);
            float pixel = PlanetPasses.PixelAngle(camera);
            int limit = budget < 0.8f ? 1 : 2;
            int mask = camera.cullingMask;
            int nearMask = paired ? ReAtmoScene.LocalCamera.cullingMask : mask;
            float split = paired ? camera.nearClipPlane : 0;
            for (int i = 0; i < lamps.Count; i++)
            {
                Lamp lamp = lamps[i];
                var module = lamp.Module;
                if (module == null || !module.isOn || !module.castLight || !module.isEnabled ||
                    !module.isActiveAndEnabled || module.part == null || module.part.vessel != craft) continue;
                Light light = lamp.Light;
                if (light == null || !light.isActiveAndEnabled) continue;
                LightType type = light.type;
                if (type != LightType.Spot && type != LightType.Point) continue;
                float intensity = light.intensity, reach = light.range;
                if (!(intensity > 0.001f && reach > 0)) continue;
                Vector3 position = lamp.Transform.position;
                Vector3 offset = position - frame.WorldPosition;
                float d2 = offset.sqrMagnitude;
                float horizon = Mathf.Clamp(reach * 4, 22, 420);
                if (!(d2 > 0.16f && d2 < horizon*horizon)) continue;
                float depth = -frame.View.MultiplyVector(offset).z;
                if (!(depth > near && depth < far)) continue;
                if (((depth<split ? nearMask : mask) & (1 << light.gameObject.layer)) == 0) continue;
                float distance = Mathf.Sqrt(d2);
                Vector3 direction = offset / distance;
                float beam = 1;
                if (type == LightType.Spot)
                {
                    float cosine = -Vector3.Dot(lamp.Transform.forward, direction);
                    float outer = Mathf.Cos(light.spotAngle * 0.5f * Mathf.Deg2Rad);
                    if (!(cosine > outer)) continue;
                    beam = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(outer, Mathf.Lerp(outer, 1, .45f), cosine));
                }
                if (!SunFlarePass.Project(frame.View, frame.Projection, direction, out Vector2 screen)) continue;
                // Off-frame sources have no reliable camera depth for occlusion.
                float edge = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.93f, 1, Mathf.Max(Mathf.Abs(screen.x), Mathf.Abs(screen.y))));
                if (edge <= 0) continue;
                if (ocean && frame.CameraAltitude <= distance + 12)
                {
                    double altitude = craft.mainBody.GetAltitude(position);
                    if (sea == null ? altitude < 0 : sea.SubmergedSource(offset, altitude)) continue;
                }
                Color tint = light.color;
                float peak = tint.maxColorComponent;
                if (!(peak > 0.001f && peak < 65536)) continue;
                float scale = Mathf.Clamp(reach * 0.38f, 5, 60);
                float energy = Mathf.Min(8, intensity * peak) * beam / (1 + d2/(scale*scale));
                float power = 0.55f * energy / (1 + energy);
                power *= Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.4f, 1.2f, distance));
                power *= 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.65f*horizon, horizon, distance));
                if (!(power * edge > 0.002f)) continue;
                Consider(new Source { Offset = offset, Direction = direction, Screen = screen,
                    Tint = tint / peak, Depth = depth, Range = distance, Edge = edge, Power = power,
                    Angle = Mathf.Clamp((type == LightType.Spot ? .07f : .045f) / distance, .00035f, .024f) }, limit, pixel);
            }
            return count;
        }

        internal void SetSource(int index, SunFlareView view, out Vector2 screen, out float edge)
        {
            Source s = sources[index];
            optics.Color = s.Tint;
            view.Style = optics;
            view.Direction = s.Direction;
            view.EyeDepth = s.Depth;
            view.SourceDistance = s.Range;
            view.AngularRadius = s.Angle;
            view.Brightness = s.Power;
            view.Visibility = 1;
            view.UseDepth = true;
            screen = s.Screen;
            edge = s.Edge;
        }
    }
}
