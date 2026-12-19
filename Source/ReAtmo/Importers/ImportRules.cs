using System.Collections.Generic;

namespace ReAtmo.Importers
{
    /// <summary>
    /// Player-editable import rules, read from REATMO_IMPORT_RULES nodes (see Configs/ImportRules.cfg):
    /// SOURCE_BODY nodes (name, radius, atmosphereHeight) give the size of a body named in foreign configs,
    /// consulted only when that body is not in the running system. BODY_MAP nodes (source, target, optional
    /// lengthScale) drive "import and move to this system".
    /// </summary>
    public sealed class ImportRules
    {
        public const string NodeName = "REATMO_IMPORT_RULES";

        public readonly Dictionary<string, BodyDims> SourceBodies = new Dictionary<string, BodyDims>();
        public readonly List<BodyMapping> Mappings = new List<BodyMapping>();

        public void Add(ConfigNode rules)
        {
            if (rules == null) return;
            foreach (ConfigNode n in rules.GetNodes("SOURCE_BODY"))
            {
                string name = Cfg.Value(n, "name");
                double radius, height;
                if (name == null || !Cfg.TryDouble(Cfg.Value(n, "radius"), out radius)) continue;
                Cfg.TryDouble(Cfg.Value(n, "atmosphereHeight"), out height);
                SourceBodies[name] = new BodyDims { Radius = radius, AtmosphereHeight = height };
            }
            foreach (ConfigNode n in rules.GetNodes("BODY_MAP"))
            {
                string source = Cfg.Value(n, "source"), target = Cfg.Value(n, "target");
                if (source == null || target == null) continue;
                double scale;
                Cfg.TryDouble(Cfg.Value(n, "lengthScale"), out scale);
                Mappings.RemoveAll(m => m.Source == source);
                Mappings.Add(new BodyMapping { Source = source, Target = target, LengthScale = scale });
            }
        }

        public BodyDims GetSourceBody(string name)
        {
            BodyDims d;
            return name != null && SourceBodies.TryGetValue(name, out d) ? d : null;
        }
    }
}
