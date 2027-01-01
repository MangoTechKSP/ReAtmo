using System.Collections.Generic;
using ReAtmo.Atmosphere;
using ReAtmo.Clouds;
using ReAtmo.Config;
using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo.Rendering
{
    /// <summary>
    /// Everything needed to draw one body with its active config: the atmosphere medium and its tables, and
    /// the 2D cloud layers. Built once per body and kept until the configs or the profile selection change.
    /// </summary>
    public sealed class PlanetAssets
    {
        public string Body;
        public BodyConfig Config;
        public double RadiusM;
        public double AtmosphereHeightM;

        /// <summary>Null when the config has no usable ATMOSPHERE.</summary>
        public AtmosphereMedium Medium;
        public AtmosphereLuts Luts;

        /// <summary>Explicit shell layers, available when the body uses 2D rendering.</summary>
        public readonly List<FlatCloudLayer> FlatLayers = new List<FlatCloudLayer>();
        public readonly List<VolumeCloudLayer> VolumeLayers = new List<VolumeCloudLayer>();
        /// <summary>Every layer in 2D form for the menu, map, distant planets and fallback.</summary>
        public readonly List<FlatCloudLayer> MenuLayers = new List<FlatCloudLayer>();

        public int LastVolumeRequest = -100;
        public bool HasAtmosphere { get { return Medium != null; } }
        public bool LutsReady { get { return Luts != null && Luts.IsValid; } }

        internal bool NeedsScaledMap;
        private Texture inspectedMap, installedMap;
        private bool searchedMaps;
        internal string MapPrefix;
        private bool placeholder;
        private Mesh projectedMesh;
        private Vector4 projection;
        private static class ScaledMaps
        {
            // Prefer dedicated cloud textures. The active colour map is the
            // next best source on planets without a solid visible surface.
            internal static readonly int[] Properties = {
                Shader.PropertyToID("_CloudMap"), Shader.PropertyToID("_CloudTex"),
                Shader.PropertyToID("_CloudsTex"), Shader.PropertyToID("_MainTex"),
                Shader.PropertyToID("_BaseMap"), Shader.PropertyToID("_AlbedoTex"),
                Shader.PropertyToID("_ColorMap")
            };
        }

        internal void BindScaledMap(Renderer renderer, Material material)
        {
            if (!NeedsScaledMap) return;
            Texture map = null;
            Matrix4x4 frame = Matrix4x4.identity;
            if (renderer != null && material != null)
            {
                foreach (int id in ScaledMaps.Properties)
                {
                    if (!material.HasProperty(id)) continue;
                    var candidate = material.GetTexture(id);
                    if (candidate == null || candidate.dimension != UnityEngine.Rendering.TextureDimension.Tex2D ||
                        candidate.width < 64 || candidate.width != 2 * candidate.height ||
                        candidate is RenderTexture rt && !rt.IsCreated()) continue;
                    var scale = material.GetTextureScale(id);
                    var offset = material.GetTextureOffset(id);
                    // Only global charts can be represented by a rigid sphere
                    // transform. Reject tiled detail masks and atlas subrects.
                    if (Mathf.Abs(Mathf.Abs(scale.x)-1) > 0.0001f || Mathf.Abs(Mathf.Abs(scale.y)-1) > 0.0001f ||
                        Mathf.Abs(offset.y + 0.5f * scale.y - 0.5f) > 0.0001f) continue;
                    if (candidate != inspectedMap)
                    {
                        inspectedMap = candidate;
                        string name = candidate.name ?? "";
                        placeholder = name.IndexOf("transparent", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                            name.IndexOf("blank_color", System.StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                    if (placeholder) continue;
                    var filter = renderer.GetComponent<MeshFilter>();
                    var mesh = filter != null ? filter.sharedMesh : null;
                    if (mesh != projectedMesh || projection.x == 0)
                    {
                        projectedMesh = mesh;
                        projection = SurfaceProjection(mesh);
                    }
                    float turns = projection.y * scale.x + offset.x - 0.5f;
                    frame = Matrix4x4.Rotate(Quaternion.AngleAxis(-360 * turns, Vector3.up)) *
                        Matrix4x4.Scale(new Vector3(1, projection.z * scale.y, projection.x * scale.x));
                    map = candidate;
                    break;
                }
            }
            if (map == null)
            {
                if (!searchedMaps)
                {
                    installedMap = FlatLayerBuilder.FindScaledMap(Body, MapPrefix);
                    searchedMaps = true;
                }
                map = installedMap;
            }
            foreach (var layer in FlatLayers)
            {
                if (!layer.RequiresScaledMap) continue;
                layer.CoverageMap = map;
                layer.ScaledMapFrame = frame;
            }
        }

        // Borrow the scaled planet's colour map without changing its sampler
        // or requiring CPU access to its (usually compressed) pixels.
        public void BindSurface(Renderer renderer)
        {
            int first = 0;
            for (; first < MenuLayers.Count; first++)
            {
                var layer = MenuLayers[first];
                if (layer.SurfaceClimate && layer.SurfaceColor == null) break;
            }
            if (first == MenuLayers.Count || renderer == null) return;

            var material = renderer.sharedMaterial;
            if (material == null || !material.HasProperty("_MainTex")) return;
            Texture color = material.GetTexture("_MainTex");
            if (color == null || color.width < 64 || color.width != 2 * color.height) return;
            var filter = renderer.GetComponent<MeshFilter>();
            var mesh = filter != null ? filter.sharedMesh : null;
            Vector4 uv = SurfaceProjection(mesh);
            Vector2 scale = material.GetTextureScale("_MainTex"), offset = material.GetTextureOffset("_MainTex");
            Vector4 surfaceUv = new Vector4(uv.x * scale.x, uv.y * scale.x + offset.x,
                uv.z * scale.y, uv.w * scale.y + offset.y);
            for (int i = first; i < MenuLayers.Count; i++)
            {
                var layer = MenuLayers[i];
                if (!layer.SurfaceClimate || layer.SurfaceColor != null) continue;
                layer.SurfaceUV = surfaceUv;
                layer.SurfaceColor = color;
                foreach (var volume in VolumeLayers)
                    if (volume.Flat == layer) volume.Release();
                Log.Info("surface climate " + Body + ": " + color.name + " UV=" + layer.SurfaceUV);
            }
        }

        // Fit seam and handedness from the sphere itself; a longitude offset
        // hard-coded for one texture pack can put rain shadows over the ocean.
        static Vector4 SurfaceProjection(Mesh mesh)
        {
            var fallback = new Vector4(1, 0.5f, 1, 0.5f);
            if (mesh == null || !mesh.isReadable) return fallback;
            var vertices = mesh.vertices;
            var uv = mesh.uv;
            if (vertices.Length != uv.Length) return fallback;
            Vector2 positive = Vector2.zero, negative = Vector2.zero;
            float latitude = 0;
            for (int i = 0; i < vertices.Length; i += Mathf.Max(1, vertices.Length / 512))
            {
                Vector3 n = vertices[i].normalized;
                if (Mathf.Abs(n.y) > 0.97f) continue;
                float angle = Mathf.Atan2(n.z, n.x), u = uv[i].x * 2 * Mathf.PI;
                positive += new Vector2(Mathf.Cos(u - angle), Mathf.Sin(u - angle));
                negative += new Vector2(Mathf.Cos(u + angle), Mathf.Sin(u + angle));
                latitude += n.y * (uv[i].y - 0.5f);
            }
            bool reverse = negative.sqrMagnitude > positive.sqrMagnitude;
            Vector2 axis = reverse ? negative : positive;
            if (axis.sqrMagnitude < 4) return fallback;
            return new Vector4(reverse ? -1 : 1, Mathf.Atan2(axis.y, axis.x) / (2 * Mathf.PI),
                latitude < 0 ? -1 : 1, 0.5f);
        }

        /// <summary>Builds the atmosphere tables if they are missing (first use, or the device dropped them).</summary>
        public void EnsureLuts(Material lutMaterial)
        {
            if (Medium == null || lutMaterial == null || LutsReady) return;
            if (Luts == null) Luts = new AtmosphereLuts();
            Luts.Build(lutMaterial, Medium);
            Log.Info("atmosphere tables built for " + Body + " (" + Config.Id + ")");
        }

        public void Release()
        {
            if (Luts != null) Luts.Release();
            Luts = null;
            foreach (VolumeCloudLayer layer in VolumeLayers) layer.Release();
        }
    }

    public static class PlanetAssetCache
    {
        private static readonly Dictionary<string, PlanetAssets> byBody = new Dictionary<string, PlanetAssets>();
        private static readonly HashSet<string> without = new HashSet<string>();

        public static Dictionary<string, PlanetAssets>.ValueCollection All { get { return byBody.Values; } }

        internal static bool HasReadyAtmosphere(string body)
        {
            return body != null && byBody.TryGetValue(body, out var assets)
                && assets.Medium != null && !assets.Medium.IsVacuum && assets.LutsReady;
        }

        /// <returns>Null when no config covers the body or the config has nothing drawable.</returns>
        public static PlanetAssets Get(string body, double radiusM, double atmosphereHeightM)
        {
            PlanetAssets a;
            if (byBody.TryGetValue(body, out a)) return a;
            if (without.Contains(body)) return null;

            var binding = BodyRegistry.Get(body);
            BodyConfig cfg = binding?.Config ?? ConfigDatabase.Resolve(body);
            if (cfg == null || radiusM <= 0.0)
            {
                without.Add(body);
                return null;
            }

            a = new PlanetAssets { Body = body, Config = cfg, RadiusM = radiusM, AtmosphereHeightM = atmosphereHeightM };

            var problems = new List<string>();
            a.Medium = MediumBuilder.Build(cfg.Atmosphere, radiusM, atmosphereHeightM, problems);
            double depth = a.Medium != null ? a.Medium.Height * 1000.0 : atmosphereHeightM;

            FlatCloudLayer ice = null;
            foreach (CloudLayerConfig layer in cfg.CloudLayers)
            {
                if (layer.Volumetric)
                {
                    VolumeCloudLayer volume = VolumeLayerBuilder.Build(layer, cfg.Id, radiusM, depth);
                    if (volume == null) continue;
                    // Explicit coverage, imported presets and unrelated planets
                    // must never be replaced by a bundled weather atlas.
                    bool native = cfg.Profile == "Default" && (
                        body == "Earth" && layer.Name == "EarthTradeWinds" ||
                        body == "Kerbin" && layer.Name == "KerbinTradeWinds" ||
                        body == "Laythe" && layer.Name == "LaytheSeaClouds") ||
                        cfg.Profile == "Stock" && (body == "Kerbin" && layer.Name == "KerbinClouds" ||
                            body == "Laythe" && layer.Name == "LaytheClouds") ||
                        cfg.Profile == "SolarSystem" && body == "Earth" && layer.Name == "TradeWinds";
                    if (native && !volume.Flat.Cirrus && layer.Coverage?.IsValid != true && ice == null)
                    {
                        Texture2D atlas = FlatLayerBuilder.Atlas(body);
                        if (atlas != null)
                        {
                            var planet = binding?.Body;
                            if (body == "Laythe") planet = planet?.referenceBody;
                            double year = planet?.orbit?.period ?? 0;
                            ice = volume.ApplyAtlas(body, atlas, radiusM, depth, year, cfg.Profile != "Default");
                        }
                    }
                    a.VolumeLayers.Add(volume);
                    a.MenuLayers.Add(volume.Flat);
                }
                else
                {
                    if (ice != null && cfg.Profile == "SolarSystem" && layer.Name == "EarthCirrus" &&
                        layer.Coverage?.IsValid != true) continue;
                    FlatCloudLayer flat = FlatLayerBuilder.Build(layer, cfg.Id, radiusM, depth);
                    if (flat == null) continue;
                    if (flat.RequiresScaledMap)
                    {
                        a.NeedsScaledMap = true;
                        a.MapPrefix = layer.Node.GetValue("mapPrefix");
                    }
                    a.FlatLayers.Add(flat);
                    a.MenuLayers.Add(flat);
                }
            }
            if (ice != null)
            {
                a.FlatLayers.Add(ice);
                a.MenuLayers.Add(ice);
            }

            a.BindSurface(binding?.ScaledRenderer);
            foreach (string p in problems) Log.Warn(cfg.Id + ": " + p);
            Log.Info("planet assets for " + body + " from " + cfg.Id + ": atmosphere=" + (a.Medium != null)
                + ", 2D cloud layers=" + a.FlatLayers.Count + ", volumetric cloud layers=" + a.VolumeLayers.Count + ", menu layers=" + a.MenuLayers.Count);

            if (a.Medium == null && a.MenuLayers.Count == 0)
            {
                without.Add(body);
                return null;
            }
            byBody[body] = a;
            return a;
        }

        /// <summary>Drops everything; the next request rebuilds from the current configs.</summary>
        public static void Clear(bool changingScene = false)
        {
            foreach (PlanetAssets a in byBody.Values) a.Release();
            FlatLayerBuilder.ClearMaps(changingScene);
            byBody.Clear();
            without.Clear();
        }
    }
}
