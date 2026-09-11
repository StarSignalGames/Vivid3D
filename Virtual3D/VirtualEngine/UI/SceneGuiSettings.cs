using Virtual3D.Draw;
using Virtual3D.World;

namespace Virtual3D.UI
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
            _ => new ThemeDark()
        };

        public static ThemeKind KindOf(UITheme? theme) => theme switch
        {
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
            Font? font = null;

            if (!string.IsNullOrWhiteSpace(graph.GuiFontPath))
            {
                try
                {
                    font = Core.ResourceManager.LoadFont(graph.GuiFontPath, (int)DefaultGameFontSize);
                }
                catch (System.Exception ex)
                {
                    System.Console.WriteLine($"[SceneGuiSettings] Failed to load font '{graph.GuiFontPath}': {ex.Message}");
                }
            }

            if (font != null)
            {
                theme.Font = font;
                GameUI.PlayFont = font;
            }

            GameUI.PlayTheme = theme;
            System.Console.WriteLine($"[SceneGuiSettings] Applied GuiTheme={graph.GuiTheme}, GuiFontPath={graph.GuiFontPath ?? "(default)"}");
        }

        public static void Clear()
        {
            GameUI.PlayTheme = null;
            GameUI.PlayFont = null;
        }
    }
}
