using System;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Compact Garg/Nayar-style rain-streak atlas generated at runtime.
    /// 4 view columns × 4 lighting rows. Each cell is a motion-blurred oscillating
    /// drop: speckles, a smeared highlight, and a non-constant core (SIGGRAPH 2006).
    /// </summary>
    public static class RainStreakAtlas
    {
        public const int Cols = 4;
        public const int Rows = 4;
        public const int CellW = 32;
        public const int CellH = 128;

        private static Tex2D? _cached;

        public static Tex2D Get()
        {
            if (_cached != null)
                return _cached;
            _cached = new Tex2D(Cols * CellW, Rows * CellH, BuildRgba());
            // Fragments always sample lod 0 — skip mip generation cost/VRAM.
            _cached.GenerateMipmaps = false;
            return _cached;
        }

        private static byte[] BuildRgba()
        {
            int w = Cols * CellW;
            int h = Rows * CellH;
            var rgba = new byte[w * h * 4];

            for (int row = 0; row < Rows; row++)
            for (int col = 0; col < Cols; col++)
            {
                float viewSide = col / (float)(Cols - 1); // 0 = looking along fall, 1 = side-on
                int light = row; // 0 backlit, 1 sidelit, 2 overhead, 3 ambient
                float phase = col * 1.7f + row * 2.3f;

                for (int ly = 0; ly < CellH; ly++)
                for (int lx = 0; lx < CellW; lx++)
                {
                    float u = (lx + 0.5f) / CellW * 2f - 1f;
                    float t = (ly + 0.5f) / CellH;

                    float wobble = 0.035f * MathF.Sin(t * 17.4f + phase)
                        * (0.25f + 0.75f * (1f - t));
                    if (viewSide < 0.35f)
                        wobble *= 0.35f;
                    float u2 = u - wobble;

                    // Needle core: Garg streaks are motion-blurred drops, ~1–2 px wide.
                    float sharp = MathHelper.Lerp(110f, 55f, viewSide);
                    float core = MathF.Exp(-u2 * u2 * sharp);
                    float head = Smooth(t, 0f, 0.04f) * (1f - Smooth(t, 0.82f, 1f));

                    float speckle = 0f;
                    for (int k = 0; k < 5; k++)
                    {
                        float sy = Fract(t * (2.4f + k * 0.85f) + phase * 0.31f * (k + 1));
                        float blob = MathF.Exp(-Sq((sy - 0.5f) * 11f))
                            * MathF.Exp(-u2 * u2 * 36f);
                        speckle += blob * (0.18f + 0.08f * k);
                    }

                    float highlight = light switch
                    {
                        0 => core * (0.55f + 0.9f * MathF.Exp(-Sq(u2 + 0.12f) * 18f)),
                        1 => core * MathF.Exp(-Sq(u2 - 0.28f) * 22f) * 1.35f,
                        2 => core * (0.22f + 0.4f * (1f - t)),
                        _ => core * 0.18f
                    };

                    float lum = core * head * (0.22f + highlight * 0.70f + speckle * 0.55f);
                    lum = Math.Clamp(lum, 0f, 1.2f);
                    float a = Math.Clamp(core * head * 1.05f, 0f, 1f);

                    int px = col * CellW + lx;
                    int py = row * CellH + ly;
                    int i = (py * w + px) * 4;
                    byte v = (byte)Math.Clamp(lum * 160f, 0f, 255f);
                    rgba[i] = v;
                    rgba[i + 1] = (byte)Math.Clamp(highlight * 180f, 0f, 255f);
                    rgba[i + 2] = (byte)Math.Clamp(speckle * 220f, 0f, 255f);
                    rgba[i + 3] = (byte)(a * 255f);
                }
            }

            return rgba;
        }

        private static float Smooth(float x, float a, float b)
        {
            float t = Math.Clamp((x - a) / Math.Max(1e-5f, b - a), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        private static float Fract(float x) => x - MathF.Floor(x);
        private static float Sq(float x) => x * x;
    }
}
