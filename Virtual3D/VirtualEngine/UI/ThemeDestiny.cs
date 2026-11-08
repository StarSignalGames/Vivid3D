using OpenTK.Mathematics;

namespace Virtual3D.UI
{
    /// <summary>
    /// Game UI theme for Destiny of a Starlit Empire: deep navy panels with lighter blue surfaces and accents.
    /// Used only by game UI (logos, main menu, in-game HUD). Never assigned to the editor theme.
    /// </summary>
    public class ThemeDestiny : ThemeModern
    {
        public ThemeDestiny() : base("Destiny", false, new Palette
        {
            Gap = new Vector4(0.031f, 0.055f, 0.102f, 1f),
            Panel = new Vector4(0.055f, 0.094f, 0.157f, 1f),
            Surface = new Vector4(0.086f, 0.145f, 0.235f, 1f),
            Hover = new Vector4(0.125f, 0.212f, 0.333f, 1f),
            Pressed = new Vector4(0.047f, 0.078f, 0.133f, 1f),
            Input = new Vector4(0.039f, 0.067f, 0.114f, 1f),
            Border = new Vector4(0.165f, 0.282f, 0.431f, 1f),
            BorderStrong = new Vector4(0.290f, 0.459f, 0.678f, 1f),
            Text = new Vector4(0.878f, 0.925f, 0.973f, 1f),
            TextMuted = new Vector4(0.596f, 0.706f, 0.835f, 1f),
            TextDim = new Vector4(0.420f, 0.529f, 0.671f, 1f),
            Accent = new Vector4(0.259f, 0.576f, 0.961f, 1f),
            OnAccent = new Vector4(1f, 1f, 1f, 1f),
            Shadow = new Vector4(0f, 0f, 0.05f, 0.5f),
        })
        {
            // Flat-chrome windows paint their body with PropHeaderNormalColor (IWindow.OnRender),
            // ignoring WindowBgColorTop/Bottom. Make it translucent navy "glass" so the IBlurBG
            // backdrop drawn before the body shows through game panels.
            PropHeaderNormalColor = new Vector4(0.086f, 0.145f, 0.235f, 0.45f);
        }

        /// <summary>
        /// Make Destiny the game UI theme (called from the logo state). Sets both the window theme and the
        /// game-chrome (play) theme so every control in the game UI matches.
        /// </summary>
        public static void ApplyAsGameTheme()
        {
            var theme = new ThemeDestiny();
            if (GameUI.PlayFont != null)
                theme.Font = GameUI.PlayFont;
            GameUI.PlayTheme = theme;
            GameUI.CurrentTheme = theme;
        }
    }
}
