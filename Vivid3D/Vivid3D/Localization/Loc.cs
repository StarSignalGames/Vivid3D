using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vivid3D.UI;

namespace VirtualEditor.Localization
{
    /// <summary>
    /// Phrase-catalog localization. English source strings are the lookup keys.
    /// Missing translations fall back to English.
    /// Keep <c>Locales/english_base.txt</c> and every <c>Locales/*.json</c> in sync
    /// whenever UI copy is added or changed.
    /// </summary>
    public static class Loc
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = false,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        private static Dictionary<string, string> _table = new(StringComparer.Ordinal);
        private static readonly Regex CamelSplit = new("([a-z])([A-Z])", RegexOptions.Compiled);

        public static AppLanguage Current { get; private set; } = AppLanguage.English;

        public static event Action? LanguageChanged;

        static Loc()
        {
            EnumSelector.LabelFormatter = TEnum;
            EnumSelector.TypeLabelFormatter = TEnumType;
            IPropertiesEditor.MixedValueLabelProvider = () => T("<Diff>");
            IPropertiesEditor.MaterialOnlyModeProvider = () => EditorGlobals.CurrentSelectMode == SelectMode.Material;
            GameUI.Localize = T;
        }

        public static void SetLanguage(AppLanguage language)
        {
            Current = language;
            LoadTable(language);
            LanguageChanged?.Invoke();
        }

        public static string T(string? english)
        {
            if (string.IsNullOrEmpty(english) || Current == AppLanguage.English)
                return english ?? "";

            return _table.TryGetValue(english, out string? translated) && !string.IsNullOrEmpty(translated)
                ? translated
                : english;
        }

        public static string Tf(string englishFormat, params object[] args)
        {
            string format = T(englishFormat);
            if (args == null || args.Length == 0)
                return format;

            try
            {
                return string.Format(format, args);
            }
            catch (FormatException)
            {
                return format;
            }
        }

        /// <summary>Localized label for an enum member. Catalog key: <c>EnumName.MemberName</c>.</summary>
        public static string TEnum(Type enumType, object value)
        {
            if (enumType == null || value == null)
                return "";

            string memberName = Enum.GetName(enumType, value) ?? value.ToString() ?? "";
            string english = SplitCamelCase(memberName);
            if (Current == AppLanguage.English)
                return english;

            string key = enumType.Name + "." + memberName;
            return _table.TryGetValue(key, out string? translated) && !string.IsNullOrEmpty(translated)
                ? translated
                : english;
        }

        /// <summary>Localized label for an enum type prefix. Catalog key: enum type name (e.g. <c>GizmoSpace</c>).</summary>
        public static string TEnumType(Type enumType)
        {
            if (enumType == null)
                return "";

            string english = SplitCamelCase(enumType.Name);
            if (Current == AppLanguage.English)
                return english;

            return _table.TryGetValue(enumType.Name, out string? translated) && !string.IsNullOrEmpty(translated)
                ? translated
                : english;
        }

        internal static string SplitCamelCase(string text) =>
            string.IsNullOrEmpty(text) ? "" : CamelSplit.Replace(text, "$1 $2");

        private static void LoadTable(AppLanguage language)
        {
            _table = new Dictionary<string, string>(StringComparer.Ordinal);
            if (language == AppLanguage.English)
                return;

            string iso = language.ToIsoCode();
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Locales", iso + ".json");
            if (!File.Exists(path))
            {
                Console.WriteLine($"[Loc] Locale file not found: {path}");
                return;
            }

            try
            {
                string json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(json, JsonOptions);
                if (loaded == null)
                    return;

                _table = new Dictionary<string, string>(loaded, StringComparer.Ordinal);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Loc] Failed to load {path}: {ex.Message}");
            }
        }
    }
}
