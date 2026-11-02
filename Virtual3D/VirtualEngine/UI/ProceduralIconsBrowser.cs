using System;
using System.Collections.Generic;
using System.IO;
using Virtual3D.Draw;

namespace Virtual3D.UI
{
    // High-resolution (128x128), anti-aliased content-browser icons.
    // All shapes are rendered with signed-distance-field coverage so edges stay
    // smooth when the texture is scaled down inside the grid.
    public static partial class ProceduralIcons
    {
        private readonly struct Col
        {
            public readonly float R, G, B;
            public Col(float r, float g, float b) { R = r; G = g; B = b; }
            public static Col Lerp(Col a, Col b, float t) =>
                new Col(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);
        }

        // --- low level compositing -------------------------------------------------

        private static void Blend128(byte[] data, int x, int y, float r, float g, float b, float a)
        {
            if (x < 0 || x >= 128 || y < 0 || y >= 128 || a <= 0f) return;
            if (a > 1f) a = 1f;
            int i = (y * 128 + x) * 4;
            float da = data[i + 3] / 255f;
            float outA = a + da * (1f - a);
            if (outA <= 0f) return;
            float inv = 1f / outA;
            data[i]     = (byte)Math.Clamp((r * a + data[i]     * da * (1f - a)) * inv, 0f, 255f);
            data[i + 1] = (byte)Math.Clamp((g * a + data[i + 1] * da * (1f - a)) * inv, 0f, 255f);
            data[i + 2] = (byte)Math.Clamp((b * a + data[i + 2] * da * (1f - a)) * inv, 0f, 255f);
            data[i + 3] = (byte)Math.Clamp(outA * 255f, 0f, 255f);
        }

        private static float SdRoundBox(float px, float py, float cx, float cy, float hw, float hh, float radius)
        {
            float qx = Math.Abs(px - cx) - (hw - radius);
            float qy = Math.Abs(py - cy) - (hh - radius);
            float ox = Math.Max(qx, 0f), oy = Math.Max(qy, 0f);
            float outside = MathF.Sqrt(ox * ox + oy * oy);
            float inside = Math.Min(Math.Max(qx, qy), 0f);
            return outside + inside - radius;
        }

        private static float SegDist(float px, float py, float ax, float ay, float bx, float by)
        {
            float vx = bx - ax, vy = by - ay;
            float wx = px - ax, wy = py - ay;
            float t = (wx * vx + wy * vy) / (vx * vx + vy * vy + 1e-5f);
            t = Math.Clamp(t, 0f, 1f);
            float dx = px - (ax + t * vx), dy = py - (ay + t * vy);
            return MathF.Sqrt(dx * dx + dy * dy);
        }

        // --- filled primitives -----------------------------------------------------

        private static void FillRoundRectV(byte[] data, float x, float y, float w, float h, float radius, Col top, Col bot, float alpha = 1f)
        {
            float cx = x + w / 2f, cy = y + h / 2f, hw = w / 2f, hh = h / 2f;
            int x0 = Math.Max(0, (int)MathF.Floor(x - 1)), x1 = Math.Min(127, (int)MathF.Ceiling(x + w + 1));
            int y0 = Math.Max(0, (int)MathF.Floor(y - 1)), y1 = Math.Min(127, (int)MathF.Ceiling(y + h + 1));
            for (int py = y0; py <= y1; py++)
                for (int px = x0; px <= x1; px++)
                {
                    float sd = SdRoundBox(px + 0.5f, py + 0.5f, cx, cy, hw, hh, radius);
                    float cov = Math.Clamp(0.5f - sd, 0f, 1f);
                    if (cov <= 0f) continue;
                    float t = h <= 1f ? 0f : Math.Clamp(((py + 0.5f) - y) / h, 0f, 1f);
                    Col c = Col.Lerp(top, bot, t);
                    Blend128(data, px, py, c.R, c.G, c.B, cov * alpha);
                }
        }

        private static void StrokeRoundRect(byte[] data, float x, float y, float w, float h, float radius, float thickness, Col c, float alpha = 1f)
        {
            float cx = x + w / 2f, cy = y + h / 2f, hw = w / 2f, hh = h / 2f;
            int x0 = Math.Max(0, (int)MathF.Floor(x - 2)), x1 = Math.Min(127, (int)MathF.Ceiling(x + w + 2));
            int y0 = Math.Max(0, (int)MathF.Floor(y - 2)), y1 = Math.Min(127, (int)MathF.Ceiling(y + h + 2));
            for (int py = y0; py <= y1; py++)
                for (int px = x0; px <= x1; px++)
                {
                    float sd = SdRoundBox(px + 0.5f, py + 0.5f, cx, cy, hw, hh, radius);
                    float d = Math.Abs(sd) - thickness / 2f;
                    float cov = Math.Clamp(0.5f - d, 0f, 1f);
                    if (cov <= 0f) continue;
                    Blend128(data, px, py, c.R, c.G, c.B, cov * alpha);
                }
        }

        private static void FillCircle(byte[] data, float cx, float cy, float radius, Col inner, Col outer, float alpha = 1f)
        {
            int x0 = Math.Max(0, (int)(cx - radius - 1)), x1 = Math.Min(127, (int)(cx + radius + 1));
            int y0 = Math.Max(0, (int)(cy - radius - 1)), y1 = Math.Min(127, (int)(cy + radius + 1));
            for (int py = y0; py <= y1; py++)
                for (int px = x0; px <= x1; px++)
                {
                    float dx = px + 0.5f - cx, dy = py + 0.5f - cy;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    float cov = Math.Clamp(0.5f - (dist - radius), 0f, 1f);
                    if (cov <= 0f) continue;
                    float t = radius <= 0f ? 0f : Math.Clamp(dist / radius, 0f, 1f);
                    Col c = Col.Lerp(inner, outer, t);
                    Blend128(data, px, py, c.R, c.G, c.B, cov * alpha);
                }
        }

        private static void Glow(byte[] data, float cx, float cy, float radius, Col c, float strength)
        {
            int x0 = Math.Max(0, (int)(cx - radius - 1)), x1 = Math.Min(127, (int)(cx + radius + 1));
            int y0 = Math.Max(0, (int)(cy - radius - 1)), y1 = Math.Min(127, (int)(cy + radius + 1));
            for (int py = y0; py <= y1; py++)
                for (int px = x0; px <= x1; px++)
                {
                    float dx = px + 0.5f - cx, dy = py + 0.5f - cy;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    if (dist >= radius) continue;
                    float f = 1f - dist / radius;
                    Blend128(data, px, py, c.R, c.G, c.B, f * f * strength);
                }
        }

        private static void DrawThickLine(byte[] data, float ax, float ay, float bx, float by, float thickness, Col c, float alpha = 1f)
        {
            int x0 = Math.Max(0, (int)(Math.Min(ax, bx) - thickness - 1));
            int x1 = Math.Min(127, (int)(Math.Max(ax, bx) + thickness + 1));
            int y0 = Math.Max(0, (int)(Math.Min(ay, by) - thickness - 1));
            int y1 = Math.Min(127, (int)(Math.Max(ay, by) + thickness + 1));
            for (int py = y0; py <= y1; py++)
                for (int px = x0; px <= x1; px++)
                {
                    float d = SegDist(px + 0.5f, py + 0.5f, ax, ay, bx, by) - thickness / 2f;
                    float cov = Math.Clamp(0.5f - d, 0f, 1f);
                    if (cov <= 0f) continue;
                    Blend128(data, px, py, c.R, c.G, c.B, cov * alpha);
                }
        }

        private static float TriSign(float px, float py, float ax, float ay, float bx, float by) =>
            (px - bx) * (ay - by) - (ax - bx) * (py - by);

        private static bool PointInTri(float px, float py, float x0, float y0, float x1, float y1, float x2, float y2)
        {
            float d1 = TriSign(px, py, x0, y0, x1, y1);
            float d2 = TriSign(px, py, x1, y1, x2, y2);
            float d3 = TriSign(px, py, x2, y2, x0, y0);
            bool hasNeg = d1 < 0 || d2 < 0 || d3 < 0;
            bool hasPos = d1 > 0 || d2 > 0 || d3 > 0;
            return !(hasNeg && hasPos);
        }

        private static float TriCoverage(int px, int py, float x0, float y0, float x1, float y1, float x2, float y2)
        {
            int hit = 0;
            for (int sy = 0; sy < 3; sy++)
                for (int sx = 0; sx < 3; sx++)
                {
                    float fx = px + (sx + 0.5f) / 3f;
                    float fy = py + (sy + 0.5f) / 3f;
                    if (PointInTri(fx, fy, x0, y0, x1, y1, x2, y2)) hit++;
                }
            return hit / 9f;
        }

        private static void FillTriangle(byte[] data, float x0, float y0, float x1, float y1, float x2, float y2, Col top, Col bot, float alpha = 1f)
        {
            float minX = Math.Min(x0, Math.Min(x1, x2)), maxX = Math.Max(x0, Math.Max(x1, x2));
            float minY = Math.Min(y0, Math.Min(y1, y2)), maxY = Math.Max(y0, Math.Max(y1, y2));
            int ix0 = Math.Max(0, (int)minX - 1), ix1 = Math.Min(127, (int)maxX + 1);
            int iy0 = Math.Max(0, (int)minY - 1), iy1 = Math.Min(127, (int)maxY + 1);
            float span = Math.Max(1f, maxY - minY);
            for (int py = iy0; py <= iy1; py++)
                for (int px = ix0; px <= ix1; px++)
                {
                    float cov = TriCoverage(px, py, x0, y0, x1, y1, x2, y2);
                    if (cov <= 0f) continue;
                    float t = Math.Clamp((py + 0.5f - minY) / span, 0f, 1f);
                    Col c = Col.Lerp(top, bot, t);
                    Blend128(data, px, py, c.R, c.G, c.B, cov * alpha);
                }
        }

        private static void EraseTriangle(byte[] data, float x0, float y0, float x1, float y1, float x2, float y2)
        {
            float minX = Math.Min(x0, Math.Min(x1, x2)), maxX = Math.Max(x0, Math.Max(x1, x2));
            float minY = Math.Min(y0, Math.Min(y1, y2)), maxY = Math.Max(y0, Math.Max(y1, y2));
            int ix0 = Math.Max(0, (int)minX - 1), ix1 = Math.Min(127, (int)maxX + 1);
            int iy0 = Math.Max(0, (int)minY - 1), iy1 = Math.Min(127, (int)maxY + 1);
            for (int py = iy0; py <= iy1; py++)
                for (int px = ix0; px <= ix1; px++)
                {
                    float cov = TriCoverage(px, py, x0, y0, x1, y1, x2, y2);
                    if (cov <= 0f) continue;
                    int i = (py * 128 + px) * 4;
                    data[i + 3] = (byte)(data[i + 3] * (1f - cov));
                }
        }

        private static void FillQuad(byte[] data, float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3, Col c)
        {
            FillTriangle(data, x0, y0, x1, y1, x2, y2, c, c);
            FillTriangle(data, x0, y0, x2, y2, x3, y3, c, c);
        }

        // Ear-clipping fill for arbitrary (possibly concave) simple polygons.
        private static void FillPolygon(byte[] data, float[] xs, float[] ys, Col top, Col bot, float alpha = 1f)
        {
            int n = xs.Length;
            if (n < 3) return;
            var idx = new System.Collections.Generic.List<int>();
            float area = 0f;
            for (int i = 0; i < n; i++)
            {
                idx.Add(i);
                int j = (i + 1) % n;
                area += xs[i] * ys[j] - xs[j] * ys[i];
            }
            bool ccw = area > 0f;
            int guard = 0;
            while (idx.Count > 3 && guard++ < 500)
            {
                bool clipped = false;
                int m = idx.Count;
                for (int i = 0; i < m; i++)
                {
                    int a = idx[(i - 1 + m) % m], b = idx[i], c = idx[(i + 1) % m];
                    float cross = (xs[b] - xs[a]) * (ys[c] - ys[a]) - (ys[b] - ys[a]) * (xs[c] - xs[a]);
                    bool convex = ccw ? cross > 0f : cross < 0f;
                    if (!convex) continue;
                    bool hasInside = false;
                    for (int k = 0; k < m; k++)
                    {
                        int p = idx[k];
                        if (p == a || p == b || p == c) continue;
                        if (PointInTri(xs[p], ys[p], xs[a], ys[a], xs[b], ys[b], xs[c], ys[c])) { hasInside = true; break; }
                    }
                    if (hasInside) continue;
                    FillTriangle(data, xs[a], ys[a], xs[b], ys[b], xs[c], ys[c], top, bot, alpha);
                    idx.RemoveAt(i);
                    clipped = true;
                    break;
                }
                if (!clipped) break;
            }
            if (idx.Count == 3)
                FillTriangle(data, xs[idx[0]], ys[idx[0]], xs[idx[1]], ys[idx[1]], xs[idx[2]], ys[idx[2]], top, bot, alpha);
        }

        private static void TopHighlight(byte[] data, float x, float y, float w, float radius)
        {
            DrawThickLine(data, x + radius, y + 1.5f, x + w - radius, y + 1.5f, 2f, new Col(255, 255, 255), 0.22f);
        }

        // --- icons -----------------------------------------------------------------

        private static void PunchThickLine(byte[] data, float ax, float ay, float bx, float by, float thickness)
        {
            int x0 = Math.Max(0, (int)(Math.Min(ax, bx) - thickness - 1));
            int x1 = Math.Min(127, (int)(Math.Max(ax, bx) + thickness + 1));
            int y0 = Math.Max(0, (int)(Math.Min(ay, by) - thickness - 1));
            int y1 = Math.Min(127, (int)(Math.Max(ay, by) + thickness + 1));
            for (int py = y0; py <= y1; py++)
            {
                for (int px = x0; px <= x1; px++)
                {
                    float d = SegDist(px + 0.5f, py + 0.5f, ax, ay, bx, by) - thickness / 2f;
                    float cov = Math.Clamp(0.5f - d, 0f, 1f);
                    if (cov <= 0f) continue;
                    int i = (py * 128 + px) * 4;
                    data[i + 3] = (byte)Math.Clamp(data[i + 3] * (1f - cov), 0f, 255f);
                }
            }
        }

        private static Tex2D CreateFolderIcon32() => BuildFolder(false);

        /// <summary>
        /// White folder silhouette (no arrow) for favorite chips / tinted chrome.
        /// Pair with <see cref="UITheme.ButtonIconColor"/> or IconButtonIconColor.
        /// </summary>
        private static Tex2D CreateFolderGlyphIcon32()
        {
            return CreateIcon128(data =>
            {
                Col w = new Col(255, 255, 255);
                FillRoundRectV(data, 15, 30, 54, 22, 8, w, w, 0.88f);
                FillRoundRectV(data, 11, 38, 106, 76, 12, w, w, 0.95f);
                FillRoundRectV(data, 11, 54, 106, 60, 12, w, w);
            });
        }

        /// <summary>
        /// White silhouette folder+back-arrow so <see cref="IButton"/> theme icon tint
        /// (ButtonIconColor / IconButtonIconColor) works on light and dark themes.
        /// </summary>
        private static Tex2D CreateFolderBackIcon32()
        {
            return CreateIcon128(data =>
            {
                Col w = new Col(255, 255, 255);
                FillRoundRectV(data, 15, 30, 54, 22, 8, w, w, 0.88f);
                FillRoundRectV(data, 11, 38, 106, 76, 12, w, w, 0.95f);
                FillRoundRectV(data, 11, 54, 106, 60, 12, w, w);
                // Punch arrow so the tinted color reads as a cut-out glyph.
                PunchThickLine(data, 82, 84, 46, 84, 9f);
                PunchThickLine(data, 66, 68, 44, 84, 9f);
                PunchThickLine(data, 66, 100, 44, 84, 9f);
            });
        }

        private static Tex2D CreateFolderContentBackIcon32()
        {
            return CreateIcon128(data =>
            {
                Col tabTop = new Col(86, 104, 138);
                Col tabBot = new Col(56, 70, 98);
                Col bodyTop = new Col(72, 88, 118);
                Col bodyBot = new Col(42, 52, 74);

                FillRoundRectV(data, 15, 30, 54, 22, 8, tabTop, tabBot);
                FillRoundRectV(data, 11, 38, 106, 76, 12, bodyTop, bodyBot);
                StrokeRoundRect(data, 11, 38, 106, 76, 12, 2f, new Col(18, 24, 36), 0.9f);
                // Pocket interior (top-right opening above the front flap)
                FillRoundRectV(data, 48, 42, 62, 18, 6, new Col(34, 42, 60), new Col(18, 22, 34), 0.85f);
                FillRoundRectV(data, 52, 46, 54, 12, 4, new Col(22, 28, 42), new Col(12, 16, 26), 0.55f);
            });
        }

        private static Tex2D CreateFolderContentFrontIcon32()
        {
            return CreateIcon128(data =>
            {
                Col frontTop = new Col(96, 116, 150);
                Col frontBot = new Col(44, 56, 82);

                FillRoundRectV(data, 11, 54, 106, 60, 12, frontTop, frontBot);
                StrokeRoundRect(data, 11, 54, 106, 60, 12, 1.5f, new Col(200, 220, 255), 0.16f);
                TopHighlight(data, 11, 54, 106, 12);
            });
        }

        private static Tex2D BuildFolder(bool back)
        {
            return CreateIcon128(data =>
            {
                // Cool dark blue/gray gradient — sleek and professional (content grid / non-tinted uses)
                Col tabTop = back ? new Col(64, 78, 104) : new Col(86, 104, 138);
                Col tabBot = back ? new Col(42, 52, 74) : new Col(56, 70, 98);
                Col bodyTop = back ? new Col(56, 68, 92) : new Col(72, 88, 118);
                Col bodyBot = back ? new Col(32, 40, 58) : new Col(42, 52, 74);
                Col frontTop = back ? new Col(72, 88, 116) : new Col(96, 116, 150);
                Col frontBot = back ? new Col(34, 42, 60) : new Col(44, 56, 82);

                // Squareish body, widened by 15px: 107 x 76
                FillRoundRectV(data, 15, 30, 54, 22, 8, tabTop, tabBot);            // tab
                FillRoundRectV(data, 11, 38, 106, 76, 12, bodyTop, bodyBot);        // back plate
                FillRoundRectV(data, 11, 54, 106, 60, 12, frontTop, frontBot);      // front flap
                StrokeRoundRect(data, 11, 38, 106, 76, 12, 2f, new Col(18, 24, 36), 0.9f);
                StrokeRoundRect(data, 11, 54, 106, 60, 12, 1.5f, new Col(200, 220, 255), 0.16f);
                TopHighlight(data, 11, 54, 106, 12);

                if (back)
                {
                    // back navigation arrow
                    Col arrow = new Col(214, 228, 250);
                    DrawThickLine(data, 80, 84, 50, 84, 7f, arrow);
                    DrawThickLine(data, 63, 70, 48, 84, 7f, arrow);
                    DrawThickLine(data, 63, 98, 48, 84, 7f, arrow);
                }
            });
        }

        private static void DrawSheet(byte[] data, float x, float y, float w, float h, float fold, Col top, Col bot, Col edge)
        {
            float r = 8f;
            FillRoundRectV(data, x, y, w, h, r, top, bot);
            // dog-ear: erase the corner, draw the folded flap
            float fx = x + w - fold, fy = y;
            EraseTriangle(data, fx, fy - 1, x + w + 1, fy - 1, x + w + 1, fy + fold);
            FillTriangle(data, fx, fy, x + w, fy + fold, fx, fy + fold,
                Col.Lerp(top, new Col(255, 255, 255), 0.18f), Col.Lerp(bot, new Col(0, 0, 0), 0.12f));
            DrawThickLine(data, fx, fy, fx, fy + fold, 1.4f, edge, 0.8f);
            DrawThickLine(data, fx, fy + fold, x + w, fy + fold, 1.4f, edge, 0.8f);
            StrokeRoundRect(data, x, y, w, h, r, 2f, edge, 0.55f);
            TopHighlight(data, x, y, w, r);
        }

        private static Tex2D CreateScriptIcon32()
        {
            return CreateIcon128(data =>
            {
                Col paperTop = new Col(245, 247, 252);
                Col paperBot = new Col(214, 220, 234);
                DrawSheet(data, 28, 14, 72, 100, 22, paperTop, paperBot, new Col(150, 158, 178));

                // </>  code glyph in accent purple
                Col code = new Col(120, 92, 240);
                Col code2 = new Col(150, 120, 250);
                DrawThickLine(data, 56, 52, 42, 66, 6f, code);
                DrawThickLine(data, 42, 66, 56, 80, 6f, code);
                DrawThickLine(data, 72, 52, 86, 66, 6f, code2);
                DrawThickLine(data, 86, 66, 72, 80, 6f, code2);
                DrawThickLine(data, 68, 48, 60, 84, 5f, new Col(190, 120, 230), 0.9f);
            });
        }

        /// <summary>ResonanceLang .rl — sheet + teal wave (not C# &lt;/&gt;).</summary>
        private static Tex2D CreateResonanceScriptIcon32()
        {
            return CreateIcon128(data =>
            {
                Col paperTop = new Col(236, 250, 248);
                Col paperBot = new Col(190, 228, 222);
                DrawSheet(data, 28, 14, 72, 100, 22, paperTop, paperBot, new Col(90, 150, 145));

                Col wave = new Col(32, 180, 168);
                Col wave2 = new Col(80, 220, 200);
                // smooth-ish polyline wave across the page
                DrawThickLine(data, 40, 70, 52, 52, 5.5f, wave);
                DrawThickLine(data, 52, 52, 64, 70, 5.5f, wave2);
                DrawThickLine(data, 64, 70, 76, 52, 5.5f, wave);
                DrawThickLine(data, 76, 52, 88, 70, 5.5f, wave2);
                // secondary softer crest
                DrawThickLine(data, 44, 78, 56, 62, 3.5f, wave2, 0.55f);
                DrawThickLine(data, 56, 62, 68, 78, 3.5f, wave, 0.55f);
                DrawThickLine(data, 68, 78, 80, 62, 3.5f, wave2, 0.55f);
            });
        }

        private static Tex2D CreateImageIcon32()
        {
            return CreateIcon128(data =>
            {
                // photo frame
                FillRoundRectV(data, 16, 26, 96, 76, 10, new Col(238, 242, 248), new Col(214, 220, 230));
                // sky
                FillRoundRectV(data, 22, 32, 84, 64, 6, new Col(96, 176, 250), new Col(168, 214, 255));
                // sun
                Glow(data, 84, 50, 18, new Col(255, 230, 140), 0.55f);
                FillCircle(data, 84, 50, 9, new Col(255, 244, 190), new Col(255, 214, 96));
                // mountains
                FillTriangle(data, 28, 96, 56, 56, 84, 96, new Col(74, 188, 150), new Col(40, 140, 116));
                FillTriangle(data, 60, 96, 86, 64, 106, 96, new Col(56, 168, 140), new Col(32, 120, 100));
                StrokeRoundRect(data, 16, 26, 96, 76, 10, 2f, new Col(255, 255, 255), 0.6f);
                StrokeRoundRect(data, 16, 26, 96, 76, 10, 1.2f, new Col(150, 160, 175), 0.5f);
            });
        }

        /// <summary>HDR skybox: isometric cube with equirect sky + sun baked onto the faces.</summary>
        private static Tex2D CreateHdrIcon32()
        {
            return CreateIcon128(data =>
            {
                // Soft backdrop
                FillRoundRectV(data, 10, 10, 108, 108, 18, new Col(28, 32, 48), new Col(18, 20, 32));

                // Isometric cube vertices (center ~64,68)
                float topX = 64, topY = 28;
                float midLX = 28, midLY = 52;
                float midRX = 100, midRY = 52;
                float midCX = 64, midCY = 76;
                float botLX = 28, botLY = 100;
                float botRX = 100, botRY = 100;
                float botCX = 64, botCY = 124;

                // Top face — bright sky
                FillTriangle(data, topX, topY, midLX, midLY, midCX, midCY, new Col(120, 190, 255), new Col(70, 140, 230));
                FillTriangle(data, topX, topY, midRX, midRY, midCX, midCY, new Col(150, 210, 255), new Col(90, 160, 240));

                // Left face — horizon / warm ground
                FillTriangle(data, midLX, midLY, midCX, midCY, botCX, botCY - 24, new Col(255, 170, 90), new Col(180, 90, 50));
                FillTriangle(data, midLX, midLY, botLX, botLY, botCX, botCY - 24, new Col(210, 120, 60), new Col(140, 70, 40));

                // Right face — cooler sky side
                FillTriangle(data, midRX, midRY, midCX, midCY, botCX, botCY - 24, new Col(80, 150, 230), new Col(40, 90, 180));
                FillTriangle(data, midRX, midRY, botRX, botRY, botCX, botCY - 24, new Col(60, 120, 210), new Col(30, 70, 150));

                // Sun glow on top-right of cube
                Glow(data, 86, 44, 22, new Col(255, 230, 140), 0.65f);
                FillCircle(data, 86, 44, 8, new Col(255, 250, 210), new Col(255, 200, 80));

                // Edge highlights
                Col edge = new Col(255, 255, 255);
                DrawThickLine(data, topX, topY, midLX, midLY, 1.6f, edge, 0.55f);
                DrawThickLine(data, topX, topY, midRX, midRY, 1.6f, edge, 0.55f);
                DrawThickLine(data, midLX, midLY, midCX, midCY, 1.4f, edge, 0.35f);
                DrawThickLine(data, midRX, midRY, midCX, midCY, 1.4f, edge, 0.35f);
                DrawThickLine(data, midCX, midCY, botCX, botCY - 24, 1.4f, edge, 0.3f);

                // Small "HDR" badge bar
                FillRoundRectV(data, 40, 104, 48, 14, 4, new Col(255, 150, 60), new Col(220, 100, 30));
            });
        }

        private static Tex2D CreateModelIcon32()
        {
            return CreateIcon128(data =>
            {
                // Faceted low-poly icosphere — a proper "3D mesh" symbol, shaded by a light.
                double phi = (1 + Math.Sqrt(5)) / 2;
                double[][] v =
                {
                    new[]{-1, phi, 0.0}, new[]{1, phi, 0.0}, new[]{-1, -phi, 0.0}, new[]{1, -phi, 0.0},
                    new[]{0.0, -1, phi}, new[]{0.0, 1, phi}, new[]{0.0, -1, -phi}, new[]{0.0, 1, -phi},
                    new[]{phi, 0.0, -1}, new[]{phi, 0.0, 1}, new[]{-phi, 0.0, -1}, new[]{-phi, 0.0, 1}
                };
                int[][] faces =
                {
                    new[]{0,11,5}, new[]{0,5,1}, new[]{0,1,7}, new[]{0,7,10}, new[]{0,10,11},
                    new[]{1,5,9}, new[]{5,11,4}, new[]{11,10,2}, new[]{10,7,6}, new[]{7,1,8},
                    new[]{3,9,4}, new[]{3,4,2}, new[]{3,2,6}, new[]{3,6,8}, new[]{3,8,9},
                    new[]{4,9,5}, new[]{2,4,11}, new[]{6,2,10}, new[]{8,6,7}, new[]{9,8,1}
                };

                double ax = -0.5, ay = 0.62;
                double[][] r = new double[12][];
                for (int i = 0; i < 12; i++)
                {
                    double x = v[i][0], y = v[i][1], z = v[i][2];
                    double len = Math.Sqrt(x * x + y * y + z * z);
                    x /= len; y /= len; z /= len;
                    double x1 = x * Math.Cos(ay) + z * Math.Sin(ay);
                    double z1 = -x * Math.Sin(ay) + z * Math.Cos(ay);
                    double y2 = y * Math.Cos(ax) - z1 * Math.Sin(ax);
                    double z2 = y * Math.Sin(ax) + z1 * Math.Cos(ax);
                    r[i] = new[] { x1, y2, z2 };
                }

                double scale = 48, cx = 64, cy = 64;
                double ll = Math.Sqrt(0.45 * 0.45 + 0.55 * 0.55 + 0.7 * 0.7);
                double Lx = -0.45 / ll, Ly = 0.55 / ll, Lz = 0.7 / ll;
                Col baseCol = new Col(104, 162, 240);

                Glow(data, 64, 66, 50, new Col(60, 110, 210), 0.22f);

                foreach (var fc in faces)
                {
                    double[] a = r[fc[0]], b = r[fc[1]], c = r[fc[2]];
                    double ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2];
                    double wx = c[0] - a[0], wy = c[1] - a[1], wz = c[2] - a[2];
                    double nx = uy * wz - uz * wy, ny = uz * wx - ux * wz, nz = ux * wy - uy * wx;
                    double nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                    nx /= nl; ny /= nl; nz /= nl;
                    if (nz <= 0) continue; // cull back faces (camera looks down +z)

                    double diff = Math.Max(0, nx * Lx + ny * Ly + nz * Lz);
                    double sh = 0.38 + 0.62 * diff;
                    Col col = new Col((float)(baseCol.R * sh), (float)(baseCol.G * sh), (float)(baseCol.B * sh));

                    float sx0 = (float)(cx + a[0] * scale), sy0 = (float)(cy - a[1] * scale);
                    float sx1 = (float)(cx + b[0] * scale), sy1 = (float)(cy - b[1] * scale);
                    float sx2 = (float)(cx + c[0] * scale), sy2 = (float)(cy - c[1] * scale);
                    FillTriangle(data, sx0, sy0, sx1, sy1, sx2, sy2, col, col);

                    Col ec = new Col(180, 214, 255);
                    DrawThickLine(data, sx0, sy0, sx1, sy1, 1.2f, ec, 0.4f);
                    DrawThickLine(data, sx1, sy1, sx2, sy2, 1.2f, ec, 0.4f);
                    DrawThickLine(data, sx2, sy2, sx0, sy0, 1.2f, ec, 0.4f);
                }
            });
        }

        private static Tex2D CreateImageIconOverlay32()
        {
            return CreateIcon128(data =>
            {
                FillRoundRectV(data, 40, 40, 80, 80, 16, new Col(255, 224, 110), new Col(232, 170, 40));
                StrokeRoundRect(data, 40, 40, 80, 80, 16, 3f, new Col(255, 248, 214), 0.85f);
                FillCircle(data, 66, 66, 9, new Col(255, 250, 220), new Col(255, 220, 120));
                FillTriangle(data, 48, 116, 78, 78, 112, 116, new Col(255, 255, 255), new Col(230, 200, 150));
            });
        }

        private static Tex2D CreateAudioIcon32()
        {
            return CreateIcon128(data =>
            {
                Col stem = new Col(64, 206, 156);
                Col note = new Col(48, 188, 140);
                Col noteHi = new Col(120, 235, 190);
                // beam
                FillRoundRectV(data, 52, 24, 44, 12, 5f, new Col(96, 224, 174), new Col(56, 196, 146));
                // stems
                DrawThickLine(data, 56, 28, 56, 86, 7f, stem);
                DrawThickLine(data, 92, 28, 92, 78, 7f, stem);
                // note heads
                FillCircle(data, 46, 88, 14, noteHi, note);
                FillCircle(data, 82, 80, 14, noteHi, note);
                Glow(data, 46, 88, 16, new Col(120, 235, 190), 0.25f);
                Glow(data, 82, 80, 16, new Col(120, 235, 190), 0.25f);
            });
        }

        private static Tex2D CreateNodeIcon32()
        {
            return CreateIcon128(data =>
            {
                Col ring = new Col(200, 210, 220);
                Col fill = new Col(110, 120, 135);
                Col core = new Col(240, 245, 250);
                Glow(data, 64, 64, 42, new Col(160, 180, 210), 0.28f);
                FillCircle(data, 64, 64, 34, fill, ring, 0.55f);
                // ring via thick outline circle approximation
                for (float a = 0; a < MathF.PI * 2f; a += 0.04f)
                {
                    float x = 64 + MathF.Cos(a) * 31f;
                    float y = 64 + MathF.Sin(a) * 31f;
                    FillCircle(data, x, y, 2.2f, ring, ring);
                }
                FillCircle(data, 64, 64, 8, core, ring);
            });
        }

        private static Tex2D CreateLightIcon32()
        {
            return CreateIcon128(data =>
            {
                Col bulb = new Col(255, 230, 120);
                Col bulbHi = new Col(255, 250, 210);
                Col baseC = new Col(180, 170, 140);
                Glow(data, 64, 48, 36, new Col(255, 220, 100), 0.45f);
                FillCircle(data, 64, 48, 22, bulbHi, bulb);
                // socket
                FillRoundRectV(data, 52, 68, 24, 10, 3f, baseC, new Col(140, 130, 100));
                FillRoundRectV(data, 54, 78, 20, 8, 2f, new Col(160, 150, 120), new Col(120, 110, 90));
                // rays
                DrawThickLine(data, 64, 14, 64, 22, 3f, bulbHi, 0.9f);
                DrawThickLine(data, 30, 48, 38, 48, 3f, bulbHi, 0.85f);
                DrawThickLine(data, 90, 48, 98, 48, 3f, bulbHi, 0.85f);
                DrawThickLine(data, 38, 24, 44, 30, 2.5f, bulbHi, 0.75f);
                DrawThickLine(data, 90, 24, 84, 30, 2.5f, bulbHi, 0.75f);
            });
        }

        private static Tex2D CreateComponentIcon32()
        {
            return CreateIcon128(data =>
            {
                Col board = new Col(70, 120, 180);
                Col boardHi = new Col(110, 170, 230);
                Col pin = new Col(220, 230, 240);
                Glow(data, 64, 64, 40, new Col(80, 150, 220), 0.3f);
                FillRoundRectV(data, 30, 38, 68, 52, 8f, boardHi, board);
                StrokeRoundRect(data, 30, 38, 68, 52, 8f, 2f, new Col(180, 220, 255), 0.5f);
                // IC pins left/right
                for (int i = 0; i < 4; i++)
                {
                    float y = 48 + i * 10;
                    FillRoundRectV(data, 18, y, 12, 5, 1.5f, pin, new Col(170, 180, 190));
                    FillRoundRectV(data, 98, y, 12, 5, 1.5f, pin, new Col(170, 180, 190));
                }
                // notch
                FillCircle(data, 64, 42, 5, new Col(40, 70, 110), new Col(30, 50, 80));
            });
        }

        private static Tex2D CreateInteractionIcon32()
        {
            return CreateIcon128(data =>
            {
                Col hand = new Col(255, 210, 150);
                Col handHi = new Col(255, 235, 200);
                Col tip = new Col(120, 210, 255);
                Glow(data, 72, 48, 30, new Col(120, 200, 255), 0.35f);
                // cursor arrow
                float[] xs = { 36, 36, 68 };
                float[] ys = { 24, 88, 64 };
                FillPolygon(data, xs, ys, handHi, hand);
                for (int i = 0; i < xs.Length; i++)
                {
                    int j = (i + 1) % xs.Length;
                    DrawThickLine(data, xs[i], ys[i], xs[j], ys[j], 1.8f, new Col(255, 245, 220), 0.7f);
                }
                // click ripple
                StrokeRoundRect(data, 70, 36, 28, 28, 14f, 3f, tip, 0.85f);
                FillCircle(data, 84, 50, 5, tip, new Col(70, 160, 230));
            });
        }

        private static Tex2D CreatePFXIcon32()
        {
            return CreateIcon128(data =>
            {
                Glow(data, 60, 56, 44, new Col(255, 180, 90), 0.45f);
                DrawSparkle(data, 60, 56, 38, 10, new Col(255, 240, 200), new Col(255, 168, 72));
                DrawSparkle(data, 98, 30, 16, 5, new Col(255, 236, 180), new Col(255, 176, 90));
                DrawSparkle(data, 30, 96, 13, 4, new Col(255, 230, 170), new Col(255, 160, 80));
                FillCircle(data, 96, 92, 4, new Col(255, 240, 200), new Col(255, 190, 110));
            });
        }

        private static void DrawSparkle(byte[] data, float cx, float cy, float len, float width, Col inner, Col outer)
        {
            // four concave points -> two crossed diamonds
            FillTriangle(data, cx, cy - len, cx - width, cy, cx, cy, inner, outer);
            FillTriangle(data, cx, cy - len, cx + width, cy, cx, cy, inner, outer);
            FillTriangle(data, cx, cy + len, cx - width, cy, cx, cy, inner, outer);
            FillTriangle(data, cx, cy + len, cx + width, cy, cx, cy, inner, outer);
            FillTriangle(data, cx - len, cy, cx, cy - width, cx, cy, inner, outer);
            FillTriangle(data, cx - len, cy, cx, cy + width, cx, cy, inner, outer);
            FillTriangle(data, cx + len, cy, cx, cy - width, cx, cy, inner, outer);
            FillTriangle(data, cx + len, cy, cx, cy + width, cx, cy, inner, outer);
            FillCircle(data, cx, cy, width * 0.6f, inner, inner);
        }

        private static Tex2D CreateEventIcon32()
        {
            return CreateIcon128(data =>
            {
                Glow(data, 60, 64, 42, new Col(255, 200, 70), 0.4f);
                // lightning bolt (concave) via ear-clipping
                float[] xs = { 74, 44, 62, 50, 88, 64 };
                float[] ys = { 16, 70, 70, 112, 54, 54 };
                Col fill = new Col(255, 206, 78);
                FillPolygon(data, xs, ys, fill, fill);
                // edge + sheen
                for (int i = 0; i < xs.Length; i++)
                {
                    int j = (i + 1) % xs.Length;
                    DrawThickLine(data, xs[i], ys[i], xs[j], ys[j], 1.8f, new Col(255, 244, 200), 0.75f);
                }
                DrawThickLine(data, 70, 22, 50, 64, 4f, new Col(255, 236, 160), 0.6f);
            });
        }

        private static Tex2D CreateConversationIcon32()
        {
            return CreateIcon128(data =>
            {
                // back bubble (blue)
                FillRoundRectV(data, 18, 22, 74, 52, 14, new Col(96, 200, 255), new Col(52, 158, 236));
                FillTriangle(data, 34, 72, 34, 92, 56, 72, new Col(70, 178, 246), new Col(52, 158, 236));
                StrokeRoundRect(data, 18, 22, 74, 52, 14, 2f, new Col(210, 240, 255), 0.45f);
                // front bubble (mint)
                FillRoundRectV(data, 52, 50, 60, 46, 13, new Col(110, 232, 184), new Col(56, 188, 142));
                FillTriangle(data, 92, 92, 92, 110, 72, 92, new Col(80, 206, 160), new Col(56, 188, 142));
                StrokeRoundRect(data, 52, 50, 60, 46, 13, 2f, new Col(220, 255, 240), 0.5f);
                // dots
                Col d = new Col(255, 255, 255);
                FillCircle(data, 40, 48, 4.5f, d, d, 0.9f);
                FillCircle(data, 55, 48, 4.5f, d, d, 0.9f);
                FillCircle(data, 70, 48, 4.5f, d, d, 0.9f);
                Col d2 = new Col(255, 255, 255);
                FillCircle(data, 72, 72, 4f, d2, d2, 0.9f);
                FillCircle(data, 84, 72, 4f, d2, d2, 0.9f);
                FillCircle(data, 96, 72, 4f, d2, d2, 0.9f);
            });
        }

        private static Tex2D CreateCinematicIcon32()
        {
            return CreateIcon128(data =>
            {
                // slate body
                FillRoundRectV(data, 18, 50, 92, 60, 10, new Col(58, 60, 74), new Col(34, 36, 46));
                StrokeRoundRect(data, 18, 50, 92, 60, 10, 1.5f, new Col(96, 100, 120), 0.6f);
                // hinged clap bar (rotated stripes)
                FillRoundRectV(data, 18, 28, 92, 22, 5, new Col(46, 48, 60), new Col(30, 32, 42));
                Col white = new Col(236, 238, 246);
                for (int i = 0; i < 6; i++)
                {
                    float x = 22 + i * 15;
                    FillQuad(data, x, 30, x + 8, 30, x - 2, 48, x - 10, 48, white);
                }
                StrokeRoundRect(data, 18, 28, 92, 22, 5, 1.5f, new Col(96, 100, 120), 0.6f);
                // play triangle
                FillTriangle(data, 54, 64, 54, 98, 84, 81, new Col(120, 200, 255), new Col(70, 150, 230));
            });
        }

        private static Tex2D CreateFileIcon32()
        {
            return CreateIcon128(data =>
            {
                DrawSheet(data, 28, 14, 72, 100, 22, new Col(232, 236, 244), new Col(196, 202, 214), new Col(150, 158, 176));
                Col line = new Col(150, 160, 178);
                DrawThickLine(data, 40, 54, 88, 54, 4f, line, 0.8f);
                DrawThickLine(data, 40, 68, 88, 68, 4f, line, 0.7f);
                DrawThickLine(data, 40, 82, 76, 82, 4f, line, 0.6f);
                DrawThickLine(data, 40, 96, 84, 96, 4f, line, 0.5f);
            });
        }

        private static Tex2D CreateSceneIcon128()
        {
            return CreateIcon128(data =>
            {
                int left = 12, top = 12, w = 104, h = 104, radius = 16;

                // viewport background: sky -> horizon
                FillRoundRectV(data, left, top, w, h, radius, new Col(58, 104, 190), new Col(150, 198, 248));
                // ground (lower half) darker
                FillRoundRectV(data, left, 66, w, top + h - 66, radius, new Col(44, 52, 74), new Col(26, 30, 46));
                // re-clip ground top edge straight by overdrawing horizon band
                DrawThickLine(data, left + 2, 66, left + w - 2, 66, 2f, new Col(120, 170, 220), 0.6f);

                // sun glow
                Glow(data, 88, 40, 26, new Col(255, 224, 150), 0.5f);
                FillCircle(data, 88, 40, 12, new Col(255, 246, 200), new Col(255, 214, 120));

                // perspective grid floor
                Col grid = new Col(96, 150, 220);
                float cxv = 64, horizon = 66;
                // horizontal receding lines
                for (int i = 1; i <= 5; i++)
                {
                    float t = i / 5f;
                    float gy = horizon + t * t * (h + top - horizon - 6);
                    float inset = 6 * (1f - t);
                    DrawThickLine(data, left + 4 + inset, gy, left + w - 4 - inset, gy, 1.4f, grid, 0.5f * (0.5f + t));
                }
                // converging vertical lines
                for (int i = -3; i <= 3; i++)
                {
                    float bx = cxv + i * 16;
                    DrawThickLine(data, cxv + i * 4, horizon + 1, bx, top + h - 6, 1.4f, grid, 0.45f);
                }

                // a 3D cube object on the floor
                float ccx = 50, cTop = 70, cMid = 84, cBot = 104, clx = 34, crx = 66;
                FillTriangle(data, ccx, cTop, clx, cMid, ccx, 98, new Col(150, 200, 250), new Col(110, 170, 240));
                FillTriangle(data, ccx, cTop, crx, cMid, ccx, 98, new Col(120, 175, 240), new Col(100, 160, 235));
                FillTriangle(data, clx, cMid, ccx, 98, ccx, cBot, new Col(70, 116, 196), new Col(48, 86, 160));
                FillTriangle(data, clx, cMid, ccx, cBot, clx, cBot - (cMid - cTop), new Col(70, 116, 196), new Col(48, 86, 160));
                FillTriangle(data, crx, cMid, ccx, 98, ccx, cBot, new Col(46, 84, 156), new Col(32, 60, 120));
                FillTriangle(data, crx, cMid, ccx, cBot, crx, cBot - (cMid - cTop), new Col(46, 84, 156), new Col(32, 60, 120));

                // a sphere object
                Glow(data, 90, 86, 16, new Col(255, 150, 90), 0.3f);
                FillCircle(data, 90, 86, 13, new Col(255, 196, 150), new Col(214, 110, 70));
                FillCircle(data, 86, 82, 5, new Col(255, 240, 220), new Col(255, 200, 170), 0.7f);

                StrokeRoundRect(data, left, top, w, h, radius, 2.5f, new Col(150, 200, 250), 0.7f);
            });
        }

        // Glossy PBR "material ball" — the universal material/shader symbol.
        private static Tex2D CreateMaterialIcon128()
        {
            return CreateIcon128(data =>
            {
                float cx = 64f, cy = 58f, R = 46f;

                // soft contact shadow
                for (int y = 96; y <= 122; y++)
                    for (int x = 18; x <= 110; x++)
                    {
                        float ex = (x + 0.5f - cx) / 40f, ey = (y + 0.5f - 110f) / 9f;
                        float d = ex * ex + ey * ey;
                        if (d >= 1f) continue;
                        Blend128(data, x, y, 6, 8, 14, (1f - d) * 0.45f);
                    }

                Glow(data, cx, cy - 4, R + 14, new Col(70, 150, 230), 0.22f);

                // light setup (y is screen-down; negative ny = upper)
                float Lx = -0.48f, Ly = -0.55f, Lz = 0.68f;
                float ln = MathF.Sqrt(Lx * Lx + Ly * Ly + Lz * Lz); Lx /= ln; Ly /= ln; Lz /= ln;
                float Hx = Lx, Hy = Ly, Hz = Lz + 1f;
                float hn = MathF.Sqrt(Hx * Hx + Hy * Hy + Hz * Hz); Hx /= hn; Hy /= hn; Hz /= hn;
                // dim fill light from lower-right
                float Fx = 0.45f, Fy = 0.5f, Fz = 0.4f;
                float fn = MathF.Sqrt(Fx * Fx + Fy * Fy + Fz * Fz); Fx /= fn; Fy /= fn; Fz /= fn;

                Col albedoTop = new Col(96, 214, 228);
                Col albedoBot = new Col(92, 86, 224);
                Col rimCol = new Col(150, 220, 255);

                int x0 = (int)(cx - R - 2), x1 = (int)(cx + R + 2);
                int y0 = (int)(cy - R - 2), y1 = (int)(cy + R + 2);
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        float px = x + 0.5f - cx, py = y + 0.5f - cy;
                        float dist = MathF.Sqrt(px * px + py * py);
                        float cov = Math.Clamp(0.5f - (dist - R), 0f, 1f);
                        if (cov <= 0f) continue;

                        float nx = px / R, ny = py / R;
                        float n2 = nx * nx + ny * ny;
                        if (n2 > 1f) { float s = 1f / MathF.Sqrt(n2); nx *= s; ny *= s; n2 = 1f; }
                        float nz = MathF.Sqrt(Math.Max(0f, 1f - n2));

                        float t = Math.Clamp((ny + 1f) * 0.5f, 0f, 1f);
                        Col alb = Col.Lerp(albedoTop, albedoBot, t);

                        float diff = Math.Max(0f, nx * Lx + ny * Ly + nz * Lz);
                        float fill = Math.Max(0f, nx * Fx + ny * Fy + nz * Fz) * 0.25f;
                        float ambient = 0.22f;
                        float lit = ambient + 0.9f * diff + fill;

                        float spec = Math.Max(0f, nx * Hx + ny * Hy + nz * Hz);
                        spec = MathF.Pow(spec, 42f) * 1.15f;
                        float spec2 = MathF.Pow(Math.Max(0f, nx * Hx + ny * Hy + nz * Hz), 8f) * 0.18f;
                        float fres = MathF.Pow(1f - nz, 3f) * 0.6f;

                        float r = alb.R * lit + 255f * spec + 255f * spec2 + rimCol.R * fres;
                        float g = alb.G * lit + 255f * spec + 255f * spec2 + rimCol.G * fres;
                        float b = alb.B * lit + 255f * spec + 255f * spec2 + rimCol.B * fres;
                        Blend128(data, x, y, Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(b, 0, 255), cov);
                    }

                // crisp specular dot for extra gloss
                FillCircle(data, cx - 16, cy - 18, 5.5f, new Col(255, 255, 255), new Col(255, 255, 255), 0.9f);
            });
        }

        private static readonly Dictionary<string, Tex2D> _projectIconCache = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>128x128 Virtual3D project badge (V3D), accent tinted per project path.</summary>
        public static Tex2D GetProjectIcon128(string? projectFolderPath)
        {
            if (string.IsNullOrWhiteSpace(projectFolderPath))
                return Virtual3DProject128;

            string key = Path.GetFullPath(projectFolderPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (_projectIconCache.TryGetValue(key, out Tex2D? cached))
                return cached;

            Tex2D icon = CreateProjectIcon128(key);
            _projectIconCache[key] = icon;
            return icon;
        }

        private static Tex2D? _virtual3DProject128;

        /// <summary>Default 128x128 Virtual3D project badge.</summary>
        public static Tex2D Virtual3DProject128 =>
            _virtual3DProject128 ??= CreateProjectIcon128(null);

        private static Tex2D CreateProjectIcon128(string? fullPath)
        {
            return CreateIcon128(data =>
            {
                Col bgTop = new Col(22, 26, 38);
                Col bgBot = new Col(10, 12, 20);
                Col rim = new Col(48, 58, 82);

                Col yellow = new Col(255, 208, 46);
                Col yellowHi = new Col(255, 236, 130);
                Col yellowSh = new Col(168, 118, 12);

                Col blue = new Col(118, 206, 255);
                Col blueHi = new Col(196, 234, 255);
                Col blueSh = new Col(36, 118, 198);

                FillRoundRectV(data, 8, 8, 112, 112, 24, bgTop, bgBot);
                StrokeRoundRect(data, 8, 8, 112, 112, 24, 2f, rim, 0.75f);
                TopHighlight(data, 8, 8, 112, 24);

                Glow(data, 40, 64, 24f, yellow, 0.22f);
                Glow(data, 74, 64, 26f, blue, 0.20f);

                DrawV3DLogo(data, yellow, yellowHi, yellowSh, blue, blueHi, blueSh);
            });
        }

        private static void DrawV3DLogo(
            byte[] data,
            Col yellow, Col yellowHi, Col yellowSh,
            Col blue, Col blueHi, Col blueSh)
        {
            const float y0 = 48f;
            const float y1 = 80f;
            const float t = 7f;

            // V — yellow
            DrawThickLine(data, 32, y0, 40, y1, t + 1, yellowSh, 0.5f);
            DrawThickLine(data, 40, y1, 48, y0, t + 1, yellowSh, 0.5f);
            DrawThickLine(data, 31, y0, 39, y1, t, yellow);
            DrawThickLine(data, 39, y1, 47, y0, t, yellow);
            DrawThickLine(data, 33, y0 + 2, 39, y1 - 4, 3f, yellowHi, 0.6f);

            // 3 — light blue (open-sided curves, short middle stub)
            DrawDigit3(data, 56, y0, y1, t, blue, blueSh, blueHi);

            // D — light blue (clear gap after the 3)
            DrawDigitD(data, 92, y0, y1, t, blue, blueSh, blueHi);
        }

        private static void DrawDigit3(
            byte[] data, float x0, float y0, float y1, float t,
            Col main, Col shadow, Col highlight)
        {
            float h = y1 - y0;
            float mid = (y0 + y1) * 0.5f;
            float arcR = 9f;
            float arcX = x0 + 14f;
            float yTopC = y0 + h * 0.27f;
            float yBotC = y1 - h * 0.27f;
            const float arcStart = MathF.PI * 0.72f;
            const float arcEnd = -MathF.PI * 0.72f;

            void Stroke(float stroke, Col c, float alpha)
            {
                float topJoin = arcX + arcR * MathF.Cos(arcStart);
                float botJoin = arcX + arcR * MathF.Cos(-arcStart);
                DrawThickLine(data, x0, y0, topJoin, y0, stroke, c, alpha);
                DrawThickArc(data, arcX, yTopC, arcR, arcStart, arcEnd, stroke, c, alpha);
                DrawThickLine(data, x0, mid, x0 + h * 0.16f, mid, stroke, c, alpha);
                DrawThickLine(data, x0, y1, botJoin, y1, stroke, c, alpha);
                DrawThickArc(data, arcX, yBotC, arcR, arcStart, arcEnd, stroke, c, alpha);
            }

            Stroke(t + 1f, shadow, 0.48f);
            Stroke(t, main, 1f);
            DrawThickLine(data, x0 + 1f, y0 + 1f, x0 + h * 0.14f, y0 + 1f, 2.5f, highlight, 0.55f);
        }

        private static void DrawDigitD(
            byte[] data, float x0, float y0, float y1, float t,
            Col main, Col shadow, Col highlight)
        {
            float mid = (y0 + y1) * 0.5f;
            float arcR = (y1 - y0) * 0.36f;

            void Stroke(float stroke, Col c, float alpha)
            {
                DrawThickLine(data, x0, y0, x0, y1, stroke, c, alpha);
                DrawThickArc(data, x0, mid, arcR, -MathF.PI * 0.5f, MathF.PI * 0.5f, stroke, c, alpha);
            }

            Stroke(t + 1f, shadow, 0.48f);
            Stroke(t, main, 1f);
            DrawThickLine(data, x0 + 2f, y0 + 2f, x0 + 2f, y1 - 2f, 2.5f, highlight, 0.5f);
        }

        private static void DrawThickArc(
            byte[] data, float cx, float cy, float radius,
            float angleStart, float angleEnd, float thickness, Col c, float alpha = 1f)
        {
            const int steps = 28;
            for (int i = 0; i < steps; i++)
            {
                float a0 = angleStart + (angleEnd - angleStart) * i / steps;
                float a1 = angleStart + (angleEnd - angleStart) * (i + 1) / steps;
                float x0 = cx + MathF.Cos(a0) * radius;
                float y0 = cy + MathF.Sin(a0) * radius;
                float x1 = cx + MathF.Cos(a1) * radius;
                float y1 = cy + MathF.Sin(a1) * radius;
                DrawThickLine(data, x0, y0, x1, y1, thickness, c, alpha);
            }
        }
    }
}
