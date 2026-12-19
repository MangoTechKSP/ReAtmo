using System;
using System.Collections.Generic;

namespace ReAtmo.Importers
{
    /// <summary>
    /// Converts one EVE cloud OBJECT (2D layer and/or raymarched volumetric layer) into a ReAtmo CLOUD_LAYER.
    /// The mapping is built from the config files themselves; no EVE code is involved. Where the meaning of a
    /// source value is not certain from the data alone, it is carried over unchanged and the report says so.
    /// </summary>
    internal static class EveCloudConverter
    {
        private const string VolumetricPrefix = "layerRaymarchedVolume";
        private const string KnownVolumetric = "layerRaymarchedVolumeV5";

        // Per-cloud-type values that drive effects ReAtmo does not have (sound, rain on the lens, lightning...).
        private static readonly string[] TypeEffectKeys =
            { "ambientVolume", "dropletsDensity", "lightningFrequency", "particleFieldDensity", "wetSurfacesIntensity" };

        // Volumetric sub-nodes that reference such effects.
        private static readonly string[][] EffectNodes =
        {
            new[] { "lightning", "lightning" }, new[] { "droplets", "lens droplets" }, new[] { "particleField", "particle fields (rain, dust)" },
            new[] { "wetSurfaces", "wet surfaces" }, new[] { "ambientSound", "ambient sound" }, new[] { "painterTiles", "painted weather tiles" },
            new[] { "painterTileMasks", "painted weather tile masks" }
        };

        public static ConfigNode Convert(ConfigNode obj, ImportSource src, double scale, BodyReport rep)
        {
            string name = Cfg.Value(obj, "name") ?? "layer";

            ConfigNode vol = null;
            foreach (ConfigNode n in obj.nodes)
                if (n.name.StartsWith(VolumetricPrefix, StringComparison.Ordinal)) { vol = n; break; }
            ConfigNode flat = obj.GetNode("layer2D");
            ConfigNode settings = obj.GetNode("settings");

            if (vol == null && flat == null)
            {
                rep.Dropped("layer '" + name + "': it has neither a 2D nor a raymarched volumetric part; other layer kinds are not supported");
                return null;
            }
            if (vol != null && vol.name != KnownVolumetric)
                rep.Note("layer '" + name + "' uses the volumetric format '" + vol.name + "'; the mapping was written against " + KnownVolumetric + ", so check it");

            // Some 2D layers (auroras, for instance) carry an empty volumetric stub. A volumetric part only
            // counts when at least one of its cloud types says how high it reaches.
            if (vol != null && CountUsableTypes(vol) == 0)
            {
                if (flat == null)
                {
                    rep.Dropped("layer '" + name + "': its volumetric part defines no cloud type with an upper altitude, and it has no 2D part");
                    return null;
                }
                rep.NoteFor("imported as 2D layers, because their volumetric part defines no usable cloud type", name);
                vol = null;
            }

            var layer = new ConfigNode("CLOUD_LAYER");
            layer.AddValue("name", name);
            layer.AddValue("type", vol != null ? "Volumetric" : "Flat");
            Cfg.CopyLength(obj, "altitude", layer, "altitude", scale);
            Cfg.Copy(obj, "arc", layer, "arc");

            var motion = new ConfigNode("MOTION");
            Cfg.Copy(obj, "speed", motion, "speed");
            Cfg.Copy(obj, "speedMode", motion, "speedMode");
            Cfg.Copy(obj, "detailSpeed", motion, "detailSpeed");
            Cfg.Copy(obj, "offset", motion, "offset");
            if (motion.values.Count > 0)
            {
                layer.AddNode(motion);
                rep.Note("layer motion (speed, speedMode, offset) is carried over as written; how ReAtmo interprets it is settled when the cloud renderer is built");
            }

            ConfigNode time = obj.GetNode("timeSettings");
            if (time != null && time.values.Count > 0)
            {
                var t = new ConfigNode("TIME");
                Cfg.CopyAll(time, t);
                layer.AddNode(t);
                rep.NoteFor("timed weather events, with their schedule carried over as written", name);
            }

            int typeCount = 0;
            if (vol != null) typeCount = ConvertVolumetric(vol, layer, src, scale, rep, name);
            ConvertFlat(settings, flat, layer, src, rep);

            rep.Layers.Add((vol != null ? "volumetric" : "2D") + " '" + name + "'"
                + (vol != null ? ", " + typeCount + " cloud types" : "")
                + (layer.HasNode("COVERAGE") ? ", coverage map" : "")
                + (layer.HasNode("TYPE_MAP") ? ", type map" : "")
                + (layer.HasNode("FLAT") ? ", 2D appearance" : ""));
            return layer;
        }

        // ------------------------------------------------------------------ volumetric

        private static bool IsUsableType(ConfigNode item)
        {
            double top;
            return Cfg.TryDouble(Cfg.Value(item, "maxAltitude"), out top);
        }

        private static int CountUsableTypes(ConfigNode vol)
        {
            int n = 0;
            ConfigNode types = vol.GetNode("cloudTypes");
            if (types != null)
                foreach (ConfigNode item in types.GetNodes("Item"))
                    if (IsUsableType(item)) n++;
            return n;
        }

        private static int ConvertVolumetric(ConfigNode vol, ConfigNode layer, ImportSource src, double scale, BodyReport rep, string layerName)
        {
            Cfg.CopyColor(vol, "color", layer, "color");
            Cfg.Copy(vol, "upwardsCloudSpeed", layer, "upwardSpeed");

            Cfg.AddIfNotEmpty(layer, ConvertMap(vol, "coverageMap", "COVERAGE", src, rep));
            Cfg.AddIfNotEmpty(layer, ConvertMap(vol, "cloudTypeMap", "TYPE_MAP", src, rep));
            Cfg.AddIfNotEmpty(layer, ConvertMap(vol, "cloudColorMap", "COLOR_MAP", src, rep));
            Cfg.AddIfNotEmpty(layer, ConvertFlow(vol.GetNode("flowMap"), src, rep, scale, true));

            if (Cfg.Value(vol, "sdfMap") != null)
                rep.DroppedFor("signed-distance maps (sdfMap) of layers", layerName);

            // Shape noise.
            ConfigNode noise = vol.GetNode("noise");
            if (noise != null)
            {
                var n = new ConfigNode("NOISE");
                Cfg.Copy(noise, "erosionDepth", n, "erosion");
                foreach (ConfigNode sub in noise.nodes)
                {
                    if (sub.values.Count == 0) continue;
                    var g = new ConfigNode("GENERATOR");
                    g.AddValue("name", sub.name);
                    Cfg.CopyAll(sub, g);
                    n.AddNode(g);
                }
                Cfg.AddIfNotEmpty(layer, n);
                if (n.HasNode("GENERATOR"))
                    rep.Note("noise generator settings (octaves, periods, persistence...) are carried over as written; ReAtmo generates its own noise and will only approximate them");
            }
            ConfigNode detail = vol.GetNode("detailNoise");
            if (detail != null && (detail.values.Count > 0 || detail.nodes.Count > 0))
                rep.Dropped("layer '" + layerName + "': separate detail noise settings");

            ConfigNode curl = vol.GetNode("curlNoise");
            if (curl != null && curl.values.Count > 0)
            {
                var c = new ConfigNode("CURL");
                Cfg.CopyLength(curl, "tiling", c, "tiling", scale);
                Cfg.CopyLength(curl, "strength", c, "strength", scale);
                foreach (string k in new[] { "octaves", "periods", "persistence", "contrast", "smooth" }) Cfg.Copy(curl, k, c, k);
                layer.AddNode(c);
            }

            ConfigNode phase = vol.GetNode("phaseFunctions");
            if (phase != null && phase.values.Count > 0)
            {
                var p = new ConfigNode("PHASE");
                Cfg.Copy(phase, "singleScattering1", p, "single1");
                Cfg.Copy(phase, "singleScattering2", p, "single2");
                Cfg.Copy(phase, "multipleScattering1", p, "multi1");
                Cfg.Copy(phase, "multipleScattering2", p, "multi2");
                layer.AddNode(p);
                rep.Note("phase function pairs are read as (anisotropy, weight); this reading comes from the values, not from documentation");
            }

            var light = new ConfigNode("LIGHTING");
            Cfg.Copy(vol, "skylightMultiplier", light, "skylight");
            Cfg.Copy(vol, "skylightTintMultiplier", light, "skylightTint");
            Cfg.AddIfNotEmpty(layer, light);

            var shadow = new ConfigNode("SHADOW");
            Cfg.Copy(vol, "receivedShadowsDensity", shadow, "receivedDensity");
            Cfg.Copy(vol, "receiveShadowsFromLayer", shadow, "receiveFrom");
            Cfg.AddIfNotEmpty(layer, shadow);

            var fade = new ConfigNode("FADE");
            Cfg.CopyLength(vol, "scaledFadeStartAltitude", fade, "orbitStart", scale);
            Cfg.CopyLength(vol, "scaledFadeEndAltitude", fade, "orbitEnd", scale);
            Cfg.AddIfNotEmpty(layer, fade);

            // Step sizes and counts are quality decisions in ReAtmo (settings panel), so these are only hints.
            ConfigNode march = vol.GetNode("raymarchingSettings");
            if (march != null && march.values.Count > 0)
            {
                var m = new ConfigNode("MARCH_HINT");
                Cfg.CopyLength(march, "baseStepSize", m, "baseStep", scale);
                Cfg.CopyLength(march, "maxStepSize", m, "maxStep", scale);
                Cfg.Copy(march, "adaptiveStepSizeFactor", m, "adaptiveFactor");
                Cfg.Copy(march, "lightMarchSteps", m, "lightSteps");
                Cfg.CopyLength(march, "lightMarchDistance", m, "lightDistance", scale);
                Cfg.Copy(march, "overlapRenderOrder", m, "order");
                Cfg.AddIfNotEmpty(layer, m);
                rep.Note("ray-march step sizes and counts are kept only as hints; in ReAtmo the quality settings decide them");
                if (Cfg.Value(march, "fxOnlyLayer") != null)
                    rep.NoteFor("marked effects-only in the source (they exist to drive rain, sound or similar, and may render nothing useful)", layerName);
            }

            foreach (string[] e in EffectNodes)
            {
                ConfigNode n = vol.GetNode(e[0]);
                if (n != null && (n.values.Count > 0 || n.nodes.Count > 0)) rep.Dropped(e[1]);
            }
            ConfigNode lv = vol.GetNode("lightVolumeSettings");
            if (lv != null && lv.values.Count > 0) rep.Dropped("light-volume tuning (ReAtmo computes cloud lighting differently)");

            // Cloud types.
            int count = 0;
            ConfigNode types = vol.GetNode("cloudTypes");
            if (types != null)
            {
                var outTypes = new ConfigNode("TYPES");
                bool effects = false;
                int unusable = 0;
                foreach (ConfigNode item in types.GetNodes("Item"))
                {
                    if (!IsUsableType(item)) { unusable++; continue; }
                    var t = new ConfigNode("TYPE");
                    t.AddValue("name", Cfg.Value(item, "typeName") ?? ("type" + count));
                    if (!Cfg.CopyLength(item, "minAltitude", t, "bottom", scale)) t.AddValue("bottom", "0m");
                    Cfg.CopyLength(item, "maxAltitude", t, "top", scale);
                    Cfg.Copy(item, "density", t, "density");
                    Cfg.CopyLength(item, "baseNoiseTiling", t, "noiseTiling", scale);
                    Cfg.Copy(item, "noiseEdgeHardness", t, "edgeHardness");
                    Cfg.Copy(item, "curlNoiseStrength", t, "curlStrength");
                    Cfg.Copy(item, "detailNoiseStrength", t, "detailStrength");
                    Cfg.Copy(item, "multipleScatteringBrightness", t, "multiScatterBrightness");
                    Cfg.Copy(item, "interpolateCloudHeights", t, "interpolateHeights");
                    CopyCurve(item.GetNode("coverageCurve"), t, "COVERAGE_CURVE");
                    CopyCurve(item.GetNode("densityCurve"), t, "DENSITY_CURVE");
                    foreach (string k in TypeEffectKeys) if (Cfg.Value(item, k) != null) effects = true;
                    outTypes.AddNode(t);
                    count++;
                }
                Cfg.AddIfNotEmpty(layer, outTypes);
                if (unusable > 0) rep.Dropped("layer '" + layerName + "': " + unusable + " cloud type(s) without an upper altitude");
                if (effects) rep.Dropped("per-cloud-type effect strengths (sound volume, droplets, lightning, particles, wet surfaces)");
                if (count > 0)
                    rep.Note("cloud type density is carried over unchanged, read as extinction per metre");
            }
            return count;
        }

        private static void CopyCurve(ConfigNode curve, ConfigNode to, string outName)
        {
            if (curve == null) return;
            string[] keys = curve.GetValues("key");
            if (keys.Length == 0) return;
            ConfigNode c = to.AddNode(outName);
            foreach (string k in keys) c.AddValue("key", k.Trim());
        }

        // ------------------------------------------------------------------ 2D

        private static void ConvertFlat(ConfigNode settings, ConfigNode flat, ConfigNode layer, ImportSource src, BodyReport rep)
        {
            var f = new ConfigNode("FLAT");
            var untranslated = new List<string>();

            if (settings != null)
            {
                Cfg.CopyColor(settings, "_Color", f, "color");
                Cfg.Copy(settings, "_Lambertian", f, "lambertian");
                Cfg.Copy(settings, "_BumpScale", f, "bumpScale");
                Cfg.Copy(settings, "_DetailScale", f, "detailScale");
                Cfg.AddIfNotEmpty(f, ConvertMap(settings, "_MainTex", "MAP", src, rep));
                Cfg.AddIfNotEmpty(f, ConvertMap(settings, "_BumpMap", "BUMP_MAP", src, rep));
                Cfg.AddIfNotEmpty(f, ConvertMap(settings, "_DetailTex", "DETAIL_MAP", src, rep));
                Cfg.AddIfNotEmpty(f, ConvertFlow(settings.GetNode("_FlowMap"), src, rep, 1.0, false));

                var handled = new HashSet<string> { "_Color", "_Lambertian", "_BumpScale", "_DetailScale", "_MainTex", "_BumpMap", "_DetailTex" };
                foreach (ConfigNode.Value v in settings.values)
                    if (!handled.Contains(v.name) && !untranslated.Contains(v.name)) untranslated.Add(v.name);
                if (settings.GetNode("_UVNoiseTex") != null && !untranslated.Contains("_UVNoiseTex")) untranslated.Add("_UVNoiseTex");
            }

            if (flat != null)
            {
                ConfigNode macro = flat.GetNode("macroCloudMaterial");
                if (macro != null)
                    foreach (ConfigNode.Value v in macro.values)
                        if (!untranslated.Contains(v.name)) untranslated.Add(v.name);

                ConfigNode sm = flat.GetNode("shadowMaterial");
                if (sm != null)
                {
                    var s = layer.GetNode("SHADOW") ?? new ConfigNode("SHADOW");
                    Cfg.Copy(sm, "_ShadowFactor", s, "strength");
                    if (!layer.HasNode("SHADOW")) Cfg.AddIfNotEmpty(layer, s);
                }
            }

            Cfg.AddIfNotEmpty(layer, f);
            foreach (string key in untranslated) rep.DroppedFor("2D material tuning values", key);
        }

        // ------------------------------------------------------------------ maps

        /// <summary>
        /// A texture reference, either "key = path" or "key { value = path  type = ..  alphaMask = .. }".
        /// Names declared in EVE_TEXTURE_CONFIG as six-face cubes become CUBE nodes.
        /// </summary>
        private static ConfigNode ConvertMap(ConfigNode parent, string key, string outName, ImportSource src, BodyReport rep)
        {
            string path = null, type = null, mask = null, clamp = null;
            ConfigNode n = parent.GetNode(key);
            if (n != null)
            {
                path = Cfg.Value(n, "value");
                type = Cfg.Value(n, "type");
                mask = Cfg.Value(n, "alphaMask");
                clamp = Cfg.Value(n, "isClamped");
            }
            if (path == null) path = Cfg.Value(parent, key);
            if (path == null) return null;

            var o = new ConfigNode(outName);
            ConfigNode declared;
            if (src.Textures.TryGetValue(path, out declared))
            {
                string declaredType = Cfg.Value(declared, "type") ?? "";
                var cube = new ConfigNode("CUBE");
                if (declaredType == "TEX_CUBE_6"
                    && Cfg.Copy(declared, "texXp", cube, "xp") && Cfg.Copy(declared, "texXn", cube, "xn")
                    && Cfg.Copy(declared, "texYp", cube, "yp") && Cfg.Copy(declared, "texYn", cube, "yn")
                    && Cfg.Copy(declared, "texZp", cube, "zp") && Cfg.Copy(declared, "texZn", cube, "zn"))
                {
                    o.AddNode(cube);
                }
                else
                {
                    o.AddValue("map", path);
                    rep.Note("texture '" + path + "' is declared in the source as '" + declaredType + "'; only six-face cube declarations are understood, so it is referenced as a plain map");
                }
            }
            else
            {
                o.AddValue("map", path);
                if (type == "CubeMap")
                    rep.Note("map '" + path + "' is marked as a cube map, but the source has no texture declaration for it; it is referenced as a plain map");
            }

            if (mask != null && mask.StartsWith("ALPHAMAP_", StringComparison.Ordinal) && mask.Length == 10)
                o.AddValue("channel", mask.Substring(9));
            if (clamp != null) o.AddValue("clamp", clamp);
            return o;
        }

        private static ConfigNode ConvertFlow(ConfigNode flow, ImportSource src, BodyReport rep, double scale, bool displacementIsLength)
        {
            if (flow == null) return null;
            ConfigNode o = ConvertMap(flow, "texture", "FLOW_MAP", src, rep);
            if (o == null) return null;
            if (!displacementIsLength || !Cfg.CopyLength(flow, "displacement", o, "displacement", scale))
                Cfg.Copy(flow, "displacement", o, "displacement");
            Cfg.Copy(flow, "speed", o, "speed");
            return o;
        }
    }
}
