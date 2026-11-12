using Virtual3D.Draw;

namespace EngineTests.Facets;

/// <summary>Animation: blend-space weights and pose blend selection (pure math, no GPU).</summary>
public static class AnimationTests
{
    private const string Area = "Animation";

    private static readonly Vector2[] Square = { new(0, 0), new(1, 0), new(0, 1), new(1, 1) };

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Blend weights are one exactly at a sample point", () =>
        {
            float[] w = AnimationBlender.ComputeBlendWeights(new Vector2(1, 0), Square);
            Check.That(AnimationBlender.IsExactSingleWeight(w), "single point owns the blend");
            Check.Equal(1, AnimationBlender.IndexOfDominantWeight(w), "dominant point index");
        });

        Catalog.Add(compliance, Area, "Blend weights sum to one inside the space", () =>
        {
            float[] w = AnimationBlender.ComputeBlendWeights(new Vector2(0.3f, 0.6f), Square);
            float sum = w.Sum();
            Check.That(Math.Abs(sum - 1f) < 1e-4f, $"weights sum to {sum}");
            Check.That(w.All(x => x >= -1e-6f), "no negative weights");
        });

        Catalog.Add(compliance, Area, "A mixed blend is not a single weight", () =>
        {
            float[] w = AnimationBlender.ComputeBlendWeights(new Vector2(0.5f, 0f), Square);
            Check.That(!AnimationBlender.IsExactSingleWeight(w), "midpoint mixes two points");
        });

        Catalog.Add(integrity, Area, "Dominant weight picks the largest value", () =>
        {
            Check.Equal(1, AnimationBlender.IndexOfDominantWeight(new float[] { 0.2f, 0.8f }), "second is dominant");
            Check.Equal(2, AnimationBlender.IndexOfDominantWeight(new float[] { 0.1f, 0.1f, 0.8f }), "third is dominant");
        });

        Catalog.Add(integrity, Area, "Weights vary smoothly across the space", () =>
        {
            float[] left = AnimationBlender.ComputeBlendWeights(new Vector2(0.49f, 0.5f), Square);
            float[] right = AnimationBlender.ComputeBlendWeights(new Vector2(0.51f, 0.5f), Square);
            for (int i = 0; i < Square.Length; i++)
                Check.That(Math.Abs(left[i] - right[i]) < 0.05f, $"point {i} jumps between nearby samples");
        });

        Catalog.Add(benchmarks, Area, "Blend weights for four points", () =>
        {
            var sample = new Vector2(0.37f, 0.61f);
            float sink = 0f;
            Bench.Measure("Animation.ComputeBlendWeights.4", 200_000, () => sink += AnimationBlender.ComputeBlendWeights(sample, Square)[0]);
            GC.KeepAlive(sink);
        });
    }
}
