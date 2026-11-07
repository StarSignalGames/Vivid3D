using System.Diagnostics;
using VulkanTests;

// Usage:
//   VulkanTests                  run compliance tests (PASS / FAIL / SKIP)
//   VulkanTests --bench          run benchmarks (timings)
//   VulkanTests --filter <text>  only tests whose area or name contains <text>
//   VulkanTests --out <dir>      where screenshots are written (default: screenshots beside the exe)

string? filter = null;
bool bench = false;
bool stress = false;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--bench":
            bench = true;
            break;
        case "--stress":
            bench = true;
            stress = true;
            break;
        case "--filter" when i + 1 < args.Length:
            filter = args[++i];
            break;
        case "--out" when i + 1 < args.Length:
            ScreenshotSink.Directory = args[++i];
            break;
        default:
            Console.WriteLine($"Unknown argument: {args[i]}");
            return 2;
    }
}

Catalog.RegisterAll();
var tests = stress ? Catalog.Stress : bench ? Catalog.Benchmarks : Catalog.Compliance;
if (!string.IsNullOrWhiteSpace(filter))
{
    tests = tests
        .Where(t => t.Area.Contains(filter, StringComparison.OrdinalIgnoreCase)
                 || t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
        .ToList();
}

int failed = 0, skipped = 0, passed = 0;
var stopwatch = new Stopwatch();

try
{
    foreach (var test in tests)
    {
        string label = $"[{test.Area}] {test.Name}";
        try
        {
            if (bench)
            {
                Console.WriteLine($"BENCH {label}");
                RunBenchmark(test, stopwatch);
                passed++;
                continue;
            }

            test.Run();
            string extra = test.Visual ? $"  screenshot: {ScreenshotSink.Directory}" : "";
            Console.WriteLine($"PASS  {label}{extra}");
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
            Console.WriteLine($"FAIL  {label}  unexpected {ex.GetType().Name}: {ex.Message}");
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

static void RunBenchmark(TestCase test, Stopwatch sw)
{
    const int warmup = 2;
    const int samples = 10;

    for (int i = 0; i < warmup; i++)
        test.Run();

    var ms = new double[samples];
    for (int i = 0; i < samples; i++)
    {
        sw.Restart();
        test.Run();
        sw.Stop();
        ms[i] = sw.Elapsed.TotalMilliseconds;
    }

    Array.Sort(ms);
    double median = ms[samples / 2];
    Console.WriteLine($"      min {ms[0]:F3} ms   median {median:F3} ms   max {ms[^1]:F3} ms   ({samples} samples)");
}
