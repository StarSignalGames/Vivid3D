using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;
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

        private string _backgroundPath = "";

        [ShowInEditor]
        [Category("Appearance")]
        [Description("Optional image drawn behind the label. Stretches to the button size.")]
        public string BackgroundPath
        {
            get => _backgroundPath;
            set
            {
                _backgroundPath = value ?? "";
                if (!string.IsNullOrEmpty(_backgroundPath))
                    BackgroundImage = ResourceManager.LoadTexture(_backgroundPath, forGuiPreview: true);
                else
                    BackgroundImage = null;
            }
        }

        [Browsable(false)]
        public Tex2D? BackgroundImage { get; set; }

        [ShowInEditor]
        [Category("Appearance")]
        [Description("Tint applied to Background Path. Defaults to white.")]
        public Vector4 BackgroundTint { get; set; } = Vector4.One;

        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Is Active")]
        [Description("When true, draws Active Color / Active Background Tint (e.g. selected tab).")]
        public bool IsActive { get; set; }

        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Active Color")]
        [Description("Text color while Is Active is on.")]
        public Vector4 ActiveColor { get; set; } = new Vector4(0.85f, 0.98f, 1f, 1f);

        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Active Background Tint")]
        [Description("Background Path tint while Is Active is on.")]
        public Vector4 ActiveBackgroundTint { get; set; } = new Vector4(1.25f, 1.35f, 1.45f, 1f);

        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Pressed Color")]
        [Description("Text color while the left mouse button is held on this control.")]
        public Vector4 PressedColor { get; set; } = new Vector4(1f, 1f, 1f, 1f);

        [ShowInEditor]
        [Category("Appearance")]
        [DisplayName("Pressed Background Tint")]
        [Description("Background Path tint while LMB is held (dims the plate so press reads clearly).")]
        public Vector4 PressedBackgroundTint { get; set; } = new Vector4(0.72f, 0.82f, 0.95f, 1f);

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

        /// <summary>True while LMB is held and the cursor is still over the button.</summary>
        private bool IsPressLit => _isPressed && _isHovered;

        private void DrawThemeBody(Draw2D renderer, UITheme theme)
        {
            float radius = theme.ButtonCornerRadius;
            Vector4 top = theme.ButtonNormalTopColor;
            Vector4 bottom = theme.ButtonNormalBottomColor;
            Vector4 border = theme.ButtonNormalBorderColor;

            if (IsActive)
                border = theme.ButtonSelectedBorderColor;
            if (_isHovered)
            {
                top = theme.ButtonHoverTopColor;
                bottom = theme.ButtonHoverBottomColor;
                border = theme.ButtonHoverBorderColor;
            }
            if (IsPressLit)
            {
                top = theme.ButtonPressedTopColor;
                bottom = theme.ButtonPressedBottomColor;
                border = theme.ButtonPressedBorderColor;
            }

            renderer.DrawRoundedRectGradientVertical(Vector2.Zero, Size, top, bottom, radius, BlendMode.Alpha);
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, border, radius, theme.FlatChrome ? 1f : 0.75f, BlendMode.Alpha);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            // Vector2 absPos = GetAbsolutePosition(); // Transitioned to local coordinates
            var theme = GameUI.GetActiveTheme(OwnerUI);
            // Game canvas (designer/play): PlayFont. Editor chrome: passed CurrentFont / IBM Plex.
            bool gameChrome = OwnerUI != null && OwnerUI.UseGameChrome;
            Font? drawFont = gameChrome
                ? (GameUI.GetActiveFont(OwnerUI) ?? theme?.Font ?? font ?? GameUI.NarrationFont)
                : (font ?? GameUI.CurrentFont ?? theme?.Font ?? GameUI.NarrationFont);

            if (BackgroundImage != null)
            {
                Vector4 tint = IsActive ? ActiveBackgroundTint : BackgroundTint;
                if (IsPressLit)
                {
                    // Prefer authored pressed tint; if still white-ish, darken the current plate.
                    tint = PressedBackgroundTint;
                    if (IsActive)
                    {
                        tint = new Vector4(
                            Math.Min(1f, ActiveBackgroundTint.X * 0.78f),
                            Math.Min(1f, ActiveBackgroundTint.Y * 0.78f),
                            Math.Min(1f, ActiveBackgroundTint.Z * 0.78f),
                            ActiveBackgroundTint.W);
                    }
                }
                else if (_isHovered && !IsActive)
                {
                    tint = new Vector4(
                        Math.Min(1.35f, tint.X * 1.12f),
                        Math.Min(1.35f, tint.Y * 1.12f),
                        Math.Min(1.35f, tint.Z * 1.12f),
                        tint.W);
                }
                else if (_isHovered && IsActive)
                {
                    tint = new Vector4(
                        Math.Min(1.5f, tint.X * 1.06f),
                        Math.Min(1.5f, tint.Y * 1.06f),
                        Math.Min(1.5f, tint.Z * 1.06f),
                        tint.W);
                }
                renderer.DrawRect(Vector2.Zero, Size, tint, BackgroundImage);
            }
            else if (ShowBody)
            {
                // Default body follows the active theme (fill, border, hover, press).
                // A custom Normal Color, or Ignore Theme Colors, keeps the authored plate.
                bool authoredBody = IgnoreThemeColors || theme == null || NormalColor != Vector4.One;
                if (!authoredBody)
                    DrawThemeBody(renderer, theme!);
                else
                {
                    Vector4 bodyColor = IsPressLit
                        ? PressedColor
                        : (IsActive ? ActiveColor : (_isHovered ? HoverColor : NormalColor));
                    renderer.DrawRect(Vector2.Zero, Size, bodyColor, null, BlendMode.Alpha);
                }
            }

            base.OnRender(renderer, font);

            if (drawFont != null && !string.IsNullOrEmpty(Text))
            {
                Vector4 color;
                if (IgnoreThemeColors || theme == null)
                {
                    color = IsPressLit
                        ? PressedColor
                        : (IsActive ? ActiveColor : (_isHovered ? HoverColor : NormalColor));
                }
                else if (ShowBody || BackgroundImage != null)
                {
                    color = theme.ButtonTextColor;
                }
                else
                {
                    color = theme.TextColor;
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
