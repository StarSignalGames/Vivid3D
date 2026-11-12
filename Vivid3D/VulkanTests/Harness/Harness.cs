namespace VulkanTests;

/// <summary>Registration point for every Vulkan-level compliance test, benchmark and stress run.</summary>
public static class Catalog
{
    public static readonly List<TestCase> Compliance = new();
    public static readonly List<TestCase> Benchmarks = new();
    /// <summary>Mass-use tests: each feature repeated many times, to expose costs that single runs hide.</summary>
    public static readonly List<TestCase> Stress = new();

    /// <summary>Adds the test areas. Each area lives in its own file and registers itself here.</summary>
    public static void RegisterAll()
    {
        if (Compliance.Count > 0)
            return;
        DeviceTests.Register(Compliance);
        TextureTests.Register(Compliance);
        WindowTests.Register(Compliance);
        PoolAndSettingsTests.Register(Compliance);
        CoverageTests.Register(Compliance);
        SyncTests.Register(Compliance);
        DescriptorTests.Register(Compliance);
        RemainingTests.Register(Compliance);
        TextureBenchmarks.Register(Benchmarks);
        WindowBenchmarks.Register(Benchmarks);
        StressTests.Register(Stress);
    }
}