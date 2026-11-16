using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using OpenTK.Windowing.Common;
using Vivid3D.Draw;
using Vivid3D.Input;
using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Vivid3D.UI
{
    /// <summary>A clickable button that can show text, an icon, or both.</summary>
    public class IButton : UIControl
    {
        public override Vector2 DefaultSize => new Vector2(128, 30);
        public override float VisualCornerRadius => GameUI.GetActiveTheme(OwnerUI)?.ButtonCornerRadius ?? 0f;
        public IButton() { CanBeEdited = true; }

        [Browsable(false)]
        public new Action? OnClick { get; set; }

        [Browsable(false)]
        public Action? OnRightClick { get; set; }

        [Browsable(false)]
        public Tex2D? Icon { get; set; }

        [ShowInEditor]
        [Category("Appearance")]
        public bool IconOnly { get; set; } = false;

        [ShowInEditor]
        [Category("Appearance")]
        [Range(0.5f, 2.0f)]
        public float HoverIconScale { get; set; } = 1.2f;

        private float _currentIconScale = 1.0f;

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 Color { get; set; } = new Vector4(0.5f, 0.5f, 0.5f, 1.0f);

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 HoverColor { get; set; } = new Vector4(0.7f, 0.7f, 0.7f, 1.0f);

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 BorderColor { get; set; } = Vector4.One;

        [ShowInEditor]
        [Category("State")]
        public bool IsSelected { get; set; } = false;

        [ShowInEditor]
        [Category("Appearance")]
        public Vector4 SelectionColor { get; set; } = new Vector4(0.2f, 0.4f, 0.8f, 1.0f);

        [ShowInEditor]
        [Category("Appearance")]
        public string? HoverName { get; set; }

        [ShowInEditor]
        [Category("Appearance")]
        public bool TintIcon { get; set; } = true;

        /// <summary>Use the theme's dedicated icon-button palette (bright, high-contrast surface +
        /// bright icon) instead of the regular button colours. For toolbar/nav icon buttons.</summary>
        [ShowInEditor]
        [Category("Appearance")]
        public bool UseIconButtonStyle { get; set; } = false;

        /// <summary>
        /// Unity/Blender toolbar layout: icon on the left, label beside it (not stacked).
        /// </summary>
        [ShowInEditor]
        [Category("Appearance")]
        public bool IconBesideText { get; set; } = false;

        private bool _isPressed = false;
        private float _currentShrinkOffset = 0.0f;

        public override void OnMouseDown(MouseButton button)
        {
            base.OnMouseDown(button);
            if (button == MouseButton.Left && _isHovered)
            {
                _isPressed = true;
            }
            else if (button == MouseButton.Right && _isHovered)
            {
                OnRightClick?.Invoke();
            }
        }

        public override void OnMouseUp(MouseButton button)
        {
            base.OnMouseUp(button);
            if (button == MouseButton.Left)
            {
                if (_isHovered && _isPressed)
                {
                    Console.WriteLine($"Button Clicked: {Text}");
                    OnClick?.Invoke();
                    _isHovered = false;
                    _currentIconScale = 1.0f;
                }
                _isPressed = false;
            }
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            float dt = (float)args.Time;
            float targetScale = _isHovered ? HoverIconScale : 1.0f;
            _currentIconScale += (targetScale - _currentIconScale) * MathHelper.Clamp(15.0f * dt, 0, 1.0f);

            float targetShrink = _isPressed && _isHovered ? 6.0f : 0.0f; // 3px each side = 6px total
            _currentShrinkOffset += (targetShrink - _currentShrinkOffset) * MathHelper.Clamp(20.0f * dt, 0, 1.0f);

            _hoverT = UIAnim.Approach(_hoverT, _isHovered ? 1f : 0f, dt, UIAnim.Fast);
            _selectT = UIAnim.Approach(_selectT, IsSelected ? 1f : 0f, dt, UIAnim.Medium);
        }

        private float _hoverT;
        private float _selectT;

        private Font? _wrapFont;
        private string? _wrapText;
        private float _wrapWidth = float.NaN;
        private float _wrapScale = float.NaN;
        private List<string> _wrapLines = new List<string>();

        private List<string> WrappedLines(Font font, string text, float maxWidth, float scale)
        {
            if (ReferenceEquals(font, _wrapFont) && string.Equals(text, _wrapText, StringComparison.Ordinal)
                && maxWidth == _wrapWidth && scale == _wrapScale)
                return _wrapLines;

            var lines = new List<string>();
            string[] paragraphs = text.Split('\n');
            foreach (var paragraph in paragraphs)
            {
                if (string.IsNullOrEmpty(paragraph))
                {
                    lines.Add("");
                    continue;
                }

                string[] words = paragraph.Split(' ');
                string currentLine = "";
                foreach (var word in words)
                {
                    string testLine = string.IsNullOrEmpty(currentLine) ? word : currentLine + " " + word;
                    float testWidth = font.MeasureString(testLine, scale).X;
                    if (testWidth > maxWidth && !string.IsNullOrEmpty(currentLine))
                    {
                        lines.Add(currentLine);
                        currentLine = word;
                    }
                    else
                    {
                        currentLine = testLine;
                    }
                }
                if (!string.IsNullOrEmpty(currentLine)) lines.Add(currentLine);
            }

            _wrapFont = font;
            _wrapText = text;
            _wrapWidth = maxWidth;
            _wrapScale = scale;
            _wrapLines = lines;
            return lines;
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            base.OnRender(renderer, font);

            // Vector2 absPos = GetAbsolutePosition(); // Transitioned to local coordinates
            var theme = GameUI.GetActiveTheme(OwnerUI);

            // Always draw button background (even for IconOnly)
            {
                // Professional QT-style vertical gradient rounded button
                float radius = theme.ButtonCornerRadius; // Rounded corner radius
                
                bool iconStyle = UseIconButtonStyle;

                Vector4 topColor = iconStyle ? theme.IconButtonBgTopColor : theme.ButtonNormalTopColor;
                Vector4 bottomColor = iconStyle ? theme.IconButtonBgBottomColor : theme.ButtonNormalBottomColor;
                Vector4 borderColor = iconStyle ? theme.IconButtonBorderColor : theme.ButtonNormalBorderColor;
                float highlightOpacity = theme.ButtonNormalHighlightOpacity;
                
                if (_isHovered)
                {
                    topColor = iconStyle ? theme.IconButtonHoverBgTopColor : theme.ButtonHoverTopColor;
                    bottomColor = iconStyle ? theme.IconButtonHoverBgBottomColor : theme.ButtonHoverBottomColor;
                    borderColor = iconStyle ? theme.IconButtonHoverBorderColor : theme.ButtonHoverBorderColor;
                    highlightOpacity = theme.ButtonHoverHighlightOpacity;
                }
                
                if (_isPressed && _isHovered)
                {
                    // Highlight when pressed (reverse gradient to look "pushed in", and add a subtle blue highlight glow to border)
                    if (iconStyle)
                    {
                        topColor = theme.IconButtonBgTopColor * new Vector4(0.82f, 0.82f, 0.82f, 1.0f);
                        bottomColor = theme.IconButtonBgBottomColor * new Vector4(0.82f, 0.82f, 0.82f, 1.0f);
                        borderColor = theme.IconButtonHoverBorderColor;
                        highlightOpacity = 0.0f;
                    }
                    else
                    {
                        topColor = theme.ButtonPressedTopColor;
                        bottomColor = theme.ButtonPressedBottomColor;
                        borderColor = theme.ButtonPressedBorderColor;
                        highlightOpacity = theme.ButtonPressedHighlightOpacity;
                    }
                }
                else if (IsSelected)
                {
                    borderColor = SelectionColor == new Vector4(0.2f, 0.4f, 0.8f, 1.0f) ? theme.ButtonSelectedBorderColor : SelectionColor; // Selection highlight border
                }

                if (theme.FlatChrome)
                {
                    // Soft gray chip with quiet vertical bevel (toolbar / inspector).
                    bool pressLit = _isPressed && _isHovered;
                    Vector4 top = topColor;
                    Vector4 bot = bottomColor;
                    if (!pressLit && _hoverT > 0.001f && !IsSelected)
                    {
                        Vector4 hTop = iconStyle ? theme.IconButtonHoverBgTopColor : theme.ButtonHoverTopColor;
                        Vector4 hBot = iconStyle ? theme.IconButtonHoverBgBottomColor : theme.ButtonHoverBottomColor;
                        top = Vector4.Lerp(top, hTop, _hoverT);
                        bot = Vector4.Lerp(bot, hBot, _hoverT);
                    }

                    renderer.DrawRoundedRectGradientVertical(Vector2.Zero, Size, top, bot, radius, BlendMode.Alpha);
                    renderer.DrawRoundedRectOutline(Vector2.Zero, Size, borderColor, radius, 0.9f, BlendMode.Alpha);
                    if (highlightOpacity > 0.001f && !pressLit)
                    {
                        renderer.DrawLine(new Vector2(radius, 1f), new Vector2(Size.X - radius, 1f),
                            new Vector4(1f, 1f, 1f, highlightOpacity * (0.55f + 0.45f * (1f - _hoverT))), 1f);
                    }

                    if (_selectT > 0.002f)
                    {
                        Vector4 a = theme.ButtonSelectedBorderColor;
                        float selAlpha = (theme.IsLight ? 0.14f : 0.22f) * _selectT;
                        renderer.DrawRoundedRect(Vector2.Zero, Size, new Vector4(a.X, a.Y, a.Z, selAlpha), radius, BlendMode.Alpha);
                        renderer.DrawRoundedRectOutline(Vector2.Zero, Size,
                            new Vector4(a.X, a.Y, a.Z, 0.55f + 0.45f * _selectT), radius, 1.15f, BlendMode.Alpha);
                    }
                }
                else
                {
                    // 1. Draw subtle drop shadow to lift the button
                    renderer.DrawRoundedRect(new Vector2(0, 1.0f), Size, new Vector4(0.0f, 0.0f, 0.0f, 0.35f), radius, BlendMode.Alpha);

                    // 2. Draw the main gradient background
                    renderer.DrawRoundedRectGradientVertical(Vector2.Zero, Size, topColor, bottomColor, radius, BlendMode.Alpha);

                    // 3. Draw a subtle top highlight/bevel line
                    if (highlightOpacity > 0.0f)
                    {
                        renderer.DrawLine(new Vector2(radius, 1.0f), new Vector2(Size.X - radius, 1.0f), new Vector4(1.0f, 1.0f, 1.0f, highlightOpacity), 1.0f);
                    }

                    // 4. Draw the outline border
                    renderer.DrawRoundedRectOutline(Vector2.Zero, Size, borderColor, radius, 0.75f, BlendMode.Alpha);
                }
            }

            // Draw Text and/or Icon
            Font? drawFontEarly = (theme != null) ? (theme.Font ?? font ?? GameUI.GetActiveFont(OwnerUI)) : (font ?? GameUI.GetActiveFont(OwnerUI));
            bool beside = IconBesideText && Icon != null && !IconOnly && !string.IsNullOrEmpty(Text);

            if (Icon != null)
            {
                Vector2 baseIconSize = new Vector2(Size.Y * 0.8f - 2f);
                if (IconOnly)
                {
                    baseIconSize = new Vector2(Math.Min(Size.X, Size.Y) * 0.85f - 1.5f);
                }
                else if (beside)
                {
                    baseIconSize = new Vector2(Math.Min(16f, Size.Y * 0.62f));
                }
                else
                {
                    baseIconSize = new Vector2(Math.Min(Size.X, Size.Y) * 0.48f); // half height
                }
                Vector2 scaledIconSize = baseIconSize * _currentIconScale;

                // Apply gradual shrink animation from click
                scaledIconSize -= new Vector2(_currentShrinkOffset, _currentShrinkOffset);

                float x, y;
                if (beside)
                {
                    x = 7f;
                    y = (Size.Y - scaledIconSize.Y) * 0.5f;
                }
                else
                {
                    x = (Size.X - scaledIconSize.X) * 0.5f;
                    y = (Size.Y - scaledIconSize.Y) * 0.5f;
                    if (!IconOnly)
                        y = 6f; // place icon at top (stacked)
                }

                if (IconOnly && IsSelected && !theme.FlatChrome)
                {
                    Vector2 highlightSize = scaledIconSize; // Match scaledIconSize exactly so selection glow doesn't make the icon look larger
                    float hX = (Size.X - highlightSize.X) * 0.5f;
                    float hY = (Size.Y - highlightSize.Y) * 0.5f;
                    renderer.DrawRect(new Vector2(hX, hY), highlightSize, new Vector4(100f, 100f, 100f, 1.0f), Icon, BlendMode.Alpha);
                }

                Vector4 tint = TintIcon
                    ? (theme != null
                        ? (IsOnShellToolStrip(theme)
                            ? theme.ShellToolItemColor
                            : (UseIconButtonStyle ? theme.IconButtonIconColor : theme.GetGlyphIconTint()))
                        : Vector4.One)
                    : Vector4.One;
                renderer.DrawRect(new Vector2(x, y), scaledIconSize, tint, Icon, BlendMode.Alpha);

                if (beside && drawFontEarly != null)
                {
                    Vector4 textColor = (theme != null && TextColor == Vector4.One)
                        ? (IsOnShellToolStrip(theme) ? theme.ShellToolItemColor : theme.ButtonTextColor)
                        : TextColor;
                    string textToDraw = Text.Replace("\n", " ");
                    float textScaleToUse = TextScale;
                    Vector2 lineSize = drawFontEarly.MeasureString(textToDraw, textScaleToUse);
                    float tx = x + scaledIconSize.X + 6f;
                    float ty = (Size.Y - drawFontEarly.Height * textScaleToUse) * 0.5f
                               + drawFontEarly.Ascent * textScaleToUse;
                    drawFontEarly.DrawString(renderer, textToDraw, new Vector2(tx, ty), textScaleToUse, textColor);
                }
            }

            if (!IconOnly && !beside)
            {
                Font? drawFont = drawFontEarly;
                if (drawFont != null && !string.IsNullOrEmpty(Text))
                {
                    Vector4 textColor = (theme != null && TextColor == Vector4.One)
                        ? (IsOnShellToolStrip(theme) ? theme.ShellToolItemColor : theme.ButtonTextColor)
                        : TextColor;

                    if (Icon != null)
                    {
                        // Render single line of text at the bottom half (stacked icon layout)
                        string textToDraw = Text.Replace("\n", " "); // Ensure single line
                        float textScaleToUse = TextScale * 0.7f;
                        Vector2 lineSize = drawFont.MeasureString(textToDraw, textScaleToUse);
                        float x = (Size.X - lineSize.X) * 0.5f;
                        float y = Size.Y - drawFont.Height * textScaleToUse - 4f + drawFont.Ascent * textScaleToUse;
                        drawFont.DrawString(renderer, textToDraw, new Vector2(x, y), textScaleToUse, textColor);
                    }
                    else
                    {
                        // Wrapped lines depend only on the text, width, scale and font: reuse them while those are unchanged.
                        float maxWidth = Size.X - 8; // Small padding
                        List<string> lines = WrappedLines(drawFont, Text, maxWidth, TextScale);

                        // Render lines
                        float lineHeight = drawFont.Height * TextScale;
                        float totalHeight = lines.Count * lineHeight;
                        float startY = (Size.Y - totalHeight) * 0.5f + drawFont.Ascent * TextScale;

                        for (int i = 0; i < lines.Count; i++)
                        {
                            Vector2 lineSize = drawFont.MeasureString(lines[i], TextScale);
                            float x = (Size.X - lineSize.X) * 0.5f;
                            float y = startY + i * lineHeight;
                            drawFont.DrawString(renderer, lines[i], new Vector2(x, y), TextScale, textColor);
                        }
                    }
                }
            }

            // Always draw selection highlight on top if selected
            if (IsSelected)
            {
                renderer.DrawRoundedRectOutline(Vector2.Zero, Size, SelectionColor == new Vector4(0.2f, 0.4f, 0.8f, 1.0f) ? theme.ButtonSelectedBorderColor : SelectionColor, theme.ButtonCornerRadius, 1.25f, BlendMode.Alpha); // Rounded selection outline
            }

            // Draw HoverName below the button if hovered - Use local coordinates
            if (_isHovered && !string.IsNullOrEmpty(HoverName))
            {
                Font? hoverFont = theme?.Font ?? font;
                if (hoverFont != null)
                {
                    Vector2 nameSize = hoverFont.MeasureString(HoverName, TextScale);
                    float nameX = (Size.X / 2.0f) - (nameSize.X / 2.0f);
                    float nameY = Size.Y + hoverFont.Ascent * TextScale + 4.0f; // Position 4px below button (local)
                    Vector4 hoverNameColor = theme != null
                        ? (IsOnShellToolStrip(theme) ? theme.ShellToolItemColor : theme.TextColor)
                        : TextColor;
                    
                    hoverFont.DrawString(renderer, HoverName, new Vector2(nameX, nameY), TextScale, hoverNameColor);
                }
            }
        }

        /// <summary>True when this button sits on the shell toolbar strip.</summary>
        private bool IsOnShellToolStrip(UITheme theme)
        {
            if (OwnerUI == null || !OwnerUI.UsesShellChrome) return false;
            for (UIControl? p = Parent; p != null; p = p.Parent)
            {
                if (p is IToolBar tb)
                    return !tb.IsFloating && tb.DockEdge == ToolBarDockEdge.Top;
            }
            return false;
        }
    }
}
