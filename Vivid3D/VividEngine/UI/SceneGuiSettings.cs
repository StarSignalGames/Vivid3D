using Vivid3D.Draw;
using Vivid3D.World;

namespace Vivid3D.UI
{
    /// <summary>Creates theme instances from <see cref="ThemeKind"/>.</summary>
    public static class ThemeFactory
    {
        public static UITheme Create(ThemeKind kind) => kind switch
        {
            ThemeKind.Dark => new ThemeDark(),
            ThemeKind.DarkFlat => new ThemeDarkFlat(),
            ThemeKind.Arcade => new ThemeArcade(),
            ThemeKind.Sky => new ThemeSky(),
            ThemeKind.Light => new ThemeLight(),
            ThemeKind.LightFlat => new ThemeLightFlat(),
            ThemeKind.Beauty => new ThemeBeauty(),
            ThemeKind.Station => new ThemeStation(),
            ThemeKind.One => new ThemeOne(),
            ThemeKind.DarkPro => new ThemeDarkPro(),
            ThemeKind.Metal => new ThemeMetal(),
            ThemeKind.Solid => new ThemeSolid(),
            ThemeKind.ModernLight => new ThemeModernLight(),
            ThemeKind.ModernDark => new ThemeModernDark(),
            ThemeKind.ModernBlueDark => new ThemeModernBlueDark(),
            ThemeKind.ModernBlueLight => new ThemeModernBlueLight(),
            _ => new ThemeDark()
        };

        public static UITheme CreateEditor(EditorThemeKind kind) => kind switch
        {
            EditorThemeKind.ModernLight => new ThemeModernLight(),
            EditorThemeKind.ModernBlueDark => new ThemeModernBlueDark(),
            EditorThemeKind.ModernBlueLight => new ThemeModernBlueLight(),
            _ => new ThemeModernDark()
        };

        /// <summary>Maps a saved editor theme name (current or retired) to a Modern editor theme.</summary>
        public static EditorThemeKind ParseEditorTheme(string? saved)
        {
            string s = saved?.Trim() ?? "";
            if (System.Enum.TryParse(s, ignoreCase: true, out EditorThemeKind editor))
                return editor;
            if (System.Enum.TryParse(s, ignoreCase: true, out ThemeKind legacy))
                return IsLightKind(legacy) ? EditorThemeKind.ModernLight : EditorThemeKind.ModernDark;
            return EditorThemeKind.ModernDark;
        }

        public static EditorThemeKind EditorKindOf(UITheme? theme) => theme switch
        {
            ThemeModernBlueLight => EditorThemeKind.ModernBlueLight,
            ThemeModernBlueDark => EditorThemeKind.ModernBlueDark,
            ThemeModernLight => EditorThemeKind.ModernLight,
            ThemeModernDark => EditorThemeKind.ModernDark,
            _ => IsLightTheme(theme) ? EditorThemeKind.ModernLight : EditorThemeKind.ModernDark
        };

        public static bool IsLightKind(ThemeKind kind) =>
            kind is ThemeKind.Light or ThemeKind.LightFlat or ThemeKind.Sky or ThemeKind.One
                or ThemeKind.Metal or ThemeKind.ModernLight or ThemeKind.ModernBlueLight;

        public static bool IsLightTheme(UITheme? theme) =>
            theme != null && (theme.IsLight || IsLightKind(KindOf(theme)));

        public static ThemeKind KindOf(UITheme? theme) => theme switch
        {
            ThemeModernLight => ThemeKind.ModernLight,
            ThemeModernDark => ThemeKind.ModernDark,
            ThemeModernBlueLight => ThemeKind.ModernBlueLight,
            ThemeModernBlueDark => ThemeKind.ModernBlueDark,
            ThemeArcade => ThemeKind.Arcade,
            ThemeSky => ThemeKind.Sky,
            ThemeLightFlat => ThemeKind.LightFlat,
            ThemeLight => ThemeKind.Light,
            ThemeBeauty => ThemeKind.Beauty,
            ThemeStation => ThemeKind.Station,
            ThemeOne => ThemeKind.One,
            ThemeDarkPro => ThemeKind.DarkPro,
            ThemeMetal => ThemeKind.Metal,
            ThemeSolid => ThemeKind.Solid,
            ThemeDarkFlat => ThemeKind.DarkFlat,
            ThemeDark => ThemeKind.Dark,
            _ => ThemeKind.Dark
        };
    }

    /// <summary>
    /// Applies scene GUI theme/font for play mode without permanently replacing editor chrome.
    /// Uses <see cref="GameUI.PlayTheme"/> / <see cref="GameUI.PlayFont"/>.
    /// </summary>
    public static class SceneGuiSettings
    {
        public const float DefaultGameFontSize = 24f;

        public static void Apply(GameGraph? graph)
        {
            Clear();
            if (graph == null)
                return;

            UITheme theme = ThemeFactory.Create(graph.GuiTheme);
            Font? font = TryLoadGameFont(graph.GuiFontPath);

            if (font != null)
            {
                theme.Font = font;
                GameUI.PlayFont = font;
            }

            GameUI.PlayTheme = theme;
            global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneGuiSettings] Applied GuiTheme={graph.GuiTheme}, GuiFontPath={graph.GuiFontPath ?? "(default)"}");
        }

        /// <summary>
        /// GUI designer canvas: play theme/font, never the editor chrome theme (Sky dark text
        /// would make TextButtons invisible on game menus). Falls back to engine/project fonts
        /// when the open scene has no <see cref="GameGraph.GuiFontPath"/>.
        /// </summary>
        public static void ApplyForDesigner(GameGraph? graph)
        {
            if (graph != null)
                Apply(graph);
            else
                Clear();

            GameUI.PlayTheme ??= ThemeFactory.Create(graph?.GuiTheme ?? ThemeKind.Dark);

            if (GameUI.PlayFont != null)
            {
                GameUI.PlayTheme.Font = GameUI.PlayFont;
                return;
            }

            string[] fallbacks =
            {
                graph?.GuiFontPath ?? "",
                "game/UI/menufont.ttf",
                "game/UI/gamefont.ttf",
                "assets/gamefont.ttf"
            };
            foreach (string path in fallbacks)
            {
                Font? font = TryLoadGameFont(path);
                if (font == null)
                    continue;
                GameUI.PlayFont = font;
                GameUI.PlayTheme.Font = font;
                global::Vivid3D.Core.EngineDiagnostics.LogVerbose($"[SceneGuiSettings] Designer font '{path}'");
                return;
            }

            global::Vivid3D.Core.EngineDiagnostics.LogVerbose("[SceneGuiSettings] Designer: no game font found. Set Scene GUI Settings → Font, or add game/UI/menufont.ttf to the project.");
        }

        static Font? TryLoadGameFont(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            try
            {
                return Core.ResourceManager.LoadFont(path, (int)DefaultGameFontSize);
            }
            catch (System.Exception ex)
            {
                System.Console.WriteLine($"[SceneGuiSettings] Failed to load font '{path}': {ex.Message}");
                return null;
            }
        }

        public static void Clear()
        {
            GameUI.PlayTheme = null;
            GameUI.PlayFont = null;
        }
    }
}
