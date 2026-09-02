using System;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Side-on Worthington splash flipbook (ATI Toy Shop / Niagara / Sheehan).
    /// 4 variation columns × 8 time frames. Camera-facing ground quads sample this;
    /// it is not a gaussian blob, ring, or filled U bowl.
    /// </summary>
    public static class RainSplashFlipbook
    {
        public const int Cols = 4;
        public const int Rows = 8;
        public const int Cell = 96;

        private static Tex2D? _cached;

        public static Tex2D Get()
        {
            if (_cached != null)
                return _cached;
            // No mips: a spritesheet must not blend adjacent frames at distance.
            _cached = Tex2D.CreateUiIcon(Cols * Cell, Rows * Cell, BuildRgba());
            _cached.IsGuiPreview = false;
            _cached.GenerateMipmaps = false;
            return _cached;
        }

        private static byte[] BuildRgba()
        {
            int w = Cols * Cell;
            int h = Rows * Cell;
            var rgba = new byte[w * h * 4];

            for (int row = 0; row < Rows; row++)
            {
                float t = row / (float)Math.Max(1, Rows - 1);
                for (int col = 0; col < Cols; col++)
                {
                    float seed = 1.7f + col * 4.13f + col * col * 0.31f;
                    for (int ly = 0; ly < Cell; ly++)
                    for (int lx = 0; lx < Cell; lx++)
                    {
                        float x = (lx + 0.5f) / Cell * 2f - 1f;
                        float y = 1f - (ly + 0.5f) / Cell;
                        SplashPixel(x, y, t, seed, out float lum, out float a);

                        int px = col * Cell + lx;
                        int py = row * Cell + ly;
                        int i = (py * w + px) * 4;
                        rgba[i] = (byte)Math.Clamp(lum * 210f, 0f, 255f);
                        rgba[i + 1] = (byte)Math.Clamp(lum * 226f, 0f, 255f);
                        rgba[i + 2] = (byte)Math.Clamp(lum * 242f, 0f, 255f);
                        rgba[i + 3] = (byte)Math.Clamp(a * 255f, 0f, 255f);
                    }
                }
            }

            return rgba;
        }

        /// <summary>
        /// Side view: x = -1..1, y = 0 ground .. 1 top, t = 0..1 lifetime.
        /// Distinct crown fingers + round droplets (Edgerton / milk-drop), not a bowl silhouette.
        /// </summary>
        private static void SplashPixel(float x, float y, float t, float seed, out float lum, out float a)
        {
            float grow = Smooth(t, 0f, 0.10f);
            float fade = 1f - Smooth(t, 0.62f, 1f);
            float env = grow * fade;
            if (env < 0.01f)
            {
                lum = 0f;
                a = 0f;
                return;
            }

            int nFingers = 5 + (int)(Hash01(seed + 0.17f) * 3f);
            float acc = 0f;
            float spec = 0f;

            float mound = (1f - Smooth(t, 0.18f, 0.55f)) * env;
            acc = Math.Max(acc, SoftDisk(x, y, 0.02f * (Hash01(seed) - 0.5f), 0.05f, 0.16f, 0.07f, 3.2f) * mound);

            for (int i = 0; i < nFingers; i++)
            {
                float fi = (i + 0.5f) / nFingers;
                float ang = -1.05f + 2.10f * fi;
                ang += (Hash01(seed + i * 1.71f) - 0.5f) * 0.38f;
                float delay = Hash01(seed + i + 2.4f) * 0.08f;
                float localT = Math.Clamp((t - delay) / Math.Max(1e-3f, 1f - delay), 0f, 1f);
                float length = (0.10f + 0.78f * MathF.Pow(localT, 0.55f))
                    * (0.62f + 0.55f * Hash01(seed + i + 9.2f));
                length *= 0.55f + 0.45f * MathF.Abs(MathF.Sin(ang + 0.2f));
                float thick0 = 0.052f * (1f - 0.45f * t) * (0.75f + 0.5f * Hash01(seed + i + 3.3f));
                float thick1 = 0.017f * (1f - 0.35f * t);
                float tipX = MathF.Sin(ang) * length * 0.95f;
                float tipY = 0.06f + MathF.Abs(MathF.Cos(ang * 0.35f)) * length;
                acc = Math.Max(acc, Capsule(x, y, 0f, 0.045f, tipX, tipY, thick0, thick1) * env);

                float fly = Smooth(t, 0.22f, 0.85f);
                float grav = 0.55f * Sq(Math.Max(0f, t - 0.28f));
                float dx = tipX + MathF.Sin(ang) * fly * (0.08f + 0.22f * Hash01(seed + i + 14f));
                float dy = tipY + fly * 0.18f - grav;
                if (dy > 0.02f)
                {
                    float rad = (0.048f - 0.022f * t) * (0.7f + 0.6f * Hash01(seed + i + 21f));
                    acc = Math.Max(acc, SoftDisk(x, y, dx, dy, rad, rad * 0.92f, 3.6f) * env * (0.75f + 0.25f * (1f - t)));
                    spec = Math.Max(spec, SoftDisk(x, y, dx, dy - rad * 0.28f, rad * 0.35f, rad * 0.22f, 6f) * env);
                }

                if (Hash01(seed + i + 40f) > 0.42f)
                {
                    float sfly = Smooth(t, 0.30f, 0.9f);
                    float sx = dx + (Hash01(seed + i + 50f) - 0.5f) * 0.18f * sfly;
                    float sy = dy + 0.04f * sfly - grav * 0.6f;
                    if (sy > 0.02f)
                    {
                        float sr = 0.018f + 0.012f * Hash01(seed + i + 61f);
                        acc = Math.Max(acc, SoftDisk(x, y, sx, sy, sr, sr, 4f) * env * 0.85f);
                    }
                }
            }

            float jet = Smooth(t, 0.18f, 0.38f) * (1f - Smooth(t, 0.55f, 0.85f));
            float jh = 0.12f + 0.55f * Smooth(t, 0.18f, 0.5f);
            float jx = 0.02f * (Hash01(seed + 70f) - 0.5f);
            acc = Math.Max(acc, Capsule(x, y, 0.01f, 0.04f, jx, jh, 0.028f, 0.012f) * jet * env);

            a = Math.Clamp(acc * 1.15f, 0f, 1f);
            lum = a * (0.62f + spec * 0.42f);
        }

        private static float Capsule(float px, float py, float ax, float ay, float bx, float by, float r0, float r1)
        {
            float abx = bx - ax;
            float aby = by - ay;
            float apx = px - ax;
            float apy = py - ay;
            float ab2 = abx * abx + aby * aby;
            float t = ab2 < 1e-8f ? 0f : Math.Clamp((apx * abx + apy * aby) / ab2, 0f, 1f);
            float qx = ax + abx * t;
            float qy = ay + aby * t;
            float rad = r0 + (r1 - r0) * t;
            float d = MathF.Sqrt((px - qx) * (px - qx) + (py - qy) * (py - qy));
            return Math.Max(0f, 1f - d / Math.Max(rad, 1e-5f));
        }

        private static float SoftDisk(float px, float py, float cx, float cy, float rx, float ry, float k)
        {
            float dx = (px - cx) / Math.Max(rx, 1e-5f);
            float dy = (py - cy) / Math.Max(ry, 1e-5f);
            return MathF.Exp(-(dx * dx + dy * dy) * k);
        }

        private static float Smooth(float x, float a, float b)
        {
            float t = Math.Clamp((x - a) / Math.Max(1e-5f, b - a), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        private static float Hash01(float n)
        {
            float x = MathF.Sin(n * 127.1f + 311.7f) * 43758.5453f;
            return x - MathF.Floor(x);
        }

        private static float Sq(float x) => x * x;
    }
}
