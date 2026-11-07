namespace Draw2DTests;

/// <summary>Registration point for the three Draw2D test sets.</summary>
public static class Catalog
{
    /// <summary>Errors and state: calls succeed, stacks balance, output is deterministic.</summary>
    public static readonly List<TestCase> Compliance = new();

    /// <summary>Correctness: pixels checked where each method must draw, with a screenshot for review.</summary>
    public static readonly List<TestCase> Integrity = new();

    /// <summary>Performance: batched timings per type of Draw2D output.</summary>
    public static readonly List<TestCase> Benchmarks = new();

    public static void RegisterAll()
    {
        if (Compliance.Count > 0)
            return;
        DrawComplianceTests.Register(Compliance);
        DrawIntegrityTests.Register(Integrity);
        DrawBatchBenchmarks.Register(Benchmarks);
    }
}
