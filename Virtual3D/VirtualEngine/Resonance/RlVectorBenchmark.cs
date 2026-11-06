using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using ResonanceLang.Compile;
using ResonanceLang.Runtime;

namespace VirtualEngine.Resonance;

/// <summary>
/// Measures Vec3 arithmetic two ways, so the native fast path can be compared with the script
/// operators: the native path (<see cref="RlAotOps.Binary"/>) and the script's own
/// <c>operator*</c> / <c>operator+</c>, invoked directly. Results go to <c>vector_bench.txt</c>
/// in the given folder. Runs once per editor session, from the first Play frame when GUI Profiler
/// is on.
/// </summary>
public static class RlVectorBenchmark
{
    // Native path is fast, so it gets many iterations. The script path throws and catches an
    // exception on every scalar operation, so it gets fewer; results are reported per operation.
    private const int NativeIterations = 2000;
    private const int ScriptIterations = 200;
    private const int ProgressEvery = 250;

    public static void RunOnce(string folder)
    {
        string path = Path.Combine(folder, "vector_bench.txt");
        var sb = new StringBuilder();
        sb.AppendLine($"vector_bench  {DateTime.Now:HH:mm:ss}  native {NativeIterations}, script {ScriptIterations} iterations");
        sb.AppendLine("running...");
        // Write the header first, so a benchmark that is cut short still leaves a file.
        try { File.WriteAllText(path, sb.ToString()); } catch (IOException) { }
        try
        {
            // Progress is saved after every step, so a stall shows the last step that finished.
            void Step(string text)
            {
                sb.AppendLine($"{DateTime.Now:HH:mm:ss.fff}  {text}");
                File.WriteAllText(path, sb.ToString());
            }

            Step("step 1: runtime lookup");
            var rt = ResonanceSession.Current.Runtime;
            Step("step 2: creating Vec3 a");
            if (!rt.TryNew("Vec3", out var a))
            {
                Step("Could not create Vec3 a.");
                return;
            }
            Step("step 3: creating Vec3 b");
            if (!rt.TryNew("Vec3", out var b))
            {
                Step("Could not create Vec3 b.");
                return;
            }
            Step("step 4: fields set");
            a.Fields["x"] = RlValue.FromNumber(1.0);
            a.Fields["y"] = RlValue.FromNumber(2.0);
            a.Fields["z"] = RlValue.FromNumber(3.0);
            b.Fields["x"] = RlValue.FromNumber(4.0);
            b.Fields["y"] = RlValue.FromNumber(5.0);
            b.Fields["z"] = RlValue.FromNumber(6.0);

            var va = RlValue.FromObject(a);
            var vb = RlValue.FromObject(b);
            var scalar = RlValue.FromNumber(1.5);

            if (!a.Type.TryGetCompiled("operator*", 1, out var scriptMul) ||
                !a.Type.TryGetCompiled("operator+", 1, out var scriptAdd))
            {
                sb.AppendLine("Vec3 operators are not compiled; cannot compare.");
                File.WriteAllText(path, sb.ToString());
                return;
            }

            // Warm up both paths once so JIT and first-call setup are not measured.
            Step("step 5: native warm-up *");
            RlAotOps.Binary("*", va, scalar);
            Step("step 6: script warm-up *");
            scriptMul.Invoke(a, new[] { scalar });
            Step("step 7: native warm-up +");
            RlAotOps.Binary("+", va, vb);
            Step("step 8: script warm-up +");
            scriptAdd.Invoke(a, new[] { vb });

            Step("step 9: timing vec3 * number");
            Report(sb, "vec3 * number", Step,
                () => RlAotOps.Binary("*", va, scalar),
                () => scriptMul.Invoke(a, new[] { scalar }));
            Step("step 10: timing vec3 + vec3");
            Report(sb, "vec3 + vec3", Step,
                () => RlAotOps.Binary("+", va, vb),
                () => scriptAdd.Invoke(a, new[] { vb }));
        }
        catch (Exception ex)
        {
            sb.AppendLine($"Benchmark failed: {ex.GetType().Name}: {ex.Message}");
        }

        try
        {
            File.WriteAllText(path, sb.ToString());
        }
        catch (IOException)
        {
            Console.WriteLine($"[RlVectorBenchmark] Could not write {path}");
        }
    }

    private static void Report(StringBuilder sb, string name, Action<string> step, Func<RlValue> native, Func<RlValue> script)
    {
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < NativeIterations; i++)
        {
            native();
            if ((i + 1) % ProgressEvery == 0)
                step($"  native {name}: {i + 1}/{NativeIterations} in {sw.Elapsed.TotalMilliseconds:0} ms");
        }
        double nativeUs = sw.Elapsed.TotalMilliseconds * 1000.0 / NativeIterations;

        sw.Restart();
        for (int i = 0; i < ScriptIterations; i++)
        {
            script();
            if ((i + 1) % ProgressEvery == 0)
                step($"  script {name}: {i + 1}/{ScriptIterations} in {sw.Elapsed.TotalMilliseconds:0} ms");
        }
        double scriptUs = sw.Elapsed.TotalMilliseconds * 1000.0 / ScriptIterations;

        double speedup = nativeUs > 0 ? scriptUs / nativeUs : 0;
        sb.AppendLine($"{name,-16} native {nativeUs,8:0.000} us/op   script {scriptUs,8:0.000} us/op   speedup {speedup:0.0}x");
    }
}
