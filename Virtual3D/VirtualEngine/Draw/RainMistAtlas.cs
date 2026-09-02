using System;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Soft scrolling spray blob for ground-hugging rain mist (Sheehan / Niagara-style).
    /// </summary>
    public static class RainMistAtlas
    {
        public const int Size = 128;

        private static Tex2D? _cached;

        public static Tex2D Get()
        {
            if (_cached != null)
                return _cached;
            _cached = new Tex2D(Size, Size, BuildRgba());
            _cached.GenerateMipmaps = true;
            return _cached;
        }

        private static byte[] BuildRgba()
        {
            int n = Size;
            var rgba = new byte[n * n * 4];
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = (x + 0.5f) / n * 2f - 1f;
                float v = (y + 0.5f) / n * 2f - 1f;
                float r = MathF.Sqrt(u * u + v * v);
                float radial = Math.Clamp(1f - Smooth(r, 0.12f, 0.92f), 0f, 1f);
                float n0 = Fbm(u * 1.8f + 2.1f, v * 1.8f - 0.7f);
                float n1 = Fbm(u * 3.6f - 1.4f, v * 3.6f + 3.3f);
                float lum = radial * (0.35f + 0.65f * n0) * (0.55f + 0.45f * n1);
                lum = Math.Clamp(lum, 0f, 1f);
                float a = Math.Clamp(radial * (0.25f + 0.75f * n0), 0f, 1f);
                int i = (y * n + x) * 4;
                rgba[i] = (byte)(lum * 255f);
                rgba[i + 1] = (byte)(lum * 255f);
                rgba[i + 2] = (byte)(lum * 255f);
                rgba[i + 3] = (byte)(a * 255f);
            }
            return rgba;
        }

        private static float Smooth(float t, float a, float b)
        {
            float x = Math.Clamp((t - a) / Math.Max(1e-5f, b - a), 0f, 1f);
            return x * x * (3f - 2f * x);
        }

        private static float Fbm(float x, float y)
        {
            float s = 0f;
            float a = 0.55f;
            float f = 1f;
            for (int i = 0; i < 4; i++)
            {
                s += a * ValueNoise(x * f, y * f);
                a *= 0.5f;
                f *= 2.03f;
            }
            return Math.Clamp(s, 0f, 1f);
        }

        private static float ValueNoise(float x, float y)
        {
            int x0 = (int)MathF.Floor(x);
            int y0 = (int)MathF.Floor(y);
            float tx = x - x0;
            float ty = y - y0;
            tx = tx * tx * (3f - 2f * tx);
            ty = ty * ty * (3f - 2f * ty);
            float a = Hash(x0, y0);
            float b = Hash(x0 + 1, y0);
            float c = Hash(x0, y0 + 1);
            float d = Hash(x0 + 1, y0 + 1);
            return MathHelper.Lerp(MathHelper.Lerp(a, b, tx), MathHelper.Lerp(c, d, tx), ty);
        }

        private static float Hash(int x, int y)
        {
            uint h = unchecked((uint)(x * 374761393 + y * 668265263));
            h = (h ^ (h >> 13)) * 1274126177u;
            return (h ^ (h >> 16)) / 4294967295f;
        }
    }
}
