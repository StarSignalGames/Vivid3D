using Virtual3D.Graphs;
using Virtual3D.UI;

namespace EngineTests.Facets;

/// <summary>Graphs: logic node arithmetic, logic graph file naming and node registry.</summary>
public static class GraphsTests
{
    private const string Area = "Graphs";

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Integer math nodes compute exact results", () =>
        {
            Check.Equal<object>(7, LogicMathHelper.Add(3, 4, PinType.Int), "3 + 4");
            Check.Equal<object>(-1, LogicMathHelper.Subtract(3, 4, PinType.Int), "3 - 4");
            Check.Equal<object>(12, LogicMathHelper.Multiply(3, 4, PinType.Int), "3 * 4");
        });

        Catalog.Add(compliance, Area, "Float math nodes compute exact results", () =>
        {
            Check.Equal<object>(7f, LogicMathHelper.Multiply(2f, 3.5f, PinType.Float), "2 * 3.5");
            Check.Equal<object>(-0.5f, LogicMathHelper.Subtract(1f, 1.5f, PinType.Float), "1 - 1.5");
        });

        Catalog.Add(compliance, Area, "Logic graph paths use the .lgraph extension", () =>
        {
            Check.That(LogicGraphSerializer.IsLogicGraphPath("scene.lgraph"), "lgraph path recognized");
            Check.That(!LogicGraphSerializer.IsLogicGraphPath("notes.txt"), "txt path rejected");
            Check.That(LogicGraphSerializer.EnsureExtension("flow").EndsWith(LogicGraphSerializer.FileExtension, StringComparison.OrdinalIgnoreCase),
                "EnsureExtension adds the extension");
        });

        Catalog.Add(compliance, Area, "NodeRegistry lists categories and finds nodes", () =>
        {
            NodeRegistry.Initialize();
            Check.That(NodeRegistry.GetCategories().Any(), "at least one category");
            Check.That(NodeRegistry.FindNodes("Add").Any(), "a node matches 'Add'");
        });

        Catalog.Add(integrity, Area, "Integer math is consistent with its inverse", () =>
        {
            for (int a = -20; a <= 20; a++)
            {
                for (int b = -20; b <= 20; b++)
                {
                    object sum = LogicMathHelper.Add(a, b, PinType.Int);
                    object back = LogicMathHelper.Subtract(sum, b, PinType.Int);
                    Check.Equal<object>(a, back, $"({a} + {b}) - {b}");
                }
            }
        });

        Catalog.Add(integrity, Area, "Logic graph extension is idempotent", () =>
        {
            string once = LogicGraphSerializer.EnsureExtension("a");
            string twice = LogicGraphSerializer.EnsureExtension(once);
            Check.Equal(once, twice, "EnsureExtension on an already-named path");
        });

        Catalog.Add(benchmarks, Area, "LogicMathHelper.Add on boxed ints", () =>
        {
            object a = 123, b = 456;
            object sink = null!;
            Bench.Measure("Graphs.LogicMathHelper.Add.int", 200_000, () => sink = LogicMathHelper.Add(a, b, PinType.Int));
            GC.KeepAlive(sink);
        });
    }
}
