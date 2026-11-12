using Virtual3D.Draw;
using EngineTests.Render;

namespace EngineTests.Facets;

/// <summary>Assets: OBJ mesh import through the engine's model importer (Assimp).</summary>
public static class AssetImportTests
{
    private const string Area = "Assets.Import";

    private static string AssetPath(string relative) =>
        Path.Combine(AppContext.BaseDirectory, "Assets", relative.Replace('/', Path.DirectorySeparatorChar));

    private static string Describe(Exception ex) =>
        $"{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}";

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        foreach (string file in new[] { "meshes/cube.obj", "meshes/sphere.obj" })
        {
            string name = file;
            Catalog.Add(benchmarks, Area, $"OBJ import: {name}", () =>
            {
                string path = AssetPath(name);
                Bench.Measure($"Assets.ModelImporter.Load.{Path.GetFileNameWithoutExtension(name)}", 3, () => ModelImporter.Load(path), batches: 5);
            });
        }

        foreach (string file in new[] { "meshes/cube.obj", "meshes/ground.obj", "meshes/sphere.obj" })
        {
            string name = file;
            Catalog.Add(compliance, Area, $"OBJ imports: {name}", () =>
            {
                string path = AssetPath(name);
                Check.That(File.Exists(path), $"asset present: {path}");
                ImportedModel? model;
                try
                {
                    model = ModelImporter.Load(path);
                }
                catch (Exception ex)
                {
                    throw new TestFailure("ModelImporter.Load threw " + Describe(ex));
                }
                Check.That(model != null, "importer returned a model");
            });
        }
    }
}
