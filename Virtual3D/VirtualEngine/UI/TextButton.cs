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

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // Vector2 absPos = GetAbsolutePosition(); // Transitioned to local coordinates
            var theme = GameUI.GetActiveTheme(OwnerUI);
            // Robust font resolution: Priority is theme.Font -> passed font -> active/game font
            Font? drawFont = font ?? theme?.Font ?? GameUI.GetActiveFont(OwnerUI);
            if (drawFont == null)
            {
                 // Emergency fallback if everything is null (should not happen but protects from invisible text)
                 drawFont = GameUI.NarrationFont;
            }

            if (ShowBody)
            {
                if (!IgnoreThemeTextures && theme != null && theme.ButtonMid != null)
                {
                    // Render single mid image stretched across the whole button
                    renderer.DrawRect(Vector2.Zero, Size, Vector4.One, theme.ButtonMid);
                }
                else
                {
                    Vector4 bodyColor = IgnoreThemeTextures 
                        ? (_isHovered ? HoverColor : NormalColor) 
                        : (_isHovered ? HoverColor * 0.8f : NormalColor * 0.5f);
                    renderer.DrawRect(Vector2.Zero, Size, bodyColor, null);
                }
            }

            base.OnRender(renderer, font);

            if (drawFont != null && !string.IsNullOrEmpty(Text))
            {
                // Use the button's HoverColor for hover feedback. Theme.SelectedTextColor is often
                // identical to TextColor/ButtonTextColor (e.g. menu themes set both to white),
                // which made hover appear broken even when _isHovered was true.
                Vector4 color = _isHovered
                    ? HoverColor
                    : (theme != null ? (ShowBody ? theme.ButtonTextColor : theme.TextColor) : NormalColor);
                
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
