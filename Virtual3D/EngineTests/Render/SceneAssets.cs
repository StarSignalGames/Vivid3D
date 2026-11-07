using Virtual3D.Core;
using Virtual3D.World;

namespace EngineTests.Render;

/// <summary>
/// Test scene assets. The scene is built with the engine's own types and written with the engine's own serializer,
/// so it is a real .scene file. Run "EngineTests --generate-scene" after changing the layout below.
/// </summary>
public static class SceneAssets
{
    public const string SceneFile = "scenes/render_test.scene";

    /// <summary>The Assets folder in the source tree (where the generated scene is written).</summary>
    public static string SourceAssetsDir()
    {
        string dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "EngineTests.csproj")))
                return Path.Combine(dir, "Assets");
            dir = Path.GetDirectoryName(dir) ?? "";
        }
        throw new DirectoryNotFoundException("EngineTests.csproj not found above the executable.");
    }

    /// <summary>
    /// Ground plane, a unit cube standing on it, a sphere beside it, a point light, a directional light, and a camera
    /// 6 units back from the origin.
    /// </summary>
    public static void Generate()
    {
        string assets = SourceAssetsDir();
        ProjectInfo.CurrentProjectPath = assets;

        var graph = new GameGraph { SceneName = "EngineTests Render" };

        var ground = new GameNode { Name = "Ground" };
        ground.AddComponent(new StaticMeshComponent { ModelPath = "meshes/ground.obj" });
        graph.AddRoot(ground);

        var cube = new GameNode { Name = "Cube", Position = new Vector3(0f, 0.5f, 0f) };
        cube.AddComponent(new StaticMeshComponent { ModelPath = "meshes/cube.obj" });
        graph.AddRoot(cube);

        var sphere = new GameNode { Name = "Sphere", Position = new Vector3(2.2f, 0.5f, 0.5f) };
        sphere.AddComponent(new StaticMeshComponent { ModelPath = "meshes/sphere.obj" });
        graph.AddRoot(sphere);

        var pointLight = new GameNode { Name = "PointLight", Position = new Vector3(-3f, 3f, 3f) };
        pointLight.AddComponent(new GameLight3D { Type = Light3DType.Point, Intensity = 8f, Range = 50f });
        graph.AddRoot(pointLight);

        var sun = new GameNode { Name = "Sun", Position = new Vector3(4f, 8f, 4f) };
        sun.AddComponent(new GameLight3D { Type = Light3DType.Directional, Intensity = 2f });
        graph.AddRoot(sun);

        var camNode = new GameNode { Name = "Camera", Position = new Vector3(0f, 1.5f, 6f) };
        camNode.AddComponent<CameraComponent>();
        graph.AddRoot(camNode);

        string path = Path.Combine(assets, SceneFile.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        SceneSerializer.SaveScene(graph, path);
        Console.WriteLine($"[scene] wrote {path}");
    }
}
