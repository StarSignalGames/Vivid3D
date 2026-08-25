using System;
using System.IO;
using Virtual3D.Draw;
using Virtual3D.UI;
using VirtualEditor.Localization;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.Localization
{
    /// <summary>Loads editor UI fonts based on the active locale (Latin vs Japanese CJK).</summary>
    public static class EditorUiFonts
    {
        private const float EditorUiFontSize = 20f;
        private const float NarrationFontSize = 24f;

        private static Font? _latinUiFont;
        private static Font? _latinNarrationFont;

        public static void Initialize()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string latinUiPath = ResolveLatinUiFontPath(baseDir);
            if (File.Exists(latinUiPath))
                _latinUiFont = new Font(latinUiPath, EditorUiFontSize);
            else
                Console.WriteLine($"[EditorUiFonts] Latin UI font not found: {latinUiPath}");

            string gameFontPath = Path.Combine(baseDir, "game/UI/gamefont.ttf");
            if (File.Exists(gameFontPath))
                _latinNarrationFont = new Font(gameFontPath, NarrationFontSize);

            Loc.LanguageChanged += ApplyForCurrentLanguage;
            ApplyForCurrentLanguage();
        }

        public static void ApplyForCurrentLanguage()
        {
            if (Loc.Current == AppLanguage.Japanese)
            {
                string jpPath = ResolveJapaneseFontPath();
                if (File.Exists(jpPath))
                {
                    GameUI.CurrentFont = new Font(jpPath, EditorUiFontSize, enableUnicode: true);
                    if (_latinNarrationFont != null)
                        GameUI.NarrationFont = new Font(jpPath, NarrationFontSize, enableUnicode: true);
                    return;
                }

                Console.WriteLine($"[EditorUiFonts] Japanese font not found: {jpPath}");
            }

            if (_latinUiFont != null)
                GameUI.CurrentFont = _latinUiFont;
            if (_latinNarrationFont != null)
                GameUI.NarrationFont = _latinNarrationFont;
        }

        /// <summary>IBM Plex Sans for Latin UI; Inter and menufont.ttf kept as fallbacks.</summary>
        private static string ResolveLatinUiFontPath(string baseDir)
        {
            string[] candidates =
            {
                Path.Combine(baseDir, "game/UI/IBMPlexSans-Regular.ttf"),
                Path.Combine(baseDir, "game/UI/Inter-Regular.ttf"),
                Path.Combine(baseDir, "game/UI/menufont.ttf"),
            };

            foreach (string path in candidates)
            {
                if (File.Exists(path))
                    return path;
            }

            return candidates[0];
        }

        private static string ResolveJapaneseFontPath()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(baseDir, "game/UI/NotoSansJP-Regular.otf"),
                Path.Combine(baseDir, "game/UI/NotoSansJP-Regular.ttf"),
                Path.Combine(baseDir, "game/UI/NotoSansCJKjp-Regular.otf"),
            };

            foreach (string path in candidates)
            {
                if (File.Exists(path))
                    return path;
            }

            return candidates[0];
        }
    }
}
