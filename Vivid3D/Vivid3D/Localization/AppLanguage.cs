namespace VirtualEditor.Localization
{
    /// <summary>Editor UI languages shown in the hub dropdown.</summary>
    public enum AppLanguage
    {
        English,
        French,
        BrazilianPortuguese,
        Japanese
    }

    public static class AppLanguageCodes
    {
        public static string ToIsoCode(this AppLanguage language) => language switch
        {
            AppLanguage.French => "fr",
            AppLanguage.BrazilianPortuguese => "pt-BR",
            AppLanguage.Japanese => "ja",
            _ => "en"
        };

        public static AppLanguage FromIsoCode(string? code)
        {
            if (string.Equals(code, "fr", StringComparison.OrdinalIgnoreCase)
                || string.Equals(code, "French", StringComparison.OrdinalIgnoreCase)
                || string.Equals(code, "Francais", StringComparison.OrdinalIgnoreCase)
                || string.Equals(code, "Français", StringComparison.OrdinalIgnoreCase))
                return AppLanguage.French;

            if (string.Equals(code, "pt-BR", StringComparison.OrdinalIgnoreCase)
                || string.Equals(code, "pt", StringComparison.OrdinalIgnoreCase)
                || string.Equals(code, "Portuguese", StringComparison.OrdinalIgnoreCase)
                || string.Equals(code, "BrazilianPortuguese", StringComparison.OrdinalIgnoreCase)
                || string.Equals(code, "Brazilian Portuguese", StringComparison.OrdinalIgnoreCase))
                return AppLanguage.BrazilianPortuguese;

            if (string.Equals(code, "ja", StringComparison.OrdinalIgnoreCase)
                || string.Equals(code, "jp", StringComparison.OrdinalIgnoreCase)
                || string.Equals(code, "Japanese", StringComparison.OrdinalIgnoreCase))
                return AppLanguage.Japanese;

            return AppLanguage.English;
        }
    }
}
