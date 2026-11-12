using System.Diagnostics;
using ResonanceLang;
using ResonanceLang.Runtime;

namespace ResonanceTests.Language;

/// <summary>
/// General RL operation costs (not GClass): calls, fields, lists, strings, host calls. Each case runs one
/// compiled method that loops N times, so per-operation cost = time / N.
/// </summary>
public static class RlGeneralBench
{
    const int N = 200_000;

    const string Src = """
        module Bench
        class Probe
            float mut acc = 0.0
            mut items = null

            func Add1(x)
                return x + 1.0
            end

            func Calls(n)
                mut i = 0.0
                mut t = 0.0
                while i < n
                    t = Add1(t)
                    i = i + 1.0
                end
                return t
            end

            func Fields(n)
                mut i = 0.0
                while i < n
                    acc = acc + 1.0
                    i = i + 1.0
                end
                return acc
            end

            func Lists(n)
                mut l = new List()
                mut i = 0.0
                while i < n
                    l.Add(i)
                    i = i + 1.0
                end
                mut s = 0.0
                foreach v in l
                    s = s + v
                end
                return s
            end

            func Strings(n)
                mut i = 0.0
                mut s = ""
                while i < n
                    s = "ab" + "cd"
                    i = i + 1.0
                end
                return s
            end

            func Loop(n)
                mut i = 0.0
                while i < n
                    i = i + 1.0
                end
                return i
            end
        end
        """;

    public static void Run()
    {
        var rt = new ResonanceRT();
        var result = rt.RunSource(Src, "rl_general_bench.rl");
        if (!result.Success)
            throw new Exception("general bench load failed: " + (result.Message ?? ""));
        if (!rt.TryNew("Probe", out var probe))
            throw new Exception("new Probe failed");

        Case(rt, probe, "method call", "Calls");
        Case(rt, probe, "field read/write", "Fields");
        Case(rt, probe, "list add + foreach", "Lists");
        Case(rt, probe, "string concat", "Strings");
        Case(rt, probe, "loop overhead (baseline)", "Loop");
    }

    static void Case(ResonanceRT rt, RlObject probe, string name, string method)
    {
        // Warm-up compiles the method.
        rt.TryCallMethod(probe, method, out _, RlValue.FromNumber(1000));
        var sw = Stopwatch.StartNew();
        if (!rt.TryCallMethod(probe, method, out _, RlValue.FromNumber(N)))
            throw new Exception($"{method} call failed");
        sw.Stop();
        double ns = sw.Elapsed.TotalMilliseconds * 1_000_000.0 / N;
        Console.WriteLine($"BENCH rl-general  {name,-26} {ns,8:F1} ns/iteration  (n={N})");
    }
}
