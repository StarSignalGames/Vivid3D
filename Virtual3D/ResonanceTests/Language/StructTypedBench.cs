using System.Diagnostics;
using ResonanceLang;
using ResonanceLang.Compile;
using ResonanceLang.Runtime;

namespace ResonanceTests.Language;

/// <summary>
/// Times compiled methods whose loops run inside one call, so call overhead is excluded. Each case
/// runs with the typed path on and off. Both must return the same value.
/// </summary>
public static class StructTypedBench
{
    // Outer iterations per timed call. Each one runs 10 inner iterations.
    const int Outer = 20_000;

    const string StructSrc = """
        module Bench
        struct Vec
            float mut x = 0.0
            float mut y = 0.0
        end

        class Probe
            func Score(n)
                mut p = new Vec()
                p.x = 3.0
                p.y = 4.0
                mut total = 0.0
                mut k = 0.0
                while k < n
                    mut i = 0.0
                    while i < 10.0
                        total = total + p.x * p.y + i
                        i = i + 1.0
                    end
                    k = k + 1.0
                end
                return total
            end
        end
        """;

    // Same arithmetic on ordinary class fields (slot-indexed `self` access).
    const string ClassSrc = """
        module Bench
        class Probe
            float mut x = 3.0
            float mut y = 4.0
            float mut total = 0.0

            func Score(n)
                self.total = 0.0
                mut k = 0.0
                while k < n
                    mut i = 0.0
                    while i < 10.0
                        self.total = self.total + self.x * self.y + i
                        i = i + 1.0
                    end
                    k = k + 1.0
                end
                return self.total
            end
        end
        """;

    public static void Run()
    {
        Case("struct-score", StructSrc, 165.0 * Outer);
        Case("class-score", ClassSrc, 165.0 * Outer);
    }

    static void Case(string name, string src, double expected)
    {
        double typed = Measure(src, true, out double typedMs, out int typedEmits);
        double dynamic = Measure(src, false, out double dynMs, out int _);
        if (Math.Abs(typed - expected) > 1e-6 || Math.Abs(dynamic - expected) > 1e-6)
            throw new Exception($"{name} result mismatch: typed={typed} dynamic={dynamic} expected={expected}");
        Console.WriteLine(
            $"BENCH {name}  outer={Outer}  dynamic={dynMs:F1} ms  typed={typedMs:F1} ms  " +
            $"speedup={dynMs / typedMs:F2}x  typedBinaryEmits={typedEmits}");
    }

    static double Measure(string src, bool typedOn, out double ms, out int emits)
    {
        RlIlCompiler.TypedPathEnabled = typedOn;
        int before = RlIlCompiler.TypedEmitCount;
        try
        {
            var rt = new ResonanceRT();
            var result = rt.RunSource(src, "bench.rl");
            if (!result.Success)
                throw new Exception("bench load failed: " + (result.Message ?? ""));
            if (!rt.TryNew("Probe", out var probe))
                throw new Exception("new Probe failed");

            // Warm-up call compiles the method; the timed call is one long call.
            rt.TryCallMethod(probe, "Score", out _, RlValue.FromNumber(100));
            var sw = Stopwatch.StartNew();
            if (!rt.TryCallMethod(probe, "Score", out var r, RlValue.FromNumber(Outer)))
                throw new Exception("Score call failed");
            sw.Stop();
            ms = sw.Elapsed.TotalMilliseconds;
            emits = RlIlCompiler.TypedEmitCount - before;
            return r.AsNumber();
        }
        finally
        {
            RlIlCompiler.TypedPathEnabled = true;
        }
    }
}
