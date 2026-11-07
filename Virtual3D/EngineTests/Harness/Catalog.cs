using EngineTests.Facets;

namespace EngineTests;

/// <summary>Registration point for the three engine test sets.</summary>
public static class Catalog
{
    /// <summary>API contracts: what each facet promises.</summary>
    public static readonly List<TestCase> Compliance = new();

    /// <summary>Golden values, round trips and invariants over realistic data.</summary>
    public static readonly List<TestCase> Integrity = new();

    /// <summary>Timings of the hot paths in each facet.</summary>
    public static readonly List<TestCase> Benchmarks = new();

    public static void Add(List<TestCase> list, string area, string name, Action run)
        => list.Add(new TestCase { Area = area, Name = name, Run = run });

    public static void RegisterAll()
    {
        if (Compliance.Count > 0)
            return;
        CoreTests.Register(Compliance, Integrity, Benchmarks);
        EcsTests.Register(Compliance, Integrity, Benchmarks);
        GraphsTests.Register(Compliance, Integrity, Benchmarks);
        AiTests.Register(Compliance, Integrity, Benchmarks);
        AudioTests.Register(Compliance, Integrity, Benchmarks);
        InputTests.Register(Compliance, Integrity, Benchmarks);
        IoTests.Register(Compliance, Integrity, Benchmarks);
        ScriptingTests.Register(Compliance, Integrity, Benchmarks);
        StatesTests.Register(Compliance, Integrity, Benchmarks);
        VideoTests.Register(Compliance, Integrity, Benchmarks);
        WorldTests.Register(Compliance, Integrity, Benchmarks);
        AnimationTests.Register(Compliance, Integrity, Benchmarks);
        GraphicsTests.Register(Compliance, Integrity, Benchmarks);
        CullingTests.Register(Compliance, Integrity, Benchmarks);
        LightingTests.Register(Compliance, Integrity, Benchmarks);
        SkyTests.Register(Compliance, Integrity, Benchmarks);
        PostProcessingTests.Register(Compliance, Integrity, Benchmarks);
        TerrainTests.Register(Compliance, Integrity, Benchmarks);
        NavigationTests.Register(Compliance, Integrity, Benchmarks);
        WeatherAndParticlesTests.Register(Compliance, Integrity, Benchmarks);
        RenderOutputTests.Register(Compliance, Integrity, Benchmarks);
        AssetImportTests.Register(Compliance, Integrity, Benchmarks);
        GameGraphTests.Register(Compliance, Integrity, Benchmarks);
        MeshAndMaterialTests.Register(Compliance, Integrity, Benchmarks);
        UpdateBenchmarks.Register(Compliance, Integrity, Benchmarks);
        RenderBenchmarks.Register(Compliance, Integrity, Benchmarks);
        SectionBenchmarks.Register(Compliance, Integrity, Benchmarks);
    }
}
