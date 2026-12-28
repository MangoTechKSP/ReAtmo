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

        internal static readonly string[] Languages = { null, "en-us", "zh-cn", "zh-tw", "ru", "ja", "de", "fr", "es", "pt-br", "it" };
        internal static readonly string[] Names = { "", "English", "简体中文", "繁體中文", "Русский", "日本語", "Deutsch", "Français", "Español", "Português (BR)", "Italiano" };
        private const string Preference = "core.language";
        private static int selected;
        internal static string Language => Languages[selected] ?? Localizer.CurrentLanguage;
        internal static void LoadLanguage()
        {
            selected = System.Math.Max(0, System.Array.IndexOf(Languages, Settings.SettingsStore.GetString(Preference, null)));
            ClearCache();
        }

        internal static int Selected
        {
            get => selected;
            set
            {
                if (value == selected || value < 0 || value >= Languages.Length) return;
                selected = value;
                if (value == 0) Settings.SettingsStore.Remove(Preference);
                else Settings.SettingsStore.SetString(Preference, Languages[value]);
                ClearCache();
            }
        }

        public static string T(string key)
        {
            string language = Language;
            if (cachedLanguage != language)
            {
                cache.Clear();
                cachedLanguage = language;
            }

            string s;
            if (cache.TryGetValue(key, out s)) return s;
            // Manual selection must not be shadowed by the game's language.
            // In automatic mode, prefer the built-in translation to an English
            // fallback, but preserve installed translations and extension tags.
            string local = SettingsLabels.Get(key, language);
            if (selected != 0 && local != null) s = local;
            else if (!Localizer.TryGetStringByTag(Prefix + key, out s) || string.IsNullOrEmpty(s))
                s = local ?? key;
            else if (local != null && SettingsLabels.LanguageIndex(language) != 0 &&
                s == SettingsLabels.Get(key, "en-us")) s = local;
            cache[key] = s;
            return s;
        }

        public static string T(string key, params object[] args)
        {
            string format = T(key);
            string tag = Prefix + key;
            if (selected == 0 && Localizer.TryGetStringByTag(tag, out string installed) && installed == format)
                return Localizer.Format(tag, args);
            if (format != key)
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
