using System;
using Virtual3D.Core;

namespace Virtual3D.World
{
    /// <summary>
    /// Settings controlling fractional Brownian motion (fBm) layered Perlin noise.
    /// All properties are plain floats/ints so they can be bound to editor number inputs.
    /// </summary>
    public class TerrainNoiseSettings
    {
        /// <summary>Seed for the permutation table. Different seeds give different terrain shapes.</summary>
        public int Seed { get; set; } = 42;

        /// <summary>
        /// World-space distance (in the same units as WorldWidth/WorldDepth) over which one period
        /// of the base-frequency noise repeats.  Larger = smoother, broader features.
        /// </summary>
        public float Scale { get; set; } = 100f;

        /// <summary>Number of noise octaves stacked on top of each other (1..8).</summary>
        public int Octaves { get; set; } = 4;

        /// <summary>
        /// How much each successive octave contributes relative to the previous one (0..1).
        /// 0.5 = each octave is half the amplitude of the one before it.
        /// </summary>
        public float Persistence { get; set; } = 0.5f;

        /// <summary>
        /// Frequency multiplier between successive octaves (1..4).
        /// 2.0 doubles the frequency each octave, adding finer detail.
        /// </summary>
        public float Lacunarity { get; set; } = 2.0f;

        /// <summary>World-space X offset applied before sampling; shifts the noise pattern.</summary>
        public float OffsetX { get; set; } = 0f;

        /// <summary>World-space Z offset applied before sampling; shifts the noise pattern.</summary>
        public float OffsetZ { get; set; } = 0f;
    }

    /// <summary>
    /// 2D Perlin noise with fBm (fractional Brownian motion) layering.
    ///
    /// The core noise function uses Ken Perlin's improved algorithm (2002):
    ///   - 256-entry permutation table (seeded with Fisher-Yates shuffle)
    ///   - 8-direction gradient set
    ///   - 5th-degree fade curve: 6t^5 - 15t^4 + 10t^3
    ///
    /// Output from <see cref="Sample"/> is in approximately [-1, 1].
    /// Output from <see cref="FillHeightmap"/> is remapped to [0, 1] and clamped.
    /// </summary>
    public static class TerrainNoise
    {
        // 8 unit-length 2-D gradient directions (stored as x,y pairs).
        private static readonly float[] _gx = { 1f, -1f,  1f, -1f, 1f, -1f,  0f,  0f };
        private static readonly float[] _gy = { 1f,  1f, -1f, -1f, 0f,  0f,  1f, -1f };

        // -----------------------------------------------------------------------
        // Public API

        /// <summary>
        /// Fills <paramref name="heightmap"/> with fBm Perlin noise values in [0, 1].
        /// </summary>
        /// <param name="heightmap">Row-major output array, length = width * height.</param>
        /// <param name="width">Number of columns in the heightmap.</param>
        /// <param name="height">Number of rows in the heightmap.</param>
        /// <param name="worldW">World-space width (X extent) of the terrain.</param>
        /// <param name="worldD">World-space depth (Z extent) of the terrain.</param>
        /// <param name="s">Noise settings.</param>
        public static void FillHeightmap(float[] heightmap, int width, int height,
                                         float worldW, float worldD, TerrainNoiseSettings s)
        {
            if (s.Scale <= 0f) s = new TerrainNoiseSettings { Scale = 1f };

            int[] perm = BuildPermutation(s.Seed);
            float invScale = 1f / Math.Max(s.Scale, 0.001f);
            int octaves = Math.Clamp(s.Octaves, 1, 8);
            float persistence = Math.Clamp(s.Persistence, 0.001f, 1f);
            float lacunarity = Math.Clamp(s.Lacunarity, 1f, 8f);

            // Each sample depends only on its own position, so rows are independent and run in parallel.
            // The output is identical to the sequential loop.
            EngineJobSystem.ParallelFor(height, z =>
            {
                for (int x = 0; x < width; x++)
                {
                    // World-space position
                    float wx = (float)x / (width  - 1) * worldW + s.OffsetX;
                    float wz = (float)z / (height - 1) * worldD + s.OffsetZ;

                    float value = FBM(wx * invScale, wz * invScale,
                                      octaves, persistence, lacunarity, perm);

                    // Remap from approx [-1, 1] to [0, 1]
                    heightmap[z * width + x] = Math.Clamp((value + 1f) * 0.5f, 0f, 1f);
                }
            }, minCount: 1);
        }

        /// <summary>
        /// Generates a grayscale RGBA8 preview texture of the noise for a given set of settings.
        /// The preview samples noise at <paramref name="previewW"/> × <paramref name="previewH"/>
        /// points spread over a 1:1 aspect region.
        /// </summary>
        /// <returns>RGBA8 byte array (4 bytes per pixel, length = previewW * previewH * 4).</returns>
        public static byte[] GeneratePreviewRGBA(int previewW, int previewH,
                                                  TerrainNoiseSettings s)
        {
            var scratch = new float[previewW * previewH];
            // Use a 1:1 square world region for the preview so it looks balanced
            FillHeightmap(scratch, previewW, previewH, s.Scale * 2f, s.Scale * 2f, s);

            var bytes = new byte[previewW * previewH * 4];
            for (int i = 0; i < scratch.Length; i++)
            {
                byte v = (byte)(Math.Clamp(scratch[i], 0f, 1f) * 255f);
                int b = i * 4;
                bytes[b]     = v;   // R
                bytes[b + 1] = v;   // G
                bytes[b + 2] = v;   // B
                bytes[b + 3] = 255; // A
            }
            return bytes;
        }

        // -----------------------------------------------------------------------
        // Internal helpers

        /// <summary>Builds a doubled (512-entry) seeded permutation table.</summary>
        private static int[] BuildPermutation(int seed)
        {
            var p = new int[256];
            for (int i = 0; i < 256; i++) p[i] = i;

            var rng = new Random(seed);
            for (int i = 255; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (p[i], p[j]) = (p[j], p[i]);
            }

            // Double to avoid overflow in lookup
            var doubled = new int[512];
            for (int i = 0; i < 512; i++) doubled[i] = p[i & 255];
            return doubled;
        }

        /// <summary>
        /// fBm: layer <paramref name="octaves"/> octaves of Perlin noise at increasing
        /// frequency and decreasing amplitude.  Output is normalised by the sum of amplitudes
        /// so the result stays in approximately [-1, 1].
        /// </summary>
        private static float FBM(float x, float y,
                                  int octaves, float persistence, float lacunarity,
                                  int[] perm)
        {
            float value    = 0f;
            float amplitude = 1f;
            float frequency = 1f;
            float maxValue  = 0f;

            for (int i = 0; i < octaves; i++)
            {
                value    += Noise2D(x * frequency, y * frequency, perm) * amplitude;
                maxValue += amplitude;
                amplitude *= persistence;
                frequency *= lacunarity;
            }

            return maxValue > 0f ? value / maxValue : 0f;
        }

        /// <summary>
        /// Perlin improved-noise sample at (x, y).  Output is in approximately [-0.71, 0.71]
        /// for a single octave with the improved-gradient set.
        /// </summary>
        private static float Noise2D(float x, float y, int[] p)
        {
            // Integer cell
            int X = ((int)MathF.Floor(x)) & 255;
            int Y = ((int)MathF.Floor(y)) & 255;

            // Fractional part
            float fx = x - MathF.Floor(x);
            float fy = y - MathF.Floor(y);

            // Fade curves
            float u = Fade(fx);
            float v = Fade(fy);

            // Permutation hash corners
            int aa = p[p[X    ] + Y    ];
            int ba = p[p[X + 1] + Y    ];
            int ab = p[p[X    ] + Y + 1];
            int bb = p[p[X + 1] + Y + 1];

            // Bilinearly interpolate gradient contributions
            float x1 = Lerp(Grad2D(aa, fx,       fy    ),
                            Grad2D(ba, fx - 1f,   fy    ), u);
            float x2 = Lerp(Grad2D(ab, fx,       fy - 1f),
                            Grad2D(bb, fx - 1f,   fy - 1f), u);
            return Lerp(x1, x2, v);
        }

        // Ken Perlin's improved fade: 6t^5 - 15t^4 + 10t^3
        private static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);

        private static float Lerp(float a, float b, float t) => a + t * (b - a);

        private static float Grad2D(int hash, float x, float y)
        {
            int h = hash & 7; // select one of 8 gradient directions
            return _gx[h] * x + _gy[h] * y;
        }
    }
}
