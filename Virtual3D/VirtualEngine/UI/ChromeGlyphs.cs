using OpenTK.Mathematics;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    /// <summary>
    /// Vector chrome marks (close, etc.). Drawn as geometry so they stay sharp at tab/title size
    /// and never read as a typed "x".
    /// </summary>
    public static class ChromeGlyphs
    {
        /// <summary>Geometric xmark: two equal diagonals, slightly inset, even stroke.</summary>
        public static void DrawCloseMark(Draw2D renderer, Vector2 center, float size, Vector4 color, float thickness = 1.55f)
        {
            float h = size * 0.28f;
            renderer.DrawLine(center + new Vector2(-h, -h), center + new Vector2(h, h), color, thickness);
            renderer.DrawLine(center + new Vector2(h, -h), center + new Vector2(-h, h), color, thickness);
        }

        /// <summary>
        /// Tab close: a small red rounded rectangle inside a larger hit box.
        /// <paramref name="vis"/> fades the mark in; <paramref name="hoverT"/> brightens it.
        /// </summary>
        public static void DrawTabCloseRect(Draw2D renderer, Vector2 hitPos, float hitSize, float vis, float hoverT, bool isLight)
        {
            if (vis < 0.02f)
                return;

            const float visW = 8f;
            const float visH = 6f;
            const float radius = 1.5f;
            Vector2 p = hitPos + new Vector2((hitSize - visW) * 0.5f, (hitSize - visH) * 0.5f);
            Vector2 s = new Vector2(visW, visH);

            Vector4 idle = isLight
                ? new Vector4(0.78f, 0.22f, 0.20f, 0.90f)
                : new Vector4(0.80f, 0.24f, 0.22f, 0.92f);
            Vector4 hot = new Vector4(0.92f, 0.16f, 0.14f, 1f);
            Vector4 fill = Vector4.Lerp(idle, hot, Math.Clamp(hoverT, 0f, 1f));
            fill.W *= vis;
            renderer.DrawRoundedRect(p, s, fill, radius);
        }

        /// <summary>Small downward chevron for selectors (t=0 points right, t=1 points down).</summary>
        public static void DrawChevron(Draw2D renderer, Vector2 center, float t, Vector4 color, float scale = 1f)
        {
            float a = t * MathF.PI * 0.5f;
            float cos = MathF.Cos(a), sin = MathF.Sin(a);
            Vector2 Rot(Vector2 v) => center + new Vector2(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos) * scale;
            Vector2 p0 = Rot(new Vector2(-1.8f, -3.8f));
            Vector2 p1 = Rot(new Vector2(2.2f, 0f));
            Vector2 p2 = Rot(new Vector2(-1.8f, 3.8f));
            renderer.DrawLine(p0, p1, color, 1.5f);
            renderer.DrawLine(p1, p2, color, 1.5f);
        }
    }
}
