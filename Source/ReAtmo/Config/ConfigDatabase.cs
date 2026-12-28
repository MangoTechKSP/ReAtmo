using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using UnityEngine;
using ReAtmo.Settings;

namespace ReAtmo.Config
{
    /// <summary>
    /// A named set of body configs. A body can have a config in any number of profiles (hand-written,
    /// imported from pack A, imported from pack B, ...); the player picks which profile is active,
    /// globally and optionally per body.
    /// </summary>
    public sealed class ProfileInfo
    {
        public string Name;
        public string Title;
        public string Description;
        public string Source;
        public int Priority;
    }

    public sealed class CloudLayerConfig
    {
        public string Name;
        public bool Volumetric;
        public MapSourceConfig Coverage;
        public ConfigNode Node;
    }

    /// <summary>One body's config within one profile, with inheritance already applied.</summary>
    public sealed class BodyConfig
    {
        public string Body;
        public string Profile;
        public string Inherit;
        public string Url;
        public int Version;
        public ConfigNode Raw;
        public ConfigNode Node;
        public readonly List<CloudLayerConfig> CloudLayers = new List<CloudLayerConfig>();
        public readonly List<string> Problems = new List<string>();

        public ConfigNode Atmosphere { get { return Node != null ? Node.GetNode("ATMOSPHERE") : null; } }
        /// <summary>Present on stars: how the body's glare looks.</summary>
        public ConfigNode SunFlare { get { return Node != null ? Node.GetNode("SUN_FLARE") : null; } }
        public string Id { get { return Body + "@" + Profile; } }
    }

    public static class ConfigDatabase
    {
        public const string BodyNodeName = "REATMO_BODY";
        public const string ProfileNodeName = "REATMO_PROFILE";
        public const string DefaultProfile = "Default";
        public const string Auto = "auto";
        public const int CurrentVersion = 1;

        private const string GlobalKey = "profile.global";
        private const string BodyKeyPrefix = "profile.body.";

        private static readonly Dictionary<string, ProfileInfo> profiles = new Dictionary<string, ProfileInfo>();
        private static readonly Dictionary<string, Dictionary<string, BodyConfig>> byBody = new Dictionary<string, Dictionary<string, BodyConfig>>();
        private static readonly List<string> profileOrder = new List<string>();

        internal static int ProfileGeneration { get; private set; }

        public static readonly List<string> Problems = new List<string>();

        /// <summary>Raised when the loaded configs or the active profile selection change.</summary>
        public static event Action Changed;
        internal static event Action ActiveConfigsChanged;

        private static void NotifyChanged(bool activeConfigsChanged)
        {
            if (activeConfigsChanged) ActiveConfigsChanged?.Invoke();
            Changed?.Invoke();
        }

        static ConfigNode reflectorTints;
        internal static Vector3 ReflectorTint(string body) =>
            Atmosphere.MediumBuilder.Vec3(reflectorTints?.GetValue(body), new Vector3(0.85f,0.91f,1));

        // ---------------------------------------------------------------- loading

        /// <param name="fromDisk">
        /// false: read from the game database (ModuleManager patches applied). true: re-parse the cfg files under
        /// GameData/ReAtmo directly, for hot reload while the game is running (patches are not applied).
        /// </param>
        public static void Load(bool fromDisk)
        {
            unchecked { ProfileGeneration++; }
            reflectorTints=null;
            profiles.Clear();
            byBody.Clear();
            profileOrder.Clear();
            Problems.Clear();

            var bodyNodes = new List<KeyValuePair<string, ConfigNode>>();
            var profileNodes = new List<ConfigNode>();
            try
            {
                using (var stream = typeof(ConfigDatabase).Assembly.GetManifestResourceStream("ReAtmo.SolarSystem.cfg"))
                using (var reader = new StreamReader(stream))
                {
                    var builtIn = ConfigNode.Parse(reader.ReadToEnd());
                    reflectorTints=builtIn.GetNode("REATMO_REFLECTORS");
                    foreach (var node in builtIn.GetNodes(BodyNodeName))
                        bodyNodes.Add(new KeyValuePair<string, ConfigNode>("ReAtmo.SolarSystem.cfg", node));
                    profileNodes.AddRange(builtIn.GetNodes(ProfileNodeName));
                }
            }
            catch (Exception e)
            {
                Log.Exception("ConfigDatabase.Load built-in Solar System profile", e);
            }
            try
            {
                if (fromDisk) CollectFromDisk(bodyNodes, profileNodes, "Configs", "Imported");
                else CollectFromDatabase(bodyNodes, profileNodes);
            }
            catch (Exception e)
            {
                Log.Exception("ConfigDatabase.Load", e);
            }

            foreach (ConfigNode n in profileNodes)
            {
                string name = n.GetValue("name");
                if (string.IsNullOrEmpty(name)) { Problems.Add(ProfileNodeName + " without a name"); continue; }
                var p = GetOrCreateProfile(name.Trim());
                p.Title = n.GetValue("title") ?? p.Title;
                p.Description = n.GetValue("description") ?? p.Description;
                p.Source = n.GetValue("source") ?? p.Source;
                int pr;
                if (int.TryParse(n.GetValue("priority"), out pr)) p.Priority = pr;
            }

            foreach (var kv in bodyNodes)
            {
                ConfigNode n = kv.Value;
                string body = n.GetValue("name");
                if (string.IsNullOrEmpty(body)) { Problems.Add(kv.Key + ": " + BodyNodeName + " without a name"); continue; }
                body = body.Trim();
                string profile = (n.GetValue("profile") ?? DefaultProfile).Trim();
                if (profile.Length == 0) profile = DefaultProfile;

                var cfg = new BodyConfig { Body = body, Profile = profile, Url = kv.Key, Raw = n, Inherit = n.GetValue("inherit") };
                int.TryParse(n.GetValue("version"), out cfg.Version);
                GetOrCreateProfile(profile);

                Dictionary<string, BodyConfig> map;
                if (!byBody.TryGetValue(body, out map)) byBody[body] = map = new Dictionary<string, BodyConfig>();
                if (map.ContainsKey(profile))
                    Problems.Add(cfg.Id + " is defined twice; using " + kv.Key + " over " + map[profile].Url);
                map[profile] = cfg;
            }

            // Inheritance, then typed parsing of the merged result.
            foreach (var map in byBody.Values)
                foreach (BodyConfig cfg in map.Values)
                    ResolveNode(cfg, new HashSet<string>());
            foreach (var map in byBody.Values)
                foreach (BodyConfig cfg in map.Values)
                    ParseTyped(cfg);

            profileOrder.AddRange(profiles.Keys);
            profileOrder.Sort((a, b) =>
            {
                int c = profiles[b].Priority.CompareTo(profiles[a].Priority);
                return c != 0 ? c : string.CompareOrdinal(a, b);
            });

            int count = 0;
            foreach (var map in byBody.Values) count += map.Count;
            Log.Info("configs loaded" + (fromDisk ? " (from disk)" : "") + ": " + count + " body configs, "
                + byBody.Count + " bodies, " + profiles.Count + " profiles [" + string.Join(", ", profileOrder.ToArray()) + "]");
            foreach (string p in Problems) Log.Warn("config: " + p);

            NotifyChanged(true);
        }

        private const string ImportedUrlPrefix = "ReAtmo/Imported/";

        private static void CollectFromDatabase(List<KeyValuePair<string, ConfigNode>> bodies, List<ConfigNode> profileNodes)
        {
            // Imported configs are generated files that the importer rewrites while the game runs, so the
            // copies the game database took at startup may be stale. They are always read from disk instead.
            foreach (UrlDir.UrlConfig c in GameDatabase.Instance.GetConfigs(BodyNodeName))
                if (!c.url.StartsWith(ImportedUrlPrefix, StringComparison.OrdinalIgnoreCase))
                    bodies.Add(new KeyValuePair<string, ConfigNode>(c.url, c.config));
            foreach (UrlDir.UrlConfig c in GameDatabase.Instance.GetConfigs(ProfileNodeName))
                if (!c.url.StartsWith(ImportedUrlPrefix, StringComparison.OrdinalIgnoreCase))
                    profileNodes.Add(c.config);
            CollectFromDisk(bodies, profileNodes, "Imported");
        }

        private static void CollectFromDisk(List<KeyValuePair<string, ConfigNode>> bodies, List<ConfigNode> profileNodes, params string[] subFolders)
        {
            foreach (string sub in subFolders)
            {
                string dir = Path.Combine(Paths.Root, sub);
                if (!Directory.Exists(dir)) continue;
                foreach (string file in Directory.GetFiles(dir, "*.cfg", SearchOption.AllDirectories))
                {
                    ConfigNode root = ConfigNode.Load(file);
                    if (root == null) continue;
                    foreach (ConfigNode n in root.GetNodes(BodyNodeName))
                        bodies.Add(new KeyValuePair<string, ConfigNode>(file, n));
                    foreach (ConfigNode n in root.GetNodes(ProfileNodeName))
                        profileNodes.Add(n);
                }
            }
        }

        private static ProfileInfo GetOrCreateProfile(string name)
        {
            ProfileInfo p;
            if (!profiles.TryGetValue(name, out p))
            {
                // Hand-written defaults outrank imported sets unless a REATMO_PROFILE node says otherwise.
                p = new ProfileInfo { Name = name, Title = name, Priority = name == DefaultProfile ? 100 : 50 };
                profiles[name] = p;
            }
            return p;
        }

        /// <summary>
        /// inherit = Body@Profile | Body (same profile) | @Profile (same body).
        /// </summary>
        private static void ResolveNode(BodyConfig cfg, HashSet<string> visiting)
        {
            if (cfg.Node != null) return;
            if (string.IsNullOrEmpty(cfg.Inherit))
            {
                cfg.Node = cfg.Raw;
                return;
            }
            if (!visiting.Add(cfg.Id))
            {
                cfg.Problems.Add("circular inherit");
                cfg.Node = cfg.Raw;
                return;
            }

            string spec = cfg.Inherit.Trim();
            string body = cfg.Body, profile = cfg.Profile;
            int at = spec.IndexOf('@');
            if (at < 0) body = spec;
            else
            {
                if (at > 0) body = spec.Substring(0, at).Trim();
                if (at < spec.Length - 1) profile = spec.Substring(at + 1).Trim();
            }

            BodyConfig parent = Get(body, profile);
            if (parent == null || parent == cfg)
            {
                cfg.Problems.Add("inherit target not found: " + spec);
                cfg.Node = cfg.Raw;
            }
            else
            {
                ResolveNode(parent, visiting);
                cfg.Node = ConfigMerge.Merge(parent.Node, cfg.Raw);
                // Identity always comes from the child.
                cfg.Node.SetValue("name", cfg.Body, true);
                cfg.Node.SetValue("profile", cfg.Profile, true);
                cfg.Node.RemoveValues("inherit");
            }
            visiting.Remove(cfg.Id);
        }

        private static void ParseTyped(BodyConfig cfg)
        {
            if (cfg.Version > CurrentVersion)
                cfg.Problems.Add("written for config version " + cfg.Version + ", this build understands up to " + CurrentVersion);

            foreach (ConfigNode layer in cfg.Node.GetNodes("CLOUD_LAYER"))
            {
                string name = layer.GetValue("name") ?? ("layer" + cfg.CloudLayers.Count);
                string type = layer.GetValue("type") ?? "Volumetric";
                var l = new CloudLayerConfig
                {
                    Name = name,
                    Node = layer,
                    Volumetric = !string.Equals(type.Trim(), "Flat", StringComparison.OrdinalIgnoreCase)
                };
                ConfigNode source = layer.GetNode("COVERAGE") ?? layer.GetNode("FLAT")?.GetNode("MAP");
                l.Coverage = MapSourceConfig.Parse(source, cfg.Id + "/" + name + "/COVERAGE", cfg.Problems);
                cfg.CloudLayers.Add(l);
            }

            foreach (string p in cfg.Problems) Problems.Add(cfg.Id + ": " + p);
        }

        // ---------------------------------------------------------------- queries

        /// <summary>All profile names, highest priority first.</summary>
        public static IList<string> ProfileNames { get { return profileOrder; } }

        public static IEnumerable<string> BodyNames { get { return byBody.Keys; } }

        public static ProfileInfo GetProfile(string name)
        {
            ProfileInfo p;
            return name != null && profiles.TryGetValue(name, out p) ? p : null;
        }

        public static BodyConfig Get(string body, string profile)
        {
            Dictionary<string, BodyConfig> map;
            BodyConfig cfg;
            if (body != null && profile != null && byBody.TryGetValue(body, out map) && map.TryGetValue(profile, out cfg)) return cfg;
            return null;
        }

        /// <summary>Profiles that contain a config for this body, highest priority first.</summary>
        public static List<string> ProfilesFor(string body)
        {
            var result = new List<string>();
            Dictionary<string, BodyConfig> map;
            if (body == null || !byBody.TryGetValue(body, out map)) return result;
            foreach (string p in profileOrder)
                if (map.ContainsKey(p)) result.Add(p);
            return result;
        }

        // ---------------------------------------------------------------- selection

        /// <summary>"auto" (pick by priority) or a profile name.</summary>
        public static string GlobalProfile
        {
            get { return SettingsStore.GetString(GlobalKey, Auto); }
            set
            {
                string current = GlobalProfile;
                string next = string.IsNullOrEmpty(value) ? Auto : value;
                bool activeConfigsChanged = false;
                if (current != next)
                    foreach (string body in byBody.Keys)
                    {
                        if (Get(body, GetBodyOverride(body)) != null) continue;
                        if (ReferenceEquals(ResolveWithoutOverride(body, current), ResolveWithoutOverride(body, next))) continue;
                        activeConfigsChanged = true;
                        break;
                    }

                SettingsStore.SetString(GlobalKey, next);
                NotifyChanged(activeConfigsChanged);
            }
        }

        /// <summary>Per-body choice, or null when the body follows the global profile.</summary>
        public static string GetBodyOverride(string body)
        {
            return SettingsStore.GetString(BodyKeyPrefix + body, null);
        }

        public static void SetBodyOverride(string body, string profile)
        {
            BodyConfig previous = Resolve(body);
            if (string.IsNullOrEmpty(profile)) SettingsStore.Remove(BodyKeyPrefix + body);
            else SettingsStore.SetString(BodyKeyPrefix + body, profile);
            NotifyChanged(!ReferenceEquals(previous, Resolve(body)));
        }

        internal static BodyConfig ResolveForBody(CelestialBody body)
        {
            BodyConfig preset = Resolve(body.bodyName);
            if (preset != null || !body.atmosphere || !(body.atmosphereDepth > 0) || !(body.Radius > 0)) return preset;

            float pressure = Mathf.Max(0, (float)body.atmospherePressureSeaLevel);
            if (float.IsNaN(pressure) || float.IsInfinity(pressure)) pressure = 0;
            float pressureScale = Mathf.Sqrt(pressure / 101.325f);
            float depth = Mathf.Clamp(0.101f * pressureScale, 0.0007f, 0.66f);
            var spectrum = new Vector3(0.43f, 1f, 2.43f);
            if (body.afg != null)
            {
                Color lambda = body.afg.waveLength;
                if (lambda.r >= 0.3f && lambda.g >= 0.3f && lambda.b >= 0.3f &&
                    lambda.r <= 1f && lambda.g <= 1f && lambda.b <= 1f)
                    spectrum = new Vector3(Mathf.Clamp(Mathf.Pow(lambda.g / lambda.r, 4), 0.29f, 2.9f), 1f,
                        Mathf.Clamp(Mathf.Pow(lambda.g / lambda.b, 4), 0.29f, 2.9f));
            }

            float referenceHeight = (float)body.atmosphereDepth;
            double above = body.GetPressure(referenceHeight * 0.12);
            float pressureRatio = pressure > 0.00001f ? (float)(above / pressure) : 0;
            float relativeHeight = pressureRatio > 0.0001f && pressureRatio < 0.999f
                ? Mathf.Clamp(-0.12f / Mathf.Log(pressureRatio), 0.011f, 0.22f) : 0.082f;
            bool giant = body.pqsController == null && body.Radius / body.atmosphereDepth > 10.0 && pressure > 6000;
            float aerosol = Mathf.Clamp(0.014f * pressureScale, 0.00045f, 0.37f);
            if (giant) aerosol = Mathf.Clamp(aerosol * 1.8f, 0.004f, 0.58f);

            var root = new ConfigNode(BodyNodeName);
            root.AddValue("name", body.bodyName);
            root.AddValue("profile", "Automatic");
            var atmo = root.AddNode("ATMOSPHERE");
            var rayleigh = atmo.AddNode("RAYLEIGH");
            rayleigh.AddValue("scaleHeight", Format(relativeHeight) + "H");
            rayleigh.AddValue("zenithOpticalDepth", $"{Format(depth*spectrum.x)}, {Format(depth)}, {Format(depth*spectrum.z)}");
            var mie = atmo.AddNode("MIE");
            mie.AddValue("scaleHeight", Format(relativeHeight * (giant ? 0.61f : 0.23f)) + "H");
            mie.AddValue("zenithOpticalDepth", Format(aerosol));

            // Strongly tenuous atmospheres still get optical scattering.
            // Condensate decks require either a large gas envelope or an ocean.
            if (pressure >= 12f && (body.ocean || giant))
            {
                var cloud = root.AddNode("CLOUD_LAYER");
                cloud.AddValue("name", "GeneratedClouds");
                cloud.AddValue("type", giant ? "Flat" : "Volumetric");
                cloud.AddValue("altitude", giant ? "0.017H" : "0.025H");
                cloud.AddValue("thickness", giant ? "0.021H" : "0.071H");
                if (giant)
                {
                    cloud.AddValue("climate", "scaled");
                    cloud.AddValue("opacity", "0.13");
                }
                else
                {
                    cloud.AddValue("morphology", "weather");
                    var field = cloud.AddNode("PROCEDURAL");
                    field.AddValue("coverage", "0.43");
                    field.AddValue("featureSize", "0.19R");
                    field.AddValue("detailSize", "0.14H");
                }
                cloud.AddNode("MOTION").AddValue("wind", giant ? "55" : "11");
            }

            var result = new BodyConfig { Body = body.bodyName, Profile = "Automatic", Url = "built-in fallback", Node = root };
            ParseTyped(result);
            return result;
        }

        private static string Format(float number) => number.ToString("G9", CultureInfo.InvariantCulture);

        /// <summary>
        /// The config in effect for a body: its own override, else the global profile, else the
        /// highest-priority profile that has a config for it. Null when no profile covers the body.
        /// </summary>
        public static BodyConfig Resolve(string body)
        {
            return Get(body, GetBodyOverride(body)) ?? ResolveWithoutOverride(body, GlobalProfile);
        }

        private static BodyConfig ResolveWithoutOverride(string body, string global)
        {
            BodyConfig cfg;
            if (global != Auto)
            {
                cfg = Get(body, global);
                if (cfg != null) return cfg;
            }

            if (body != null && byBody.TryGetValue(body, out var available))
                foreach (string profile in profileOrder)
                    if (available.TryGetValue(profile, out cfg)) return cfg;
            return null;
        }
    }
}
