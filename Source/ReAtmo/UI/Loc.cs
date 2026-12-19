using System.Collections.Generic;
using KSP.Localization;

namespace ReAtmo.UI
{
    /// <summary>
    /// Looks up "#ReAtmo_&lt;key&gt;" in the game's localisation tables. Falls back to the key itself, so a
    /// missing translation is visible but harmless. Placeholders use the game's own &lt;&lt;1&gt;&gt; syntax.
    /// </summary>
    public static class Loc
    {
        private const string Prefix = "#ReAtmo_";
        private static readonly Dictionary<string, string> cache = new Dictionary<string, string>();

        public static string T(string key)
        {
            string s;
            if (cache.TryGetValue(key, out s)) return s;
            if (!Localizer.TryGetStringByTag(Prefix + key, out s) || string.IsNullOrEmpty(s)) s = key;
            cache[key] = s;
            return s;
        }

        public static string T(string key, params object[] args)
        {
            string unused;
            if (Localizer.TryGetStringByTag(Prefix + key, out unused)) return Localizer.Format(Prefix + key, args);
            return key + " " + string.Join(" ", System.Array.ConvertAll(args, a => a == null ? "" : a.ToString()));
        }

        public static void ClearCache() { cache.Clear(); }
    }
}
