using System;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Draw;
using Virtual3D.UI;
using Font = Virtual3D.Draw.Font;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Compact favorites-bar chip: folder icon + label side-by-side.
    /// Collapsed labels truncate; hover expands the chip into a wider panel so the full name is readable.
    /// </summary>
    public sealed class ContentFavoriteChip : UIControl
    {
        public const float ChipHeight = 26f;
        public const float LabelScale = 0.95f;

        private const float IconPx = 15f;
        private const float PadX = 7f;
        private const float Gap = 5f;
        private const float CollapsedMaxTextW = 78f;

        public string Label { get; set; } = "";
        public Tex2D? Icon { get; set; }
        public Action? OnRightClick { get; set; }

        private bool _wasHovered;
        private float _collapsedW = 64f;
        private float _expandedW = 64f;

        public ContentFavoriteChip()
        {
            CanBeEdited = false;
            Size = new Vector2(64f, ChipHeight);
        }

        public void RecalcWidths(Font? font)
        {
            font ??= GameUI.CurrentFont;
            string label = Label ?? "";
            float textFull = font != null ? font.MeasureString(label, LabelScale).X : label.Length * 8f;
            float textCollapsed = Math.Min(textFull, CollapsedMaxTextW);
            float chrome = PadX + (Icon != null ? IconPx + Gap : 0f) + PadX;
            _collapsedW = Math.Max(chrome + textCollapsed, 48f);
            _expandedW = Math.Max(chrome + textFull + 6f, _collapsedW);
            ApplyHoverWidth(force: true);
        }

        public override Vector2 GetPreferredSize() =>
            new Vector2(_isHovered ? _expandedW : _collapsedW, ChipHeight);

        public override void OnUpdate(FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (_wasHovered == _isHovered)
                return;

            _wasHovered = _isHovered;
            ApplyHoverWidth(force: true);
            if (Parent is IToolBar bar)
                bar.Relayout();
        }

        public override void OnMouseDown(MouseButton button)
        {
            if (button == MouseButton.Right && _isHovered)
            {
                OnRightClick?.Invoke();
                return;
            }

            base.OnMouseDown(button);
        }

        public override void OnRender(Draw2D renderer, Font? font)
        {
            var theme = GameUI.GetActiveTheme(OwnerUI) ?? GameUI.CurrentTheme;
            float radius = theme?.ButtonCornerRadius ?? 4f;

            // Match themed IButton chrome; glyph tint is lifted on light themes (filled ≠ stroked).
            Vector4 top = theme?.ButtonNormalTopColor ?? new Vector4(0.92f, 0.92f, 0.94f, 1f);
            Vector4 bot = theme?.ButtonNormalBottomColor ?? new Vector4(0.86f, 0.86f, 0.88f, 1f);
            Vector4 border = theme?.ButtonNormalBorderColor ?? new Vector4(0.70f, 0.70f, 0.72f, 1f);
            Vector4 iconTint = theme != null
                ? theme.GetGlyphIconTint()
                : new Vector4(0.42f, 0.44f, 0.48f, 1f);
            Vector4 textColor = theme?.ButtonTextColor ?? new Vector4(0.12f, 0.12f, 0.14f, 1f);

            if (_isHovered)
            {
                top = theme?.ButtonHoverTopColor ?? top;
                bot = theme?.ButtonHoverBottomColor ?? bot;
                border = theme?.ButtonHoverBorderColor ?? border;
            }

            // Hovered expanded panel: slightly taller visual via outline emphasis, same chip height.
            renderer.DrawRoundedRectGradientVertical(Vector2.Zero, Size, top, bot, radius, BlendMode.Alpha);
            renderer.DrawRoundedRectOutline(Vector2.Zero, Size, border, radius, _isHovered ? 1.25f : 0.85f, BlendMode.Alpha);

            float x = PadX;
            if (Icon != null)
            {
                float iy = (Size.Y - IconPx) * 0.5f;
                renderer.DrawRect(new Vector2(x, iy), new Vector2(IconPx, IconPx), iconTint, Icon, BlendMode.Alpha);
                x += IconPx + Gap;
            }

            Font? drawFont = theme?.Font ?? font ?? GameUI.CurrentFont;
            if (drawFont == null || string.IsNullOrEmpty(Label))
                return;

            float textMaxW = Math.Max(8f, Size.X - x - PadX);
            string drawText = _isHovered ? Label : TruncateCached(drawFont, Label, LabelScale, textMaxW);
            float ty = (Size.Y - drawFont.Height * LabelScale) * 0.5f + drawFont.Ascent * LabelScale;
            drawFont.DrawString(renderer, drawText, new Vector2(x, ty), LabelScale, textColor);
        }

        private void ApplyHoverWidth(bool force)
        {
            float target = _isHovered ? _expandedW : _collapsedW;
            if (force || Math.Abs(Size.X - target) > 0.5f)
                Size = new Vector2(target, ChipHeight);
        }

        // Truncation is a search over text measurements, so repeat it only when its inputs change.
        private Font? _truncFont;
        private string? _truncText;
        private float _truncScale = float.NaN;
        private float _truncWidth = float.NaN;
        private string _truncResult = "";

        private string TruncateCached(Font font, string text, float scale, float maxWidth)
        {
            if (ReferenceEquals(font, _truncFont) && string.Equals(text, _truncText, StringComparison.Ordinal)
                && scale == _truncScale && maxWidth == _truncWidth)
                return _truncResult;
            _truncFont = font;
            _truncText = text;
            _truncScale = scale;
            _truncWidth = maxWidth;
            _truncResult = Truncate(font, text, scale, maxWidth);
            return _truncResult;
        }

        private static string Truncate(Font font, string text, float scale, float maxWidth)
        {
            if (font.MeasureString(text, scale).X <= maxWidth)
                return text;

            const string ellipsis = "…";
            float ellipsisW = font.MeasureString(ellipsis, scale).X;
            if (ellipsisW >= maxWidth)
                return ellipsis;

            int lo = 0, hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (font.MeasureString(text.Substring(0, mid), scale).X + ellipsisW <= maxWidth)
                    lo = mid;
                else
                    hi = mid - 1;
            }

            return lo <= 0 ? ellipsis : text.Substring(0, lo) + ellipsis;
        }
    }
}
