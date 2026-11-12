using Virtual3D.World;

namespace EngineTests.Facets;

/// <summary>World: procedural terrain heightmaps.</summary>
public static class TerrainTests
{
    private const string Area = "World.Terrain";

    private static float[] Generate(int w, int h, TerrainNoiseSettings settings)
    {
        var map = new float[w * h];
        TerrainNoise.FillHeightmap(map, w, h, 1000f, 1000f, settings);
        return map;
    }

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Heightmap values are finite", () =>
        {
            var map = Generate(64, 64, new TerrainNoiseSettings());
            Check.That(map.All(float.IsFinite), "every height is finite");
        });

        Catalog.Add(compliance, Area, "Heightmap is not flat", () =>
        {
            var map = Generate(64, 64, new TerrainNoiseSettings());
            Check.That(map.Max() - map.Min() > 1e-3f, $"height range {map.Max() - map.Min()}");
        });

        Catalog.Add(compliance, Area, "Default noise settings are within their documented ranges", () =>
        {
            var s = new TerrainNoiseSettings();
            Check.That(s.Scale > 0f, "scale is positive");
            Check.That(s.Octaves >= 1 && s.Octaves <= 8, "octaves in 1..8");
            Check.That(s.Persistence >= 0f && s.Persistence <= 1f, "persistence in [0, 1]");
        });

        Catalog.Add(integrity, Area, "Same seed and settings give the same terrain", () =>
        {
            var a = Generate(48, 48, new TerrainNoiseSettings { Seed = 7 });
            var b = Generate(48, 48, new TerrainNoiseSettings { Seed = 7 });
            Check.That(a.AsSpan().SequenceEqual(b), "identical output for identical input");
        });

        Catalog.Add(integrity, Area, "Different seeds give different terrain", () =>
        {
            var a = Generate(48, 48, new TerrainNoiseSettings { Seed = 1 });
            var b = Generate(48, 48, new TerrainNoiseSettings { Seed = 2 });
            Check.That(!a.AsSpan().SequenceEqual(b), "seeds 1 and 2 must differ");
        });

        Catalog.Add(integrity, Area, "Larger scale gives smoother terrain", () =>
        {
            // Mean neighbour difference relative to the height range, measured across a 2D map.
            float Roughness(float scale)
            {
                const int w = 128, h = 16;
                var map = Generate(w, h, new TerrainNoiseSettings { Scale = scale, Octaves = 1 });
                float sum = 0f;
                int n = 0;
                for (int y = 0; y < h; y++)
                    for (int x = 1; x < w; x++, n++)
                        sum += Math.Abs(map[y * w + x] - map[y * w + x - 1]);
                float range = map.Max() - map.Min();
                return range > 1e-6f ? sum / n / range : 0f;
            }
            Check.That(Roughness(400f) < Roughness(20f), "wide features change less between neighbours");
        });

        Catalog.Add(benchmarks, Area, "Heightmap generation, 256 x 256", () =>
        {
            var map = new float[256 * 256];
            var settings = new TerrainNoiseSettings();
            Bench.Measure("World.TerrainNoise.FillHeightmap.256", 4, () => TerrainNoise.FillHeightmap(map, 256, 256, 1000f, 1000f, settings), batches: 9);
        });
    }
}
