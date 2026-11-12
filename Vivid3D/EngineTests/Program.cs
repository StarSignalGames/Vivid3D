using System.Diagnostics;
using EngineTests;

// Usage:
//   EngineTests                  compliance and integrity tests (PASS / FAIL / SKIP)
//   EngineTests --bench          benchmarks (BENCHRESULT lines)
//   EngineTests --filter <text>  only tests whose area or name contains <text>

string? filter = null;
bool bench = false;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--generate-scene":
            EngineTests.Render.SceneAssets.Generate();
            return 0;
        case "--bench":
            bench = true;
            break;
        case "--filter" when i + 1 < args.Length:
            filter = args[++i];
            break;
        default:
            Console.WriteLine($"Unknown argument: {args[i]}");
            return 2;
    }
}

if (bench)
{
    // Timed threads should not compete with normal processes.
    Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.High;
    Thread.CurrentThread.Priority = ThreadPriority.Highest;
}

Catalog.RegisterAll();
IEnumerable<TestCase> tests = bench
    ? Catalog.Benchmarks
    : Catalog.Compliance.Concat(Catalog.Integrity);
if (!string.IsNullOrWhiteSpace(filter))
{
    tests = tests.Where(t => t.Area.Contains(filter, StringComparison.OrdinalIgnoreCase)
                          || t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
}

int passed = 0, failed = 0, skipped = 0;
try
{
    foreach (var test in tests)
    {
        string label = $"[{test.Area}] {test.Name}";
        try
        {
            if (bench)
                Console.WriteLine($"BENCH {label}");
            test.Run();
            Console.WriteLine($"PASS  {label}");
            passed++;
        }
        catch (TestSkippedException skip)
        {
            Console.WriteLine($"SKIP  {label}  ({skip.Message})");
            skipped++;
        }
        catch (TestFailure fail)
        {
            Console.WriteLine($"FAIL  {label}  {fail.Message}");
            failed++;
        }
        catch (Exception ex)
        {
            var root = ex.InnerException ?? ex;
            Console.WriteLine($"FAIL  {label}  unexpected {ex.GetType().Name}: {ex.Message}");
            Console.WriteLine($"      detail: {root.GetType().Name}: {root.Message}");
            Console.WriteLine($"      at: {(root.StackTrace ?? "").Split('\n').FirstOrDefault()?.Trim()}");
            failed++;
        }
    }
}
finally
{
    HeadlessVulkan.Shutdown();
}

Console.WriteLine();
Console.WriteLine($"{passed} passed, {failed} failed, {skipped} skipped");
return failed == 0 ? 0 : 1;
