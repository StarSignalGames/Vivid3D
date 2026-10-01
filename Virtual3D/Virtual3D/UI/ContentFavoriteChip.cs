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

            Vector4 top = theme?.IconButtonBgTopColor ?? new Vector4(0.22f, 0.28f, 0.38f, 1f);
            Vector4 bot = theme?.IconButtonBgBottomColor ?? new Vector4(0.14f, 0.18f, 0.26f, 1f);
            Vector4 border = theme?.IconButtonBorderColor ?? new Vector4(0.35f, 0.55f, 0.95f, 0.85f);
            Vector4 iconTint = theme?.IconButtonIconColor ?? Vector4.One;
            Vector4 textColor = theme?.ButtonTextColor ?? Vector4.One;

            if (_isHovered)
            {
                top = theme?.IconButtonHoverBgTopColor ?? top;
                bot = theme?.IconButtonHoverBgBottomColor ?? bot;
                border = theme?.IconButtonHoverBorderColor ?? border;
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
            string drawText = _isHovered ? Label : Truncate(drawFont, Label, LabelScale, textMaxW);
            float ty = (Size.Y - drawFont.Height * LabelScale) * 0.5f + drawFont.Ascent * LabelScale;
            drawFont.DrawString(renderer, drawText, new Vector2(x, ty), LabelScale, textColor);
        }

        private void ApplyHoverWidth(bool force)
        {
            float target = _isHovered ? _expandedW : _collapsedW;
            if (force || Math.Abs(Size.X - target) > 0.5f)
                Size = new Vector2(target, ChipHeight);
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
