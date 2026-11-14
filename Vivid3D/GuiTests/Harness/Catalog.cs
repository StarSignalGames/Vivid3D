namespace GuiTests;

/// <summary>Registration point for the three GUI test sets.</summary>
public static class Catalog
{
    /// <summary>Errors, state and layout invariants.</summary>
    public static readonly List<TestCase> Compliance = new();

    /// <summary>Pixels and screenshots of widgets.</summary>
    public static readonly List<TestCase> Integrity = new();

    /// <summary>Widget and layout timings.</summary>
    public static readonly List<TestCase> Benchmarks = new();

    public static void RegisterAll()
    {
        if (Compliance.Count > 0)
            return;
        WidgetComplianceTests.Register(Compliance);
        LayoutComplianceTests.Register(Compliance);
        WidgetIntegrityTests.Register(Integrity);
        MoreWidgetTests.Register(Compliance);
        CullingTests.Register(Integrity);
        WidgetBenchmarks.Register(Benchmarks);
        PropertiesEditorBench.Register(Benchmarks);
        PropertiesBreakdown.Register(Benchmarks);
        PropertiesDump.Register(Compliance);
        PropertiesDumpAll.Register(Compliance);
        PropertiesEditorBench.RegisterCompliance(Compliance);
    }
}

