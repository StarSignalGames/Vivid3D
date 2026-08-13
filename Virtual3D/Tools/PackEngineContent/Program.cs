using Virtual3D.Draw;
using Virtual3D.IO;

string repoRoot = args.Length > 0
    ? Path.GetFullPath(args[0])
    : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));

string? editorOutputDir = args.Length > 1
    ? Path.GetFullPath(args[1]).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
    : null;
string packRoot = ResolvePackRoot(repoRoot, editorOutputDir);
string? shadersDir = ResolveShadersDir(packRoot, repoRoot) ?? string.Empty;

if (string.IsNullOrEmpty(shadersDir))
{
    Console.Error.WriteLine("[PackEngineContent] Shader directory not found.");
    return 1;
}

Console.WriteLine($"[PackEngineContent] Compiling shaders in {shadersDir}...");
VulkanShaderCompiler.CompileAllShaders(shadersDir);
VulkanShaderCompiler.CompileEditorShaders();

Console.WriteLine($"[PackEngineContent] Packing engine.content into {packRoot}/data ...");
ContentSystem.RebuildEngineContent(packRoot);

string srcDataDir = Path.Combine(packRoot, "data");
if (!File.Exists(Path.Combine(srcDataDir, "engine.content")))
{
    Console.Error.WriteLine("[PackEngineContent] engine.content was not produced.");
    return 1;
}

CopyEngineData(srcDataDir, Path.Combine(repoRoot, "VirtualEngine", "data"));

foreach (string destDataDir in ResolveTemplateDataTargets(repoRoot, editorOutputDir))
    CopyEngineData(srcDataDir, destDataDir);

Console.WriteLine("[PackEngineContent] Done.");
return 0;

static string ResolvePackRoot(string repoRoot, string? editorOutputDir)
{
    if (!string.IsNullOrEmpty(editorOutputDir))
    {
        string outputShaders = Path.Combine(editorOutputDir, "ShadersVK");
        string outputEditor = Path.Combine(editorOutputDir, "editor");
        if (Directory.Exists(outputShaders) || Directory.Exists(outputEditor))
            return editorOutputDir;
    }

    return Path.Combine(repoRoot, "VirtualEngine");
}

static string? ResolveShadersDir(string packRoot, string repoRoot)
{
    string local = Path.Combine(packRoot, "ShadersVK");
    if (Directory.Exists(local))
        return local;

    if (Directory.Exists(VulkanShaderCompiler.SHADER_DIR))
        return VulkanShaderCompiler.SHADER_DIR;

    string fallback = Path.Combine(repoRoot, "VirtualEngine", "ShadersVK");
    return Directory.Exists(fallback) ? fallback : null;
}

static IEnumerable<string> ResolveTemplateDataTargets(string repoRoot, string? editorOutputDir)
{
    if (!string.IsNullOrEmpty(editorOutputDir))
    {
        yield return Path.Combine(editorOutputDir, "templates", "GamePlayer", "data");
        yield break;
    }

    yield return Path.Combine(repoRoot, "Virtual3D", "bin", "x64", "Release", "net10.0-windows10.0.19041.0", "templates", "GamePlayer", "data");
    yield return Path.Combine(repoRoot, "Virtual3D", "bin", "x64", "Debug", "net10.0-windows10.0.19041.0", "templates", "GamePlayer", "data");
}

static void CopyEngineData(string srcDataDir, string destDataDir)
{
    try
    {
        Directory.CreateDirectory(destDataDir);
        foreach (string file in new[] { "engine.content", "engine.index", "buildlog.txt" })
        {
            string src = Path.Combine(srcDataDir, file);
            if (!File.Exists(src))
                continue;

            File.Copy(src, Path.Combine(destDataDir, file), overwrite: true);
        }

        Console.WriteLine($"[PackEngineContent] Copied engine VFS to {destDataDir}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[PackEngineContent] Skipped {destDataDir}: {ex.Message}");
    }
}
