using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.UI;
using Font = Vivid3D.Draw.Font;

namespace VirtualEditor.Mcp
{
    /// <summary>
    /// Bottom-left overlay (same look as the viewport FPS box) listing what Claude is doing through the MCP bridge:
    /// the command running now and the last few finished ones. It appears when a call starts and fades out about 20 s after the last activity.
    /// </summary>
    public static class McpActivityOverlay
    {
        private const double VisibleSeconds = 20.0;
        private const double FadeSeconds = 3.0;
        private const int MaxFinished = 5;

        /// <summary>Set while a screenshot is captured so the overlay never appears in Claude's own images.</summary>
        public static volatile bool SuppressDraw;

        public static void Install() => GameUI.OverlayHook += Draw;

        public static void Uninstall() => GameUI.OverlayHook -= Draw;

        private static void Draw(Draw2D renderer, Font? font, GameUI ui)
        {
            if (font == null || SuppressDraw) return;

            var snap = McpActivity.Snapshot(out long idleMs);
            if (snap.Count == 0) return;

            bool running = snap.Any(s => s.EndTick == 0);
            double idleS = idleMs / 1000.0;
            float alpha = 1f;
            if (!running)
            {
                if (idleS >= VisibleSeconds) return;
                if (idleS > VisibleSeconds - FadeSeconds) alpha = (float)((VisibleSeconds - idleS) / FadeSeconds);
            }

            long now = Environment.TickCount64;
            var finished = snap.Where(s => s.EndTick != 0).TakeLast(MaxFinished).ToList();
            var runningNow = snap.Where(s => s.EndTick == 0).ToList();

            var lines = new List<(string Text, Vector4 Color)>
            {
                (running ? "Claude  -  working" : "Claude  -  last commands", new Vector4(0.55f, 0.85f, 1f, 1f))
            };
            foreach (var f in finished)
            {
                var e = f.Entry;
                long ms = Math.Max(0, f.EndTick - f.StartTick);
                string dur = ms >= 1000 ? $"{ms / 1000.0:F1}s" : $"{ms}ms";
                string args = e.Args.Length > 0 ? " " + e.Args : "";
                lines.Add(((e.Ok ? "OK  " : "ERR ") + e.Tool + args + "  " + dur, e.Ok ? new Vector4(0.6f, 0.9f, 0.6f, 1f) : new Vector4(1f, 0.55f, 0.5f, 1f)));
            }

            foreach (var r in runningNow)
            {
                double secs = Math.Max(0, now - r.StartTick) / 1000.0;
                string args = r.Entry.Args.Length > 0 ? " " + r.Entry.Args : "";
                lines.Add((">>  " + r.Entry.Tool + args + "  " + secs.ToString("F1") + "s", new Vector4(1f, 0.92f, 0.35f, 1f)));
            }

            const float textScale = 2.8f * 0.4f;
            const float lineGap = 2f;
            const float padX = 8f;
            const float padY = 5f;
            const float margin = 10f;

            float lineH = font.Height * textScale;
            float contentW = 0f;
            foreach (var (text, _) in lines)
                contentW = MathF.Max(contentW, font.MeasureString(text, textScale).X);
            float boxW = contentW + padX * 2f;
            float boxH = lines.Count * lineH + (lines.Count - 1) * lineGap + padY * 2f;

            float uiH = ui.Size.Y > 1f ? ui.Size.Y : GameManager.ScreenSize.Y;
            float bottomInset = ui.StatusBar is { IsVisible: true } sb ? sb.Size.Y : 0f;
            float boxX = margin;
            float boxY = uiH - bottomInset - margin - boxH;

            renderer.DrawRect(
                new Vector2(boxX, boxY),
                new Vector2(boxW, boxH),
                new Vector4(0.20f, 0.21f, 0.25f, 0.94f * alpha),
                null,
                BlendMode.Alpha);

            float baseline = boxY + padY + font.Ascent * textScale;
            foreach (var (text, color) in lines)
            {
                font.DrawString(renderer, text, new Vector2(boxX + padX, baseline), textScale, new Vector4(color.X, color.Y, color.Z, color.W * alpha));
                baseline += lineH + lineGap;
            }
        }
    }
}
