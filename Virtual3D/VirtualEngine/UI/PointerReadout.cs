using System;
using System.Diagnostics;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    /// <summary>
    /// Short-lived value chip drawn beside the cursor while a number or gizmo is dragged.
    /// Callers refresh <see cref="Set"/> every frame; the chip drops shortly after they stop.
    /// </summary>
    public static class PointerReadout
    {
        private static string? _text;
        private static long _until;

        public static void Set(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            _text = text;
            _until = Stopwatch.GetTimestamp() + (long)(0.12 * Stopwatch.Frequency);
        }

        public static void Draw(Draw2D renderer, Font? font)
        {
            if (font == null || string.IsNullOrEmpty(_text))
                return;
            if (Stopwatch.GetTimestamp() > _until)
                return;

            var theme = GameUI.CurrentTheme;
            const float scale = 0.72f;
            Vector2 measure = font.MeasureString(_text, scale);
            Vector2 size = new Vector2(measure.X + 16f, MathF.Max(22f, measure.Y + 10f));
            Vector2 mouse = UiCoordinates.GetMainWindowClientMouse();
            Vector2 pos = mouse + new Vector2(16f, 18f);
            Vector2 screen = GameManager.ScreenSize;
            if (screen.X > 1f)
                pos.X = MathF.Min(pos.X, screen.X - size.X - 8f);
            if (screen.Y > 1f)
                pos.Y = MathF.Min(pos.Y, screen.Y - size.Y - 8f);

            Vector4 bg = theme.TooltipBgColor;
            bg.W = 0.96f;
            renderer.DrawRoundedRect(pos, size, bg, 6f);
            renderer.DrawRoundedRectOutline(pos, size, theme.TooltipBorderColor, 6f, 1f);
            float ty = pos.Y + (size.Y - font.Height * scale) * 0.5f + font.Ascent * scale;
            font.DrawString(renderer, _text, new Vector2(pos.X + 8f, ty), scale, theme.TooltipTextColor);
        }
    }
}
