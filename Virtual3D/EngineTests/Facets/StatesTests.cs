using Virtual3D.States;

namespace EngineTests.Facets;

/// <summary>States: the game state base class and its lifecycle hooks.</summary>
public static class StatesTests
{
    private const string Area = "States";

    private sealed class ProbeState : State
    {
        public int Inits, Updates, Renders, Destroys;
        public override void InitState() => Inits++;
        public override void DestroyState() => Destroys++;
    }

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "A new state owns its UI", () =>
        {
            var state = new ProbeState();
            Check.That(state.UI != null, "UI created with the state");
        });

        Catalog.Add(compliance, Area, "Lifecycle overrides are called", () =>
        {
            var state = new ProbeState();
            state.InitState();
            state.DestroyState();
            Check.Equal(1, state.Inits, "InitState calls");
            Check.Equal(1, state.Destroys, "DestroyState calls");
        });

        Catalog.Add(integrity, Area, "Each state has its own UI", () =>
        {
            var a = new ProbeState();
            var b = new ProbeState();
            Check.That(!ReferenceEquals(a.UI, b.UI), "two states do not share a UI object");
        });

        Catalog.Add(integrity, Area, "Window reference is initially unset", () =>
        {
            var state = new ProbeState();
            Check.That(state.Window == null, "no host until the state is attached");
        });

        Catalog.Add(benchmarks, Area, "State construction", () =>
        {
            Bench.Measure("States.Construct", 200, () => _ = new ProbeState(), batches: 9);
        });
    }
}
