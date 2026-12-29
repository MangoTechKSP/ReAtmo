using System;
using System.Collections.Generic;
using ReAtmo.Atmosphere;
using ReAtmo.Config;
using ReAtmo.RenderCore;
using ReAtmo.Rendering;
using ReAtmo.Settings;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Flares
{
    public static class SunFlareStyles
    {
        private static readonly Dictionary<BodyConfig, SunFlareStyle> profiles = new Dictionary<BodyConfig, SunFlareStyle>();

        public static void Clear() => profiles.Clear();

        public static SunFlareStyle For(BodyConfig config)
        {
            if (config?.SunFlare == null) return null;
            if (profiles.TryGetValue(config, out var profile)) return profile;

            ConfigNode root = config.SunFlare;
            profile = new SunFlareStyle();
            float Read(string section, string key, float fallback, float low = 0, float high = 8)
            {
                ConfigNode node = section == null ? root : root.GetNode(section);
                return Mathf.Clamp(MediumBuilder.Float(node?.GetValue(key), fallback), low, high);
            }

            var color = MediumBuilder.Vec3(root.GetValue("color"), (Vector4)profile.Color);
            profile.Color = new Color(color.x, color.y, color.z);
            profile.Intensity = Read(null, "intensity", profile.Intensity);
            profile.Size = Read(null, "size", profile.Size, 0.05f, 6);
            profile.DistanceFalloff = Read(null, "distanceFalloff", profile.DistanceFalloff, 0, 1);
            profile.Glow = Read("GLOW", "strength", profile.Glow);
            profile.Rays = Read("GLOW", "rays", profile.Rays);
            profile.Spikes = Mathf.RoundToInt(Read("SPIKES", "count", profile.Spikes, 0, 32));
            profile.SpikeIntensity = Read("SPIKES", "strength", profile.SpikeIntensity);
            profile.SpikeLength = Read("SPIKES", "length", profile.SpikeLength, 0.01f, 1.2f);
            profile.SpikeRotation = Read("SPIKES", "rotation", profile.SpikeRotation, -360, 360);
            profile.Ghosts = Read("GHOSTS", "strength", profile.Ghosts);
            profile.GhostSize = Read("GHOSTS", "size", profile.GhostSize, 0.05f, 6);
            profile.Blades = Mathf.RoundToInt(Read("GHOSTS", "blades", profile.Blades, 0, 16));
            profile.Halo = Read("HALO", "strength", profile.Halo);
            profile.HaloRadius = Read("HALO", "radius", profile.HaloRadius, 0.02f, 0.9f);
            profile.Streak = Read("STREAK", "strength", profile.Streak);
            profile.StreakLength = Read("STREAK", "length", profile.StreakLength, 0.02f, 1.2f);
            profiles.Add(config, profile);
            return profile;
        }

        public static SunFlareStyle Primary()
        {
            string star = Planetarium.fetch?.Sun?.bodyName;
            return (star == null ? null : For(ConfigDatabase.Resolve(star))) ?? For(ConfigDatabase.Resolve("Sun"));
        }
    }

    public sealed class SunFlareFeature : RenderFeature
    {
        public override string Id => "sunflare";
        public override int Order => 900;
        private FloatSetting gain;
        private IntSetting taps;
        private ChoiceSetting reflections;
        private BoolSetting discDetail, diffraction, fineRings, irisHalo, sensorBloom, clouds, exhaustFlare, lightFlare;
        private BoolSetting farOcclusion, refraction;
        private readonly LensDepthAtlas farDepth = new LensDepthAtlas();
        private int farLamps, farNozzles;
        private readonly VesselLightFlares lamps = new VesselLightFlares();
        private Material lens, flatClouds, volumetricClouds;
        private readonly SunFlareView emitter = new SunFlareView();
        internal bool CanReplaceFlare => IsRunning && lens != null;
        internal bool NeedsEngineSnapshot => CanReplaceFlare && exhaustFlare.Value && ReAtmoScene.LocalPassActive && !ReAtmoScene.View.InCabin;
        private readonly PlumeFlares plumes = new PlumeFlares();
        private readonly SunFlareStyle nozzleLens = SunFlareStyle.CreatePlume();

        public override void DeclareSettings(SettingsBuilder builder)
        {
            gain = builder.Float("intensity", 1, 0.1f, 2.5f);
            taps = builder.Int("depthTaps", 12, 1, 16, 4, 8, 12, 16);
            reflections = builder.Choice("ghosts", new[] { "opt_ghosts_off", "opt_ghosts_few", "opt_ghosts_all" }, 2, 0, 1, 2, 2);
            discDetail = builder.Bool("discDetail", true, false, true, true, true);
            diffraction = builder.Bool("spikes", true);
            fineRings = builder.Bool("rays", true, false, true, true, true);
            irisHalo = builder.Bool("halo", true, false, true, true, true);
            sensorBloom = builder.Bool("streak", true, false, false, true, true);
            clouds = builder.Bool("cloudOcclusion", true, false, true, true, true);
            farOcclusion = builder.Bool("farOcclusion", true);
            refraction = builder.Bool("refraction", true);
            exhaustFlare = builder.Bool("exhaustFlare", true, false, true, true, true);
            lightFlare = builder.Bool("lightFlare", true, false, true, true, true);
        }

        public override void Create()
        {
            if (!PlatformCaps.FloatRenderTargets) return;
            lens = ShaderLibrary.CreateMaterial(SunFlarePass.FlareShader);
            flatClouds = ShaderLibrary.CreateMaterial(PlanetPasses.FlatCloudShader);
            volumetricClouds = ShaderLibrary.CreateMaterial(VolumeCloudPass.ShaderName);
        }

        public override void Destroy()
        {
            UnityEngine.Object.Destroy(lens);
            UnityEngine.Object.Destroy(flatClouds);
            UnityEngine.Object.Destroy(volumetricClouds);
            lens = flatClouds = volumetricClouds = null;
            emitter.Clouds.Clear();
            lamps.Clear();
            farDepth.Release();
            SunFlareStyles.Clear();
        }

        public override void OnShadersReloaded()
        {
            Destroy();
            Create();
        }

        public override void FrameUpdate()
        {
            if (!farOcclusion.Value || !ReAtmoScene.FarCameraActive) farDepth.Release();
        }

        public override bool AcceptsCamera(CameraKind kind) =>
            kind == CameraKind.Menu || kind == CameraKind.Scaled || kind == CameraKind.Local || kind == CameraKind.LocalFar;

        public override void Render(RenderContext context)
        {
            CameraKind kind = context.Kind;
            bool far = kind == CameraKind.LocalFar;
            bool local = kind == CameraKind.Local || far;
            bool menu = kind == CameraKind.Menu;
            if (lens == null || (!menu && local != ReAtmoScene.LocalPassActive)) return;
            Camera camera = context.Camera;
            if (far && (!farOcclusion.Value || camera!=ReAtmoScene.FarCamera ||
                ReAtmoScene.LocalCamera==null || camera.orthographic || lens.passCount<3)) return;
            if (far)
            {
                farDepth.Begin(camera, ReAtmoScene.LocalCamera, context.Frame.FrameIndex);
                farLamps = farNozzles = 0;
            }
            bool paired = kind == CameraKind.Local && farOcclusion.Value &&
                farDepth.Matches(ReAtmoScene.FarCamera, camera, context.Frame.FrameIndex);
            var planets = PlanetCollector.For(context);
            if (local && planets.Count > 0 && planets[0].BelowWater) return;

            var atmosphere = FeatureRegistry.Get<AtmosphereFeature>();
            PassSettings settings = atmosphere != null ? atmosphere.BuildSettings(camera) : new PassSettings
            {
                Steps = 16, Exposure = 10, HdrTarget = camera.allowHDR,
                GammaTarget = QualitySettings.activeColorSpace == ColorSpace.Gamma
            };
            var controls = new FlareSettings
            {
                Intensity = gain.Value, GhostCount = reflections.Value * 4, Spikes = diffraction.Value,
                ResolveDisc = discDetail.Value, Rays = fineRings.Value, Halo = irisHalo.Value, Streak = sensorBloom.Value,
                DepthTaps = Mathf.Max(1, Mathf.RoundToInt(taps.Value * settings.WorkScale)), HdrGain = 1
            };
            bool cabin = local && ReAtmoScene.View.InCabin;
            if (cabin) ReAtmoScene.View.FilterLens(ref controls);
            CommandBuffer buffer = null;
            bool OnScreen(out Vector2 screen, out float edge)
            {
                bool inFront = SunFlarePass.Project(context.Frame.View, context.Frame.Projection, emitter.Direction, out screen);
                edge = inFront ? SunFlarePass.EdgeFade(screen) : 0;
                return edge > 0;
            }
            void Submit(Vector2 screen, float edge, int key = 0)
            {
                if (emitter.Visibility < 0.0001f) return;
                if (far)
                {
                    if (emitter.EyeDepth > 0 && emitter.EyeDepth < camera.nearClipPlane) return;
                    context.RequireDepth();
                    if (buffer == null) buffer = context.CameraBuffer(InjectionPoint.AfterTransparent, settings);
                    farDepth.Capture(buffer,lens,emitter,key,screen);
                    return;
                }
                emitter.FarMask = null;
                if (paired)
                {
                    farDepth.Bind(emitter,key);
                    if (emitter.EyeDepth >= ReAtmoScene.FarCamera.nearClipPlane && emitter.FarMask == null) return;
                }
                emitter.Air = atmosphere?.IsRunning == true ? SunFlarePass.FindAir(planets, emitter.Direction, emitter.SourceDistance) : null;
                emitter.Clouds.Clear();
                if (clouds.Value)
                    foreach (PlanetView planet in planets)
                        if (SunFlarePass.CloudsInRange(planet, emitter.Direction, emitter.SourceDistance, emitter.AngularRadius))
                            emitter.Clouds.Add(planet);
                if (emitter.UseDepth) context.RequireDepth();
                if (buffer == null) buffer = context.CameraBuffer(InjectionPoint.AfterTransparent, settings);
                SunFlarePass.DrawProjected(buffer, lens, flatClouds, volumetricClouds,
                    emitter, camera, settings, controls, screen, edge);
            }

            emitter.ResetLimbs();
            emitter.UseDepth = menu || local;
            emitter.EyeDepth = 0;
            emitter.VerticalScale = 1;
            emitter.ApparentUp = Vector3.zero;
            emitter.SourceDistance = 0;
            emitter.Visibility = emitter.Brightness = 1;
            if (menu)
            {
                var sun = MenuScene.SunLight;
                emitter.Style = SunFlareStyles.Primary();
                if (sun == null || emitter.Style == null) return;
                emitter.Direction = -sun.transform.forward;
                emitter.AngularRadius = 0.0192f;
                if (!OnScreen(out Vector2 screen, out float edge)) return;
                foreach (var planet in planets)
                {
                    if (!planet.AtmosphereFrame.Equals(Matrix4x4.identity))
                    {
                        if (emitter.AddSpheroid(-planet.CameraPosKm,planet.RadiusKm,planet.AtmosphereFrame,
                            emitter.Direction,SunFlarePass.CameraUp(camera),emitter.AngularRadius)) return;
                        continue;
                    }
                    emitter.Visibility *= Occlusion(-planet.CameraPosKm, emitter.Direction, planet.RadiusKm, emitter.AngularRadius, camera);
                }
                if (emitter.HasCurves && emitter.Visibility > 0) emitter.Visibility = emitter.TransitVisibility();
                Submit(screen, edge);
                return;
            }

            Vector3d position = context.Frame.LocalPosition;
            CelestialBody sunBody = Planetarium.fetch?.Sun;
            CelestialBody home = FlightGlobals.GetHomeBody();
            var bodies = BodyRegistry.All;
            for (int i = 0; i < bodies.Count; i++)
            {
                var body = bodies[i];
                if (body.Body == null) continue;
                var profile = SunFlareStyles.For(body.Config);
                if (profile == null) continue;
                Vector3d vector = body.Body.position - position;
                double distance = vector.magnitude;
                if (distance <= body.Radius) continue;
                Vector3d direction = vector / distance;
                emitter.Style = profile;
                emitter.Direction = direction;
                emitter.AngularRadius = (float)Math.Asin(body.Radius / distance);
                emitter.VerticalScale = 1;
                emitter.ApparentUp = Vector3.zero;
                CelestialBody refractor = null;
                if (refraction.Value && atmosphere?.IsRunning == true)
                {
                    var air = SunFlarePass.FindAir(planets, emitter.Direction);
                    if (air != null)
                    {
                        for (int n = 0; n < bodies.Count; n++)
                        {
                            var source = bodies[n].Body;
                            if (source == null || source.bodyName != air.Name) continue;
                            if (SolarRefraction.Apply(emitter, air, (float)source.atmospherePressureSeaLevel))
                                refractor = source;
                            break;
                        }
                    }
                }
                if (!OnScreen(out Vector2 screen, out float edge)) continue;
                if (far) { Submit(screen, edge, i); continue; }
                double baseline = home == null || sunBody == null ? distance : (home.position - sunBody.position).magnitude;
                emitter.Brightness = Mathf.Clamp((float)Math.Pow(Math.Max(1, baseline) / distance, 2 * profile.DistanceFalloff), 0.015f, 8);
                emitter.ResetLimbs();
                emitter.Visibility = StarVisibility(position, direction, distance, emitter.AngularRadius, i, camera, refractor);
                Submit(screen, edge, i);
            }

            if (!local) return;
            if (cabin)
            {
                // Finish the paired solar depth capture even without local
                // lamp and engine emitters. The near pass still consumes it.
                if (far) farDepth.End(buffer);
                return;
            }
            PlanetView sea = planets.Count > 0 && planets[0].OceanOrigin.w > 0 ? planets[0] : null;
            emitter.VerticalScale = 1;
            emitter.ApparentUp = Vector3.zero;
            if (exhaustFlare.Value) SubmitNozzle();
            if (lightFlare.Value)
            {
                int count = paired ? farLamps : lamps.Collect(context.Frame, settings.WorkScale, sea, far);
                if (far) farLamps = count;
                for (int i = 0; i < count; i++)
                {
                    lamps.SetSource(i, emitter, out Vector2 lampScreen, out float lampEdge);
                    Submit(lampScreen, lampEdge, -3-i);
                }
            }
            else lamps.Clear();
            if (far) farDepth.End(buffer);

            void SubmitNozzle()
            {
                var engine = FeatureRegistry.Get<EnvironmentFeature>()?.ActiveEngines;
                int count = paired ? farNozzles : plumes.Collect(engine, context.Frame, settings.WorkScale, sea, far);
                if (far) farNozzles = count;
                for (int i = 0; i < count; i++)
                {
                    plumes.SetSource(i, nozzleLens, emitter, out Vector2 screen, out float edge);
                    Submit(screen, edge, -1-i);
                }
            }
        }

        private float StarVisibility(Vector3d position, Vector3d direction, double distance, double lightRadius, int star, Camera camera, CelestialBody refractor)
        {
            var bodies = BodyRegistry.All;
            float clear = 1;
            int first = -1;
            EclipseUnion eclipse = null;
            for (int n = 0; n < bodies.Count; n++)
            {
                if (n == star || bodies[n].Body == null) continue;
                Vector3d rel = bodies[n].Body.position - position;
                if (rel.sqrMagnitude >= distance * distance) continue;
                // Distant eclipsers share the apparent displacement of the
                // star. The local planet clips its flattened, lifted image.
                bool localLimb = bodies[n].Body == refractor;
                float candidate = localLimb
                    ? Occlusion(rel, ((Vector3d)emitter.Direction).normalized, bodies[n].Radius,
                        lightRadius * emitter.VerticalScale, camera, bodies[n])
                    : Occlusion(rel, direction, bodies[n].Radius, lightRadius, camera, bodies[n]);
                if (candidate >= 1) continue;
                if (candidate <= 0) return 0;
                if (candidate < clear) clear = candidate;
                if (first < 0) { first = n; continue; }
                if (eclipse == null)
                {
                    var initial = bodies[first];
                    eclipse = EclipseUnion.Begin(direction, lightRadius);
                    eclipse.Add(initial.Body.position-position, initial.Radius);
                }
                eclipse.Add(rel, bodies[n].Radius);
            }
            if (emitter.HasCurves) return emitter.TransitVisibility();
            return eclipse == null ? clear : eclipse.Visible(clear);
        }

        private float Occlusion(Vector3d center, Vector3d towardLight, double radius, double lightRadius, Camera camera, BodyBinding body = null)
        {
            double ahead = Vector3d.Dot(center, towardLight);
            double distance = center.magnitude;
            if (!(distance > 0) || !(radius > 0)) return 1;
            // An oblate limb can cross a sight line even if the centre
            // lies behind the eye. Exclude only bodies entirely behind it.
            double bound = radius / 0.75;
            if (ahead < -bound-distance*lightRadius) return 1;
            Vector3d cross = Vector3d.Cross(center, towardLight);
            double across2 = cross.sqrMagnitude;
            double margin = bound + distance * (lightRadius + 1e-7);
            if (across2 > margin * margin) return 1;
            if (body != null && body.ScaledRenderer != null)
            {
                var frame = PlanetCollector.LensFrame(body);
                if (!frame.Equals(Matrix4x4.identity))
                    return emitter.AddSpheroid(center.x,center.y,center.z,radius,frame,(Vector3)towardLight,
                        SunFlarePass.CameraUp(camera),lightRadius) ? 0 : 1;
            }
            if (ahead < -distance * lightRadius) return 1;
            double sine = Math.Min(1, radius / distance);
            // Overlapping discs require sin(separation) <= sin(body angle) + light angle.
            // Compare squared lengths, allowing for roundoff and the minimum light radius.
            double limit = sine + lightRadius + 1e-8;
            if (across2 > limit * limit * (across2 + ahead * ahead)) return 1;
            double angle = Math.Atan2(Math.Sqrt(across2), ahead);
            double angular = Math.Asin(sine);
            float visibility = SunFlarePass.DiscVisibility(angle, lightRadius, angular);
            if (visibility > 0 && visibility < 1)
            {
                Vector3 axis = towardLight;
                Vector3 tangent = Vector3d.Cross(towardLight, cross).normalized;
                Vector3 right = Vector3.Cross(SunFlarePass.CameraUp(camera), axis).normalized;
                Vector3 up = Vector3.Cross(axis, right);
                Vector2 plane = new Vector2(Vector3.Dot(tangent, right), Vector3.Dot(tangent, up));
                emitter.AddLimb(plane.normalized, angle / lightRadius, angular / lightRadius);
            }
            return visibility;
        }
    }
}
