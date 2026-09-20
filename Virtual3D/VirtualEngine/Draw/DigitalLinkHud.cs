using System;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public enum DigitalLinkStatus
    {
        Sync,
        Lock,
        Los,
    }

    /// <summary>
    /// Digital-link chrome: corner brackets, sparse edge bitstream, status / scan-field.
    /// Lines use Alpha/Additive streaks — DrawLine is Solid and vanishes at low alpha.
    /// </summary>
    public static class DigitalLinkHud
    {
        private static readonly Vector4 Cyan = new Vector4(0.15f, 1f, 1f, 1f);

        public static void Draw(
            Draw2D renderer,
            Font? font,
            Vector2 screenSize,
            Vector2 logoPos,
            Vector2 logoSize,
            float decode,
            float time,
            DigitalLinkStatus status,
            int logoIndex)
        {
            if (renderer == null || screenSize.X < 8f || screenSize.Y < 8f)
                return;

            float hud = Math.Clamp(0.35f + decode * 0.5f, 0.35f, 0.9f);
            var color = Cyan;
            color.W = hud;

            DrawBitstream(renderer, screenSize, time, color);
            DrawBrackets(renderer, logoPos, logoSize, color);
            DrawStatus(renderer, font, logoPos, logoSize, time, status, logoIndex, color);
        }

        private static void DrawBrackets(Draw2D renderer, Vector2 logoPos, Vector2 logoSize, Vector4 color)
        {
            float pad = Math.Clamp(Math.Min(logoSize.X, logoSize.Y) * 0.06f, 14f, 28f);
            float arm = Math.Clamp(Math.Min(logoSize.X, logoSize.Y) * 0.08f, 18f, 42f);
            float t = 3f;
            float x0 = logoPos.X - pad;
            float y0 = logoPos.Y - pad;
            float x1 = logoPos.X + logoSize.X + pad;
            float y1 = logoPos.Y + logoSize.Y + pad;

            Stroke(renderer, new Vector2(x0, y0), new Vector2(x0 + arm, y0), color, t);
            Stroke(renderer, new Vector2(x0, y0), new Vector2(x0, y0 + arm), color, t);

            Stroke(renderer, new Vector2(x1, y0), new Vector2(x1 - arm, y0), color, t);
            Stroke(renderer, new Vector2(x1, y0), new Vector2(x1, y0 + arm), color, t);

            Stroke(renderer, new Vector2(x0, y1), new Vector2(x0 + arm, y1), color, t);
            Stroke(renderer, new Vector2(x0, y1), new Vector2(x0, y1 - arm), color, t);

            Stroke(renderer, new Vector2(x1, y1), new Vector2(x1 - arm, y1), color, t);
            Stroke(renderer, new Vector2(x1, y1), new Vector2(x1, y1 - arm), color, t);
        }

        private static void DrawBitstream(Draw2D renderer, Vector2 screenSize, float time, Vector4 color)
        {
            float seed = MathF.Floor(time * 12f);
            var tick = color;
            tick.W *= 0.75f;
            DrawEdgeTicks(renderer, screenSize.X, 10f, seed, tick);
            DrawEdgeTicks(renderer, screenSize.X, screenSize.Y - 14f, seed + 19.3f, tick);
        }

        private static void DrawEdgeTicks(Draw2D renderer, float width, float y, float seed, Vector4 color)
        {
            int count = 14;
            for (int i = 0; i < count; i++)
            {
                if (Hash01(seed * 1.13f + i * 7.7f) < 0.18f)
                    continue;
                float u = Hash01(seed * 0.71f + i * 3.1f);
                float w = 10f + Hash01(seed * 2.4f + i * 5.9f) * 22f;
                float x = 28f + u * Math.Max(8f, width - 56f - w);
                renderer.DrawRect(new Vector2(x, y), new Vector2(w, 4f), color, null, BlendMode.Alpha);
            }
        }

        private static void DrawStatus(
            Draw2D renderer, Font? font,
            Vector2 logoPos, Vector2 logoSize,
            float time, DigitalLinkStatus status, int logoIndex, Vector4 color)
        {
            if (font == null)
                return;

            bool frozen = status != DigitalLinkStatus.Sync;
            int hex = frozen
                ? (0xA3F1 + logoIndex * 0x1C7) & 0xFFFF
                : (int)(Hash01(MathF.Floor(time * 18f) + logoIndex * 13.7f) * 65535f);
            string state = status switch
            {
                DigitalLinkStatus.Lock => "LOCK",
                DigitalLinkStatus.Los => "LOS",
                _ => "SYNC"
            };
            string text = $"RX 0x{hex:X4}  {state}";

            float scale = 0.7f;
            Vector2 size = font.MeasureString(text, scale);
            float x = logoPos.X + (logoSize.X - size.X) * 0.5f;
            float y = logoPos.Y + logoSize.Y + 18f + font.Ascent * scale;
            var textColor = color;
            textColor.W = Math.Clamp(color.W * 0.95f, 0.35f, 0.9f);
            font.DrawString(renderer, text, new Vector2(x, y), scale, textColor);
        }

        public static void DrawScanField(Draw2D renderer, Vector2 size, float time, float alpha)
        {
        }

        public static void DrawGroundField(Draw2D renderer, Vector2 screenSize, Vector2 panelPos, Vector2 panelSize, float time, float alpha)
        {
            if (renderer == null || screenSize.X < 32f || screenSize.Y < 32f || alpha < 0.005f)
                return;

            float cx = screenSize.X * 0.5f;
            float lip = panelSize.Y > 8f ? panelPos.Y + panelSize.Y : screenSize.Y * 0.72f;
            float top = lip - 6f;
            float bottom = Math.Max(lip + 8f, screenSize.Y - 6f);
            float vpX = cx;
            float vpY = panelSize.Y > 8f ? panelPos.Y + panelSize.Y * 0.28f : screenSize.Y * 0.55f;
            float drift = MathF.Sin(time * 0.22f) * 8f;
            float width = screenSize.X * 0.98f;

            const int vCount = 13;
            for (int i = 0; i < vCount; i++)
            {
                float u = (i / (float)(vCount - 1) - 0.5f) * 2f;
                float xBottom = cx + u * width * 0.5f + drift;
                var a = new Vector2(xBottom, bottom);
                var vp = new Vector2(vpX, vpY);
                float denom = vpY - bottom;
                if (MathF.Abs(denom) < 1e-4f)
                    denom = -1e-4f;
                float tClip = Math.Clamp((top - bottom) / denom, 0f, 1f);
                var b = Vector2.Lerp(a, vp, tClip);
                var col = Cyan;
                col.W = Math.Clamp(alpha * 0.55f, 0.04f, 0.18f);
                Stroke(renderer, a, b, col, 1.6f, BlendMode.Additive);
            }

            const int hCount = 6;
            for (int i = 1; i <= hCount; i++)
            {
                float t = i / (float)hCount;
                float y = MathHelper.Lerp(top, bottom, t * t) + MathF.Sin(time * 0.28f + i * 0.35f) * 1.2f;
                float span = MathHelper.Lerp(width * 0.72f, width, t);
                var col = Cyan;
                col.W = Math.Clamp(alpha * t * 0.7f, 0.03f, 0.16f);
                Stroke(renderer,
                    new Vector2(cx - span * 0.5f, y),
                    new Vector2(cx + span * 0.5f, y),
                    col, 1.6f, BlendMode.Additive);
            }
        }

        public static void DrawScreenChrome(
            Draw2D renderer,
            Font? font,
            Vector2 screenSize,
            float time,
            float quality,
            DigitalLinkStatus status,
            Vector2? linkAnchor = null)
        {
            if (renderer == null || screenSize.X < 8f || screenSize.Y < 8f)
                return;

            var color = Cyan;
            color.W = 0.72f;
            DrawBitstream(renderer, screenSize, time, color);
            float pad = 18f;
            DrawBrackets(renderer, new Vector2(pad, pad), screenSize - new Vector2(pad * 2f, pad * 2f), color);
            if (linkAnchor.HasValue)
                DrawLinkMeter(renderer, font, linkAnchor.Value, time, quality, status, color);
        }

        public static void DrawLinkMeter(
            Draw2D renderer, Font? font, Vector2 anchor,
            float time, float quality, DigitalLinkStatus status, Vector4? color = null)
        {
            var col = color ?? Cyan;
            col.W = Math.Max(col.W, 0.7f);
            quality = Math.Clamp(quality, 0f, 1f);
            float pulse = 0.55f + 0.45f * (0.5f + 0.5f * MathF.Sin(time * (1.2f + quality * 2.4f)));
            var pip = col;
            pip.W = Math.Clamp(pulse * (0.55f + quality * 0.45f), 0.4f, 1f);
            renderer.DrawRect(anchor, new Vector2(8f, 8f), pip, null, BlendMode.Alpha);

            if (font == null)
                return;

            string state = status switch
            {
                DigitalLinkStatus.Lock => "LOCK",
                DigitalLinkStatus.Los => "LOS",
                _ => "SYNC"
            };
            string text = $"LINK {quality:0.00}  {state}";
            float scale = 0.62f;
            var textColor = col;
            textColor.W = 0.88f;
            font.DrawString(renderer, text, new Vector2(anchor.X + 14f, anchor.Y + font.Ascent * scale - 2f), scale, textColor);
        }

        private static void Stroke(
            Draw2D renderer, Vector2 a, Vector2 b, Vector4 color, float thickness,
            BlendMode mode = BlendMode.Alpha)
        {
            renderer.DrawStreak(a, b, thickness, color, null, mode);
        }

        private static float Hash01(float x)
        {
            float s = MathF.Sin(x * 127.1f) * 43758.5453f;
            return s - MathF.Floor(s);
        }
    }
}
