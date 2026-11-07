using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.ECS;
using Virtual3D.World;

namespace EngineTests.Facets;

/// <summary>CPU update benchmarks: the scene graph, ECS updates and culling structures. No GPU needed.</summary>
public static class UpdateBenchmarks
{
    private const string Area = "Bench.Update";

    /// <summary>Builds a graph of <paramref name="count"/> nodes in a 4-ary tree, each with a local offset.</summary>
    private static (GameGraph graph, List<GameNode> nodes) BuildTree(int count, int seed)
    {
        var rng = new Random(seed);
        var graph = new GameGraph();
        var nodes = new List<GameNode>(count);
        for (int i = 0; i < count; i++)
        {
            var node = new GameNode
            {
                Name = $"N{i}",
                Position = new Vector3((float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble()),
            };
            nodes.Add(node);
            if (i == 0)
                graph.AddRoot(node);
            else
                nodes[(i - 1) / 4].AddChild(node, false);
        }
        return (graph, nodes);
    }

    /// <summary>
    /// One simulation frame as the game loop runs it: begin the frame, update, refresh animation matrices, and clear the
    /// moved flags the way the bake does after a frame. Without the flag clear, a static graph never settles.
    /// </summary>
    private static void SimulateFrame(GameGraph graph)
    {
        graph.BeginSimulationFrame();
        graph.Update(1f / 60f);
        graph.UpdateAnimationMatrices();
        foreach (var root in graph.Roots)
            root.ClearMovedFlag();
    }

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        foreach (int count in new[] { 1_000, 10_000 })
        {
            int n = count;
            Catalog.Add(benchmarks, Area, $"GameGraph.Update, {n} static nodes", () =>
            {
                var (graph, _) = BuildTree(n, 1);
                SimulateFrame(graph);
                Bench.Measure($"World.GameGraph.Update.static.{n}", n >= 10_000 ? 10 : 100, () => SimulateFrame(graph), batches: 9);
            });

            Catalog.Add(benchmarks, Area, $"GameGraph.UpdateAnimationMatrices, {n} static nodes", () =>
            {
                var (graph, _) = BuildTree(n, 2);
                SimulateFrame(graph);
                Bench.Measure($"World.GameGraph.UpdateAnimationMatrices.static.{n}", n >= 10_000 ? 10 : 100,
                    () => graph.UpdateAnimationMatrices(), batches: 9);
            });

            Catalog.Add(benchmarks, Area, $"GameGraph transform change, 1% of {n} nodes", () =>
            {
                var (graph, nodes) = BuildTree(n, 3);
                SimulateFrame(graph);
                int stride = Math.Max(1, n / 100);
                float t = 0f;
                Bench.Measure($"World.GameGraph.TransformChange1pct.{n}", n >= 10_000 ? 10 : 100, () =>
                {
                    t += 0.01f;
                    for (int i = 0; i < n; i += stride)
                        nodes[i].Position = new Vector3(t, 0f, 0f);
                    SimulateFrame(graph);
                }, batches: 9);
            });
        }

        // The moved path with the engine's parallel graph walk off (its default) and on, at 10k nodes.
        foreach (bool parallel in new[] { false, true })
        {
            bool p = parallel;
            Catalog.Add(benchmarks, Area, $"GameGraph transform change, 10k nodes, multi-threaded graph {(p ? "on" : "off")}", () =>
            {
                bool saved = EngineSettings.Current.MultiThreadedGraphUpdate;
                try
                {
                    EngineSettings.Current.MultiThreadedGraphUpdate = p;
                    var (graph, nodes) = BuildTree(10_000, 3);
                    SimulateFrame(graph);
                    int n = nodes.Count;
                    int stride = Math.Max(1, n / 100);
                    float t = 0f;
                    Bench.Measure($"World.GameGraph.TransformChange1pct.10000.mt{(p ? "On" : "Off")}", 10, () =>
                    {
                        t += 0.01f;
                        for (int i = 0; i < n; i += stride)
                            nodes[i].Position = new Vector3(t, 0f, 0f);
                        SimulateFrame(graph);
                    }, batches: 9);
                }
                finally
                {
                    EngineSettings.Current.MultiThreadedGraphUpdate = saved;
                }
            });
        }

        foreach (int count in new[] { 1_000, 10_000 })
        {
            int n = count;
            Catalog.Add(benchmarks, Area, $"ECSWorld.Update, {n} entities", () =>
            {
                var world = new ECSWorld();
                var reg = world.Registry;
                for (int i = 0; i < n && i < ECSRegistry.MaxEntities - 1; i++)
                {
                    int e = reg.CreateEntity();
                    reg.AddTransform(e, Matrix4.CreateTranslation(i, 0f, 0f));
                }
                Bench.Measure($"ECS.ECSWorld.Update.{n}", n >= 10_000 ? 20 : 200, () => world.Update(1f / 60f), batches: 9);
            });
        }

        foreach (int count in new[] { 1_000, 10_000 })
        {
            int n = count;
            Catalog.Add(benchmarks, Area, $"ShadowCasterBVH.Build, {n} casters", () =>
            {
                var rng = new Random(7);
                var ids = new List<int>(n);
                var boxes = new List<BoundingBox>(n);
                for (int i = 0; i < n; i++)
                {
                    var c = new Vector3((float)rng.NextDouble() * 200 - 100, (float)rng.NextDouble() * 200 - 100, (float)rng.NextDouble() * 200 - 100);
                    ids.Add(i);
                    boxes.Add(new BoundingBox(c - Vector3.One, c + Vector3.One));
                }
                var bvh = new ShadowCasterBVH();
                Bench.Measure($"Rendering.ShadowCasterBVH.Build.{n}", n >= 10_000 ? 5 : 50, () => bvh.Build(ids, boxes), batches: 9);
            });
        }

        Catalog.Add(benchmarks, Area, "Frustum extraction from a view-projection matrix", () =>
        {
            var view = Matrix4.LookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY);
            var proj = Matrix4.CreatePerspectiveFieldOfView(MathHelper.PiOver2, 1f, 0.1f, 100f);
            var vp = view * proj;
            var f = new Frustum();
            Bench.Measure("Rendering.Frustum.Extract", 200_000, () => f.Extract(vp));
        });
    }
}
