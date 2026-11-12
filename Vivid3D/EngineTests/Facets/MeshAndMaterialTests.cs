using Virtual3D.Draw;

namespace EngineTests.Facets;

/// <summary>Meshes and materials: procedural geometry contracts and material properties. No GPU needed.</summary>
public static class MeshAndMaterialTests
{
    private const string Area = "Draw.Mesh";

    private static bool Near(Vector3 a, Vector3 b, float tol) => (a - b).Length <= tol;

    private static void CheckIndices(Mesh mesh, string name)
    {
        Check.That(mesh.Indices.Length % 3 == 0, $"{name}: index count {mesh.Indices.Length} is not a multiple of 3");
        foreach (uint i in mesh.Indices)
            Check.That(i < mesh.VertexCount, $"{name}: index {i} is outside {mesh.VertexCount} vertices");
    }

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "Cube has 12 triangles and unit bounds", () =>
        {
            var cube = Mesh.CreateCube();
            Check.Equal(12, cube.TriangleCount, "triangle count");
            Check.Equal(new Vector3(-0.5f), cube.AABBMin, "minimum corner");
            Check.Equal(new Vector3(0.5f), cube.AABBMax, "maximum corner");
        });

        Catalog.Add(compliance, Area, "UV sphere vertices lie on its radius", () =>
        {
            const float radius = 0.5f;
            var sphere = Mesh.CreateUvSphere(radius, 16, 8);
            foreach (var v in sphere.Vertices)
            {
                float d = v.Position.Length;
                Check.That(MathF.Abs(d - radius) < 1e-3f, $"vertex at distance {d}, expected {radius}");
            }
        });

        Catalog.Add(compliance, Area, "UV sphere bounds match its radius", () =>
        {
            var sphere = Mesh.CreateUvSphere(0.5f, 16, 8);
            Check.That(sphere.AABBMax.Y <= 0.5f + 1e-3f && sphere.AABBMin.Y >= -0.5f - 1e-3f, "vertical extent");
            Check.That(sphere.AABBMax.X > 0.4f && sphere.AABBMin.X < -0.4f, "horizontal extent reaches the radius");
        });

        Catalog.Add(compliance, Area, "Generated meshes have triangles", () =>
        {
            Check.That(Mesh.CreateGrid(4, 4, 2f, 2f).TriangleCount > 0, "grid");
            Check.That(Mesh.CreateUvSphere(0.5f, 16, 8).TriangleCount > 0, "UV sphere");
            Check.That(Mesh.CreateIcoSphere(1).TriangleCount > 0, "icosphere");
            Check.That(Mesh.CreateCube().TriangleCount > 0, "cube");
        });

        Catalog.Add(integrity, Area, "Every generated mesh has valid indices", () =>
        {
            CheckIndices(Mesh.CreateCube(), "cube");
            CheckIndices(Mesh.CreateGrid(6, 5, 3f, 2f), "grid");
            CheckIndices(Mesh.CreateUvSphere(0.5f, 24, 12), "UV sphere");
            CheckIndices(Mesh.CreateIcoSphere(2), "icosphere");
        });

        Catalog.Add(integrity, Area, "Icosphere subdivision multiplies its triangles", () =>
        {
            int one = Mesh.CreateIcoSphere(1).TriangleCount;
            int two = Mesh.CreateIcoSphere(2).TriangleCount;
            Check.That(two == one * 4, $"subdivision 1 has {one} triangles, subdivision 2 has {two}; expected 4x");
        });

        Catalog.Add(integrity, Area, "Grid bounds match the requested size", () =>
        {
            var grid = Mesh.CreateGrid(4, 4, 6f, 4f);
            Check.That(MathF.Abs((grid.AABBMax.X - grid.AABBMin.X) - 6f) < 1e-3f, "grid width");
            Check.That(MathF.Abs((grid.AABBMax.Z - grid.AABBMin.Z) - 4f) < 1e-3f, "grid depth");
        });

        Catalog.Add(compliance, "Draw.Material", "PBR material keeps its surface values", () =>
        {
            var mat = new MaterialPBR { AlbedoColor = new Vector4(0.2f, 0.4f, 0.6f, 1f), Roughness = 0.25f, Metallic = 1f };
            Check.Equal(new Vector4(0.2f, 0.4f, 0.6f, 1f), mat.AlbedoColor, "albedo");
            Check.Equal(0.25f, mat.Roughness, "roughness");
            Check.Equal(1f, mat.Metallic, "metallic");
        });
    }
}
