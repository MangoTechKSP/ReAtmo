using System.Collections.Generic;

namespace ReAtmo.Config
{
    /// <summary>
    /// Overlays one config node on another. Used for "inherit = ..." so a config can be derived from
    /// another body's or another profile's config and only state what differs.
    /// </summary>
    public static class ConfigMerge
    {
        /// <summary>Returns a new node: a copy of <paramref name="parent"/> with <paramref name="child"/> applied on top.</summary>
        public static ConfigNode Merge(ConfigNode parent, ConfigNode child)
        {
            ConfigNode result = parent.CreateCopy();
            result.name = child.name;
            Apply(result, child);
            return result;
        }

        private static void Apply(ConfigNode target, ConfigNode overlay)
        {
            // Values: every name the overlay mentions replaces all values of that name in the target.
            // This also covers list-like values such as repeated "tile = ..." lines.
            var seen = new HashSet<string>();
            foreach (ConfigNode.Value v in overlay.values)
            {
                if (seen.Add(v.name)) target.RemoveValues(v.name);
                target.AddValue(v.name, v.value);
            }

            // Sub-nodes: matched by node name plus their "name" value. A sub-node with "delete = true"
            // removes the matching inherited node instead of merging into it.
            foreach (ConfigNode sub in overlay.nodes)
            {
                ConfigNode match = FindMatch(target, sub);
                bool delete = IsTrue(sub.GetValue("delete"));
                if (delete)
                {
                    if (match != null) target.nodes.Remove(match);
                    continue;
                }
                if (match != null) Apply(match, sub);
                else target.AddNode(sub.CreateCopy());
            }
        }

        private static ConfigNode FindMatch(ConfigNode target, ConfigNode sub)
        {
            string subName = sub.GetValue("name");
            ConfigNode only = null;
            int sameType = 0;
            foreach (ConfigNode candidate in target.nodes)
            {
                if (candidate.name != sub.name) continue;
                sameType++;
                only = candidate;
                if (subName != null && candidate.GetValue("name") == subName) return candidate;
            }
            // Unnamed singleton nodes (ATMOSPHERE, RAYLEIGH, ...) match by type alone.
            if (subName == null && sameType == 1) return only;
            return null;
        }

        private static bool IsTrue(string s)
        {
            bool b;
            return s != null && bool.TryParse(s, out b) && b;
        }
    }
}
