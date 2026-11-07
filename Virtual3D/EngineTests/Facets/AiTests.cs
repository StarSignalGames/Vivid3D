using Virtual3D.AI;

namespace EngineTests.Facets;

/// <summary>AI: state machine assets, blackboard values and the sub-state registry.</summary>
public static class AiTests
{
    private const string Area = "AI";

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Blackboard stores, reads and reports typed values", () =>
        {
            var bb = new StateBlackboard();
            bb.Set("speed", 4.5f);
            bb.Set("name", "guard");
            Check.Equal(4.5f, bb.Get<float>("speed"), "float value");
            Check.Equal("guard", bb.Get<string>("name"), "string value");
            Check.That(bb.Has("speed"), "Has after Set");
            Check.That(!bb.Has("missing"), "Has for unknown key");
        });

        Catalog.Add(compliance, Area, "Blackboard fallbacks apply to unknown keys", () =>
        {
            var bb = new StateBlackboard();
            Check.Equal(9, bb.Get("missing", 9), "fallback value");
            Check.That(!bb.GetBool("missing"), "GetBool defaults to false");
            Check.That(!bb.TryGet<int>("missing", out _), "TryGet on unknown key");
        });

        Catalog.Add(compliance, Area, "State assets default to a runnable leaf", () =>
        {
            var node = new StateMachineNodeDef();
            Check.That(node.Kind == StateNodeKind.Leaf, "default kind is Leaf");
            Check.That(node.IsRunnableLeaf, "leaf is runnable");
            Check.That(!node.IsPseudo, "leaf is not a pseudo state");
            Check.That(node.HistoryMode == HistoryMode.Shallow, "default history is Shallow");
        });

        Catalog.Add(compliance, Area, "Sub-state registry tolerates unknown and null type names", () =>
        {
            GameSubStateRegistry.EnsureInitialized();
            Check.That(GameSubStateRegistry.FindByTypeName(null) == null, "null type name");
            Check.That(GameSubStateRegistry.FindByTypeName("NoSuchSubState") == null, "unknown type name");
            Check.That(GameSubStateRegistry.Create(null) == null, "Create(null)");
        });

        Catalog.Add(integrity, Area, "Blackboard Remove and Clear restore fallbacks", () =>
        {
            var bb = new StateBlackboard();
            bb.Set("a", 1);
            bb.Set("b", 2);
            bb.Remove("a");
            Check.That(!bb.Has("a") && bb.Has("b"), "Remove only removes that key");
            bb.Clear();
            Check.That(!bb.Has("b"), "Clear removes everything");
            Check.Equal(7, bb.Get("b", 7), "fallback after Clear");
        });

        Catalog.Add(integrity, Area, "State node ids are unique", () =>
        {
            var a = new StateMachineNodeDef();
            var b = new StateMachineNodeDef();
            Check.That(!string.IsNullOrEmpty(a.Id), "id assigned");
            Check.That(a.Id != b.Id, "two assets have different ids");
        });

        Catalog.Add(benchmarks, Area, "Blackboard set and get", () =>
        {
            var bb = new StateBlackboard();
            float sink = 0f;
            Bench.Measure("AI.Blackboard.SetGet", 500_000, () =>
            {
                bb.Set("speed", 1.5f);
                sink += bb.Get<float>("speed");
            });
            GC.KeepAlive(sink);
        });
    }
}
