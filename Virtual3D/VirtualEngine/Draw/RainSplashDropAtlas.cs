using System;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Tiny round water speck for MGS2-style splash bursts (not a crown card).
    /// </summary>
    public static class RainSplashDropAtlas
    {
        public const int Size = 32;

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
                float r2 = u * u + v * v;
                float core = MathF.Exp(-r2 * 7.5f);
                float rim = MathF.Exp(-r2 * 3.2f);
                float lum = Math.Clamp(core * 1.15f + rim * 0.25f, 0f, 1f);
                float a = Math.Clamp(rim * 1.05f, 0f, 1f);
                int i = (y * n + x) * 4;
                rgba[i] = (byte)(lum * 175f);
                rgba[i + 1] = (byte)(lum * 195f);
                rgba[i + 2] = (byte)(lum * 215f);
                rgba[i + 3] = (byte)(a * 255f);
            }
            return rgba;
        }
    }
}
