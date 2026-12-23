using System.Collections.Generic;
using System.Text.RegularExpressions;
using KSP.Localization;

namespace ReAtmo.UI
{
    /// <summary>
    /// Looks up "#ReAtmo_&lt;key&gt;" in KSP's localization tables, then checks the built-in settings labels.
    /// Placeholders use KSP's &lt;&lt;1&gt;&gt; syntax.
    /// </summary>
    public static class Loc
    {
        private const string Prefix = "#ReAtmo_";
        private static readonly Dictionary<string, string> cache = new Dictionary<string, string>();
        private static readonly Regex placeholder = new Regex(@"<<([1-9][0-9]*)>>", RegexOptions.CultureInvariant);
        private static string cachedLanguage;

        public static string T(string key)
        {
            string language = Localizer.CurrentLanguage;
            if (cachedLanguage != language)
            {
                cache.Clear();
                cachedLanguage = language;
            }

            string s;
            if (cache.TryGetValue(key, out s)) return s;
            if (!Localizer.TryGetStringByTag(Prefix + key, out s) || string.IsNullOrEmpty(s))
                s = SettingsLabels.Get(key, language) ?? key;
            cache[key] = s;
            return s;
        }

        public static string T(string key, params object[] args)
        {
            string tag = Prefix + key;
            if (Localizer.TryGetStringByTag(tag, out string installed) && !string.IsNullOrEmpty(installed))
                return Localizer.Format(tag, args);
            string format = SettingsLabels.Get(key, Localizer.CurrentLanguage);
            if (format != null)
                return placeholder.Replace(format, match =>
                {
                    if (!int.TryParse(match.Groups[1].Value, out int index) || index > args.Length)
                        return match.Value;
                    return args[index - 1]?.ToString() ?? "";
                });
            return key + " " + string.Join(" ", System.Array.ConvertAll(args, a => a == null ? "" : a.ToString()));
        }

        public static void ClearCache() { cache.Clear(); }
    }
}
