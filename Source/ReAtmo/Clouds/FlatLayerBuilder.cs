using System.Collections.Generic;
using System.IO;
using ReAtmo.Rendering;
using ReAtmo.Atmosphere;
using ReAtmo.Config;
using ReAtmo.RenderCore;
using UnityEngine;

namespace ReAtmo.Clouds
{
    /// <summary>
    /// Builds the runtime description of a 2D cloud layer from a CLOUD_LAYER config node.
    ///
    ///   CLOUD_LAYER
    ///   {
    ///       name = Clouds
    ///       type = Flat
    ///       altitude = 0.07H        height of the layer above sea level
    ///       thickness = 0.02H       only used for shading (relief, shadows)
    ///       color = 1, 1, 1
    ///       opacity = 1
    ///       PROCEDURAL              generated coverage, omitted for COVERAGE or climate = scaled
    ///       {
    ///           coverage = 0.5      fraction of the sky with cloud
    ///           featureSize = 0.3R  size of weather systems
    ///           detailSize = 0.2H   size of the small billows that shape the edges
    ///           warp = 0.7          how strongly the pattern is bent into fronts and swirls
    ///           bands = 1           strength of the cloudy / clear latitude bands
    ///           erosion = 0.55      how ragged the edges are
    ///           seed = 0
    ///       }
    ///       MOTION
    ///       {
    ///           wind = 8            eastward drift, metres per second
    ///           evolution = 1       how fast the pattern itself changes
    ///       }
    ///       SHADOW
    ///       {
    ///           strength = 0.6      darkening of the surface under the clouds
    ///       }
    ///   }
    /// </summary>
    public static class FlatLayerBuilder
    {
        private static readonly HashSet<string> reported = new HashSet<string>();

        /// <returns>Null when the layer has nothing to draw from (no procedural field, mapped climate or coverage map).</returns>
        public static FlatCloudLayer Build(CloudLayerConfig cfg, string owner, double radiusM, double atmosphereHeightM)
            => Build(cfg, owner, radiusM, atmosphereHeightM, out _);

        internal static FlatCloudLayer Build(CloudLayerConfig cfg, string owner, double radiusM, double atmosphereHeightM, out float bottomKm)
        {
            bottomKm = 0;
            ConfigNode node = cfg.Node;
            ConfigNode procedural = node.GetNode("PROCEDURAL");
            Texture map = ResolveMap(cfg, owner);
            bool scaled = !cfg.Volumetric && node.GetValue("climate") == "scaled" && cfg.Coverage?.IsValid != true;
            if (procedural == null && map == null && !scaled) return null;

            // With no atmosphere depth to relate to, fall back to fractions of the radius.
            double h = atmosphereHeightM > 0.0 ? atmosphereHeightM : radiusM * 0.1;
            // A volume may start at sea level. A flat shell there would coincide with the ground.
            double altitudeM = MediumBuilder.LengthOr(node, "altitude", (cfg.Volumetric ? 0.02 : 0.07) * h,
                radiusM, h, allowZero: cfg.Volumetric);
            double thicknessM = MediumBuilder.LengthOr(node, "thickness", (cfg.Volumetric ? 0.05 : 0.02) * h, radiusM, h);
            // Translated layers describe vertical extent on each type.
            // Use their union when no explicit thickness overrides it.
            var types = cfg.Volumetric ? node.GetNode("TYPES") : null;
            if (types != null && !node.HasValue("thickness"))
            {
                double low = double.PositiveInfinity, high = 0.0;
                foreach (var item in types.GetNodes("TYPE"))
                {
                    double lo = MediumBuilder.LengthOr(item, "bottom", 0, radiusM, h);
                    double hi = MediumBuilder.LengthOr(item, "top", 0, radiusM, h);
                    if (hi <= lo) continue;
                    low = System.Math.Min(low, lo);
                    high = System.Math.Max(high, hi);
                }
                if (high > low)
                {
                    altitudeM = low;
                    thicknessM = high - low;
                }
            }
            // Derive the proxy, weather frequencies and wind radius from the same shell.
            if (cfg.Volumetric)
            {
                // Match the marcher's minimum extent before computing the proxy and weather scale.
                thicknessM = System.Math.Max(50.0, thicknessM);
                bottomKm = (float)(altitudeM / 1000.0);
                altitudeM += thicknessM * 0.5;
            }
            double shellM = radiusM + altitudeM;

            var layer = new FlatCloudLayer
            {
                Name = cfg.Name,
                VolumeProxy = cfg.Volumetric,
                ShellRadiusM = (float)shellM,
                AltitudeKm = (float)(altitudeM / 1000.0),
                ThicknessKm = (float)(thicknessM / 1000.0),
                Opacity = Mathf.Clamp01(MediumBuilder.Float(node.GetValue("opacity"), 1f)),
                Tint = ParseColor(node.GetValue("color"))
            };

            string morphology = node.GetValue("morphology");
            string climate = node.GetValue("climate");
            // Older procedural Earth presets did not declare their climate.
            // Imported maps and explicit climate selections retain their parameters.
            layer.AnnualWeather = climate == "earth" || climate == null && cfg.Volumetric && map == null
                && owner.StartsWith("Earth@", System.StringComparison.Ordinal);
            layer.Cirrus = morphology == "cirrus";
            layer.WeatherTypes = layer.Cirrus || morphology == "weather" || layer.AnnualWeather && morphology == null;
            layer.SurfaceClimate = climate == "surface" && map == null;
            if (scaled)
            {
                // A gas giant's visible surface already consists of clouds.
                // Use luminance for coverage, excluding specular/alpha data.
                layer.RequiresScaledMap = true;
                layer.MapChannel = new Vector4(0.2126f, 0.7152f, 0.0722f, 0);
                layer.Coverage = Mathf.Clamp01(MediumBuilder.Float(node.GetValue("coverage"), 0.45f));
                layer.Erosion = 0;
            }
            else if (map == null)
            {
                layer.Coverage = Mathf.Clamp01(MediumBuilder.Float(procedural.GetValue("coverage"), 0.5f));
                layer.Warp = MediumBuilder.Float(procedural.GetValue("warp"), 0.7f);
                layer.Jets = Mathf.Clamp01(MediumBuilder.Float(procedural.GetValue("jets"), 0f));
                layer.Bands = MediumBuilder.Float(procedural.GetValue("bands"), 1f);
                layer.Erosion = Mathf.Clamp01(MediumBuilder.Float(procedural.GetValue("erosion"), 0.55f));
                layer.Seed = MediumBuilder.Float(procedural.GetValue("seed"), 0f);

                double feature = MediumBuilder.LengthOr(procedural, "featureSize", 0.3 * radiusM, radiusM, h);
                double detail = MediumBuilder.LengthOr(procedural, "detailSize", 0.2 * h, radiusM, h);
                layer.BaseFrequency = (float)(shellM / feature);
                layer.DetailFrequency = (float)(shellM / detail);
            }
            else
            {
                layer.CoverageMap = map;
                layer.MapChannel = CoverageImages.Mask(map is RenderTexture ? 'R' : cfg.Coverage.Channel);
                layer.Coverage = Mathf.Clamp01(MediumBuilder.Float(node.GetValue("coverage"), 0.5f));
                ConfigNode coverage = node.GetNode("COVERAGE") ?? node.GetNode("FLAT").GetNode("MAP");
                layer.MapLongitudeOffset = MediumBuilder.Float(coverage.GetValue("longitudeOffset"), 0f) / 360f;
                layer.MapGain = Mathf.Max(0f, MediumBuilder.Float(coverage.GetValue("gain"), 1f));
                // The map says where clouds are; the generated billows only roughen the edges.
                layer.DetailFrequency = (float)(shellM / (0.2 * h));
            }

            ConfigNode motion = node.GetNode("MOTION");
            if (motion != null)
            {
                layer.WindSpeed = MediumBuilder.Float(motion.GetValue("wind"), layer.WindSpeed);
                layer.Evolution = MediumBuilder.Float(motion.GetValue("evolution"), layer.Evolution);
            }

            ConfigNode shadow = node.GetNode("SHADOW");
            if (shadow != null) layer.ShadowStrength = Mathf.Clamp01(MediumBuilder.Float(shadow.GetValue("strength"), layer.ShadowStrength));

            return layer;
        }

        // Loaded maps have the same lifetime as the asset cache. The game
        // retains ownership of everything supplied by GameDatabase.
        private static readonly Dictionary<string, Texture> cache = new Dictionary<string, Texture>();
        private static readonly List<Texture> owned = new List<Texture>();
        // Redrawing two 16K maps takes seconds. Keep only immutable vector
        // inputs across scene loads on machines with sufficient graphics memory.
        private static readonly Dictionary<string, Texture2D> vectorMaps = new Dictionary<string, Texture2D>();

        internal static Texture2D Atlas(string body)
        {
            string path = "ReAtmo/PluginData/Weather/" + (body == "Earth" ? "Earth" : "Stock") + ".rav";
            if (reported.Contains(path)) return null;
            try { return Source(path, null); } // RAV2 goes directly into vectorMaps.
            catch (System.Exception e)
            {
                reported.Add(path);
                Log.Warn("Using procedural weather for " + path + ": " + e.Message);
                return null;
            }
        }

        public static void ClearMaps(bool changingScene = false)
        {
            foreach (Texture tex in owned)
            {
                if (tex is RenderTexture rt) rt.Release();
                if (tex != null) Object.Destroy(tex);
            }
            owned.Clear();
            cache.Clear();
            if (!changingScene || SystemInfo.graphicsMemorySize < 6144)
            {
                foreach (var map in vectorMaps.Values)
                    if (map != null) Object.Destroy(map);
                vectorMaps.Clear();
            }
            reported.Clear();
            EarthWeather.Release();
        }

        private static Texture2D Source(string path, List<Texture2D> temporary)
        {
            string url = path.Trim().Replace('\\', '/');
            if (url.StartsWith("GameData/", System.StringComparison.OrdinalIgnoreCase)) url = url.Substring(9);
            if (Path.IsPathRooted(url) || url.Contains(":") || ("/" + url + "/").Contains("/../"))
                throw new InvalidDataException("expected a path relative to GameData");
            string ext = Path.GetExtension(url).ToLowerInvariant();
            string key = ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".dds" ?
                url.Substring(0, url.Length - ext.Length) : url;
            Texture2D tex = ext == ".rav" ? null : GameDatabase.Instance?.GetTexture(key, false);
            if (tex != null) return tex;
            // PluginData is deliberately skipped by KSP's texture database.
            string root = Path.GetFullPath(Path.Combine(KSPUtil.ApplicationRootPath, "GameData")) + Path.DirectorySeparatorChar;
            foreach (string candidate in key == url && ext != ".rav" ? new[] { key + ".png", key + ".jpg", key + ".jpeg", key + ".dds" } : new[] { url })
            {
                string file = Path.GetFullPath(Path.Combine(root, candidate));
                if (!file.StartsWith(root, System.StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) continue;
                if (new FileInfo(file).Length > 512L * 1024 * 1024) throw new InvalidDataException("tile the large map first");
                if (ext == ".rav")
                {
                    if (!vectorMaps.TryGetValue(file, out tex) || tex == null)
                        vectorMaps[file] = tex = VectorWeatherMap.Decode(File.ReadAllBytes(file), candidate);
                    return tex;
                }
                tex = CoverageImages.Decode(File.ReadAllBytes(file), candidate);
                temporary.Add(tex);
                return tex;
            }
            throw new FileNotFoundException("missing coverage " + url);
        }

        // Look up installed maps once per asset lifetime. The game's material
        // remains live and can replace this fallback when streaming finishes.
        internal static Texture FindScaledMap(string body, string prefix)
        {
            var db = GameDatabase.Instance;
            if (db != null)
                foreach (var node in db.GetConfigNodes("EVE_CLOUDS"))
                    foreach (var obj in node.GetNodes("OBJECT"))
                    {
                        if (obj.GetValue("body") != body) continue;
                        var settings = obj.GetNode("settings");
                        var path = settings?.GetNode("_MainTex")?.GetValue("value") ?? settings?.GetValue("_MainTex");
                        Texture map = OptionalChart(path);
                        if (map != null) return map;
                    }
            if (string.IsNullOrEmpty(prefix)) return null;
            Texture clouds = OptionalChart(prefix + "_Clouds");
            return clouds != null ? clouds : OptionalChart(prefix + "_Color");
        }

        private static Texture OptionalChart(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.EndsWith(".rav", System.StringComparison.OrdinalIgnoreCase)
                || path.IndexOf("blank_color", System.StringComparison.OrdinalIgnoreCase) >= 0
                || path.IndexOf("transparent", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return null;
            var temporary = new List<Texture2D>();
            try
            {
                var map = Source(path, temporary);
                if (map == null || map.width < 64 || map.width != 2 * map.height) return null;
                if (temporary.Count > 0) { owned.Add(map); temporary.Clear(); }
                Log.Info("scaled cloud coverage from " + path);
                return map;
            }
            catch (FileNotFoundException) { return null; }
            catch (System.Exception e)
            {
                if (reported.Add(path)) Log.Warn("Skipping optional cloud chart " + path + ": " + e.Message);
                return null;
            }
            finally { foreach (var tex in temporary) Object.Destroy(tex); }
        }

        private static Texture ResolveMap(CloudLayerConfig cfg, string owner)
        {
            MapSourceConfig src = cfg.Coverage;
            if (src == null || !src.IsValid) return null;
            string key = src.Projection + ":" + src.Columns + "x" + src.Rows + ":" + src.Channel + ":" + src.Clamp
                + ":" + string.Join("|", src.Tiles.ToArray());
            if (cache.TryGetValue(key, out Texture cached)) return cached;
            var temporary = new List<Texture2D>();
            Material mat = null;
            try
            {
                var parts = new Texture[src.Tiles.Count];
                for (int i = 0; i < parts.Length; i++) parts[i] = Source(src.Tiles[i], temporary);
                Texture result;
                if (!src.IsTiled && !src.Clamp)
                {
                    result = parts[0];
                    if (temporary.Count != 0) { owned.Add(result); temporary.Clear(); }
                }
                else
                {
                    mat = ShaderLibrary.CreateMaterial(CoverageImages.ShaderName);
                    result = CoverageImages.Assemble(mat, parts, src.Columns, src.Rows,
                        src.Projection == MapProjection.Cube, src.Channel, src.Clamp);
                    owned.Add(result);
                }
                Log.Info("coverage " + owner + "/" + cfg.Name + " " + src.Projection + " " + parts.Length
                    + " input(s), channel=" + src.Channel + " size=" + result.width + "x" + result.height);
                return cache[key] = result;
            }
            catch (System.Exception e)
            {
                if (reported.Add(owner + "/" + cfg.Name))
                    Log.Warn("cloud layer " + owner + "/" + cfg.Name + (cfg.Node.HasNode("PROCEDURAL")
                        ? " using procedural coverage: " : " unavailable: ") + e.Message);
                return null;
            }
            finally
            {
                if (mat != null) Object.Destroy(mat);
                foreach (var tex in temporary) Object.Destroy(tex);
            }
        }

        /// <summary>Colours are written 0..1; values above that are taken as 0..255.</summary>
        private static Color ParseColor(string text)
        {
            Vector3 v = MediumBuilder.Vec3(text, Vector3.one);
            if (v.x > 1.5f || v.y > 1.5f || v.z > 1.5f) v /= 255f;
            return new Color(v.x, v.y, v.z, 1f);
        }
    }
}
