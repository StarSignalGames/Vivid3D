using System.Diagnostics;
using Draw2DTests;

// Usage:
//   Draw2DTests                  compliance and integrity tests (PASS / FAIL / SKIP)
//   Draw2DTests --bench          batch performance benchmarks (timings)
//   Draw2DTests --filter <text>  only tests whose area or name contains <text>
//   Draw2DTests --out <dir>      where screenshots are written (default: screenshots beside the exe)

string? filter = null;
bool bench = false;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--bench":
            bench = true;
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

if (bench)
{
    // Benchmarks are CPU-bound on command recording; background load on the same core skews them.
    // Raise priority so the timed threads are scheduled ahead of normal processes.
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
    const int warmup = 5;
    const int samples = 30;

    for (int i = 0; i < warmup; i++)
        test.Run();

    var record = new double[samples];
    var total = new double[samples];
    var flush = new double[samples];
    var gc = new double[samples];
    for (int i = 0; i < samples; i++)
    {
        test.Run();
        var t = DrawBatchBenchmarks.LastTiming;
        record[i] = t.RecordMs;
        total[i] = t.TotalMs;
        flush[i] = t.FlushMs;
        gc[i] = t.GcMs;
    }

    // Recording time with garbage-collector pauses removed: the CPU work the engine itself does.
    var cpu = record.Select((r, i) => Math.Max(0, r - gc[i])).ToArray();
    Console.WriteLine($"      flushes in last frame: {Draw2D.LastFrameFlushCount}");
    PrintStats("record (CPU, minus GC)", cpu);
    PrintStats("flush (EndOffscreen)  ", flush);
    PrintStats("GC pause in sample    ", gc);
    PrintStats("submit+GPU            ", total.Zip(record, (tot, rec) => tot - rec).ToArray(), derived: true);
    PrintStats("total                 ", total);
}

static void PrintStats(string label, double[] values, bool derived = false)
{
    var sorted = values.OrderBy(v => v).ToArray();
    int n = sorted.Length;
    double mean = sorted.Average();
    double p90 = sorted[Math.Min(n - 1, (int)Math.Ceiling(n * 0.9) - 1)];
    string note = derived ? " (total - record)" : "";
    Console.WriteLine($"      {label} min {sorted[0],8:F3}  median {sorted[n / 2],8:F3}  mean {mean,8:F3}  p90 {p90,8:F3}  ms{note}");
}
