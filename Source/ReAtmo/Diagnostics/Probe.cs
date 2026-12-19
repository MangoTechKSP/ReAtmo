using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ReAtmo.Compat;
using ReAtmo.Config;
using ReAtmo.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.Diagnostics
{
    /// <summary>
    /// Writes a plain-text inventory of the game's rendering state: cameras, lights, quality settings,
    /// celestial bodies and their stock atmosphere objects. Read-only; it changes nothing.
    /// </summary>
    public static class Probe
    {
        private static readonly CultureInfo CI = CultureInfo.InvariantCulture;

        private static readonly CameraEvent[] CameraEvents =
        {
            CameraEvent.BeforeDepthTexture, CameraEvent.AfterDepthTexture, CameraEvent.BeforeGBuffer, CameraEvent.AfterGBuffer,
            CameraEvent.BeforeLighting, CameraEvent.AfterLighting, CameraEvent.BeforeForwardOpaque, CameraEvent.AfterForwardOpaque,
            CameraEvent.BeforeSkybox, CameraEvent.AfterSkybox, CameraEvent.BeforeForwardAlpha, CameraEvent.AfterForwardAlpha,
            CameraEvent.BeforeImageEffectsOpaque, CameraEvent.AfterImageEffectsOpaque, CameraEvent.BeforeImageEffects,
            CameraEvent.AfterImageEffects, CameraEvent.AfterEverything
        };

        private static readonly LightEvent[] LightEvents =
        {
            LightEvent.BeforeShadowMap, LightEvent.AfterShadowMap, LightEvent.BeforeScreenspaceMask, LightEvent.AfterScreenspaceMask,
            LightEvent.BeforeShadowMapPass, LightEvent.AfterShadowMapPass
        };

        public static string Build(string label)
        {
            var sb = new StringBuilder(32 * 1024);
            sb.AppendLine("ReAtmo " + BuildInfo.Version + " probe: " + label);
            sb.AppendLine("time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CI) + "  scene: " + HighLogic.LoadedScene);
            sb.AppendLine();

            Section(sb, "SYSTEM", SystemSection);
            Section(sb, "QUALITY AND RENDER SETTINGS", Quality);
            Section(sb, "REATMO STATE", OwnState);
            Section(sb, "FRAME", Frame);
            Section(sb, "VOLUME PERFORMANCE", log => FeatureRegistry.Get<Clouds.VolumeCloudFeature>()?.Describe(log));
            Section(sb, "CAMERAS", Cameras);
            Section(sb, "LIGHTS", Lights);
            Section(sb, "STOCK SKY AND LIGHT CONTROLLERS", Controllers);
            Section(sb, "BODIES", Bodies);
            Section(sb, "BODY DETAIL", BodyDetail);
            Section(sb, "GAME SCRIPT INVENTORY", ScriptInventory);
            Section(sb, "LOADED ASSEMBLIES", Assemblies);
            return sb.ToString();
        }

        private static void Section(StringBuilder sb, string title, Action<StringBuilder> body)
        {
            sb.AppendLine("==== " + title);
            try { body(sb); }
            catch (Exception e) { sb.AppendLine("!! section failed: " + e); }
            sb.AppendLine();
        }

        // ------------------------------------------------------------------ sections

        private static void SystemSection(StringBuilder sb)
        {
            sb.AppendLine("unity " + Application.unityVersion + "  platform " + Application.platform);
            sb.AppendLine("gpu: " + SystemInfo.graphicsDeviceName + " | " + SystemInfo.graphicsDeviceVersion);
            sb.AppendLine("caps: " + PlatformCaps.Summary);
            sb.AppendLine("shaderLevel=" + SystemInfo.graphicsShaderLevel + " copyTexture=" + SystemInfo.copyTextureSupport
                + " maxCubemap=" + SystemInfo.maxCubemapSize + " uvStartsAtTop=" + SystemInfo.graphicsUVStartsAtTop
                + " asyncReadback=" + SystemInfo.supportsAsyncGPUReadback + " rtCount=" + SystemInfo.supportedRenderTargetCount);
            sb.AppendLine("RT formats: ARGBHalf=" + SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)
                + " ARGBFloat=" + SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBFloat)
                + " RGB111110=" + SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float)
                + " RHalf=" + SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RHalf)
                + " RGHalf=" + SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGHalf)
                + " R8=" + SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8)
                + " Depth=" + SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.Depth)
                + " Shadowmap=" + SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.Shadowmap));
            sb.AppendLine("screen " + Screen.width + "x" + Screen.height + " " + Screen.fullScreenMode + " dpi=" + Screen.dpi);
            sb.AppendLine("language: " + KSP.Localization.Localizer.CurrentLanguage);
        }

        private static void Quality(StringBuilder sb)
        {
            sb.AppendLine("level=" + QualitySettings.GetQualityLevel() + " colorSpace=" + QualitySettings.activeColorSpace
                + " aa=" + QualitySettings.antiAliasing + " pixelLights=" + QualitySettings.pixelLightCount
                + " aniso=" + QualitySettings.anisotropicFiltering + " vSync=" + QualitySettings.vSyncCount);
            sb.AppendLine("shadows=" + QualitySettings.shadows + " resolution=" + QualitySettings.shadowResolution
                + " cascades=" + QualitySettings.shadowCascades + " distance=" + F(QualitySettings.shadowDistance)
                + " projection=" + QualitySettings.shadowProjection + " nearPlaneOffset=" + F(QualitySettings.shadowNearPlaneOffset));
            sb.AppendLine("ambient: mode=" + RenderSettings.ambientMode + " light=" + C(RenderSettings.ambientLight)
                + " intensity=" + F(RenderSettings.ambientIntensity) + " sky=" + C(RenderSettings.ambientSkyColor));
            sb.AppendLine("skybox=" + (RenderSettings.skybox != null ? RenderSettings.skybox.name : "none")
                + " sun=" + (RenderSettings.sun != null ? RenderSettings.sun.name : "none")
                + " fog=" + RenderSettings.fog + " fogMode=" + RenderSettings.fogMode + " fogColor=" + C(RenderSettings.fogColor)
                + " fogDensity=" + F(RenderSettings.fogDensity));
            sb.AppendLine("reflection: mode=" + RenderSettings.defaultReflectionMode + " intensity=" + F(RenderSettings.reflectionIntensity));
        }

        private static void OwnState(StringBuilder sb)
        {
            sb.AppendLine("shaders: " + ShaderLibrary.Status);
            sb.AppendLine("aero: " + FeatureRegistry.Get<EnvironmentFeature>()?.AirStatus);
            foreach (string n in ShaderLibrary.ShaderNames) sb.AppendLine("  " + n);
            sb.AppendLine("conflicts: " + Join(ConflictDetector.Conflicts) + "  detected mods: " + Join(ConflictDetector.Detected));
            sb.AppendLine("profiles: " + Join(ConfigDatabase.ProfileNames) + "  global=" + ConfigDatabase.GlobalProfile);
            foreach (string p in ConfigDatabase.Problems) sb.AppendLine("  config problem: " + p);
            foreach (PlanetAssets assets in PlanetAssetCache.All)
                foreach (RenderCore.VolumeCloudLayer layer in assets.VolumeLayers)
                    sb.AppendLine("cloud volume " + assets.Body + "/" + layer.Name + " source="
                        + (layer.Flat.CoverageMap != null ? layer.Flat.CoverageMap.name : "procedural")
                        + " baked=" + layer.CoverageReady + " noise=" + RenderCore.CloudNoise.IsValid);

            foreach (RenderFeature f in FeatureRegistry.All)
                sb.AppendLine("feature " + f.Id + " enabled=" + f.Enabled.Value + " faulted=" + f.Faulted);
        }

        private static void Frame(StringBuilder sb)
        {
            sb.AppendLine("UT=" + (Planetarium.fetch != null ? Planetarium.GetUniversalTime().ToString("F1", CI) : "n/a")
                + " timeWarp=" + (TimeWarp.fetch != null ? F(TimeWarp.CurrentRate) : "n/a")
                + " mapView=" + (MapView.fetch != null && MapView.MapIsEnabled)
                + " cameraMode=" + (CameraManager.Instance != null ? CameraManager.Instance.currentCameraMode.ToString() : "n/a"));
            sb.AppendLine("scaledSpace " + (ScaledSpace.Instance != null ? "factor=" + F(ScaledSpace.ScaleFactor) : "absent")
                + " floatingOrigin=" + (FloatingOrigin.fetch != null ? V(FloatingOrigin.fetch.offset) : "n/a"));

            CelestialBody main = FlightGlobals.currentMainBody;
            sb.AppendLine("currentMainBody=" + (main != null ? main.bodyName + " inverseRotation=" + main.inverseRotation
                + " rotationAngle=" + main.rotationAngle.ToString("F3", CI) : "none")
                + " homeBody=" + SafeHomeBody());
            Vessel v = HighLogic.LoadedSceneIsFlight && FlightGlobals.fetch != null ? FlightGlobals.ActiveVessel : null;
            if (v != null)
                sb.AppendLine("vessel: " + v.vesselName + " alt=" + v.altitude.ToString("F0", CI) + " lat=" + v.latitude.ToString("F2", CI)
                    + " lon=" + v.longitude.ToString("F2", CI) + " situation=" + v.situation);

            if (Planetarium.fetch != null)
                sb.AppendLine("planetarium: rotation=" + Planetarium.fetch.rotation + " inverseRotAngle=" + Planetarium.InverseRotAngle.ToString("F3", CI)
                    + " up=" + V(Planetarium.up) + " forward=" + V(Planetarium.forward));

            Sun sun = Sun.Instance;
            if (sun != null)
            {
                sb.AppendLine("Sun.Instance: body=" + (sun.sun != null ? sun.sun.bodyName : "null") + " sunDirection=" + V(sun.sunDirection)
                    + " useLocalSpaceSunLight=" + sun.useLocalSpaceSunLight + " AU=" + sun.AU.ToString("G6", CI)
                    + " brightnessMultiplier=" + F(sun.brightnessMultiplier) + " fadeStart=" + F(sun.fadeStart) + " fadeEnd=" + F(sun.fadeEnd));
                Light l = sun.sunLight;
                if (l != null) sb.AppendLine("  sunLight: '" + l.name + "' forward=" + V3(l.transform.forward));
                if (main != null && sun.sun != null)
                    sb.AppendLine("  computed body->sun: " + V((sun.sun.position - main.position).normalized));
            }
            else sb.AppendLine("Sun.Instance: null");
            sb.AppendLine("ScaledSun.Instance: " + (ScaledSun.Instance != null ? Describe(ScaledSun.Instance.gameObject) : "null"));
        }

        private static void Cameras(StringBuilder sb)
        {
            Camera[] cams = Camera.allCameras;
            Array.Sort(cams, (a, b) => a.depth.CompareTo(b.depth));
            foreach (Camera c in cams)
            {
                CameraHook hook = c.GetComponent<CameraHook>();
                sb.AppendLine("camera '" + c.name + "' depth=" + F(c.depth) + " enabled=" + c.enabled + " layer=" + c.gameObject.layer
                    + (hook != null ? " [hooked as " + hook.Kind + "]" : ""));
                sb.AppendLine("  near=" + c.nearClipPlane.ToString("G6", CI) + " far=" + c.farClipPlane.ToString("G9", CI) + " fov=" + F(c.fieldOfView)
                    + " ortho=" + c.orthographic + " cullingMask=0x" + c.cullingMask.ToString("X8") + " " + LayerNames(c.cullingMask));
                sb.AppendLine("  clear=" + c.clearFlags + " bg=" + C(c.backgroundColor) + " path=" + c.renderingPath + "/" + c.actualRenderingPath
                    + " hdr=" + c.allowHDR + " msaa=" + c.allowMSAA + " target=" + (c.targetTexture != null ? c.targetTexture.name + " " + c.targetTexture.format : "screen")
                    + " rect=" + c.pixelWidth + "x" + c.pixelHeight);
                sb.AppendLine("  depthTextureMode=" + c.depthTextureMode + (hook != null ? " (before ReAtmo: " + hook.OriginalDepthMode + ")" : "")
                    + " occlusion=" + c.useOcclusionCulling + " opaqueSort=" + c.opaqueSortMode + " transparencySort=" + c.transparencySortMode);
                sb.AppendLine("  position=" + V3(c.transform.position) + " forward=" + V3(c.transform.forward)
                    + " parent=" + (c.transform.parent != null ? c.transform.parent.name : "none"));
                sb.AppendLine("  components: " + Components(c.gameObject));
                if (hook != null) PlanetCollector.Describe(c, sb);
                foreach (CameraEvent evt in CameraEvents)
                {
                    CommandBuffer[] bufs = c.GetCommandBuffers(evt);
                    if (bufs.Length == 0) continue;
                    var names = new List<string>();
                    foreach (CommandBuffer b in bufs) names.Add(b.name);
                    sb.AppendLine("  commandBuffers " + evt + ": " + Join(names));
                }
            }
        }

        private static void Lights(StringBuilder sb)
        {
            foreach (Light l in UnityEngine.Object.FindObjectsOfType<Light>())
            {
                // Part lights are numerous and irrelevant; directional lights are what the atmosphere works with.
                if (l.type != LightType.Directional) continue;
                sb.AppendLine("light '" + l.name + "' enabled=" + l.enabled + " active=" + l.gameObject.activeInHierarchy + " layer=" + l.gameObject.layer
                    + " color=" + C(l.color) + " intensity=" + F(l.intensity) + " bounce=" + F(l.bounceIntensity));
                sb.AppendLine("  shadows=" + l.shadows + " strength=" + F(l.shadowStrength) + " bias=" + F(l.shadowBias) + " normalBias=" + F(l.shadowNormalBias)
                    + " nearPlane=" + F(l.shadowNearPlane) + " resolution=" + l.shadowResolution + " customRes=" + l.shadowCustomResolution
                    + " renderMode=" + l.renderMode + " cullingMask=0x" + l.cullingMask.ToString("X8") + " cookie=" + (l.cookie != null ? l.cookie.name : "none"));
                sb.AppendLine("  forward=" + V3(l.transform.forward) + " parent=" + (l.transform.parent != null ? l.transform.parent.name : "none")
                    + " components: " + Components(l.gameObject));
                foreach (LightEvent evt in LightEvents)
                {
                    CommandBuffer[] bufs = l.GetCommandBuffers(evt);
                    if (bufs.Length == 0) continue;
                    var names = new List<string>();
                    foreach (CommandBuffer b in bufs) names.Add(b.name);
                    sb.AppendLine("  commandBuffers " + evt + ": " + Join(names));
                }
            }
        }

        private static void Controllers(StringBuilder sb)
        {
            GalaxyCubeControl g = GalaxyCubeControl.Instance;
            if (g != null)
                sb.AppendLine("GalaxyCubeControl on '" + g.name + "' enabled=" + g.enabled + " min=" + C(g.minGalaxyColor) + " max=" + C(g.maxGalaxyColor)
                    + " atmosFadeLimit=" + F(g.atmosFadeLimit) + " glareFadeLimit=" + F(g.glareFadeLimit) + " daytimeFadeLimit=" + F(g.daytimeFadeLimit)
                    + " airPressureFade=" + F(g.airPressureFade) + " tgt=" + (g.tgt != null ? g.tgt.name : "null") + " | " + Describe(g.gameObject));
            else sb.AppendLine("GalaxyCubeControl: null");

            foreach (SkySphereControl s in UnityEngine.Object.FindObjectsOfType<SkySphereControl>())
                sb.AppendLine("SkySphereControl on '" + s.name + "' enabled=" + s.enabled + " skyFadeStart=" + F(s.skyFadeStart)
                    + " atmosphereLimit=" + F(s.atmosphereLimit) + " dayTimeSpaceColorShift=" + C(s.dayTimeSpaceColorShift) + " | " + Describe(s.gameObject));

            DynamicAmbientLight d = DynamicAmbientLight.Instance;
            if (d != null)
                sb.AppendLine("DynamicAmbientLight on '" + d.name + "' enabled=" + d.enabled + " vacuum=" + C(d.vacuumAmbientColor)
                    + " default=" + C(d.defaultAmbientColor) + " disableDynamicAmbient=" + d.disableDynamicAmbient + " boost=" + F(d.boostFactor));
            else sb.AppendLine("DynamicAmbientLight: null");

            SunFlare f = SunFlare.Instance;
            if (f != null)
                sb.AppendLine("SunFlare on '" + f.name + "' enabled=" + f.enabled + " body=" + (f.sun != null ? f.sun.bodyName : "null")
                    + " flare=" + (f.sunFlare != null ? "brightness " + F(f.sunFlare.brightness) + " enabled " + f.sunFlare.enabled : "null")
                    + " brightnessMultiplier=" + F(f.brightnessMultiplier) + " | " + Describe(f.gameObject));
            else sb.AppendLine("SunFlare: null");

            foreach (UnderwaterFog u in UnityEngine.Object.FindObjectsOfType<UnderwaterFog>())
                sb.AppendLine("UnderwaterFog on '" + u.name + "' enabled=" + u.enabled + " | " + Describe(u.gameObject));
        }

        private static void Bodies(StringBuilder sb)
        {
            List<CelestialBody> bodies = FlightGlobals.Bodies;
            if (bodies == null) { sb.AppendLine("FlightGlobals.Bodies is null"); return; }
            foreach (CelestialBody b in bodies)
            {
                BodyBinding bind = BodyRegistry.Get(b);
                sb.AppendLine(b.bodyName + " (" + b.displayName + ") R=" + b.Radius.ToString("F0", CI) + " star=" + b.isStar
                    + " atmo=" + b.atmosphere + (b.atmosphere ? " depth=" + b.atmosphereDepth.ToString("F0", CI) + " p0=" + b.atmospherePressureSeaLevel.ToString("F2", CI)
                        + " ambient=" + C(b.atmosphericAmbientColor) : "")
                    + " ocean=" + b.ocean + " pqs=" + (b.pqsController != null) + " afg=" + (b.afg != null)
                    + " rotPeriod=" + b.rotationPeriod.ToString("F0", CI) + " parent=" + (b.referenceBody != null && b.referenceBody != b ? b.referenceBody.bodyName : "-")
                    + " config=" + (bind != null && bind.Config != null ? bind.Config.Id : "none"));
            }
        }

        private static void BodyDetail(StringBuilder sb)
        {
            List<CelestialBody> bodies = FlightGlobals.Bodies;
            if (bodies == null) return;
            CelestialBody main = FlightGlobals.currentMainBody ?? SafeHomeBodyObject();

            foreach (CelestialBody b in bodies)
            {
                bool detailed = b == main || b.isStar;
                if (!detailed && b.afg == null) continue;

                sb.AppendLine("-- " + b.bodyName + (b == main ? " (main)" : ""));
                AtmosphereFromGround afg = b.afg;
                if (afg != null)
                {
                    sb.AppendLine("  afg: " + Describe(afg.gameObject) + " scriptEnabled=" + afg.enabled);
                    sb.AppendLine("  afg params: inner=" + F(afg.innerRadius) + " outer=" + F(afg.outerRadius) + " Kr=" + F(afg.Kr) + " Km=" + F(afg.Km)
                        + " ESun=" + F(afg.ESun) + " g=" + F(afg.g) + " samples=" + F(afg.samples) + " scale=" + F(afg.scale) + " scaleDepth=" + F(afg.scaleDepth)
                        + " waveLength=" + C(afg.waveLength) + " doScale=" + afg.doScale + " exposure=" + F(afg.exposure));
                    foreach (Renderer r in afg.GetComponents<Renderer>()) sb.AppendLine("  afg renderer: " + RendererInfo(r));
                }

                if (b.scaledBody != null)
                {
                    sb.AppendLine("  scaledBody: " + Describe(b.scaledBody) + " localScale=" + V3(b.scaledBody.transform.localScale));
                    Renderer sr = b.scaledBody.GetComponent<Renderer>();
                    if (sr != null)
                    {
                        sb.AppendLine("  scaled renderer: " + RendererInfo(sr));
                        if (detailed || b.atmosphere) MaterialProperties(sb, sr.sharedMaterial, "    ");
                    }
                    Hierarchy(sb, b.scaledBody.transform, "    ", 0, 2);
                }

                if (detailed && b.pqsController != null)
                {
                    PQS pqs = b.pqsController;
                    sb.AppendLine("  pqs: " + Describe(pqs.gameObject) + " radius=" + pqs.radius.ToString("F0", CI) + " active=" + pqs.isActive);
                    if (pqs.surfaceMaterial != null) sb.AppendLine("  pqs surface: " + MaterialInfo(pqs.surfaceMaterial));
                    foreach (PQS child in pqs.GetComponentsInChildren<PQS>(true))
                    {
                        if (child == pqs) continue;
                        sb.AppendLine("  pqs child: " + Describe(child.gameObject) + " radius=" + child.radius.ToString("F0", CI) + " active=" + child.isActive
                            + (child.surfaceMaterial != null ? " material: " + MaterialInfo(child.surfaceMaterial) : ""));
                        if (child.surfaceMaterial != null) MaterialProperties(sb, child.surfaceMaterial, "    ");
                    }
                }
            }
        }

        private static void ScriptInventory(StringBuilder sb)
        {
            var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (MonoBehaviour mb in UnityEngine.Object.FindObjectsOfType<MonoBehaviour>())
            {
                if (mb == null) continue;
                Type t = mb.GetType();
                string asm = t.Assembly.GetName().Name;
                // Parts, UI widgets and Unity UI are noise here; keep the game's own scripts and other mods.
                if (asm.StartsWith("UnityEngine", StringComparison.Ordinal) || asm == "Unity.TextMeshPro") continue;
                string key = asm + " :: " + t.FullName;
                int n;
                counts.TryGetValue(key, out n);
                counts[key] = n + 1;
            }
            var line = new StringBuilder();
            foreach (KeyValuePair<string, int> kv in counts)
            {
                // Only scripts that plausibly touch rendering, to keep the report readable.
                string k = kv.Key;
                if (!(Contains(k, "Camera") || Contains(k, "Sun") || Contains(k, "Sky") || Contains(k, "Galaxy") || Contains(k, "Atmo")
                    || Contains(k, "Ambient") || Contains(k, "Light") || Contains(k, "Fog") || Contains(k, "Ocean") || Contains(k, "Scaled")
                    || Contains(k, "Shadow") || Contains(k, "Flare") || Contains(k, "PQS ") || Contains(k, "Reflection") || Contains(k, "PostProcess")
                    || Contains(k, "Underwater") || Contains(k, "Planetarium") || Contains(k, "FXDepth") || Contains(k, "Aero")
                    || !k.StartsWith("Assembly-CSharp", StringComparison.Ordinal)))
                    continue;
                sb.AppendLine("  " + kv.Value + " x " + k);
            }
        }

        private static void Assemblies(StringBuilder sb)
        {
            sb.AppendLine(Join(ConflictDetector.AllAssemblies));
        }

        // ------------------------------------------------------------------ helpers

        private static bool Contains(string s, string part) { return s.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0; }

        private static string SafeHomeBody()
        {
            CelestialBody b = SafeHomeBodyObject();
            return b != null ? b.bodyName : "n/a";
        }

        private static CelestialBody SafeHomeBodyObject()
        {
            try { return FlightGlobals.GetHomeBody(); }
            catch { return null; }
        }

        private static string Describe(GameObject go)
        {
            if (go == null) return "null";
            return "'" + go.name + "' layer=" + go.layer + " active=" + go.activeInHierarchy + " [" + Components(go) + "]";
        }

        private static string Components(GameObject go)
        {
            var names = new List<string>();
            foreach (Component c in go.GetComponents<Component>())
            {
                if (c == null || c is Transform) continue;
                var b = c as Behaviour;
                names.Add(c.GetType().Name + (b != null && !b.enabled ? "(off)" : ""));
            }
            return Join(names);
        }

        private static void Hierarchy(StringBuilder sb, Transform t, string indent, int depth, int maxDepth)
        {
            for (int i = 0; i < t.childCount; i++)
            {
                Transform child = t.GetChild(i);
                sb.AppendLine(indent + "child " + Describe(child.gameObject));
                Renderer r = child.GetComponent<Renderer>();
                if (r != null) sb.AppendLine(indent + "  renderer: " + RendererInfo(r));
                if (depth < maxDepth) Hierarchy(sb, child, indent + "  ", depth + 1, maxDepth);
            }
        }

        private static string RendererInfo(Renderer r)
        {
            return r.GetType().Name + " enabled=" + r.enabled + " shadowCasting=" + r.shadowCastingMode + " receiveShadows=" + r.receiveShadows
                + " material: " + MaterialInfo(r.sharedMaterial);
        }

        private static string MaterialInfo(Material m)
        {
            if (m == null) return "null";
            return "'" + m.name + "' shader='" + (m.shader != null ? m.shader.name : "null") + "' queue=" + m.renderQueue
                + " keywords=[" + string.Join(" ", m.shaderKeywords) + "]";
        }

        private static void MaterialProperties(StringBuilder sb, Material m, string indent)
        {
            if (m == null || m.shader == null) return;
            Shader s = m.shader;
            int n = s.GetPropertyCount();
            for (int i = 0; i < n; i++)
            {
                string name = s.GetPropertyName(i);
                ShaderPropertyType type = s.GetPropertyType(i);
                string value;
                switch (type)
                {
                    case ShaderPropertyType.Color: value = C(m.GetColor(name)); break;
                    case ShaderPropertyType.Vector: value = m.GetVector(name).ToString("G4"); break;
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range: value = m.GetFloat(name).ToString("G6", CI); break;
                    case ShaderPropertyType.Texture:
                        Texture t = m.GetTexture(name);
                        value = t != null ? "'" + t.name + "' " + t.GetType().Name + " " + t.width + "x" + t.height : "none";
                        break;
                    default: value = "?"; break;
                }
                sb.AppendLine(indent + name + " (" + type + ") = " + value);
            }
        }

        private static string LayerNames(int mask)
        {
            var names = new List<string>();
            for (int i = 0; i < 32; i++)
            {
                if ((mask & (1 << i)) == 0) continue;
                string n = LayerMask.LayerToName(i);
                names.Add(i + (string.IsNullOrEmpty(n) ? "" : ":" + n));
            }
            return "{" + string.Join(",", names.ToArray()) + "}";
        }

        private static string Join(IEnumerable<string> items)
        {
            var list = new List<string>(items);
            return list.Count == 0 ? "(none)" : string.Join(", ", list.ToArray());
        }

        private static string F(float v) { return v.ToString("G6", CI); }
        private static string C(Color c) { return "(" + c.r.ToString("0.###", CI) + "," + c.g.ToString("0.###", CI) + "," + c.b.ToString("0.###", CI) + "," + c.a.ToString("0.###", CI) + ")"; }
        private static string V3(Vector3 v) { return "(" + v.x.ToString("G6", CI) + "," + v.y.ToString("G6", CI) + "," + v.z.ToString("G6", CI) + ")"; }
        private static string V(Vector3d v) { return "(" + v.x.ToString("G9", CI) + "," + v.y.ToString("G9", CI) + "," + v.z.ToString("G9", CI) + ")"; }
    }
}
