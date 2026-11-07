using Virtual3D.World;

namespace EngineTests.Facets;

/// <summary>World: keyframe easing and interpolation used by cinematic tracks.</summary>
public static class WorldTests
{
    private const string Area = "World";

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Easing returns 0 at start and 1 at end", () =>
        {
            foreach (EasingType type in Enum.GetValues<EasingType>())
            {
                if (type is EasingType.Step or EasingType.Hold)
                    continue; // cut easings hold their value until the next key
                Check.That(Math.Abs(Easing.Evaluate(type, 0f)) < 1e-4f, $"{type} at t=0");
                Check.That(Math.Abs(Easing.Evaluate(type, 1f) - 1f) < 1e-4f, $"{type} at t=1");
            }
        });

        Catalog.Add(compliance, Area, "Linear interpolation of vectors is the midpoint at 0.5", () =>
        {
            var a = new Vector3(0, 2, -4);
            var b = new Vector3(4, 6, 8);
            Check.Equal(new Vector3(2, 4, 2), Easing.Lerp(a, b, 0.5f, EasingType.Linear), "Vector3 midpoint");
            Check.Equal(3f, Easing.Lerp(2f, 4f, 0.5f, EasingType.Linear), "float midpoint");
        });

        Catalog.Add(compliance, Area, "Interpolation returns the endpoints exactly", () =>
        {
            var a = new Vector2(1, 1);
            var b = new Vector2(5, -3);
            Check.Equal(a, Easing.Lerp(a, b, 0f, EasingType.EaseInOutCubic), "t=0 endpoint");
            Check.Equal(b, Easing.Lerp(a, b, 1f, EasingType.EaseInOutCubic), "t=1 endpoint");
        });

        Catalog.Add(integrity, Area, "In-out easings are monotonic", () =>
        {
            foreach (EasingType type in new[] { EasingType.EaseInOutQuad, EasingType.EaseInOutCubic, EasingType.EaseInOutSine, EasingType.EaseInOutExpo })
            {
                float prev = Easing.Evaluate(type, 0f);
                for (int i = 1; i <= 200; i++)
                {
                    float v = Easing.Evaluate(type, i / 200f);
                    Check.That(v >= prev - 1e-6f, $"{type} decreases at step {i}");
                    prev = v;
                }
            }
        });

        Catalog.Add(integrity, Area, "Ease-in curves stay below the linear value", () =>
        {
            foreach (float t in new[] { 0.25f, 0.5f, 0.75f })
                Check.That(Easing.Evaluate(EasingType.EaseInQuad, t) < t, $"EaseInQuad at {t}");
        });

        Catalog.Add(benchmarks, Area, "Vector3 keyframe interpolation", () =>
        {
            var a = new Vector3(0, 0, 0);
            var b = new Vector3(1, 2, 3);
            Vector3 sink = default;
            Bench.Measure("World.Easing.Lerp.Vector3", 1_000_000, () => sink += Easing.Lerp(a, b, 0.37f, EasingType.EaseInOutCubic));
            GC.KeepAlive(sink);
        });
    }
}
