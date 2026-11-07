using System.Diagnostics;

namespace EngineTests;

/// <summary>
/// Times one operation: warm-up, then repeated batches; reports the median batch as nanoseconds per operation.
/// Prints one BENCHRESULT line so runs can be compared.
/// </summary>
public static class Bench
{
    public static void Measure(string label, int opsPerBatch, Action op, int batches = 15)
    {
        for (int i = 0; i < opsPerBatch; i++)
            op();

        var samples = new double[batches];
        for (int b = 0; b < batches; b++)
        {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < opsPerBatch; i++)
                op();
            long ticks = Stopwatch.GetTimestamp() - start;
            samples[b] = ticks * 1e9 / Stopwatch.Frequency / opsPerBatch;
        }

        Array.Sort(samples);
        double median = samples[batches / 2];
        Console.WriteLine($"BENCHRESULT {label}: {median:F1} ns/op (median of {batches} x {opsPerBatch})");
    }
}
