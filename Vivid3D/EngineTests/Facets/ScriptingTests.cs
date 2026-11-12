using Virtual3D.Scripting;

namespace EngineTests.Facets;

/// <summary>Scripting: project script discovery and the script manager singleton.</summary>
public static class ScriptingTests
{
    private const string Area = "Scripting";

    public static void Register(List<TestCase> compliance, List<TestCase> integrity, List<TestCase> benchmarks)
    {
        Catalog.Add(compliance, Area, "ScriptManager is a singleton", () =>
        {
            Check.That(ReferenceEquals(ScriptManager.Instance, ScriptManager.Instance), "same instance on every access");
        });

        Catalog.Add(compliance, Area, "Missing script directory yields no files", () =>
        {
            string missing = Path.Combine(Path.GetTempPath(), $"enginetests_none_{Guid.NewGuid():N}");
            Check.That(!ScriptManager.EnumerateProjectScriptFiles(missing).Any(), "no files for a missing folder");
            Check.That(!ScriptManager.EnumerateProjectScriptFiles(null!).Any(), "no files for a null folder");
        });

        Catalog.Add(compliance, Area, "Scripts under a temp folder are excluded", () =>
        {
            string dir = Path.Combine(Path.GetTempPath(), $"enginetests_temp_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "Hidden.cs"), "// temp");
                Check.That(!ScriptManager.EnumerateProjectScriptFiles(dir).Any(), "temp-folder scripts are not compiled");
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        });

        Catalog.Add(integrity, Area, "Script discovery finds .cs files and ignores other files", () =>
        {
            string dir = MakeProject(out int csCount);
            try
            {
                var found = ScriptManager.EnumerateProjectScriptFiles(dir).ToList();
                Check.That(found.All(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)), "only .cs files are returned");
                Check.That(found.Count > 0 && found.Count <= csCount, $"found {found.Count} of {csCount} .cs files");
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        });

        Catalog.Add(integrity, Area, "Init records the scripts directory", () =>
        {
            string dir = MakeProject(out _);
            try
            {
                ScriptManager.Instance.Init(dir);
                Check.That(!string.IsNullOrEmpty(ScriptManager.Instance.ScriptsDirectory), "scripts directory is set");
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        });

        Catalog.Add(benchmarks, Area, "Script discovery over 200 files", () =>
        {
            string dir = MakeProject(out _, count: 200);
            try
            {
                Bench.Measure("Scripting.EnumerateProjectScriptFiles.200", 5, () => ScriptManager.EnumerateProjectScriptFiles(dir).Count(), batches: 9);
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        });
    }

    /// <summary>
    /// A project with some .cs files, a non-script file, and nested folders. It lives under local app data, not the
    /// temp folder, because discovery excludes paths under temp, bin and obj.
    /// </summary>
    private static string MakeProject(out int csCount, int count = 6)
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EngineTests", $"scripts_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "Actors"));
        csCount = 0;
        for (int i = 0; i < count; i++)
        {
            string folder = i % 2 == 0 ? dir : Path.Combine(dir, "Actors");
            File.WriteAllText(Path.Combine(folder, $"Script{i}.cs"), "// test script");
            csCount++;
        }
        File.WriteAllText(Path.Combine(dir, "readme.txt"), "not a script");
        return dir;
    }
}
