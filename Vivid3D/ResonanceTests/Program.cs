using ResonanceLang;
using ResonanceLang.Ast;
using ResonanceLang.Runtime;
using ResonanceTests;
using VirtualEngine.Resonance;

static string ScriptsDir()
{
    var beside = Path.Combine(AppContext.BaseDirectory, "Scripts");
    if (Directory.Exists(beside)) return beside;

    var project = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Scripts"));
    if (Directory.Exists(project)) return project;

    return beside;
}

static string ProjectModsDir()
{
    var beside = Path.Combine(AppContext.BaseDirectory, "mods");
    if (Directory.Exists(beside) && Directory.EnumerateDirectories(beside).Any())
    {
        var project = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "mods"));
        if (Directory.Exists(project) && Directory.Exists(Path.Combine(project, "Combat")))
            return project;
        if (Directory.Exists(Path.Combine(beside, "Combat")))
            return beside;
    }

    var proj = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "mods"));
    return Directory.Exists(proj) ? proj : beside;
}

/// <summary>Wire HostBridge + CLR catalog so AST→CLR runs for every script load.</summary>
static ResonanceRT CreateRtForSection(string sectionTitle)
{
    ResonanceRT rt;
    // Language imports (Combat / Engine) need project + engine mods roots.
    if (sectionTitle.Contains("Language", StringComparison.OrdinalIgnoreCase) ||
        sectionTitle.Contains("General", StringComparison.OrdinalIgnoreCase))
        rt = ResonanceEngine.CreateRuntime(ProjectModsDir());
    else if (sectionTitle.Contains("Engine", StringComparison.OrdinalIgnoreCase))
        rt = ResonanceEngine.CreateRuntime();
    else
        rt = ResonanceEngine.CreateRuntime(ProjectModsDir());

    rt.HostBridge = CsReflectBridge.ForScene(rt);
    rt.ClrTypes = new ResonanceClrTypeResolver();
    return rt;
}

/// <summary>
/// Require AOT only for types/functions declared in the entry .rl (not every preloaded Maths.mod method).
/// </summary>
static bool VerifyEntryAot(ResonanceRT rt, out string detail)
{
    var module = rt.Module;
    if (module == null)
    {
        detail = "no module after run";
        return false;
    }

    var entryClasses = new HashSet<string>(StringComparer.Ordinal);
    var entryFns = new List<(string Name, int Arity)>();
    foreach (var d in module.Declarations)
    {
        switch (d)
        {
            case ClassDecl c:
                entryClasses.Add(c.Name);
                break;
            case FuncDecl f:
                entryFns.Add((f.Name, f.Parameters.Count));
                break;
        }
    }

    foreach (var err in rt.LastAotErrors)
    {
        var relevantClass = entryClasses.Any(c => err.StartsWith(c + ".", StringComparison.Ordinal));
        var relevantFn = entryFns.Any(f =>
            err.StartsWith($"__module__.{f.Name}/{f.Arity}", StringComparison.Ordinal));
        if (!relevantClass && !relevantFn) continue;
        detail = "AOT: " + err;
        return false;
    }

    foreach (var cn in entryClasses)
    {
        if (!rt.TryGetClass(cn, out var cls)) continue;
        foreach (var (_, overloads) in cls.Methods)
        {
            foreach (var decl in overloads)
            {
                if (!cls.TryGetCompiled(decl.Name, decl.Parameters.Count, out _))
                {
                    detail = $"AOT miss {cn}.{decl.Name}/{decl.Parameters.Count}";
                    return false;
                }
            }
        }
    }

    foreach (var (name, arity) in entryFns)
    {
        if (!rt.HasCompiledFunction(name, arity))
        {
            detail = $"AOT miss free fn {name}/{arity}";
            return false;
        }
    }

    detail = "";
    return true;
}

static int RunOne(string sectionTitle, FeatureTest feature, List<string> failures)
{
    var path = Path.Combine(ScriptsDir(), feature.ScriptFile);
    var display = feature.ScriptFile.Replace('\\', '/');

    if (!File.Exists(path))
    {
        Console.WriteLine($"FAIL  {display}  (missing file)");
        failures.Add(display);
        return 1;
    }

    ResonanceRT rt;
    try
    {
        rt = CreateRtForSection(sectionTitle);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"FAIL  {display}  (runtime: {ex.Message})");
        failures.Add(display);
        return 1;
    }

    var result = rt.Run(path);
    if (!result.Success)
    {
        var msg = result.Message ?? "unknown error";
        Console.WriteLine($"FAIL  {display}  ({msg})");
        failures.Add(display);
        return 1;
    }

    if (!VerifyEntryAot(rt, out var aotDetail))
    {
        Console.WriteLine($"FAIL  {display}  ({aotDetail})");
        failures.Add(display);
        return 1;
    }

    Console.WriteLine($"PASS  {display}");
    return 0;
}

static int RunOneHost(HostBridgeCatalog.HostTest test, List<string> failures)
{
    var display = "Host/" + test.Name;
    try
    {
        if (test.Run() == 0)
            return 0;
        failures.Add(display);
        return 1;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"FAIL  {display}  ({ex.Message})");
        failures.Add(display);
        return 1;
    }
}

static int RunEverything()
{
    Console.WriteLine("=== ResonanceTests (batch, AST→CLR) ===");
    Console.WriteLine($"Scripts: {ScriptsDir()}");
    Console.WriteLine();

    var failures = new List<string>();
    int passed = 0;
    int total = 0;

    void ScriptSection(string title, IReadOnlyList<FeatureTest> tests)
    {
        Console.WriteLine($"--- {title} ---");
        foreach (var f in tests)
        {
            total++;
            if (RunOne(title, f, failures) == 0)
                passed++;
        }
        Console.WriteLine();
    }

    ScriptSection("Language tests", FeatureCatalog.Language);
    ScriptSection("General tests", FeatureCatalog.General);
    ScriptSection("Engine tests", FeatureCatalog.Engine);

    Console.WriteLine("--- Host / Bridge ---");
    foreach (var t in HostBridgeCatalog.All)
    {
        total++;
        if (RunOneHost(t, failures) == 0)
            passed++;
    }
    Console.WriteLine();

    Console.WriteLine("========================================");
    Console.WriteLine($"Result: {passed}/{total} passed");
    if (failures.Count == 0)
    {
        Console.WriteLine("All tests OK (AST→CLR).");
        return 0;
    }

    Console.WriteLine($"{failures.Count} failed:");
    foreach (var f in failures)
        Console.WriteLine($"  - {f}");
    return 1;
}

if (args.Contains("--alias"))
{
    return ResonanceTests.Language.RlStructAliasTests.Run();
}

if (args.Contains("--bench"))
{
    ResonanceTests.Language.RlGeneralBench.Run();
    ResonanceTests.Language.RlHotPathBench.Run();
    ResonanceTests.Language.RlHostCallBench.Run();
    return 0;
}

return RunEverything();
