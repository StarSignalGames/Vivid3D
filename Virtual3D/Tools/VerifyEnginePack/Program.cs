using Virtual3D.Core;
using Virtual3D.Draw;

static bool IsSpirv(byte[]? data) =>
    data is { Length: >= 4 } && BitConverter.ToUInt32(data, 0) == 0x07230203u;

string repoRoot = args.Length > 0
    ? Path.GetFullPath(args[0])
    : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));

string[] packRoots =
[
    Path.Combine(repoRoot, "VirtualEngine", "data"),
    Path.Combine(repoRoot, "Virtual3D", "bin", "x64", "Debug", "net10.0-windows10.0.19041.0", "templates", "GamePlayer", "data"),
    Path.Combine(repoRoot, "Virtual3D", "bin", "x64", "Release", "net10.0-windows10.0.19041.0", "templates", "GamePlayer", "data"),
];

string[] shaders =
[
    "ShadersVK/fullscreen.vert.spv",
    "ShadersVK/vis_resolve.frag.spv",
    "ShadersVK/deferred_light_clustered.frag.spv",
    "ShadersVK/vsm_coords.glsl",
];

foreach (string dataDir in packRoots)
{
    string content = Path.Combine(dataDir, "engine.content");
    if (!File.Exists(content))
    {
        Console.WriteLine($"[skip] {dataDir}");
        continue;
    }

    string exeDir = Path.GetDirectoryName(dataDir)!;
    Console.WriteLine($"=== {exeDir} ===");
    ResourceManager.InitEngineVFS(exeDir);

    foreach (string path in shaders)
    {
        byte[]? packed = ResourceManager.LoadEngineFileData(path);
        Console.WriteLine($"  pack {path,-45} len={packed?.Length ?? -1} spirv={IsSpirv(packed)}");
    }

    ProjectInfo.UseShippedEnginePack = true;
    foreach (string spv in shaders.Where(s => s.EndsWith(".spv", StringComparison.OrdinalIgnoreCase)))
    {
        string file = Path.GetFileName(spv);
        try
        {
            byte[] loaded = VulkanShaderCompiler.LoadShaderBytes(file);
            Console.WriteLine($"  load {file,-45} len={loaded.Length} spirv={IsSpirv(loaded)}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  load {file,-45} FAILED: {ex.Message}");
        }
    }
}
