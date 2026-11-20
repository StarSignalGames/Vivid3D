using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.UI;

namespace Vivid3D.World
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
        /// CyberGlitch fades use macro horizontal slices and block displacement (Resolve-style).
        /// </summary>
        public static void Render(
            Draw2D renderer,
            Vector2 viewportSize,
            string text,
            float alpha,
            float blur,
            float glitch,
            float glitchSettle,
            float glitchPhase,
            float posX = 0.5f,
            float posY = 0.5f,
            float fontSize = 48f,
            Vector4 color = default,
            Tex2D? image = null)
        {
            if (alpha <= 0.001f) return;
            if (color == default)
                color = Vector4.One;

            if (image != null && image.Width > 0 && image.Height > 0)
            {
                RenderImage(
                    renderer, viewportSize, image,
                    alpha, blur, glitch, glitchSettle, glitchPhase,
                    posX, posY, fontSize, color);
                return;
            }

            if (string.IsNullOrWhiteSpace(text)) return;

            const float designHeight = 1080f;
            float uiScale = Math.Max(0.25f, viewportSize.Y / designHeight);
            int bakeSize = Math.Clamp((int)MathF.Round(Math.Clamp(fontSize, 12f, 256f) * uiScale), 12, 256);
            Font? font = ResolveFont(bakeSize, out bool fallbackFont);
            if (font == null) return;

            renderer.Flush();
            renderer.SetShader(null);

            // The game font could not be baked at the requested size (no gamefont.ttf in the project): the fallback UI font is a fixed size,
            // so scale it to honour the keyframe's Font Size instead of silently drawing every title at the same small size.
            float textScale = fallbackFont ? Math.Max(0.25f, bakeSize * 1.25f / Math.Max(1f, font.Height)) : 1f;
            float maxTextWidth = Math.Max(32f, viewportSize.X * 0.82f);
            float lineSpacing = 1.25f;
            float lineHeight = font.Height * textScale * lineSpacing;

            var lines = LayoutLines(font, text, textScale, maxTextWidth);
            if (lines.Count == 0) return;

            // Indented credit lines ("Negative" / "     Plus") share one left edge.
            // Without that, each line is centered and the spaces do nothing.
            bool leftAlign = HasLineIndent(text);

            float blockHeight = lines.Count * lineHeight;
            float blockWidth = 0f;
            for (int i = 0; i < lines.Count; i++)
            {
                string lineText = text.Substring(lines[i].SourceStart, lines[i].Length);
                blockWidth = Math.Max(blockWidth, font.MeasureString(lineText, textScale).X);
            }

            float a = Math.Clamp(alpha, 0f, 1f);
            float blurAmt = Math.Clamp(blur, 0f, 1f);
            float glitchAmt = Math.Clamp(glitch, 0f, 1f);
            float settle = Math.Clamp(glitchSettle, 0f, 1f);

            float maxBlurPx = Math.Clamp(bakeSize * 0.45f, 12f, 40f);
            float blurRadiusPx = blurAmt * maxBlurPx;
            float glitchPad = MathF.Ceiling(Math.Clamp(blockWidth * 0.28f, 28f, 96f) * glitchAmt) + 8f;
            float pad = blurAmt > 0.001f
                ? MathF.Ceiling(blurRadiusPx) + 8f
                : glitchAmt > 0.001f
                    ? glitchPad
                    : 2f;

            float anchorX = Math.Clamp(posX, 0f, 1f) * viewportSize.X;
            float anchorY = Math.Clamp(posY, 0f, 1f) * viewportSize.Y;
            float blockLeft = anchorX - blockWidth * 0.5f;
            float firstBaseline = anchorY - blockHeight * 0.5f + (font.Ascent * textScale);

            // Glitch snaps to clean glyphs; blur crossfades softly.
            const float sharpCrossEnd = 0.2f;
            float sharpMix = 1f;
            if (blurAmt > 1e-4f)
                sharpMix = 1f - Smooth01(Math.Clamp(blurAmt / sharpCrossEnd, 0f, 1f));
            else if (glitchAmt > 1e-4f)
                sharpMix = settle > 0.92f ? 1f : 0f;

            bool drewEffect = false;
            if (glitchAmt > 0.001f && sharpMix < 0.995f)
            {
                float glitchAlpha = Math.Clamp(a * (1f - sharpMix), 0f, 1f);
                drewEffect = TryDrawCyberGlitch(
                    renderer, font, text, lines, textScale, lineHeight,
                    blockLeft, firstBaseline, blockWidth, blockHeight, pad,
                    glitchAlpha, glitchAmt, settle, glitchPhase, leftAlign, color);
            }
            else if (blurAmt > 0.001f && blurRadiusPx >= 0.5f && sharpMix < 0.995f)
            {
                float blurAlpha = Math.Clamp(a * (1f - sharpMix), 0f, 1f);
                drewEffect = TryDrawBlurred(
                    renderer, font, text, lines, textScale, lineHeight,
                    blockLeft, firstBaseline, blockWidth, blockHeight, pad,
                    blurAlpha, blurRadiusPx, leftAlign, color);
            }

            if (!drewEffect || sharpMix > 0.005f)
            {
                float sharpAlpha = drewEffect ? Math.Clamp(a * sharpMix, 0f, 1f) : a;
                if (sharpAlpha > 0.001f)
                {
                    DrawSharp(
                        renderer, font, text, lines, textScale, lineHeight,
                        blockLeft, firstBaseline, blockWidth, sharpAlpha, uiScale, leftAlign, color);
                }
            }
        }

        /// <summary>
        /// Image substitute for a text clip: Font Size sets height (design 1080), aspect preserved;
        /// Position / Color / fade blur &amp; glitch match the text path.
        /// </summary>
        private static void RenderImage(
            Draw2D renderer,
            Vector2 viewportSize,
            Tex2D image,
            float alpha,
            float blur,
            float glitch,
            float glitchSettle,
            float glitchPhase,
            float posX,
            float posY,
            float fontSize,
            Vector4 color)
        {
            const float designHeight = 1080f;
            float uiScale = Math.Max(0.25f, viewportSize.Y / designHeight);
            float targetH = Math.Clamp(fontSize, 12f, 256f) * uiScale;
            float aspect = image.Width / (float)Math.Max(1, image.Height);
            float blockHeight = targetH;
            float blockWidth = targetH * aspect;
            float maxW = Math.Max(32f, viewportSize.X * 0.82f);
            if (blockWidth > maxW)
            {
                blockWidth = maxW;
                blockHeight = blockWidth / aspect;
            }

            float a = Math.Clamp(alpha, 0f, 1f);
            float blurAmt = Math.Clamp(blur, 0f, 1f);
            float glitchAmt = Math.Clamp(glitch, 0f, 1f);
            float settle = Math.Clamp(glitchSettle, 0f, 1f);

            float maxBlurPx = Math.Clamp(targetH * 0.45f, 12f, 40f);
            float blurRadiusPx = blurAmt * maxBlurPx;

            float anchorX = Math.Clamp(posX, 0f, 1f) * viewportSize.X;
            float anchorY = Math.Clamp(posY, 0f, 1f) * viewportSize.Y;
            float left = anchorX - blockWidth * 0.5f;
            float top = anchorY - blockHeight * 0.5f;

            const float sharpCrossEnd = 0.2f;
            float sharpMix = 1f;
            if (blurAmt > 1e-4f)
                sharpMix = 1f - Smooth01(Math.Clamp(blurAmt / sharpCrossEnd, 0f, 1f));
            else if (glitchAmt > 1e-4f)
                sharpMix = settle > 0.92f ? 1f : 0f;

            renderer.Flush();
            renderer.SetShader(null);

            bool drewEffect = false;
            if (glitchAmt > 0.001f && sharpMix < 0.995f)
            {
                float glitchAlpha = Math.Clamp(a * (1f - sharpMix), 0f, 1f);
                drewEffect = TryDrawImageCyberGlitch(
                    renderer, image, left, top, blockWidth, blockHeight,
                    glitchAlpha, glitchAmt, settle, glitchPhase, color);
            }
            else if (blurAmt > 0.001f && blurRadiusPx >= 0.5f && sharpMix < 0.995f)
            {
                float blurAlpha = Math.Clamp(a * (1f - sharpMix), 0f, 1f);
                float tintA = Math.Clamp(blurAlpha * Math.Clamp(color.W, 0f, 1f), 0f, 1f);
                var tint = new Vector4(color.X, color.Y, color.Z, tintA);
                float drawRadius = Math.Clamp(blurRadiusPx, 0.5f, 40f);
                renderer.DrawBlurred(
                    new Vector2(left, top),
                    new Vector2(blockWidth, blockHeight),
                    tint, image, drawRadius, chromaticAmount: 0f, BlendMode.Alpha);
                drewEffect = true;
            }

            if (!drewEffect || sharpMix > 0.005f)
            {
                float sharpAlpha = drewEffect ? Math.Clamp(a * sharpMix, 0f, 1f) : a;
                if (sharpAlpha > 0.001f)
                    DrawSharpImage(renderer, image, left, top, blockWidth, blockHeight, sharpAlpha, uiScale, color);
            }
        }

        private static void DrawSharpImage(
            Draw2D renderer,
            Tex2D image,
            float left,
            float top,
            float width,
            float height,
            float alpha,
            float uiScale,
            Vector4 color)
        {
            float shadowOffset = Math.Max(1f, uiScale);
            float a = Math.Clamp(alpha * Math.Clamp(color.W, 0f, 1f), 0f, 1f);
            var tint = new Vector4(color.X, color.Y, color.Z, a);
            var shadow = new Vector4(0f, 0f, 0f, 0.65f * a);
            var size = new Vector2(width, height);
            renderer.DrawRect(new Vector2(left + shadowOffset, top + shadowOffset), size, shadow, image);
            renderer.DrawRect(new Vector2(left, top), size, tint, image);
        }

        private static bool TryDrawImageCyberGlitch(
            Draw2D renderer,
            Tex2D image,
            float left,
            float top,
            float blockWidth,
            float blockHeight,
            float alpha,
            float glitch,
            float settle,
            float glitchPhase,
            Vector4 color)
        {
            float g = Math.Clamp(glitch, 0f, 1f);
            float settleProgress = Math.Clamp(settle, 0f, 1f);
            if (g < 0.001f && settleProgress > 0.99f)
                return false;

            int glitchFrame = (int)MathF.Floor(glitchPhase * 14f);
            float seed = glitchFrame;

            float baseAlpha = Math.Clamp(alpha * Math.Clamp(color.W, 0f, 1f), 0f, 1f);
            if (Hash01(seed * 3.17f + 11.4f) > 0.86f && g > 0.3f)
                baseAlpha *= 0.2f;

            float maxShift = Math.Clamp(blockWidth * 0.18f, 16f, 90f) * g;
            const float staggerSpread = 0.68f;
            int numSlices = Math.Clamp((int)(blockHeight / Math.Max(8f, blockHeight * 0.055f)), 10, 28);
            float sliceH = blockHeight / (float)numSlices;

            var cyanTint = new Vector4(0.05f, 0.98f, 1f, 1f);
            var redTint = new Vector4(1f, 0.06f, 0.38f, 1f);
            var centerTint = new Vector4(color.X, color.Y, color.Z, 1f);

            for (int s = 0; s < numSlices; s++)
            {
                float v0s = s / (float)numSlices;
                float v1s = (s + 1) / (float)numSlices;
                float y = top + s * sliceH;
                var uvMin = new Vector2(0f, v0s);
                var uvMax = new Vector2(1f, v1s);

                float sliceNorm = numSlices > 1 ? s / (float)(numSlices - 1) : 0f;
                float sliceThreshold = sliceNorm * staggerSpread;
                float sliceSettle = Math.Clamp((settleProgress - sliceThreshold) / Math.Max(1f - staggerSpread, 0.05f), 0f, 1f);
                float sliceGlitch = (1f - sliceSettle) * g;

                if (sliceGlitch < 0.04f)
                {
                    renderer.DrawRect(
                        new Vector2(left, y),
                        new Vector2(blockWidth, sliceH),
                        new Vector4(centerTint.X, centerTint.Y, centerTint.Z, baseAlpha),
                        image, uvMin, uvMax, BlendMode.Alpha);
                    continue;
                }

                float hSlice = Hash01(s * 19.31f + seed);
                float hDir = Hash01(s * 47.17f + seed * 1.9f);
                if (hDir > 0.92f && sliceGlitch > 0.35f)
                    continue;

                int dir = hDir > 0.5f ? 1 : -1;
                float stepMag = MathF.Floor(hSlice * 5f + 0.001f) / 5f + 0.15f;
                float tearOffset = dir * maxShift * stepMag * sliceGlitch;

                float sliceAlpha = baseAlpha * (0.6f + 0.4f * sliceSettle);
                float splitPx = (5f + sliceGlitch * 22f) * (0.75f + hSlice * 0.5f);
                float colorAlpha = sliceAlpha * Math.Clamp(0.55f + sliceGlitch * 0.45f, 0f, 1f);

                DrawImageGlitchColorSlice(
                    renderer, image, left, y, tearOffset - splitPx, blockWidth, sliceH,
                    colorAlpha, uvMin, uvMax, cyanTint, BlendMode.Additive);
                DrawImageGlitchColorSlice(
                    renderer, image, left, y, tearOffset + splitPx, blockWidth, sliceH,
                    colorAlpha, uvMin, uvMax, redTint, BlendMode.Additive);
                renderer.DrawRect(
                    new Vector2(left + tearOffset, y),
                    new Vector2(blockWidth, sliceH),
                    new Vector4(centerTint.X, centerTint.Y, centerTint.Z, sliceAlpha),
                    image, uvMin, uvMax, BlendMode.Alpha);
            }

            return true;
        }

        private static void DrawImageGlitchColorSlice(
            Draw2D renderer,
            Tex2D image,
            float left,
            float y,
            float offsetX,
            float bandW,
            float sliceH,
            float alpha,
            Vector2 uvMin,
            Vector2 uvMax,
            Vector4 tint,
            BlendMode mode)
        {
            if (alpha < 0.01f)
                return;
            renderer.DrawRect(
                new Vector2(left + offsetX, y),
                new Vector2(bandW, sliceH),
                tint * new Vector4(1f, 1f, 1f, alpha),
                image,
                uvMin,
                uvMax,
                mode);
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
            float uiScale,
            bool leftAlign,
            Vector4 color)
        {
            float shadowOffset = Math.Max(1f, uiScale);
            float a = Math.Clamp(alpha * Math.Clamp(color.W, 0f, 1f), 0f, 1f);
            var textColor = new Vector4(color.X, color.Y, color.Z, a);
            var shadowColor = new Vector4(0f, 0f, 0f, 0.65f * a);
            for (int lineIdx = 0; lineIdx < lines.Count; lineIdx++)
            {
                var line = lines[lineIdx];
                string lineText = text.Substring(line.SourceStart, line.Length);
                float lineW = font.MeasureString(lineText, textScale).X;
                float lineX = LineOriginX(blockLeft, blockWidth, lineW, leftAlign);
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
            float blurRadiusPx,
            bool leftAlign,
            Vector4 color)
        {
            if (!TryRenderTextToRt(renderer, font, text, lines, textScale, lineHeight,
                    blockWidth, blockHeight, pad, leftAlign, out int rtW, out int rtH))
                return false;

            try
            {
                float destX = blockLeft - pad;
                float destY = (firstBaseline - font.Ascent * textScale) - pad;
                var destPos = new Vector2(destX, destY);
                var destSize = new Vector2(rtW, rtH);
                float a = Math.Clamp(alpha * Math.Clamp(color.W, 0f, 1f), 0f, 1f);
                var tint = new Vector4(color.X, color.Y, color.Z, a);
                float drawRadius = Math.Clamp(blurRadiusPx, 0.5f, 40f);
                renderer.DrawBlurred(destPos, destSize, tint, _blurRt!, drawRadius, chromaticAmount: 0f, BlendMode.Alpha);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineTextOverlay] Blur RT failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// RGB-split horizontal slice glitch (cyan left, red right, white center) — reference-style
        /// chromatic tear where colored layers are displaced letterform chunks, not solid blocks.
        /// </summary>
        private static bool TryDrawCyberGlitch(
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
            float glitch,
            float settle,
            float glitchPhase,
            bool leftAlign,
            Vector4 color)
        {
            if (!TryRenderTextToRt(renderer, font, text, lines, textScale, lineHeight,
                    blockWidth, blockHeight, pad, leftAlign, out int rtW, out int rtH))
                return false;

            float destX = blockLeft - pad;
            float destY = (firstBaseline - font.Ascent * textScale) - pad;

            float g = Math.Clamp(glitch, 0f, 1f);
            float settleProgress = Math.Clamp(settle, 0f, 1f);
            if (g < 0.001f && settleProgress > 0.99f)
                return false;

            int glitchFrame = (int)MathF.Floor(glitchPhase * 14f);
            float seed = glitchFrame;

            float baseAlpha = Math.Clamp(alpha * Math.Clamp(color.W, 0f, 1f), 0f, 1f);
            if (Hash01(seed * 3.17f + 11.4f) > 0.86f && g > 0.3f)
                baseAlpha *= 0.2f;

            float maxShift = Math.Clamp(blockWidth * 0.18f, 16f, 90f) * g;

            const float staggerSpread = 0.68f;
            // Finer horizontal bands — closer to reference "GLITCH" poster slices.
            int numSlices = Math.Clamp((int)(rtH / Math.Max(8f, rtH * 0.055f)), 10, 28);
            float sliceH = rtH / (float)numSlices;

            // Saturated digital cyan / red (reference chromatic aberration).
            var cyanTint = new Vector4(0.05f, 0.98f, 1f, 1f);
            var redTint = new Vector4(1f, 0.06f, 0.38f, 1f);
            var centerTint = new Vector4(color.X, color.Y, color.Z, 1f);

            for (int s = 0; s < numSlices; s++)
            {
                float v0s = s / (float)numSlices;
                float v1s = (s + 1) / (float)numSlices;
                float y = destY + s * sliceH;

                if (!TryGetTextSpanForBand(font, text, lines, textScale, lineHeight, blockWidth, pad, leftAlign, rtH,
                        v0s, v1s, out float bandX, out float bandW) || bandW < 2f)
                    continue;

                var uvMin = new Vector2(bandX / rtW, v0s);
                var uvMax = new Vector2((bandX + bandW) / rtW, v1s);
                float bandDestX = destX + bandX;

                float sliceNorm = numSlices > 1 ? s / (float)(numSlices - 1) : 0f;
                float sliceThreshold = sliceNorm * staggerSpread;
                float sliceSettle = Math.Clamp((settleProgress - sliceThreshold) / Math.Max(1f - staggerSpread, 0.05f), 0f, 1f);
                float sliceGlitch = (1f - sliceSettle) * g;

                if (sliceGlitch < 0.04f)
                {
                    renderer.DrawRect(
                        new Vector2(bandDestX, y),
                        new Vector2(bandW, sliceH),
                        new Vector4(centerTint.X, centerTint.Y, centerTint.Z, baseAlpha),
                        _blurRt, uvMin, uvMax, BlendMode.Alpha);
                    continue;
                }

                float hSlice = Hash01(s * 19.31f + seed);
                float hDir = Hash01(s * 47.17f + seed * 1.9f);

                if (hDir > 0.92f && sliceGlitch > 0.35f)
                    continue;

                int dir = hDir > 0.5f ? 1 : -1;
                float stepMag = MathF.Floor(hSlice * 5f + 0.001f) / 5f + 0.15f;
                float tearOffset = dir * maxShift * stepMag * sliceGlitch;

                float sliceAlpha = baseAlpha * (0.6f + 0.4f * sliceSettle);
                float splitPx = (5f + sliceGlitch * 22f) * (0.75f + hSlice * 0.5f);
                float colorAlpha = sliceAlpha * Math.Clamp(0.55f + sliceGlitch * 0.45f, 0f, 1f);

                // Cyan ghost — shifted left (behind).
                DrawGlitchColorSlice(
                    renderer, bandDestX, y, tearOffset - splitPx, bandW, sliceH,
                    colorAlpha, uvMin, uvMax, cyanTint, BlendMode.Additive);

                // Red ghost — shifted right (behind).
                DrawGlitchColorSlice(
                    renderer, bandDestX, y, tearOffset + splitPx, bandW, sliceH,
                    colorAlpha, uvMin, uvMax, redTint, BlendMode.Additive);

                // Colored center letterform on top.
                renderer.DrawRect(
                    new Vector2(bandDestX + tearOffset, y),
                    new Vector2(bandW, sliceH),
                    new Vector4(centerTint.X, centerTint.Y, centerTint.Z, sliceAlpha),
                    _blurRt, uvMin, uvMax, BlendMode.Alpha);
            }

            return true;
        }

        /// <summary>Displaced horizontal slice tinted to one chroma channel (letterform-shaped).</summary>
        private static void DrawGlitchColorSlice(
            Draw2D renderer,
            float bandDestX,
            float y,
            float offsetX,
            float bandW,
            float sliceH,
            float alpha,
            Vector2 uvMin,
            Vector2 uvMax,
            Vector4 tint,
            BlendMode mode)
        {
            if (alpha < 0.01f)
                return;

            renderer.DrawRect(
                new Vector2(bandDestX + offsetX, y),
                new Vector2(bandW, sliceH),
                tint * new Vector4(1f, 1f, 1f, alpha),
                _blurRt,
                uvMin,
                uvMax,
                mode);
        }

        /// <summary>Horizontal extent of glyph pixels for a horizontal band of the RT.</summary>
        private static bool TryGetTextSpanForBand(
            Font font,
            string text,
            List<TextLine> lines,
            float textScale,
            float lineHeight,
            float blockWidth,
            float pad,
            bool leftAlign,
            int rtH,
            float v0,
            float v1,
            out float rtX,
            out float rtW)
        {
            rtX = 0f;
            rtW = 0f;
            float bandTop = v0 * rtH;
            float bandBottom = v1 * rtH;
            float minX = float.MaxValue;
            float maxX = float.MinValue;
            bool any = false;

            for (int lineIdx = 0; lineIdx < lines.Count; lineIdx++)
            {
                var line = lines[lineIdx];
                string lineText = text.Substring(line.SourceStart, line.Length);
                if (string.IsNullOrWhiteSpace(lineText))
                    continue;

                float lineW = font.MeasureString(lineText, textScale).X;
                float lineX = LineOriginX(pad, blockWidth, lineW, leftAlign);
                float baselineY = pad + font.Ascent * textScale + lineIdx * lineHeight;
                float topY = baselineY - font.Ascent * textScale;
                float bottomY = topY + font.Height * textScale;

                if (bottomY <= bandTop || topY >= bandBottom)
                    continue;

                minX = Math.Min(minX, lineX);
                maxX = Math.Max(maxX, lineX + lineW);
                any = true;
            }

            if (!any)
                return false;

            rtX = minX;
            rtW = maxX - minX;
            return true;
        }


        private static float Hash01(float x)
        {
            float s = MathF.Sin(x * 127.1f) * 43758.5453f;
            return s - MathF.Floor(s);
        }

        private static bool TryRenderTextToRt(
            Draw2D renderer,
            Font font,
            string text,
            List<TextLine> lines,
            float textScale,
            float lineHeight,
            float blockWidth,
            float blockHeight,
            float pad,
            bool leftAlign,
            out int rtW,
            out int rtH)
        {
            rtW = Math.Max(8, (int)MathF.Ceiling(blockWidth + pad * 2f));
            rtH = Math.Max(8, (int)MathF.Ceiling(blockHeight + pad * 2f));
            rtW = Math.Min(rtW, 4096);
            rtH = Math.Min(rtH, 2048);

            try
            {
                if (_blurRt == null || _blurRtW != rtW || _blurRtH != rtH)
                {
                    _blurRt?.Dispose();
                    _blurRt = new Tex2D();
                    _blurRt.EnsureGpuColorTarget((uint)rtW, (uint)rtH, renderer.CurrentColorFormat);
                    _blurRtW = rtW;
                    _blurRtH = rtH;
                }
                else
                {
                    _blurRt.EnsureGpuColorTarget((uint)rtW, (uint)rtH, renderer.CurrentColorFormat);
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
                        float lineX = LineOriginX(pad, blockWidth, lineW, leftAlign);
                        float lineY = pad + font.Ascent * textScale + lineIdx * lineHeight;
                        font.DrawString(renderer, lineText, new Vector2(lineX, lineY), textScale, Vector4.One);
                    }
                }
                finally
                {
                    renderer.PopUiColorTarget();
                }

                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CineTextOverlay] Glitch RT failed: {ex.Message}");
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
                    var wrapped = WrapTextByWord(font, para, scale, maxWidth, keepLeading: true);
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

        private static Font? ResolveFont(int pixelSize, out bool fallback)
        {
            fallback = false;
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

            fallback = true;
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

        /// <summary>
        /// True when any explicit line starts with spaces or tabs. Credits use that
        /// indent to line a word up with the end of the line above.
        /// </summary>
        private static bool HasLineIndent(string text)
        {
            int i = 0;
            int n = text.Length;
            while (i < n)
            {
                if (text[i] == ' ' || text[i] == '\t')
                    return true;
                while (i < n && text[i] != '\n' && text[i] != '\r')
                    i++;
                if (i < n && text[i] == '\r') i++;
                if (i < n && text[i] == '\n') i++;
            }
            return false;
        }

        private static float LineOriginX(float blockLeft, float blockWidth, float lineW, bool leftAlign)
        {
            if (leftAlign)
                return blockLeft;
            return blockLeft + (blockWidth - lineW) * 0.5f;
        }

        private static List<TextLine> WrapTextByWord(Font font, string text, float scale, float maxWidth, bool keepLeading)
        {
            var lines = new List<TextLine>();
            int n = text.Length;
            int i = 0;
            bool firstLine = true;

            while (i < n)
            {
                if (!(firstLine && keepLeading))
                {
                    while (i < n && char.IsWhiteSpace(text[i]))
                        i++;
                }
                firstLine = false;
                if (i >= n)
                    break;

                int lineStart = i;
                int lineEnd = i;
                int cursor = i;
                // Leading spaces stay on this line (credit indent). The next word
                // starts after them; continuation lines still drop their own lead-in.
                while (cursor < n && char.IsWhiteSpace(text[cursor]))
                    cursor++;
                if (cursor >= n)
                {
                    lines.Add(new TextLine(lineStart, n - lineStart));
                    break;
                }

                bool acceptedWord = false;
                while (cursor < n)
                {
                    int wordStart = cursor;
                    while (cursor < n && !char.IsWhiteSpace(text[cursor]))
                        cursor++;
                    int wordEnd = cursor;

                    float width = MeasureSpan(font, text, lineStart, wordEnd, scale);
                    bool firstWord = !acceptedWord;
                    if (width <= maxWidth || firstWord)
                    {
                        lineEnd = wordEnd;
                        acceptedWord = true;

                        if (firstWord && width > maxWidth)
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
