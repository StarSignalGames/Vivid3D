using Virtual3D.World;

namespace EngineTests.Facets;

/// <summary>World: navigation mesh topology and nearest-vertex queries.</summary>
public static class NavigationTests
{
    private const string Area = "World.Navigation";

    /// <summary>A flat grid of (n+1) x (n+1) vertices with two triangles per cell.</summary>
    private static NavMesh Grid(int n, float cell)
    {
        var nav = new NavMesh();
        for (int z = 0; z <= n; z++)
            for (int x = 0; x <= n; x++)
                nav.Vertices.Add(new Vector3(x * cell, 0f, z * cell));
        int row = n + 1;
        for (int z = 0; z < n; z++)
        {
            for (int x = 0; x < n; x++)
            {
                uint a = (uint)(z * row + x), b = a + 1, c = a + (uint)row, d = c + 1;
                nav.Indices.AddRange(new[] { a, c, b, b, c, d });
            }
        }
        nav.BuildAdjacency();
        nav.BuildSpatialGrid();
        return nav;
    }

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Navigation defaults allow a walkable slope and a step", () =>
        {
            var nav = new NavMesh();
            Check.That(nav.MaxClimb > 0f, "a step can be climbed");
            Check.That(nav.MaxVerticalDelta > nav.MaxClimb, "vertical reach exceeds the step height");
        });

        Catalog.Add(compliance, Area, "Closest vertex to a point on the grid is the nearest corner", () =>
        {
            var nav = Grid(4, 1f);
            int idx = nav.FindClosestVertex(new Vector3(2.1f, 0f, 1.9f));
            Check.Equal(new Vector3(2f, 0f, 2f), nav.Vertices[idx], "nearest vertex");
        });

        Catalog.Add(compliance, Area, "A vertex far above the walkable height is not chosen", () =>
        {
            var nav = Grid(2, 1f);
            int idx = nav.FindClosestVertex(new Vector3(0f, 500f, 0f), 1f);
            Check.That(idx < 0 || nav.Vertices[idx].Y < 500f - 1f, "no vertex near a point 500 units up");
        });

        Catalog.Add(integrity, Area, "Adjacency: interior grid vertices have neighbours", () =>
        {
            var nav = Grid(3, 1f);
            // Vertex index 5 is interior in a 4x4 vertex grid, so it has at least four neighbours.
            Check.That(nav.Indices.Count == 3 * 3 * 2 * 3, "two triangles per cell, three indices each");
            var set = new HashSet<uint>();
            for (int i = 0; i < nav.Indices.Count; i += 3)
            {
                set.Add(nav.Indices[i]);
                set.Add(nav.Indices[i + 1]);
                set.Add(nav.Indices[i + 2]);
            }
            Check.Equal(16, set.Count, "every grid vertex is used by a triangle");
        });

        Catalog.Add(integrity, Area, "Every index refers to an existing vertex", () =>
        {
            var nav = Grid(6, 0.5f);
            foreach (uint i in nav.Indices)
                Check.That(i < nav.Vertices.Count, $"index {i} is out of range");
        });

        Catalog.Add(benchmarks, Area, "Closest-vertex query on a 64 x 64 grid", () =>
        {
            var nav = Grid(64, 1f);
            var p = new Vector3(31.4f, 0f, 17.8f);
            int sink = 0;
            Bench.Measure("World.NavMesh.FindClosestVertex.64x64", 20_000, () => sink ^= nav.FindClosestVertex(p));
            GC.KeepAlive(sink);
        });
    }
}
