using OpenTK.Mathematics;
using StbTrueTypeSharp;
using System.Collections.Generic;
using System.IO;
using System;
using System.Buffers;
using System.Text;

namespace Virtual3D.Draw
{
    public class Font
    {
        private Tex2D _fontTexture;

        // Opaque block reserved below the glyph area (texture rows H..H+3, columns 0..3). Solid UI
        // rectangles sample it, so they use this font's texture and batch together with its text.
        public const int WhiteBlockSize = 4;
        public float WhiteUMin, WhiteUMax, WhiteVMin, WhiteVMax;
        public Tex2D? AtlasTexture => _fontTexture;

        /// <summary>Writes the opaque block. <paramref name="glyphH"/> is the glyph-area height (texture is glyphH + 4 rows).</summary>
        private void SetupWhiteBlock(byte[] rgba, int glyphW, int glyphH)
        {
            for (int y = 0; y < WhiteBlockSize; y++)
            {
                for (int x = 0; x < WhiteBlockSize; x++)
                {
                    int d = ((glyphH + y) * glyphW + x) * 4;
                    rgba[d + 0] = 255;
                    rgba[d + 1] = 255;
                    rgba[d + 2] = 255;
                    rgba[d + 3] = 255;
                }
            }
            float th = glyphH + WhiteBlockSize;
            // Sample the middle 2x2 texels so bilinear filtering stays fully inside the block.
            WhiteUMin = 1f / glyphW;
            WhiteUMax = 3f / glyphW;
            WhiteVMin = (glyphH + 1f) / th;
            WhiteVMax = (glyphH + 3f) / th;
        }
        private StbTrueType.stbtt_bakedchar[]? _cdata;
        private int _bitmapWidth = 512;
        private int _bitmapHeight = 512;
        private float _pixelHeight;

        private const int LatinFirstChar = 32;
        private const int LatinCharCount = 224;
        private const int LatinAtlasMaxSize = 1024;

        // Unicode / CJK dynamic atlas path
        private readonly bool _unicodeMode;
        private StbTrueType.stbtt_fontinfo _fontInfo;
        private float _scale;
        private float _ascentUnscaled;
        private float _descentUnscaled;
        private byte[] _atlasRgba = Array.Empty<byte>();
        private int _atlasPenX;
        private int _atlasPenY;
        private int _atlasRowHeight;
        private readonly Dictionary<int, CachedGlyph> _glyphCache = new();

        private const int AtlasPad = 1;
        private const int AtlasInitialSize = 512;
        private const int AtlasMaxSize = 2048;

        private struct CachedGlyph
        {
            public float U0, V0, U1, V1;
            public float XOff, YOff;
            public float XAdvance;
            public float Width, Height;
        }

        public float Ascent { get; private set; }
        public float Height { get; private set; }
        /// <summary>Baked pixel height used when this font atlas was generated.</summary>
        public float PixelHeight => _pixelHeight;

        /// <summary>
        /// Path used to create this font (project-relative or absolute). Enables
        /// rebaking the same face at another <see cref="PixelHeight"/>.
        /// </summary>
        public string? SourcePath { get; set; }

        public Font(string path, float pixelHeight = 32.0f, bool enableUnicode = false)
            : this(File.ReadAllBytes(path), pixelHeight, enableUnicode)
        {
            SourcePath = path;
        }

        public Font(byte[] ttfData, float pixelHeight = 32.0f, bool enableUnicode = false)
        {
            _pixelHeight = pixelHeight;
            _unicodeMode = enableUnicode;

            if (_unicodeMode)
                InitUnicodeFont(ttfData);
            else
                InitLatinBakedFont(ttfData);
        }

        private void InitLatinBakedFont(byte[] ttfData)
        {
            _cdata = new StbTrueType.stbtt_bakedchar[LatinCharCount];
            _bitmapWidth = ChooseLatinAtlasSize(_pixelHeight, LatinCharCount);
            _bitmapHeight = _bitmapWidth;

            // StbTrueTypeSharp returns bool (C stbtt returns fitted-count int). Detect overflow
            // from empty baked quads so we can grow the atlas when large FontSize packs fail.
            byte[] bitmap = BakeLatinAtlas(ttfData);
            int fitted = CountFittedLatinGlyphs();
            while (fitted < LatinCharCount && _bitmapWidth < LatinAtlasMaxSize)
            {
                _bitmapWidth = Math.Min(LatinAtlasMaxSize, _bitmapWidth * 2);
                _bitmapHeight = _bitmapWidth;
                bitmap = BakeLatinAtlas(ttfData);
                fitted = CountFittedLatinGlyphs();
            }

            if (fitted < LatinCharCount)
            {
                Console.WriteLine(
                    $"[Font] Latin atlas {_bitmapWidth}x{_bitmapHeight} at {_pixelHeight:0.#}px only fitted {fitted}/{LatinCharCount} glyphs — later letters will be missing.");
            }

            float minY = 0;
            float maxY = 0;
            for (int i = 0; i < _cdata.Length; i++)
            {
                var c = _cdata[i];
                if (c.yoff < minY) minY = c.yoff;
                float bottom = c.yoff + (c.y1 - c.y0);
                if (bottom > maxY) maxY = bottom;
            }
            Ascent = -minY;
            Height = maxY - minY;

            byte[] rgba = new byte[_bitmapWidth * (_bitmapHeight + WhiteBlockSize) * 4];
            for (int i = 0; i < bitmap.Length; i++)
            {
                rgba[i * 4 + 0] = 255;
                rgba[i * 4 + 1] = 255;
                rgba[i * 4 + 2] = 255;
                rgba[i * 4 + 3] = bitmap[i];
            }
            SetupWhiteBlock(rgba, _bitmapWidth, _bitmapHeight);

            // UI font atlas — no mip chain (was ~85 MB at 4096² with 13 mips).
            _fontTexture = Tex2D.CreateUiIcon(_bitmapWidth, _bitmapHeight + WhiteBlockSize, rgba);
        }

        /// <summary>
        /// stbtt packs 224 Latin glyphs into a bitmap. A fixed 512² atlas overflows once
        /// ILabel FontSize (or UI resolution scale) goes past ~40px, dropping letters from
        /// 'r' onward — Game Preview often scaled below that; fullscreen builds did not.
        /// </summary>
        private static int ChooseLatinAtlasSize(float pixelHeight, int numChars)
        {
            int glyphPx = Math.Max(8, (int)Math.Ceiling(pixelHeight));
            int minDim = Math.Max(512, glyphPx + 8);
            double cellW = glyphPx * 0.7 + 2.0;
            double cellH = glyphPx + 2.0;
            int area = (int)Math.Ceiling(numChars * cellW * cellH);
            int size = 512;
            while (size < minDim || (long)size * size < area)
            {
                int next = size * 2;
                if (next > LatinAtlasMaxSize)
                    return LatinAtlasMaxSize;
                size = next;
            }
            return size;
        }

        private byte[] BakeLatinAtlas(byte[] ttfData)
        {
            var bitmap = new byte[_bitmapWidth * _bitmapHeight];
            StbTrueType.stbtt_BakeFontBitmap(
                ttfData, 0, _pixelHeight, bitmap, _bitmapWidth, _bitmapHeight,
                LatinFirstChar, LatinCharCount, _cdata);
            return bitmap;
        }

        private int CountFittedLatinGlyphs()
        {
            if (_cdata == null)
                return 0;

            int fitted = 0;
            for (int i = 0; i < _cdata.Length; i++)
            {
                var c = _cdata[i];
                // Unpacked slots stay at zero extents; space (i==0) is legitimately empty.
                if (i == 0 || c.x1 > c.x0 || c.y1 > c.y0 || Math.Abs(c.xadvance) > 0.001f)
                    fitted++;
                else
                    break;
            }
            return fitted;
        }

        private unsafe void InitUnicodeFont(byte[] ttfData)
        {
            _bitmapWidth = AtlasInitialSize;
            _bitmapHeight = AtlasInitialSize;
            _atlasRgba = new byte[_bitmapWidth * (_bitmapHeight + WhiteBlockSize) * 4];
            for (int i = 3; i < _atlasRgba.Length; i += 4)
                _atlasRgba[i] = 0;
            SetupWhiteBlock(_atlasRgba, _bitmapWidth, _bitmapHeight);

            _fontInfo = StbTrueType.CreateFont(ttfData, 0);
            if (_fontInfo.data == null)
                throw new InvalidOperationException("Failed to initialize Unicode font.");

            _scale = StbTrueType.stbtt_ScaleForPixelHeight(_fontInfo, _pixelHeight);
            int ascent = 0, descent = 0, lineGap = 0;
            StbTrueType.stbtt_GetFontVMetrics(_fontInfo, &ascent, &descent, &lineGap);
            _ascentUnscaled = ascent * _scale;
            _descentUnscaled = descent * _scale;
            Ascent = _ascentUnscaled;
            Height = _ascentUnscaled - _descentUnscaled;

            _fontTexture = Tex2D.CreateUiIcon(_bitmapWidth, _bitmapHeight + WhiteBlockSize, _atlasRgba);
            PrewarmUnicodeGlyphs();
            FlushAtlasToGpu();
        }

        private void PrewarmUnicodeGlyphs()
        {
            var sb = new StringBuilder(512);
            for (int c = 32; c < 127; c++)
                sb.Append((char)c);

            // Hiragana, Katakana, full-width punctuation (CJK Unified Ideographs load on demand)
            for (int c = 0x3000; c <= 0x30FF; c++)
                sb.Append(char.ConvertFromUtf32(c));

            EnsureGlyphs(sb.ToString());
        }

        // Exact glyph-run cache: the same text at the same place, scale and colour reuses its quads.
        // Static UI redraws identical strings every frame, so those skip the per-glyph measuring.
        private readonly record struct GlyphRunKey(string Text, float X, float Y, float Scale, Vector4 Color);
        private readonly Dictionary<GlyphRunKey, GlyphQuad[]> _glyphRunCache = new();
        private const int GlyphRunCacheLimit = 2048;

        public void DrawString(Draw2D renderer, string text, Vector2 position, float scale, Vector4 color)
        {
            DrawString(renderer, text, position, scale, color, ReadOnlySpan<float>.Empty);
        }

        public unsafe void DrawString(Draw2D renderer, string text, Vector2 position, float scale, Vector4 color, ReadOnlySpan<float> charAlphas)
        {
            if (renderer == null || string.IsNullOrEmpty(text))
                return;

            if (_unicodeMode)
            {
                DrawStringUnicode(renderer, text, position, scale, color, charAlphas);
                return;
            }

            bool cacheable = charAlphas.IsEmpty && text.Length <= 256;
            var runKey = new GlyphRunKey(text, position.X, position.Y, scale, color);
            if (cacheable && _glyphRunCache.TryGetValue(runKey, out var cachedRun))
            {
                Virtual3D.Core.GuiFrameProfiler.AddCount("text:hit");
                renderer.DrawGlyphQuads(_fontTexture, cachedRun);
                return;
            }
            if (cacheable)
                Virtual3D.Core.GuiFrameProfiler.AddCount("text:miss");

            bool perChar = charAlphas.Length >= text.Length;
            const int stackLimit = 256;
            GlyphQuad[]? rented = null;
            Span<GlyphQuad> quads = text.Length > stackLimit
                ? (rented = ArrayPool<GlyphQuad>.Shared.Rent(text.Length))
                : stackalloc GlyphQuad[text.Length];
            int quadCount = 0;

            float measureX = position.X / scale;
            float measureY = position.Y / scale;

            fixed (StbTrueType.stbtt_bakedchar* cdataPtr = _cdata)
            {
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (c < 32 || c >= 256)
                        continue;

                    StbTrueType.stbtt_aligned_quad q = new StbTrueType.stbtt_aligned_quad();
                    StbTrueType.stbtt_GetBakedQuad(cdataPtr, _bitmapWidth, _bitmapHeight, c - 32, &measureX, &measureY, &q, 1);

                    float a = perChar ? Math.Clamp(charAlphas[i], 0f, 1f) : 1f;
                    if (a <= 0.001f)
                        continue;

                    float width = q.x1 - q.x0;
                    float height = q.y1 - q.y0;
                    Vector4 glyphColor = color;
                    glyphColor.W *= a;
                    quads[quadCount++] = new GlyphQuad
                    {
                        X = q.x0 * scale,
                        Y = q.y0 * scale,
                        W = width * scale,
                        H = height * scale,
                        U0 = q.s0,
                        V0 = q.t0,
                        U1 = q.s1,
                        V1 = q.t1,
                        Color = glyphColor
                    };
                }
            }

            if (quadCount > 0)
            {
                renderer.DrawGlyphQuads(_fontTexture, quads.Slice(0, quadCount));
                if (cacheable)
                {
                    if (_glyphRunCache.Count >= GlyphRunCacheLimit)
                        _glyphRunCache.Clear();
                    _glyphRunCache[runKey] = quads.Slice(0, quadCount).ToArray();
                }
            }
            if (rented != null)
                ArrayPool<GlyphQuad>.Shared.Return(rented);
        }

        private void DrawStringUnicode(Draw2D renderer, string text, Vector2 position, float scale, Vector4 color, ReadOnlySpan<float> charAlphas)
        {
            bool perChar = charAlphas.Length >= text.Length;
            EnsureGlyphs(text);

            const int stackLimit = 256;
            GlyphQuad[]? rented = null;
            Span<GlyphQuad> quads = text.Length > stackLimit
                ? (rented = ArrayPool<GlyphQuad>.Shared.Rent(text.Length))
                : stackalloc GlyphQuad[text.Length];
            int quadCount = 0;

            float penX = position.X / scale;
            float baselineY = position.Y / scale;

            for (int i = 0; i < text.Length; i++)
            {
                if (!TryGetCodepoint(text, ref i, out int codepoint))
                    continue;

                if (codepoint == '\n')
                {
                    penX = position.X / scale;
                    baselineY += Height;
                    continue;
                }

                if (!_glyphCache.TryGetValue(codepoint, out CachedGlyph g))
                    continue;

                float a = perChar ? Math.Clamp(charAlphas[i], 0f, 1f) : 1f;
                if (a <= 0.001f)
                {
                    penX += g.XAdvance;
                    continue;
                }

                Vector4 glyphColor = color;
                glyphColor.W *= a;
                quads[quadCount++] = new GlyphQuad
                {
                    X = (penX + g.XOff) * scale,
                    Y = (baselineY + g.YOff) * scale,
                    W = g.Width * scale,
                    H = g.Height * scale,
                    U0 = g.U0,
                    V0 = g.V0,
                    U1 = g.U1,
                    V1 = g.V1,
                    Color = glyphColor
                };

                penX += g.XAdvance;
            }

            if (quadCount > 0)
                renderer.DrawGlyphQuads(_fontTexture, quads.Slice(0, quadCount));
            if (rented != null)
                ArrayPool<GlyphQuad>.Shared.Return(rented);
        }

        public unsafe float DrawChar(Draw2D renderer, char c, Vector2 position, float scale, Vector4 color)
        {
            if (_unicodeMode)
            {
                string s = c.ToString();
                DrawStringUnicode(renderer, s, position, scale, color, ReadOnlySpan<float>.Empty);
                return MeasureString(s, scale).X;
            }

            if (c < 32 || c >= 256) return 0;

            float x = position.X / scale;
            float y = position.Y / scale;

            fixed (StbTrueType.stbtt_bakedchar* cdataPtr = _cdata)
            {
                StbTrueType.stbtt_aligned_quad q = new StbTrueType.stbtt_aligned_quad();
                StbTrueType.stbtt_GetBakedQuad(cdataPtr, _bitmapWidth, _bitmapHeight, c - 32, &x, &y, &q, 1);

                if (renderer != null)
                {
                    Span<GlyphQuad> quad = stackalloc GlyphQuad[1];
                    quad[0] = new GlyphQuad
                    {
                        X = q.x0 * scale,
                        Y = q.y0 * scale,
                        W = (q.x1 - q.x0) * scale,
                        H = (q.y1 - q.y0) * scale,
                        U0 = q.s0,
                        V0 = q.t0,
                        U1 = q.s1,
                        V1 = q.t1,
                        Color = color
                    };
                    renderer.DrawGlyphQuads(_fontTexture, quad);
                }
            }

            return (x * scale) - position.X;
        }

        /// <summary>Width of <paramref name="count"/> characters starting at <paramref name="start"/>, without allocating a slice.</summary>
        public float MeasureWidth(string? text, int start, int count, float scale)
        {
            if (string.IsNullOrEmpty(text) || count <= 0)
                return 0f;
            if (start < 0)
                start = 0;
            if (start >= text.Length)
                return 0f;
            int end = start + count;
            if (end > text.Length)
                end = text.Length;
            return _unicodeMode
                ? MeasureWidthUnicode(text, start, end, scale)
                : MeasureWidthLatin(text, start, end, scale);
        }

        private float MeasureWidthLatin(string text, int start, int end, float scale)
        {
            StbTrueType.stbtt_bakedchar[]? cdata = _cdata;
            if (cdata == null)
                return 0f;
            float x = 0f;
            for (int i = start; i < end; i++)
            {
                char c = text[i];
                if (c < 32 || c >= 256)
                    continue;
                x += cdata[c - 32].xadvance;
            }
            return x * scale;
        }

        private float MeasureWidthUnicode(string text, int start, int end, float scale)
        {
            float width = 0f;
            for (int i = start; i < end; i++)
            {
                if (!TryGetCodepoint(text, ref i, out int codepoint))
                    continue;
                if (codepoint == '\n')
                    break;
                if (codepoint < 32)
                    continue;
                if (!_glyphCache.TryGetValue(codepoint, out CachedGlyph g))
                {
                    RasterizeGlyph(codepoint);
                    if (!_glyphCache.TryGetValue(codepoint, out g))
                        continue;
                }
                width += g.XAdvance;
            }
            return width * scale;
        }

        public Vector2 MeasureString(string text, float scale)
        {
            if (_unicodeMode)
                return MeasureStringUnicode(text, scale);

            unsafe
            {
                float height = 0;
                float x = 0;
                float y = 0;

                fixed (StbTrueType.stbtt_bakedchar* cdataPtr = _cdata)
                {
                    for (int i = 0; i < text.Length; i++)
                    {
                        char c = text[i];
                        if (c < 32 || c >= 256) continue;

                        StbTrueType.stbtt_aligned_quad q = new StbTrueType.stbtt_aligned_quad();
                        StbTrueType.stbtt_GetBakedQuad(cdataPtr, _bitmapWidth, _bitmapHeight, c - 32, &x, &y, &q, 1);

                        float h = q.y1 - q.y0;
                        if (h > height) height = h;
                    }
                }

                return new Vector2(x * scale, height * scale);
            }
        }

        private Vector2 MeasureStringUnicode(string text, float scale)
        {
            EnsureGlyphs(text);

            float width = 0;
            float maxHeight = Height;

            for (int i = 0; i < text.Length; i++)
            {
                if (!TryGetCodepoint(text, ref i, out int codepoint))
                    continue;

                if (codepoint == '\n')
                    break;

                if (_glyphCache.TryGetValue(codepoint, out CachedGlyph g))
                {
                    width += g.XAdvance;
                    if (g.Height > maxHeight) maxHeight = g.Height;
                }
            }

            return new Vector2(width * scale, maxHeight * scale);
        }

        private void EnsureGlyphs(string text)
        {
            bool added = false;
            for (int i = 0; i < text.Length; i++)
            {
                if (!TryGetCodepoint(text, ref i, out int codepoint))
                    continue;
                if (codepoint < 32)
                    continue;
                if (!_glyphCache.ContainsKey(codepoint))
                {
                    RasterizeGlyph(codepoint, deferGpuUpload: true);
                    added = true;
                }
            }

            if (added)
                FlushAtlasToGpu();
        }

        private static bool TryGetCodepoint(string text, ref int index, out int codepoint)
        {
            char c = text[index];
            if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                codepoint = char.ConvertToUtf32(c, text[index + 1]);
                index++;
                return true;
            }

            if (char.IsLowSurrogate(c))
            {
                codepoint = 0;
                return false;
            }

            codepoint = c;
            return true;
        }

        private unsafe void RasterizeGlyph(int codepoint, bool deferGpuUpload = false)
        {
            if (_fontInfo.data == null || _glyphCache.ContainsKey(codepoint))
                return;

            int w = 0, h = 0, xoff = 0, yoff = 0, advance = 0;
            byte* bitmap = StbTrueType.stbtt_GetCodepointBitmap(_fontInfo, _scale, _scale, codepoint, &w, &h, &xoff, &yoff);
            try
            {
                StbTrueType.stbtt_GetCodepointHMetrics(_fontInfo, codepoint, &advance, null);
                float xAdvance = advance * _scale;

                if (bitmap == null || w <= 0 || h <= 0)
                {
                    _glyphCache[codepoint] = new CachedGlyph { XAdvance = xAdvance };
                    return;
                }

                if (!TryPackGlyph(w, h, out int atlasX, out int atlasY))
                {
                    GrowAtlas();
                    if (!TryPackGlyph(w, h, out atlasX, out atlasY))
                        throw new InvalidOperationException("Font atlas overflow — glyph too large for atlas.");
                }

                BlitGlyphToAtlas(bitmap, w, h, atlasX, atlasY);
                if (!deferGpuUpload)
                    FlushAtlasToGpu();

                float invW = 1f / _bitmapWidth;
                float invH = 1f / _bitmapHeight;
                _glyphCache[codepoint] = new CachedGlyph
                {
                    U0 = atlasX * invW,
                    V0 = atlasY * invH,
                    U1 = (atlasX + w) * invW,
                    V1 = (atlasY + h) * invH,
                    XOff = xoff,
                    YOff = yoff,
                    XAdvance = xAdvance,
                    Width = w,
                    Height = h
                };
            }
            finally
            {
                if (bitmap != null)
                    StbTrueType.stbtt_FreeBitmap(bitmap, null);
            }
        }

        private bool TryPackGlyph(int w, int h, out int atlasX, out int atlasY)
        {
            int paddedW = w + AtlasPad * 2;
            int paddedH = h + AtlasPad * 2;

            if (_atlasPenX + paddedW > _bitmapWidth)
            {
                _atlasPenX = 0;
                _atlasPenY += _atlasRowHeight;
                _atlasRowHeight = 0;
            }

            if (_atlasPenY + paddedH > _bitmapHeight)
            {
                atlasX = atlasY = 0;
                return false;
            }

            atlasX = _atlasPenX + AtlasPad;
            atlasY = _atlasPenY + AtlasPad;
            _atlasPenX += paddedW;
            if (paddedH > _atlasRowHeight)
                _atlasRowHeight = paddedH;
            return true;
        }

        private unsafe void BlitGlyphToAtlas(byte* bitmap, int w, int h, int atlasX, int atlasY)
        {
            for (int row = 0; row < h; row++)
            {
                int dstRow = (atlasY + row) * _bitmapWidth;
                int srcRow = row * w;
                for (int col = 0; col < w; col++)
                {
                    int dst = (dstRow + atlasX + col) * 4;
                    byte a = bitmap[srcRow + col];
                    _atlasRgba[dst + 0] = 255;
                    _atlasRgba[dst + 1] = 255;
                    _atlasRgba[dst + 2] = 255;
                    _atlasRgba[dst + 3] = a;
                }
            }
        }

        private void FlushAtlasToGpu()
        {
            // Full atlas upload: UpdateSubRegion is a no-op until PrepareVulkanTexture has run,
            // so on-demand CJK glyphs never reached the GPU (blank kanji with spacing gaps).
            _fontTexture.UpdateRgba8Pixels(_atlasRgba);
        }

        private void GrowAtlas()
        {
            int newSize = Math.Min(AtlasMaxSize, _bitmapWidth * 2);
            if (newSize == _bitmapWidth)
                throw new InvalidOperationException("Font atlas reached maximum size.");

            var oldGlyphs = new List<KeyValuePair<int, CachedGlyph>>(_glyphCache);
            _glyphCache.Clear();

            _bitmapWidth = newSize;
            _bitmapHeight = newSize;
            _atlasRgba = new byte[_bitmapWidth * (_bitmapHeight + WhiteBlockSize) * 4];
            SetupWhiteBlock(_atlasRgba, _bitmapWidth, _bitmapHeight);
            _atlasPenX = 0;
            _atlasPenY = 0;
            _atlasRowHeight = 0;

            _fontTexture.Dispose();
            _fontTexture = Tex2D.CreateUiIcon(_bitmapWidth, _bitmapHeight + WhiteBlockSize, _atlasRgba);

            foreach (var kv in oldGlyphs)
                RasterizeGlyph(kv.Key, deferGpuUpload: true);

            FlushAtlasToGpu();
        }
    }
}
