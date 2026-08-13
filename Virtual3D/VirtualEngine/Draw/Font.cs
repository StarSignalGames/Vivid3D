using OpenTK.Mathematics;
using StbTrueTypeSharp;
using System.IO;
using System;

namespace Virtual3D.Draw
{
    public class Font
    {
        private Tex2D _fontTexture;
        private StbTrueType.stbtt_bakedchar[] _cdata;
        private int _bitmapWidth = 512;
        private int _bitmapHeight = 512;
        private float _pixelHeight;

        public float Ascent { get; private set; }
        public float Height { get; private set; }
        /// <summary>Baked pixel height used when this font atlas was generated.</summary>
        public float PixelHeight => _pixelHeight;

        public Font(string path, float pixelHeight = 32.0f) : this(File.ReadAllBytes(path), pixelHeight)
        {
        }

        public Font(byte[] ttfData, float pixelHeight = 32.0f)
        {
            _pixelHeight = pixelHeight;
            byte[] bitmap = new byte[_bitmapWidth * _bitmapHeight];
            _cdata = new StbTrueType.stbtt_bakedchar[224]; // ASCII 32..255

            StbTrueType.stbtt_BakeFontBitmap(ttfData, 0, pixelHeight, bitmap, _bitmapWidth, _bitmapHeight, 32, 224, _cdata);

            // Calculate Ascent and Height from baked chars
            float minY = 0;
            float maxY = 0;
            for (int i = 0; i < _cdata.Length; i++)
            {
                var c = _cdata[i];
                // yoff is top relative to baseline (negative)
                if (c.yoff < minY) minY = c.yoff;
                // yoff + (y1 - y0) is bottom relative to baseline
                float bottom = c.yoff + (c.y1 - c.y0);
                if (bottom > maxY) maxY = bottom;
            }
            Ascent = -minY;
            Height = maxY - minY;

            // Convert alpha bitmap to RGBA
            byte[] rgba = new byte[_bitmapWidth * _bitmapHeight * 4];
            for (int i = 0; i < bitmap.Length; i++)
            {
                rgba[i * 4 + 0] = 255;
                rgba[i * 4 + 1] = 255;
                rgba[i * 4 + 2] = 255;
                rgba[i * 4 + 3] = bitmap[i];
            }

            _fontTexture = new Tex2D(_bitmapWidth, _bitmapHeight, rgba);
        }

        public unsafe void DrawString(Draw2D renderer, string text, Vector2 position, float scale, Vector4 color)
        {
            DrawString(renderer, text, position, scale, color, ReadOnlySpan<float>.Empty);
        }

        /// <summary>
        /// Draws <paramref name="text"/>; when <paramref name="charAlphas"/> length covers the string,
        /// each glyph's alpha is multiplied by the matching entry (layout still advances for alpha 0).
        /// </summary>
        public unsafe void DrawString(Draw2D renderer, string text, Vector2 position, float scale, Vector4 color, ReadOnlySpan<float> charAlphas)
        {
            if (renderer == null || string.IsNullOrEmpty(text))
                return;

            bool perChar = charAlphas.Length >= text.Length;
            const int stackLimit = 256;
            GlyphQuad[]? rented = text.Length > stackLimit ? new GlyphQuad[text.Length] : null;
            Span<GlyphQuad> quads = rented != null ? rented : stackalloc GlyphQuad[text.Length];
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
                renderer.DrawGlyphQuads(_fontTexture, quads.Slice(0, quadCount));
        }

        public unsafe float DrawChar(Draw2D renderer, char c, Vector2 position, float scale, Vector4 color)
        {
            if (c < 32 || c >= 256) return 0;

            float x = position.X / scale; // Stb works in unscaled units internally
            float y = position.Y / scale;

            fixed (StbTrueType.stbtt_bakedchar* cdataPtr = _cdata)
            {
                StbTrueType.stbtt_aligned_quad q = new StbTrueType.stbtt_aligned_quad();
                StbTrueType.stbtt_GetBakedQuad(cdataPtr, _bitmapWidth, _bitmapHeight, c - 32, &x, &y, &q, 1);

                float width = q.x1 - q.x0;
                float height = q.y1 - q.y0;

                if (renderer != null)
                {
                    Span<GlyphQuad> quad = stackalloc GlyphQuad[1];
                    quad[0] = new GlyphQuad
                    {
                        X = q.x0 * scale,
                        Y = q.y0 * scale,
                        W = width * scale,
                        H = height * scale,
                        U0 = q.s0,
                        V0 = q.t0,
                        U1 = q.s1,
                        V1 = q.t1,
                        Color = color
                    };
                    renderer.DrawGlyphQuads(_fontTexture, quad);
                }
            }

            return (x * scale) - position.X; // Return the horizontal advance
        }

        public unsafe Vector2 MeasureString(string text, float scale)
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
}
