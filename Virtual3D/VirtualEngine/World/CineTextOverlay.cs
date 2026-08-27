using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;

namespace Virtual3D.World
{
    /// <summary>
    /// Draws cinematic title / credits text for <see cref="CineTextTrack"/> overlays
    /// (viewport HUD path — not GameMap / 2D level rendering).
    /// </summary>
    public static class CineTextOverlay
    {
        private static Tex2D? _blurRt;
        private static int _blurRtW;
        private static int _blurRtH;

        /// <summary>
        /// Cinematic credits / title text. Uses a game font baked at <paramref name="fontSize"/>
        /// pixels (cached per size). Explicit newlines are preserved; long lines still word-wrap.
        /// Blur fades render via an offscreen pass + UI blur shader.
        /// </summary>
        public static void Render(
            Draw2D renderer,
            Vector2 viewportSize,
            string text,
            float alpha,
            float blur,
            float posX = 0.5f,
            float posY = 0.5f,
            float fontSize = 48f)
        {
            if (string.IsNullOrWhiteSpace(text) || alpha <= 0.001f) return;

            const float designHeight = 1080f;
            float uiScale = Math.Max(0.25f, viewportSize.Y / designHeight);
            int bakeSize = Math.Clamp((int)MathF.Round(Math.Clamp(fontSize, 12f, 256f) * uiScale), 12, 256);
            Font? font = ResolveFont(bakeSize);
            if (font == null) return;

            renderer.Flush();
            renderer.SetShader(null);

            const float textScale = 1f;
            float maxTextWidth = Math.Max(32f, viewportSize.X * 0.82f);
            float lineSpacing = 1.25f;
            float lineHeight = font.Height * textScale * lineSpacing;

            var lines = LayoutLines(font, text, textScale, maxTextWidth);
            if (lines.Count == 0) return;

            float blockHeight = lines.Count * lineHeight;
            float blockWidth = 0f;
            for (int i = 0; i < lines.Count; i++)
            {
                string lineText = text.Substring(lines[i].SourceStart, lines[i].Length);
                blockWidth = Math.Max(blockWidth, font.MeasureString(lineText, textScale).X);
            }

            float a = Math.Clamp(alpha, 0f, 1f);
            float blurAmt = Math.Clamp(blur, 0f, 1f);
            float maxBlurPx = Math.Clamp(bakeSize * 0.45f, 12f, 40f);
            float blurRadiusPx = blurAmt * maxBlurPx;
            float pad = blurAmt > 0.001f ? MathF.Ceiling(blurRadiusPx) + 8f : 2f;

            float anchorX = Math.Clamp(posX, 0f, 1f) * viewportSize.X;
            float anchorY = Math.Clamp(posY, 0f, 1f) * viewportSize.Y;
            float blockLeft = anchorX - blockWidth * 0.5f;
            float firstBaseline = anchorY - blockHeight * 0.5f + (font.Ascent * textScale);

            // Gaussian blit is slightly dimmer than crisp atlas glyphs. Crossfade the last
            // ~20% of blur so the handoff into hold (and out of hold) doesn't pop brighter.
            const float sharpCrossEnd = 0.22f;
            float sharpMix = blurAmt <= 1e-4f
                ? 1f
                : 1f - Smooth01(Math.Clamp(blurAmt / sharpCrossEnd, 0f, 1f));

            bool drewBlur = false;
            if (blurAmt > 0.001f && blurRadiusPx >= 0.5f && sharpMix < 0.995f)
            {
                float blurAlpha = Math.Clamp(a * (1f - sharpMix), 0f, 1f);
                drewBlur = TryDrawBlurred(
                    renderer, font, text, lines, textScale, lineHeight,
                    blockLeft, firstBaseline, blockWidth, blockHeight, pad,
                    blurAlpha, blurRadiusPx);
            }

            if (!drewBlur || sharpMix > 0.005f)
            {
                float sharpAlpha = drewBlur ? Math.Clamp(a * sharpMix, 0f, 1f) : a;
                if (sharpAlpha > 0.001f)
                {
                    DrawSharp(
                        renderer, font, text, lines, textScale, lineHeight,
                        blockLeft, firstBaseline, blockWidth, sharpAlpha, uiScale);
                }
            }
        }

        private static float Smooth01(float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        private static void DrawSharp(
            Draw2D renderer,
            Font font,
            string text,
            List<TextLine> lines,
            float textScale,
            float lineHeight,
            float blockLeft,
            float firstBaseline,
            float blockWidth,
            float alpha,
            float uiScale)
        {
            float shadowOffset = Math.Max(1f, uiScale);
            var textColor = new Vector4(1f, 1f, 1f, alpha);
            var shadowColor = new Vector4(0f, 0f, 0f, 0.65f * alpha);
            for (int lineIdx = 0; lineIdx < lines.Count; lineIdx++)
            {
                var line = lines[lineIdx];
                string lineText = text.Substring(line.SourceStart, line.Length);
                float lineW = font.MeasureString(lineText, textScale).X;
                float lineX = blockLeft + (blockWidth - lineW) * 0.5f;
                float lineY = firstBaseline + lineIdx * lineHeight;
                var linePos = new Vector2(lineX, lineY);
                font.DrawString(renderer, lineText, linePos + new Vector2(shadowOffset, shadowOffset), textScale, shadowColor);
                font.DrawString(renderer, lineText, linePos, textScale, textColor);
            }
        }

        private static bool TryDrawBlurred(
            Draw2D renderer,
            Font font,
            string text,
            List<TextLine> lines,
            float textScale,
            float lineHeight,
            float blockLeft,
            float firstBaseline,
            float blockWidth,
            float blockHeight,
            float pad,
            float alpha,
            float blurRadiusPx)
        {
            int rtW = Math.Max(8, (int)MathF.Ceiling(blockWidth + pad * 2f));
            int rtH = Math.Max(8, (int)MathF.Ceiling(blockHeight + pad * 2f));
            rtW = Math.Min(rtW, 4096);
            rtH = Math.Min(rtH, 2048);

            try
            {
                if (_blurRt == null || _blurRtW != rtW || _blurRtH != rtH)
                {
                    _blurRt?.Dispose();
                    _blurRt = new Tex2D();
                    _blurRt.EnsureGpuColorTarget((uint)rtW, (uint)rtH);
                    _blurRtW = rtW;
                    _blurRtH = rtH;
                }
                else
                {
                    _blurRt.EnsureGpuColorTarget((uint)rtW, (uint)rtH);
                }

                if (_blurRt.VulkanTexture == null)
                    return false;

                if (!renderer.TryPushUiColorTarget(_blurRt))
                    return false;

                try
                {
                    for (int lineIdx = 0; lineIdx < lines.Count; lineIdx++)
                    {
                        var line = lines[lineIdx];
                        string lineText = text.Substring(line.SourceStart, line.Length);
                        float lineW = font.MeasureString(lineText, textScale).X;
                        float lineX = pad + (blockWidth - lineW) * 0.5f;
                        float lineY = pad + font.Ascent * textScale + lineIdx * lineHeight;
                        font.DrawString(renderer, lineText, new Vector2(lineX, lineY), textScale, Vector4.One);
                    }
                }
                finally
                {
                    renderer.PopUiColorTarget();
                }

                float destX = blockLeft - pad;
                float destY = (firstBaseline - font.Ascent * textScale) - pad;
                var destPos = new Vector2(destX, destY);
                var destSize = new Vector2(rtW, rtH);
                var tint = new Vector4(1f, 1f, 1f, Math.Clamp(alpha, 0f, 1f));
                float drawRadius = Math.Clamp(blurRadiusPx, 0.5f, 40f);
                renderer.DrawBlurred(destPos, destSize, tint, _blurRt, drawRadius, chromaticAmount: 0f, BlendMode.Alpha);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineTextOverlay] Blur RT failed: {ex.Message}");
                return false;
            }
        }

        private static List<TextLine> LayoutLines(Font font, string text, float scale, float maxWidth)
        {
            var result = new List<TextLine>();
            int n = text.Length;
            int i = 0;
            while (i < n)
            {
                int paraStart = i;
                while (i < n && text[i] != '\n' && text[i] != '\r')
                    i++;
                int paraEnd = i;

                if (paraEnd == paraStart)
                {
                    result.Add(new TextLine(paraStart, 0));
                }
                else
                {
                    string para = text.Substring(paraStart, paraEnd - paraStart);
                    var wrapped = WrapTextByWord(font, para, scale, maxWidth);
                    foreach (var w in wrapped)
                        result.Add(new TextLine(paraStart + w.SourceStart, w.Length));
                    if (wrapped.Count == 0)
                        result.Add(new TextLine(paraStart, paraEnd - paraStart));
                }

                if (i < n && text[i] == '\r') i++;
                if (i < n && text[i] == '\n') i++;
            }

            if (result.Count == 0)
                result.Add(new TextLine(0, 0));
            return result;
        }

        private static Font? ResolveFont(int pixelSize)
        {
            pixelSize = Math.Clamp(pixelSize, 8, 256);
            string? guiFontPath = CurrentScene.Graph?.GuiFontPath;
            if (string.IsNullOrWhiteSpace(guiFontPath))
                guiFontPath = "game/UI/gamefont.ttf";

            try
            {
                var loaded = ResourceManager.LoadFont(guiFontPath, pixelSize);
                if (loaded != null)
                    return loaded;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineTextOverlay] Font load failed ({guiFontPath} @ {pixelSize}): {ex.Message}");
            }

            return GameUI.PlayFont ?? GameUI.NarrationFont ?? GameUI.CurrentFont;
        }

        private readonly struct TextLine
        {
            public readonly int SourceStart;
            public readonly int Length;
            public TextLine(int sourceStart, int length)
            {
                SourceStart = sourceStart;
                Length = length;
            }
        }

        private static List<TextLine> WrapTextByWord(Font font, string text, float scale, float maxWidth)
        {
            var lines = new List<TextLine>();
            int n = text.Length;
            int i = 0;

            while (i < n)
            {
                while (i < n && char.IsWhiteSpace(text[i]))
                    i++;
                if (i >= n)
                    break;

                int lineStart = i;
                int lineEnd = i;
                int cursor = i;

                while (cursor < n)
                {
                    int wordStart = cursor;
                    while (cursor < n && !char.IsWhiteSpace(text[cursor]))
                        cursor++;
                    int wordEnd = cursor;

                    float width = MeasureSpan(font, text, lineStart, wordEnd, scale);
                    if (width <= maxWidth || lineEnd == lineStart)
                    {
                        lineEnd = wordEnd;

                        if (lineEnd == wordEnd && wordStart == lineStart && width > maxWidth)
                        {
                            int breakAt = wordStart + 1;
                            while (breakAt < wordEnd
                                && MeasureSpan(font, text, lineStart, breakAt + 1, scale) <= maxWidth)
                            {
                                breakAt++;
                            }
                            lines.Add(new TextLine(lineStart, breakAt - lineStart));
                            i = breakAt;
                            goto NextLine;
                        }

                        while (cursor < n && char.IsWhiteSpace(text[cursor]))
                            cursor++;

                        if (cursor >= n)
                        {
                            lines.Add(new TextLine(lineStart, lineEnd - lineStart));
                            i = n;
                            goto NextLine;
                        }
                    }
                    else
                    {
                        lines.Add(new TextLine(lineStart, lineEnd - lineStart));
                        i = lineEnd;
                        while (i < n && char.IsWhiteSpace(text[i]))
                            i++;
                        goto NextLine;
                    }
                }

                if (lineEnd > lineStart)
                {
                    lines.Add(new TextLine(lineStart, lineEnd - lineStart));
                    i = lineEnd;
                }
                else
                {
                    break;
                }

            NextLine: ;
            }

            return lines;
        }

        private static float MeasureSpan(Font font, string text, int start, int end, float scale)
        {
            if (end <= start) return 0f;
            return font.MeasureString(text.Substring(start, end - start), scale).X;
        }
    }
}
