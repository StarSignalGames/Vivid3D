using Virtual3D.World;

namespace EngineTests.Facets;

/// <summary>World: the scene graph (hierarchy, transforms, roots and CPU updates). No GPU needed.</summary>
public static class GameGraphTests
{
    private const string Area = "World.GameGraph";

    private static bool Near(Vector3 a, Vector3 b, float tol = 1e-4f) => (a - b).Length < tol;

    /// <summary>Updates the graph once so world matrices are current.</summary>
    private static void Tick(GameGraph graph) => graph.Update(1f / 60f);

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Child world position includes the parent translation", () =>
        {
            var graph = new GameGraph();
            var parent = new GameNode { Name = "Parent", Position = new Vector3(5f, 0f, 0f) };
            var child = new GameNode { Name = "Child", Position = new Vector3(1f, 0f, 0f) };
            graph.AddRoot(parent);
            parent.AddChild(child, false);
            Tick(graph);
            Check.That(Near(child.WorldPosition, new Vector3(6f, 0f, 0f)), $"child world {child.WorldPosition}");
        });

        Catalog.Add(compliance, Area, "Child inherits the parent's uniform scale", () =>
        {
            var graph = new GameGraph();
            var parent = new GameNode { Name = "Parent", LocalScale = new Vector3(2f) };
            var child = new GameNode { Name = "Child", Position = new Vector3(1f, 0f, 0f) };
            graph.AddRoot(parent);
            parent.AddChild(child, false);
            Tick(graph);
            Check.That(Near(child.WorldPosition, new Vector3(2f, 0f, 0f)), $"scaled child world {child.WorldPosition}");
        });

        Catalog.Add(compliance, Area, "Child follows the parent's rotation", () =>
        {
            var graph = new GameGraph();
            var parent = new GameNode { Name = "Parent", LocalRotation = Matrix4.CreateRotationY(MathHelper.PiOver2) };
            var child = new GameNode { Name = "Child", Position = new Vector3(1f, 0f, 0f) };
            graph.AddRoot(parent);
            parent.AddChild(child, false);
            Tick(graph);
            Check.That(Near(child.WorldPosition, new Vector3(0f, 0f, -1f), 1e-3f), $"rotated child world {child.WorldPosition}");
        });

        Catalog.Add(compliance, Area, "Removing a child clears its parent", () =>
        {
            var graph = new GameGraph();
            var parent = new GameNode { Name = "Parent" };
            var child = new GameNode { Name = "Child" };
            graph.AddRoot(parent);
            parent.AddChild(child, false);
            parent.RemoveChild(child);
            Check.That(child.Parent == null, "child has no parent after removal");
        });

        Catalog.Add(compliance, Area, "Roots are tracked by the graph", () =>
        {
            var graph = new GameGraph();
            var a = new GameNode { Name = "A" };
            var b = new GameNode { Name = "B" };
            graph.AddRoot(a);
            graph.AddRoot(b);
            Check.Equal(2, graph.Roots.Count, "root count");
            graph.Roots.Remove(a);
            Check.Equal(1, graph.Roots.Count, "root count after removal");
        });

        Catalog.Add(integrity, Area, "A deep chain composes its translations", () =>
        {
            var graph = new GameGraph();
            GraphNode top = new GameNode { Name = "N0", Position = new Vector3(1f, 0f, 0f) };
            graph.AddRoot(top);
            GraphNode last = top;
            const int depth = 64;
            for (int i = 1; i < depth; i++)
            {
                var next = new GameNode { Name = $"N{i}", Position = new Vector3(1f, 0f, 0f) };
                last.AddChild(next, false);
                last = next;
            }
            Tick(graph);
            Check.That(Near(last.WorldPosition, new Vector3(depth, 0f, 0f), 1e-2f), $"deepest node at {last.WorldPosition}");
        });

        Catalog.Add(integrity, Area, "Updating a static graph does not move it", () =>
        {
            var graph = new GameGraph();
            var parent = new GameNode { Name = "Parent", Position = new Vector3(3f, 1f, -2f), LocalScale = new Vector3(1.5f) };
            var child = new GameNode { Name = "Child", Position = new Vector3(0f, 2f, 0f) };
            graph.AddRoot(parent);
            parent.AddChild(child, false);
            Tick(graph);
            var before = child.WorldPosition;
            for (int i = 0; i < 100; i++)
                Tick(graph);
            Check.That(Near(child.WorldPosition, before), $"child moved from {before} to {child.WorldPosition}");
        });

        Catalog.Add(integrity, Area, "Local position change is reflected after one update", () =>
        {
            var graph = new GameGraph();
            var node = new GameNode { Name = "Mover", Position = new Vector3(0f) };
            graph.AddRoot(node);
            Tick(graph);
            node.Position = new Vector3(4f, 0f, 0f);
            Tick(graph);
            Check.That(Near(node.WorldPosition, new Vector3(4f, 0f, 0f)), $"moved world {node.WorldPosition}");
        });
    }
}
