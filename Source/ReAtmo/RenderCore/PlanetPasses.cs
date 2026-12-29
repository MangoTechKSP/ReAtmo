using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    /// <summary>Per-frame options of the planet passes.</summary>
    public struct PassSettings
    {
        /// <summary>Samples per pixel along the view ray.</summary>
        public int Steps;
        public float WorkFraction;
        public float WorkScale => WorkFraction > 0 ? Mathf.Clamp(WorkFraction, 0.5f, 1f) : 1f;
        /// <summary>0 = regular sample spacing, 1 = fully dithered.</summary>
        public float Jitter;
        public float Exposure;
        public float AuroraGain;
        /// <summary>The camera target stores gamma-encoded colour.</summary>
        public bool GammaTarget;
        public bool HdrTarget;
        public bool DisableOceanSpectrum, DisableSeaReflections;
        public bool DisableDropletOptics, DisableIcePillars;
        public bool IceHalo, CloudCorona;
        public bool? CloudGlory;
        internal bool DrawCloudGlory => CloudGlory ?? !DisableDropletOptics;
        /// <summary>Combine through a copy of the scene (accurate) rather than fixed-function blending.</summary>
        public bool ExactComposite;
        public bool FlipRays;
        public bool FlipCopy;
        /// <summary>Allow bounded rasterization on the scaled and menu camera targets.</summary>
        public bool ScissorDistantBodies;
        /// <summary>Clouds darken the surface underneath.</summary>
        public bool CloudShadows;
        /// <summary>Generate small-scale billows on cloud edges (the costlier part of the cloud pass).</summary>
        public bool CloudDetail;
    }

    /// <summary>
    /// Appends the planet passes to a command buffer: 2D cloud shells, then atmospheric scattering.
    /// Both are fullscreen passes that intersect view rays with the planet analytically.
    /// </summary>
    public static class PlanetPasses
    {
        public const string AtmosphereShader = "ReAtmo/Atmosphere/Composite";
        public const string TornadoShader = "ReAtmo/Atmosphere/Tornado";
        public const string BlastShader = "ReAtmo/Atmosphere/Blast";
        public const string PlasmaShader = "ReAtmo/Atmosphere/EntryPlasma";
        public const string FlatCloudShader = "ReAtmo/Clouds/Flat";

        // One block reused by every draw; a command buffer copies its contents when the draw is added.
        internal static readonly MaterialPropertyBlock block = new MaterialPropertyBlock();

        /// <summary>Camera-wide values. Call once per command buffer before any draw.</summary>
        public static void SetCamera(CommandBuffer cb, Camera cam, PassSettings s)
        {
            cb.SetGlobalMatrix(ShaderIds.InvProj, cam.projectionMatrix.inverse);
            cb.SetGlobalMatrix(ShaderIds.CamToWorld, cam.cameraToWorldMatrix);
            cb.SetGlobalVector(ShaderIds.Flip, new Vector4(s.FlipRays ? -1f : 1f, s.FlipCopy ? 1f : 0f, 0f, 0f));
            cb.SetGlobalFloat(ShaderIds.IcePillars, s.DisableIcePillars ? 0f : 1f);
        }

        /// <summary>Angular size of one pixel, radians.</summary>
        public static float PixelAngle(Camera cam)
        {
            return 2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, cam.pixelHeight);
        }

        /// <summary>Whether any part of the planet (with its atmosphere and clouds) can be on screen and is big enough to matter.</summary>
        public static bool IsVisible(PlanetView pv, Camera cam) => IsVisible(pv,cam,0);

        public static bool IsVisible(PlanetView pv, Camera cam, float flatCloudRadius)
        {
            float outer = Mathf.Max(pv.OuterRadiusKm,flatCloudRadius);
            if (!pv.AtmosphereFrame.Equals(Matrix4x4.identity))
            {
                Matrix4x4 inverse;
                if (!TryInverseFrame(pv.AtmosphereFrame, out inverse)) return true;
                // The largest eigenvalue of B B^T is bounded by its maximum absolute
                // row sum. B = frame inverse, so its largest stretch bounds every limb.
                Vector3 x = inverse.GetRow(0), y = inverse.GetRow(1), z = inverse.GetRow(2);
                float xy = Mathf.Abs(Vector3.Dot(x, y)), xz = Mathf.Abs(Vector3.Dot(x, z));
                float yz = Mathf.Abs(Vector3.Dot(y, z));
                float bound = Mathf.Max(x.sqrMagnitude + xy + xz,
                    Mathf.Max(y.sqrMagnitude + xy + yz, z.sqrMagnitude + xz + yz));
                outer *= Mathf.Sqrt(bound) * 1.00001f;
            }
            float dist = pv.CameraPosKm.magnitude;
            if (!(dist > outer && dist < float.PositiveInfinity && outer >= 0)) return true;
            float angular = Mathf.Asin(Mathf.Clamp01(outer / dist));
            if (angular < 0.5f * PixelAngle(cam)) return false;

            float tanV = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float halfDiagonal = Mathf.Atan(tanV * Mathf.Sqrt(1f + cam.aspect * cam.aspect));
            Vector3 toPlanet = -pv.CameraPosKm / dist;
            float off = Mathf.Acos(Mathf.Clamp(Vector3.Dot(toPlanet, cam.transform.forward), -1f, 1f));
            return off - angular < halfDiagonal;
        }

        internal static void FillCommon(PlanetView pv, Camera cam, PassSettings s, bool flightLight=false)
        {
            block.Clear();
            if(pv.Terrain!=null)
            {
                block.SetTexture(ShaderIds.RV_Terrain,pv.Terrain);
                block.SetVector(ShaderIds.RV_East,pv.TerrainEast);
                block.SetVector(ShaderIds.RV_North,pv.TerrainNorth);
                block.SetVector(ShaderIds.RV_Relief,pv.TerrainRelief);
                block.SetFloat(ShaderIds.RV_TerrainShadows,pv.TerrainShadows?1:0);
            }

            AtmosphereMedium medium = pv.RenderMedium;
            medium.Apply(block, pv.UnitsToKm);
            if (pv.HasAtmosphere) pv.Luts.Apply(block);
            else AtmosphereLuts.ApplyVacuum(block);

            block.SetInt(ShaderIds.MaskCount,pv.ForegroundCount);
            if (pv.ForegroundCount>0) block.SetVectorArray(ShaderIds.RA_Masks,pv.Foreground);
            block.SetMatrix(ShaderIds.AtmosphereFrame, pv.AtmosphereFrame);
            // Per-body solar geometry must not depend on the optional cloud corona.
            float discSin = pv.SunDiscRadius > 0 ? pv.SunDiscRadius : pv.GloryFallbackDiscRadius;
            // Only the exact HDR pass divides in-scattering by ten. Blend
            // and LDR already apply their own display curve.
            // In exact HDR, shell emission and volumetric radiance have the
            // same conversion. Add the orbital term to the local one so the
            // transition cannot multiply both. SkyExposure affects air alone.
            bool flight = flightLight && s.HdrTarget && s.ExactComposite && pv.HasAtmosphere
                && pv.FlightView && !pv.MapView && !pv.RestoreMenuDaylight;
            float orbit = flight ? pv.OrbitalLightWeight() : 0;
            float daylight = 1f;
            if (s.HdrTarget && !pv.RestoreMenuDaylight &&
                ((pv.UseDepth && pv.UnitsToKm<=0.00101f) || (flight && pv.Name=="Earth")))
                daylight = medium.DaylightGain(pv.CameraPosKm,pv.SunDir);
            float cloudGain = daylight + 2.2f*orbit;
            float hdrSky = medium.HdrSkyGain;
            if (pv.MapView && s.HdrTarget && s.ExactComposite)
                hdrSky = Mathf.Min(10f, hdrSky * PlanetView.MapRadianceGain);
            else if (pv.RestoreMenuDaylight && s.HdrTarget && s.ExactComposite)
                // The menu model already has its own surface light. Calibrate
                // only the air and leave the thin grazing attenuation intact.
                hdrSky = Mathf.Min(10f, hdrSky * 3.6f);
            if (orbit>0) hdrSky *= (daylight + 3.65f*orbit)/cloudGain;
            block.SetVector(ShaderIds.SkyExposure, new Vector4(medium.SkyGain, hdrSky,
                pv.RestoreMenuDaylight ? 1f : 0f, discSin > 0 ? discSin : 0.00465f));
            Vector3 eye = pv.AtmosphereFrame.MultiplyVector(pv.CameraPosKm);
            block.SetVector(ShaderIds.CamPos, eye);
            block.SetFloat(ShaderIds.RA_OrbitalDay, orbit);
            bool blueSky = pv.Name == "Earth" || pv.Name == "Kerbin" || pv.Name == "Laythe";
            block.SetFloat(ShaderIds.RA_BlueSky, blueSky ? 1f : 0f);
            block.SetFloat(ShaderIds.RA_SurfaceLift, pv.MapView || pv.RestoreMenuDaylight || !s.ExactComposite
                ? 0f : medium.SurfaceLift(eye.magnitude));
            Vector4 sunDir = pv.AtmosphereFrame.MultiplyVector(pv.SunDir).normalized;
            // The extra component carries the source radius only for cloud diffraction.
            sunDir.w = s.CloudCorona ? pv.SunDiscRadius : 0;
            block.SetVector(ShaderIds.SunDir, sunDir);
            float exposure=s.Exposure*cloudGain;
            block.SetVector(ShaderIds.Sun, new Vector4(pv.SunColor.r, pv.SunColor.g, pv.SunColor.b, exposure));
            block.SetFloat(ShaderIds.DropletOptics, s.DisableDropletOptics ? 0 : 1);
            if (s.IceHalo) block.SetFloat(ShaderIds.IceHalo, 1);
            if (pv.ReflectedLight.w > 0)
            {
                Vector3 reflector = pv.AtmosphereFrame.MultiplyVector(pv.ReflectorDirection).normalized;
                block.SetVector(ShaderIds.RA_Reflector, new Vector4(reflector.x, reflector.y, reflector.z, pv.ReflectorDirection.w));
                block.SetVector(ShaderIds.RA_Reflected, pv.ReflectedLight);
            }
            block.SetVector(ShaderIds.Flags, new Vector4(
                pv.UseScaledTerrainDepth ? 2f : pv.UseDepth ? 1f : 0f,
                pv.ApplyBackground ? 1f : 0f,
                s.GammaTarget ? 1f : 0f,
                s.HdrTarget ? 1f : 0f));
            block.SetVector(ShaderIds.March, new Vector4(Mathf.Clamp(s.Steps, 4, 96), Mathf.Clamp01(s.Jitter), PixelAngle(cam),
                pv.UseMeshSurface ? 1f : 0f));
        }

        // Scaled and menu frames are centred linear maps with principal stretches
        // from 0.75 to 2. Reject malformed or ill-conditioned maps before cropping.
        private static bool TryInverseFrame(Matrix4x4 frame, out Matrix4x4 inverse)
        {
            inverse = default(Matrix4x4);
            if (frame.m03 != 0 || frame.m13 != 0 || frame.m23 != 0 || frame.m30 != 0 ||
                frame.m31 != 0 || frame.m32 != 0 || frame.m33 != 1) return false;
            float norm2 = frame.GetRow(0).sqrMagnitude + frame.GetRow(1).sqrMagnitude + frame.GetRow(2).sqrMagnitude;
            if (!(norm2 <= 12.01f && Mathf.Abs(frame.determinant) > 0.4f)) return false;
            inverse = frame.inverse;
            float inverseNorm2 = inverse.GetRow(0).sqrMagnitude + inverse.GetRow(1).sqrMagnitude + inverse.GetRow(2).sqrMagnitude;
            return inverseNorm2 > 0 && inverseNorm2 <= 5.34f;
        }

        // Both air and flat clouds discard outside the outer shell, including surface shadows.
        // Restrict only the main camera draws. Copies and auxiliary targets need their full viewport.
        internal static bool TryGetScissor(PlanetView pv, Camera cam, out Rect rect)
        {
            rect = default(Rect);
            if (pv.Surface.x != 0) return false;
            GraphicsDeviceType api = SystemInfo.graphicsDeviceType;
            if (api != GraphicsDeviceType.Direct3D11 && api != GraphicsDeviceType.Vulkan) return false;
            if (cam.cameraType != CameraType.Game || cam.orthographic || cam.stereoEnabled ||
                cam.allowDynamicResolution || !cam.rect.Equals(new Rect(0, 0, 1, 1))) return false;
            int w = cam.pixelWidth, h = cam.pixelHeight;
            if (w <= 0 || h <= 0 || cam.scaledPixelWidth != w || cam.scaledPixelHeight != h) return false;
            RenderTexture target = cam.targetTexture;
            if (target != null)
            {
                if (target.dimension != TextureDimension.Tex2D || target.useDynamicScale ||
                    target.width != w || target.height != h) return false;
            }
            else if (cam.targetDisplay != 0 || Screen.width != w || Screen.height != h) return false;

            // Fullscreen.hlsl unprojects with the CPU projection. Exclude skew, lens shift,
            // oblique near planes, extreme zoom and custom non-rigid view transforms.
            Matrix4x4 p = cam.projectionMatrix;
            if (!(p.m00 > 0.05f && p.m00 < 16 && p.m11 > 0.05f && p.m11 < 16 &&
                  p.m22 <= -1 && p.m23 < 0 && p.m32 == -1) ||
                p.m01 != 0 || p.m02 != 0 || p.m03 != 0 || p.m10 != 0 || p.m12 != 0 ||
                p.m13 != 0 || p.m20 != 0 || p.m21 != 0 || p.m30 != 0 || p.m31 != 0 || p.m33 != 0)
                return false;
            Matrix4x4 view = cam.cameraToWorldMatrix;
            view.m03 = view.m13 = view.m23 = 0;
            Matrix4x4 rotation = Matrix4x4.Rotate(cam.transform.rotation);
            rotation.SetColumn(2, -rotation.GetColumn(2));
            if (view != rotation) return false;
            Matrix4x4 worldToView = view.transpose;
            Vector3 c = worldToView.MultiplyVector(-pv.CameraPosKm);
            float z = -c.z, r = pv.OuterRadiusKm * 1.001f;
            if (!(r > 0 && z > 2 * r)) return false;
            float x = c.x / z;
            float ey = r, ez = r, dx = (0.5f * w) * p.m00;
            // Bound (cx +/- ex)/(z +/- ez) around cx/z using the nearest box face.
            if (!pv.AtmosphereFrame.Equals(Matrix4x4.identity))
            {
                Matrix4x4 inverse;
                if (!TryInverseFrame(pv.AtmosphereFrame, out inverse)) return false;
                // BuildPlanetRay maps the origin and direction into a sphere. Inverting
                // that map gives a view-space ellipsoid with support r * |row| on each axis.
                Matrix4x4 axes = worldToView * inverse;
                float ex = r * axes.GetRow(0).magnitude;
                ey *= axes.GetRow(1).magnitude;
                ez *= axes.GetRow(2).magnitude;
                if (!(z > 2 * ez)) return false;
                dx *= ex + Mathf.Abs(x) * ez;
            }
            else dx = dx * (1 + Mathf.Abs(x)) * r;
            dx /= z - ez;

            // Include both vertical orientations for projection and ray flips, with a pixel guard.
            float mid = (1 + p.m00 * x) * (0.5f * w);
            float dy = (0.5f * h) * p.m11 * (Mathf.Abs(c.y) + ey) / (z - ez);
            if (!(mid + dx >= 0 && mid - dx <= w && dy >= 0)) return false;
            int left = Mathf.FloorToInt(Mathf.Max(0, mid - dx - 4));
            int right = Mathf.CeilToInt(Mathf.Min(w, mid + dx + 4));
            int bottom = Mathf.FloorToInt(Mathf.Max(0, 0.5f * h - dy - 4));
            int clipWidth = right - left, clipHeight = h - 2 * bottom;
            if (clipWidth <= 0 || clipHeight <= 0 || (float)clipWidth * clipHeight >= 0.75f * w * h) return false;
            rect = new Rect(left, bottom, clipWidth, clipHeight);
            return true;
        }

        private static bool BeginScissor(CommandBuffer cb, PlanetView pv, Camera cam, PassSettings s)
        {
            Rect rect;
            if (!s.ScissorDistantBodies || !TryGetScissor(pv, cam, out rect)) return false;
            cb.EnableScissorRect(rect);
            return true;
        }

        /// <summary>Draws every 2D cloud layer of the planet, furthest from the camera first.</summary>
        public static void DrawClouds(CommandBuffer cb, Material material, PlanetView pv, Camera cam, PassSettings s)
            => DrawClouds(cb,material,pv,cam,s,pv.HasAtmosphere);

        internal static void DrawClouds(CommandBuffer cb, Material material, PlanetView pv, Camera cam,
            PassSettings s, bool drawAtmosphere)
        {
            pv.ForegroundCloudMaterial=null;
            pv.ForegroundIce=null;
            pv.FlatShadows=s.CloudShadows;
            pv.FlatDetail=s.CloudDetail;
            if (material == null || pv.Clouds.Count == 0) return;

            SortLayers(pv, pv.CameraPosKm.magnitude - pv.RadiusKm);
            // Map clouds are drawn before the atmosphere, with their own
            // HDR conversion. Adjust this value copy only for the shell pass.
            if (pv.MapView && s.HdrTarget && pv.HasAtmosphere)
                s.Exposure *= PlanetView.MapRadianceGain;
            if (pv.RestoreMenuDaylight)
            {
                // The backdrop uses an enlarged artistic Sun. Its apparent
                // size is inappropriate for diffraction and glory calculations.
                s.CloudCorona = s.IceHalo = false;
                s.CloudGlory = false;
                if (s.HdrTarget && pv.HasAtmosphere) s.Exposure *= 3.25f;
            }
            // DrawProcedural snapshots each layer. The planet and camera stay fixed.
            FillCommon(pv, cam, s, flightLight:true);
            pv.Cities.Bind(block,pv.WorldToBody);
            if (s.DrawCloudGlory) CloudGloryLookup.Bind(block, pv, s, PixelAngle(cam));
            bool bounded = BeginScissor(cb, pv, cam, s);
            for (int n = 0; n < scratch.Count; n++)
            {
                // As soon as the eye enters the ice, downward rays see ice
                // before liquid. At the base that foreground path starts at
                // zero length, unlike a handoff at the middle of the sheet.
                var layer=scratch[n];
                // The local water compositor also replaces the background
                // when liquid clouds are disabled or their atlas is loading.
                bool replacesSea = drawAtmosphere && pv.UseDepth && pv.Surface.x>0 &&
                    (pv.OceanOrigin.w>0 || s.ExactComposite);
                if (layer.NativeAtlas && layer.Cirrus && (pv.Volumes.Count>0 || replacesSea) &&
                    pv.CameraPosKm.magnitude >= pv.RadiusKm+layer.AltitudeKm-0.5f*Mathf.Max(layer.ThicknessKm,0.01f))
                {
                    pv.ForegroundCloudMaterial=material;
                    pv.ForegroundIce=layer;
                    continue;
                }
                FillLayer(pv, layer, s);
                cb.DrawProcedural(Matrix4x4.identity, material, ShellPass(pv,layer,material),
                    MeshTopology.Triangles, 3, 1, block);
            }
            if (bounded) cb.DisableScissorRect();
        }

        // The original proxy and flare mask keep their pass indices. At 96
        // layer depths even the nearest possible hit has faded to the proxy.
        private static int ShellPass(PlanetView pv, FlatCloudLayer layer, Material material)
        {
            if (!layer.NativeAtlas || !layer.Cirrus || pv.RestoreMenuDaylight) return 0;
            float eye = pv.AtmosphereFrame.MultiplyVector(pv.CameraPosKm).magnitude;
            float separation = Mathf.Abs(eye - (pv.RadiusKm + layer.AltitudeKm));
            if (separation >= 96f * Mathf.Max(layer.ThicknessKm, 0.01f)) return 0;
            return material.passCount > 2 && CloudNoise.Ice != null && CloudNoise.Ice.IsCreated() ? 2 : 0;
        }

        internal static void DrawForegroundIce(CommandBuffer cb,PlanetView pv,Camera cam,PassSettings s)
        {
            if(pv.ForegroundIce==null || pv.ForegroundCloudMaterial==null) return;
            // The atmosphere and volume passes have independent defaults.
            // Preserve the user's flat-layer controls across the handoff.
            s.CloudShadows=pv.FlatShadows;
            s.CloudDetail=pv.FlatDetail;
            FillCommon(pv,cam,s,flightLight:true);
            pv.Cities.Bind(block,pv.WorldToBody);
            FillLayer(pv,pv.ForegroundIce,s);
            block.SetFloat(ShaderIds.RC_Foreground,1);
            cb.DrawProcedural(Matrix4x4.identity,pv.ForegroundCloudMaterial,
                ShellPass(pv,pv.ForegroundIce,pv.ForegroundCloudMaterial),MeshTopology.Triangles,3,1,block);
            pv.ForegroundIce=null;
            pv.ForegroundCloudMaterial=null;
        }

        /// <summary>
        /// Multiplies into the current (tiny) render target how much of a star each cloud layer of the planet
        /// lets through, as seen from the camera. See the SunOcclusion pass of the cloud shader.
        /// </summary>
        public static void DrawCloudOcclusion(CommandBuffer cb, Material material, PlanetView pv, Camera cam, PassSettings s,
            Vector3 starDirection, float starAngularRadius)
        {
            DrawCloudOcclusion(cb, material, null, pv, cam, s, starDirection, starAngularRadius);
        }

        public static void DrawCloudOcclusion(CommandBuffer cb, Material material, Material volume, PlanetView pv, Camera cam, PassSettings s,
            Vector3 starDirection, float starAngularRadius, float rangeKm = 0)
        {
            // Prepare lazily: all layers can be filtered out. Both passes use the same
            // star and planet, with separate _RV_ and _RC_ layer properties.
            bool prepared = false;
            void PrepareMask()
            {
                if (prepared) return;
                FillCommon(pv, cam, s);
                block.SetFloat(ShaderIds.RS_RangeKm, rangeKm);
                block.SetVector(ShaderIds.StarDir, new Vector4(starDirection.x, starDirection.y, starDirection.z, starAngularRadius));
                prepared = true;
            }

            // The flare must be blocked by the same volumetric deck the camera sees,
            // not by the thin shell that stands in for it at long range.
            if (volume != null && pv.Volumes.Count > 0)
            {
                var vs = new VolumeSettings { Steps = 24, LightSteps = 1, Detail = false, Downscale = 2, CoverageSize = 2048 };
                for (int n = 0; n < pv.Volumes.Count; n++)
                {
                    VolumeCloudLayer layer = pv.Volumes[n];
                    if (!layer.CoverageReady || layer.Coverage == null) continue;
                    PrepareMask();
                    VolumeCloudPass.FillDensityLayer(block, pv, layer, vs);
                    cb.DrawProcedural(Matrix4x4.identity, volume, 4, MeshTopology.Triangles, 3, 1, block);
                }
            }
            if (material == null) return;
            for (int n = 0; n < pv.SunOccluders.Count; n++)
            {
                var layer = pv.SunOccluders[n];
                if (volume != null && pv.Volumes.Count > 0 && layer.VolumeProxy && !pv.FadeVolumeProxies) continue;
                PrepareMask();
                FillLayer(pv, layer, s);
                cb.DrawProcedural(Matrix4x4.identity, material, 1, MeshTopology.Triangles, 3, 1, block);
            }
        }

        /// <summary>Rotation from world orientation into the layer's own frame: the body's frame, turned by the wind.</summary>
        internal static Matrix4x4 LayerMatrix(PlanetView pv, FlatCloudLayer layer)
        {
            // Annual weather is advected by the geographic wind map. A second
            // global rotation here would drag the storm tracks across land.
            if (layer.RequiresScaledMap) return layer.ScaledMapFrame * pv.WorldToBody;
            if (layer.AnnualWeather) return pv.WorldToBody;
            if (layer.NativeAtlas) return layer.Drift(pv.Time) * pv.WorldToBody;
            float shell = pv.RadiusKm + layer.AltitudeKm;
            return WindField.Rotation(pv.Time, shell * 1000f, layer.WindSpeed) * pv.WorldToBody;
        }

        /// <summary>The values that define a layer's large-scale coverage field, independent of any camera.</summary>
        internal static void FillField(MaterialPropertyBlock target, FlatCloudLayer layer, double phase, double time)
        {
            target.SetFloat(ShaderIds.CloudJets, layer.Jets);
            float altitudeKm = layer.AltitudeKm * 6371000f / Mathf.Max(1, layer.ShellRadiusM - layer.AltitudeKm * 1000f);
            target.SetFloat(ShaderIds.CloudEarthLayerHeight, altitudeKm);
            target.SetVector(ShaderIds.CloudNoise, new Vector4(layer.BaseFrequency, layer.DetailFrequency, layer.Warp, layer.Seed));
            target.SetVector(ShaderIds.CloudShape, new Vector4(layer.Bands, layer.Erosion, (float)phase, 0f));

            bool hasMap = layer.CoverageMap != null;
            bool surface = layer.SurfaceClimate && layer.SurfaceColor != null && (!hasMap || layer.NativeAtlas);
            target.SetVector(ShaderIds.CloudClimate, new Vector4(layer.WeatherTypes ? 1 : 0, layer.Cirrus ? 1 : 0,
                surface ? layer.SurfaceColor.width : 0, layer.AnnualWeather ? 1 : 0));
            if (surface)
            {
                target.SetVector(ShaderIds.RC_SurfaceUV, layer.SurfaceUV);
                target.SetMatrix(ShaderIds.RC_ToBody, layer.Drift(time).transpose);
                // Stock surface climate and Earth's wind never run together.
                if (layer.NativeAtlas) target.SetTexture(ShaderIds.RW_Wind, layer.SurfaceColor);
            }
            if (layer.AnnualWeather)
            {
                EarthWeather.Bind(target, layer.ForecastTime(time));
                if (layer.NativeAtlas && !layer.Cirrus)
                {
                    EarthWeather.AirMasses(layer.YearPhase(time), layer.YearSeconds,
                        layer.ShellRadiusM - layer.AltitudeKm * 1000.0, out Vector4 a, out Vector4 b);
                    target.SetVector(ShaderIds.RW_AirA, a);
                    target.SetVector(ShaderIds.RW_AirB, b);
                }
            }
            if (layer.NativeAtlas && layer.Cirrus)
            {
                bool ready = CloudNoise.Ice != null && CloudNoise.Ice.IsCreated();
                if (ready) target.SetTexture(ShaderIds.RC_IceCells, CloudNoise.Ice);
                // Split UT before casting to float. Both staggered wind samples
                // must meet exactly at the end of the planet's year.
                target.SetVector(ShaderIds.RC_BankRotation,layer.BankRotation(time));
                double turns = layer.YearPhase(time) * 43830.0;
                target.SetVector(ShaderIds.RC_IceClock, new Vector4((float)(turns-System.Math.Floor(turns)),
                    ready ? 1 : 0, 0, 0));
            }
            target.SetVector(ShaderIds.CloudMap, new Vector4(layer.NativeAtlas ? 2f : hasMap ? 1f : 0f,
                hasMap ? layer.CoverageMap.width : 1f, layer.MapLongitudeOffset, layer.MapGain));
            target.SetVector(ShaderIds.CloudMapChannel, layer.MapChannel);
            target.SetTexture(ShaderIds.CloudCoverageMap, hasMap ? layer.CoverageMap : surface ? layer.SurfaceColor : Texture2D.blackTexture);
        }

        // Split UT in double precision so millisecond pulses survive long saves.
        internal static void BindLightning(MaterialPropertyBlock target, PlanetView pv, FlatCloudLayer layer, Matrix4x4 frame)
        {
            bool active=pv.CloudLightning && !layer.Cirrus && layer.Jets<0.5f &&
                (layer.WeatherTypes || layer.VolumeProxy) && layer.ThicknessKm>0.4f;
            Vector4 cells=Vector4.zero;
            if(active)
            {
                double cycle=System.Math.Floor(pv.Time/12);
                float resolution = layer.NativeAtlas ? (layer.AnnualWeather ? 98 : 32) :
                    Mathf.Clamp(Mathf.Round(pv.RadiusKm/65),32,128);
                cells=new Vector4(resolution,
                    (float)(pv.Time-12*cycle),(float)(cycle-65536*System.Math.Floor(cycle/65536)),layer.WeatherTypes?1:0);
                Vector4 stroke=pv.CloudStroke;
                if(stroke.w>0)
                {
                    Vector3 local=frame.MultiplyVector(pv.WorldToBody.transpose.MultiplyVector(stroke)).normalized;
                    stroke=new Vector4(local.x,local.y,local.z,stroke.w);
                }
                target.SetVector(ShaderIds.RL_Stroke,stroke);
            }
            target.SetVector(ShaderIds.RL_Cells,cells);
        }

        private static void FillLayer(PlanetView pv, FlatCloudLayer layer, PassSettings s)
        {
            float shell = pv.RadiusKm + layer.AltitudeKm;
            // Wind turns the layer about the spin axis; evolution slides the generating field.
            double phase = VolumeCloudPass.Phase(layer, pv.Time);

            FillField(block, layer, phase, pv.Time);
            RenderTexture weather = layer.BakedWeather;
            // Climate.zw gate the optional surface and annual inputs. ShellWeather
            // has its own gate, which must also switch off after a cached layer.
            bool cached = weather != null && weather.IsCreated() && System.Math.Abs(layer.BakedWeatherTime - pv.Time) < 120.0;
            block.SetFloat(ShaderIds.RW_ChartMix, cached ? layer.Forecast.Mix(pv.Time) : 0);
            block.SetFloat(ShaderIds.CloudWeatherSize, cached ? weather.width : 0);
            if (cached) block.SetTexture(ShaderIds.RC_WeatherCache, weather);
            float weight = pv.FadeVolumeProxies && layer.VolumeProxy ? 1f - pv.VolumeWeight : 1f;
            block.SetFloat(ShaderIds.CloudWeight, weight);
            block.SetVector(ShaderIds.CloudShell, new Vector4(shell, Mathf.Max(layer.ThicknessKm, 0.01f), Mathf.Clamp01(layer.Coverage), Mathf.Clamp01(layer.Opacity)));
            block.SetVector(ShaderIds.CloudShape, new Vector4(layer.Bands, s.CloudDetail ? layer.Erosion : 0f, (float)phase, s.CloudShadows ? Mathf.Clamp01(layer.ShadowStrength) : 0f));
            block.SetVector(ShaderIds.CloudColor, layer.Tint);
            Matrix4x4 frame=LayerMatrix(pv,layer);
            block.SetMatrix(ShaderIds.CloudWorldToLayer, frame);
            BindLightning(block,pv,layer,frame);
        }

        private static readonly System.Collections.Generic.List<FlatCloudLayer> scratch = new System.Collections.Generic.List<FlatCloudLayer>();

        /// <summary>
        /// Far-to-near order for the camera's height: layers overhead from the highest down, then layers
        /// underneath from the lowest up.
        /// </summary>
        private static void SortLayers(PlanetView pv, float cameraAltitudeKm)
        {
            scratch.Clear();
            scratch.AddRange(pv.Clouds);
            sortAltitude = cameraAltitudeKm;
            scratch.Sort(FarToNear);
        }

        private static float sortAltitude;
        private static readonly System.Comparison<FlatCloudLayer> FarToNear = (a, b) =>
        {
            bool aAbove = a.AltitudeKm > sortAltitude, bAbove = b.AltitudeKm > sortAltitude;
            if (aAbove != bAbove) return aAbove ? -1 : 1;
            return aAbove ? b.AltitudeKm.CompareTo(a.AltitudeKm) : a.AltitudeKm.CompareTo(b.AltitudeKm);
        };

        /// <summary>Applies the planet's atmosphere over what is on screen.</summary>
        static readonly int mirrorMap=Shader.PropertyToID("_RE_Mirror");
        static readonly int skyMap=Shader.PropertyToID("_RE_Sky");
        static RenderTexture waveMap;
        static readonly OceanSpectrum oceanSpectrum = new OceanSpectrum();
        public static void SetOceanSpectrum(ComputeShader program) => oceanSpectrum.Configure(program);
        public static void ReleaseWater()
        {
            CloudNoise.DestroyTexture(waveMap);
            waveMap=null;
            oceanSpectrum.Release();
        }

        public static float ReflectorPhase(float cosine)
        {
            cosine = Mathf.Clamp(cosine, -1f, 1f);
            float phase = Mathf.Acos(cosine);
            return Mathf.Clamp01((Mathf.Sqrt(Mathf.Max(0,1f-cosine*cosine)) + (Mathf.PI-phase)*cosine)/Mathf.PI);
        }

        // Legacy callers only have a Mach number. Infer a dry-air ambient
        // temperature from the sound speed, a^2 = gamma R T.
        public static float PlasmaHeat(float speed, float mach, float density, float noseRadiusMetres)
        {
            if (!(mach > 0)) return 0;
            float sound = speed / mach;
            return PlasmaHeat(speed, mach, density, noseRadiusMetres, sound*sound / (1.4f*287f), 1.4f);
        }

        // Visual proxy only. Recovery temperature approximates the energy
        // available to the shock layer, not a solved ionisation fraction.
        public static float PlasmaHeat(float speed, float mach, float density, float noseRadiusMetres,
            float ambientKelvin, float gamma)
        {
            if (!(speed > 0 && mach > 0 && density > 0 && ambientKelvin > 0) ||
                float.IsInfinity(speed) || float.IsInfinity(mach) || float.IsInfinity(density) ||
                float.IsInfinity(ambientKelvin)) return 0;
            if (!(gamma > 1 && gamma <= 1.67f)) gamma = 1.4f;
            // T0/T = 1 + (gamma-1) M^2/2. Limit the rise to the available
            // kinetic energy for a gas with cp >= 600 J/(kg K) if inputs disagree.
            float speed2 = speed*speed;
            float rise = 0.9f * Mathf.Min(0.5f*(gamma-1)*ambientKelvin*mach*mach, speed2/1200f);
            float hot = Mathf.SmoothStep(0,1,Mathf.InverseLerp(1100,2350,ambientKelvin+rise));
            // A hot atmosphere by itself cannot produce a luminous bow.
            float compression = Mathf.SmoothStep(0,1,Mathf.InverseLerp(450,1050,rise));
            if (hot*compression <= 0) return 0;
            float pressurePa = 0.5f*density*speed2;
            float opacity = pressurePa/(pressurePa+50f);
            // Keep the v^3 sqrt(rho/Rn) heating scale and smoothly fade out
            // optically negligible loads before submitting the render pass.
            float v = speed/7300f;
            float flux = v*v*v*Mathf.Sqrt(density/0.000105f*(3f/Mathf.Max(0.65f,noseRadiusMetres)));
            float glow = (1f-Mathf.Exp(-flux*1.45f))*hot*compression*opacity;
            return glow * Mathf.SmoothStep(0,1,Mathf.InverseLerp(0.014f,0.055f,glow));
        }

        // The low-speed light is an artistic cue, kept separate from the
        // high-enthalpy response and from all of KSP's thermal calculations.
        public static float EntryHeat(float speed,float mach,float density,float radius,
            float ambient,float gamma,float threshold)
        {
            threshold=Mathf.Clamp(threshold,400f,2000f);
            if (!(speed>threshold && density>0 && mach>0 && ambient>0) ||
                float.IsInfinity(speed) || float.IsInfinity(density) ||
                float.IsInfinity(mach) || float.IsInfinity(ambient)) return 0;
            float ramp=Mathf.SmoothStep(0,1,Mathf.InverseLerp(threshold,threshold*1.24f,speed));
            float q=0.5f*density*speed*speed;
            float pressure=q/(q+4800f);
            float early=0.22f*pressure*Mathf.SmoothStep(0,1,Mathf.InverseLerp(1f,2.8f,mach));
            return ramp*Mathf.Max(early,PlasmaHeat(speed,mach,density,radius,ambient,gamma));
        }

        // KSP part skins are in kelvin. This is a visual threshold only.
        // The low-speed cue and the gas temperature cannot ignite particles.
        public static float SparkFraction(float skinK, float thresholdK)
        {
            if (!(skinK > thresholdK) || float.IsInfinity(skinK)) return 0;
            return Mathf.SmoothStep(0,1,Mathf.Clamp01((skinK-thresholdK)/550f));
        }

        public static void DrawBlast(CommandBuffer cb, Material material, PlanetView view, Camera camera, PassSettings settings)
        {
            if (view.BlastCount == 0 || material == null || view.BelowWater) return;
            FillCommon(view, camera, settings);
            Matrix4x4 rotation = camera.worldToCameraMatrix;
            rotation.m03 = rotation.m13 = rotation.m23 = 0;
            block.SetMatrix(ShaderIds.RB_View, rotation);
            block.SetMatrix(ShaderIds.RB_Projection, camera.projectionMatrix);
            block.SetVector(ShaderIds.RB_Clip, new Vector4(view.TrailNearClipKm, view.TrailFarClipKm,
                view.CloudBuffer ? 1 : 0, view.VolumeWeight));
            block.SetFloat(ShaderIds.RB_Work, settings.WorkScale);
            bool noise = CloudNoise.IsValid;
            block.SetFloat(ShaderIds.RB_HasNoise, noise ? 1 : 0);
            if (noise) block.SetTexture(ShaderIds.RB_Noise, CloudNoise.Detail);
            for (int i = 0; i < view.BlastCount; i++)
            {
                BlastView blast = view.Blasts[i];
                block.SetVector(ShaderIds.RB_Center, blast.Center);
                block.SetVector(ShaderIds.RB_Axis, blast.Axis);
                block.SetVector(ShaderIds.RB_Up, blast.Up);
                block.SetVector(ShaderIds.RB_Params, blast.Parameters);
                block.SetVector(ShaderIds.RB_Motion, blast.Motion);
                cb.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 6, 1, block);
            }
        }

        // The unit-hull wake is bounded by swept spheres at both ends.
        // Project their conservative boxes. Include both UV orientations.
        static bool PlasmaRect(Camera camera,Vector3 head,Vector3 tail,float radius,out Rect rect)
        {
            rect=default(Rect);
            int w=camera.pixelWidth,h=camera.pixelHeight;
            if(w<=0 || h<=0 || camera.orthographic || camera.stereoEnabled || camera.allowDynamicResolution ||
                camera.scaledPixelWidth!=w || camera.scaledPixelHeight!=h || !camera.rect.Equals(new Rect(0,0,1,1))) return false;
            Matrix4x4 p=camera.projectionMatrix;
            if(p.m00<=0 || p.m11<=0 || p.m32!=-1 || p.m33!=0 || p.m01!=0 || p.m10!=0 ||
                p.m03!=0 || p.m13!=0 || p.m30!=0 || p.m31!=0) return false;
            Matrix4x4 v=camera.worldToCameraMatrix;
            float left=float.PositiveInfinity,right=float.NegativeInfinity,half=0;
            float low=float.PositiveInfinity,high=float.NegativeInfinity;
            for(int i=0;i<2;i++)
            {
                Vector3 c=v.MultiplyVector(i==0 ? head : tail);
                float z=-c.z;
                if(z<=radius) return false;
                float mid=(1-p.m02+p.m00*c.x/z)*w*0.5f;
                float dx=0.5f*w*p.m00*radius*(1+Mathf.Abs(c.x/z))/(z-radius);
                float midY=(1-p.m12+p.m11*c.y/z)*h*0.5f;
                float dy=0.5f*h*p.m11*radius*(1+Mathf.Abs(c.y/z))/(z-radius);
                low=Mathf.Min(low,midY-dy);
                high=Mathf.Max(high,midY+dy);
                left=Mathf.Min(left,mid-dx);
                right=Mathf.Max(right,mid+dx);
                half=Mathf.Max(half,h*0.5f*(Mathf.Abs(p.m12)+p.m11*(Mathf.Abs(c.y)+radius)/(z-radius)));
            }
            int x=Mathf.Max(0,Mathf.FloorToInt(left-4)),y=Mathf.Max(0,Mathf.FloorToInt(h*0.5f-half-4));
            int width=Mathf.Min(w,Mathf.CeilToInt(right+4))-x,height=h-2*y;
            // An empty projected region is a successful rejection, not
            // a request to run the full-screen fallback.
            if(width<=0 || height<=0 || low>h+4 || high< -4) return true;
            if(width*(float)height>w*(float)h*0.86f) return false;
            rect=new Rect(x,y,width,height);
            return true;
        }

        static readonly EntryLook defaultEntry = new EntryLook();
        static readonly int WindDepth = Shader.PropertyToID("_RP_WindDepth");

        // Rasterize the upstream contact of each streamline, including swept
        // wings, concavities and gaps between parts. No CPU mesh readback.
        static int CaptureFront(CommandBuffer cb, Material material, PlanetView view,
            Camera camera, Vector3 half, Vector3 flow, int quality, bool wings)
        {
            var parts = view.PlasmaSurfaces;
            if (parts == null || parts.Count == 0 || material.passCount < 5) return 0;
            Vector3 right = view.PlasmaFrame.transpose.MultiplyVector(Vector3.right);
            Vector3 span = Vector3.ProjectOnPlane(right,flow);
            if (span.sqrMagnitude < 1e-4f)
                span = Vector3.ProjectOnPlane(view.PlasmaFrame.transpose.MultiplyVector(Vector3.forward),flow);
            span.Normalize();
            Vector3 lift = Vector3.Cross(flow,span);
            float Extent(Vector3 axis)
            {
                Vector3 p = Vector3.Scale(half,view.PlasmaFrame.MultiplyVector(axis));
                return Mathf.Abs(p.x)+Mathf.Abs(p.y)+Mathf.Abs(p.z);
            }
            float x = Extent(span), y = Extent(lift), z = Extent(flow);
            int limit = 65 + 32*quality;
            float pitch = Mathf.Max(x,y)*2f/(limit-2);
            int w = Mathf.Clamp((Mathf.CeilToInt(x*2/pitch)+2)|1, 7, limit);
            int h = Mathf.Clamp((Mathf.CeilToInt(y*2/pitch)+2)|1, 7, limit);
            Vector3 center = camera.transform.position + (Vector3)view.PlasmaCenter * 1000f;
            int drawn = 0;
            for (int i=0; i<parts.Count && drawn<128; ++i)
            {
                EntrySurface part = parts[i];
                if ((!wings && part.Wing) || !part.Filter || !part.Renderer ||
                    !part.Renderer.enabled || !part.Filter.gameObject.activeInHierarchy) continue;
                Mesh mesh = part.Filter.sharedMesh;
                if (!mesh || part.Submesh >= mesh.subMeshCount) continue;
                Matrix4x4 model = part.Filter.transform.localToWorldMatrix;
                model.m03 -= center.x;
                model.m13 -= center.y;
                model.m23 -= center.z;
                if (drawn++ == 0)
                {
                    block.SetVector(ShaderIds.RP_Span,span);
                    block.SetVector(ShaderIds.RP_Lift,lift);
                    block.SetVector(ShaderIds.RP_Grid,new Vector4(w,h,pitch,z));
                    var format = SystemInfo.SupportsBlendingOnRenderTextureFormat(RenderTextureFormat.RHalf)
                        ? RenderTextureFormat.RHalf : RenderTextureFormat.ARGB32;
                    cb.GetTemporaryRT(WindDepth,w,h,0,FilterMode.Point,format,RenderTextureReadWrite.Linear);
                    cb.SetRenderTarget(WindDepth);
                    cb.ClearRenderTarget(false,true,Color.clear);
                }
                cb.DrawMesh(mesh,model,material,part.Submesh,3,block);
            }
            if (drawn == 0) return 0;
            cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            return w*h;
        }
        // Shared scratch. DrawProcedural snapshots each property block.
        static readonly Vector4[] rimPoints = new Vector4[16];
        static void BindRim(PlanetView view, Vector3 local, Vector3 half, bool sampled)
        {
            if (sampled) block.SetVectorArray(ShaderIds.RP_Outline,view.PlasmaProfile);
            else
            {
                Vector3 flow=new Vector3(local.x/half.x,local.y/half.y,local.z/half.z).normalized;
                Vector3 x=Vector3.Cross(flow,Mathf.Abs(flow.y)<0.95f ? Vector3.up : Vector3.right).normalized;
                Vector3 y=Vector3.Cross(flow,x);
                Matrix4x4 turn=view.PlasmaFrame.transpose;
                for(int j=0;j<16;j++)
                {
                    float angle=j*(Mathf.PI/8f);
                    Vector3 ring=x*Mathf.Cos(angle)+y*Mathf.Sin(angle);
                    rimPoints[j]=turn.MultiplyVector(Vector3.Scale(ring,half));
                }
                block.SetVectorArray(ShaderIds.RP_Outline,rimPoints);
            }
        }

        public static void DrawPlasma(CommandBuffer cb, Material material, PlanetView view, Camera camera, PassSettings settings)
            => DrawPlasma(cb,material,view,camera,settings,true);

        internal static void DrawPlasma(CommandBuffer cb, Material material, PlanetView view, Camera camera, PassSettings settings,bool clip)
        {
            if (material == null || view.PlasmaCenter.w <= 0 || view.BelowWater) return;
            // Evaluate the camera-independent shape once, not per fragment.
            Vector3 half=Vector3.Max(view.PlasmaBounds,Vector3.one*0.0005f);
            Vector3 wind=((Vector3)view.PlasmaWind).normalized;
            Vector3 local=view.PlasmaFrame.MultiplyVector(wind);
            Vector3 flow=new Vector3(local.x/half.x,local.y/half.y,local.z/half.z);
            float invChord=flow.magnitude;
            if(!(invChord>0)) return;
            float support=Vector3.Scale(local,half).magnitude;
            float width=Mathf.Sqrt(half.x*half.y*half.z*invChord);
            float speed=Mathf.SmoothStep(0,1,Mathf.InverseLerp(5,24,view.PlasmaWind.w));
            float persistence=Mathf.Sqrt(Mathf.Clamp01(view.PlasmaCenter.w))*(0.48f+0.52f*speed);
            view.PlasmaLength=0;
            view.PlasmaSparkCount=0;
            var look=view.Entry ?? defaultEntry;
            if (!look.Enabled || look.Intensity<=0) return;
            bool sampled=look.Geometry && view.PlasmaProfileCount==16 && view.PlasmaArea>0;
            float blunt=sampled ? Mathf.Clamp01(view.PlasmaBluntness) : 0.35f;
            if (sampled)
                width=Mathf.Clamp(0.001f*Mathf.Sqrt(view.PlasmaArea/Mathf.PI),width*0.35f,width*1.6f);
            float incidence=Mathf.Sqrt(Mathf.Clamp01(1-local.y*local.y));
            float scale=Mathf.Clamp(width,0.00035f,0.08f);
            float length=Mathf.Min(7.2f,(0.85f+0.98f*persistence)*width*(look.LongTrail ? look.Trail : Mathf.Min(look.Trail,6f)) +
                (1.45f+1.5f*persistence)*support*look.Near);
            length=Mathf.Max(0.002f,length);
            flow/=invChord;
            Vector3 head=view.PlasmaCenter, tail=head-wind*length;
            float radius=3.35f*Mathf.Max(half.x,Mathf.Max(half.y,half.z));
            if (!camera.stereoEnabled)
            {
                Matrix4x4 v=camera.worldToCameraMatrix;
                float a=-v.MultiplyVector(head).z,b=-v.MultiplyVector(tail).z;
                if (Mathf.Max(a,b)+radius<=view.TrailNearClipKm ||
                    (view.TrailFarClipKm>0 && Mathf.Min(a,b)-radius>=view.TrailFarClipKm)) return;
            }
            Rect region=default(Rect);
            bool bounded=clip && PlasmaRect(camera,head,tail,radius,out region);
            if(bounded && region.width<=0) return;
            FillCommon(view, camera, settings);
            block.SetVector(ShaderIds.RP_Centre, view.PlasmaCenter);
            block.SetVector(ShaderIds.RP_Wind, view.PlasmaWind);
            block.SetVector(ShaderIds.RP_Radii, view.PlasmaBounds);
            block.SetMatrix(ShaderIds.RP_Frame, view.PlasmaFrame);
            block.SetVector(ShaderIds.RP_Flow,new Vector4(flow.x,flow.y,flow.z,length*invChord));
            int quality=Mathf.Clamp(look.Quality,0,2);
            float clock=(float)(view.Time%1024.0);
            block.SetVector(ShaderIds.RP_Time, new Vector4(clock,(0.38f+0.31f*quality)*settings.WorkScale,
                view.TrailNearClipKm,view.TrailFarClipKm));
            block.SetVector(ShaderIds.RP_Shape,new Vector4(look.Gap,look.Curve,look.Rim,look.Drift));
            block.SetVector(ShaderIds.RP_Envelope,new Vector4(look.Bulb,look.Taper,look.Width,look.Spread));
            block.SetVector(ShaderIds.RP_Motion,new Vector4(look.Speed,look.Breakup,look.Near,look.FarGlow));
            block.SetVector(ShaderIds.RP_Layers,new Vector4(look.Glow ? look.Wrap : 0,look.Plasma ? 1 : 0,
                look.Fill ? look.FillLight : 0,look.Intensity));
            block.SetVector(ShaderIds.RP_Air,new Vector4(scale,blunt,incidence,sampled ? 1 : 0));
            // Keep absolute skin temperature independent of the onset slider.
            // Gas excitation already accounts for Mach, density and heat flux.
            float skin=view.PlasmaSkinK;
            if (!(skin>0) || float.IsInfinity(skin)) skin=0;
            block.SetVector(ShaderIds.RP_Thermal,new Vector4(Mathf.Min(5000,skin),
                Mathf.InverseLerp(850,3100,skin),Mathf.Clamp01(view.PlasmaCenter.w),look.Palette==0 ? 1 : 0));
            block.SetVector(ShaderIds.RP_Tone,look.Palette==0 ? new Vector4(1,0.26f,0.052f,0) :
                look.Palette==2 ? new Vector4(0.12f,0.56f,1,0) : new Vector4(0.55f,0.17f,1,0));
            int samples = look.Geometry && (look.Glow || look.Bow || look.Plasma)
                ? CaptureFront(cb,material,view,camera,half,wind,quality,look.Wings) : 0;
            block.SetFloat(ShaderIds.RP_Fitted,samples>0 ? 1 : 0);
            if(bounded) cb.EnableScissorRect(region);
            if ((look.Glow && samples==0) || look.Plasma)
                cb.DrawProcedural(Matrix4x4.identity,material,0,MeshTopology.Triangles,3,1,block);
            int sparks=look.Sparks ? Mathf.Clamp(Mathf.RoundToInt((40+quality*64)*look.SparkRate*
                SparkFraction(view.PlasmaSkinK,look.SparkThresholdK)*
                Mathf.Sqrt(view.PlasmaCenter.w)*settings.WorkScale),0,384) : 0;
            view.PlasmaLength=look.Plasma ? length*1000f : 0;
            view.PlasmaSparkCount=sparks;
            if ((look.Bow && look.Rim>0) || sparks>0 || look.Plasma || look.Glow)
            {
                BindRim(view,local,half,sampled);
                block.SetVector(ShaderIds.RP_Edge,new Vector4(look.Bow ? look.Rim : 0,look.SparkSpeed,
                    support,Mathf.Min(length,0.45f)));
                block.SetFloat(ShaderIds.RP_Unit,Mathf.Max(view.UnitsToKm,1e-7f));
                // 16 windward ribs, 16 perimeter arcs, 16 curved shoulder streaks of 8 segments,
                // plus a bounded number of short-lived ballistic fragments.
                if (samples>0 && (look.Glow || look.Bow))
                    cb.DrawProcedural(Matrix4x4.identity,material,4,MeshTopology.Triangles,samples*6,1,block);
                if (samples==0 || sparks>0)
                    cb.DrawProcedural(Matrix4x4.identity,material,2,MeshTopology.Triangles,
                        (samples>0 ? sparks : 208+sparks)*6,1,block);
            }
            if(bounded) cb.DisableScissorRect();
            if(samples>0) cb.ReleaseTemporaryRT(WindDepth);
        }

        public static void DrawTornado(CommandBuffer cb, Material material, PlanetView view, Camera camera, PassSettings settings)
        {
            if (material == null || view.TornadoOrigin.w <= 0 || !view.ApplyBackground || view.BelowWater) return;
            // Frustum reject before submitting the extra pass. The fragment tests
            // the stem's narrow bound against scene depth before sampling it.
            float height = view.TornadoOrigin.w;
            Vector3 foot = view.TornadoOrigin;
            Vector3 center = foot + (view.CameraPosKm + foot).normalized * (0.5f * height);
            float distance = center.magnitude;
            float diagonal = Mathf.Atan(Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad)
                * Mathf.Sqrt(1f + camera.aspect * camera.aspect));
            float extent = Mathf.Asin(Mathf.Clamp01(height * 0.82f / Mathf.Max(0.01f, distance)));
            if (Vector3.Dot(center, camera.transform.forward) < distance * Mathf.Cos(diagonal + extent)) return;

            FillCommon(view, camera, settings);
            block.SetVector(ShaderIds.RE_Tornado, view.TornadoOrigin);
            block.SetVector(ShaderIds.RE_TornadoMotion, view.TornadoMotion);
            float hemisphere = view.WorldToBody.MultiplyVector(view.CameraPosKm + foot).y < 0 ? -1f : 1f;
            block.SetVector(ShaderIds.RE_TornadoTime, new Vector4((float)(view.Time % 512.0), hemisphere, 0, 0));
            cb.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3, 1, block);
        }

        // One command buffer and camera per run. The first draw keeps its ordinary
        // CurrentActive source. Only after it binds CameraTarget can a copy be shared.
        internal struct SceneCopyRun
        {
            readonly bool enabled;
            bool primed, held, allocated;
            float left, right;
            internal int CopyCount { get; private set; }

            internal SceneCopyRun(Camera cam, PassSettings s, int count) : this()
            {
                if (count < 3 || !s.ScissorDistantBodies || !s.ExactComposite) return;
                RenderTexture target = cam.targetTexture;
                enabled = (!cam.allowMSAA || QualitySettings.antiAliasing <= 1) &&
                    (target == null || target.antiAliasing == 1);
            }

            // Exclude shifted scene reads in ApplyEnvironment and all subsequent
            // writes that could escape the main atmosphere scissor.
            internal bool Eligible(PlanetView pv, Camera cam, PassSettings s)
            {
                return enabled && !pv.CloudBuffer && pv.Storm == null && pv.RainMap == null &&
                    pv.Surface.Equals(Vector4.zero) && pv.Weather.Equals(Vector4.zero) &&
                    pv.AirOptics.Equals(Vector4.zero) && pv.AirOpticsClimate.w == 0 &&
                    pv.RadiationFog == 0 && pv.FogBow == 0 && !pv.MoonBow && pv.Season.y == 0 &&
                    pv.Lens.x == 0 && pv.WashCount == 0 && pv.TornadoOrigin.w == 0 &&
                    (pv.FlightTrails == null || pv.FlightTrails.Count == 0) &&
                    pv.Aurora.SkipDraw(pv, cam, s, out _);
            }

            internal void Capture(CommandBuffer cb, bool hdr, bool eligible, Rect clip)
            {
                // Point samples at LOD 0 preserve X under either vertical flip.
                // Include every write since the last copy, even for an A,B,A sequence.
                if (held && (clip.xMax + 2 <= left || clip.xMin >= right + 2))
                {
                    left = Mathf.Min(left, clip.xMin);
                    right = Mathf.Max(right, clip.xMax);
                    return;
                }

                int copy = ShaderIds.SceneCopy;
                if (!allocated)
                {
                    cb.GetTemporaryRT(copy, -1, -1, 0, FilterMode.Point,
                        hdr ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default);
                    allocated = true;
                }
                cb.Blit(BuiltinRenderTextureType.CurrentActive, copy);
                CopyCount++;
                held = eligible && primed;
                primed = eligible;
                left = clip.xMin;
                right = clip.xMax;
            }

            internal void FinishDraw(CommandBuffer cb)
            {
                if (held) return;
                cb.ReleaseTemporaryRT(ShaderIds.SceneCopy);
                allocated = false;
            }

            internal void Close(CommandBuffer cb)
            {
                if (allocated) cb.ReleaseTemporaryRT(ShaderIds.SceneCopy);
                primed = held = allocated = false;
            }
        }

        public static void DrawAtmosphere(CommandBuffer cb, Material material, PlanetView pv, Camera cam, PassSettings s,
            Material trails = null) => DrawAtmosphere(cb, material, pv, cam, s, trails, null);

        public static void DrawAtmosphere(CommandBuffer cb, Material material, PlanetView pv, Camera cam, PassSettings s,
            Material trails, Material blast)
        {
            var run = default(SceneCopyRun);
            try { DrawAtmosphere(cb, material, pv, cam, s, trails, ref run, blast); }
            finally { run.Close(cb); }
        }

        internal static void DrawAtmosphere(CommandBuffer cb, Material material, PlanetView pv, Camera cam, PassSettings s,
            Material trails, ref SceneCopyRun run, Material blast = null, Material refraction = null)
        {
            if (material == null) return;
            if (!pv.HasAtmosphere)
            {
                run.Close(cb);
                DrawBlast(cb, blast, pv, cam, s);
                // RSS giants may be handled by the stock atmosphere. Leave
                // that atmosphere alone and add only the magnetic emission.
                if (pv.Aurora.Top>0 && s.AuroraGain>0)
                {
                    FillCommon(pv,cam,s);
                    pv.Aurora.Draw(cb,material,pv,cam,s);
                }
                return;
            }

            Rect clip = default(Rect);
            bool clipped = s.ExactComposite && s.ScissorDistantBodies && TryGetScissor(pv, cam, out clip);
            bool eligible = clipped && run.Eligible(pv, cam, s);
            if (!eligible) run.Close(cb);
            FillCommon(pv, cam, s, flightLight:true);

            // Volumetric clouds rendered earlier in this frame are placed inside the air by this pass.
            VolumeCloudPass.FillComposite(pv);

            if (s.ExactComposite)
            {
                pv.Storm?.Bake(cb,material,pv);
                block.SetVector(ShaderIds.RW_Parameters,pv.RainMap!=null
                    ? new Vector4(1,pv.PrecipitationCeilingKm,pv.FreezeFraction,pv.Moisture) : Vector4.zero);
                if(pv.RainMap!=null)
                {
                    block.SetTexture(ShaderIds.RW_Map,pv.RainMap);
                    block.SetVector(ShaderIds.RW_East,pv.RainEast);
                    block.SetVector(ShaderIds.RW_North,pv.RainNorth);
                }
                if(pv.FogTerrain!=null)
                {
                    block.SetTexture(ShaderIds.RV_Terrain,pv.FogTerrain);
                    block.SetFloat(ShaderIds.RV_TerrainLift,0);
                }
                block.SetVector(ShaderIds.RE_Air,pv.AirOptics);
                block.SetFloat(ShaderIds.RE_RadiationFog,pv.RadiationFog);
                block.SetFloat(ShaderIds.RE_FogBow,pv.FogBow);
                block.SetFloat(ShaderIds.RE_MoonBow,pv.MoonBow ? 1f : 0f);
                block.SetVector(ShaderIds.RE_Snow,pv.SnowSurface);
                block.SetVector(ShaderIds.RE_SnowExclusion,pv.SnowExclusion);
                if (pv.JetHeatCount > 0)
                {
                    block.SetInt(ShaderIds.RE_HeatCount,pv.JetHeatCount);
                    block.SetVector(ShaderIds.RE_HeatBounds,pv.JetHeatBounds);
                    block.SetVectorArray(ShaderIds.RE_HeatPoint,pv.JetHeatPoint);
                    block.SetVectorArray(ShaderIds.RE_HeatState,pv.JetHeatState);
                }
                block.SetVector(ShaderIds.RE_Climate,pv.AirOpticsClimate);
                block.SetVector(ShaderIds.RE_Weather,pv.Weather);
                if (pv.WeatherEvents.x > 0)
                {
                    block.SetVector(ShaderIds.RW_Events,pv.WeatherEvents);
                    block.SetVector(ShaderIds.RW_Suspension,pv.Suspension);
                    block.SetVector(ShaderIds.RW_Advection,pv.WeatherAdvection);
                }
                Vector4 season=pv.Season;
                var snowMap=pv.SnowSurface.x>0 && season.y>0 && pv.StormLayer!=null && pv.StormLayer.CoverageReady
                    ? pv.Storm?.SnowMap : null;
                season.w=snowMap!=null ? snowMap.width : 0;
                if(snowMap!=null) block.SetTexture(ShaderIds.RE_SnowMap,snowMap);
                block.SetVector(ShaderIds.RE_Season,season);
                bool frost=pv.InlandMask!=null && pv.InlandState.w>0 && pv.Surface.x>0;
                block.SetVector(ShaderIds.RE_InlandState,frost ? pv.InlandState : Vector4.zero);
                if(frost)
                {
                    block.SetTexture(ShaderIds.RE_InlandMask,pv.InlandMask);
                    block.SetVector(ShaderIds.RE_InlandEast,pv.InlandEast);
                    block.SetVector(ShaderIds.RE_InlandNorth,pv.InlandNorth);
                }
                block.SetVector(ShaderIds.RE_Surface,pv.Surface);
                block.SetVector(ShaderIds.RE_CamMotion,pv.CamMotion);
                block.SetVector(ShaderIds.RE_SurfaceFlow,pv.SurfaceFlow);
                block.SetVector(ShaderIds.RE_Lens,pv.Lens);
                block.SetVector(ShaderIds.RE_Anchor,pv.SurfaceAnchor);
                block.SetVector(ShaderIds.RE_TrailOrigin,pv.WaterTrail!=null ? pv.TrailOrigin : Vector4.zero);
                if(pv.WaterTrail!=null)
                {
                    block.SetTexture(ShaderIds.RE_WaterTrail,pv.WaterTrail);
                    block.SetVector(ShaderIds.RE_TrailEast,pv.TrailEast);
                    block.SetVector(ShaderIds.RE_TrailNorth,pv.TrailNorth);
                }
                if (pv.Surface != Vector4.zero || pv.Weather != Vector4.zero || pv.WashCount>0 ||
                    pv.RainMap!=null || pv.AirOptics!=Vector4.zero || pv.Season.y>0 ||
                    pv.Lens.x>0.5f)
                {
                    Matrix4x4 rot=cam.worldToCameraMatrix;
                    rot.m03=rot.m13=rot.m23=0;
                    block.SetMatrix(ShaderIds.RE_Clip,cam.projectionMatrix*rot);
                    block.SetMatrix(ShaderIds.RE_Body,pv.WorldToBody);
                    block.SetVector(ShaderIds.RE_Anchor,pv.SurfaceAnchor);
                    block.SetVector(ShaderIds.RE_CamMotion,pv.CamMotion);
                    block.SetVector(ShaderIds.RE_Origin,pv.OceanOrigin);
                    block.SetFloat(ShaderIds.RE_WaterClearance,pv.WaterClearance);
                    block.SetFloat(ShaderIds.RE_OceanDaylight,pv.Medium != null ? pv.Medium.OceanDaylight : 0);
                    block.SetVector(ShaderIds.RE_Strike,pv.Strike);
                    block.SetVector(ShaderIds.RE_East,pv.WaterEast);
                    block.SetVector(ShaderIds.RE_Wind,pv.WaterAxis);
                    block.SetVector(ShaderIds.RE_Patch,pv.WaterOrigin);
                    if (pv.Ripples!=null)
                    {
                        block.SetVector(ShaderIds.RE_East,pv.WaterEast);
                        block.SetTexture(ShaderIds.RE_Ripples,pv.Ripples);
                    }
                }
                run.Capture(cb, s.HdrTarget, eligible, clip);
                bool reflect=pv.Surface.x>0 || (pv.UseDepth && (pv.Surface.y>0.01f || pv.RainMap!=null));
                // Bind only the separate native ice layer. The reflected sky
                // already receives liquid clouds from the view buffer.
                block.SetVector(ShaderIds.RE_Ice,Vector4.zero);
                block.SetFloat(ShaderIds.RE_IceShadows,0);
                if (reflect)
                {
                    foreach (var ice in pv.Clouds)
                    {
                        if (!ice.NativeAtlas || !ice.Cirrus || ice.CoverageMap==null) continue;
                        EarthWeather.BindCycloneCenters(block,ice,pv.Time);
                        block.SetMatrix(ShaderIds.RE_IceFrame,LayerMatrix(pv,ice));
                        block.SetVector(ShaderIds.RC_BankRotation,ice.BankRotation(pv.Time));
                        block.SetTexture(ShaderIds.RE_IceMap,ice.CoverageMap);
                        block.SetVector(ShaderIds.RE_Ice,new Vector4(pv.RadiusKm+ice.AltitudeKm,
                            ice.MapLongitudeOffset,ice.Opacity,ice.CoverageMap.width));
                        if (pv.FlatShadows && ice.ShadowStrength>0) block.SetFloat(ShaderIds.RE_IceShadows,1);
                        break;
                    }
                }
                bool nearWater=!s.DisableSeaReflections && !pv.BelowWater && pv.Surface.x>0 && pv.OceanOrigin.z<205;
                block.SetFloat(ShaderIds.RE_SceneReflection, nearWater ? 1 : 0);
                float workScale = s.WorkScale;
                if (reflect)
                {
                    if(pv.Surface.x>0)
                    {
                        if(waveMap==null)
                            waveMap=new RenderTexture(512,512,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear)
                            {name="ReAtmo wave slopes",useMipMap=true,autoGenerateMips=true,wrapMode=TextureWrapMode.Repeat,
                             filterMode=FilterMode.Trilinear,hideFlags=HideFlags.HideAndDontSave};
                        if(!waveMap.IsCreated() && waveMap.Create())
                        {
                            cb.SetRenderTarget(waveMap);
                            cb.DrawProcedural(Matrix4x4.identity,material,4,MeshTopology.Triangles,3,1,block);
                        }
                        block.SetTexture(ShaderIds.RE_Waves,waveMap);
                        // The FFT contributes resolved detail close to the water. The fixed
                        // slope table and gravity swell remain in use from high altitude.
                        if (s.DisableOceanSpectrum) oceanSpectrum.Release();
                        RenderTexture spectrum = !s.DisableOceanSpectrum && pv.OceanOrigin.z < 1200f
                            ? oceanSpectrum.Update(cb, pv.SeaState, pv.Time, pv.SeaGravity, workScale)
                            : null;
                        block.SetFloat(ShaderIds.RE_SpectralOcean, spectrum != null ? 1f : 0f);
                        if (spectrum != null) block.SetTexture(ShaderIds.RE_OceanSpectrum, spectrum);
                        block.SetVector(ShaderIds.RE_Sea,pv.SeaState);
                        block.SetVector(ShaderIds.RE_Drift,pv.WaveOffset);
                        block.SetVectorArray(ShaderIds.RE_Swell,pv.Swell);
                        if(nearWater)
                        {
                            float scale = 0.5f * Mathf.Sqrt(workScale);
                            cb.GetTemporaryRT(mirrorMap,Mathf.Clamp(Mathf.RoundToInt(cam.pixelWidth*scale),16,800),
                                Mathf.Clamp(Mathf.RoundToInt(cam.pixelHeight*scale),16,450),
                                0,FilterMode.Bilinear,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
                            cb.SetRenderTarget(mirrorMap);
                            cb.DrawProcedural(Matrix4x4.identity,material,5,MeshTopology.Triangles,3,1,block);
                            cb.SetGlobalTexture(mirrorMap,mirrorMap);
                        }
                        else block.SetTexture(ShaderIds.RE_Mirror,Texture2D.blackTexture);
                    }
                    cb.GetTemporaryRT(skyMap,Mathf.RoundToInt(384*Mathf.Sqrt(workScale)),
                        Mathf.RoundToInt(96*Mathf.Sqrt(workScale)),0,FilterMode.Bilinear,
                        RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
                    cb.SetRenderTarget(skyMap);
                    cb.DrawProcedural(Matrix4x4.identity,material,3,MeshTopology.Triangles,3,1,block);
                    cb.SetGlobalTexture(skyMap,skyMap);
                }
                cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                if (clipped) cb.EnableScissorRect(clip);
                cb.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3, 1, block);
                if (clipped) cb.DisableScissorRect();
                if(nearWater) cb.ReleaseTemporaryRT(mirrorMap);
                if(reflect) cb.ReleaseTemporaryRT(skyMap);
                run.FinishDraw(cb);
                if(pv.BelowWater)
                {
                    if(pv.CloudBuffer) VolumeCloudPass.ReleaseBuffers(cb,pv);
                    return;
                }
                if(pv.WashCount>0 && pv.UseDepth && pv.ApplyBackground)
                {
                    block.SetVectorArray(ShaderIds.RE_Wash,pv.WashCenter);
                    block.SetVectorArray(ShaderIds.RE_SprayVelocity,pv.SprayVelocity);
                    block.SetFloat(ShaderIds.RE_WashTime,(float)(pv.Time%4096));
                    // Each emitter has 48 mist billboards and 48 small ballistic drops.
                    cb.DrawProcedural(Matrix4x4.identity,material,6,MeshTopology.Triangles,pv.WashCount*96*6,1,block);
                }
                float precipitation=pv.Weather.x+pv.Weather.y;
                float eyeAlt=pv.CameraPosKm.magnitude-pv.RadiusKm;
                // Individual flakes are smaller than a pixel a few kilometres up.
                // The cloud-linked veil carries the same storm from there to orbit.
                if(eyeAlt<5.5f && pv.UseDepth && pv.ApplyBackground && (precipitation>0.015f || pv.RainMap!=null &&
                    (pv.Storm==null || pv.Storm.DropDrawRequired(pv.WorldToBody.MultiplyVector(pv.CameraPosKm)))))
                {
                    block.SetInt(ShaderIds.RE_JetCount,pv.JetCount);
                    if(pv.JetCount>0)
                    {
                        block.SetVectorArray(ShaderIds.RE_JetStart,pv.JetStart);
                        block.SetVectorArray(ShaderIds.RE_JetVector,pv.JetVector);
                    }
                    int drops=pv.RainMap!=null ? 12400 : Mathf.CeilToInt(13500*precipitation);
                    drops+=Mathf.RoundToInt(6400*Mathf.Clamp01(pv.RainMap!=null ? pv.FreezeFraction : pv.Weather.y));
                    drops = Mathf.RoundToInt(drops * Mathf.Sqrt(workScale));
                    cb.DrawProcedural(Matrix4x4.identity,material,2,MeshTopology.Triangles,drops*6,1,block);
                }
            }
            else
            {
                bool bounded = BeginScissor(cb, pv, cam, s);
                cb.DrawProcedural(Matrix4x4.identity, material, 1, MeshTopology.Triangles, 3, 1, block);
                if (bounded) cb.DisableScissorRect();
            }

            DrawForegroundIce(cb,pv,cam,s);
            // Distort the opaque backdrop while cloud moments are live. Composite
            // local smoke afterwards so a distant front cannot pull it sideways.
            if (refraction != null) BowShockPass.Draw(cb, refraction, pv, cam, s);
            FlightTrailPass.Draw(cb, trails, pv, cam, s);
            DrawBlast(cb, blast, pv, cam, s);
            pv.Aurora.Draw(cb,material,pv,cam,s);
            if (pv.CloudBuffer) VolumeCloudPass.ReleaseBuffers(cb, pv);
        }
    }
}
