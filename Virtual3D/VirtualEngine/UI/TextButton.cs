using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using System;
using System.ComponentModel;

namespace Virtual3D.UI
{
    public class TextButton : UIControl
    {
        public override Vector2 DefaultSize => new Vector2(128, 30);
        public TextButton() { CanBeEdited = true; }

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 HoverColor { get; set; } = new Vector4(0.4f, 0.7f, 1.0f, 1.0f);

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 NormalColor { get; set; } = Vector4.One;

        [ShowInEditor]
        [Category("Appearance")]
        public bool ShowBody { get; set; } = false;

        [ShowInEditor]
        [Category("Appearance")]
        public UIAlignment HorizontalAlignment { get; set; } = UIAlignment.Center;

        [ShowInEditor]
        [Category("Appearance")]
        public bool IgnoreThemeTextures { get; set; } = false;

        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Ignore Theme Colors")]
        [Description("Use Normal Color / Hover Color instead of the active theme text color.")]
        public bool IgnoreThemeColors { get; set; } = false;

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // Vector2 absPos = GetAbsolutePosition(); // Transitioned to local coordinates
            var theme = GameUI.GetActiveTheme(OwnerUI);
            // Game canvas (designer/play): PlayFont. Editor chrome: passed CurrentFont / IBM Plex.
            bool gameChrome = OwnerUI != null && OwnerUI.UseGameChrome;
            Font? drawFont = gameChrome
                ? (GameUI.GetActiveFont(OwnerUI) ?? theme?.Font ?? font ?? GameUI.NarrationFont)
                : (font ?? GameUI.CurrentFont ?? theme?.Font ?? GameUI.NarrationFont);

            if (ShowBody)
            {
                // Editor chrome may use the theme ButtonMid strip. Game/designer chrome
                // (and Ignore Theme Textures) use Normal/Hover Color so Show Body is visible
                // and matches the authored tint — ButtonMid alone is a thin 9-slice mid
                // that often disappears when stretched as a full button fill.
                bool useThemeTex = !IgnoreThemeTextures
                    && !gameChrome
                    && theme?.ButtonMid != null;
                if (useThemeTex)
                {
                    renderer.DrawRect(Vector2.Zero, Size, Vector4.One, theme.ButtonMid);
                }
                else
                {
                    Vector4 bodyColor = _isHovered ? HoverColor : NormalColor;
                    renderer.DrawRect(Vector2.Zero, Size, bodyColor, null, BlendMode.Alpha);
                }
            }

            base.OnRender(renderer, font);

            if (drawFont != null && !string.IsNullOrEmpty(Text))
            {
                Vector4 color;
                if (IgnoreThemeColors || theme == null)
                {
                    color = _isHovered ? HoverColor : NormalColor;
                }
                else
                {
                    color = _isHovered
                        ? HoverColor
                        : (ShowBody ? theme.ButtonTextColor : theme.TextColor);
                }
                
                Vector2 textSize = drawFont.MeasureString(Text, TextScale);
                float x = 0;
                
                if (HorizontalAlignment == UIAlignment.Center)
                    x += (Size.X - textSize.X) * 0.5f;
                else if (HorizontalAlignment == UIAlignment.Right)
                    x += (Size.X - textSize.X);
                // Left is default (x = 0)
                
                float y = (Size.Y - drawFont.Height * TextScale) * 0.5f + drawFont.Ascent * TextScale;
                
                drawFont.DrawString(renderer, Text, new Vector2(x, y), TextScale, color);
            }
        }
    }
}
