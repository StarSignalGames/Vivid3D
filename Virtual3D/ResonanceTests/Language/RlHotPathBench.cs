using System.Diagnostics;
using System.Text;
using ResonanceLang;
using ResonanceLang.Runtime;
using VirtualEngine.Resonance;
using Virtual3D.World;

namespace ResonanceTests.Language;

/// <summary>
/// Per-area cost of RL hot paths on a live engine host (GameNode), so host calls go through the CLR bridge.
/// Every case is one distinct operation, repeated <see cref="Unroll"/> times per loop iteration so loop overhead
/// is amortised. Each case runs <see cref="Repeats"/> times and reports the fastest run. Net cost = case minus
/// the local-assignment baseline. Run with <c>ResonanceTests.exe --bench</c>.
/// </summary>
public static class RlHotPathBench
{
    const int Iterations = 250_000;   // loop iterations per run
    const int Unroll = 8;             // operations per loop iteration
    const int Repeats = 1;            // one timed run per case

    /// <summary>One benchmark case: declarations, the repeated operation, and the value returned.</summary>
    sealed record Case(string Area, string Name, string Decls, string Op, string Returns = "i");

    static readonly Case[] Cases =
    {
        new("baseline", "local assignment", "mut t = 0.0", "t = t"),
        new("script", "peer call, 1 arg", "mut t = 0.0", "t = Add1(t)"),
        new("script", "peer call, 3 args", "mut t = 0.0", "t = Add3(t, 1.0, 2.0)"),
        new("field", "self field read+write", "", "acc = acc + 1.0"),
        new("host self", "this.HasTag(string)", "mut b = false", "b = this.HasTag(\"x\")"),
        new("host value", "h.HasTag(string)", "mut b = false", "b = h.HasTag(\"x\")"),
        new("host value", "h.Move(Vec3)", "", "h.Move(v)"),
        new("host value", "h.Name read", "mut s = \"\"", "s = h.Name"),
        new("host value", "h.Name write", "", "h.Name = \"bench\""),
        new("host value", "h.Position read (Vec3 out)", "mut p = null", "p = h.Position"),
        new("vec3", "new Vec3(x,y,z)", "mut p = null", "p = new Vec3(1.0, 2.0, 3.0)"),
        new("proto", "struct new + set x,y,z", "mut p = null", "p = new BenchS()\n p.x = 1.0\n p.y = 2.0\n p.z = 3.0"),
        new("proto", "class new + set x,y,z", "mut p = null", "p = new BenchC()\n p.x = 1.0\n p.y = 2.0\n p.z = 3.0"),
        new("field", "class field read p.x", "mut p = new BenchC()\n mut t = 0.0", "t = p.x"),
        new("field", "class field write p.x", "mut p = new BenchC()", "p.x = 1.0"),
        new("vec3", "Vec3 + Vec3", "mut p = new Vec3(1.0, 2.0, 3.0)", "p = p + v"),
        new("math", "MathF.Sqrt", "mut t = 0.0", "t = MathF.Sqrt(2.0)"),
        new("list", "list Add", "mut l = new List()", "l.Add(1.0)", "l"),
        new("string", "string concat", "mut s = \"\"", "s = \"ab\" + \"cd\"", "s"),
        new("control", "if compare (taken)", "mut c = 0.0", "if 2.0 > 1.0\n c = c + 1.0\nend", "c"),
    };

    static string BuildSource()
    {
        var sb = new StringBuilder();
        sb.AppendLine("module Bench");
        sb.AppendLine("import Maths");
        sb.AppendLine("struct BenchS");
        sb.AppendLine("    float mut x = 0.0");
        sb.AppendLine("    float mut y = 0.0");
        sb.AppendLine("    float mut z = 0.0");
        sb.AppendLine("end");
        sb.AppendLine("class BenchC");
        sb.AppendLine("    float mut x = 0.0");
        sb.AppendLine("    float mut y = 0.0");
        sb.AppendLine("    float mut z = 0.0");
        sb.AppendLine("end");
        sb.AppendLine("class HostProbe < GameNode");
        sb.AppendLine("    float mut acc = 0.0");
        sb.AppendLine("    func Add1(x)\n        return x + 1.0\n    end");
        sb.AppendLine("    func Add3(a, b, c)\n        return a + b + c\n    end");
        for (int c = 0; c < Cases.Length; c++)
        {
            var k = Cases[c];
            sb.AppendLine($"    func C{c}(h, v, n)");
            if (k.Decls.Length > 0) sb.AppendLine("        " + k.Decls);
            sb.AppendLine("        mut i = 0.0");
            sb.AppendLine("        while i < n");
            for (int u = 0; u < Unroll; u++)
                sb.AppendLine("            " + k.Op.Replace("\n", "\n            "));
            sb.AppendLine("            i = i + 1.0");
            sb.AppendLine("        end");
            sb.AppendLine($"        return {k.Returns}");
            sb.AppendLine("    end");
        }
        sb.AppendLine("end");
        return sb.ToString();
    }

    public static void Run()
    {
        var rt = ResonanceEngine.CreateRuntime();
        rt.HostBridge = CsReflectBridge.ForScene(rt);
        rt.ClrTypes = new ResonanceClrTypeResolver();

        var result = rt.RunSource(BuildSource(), "rl_hotpath_bench.rl");
        if (!result.Success)
            throw new Exception("hot-path bench load failed: " + (result.Message ?? ""));
        if (!rt.TryNew("HostProbe", out var probe))
            throw new Exception("new HostProbe failed");
        var node = new GameNode { Name = "bench" };
        node.AddTag("x");
        probe.Host = node;

        if (!rt.TryNew("Vec3", out var vecObj))
            throw new Exception("new Vec3 failed");
        vecObj.Fields["x"] = RlValue.FromNumber(0.001);
        vecObj.Fields["y"] = RlValue.FromNumber(0.0);
        vecObj.Fields["z"] = RlValue.FromNumber(0.0);

        var h = RlValue.FromObject(probe);
        var v = RlValue.FromObject(vecObj);
        var n = RlValue.FromNumber(Iterations);

        Console.WriteLine($"BENCH rl-hot  {Iterations:N0} loop iterations x {Unroll} ops, best of {Repeats}");
        double baseline = Measure(rt, probe, 0, h, v, n);
        Console.WriteLine($"BENCH rl-hot  {Cases[0].Area,-11} {Cases[0].Name,-28} {baseline,9:F2} ns/op");
        for (int c = 1; c < Cases.Length; c++)
        {
            double ns = Measure(rt, probe, c, h, v, n);
            Console.WriteLine($"BENCH rl-hot  {Cases[c].Area,-11} {Cases[c].Name,-28} {ns,9:F2} ns/op   net {ns - baseline,8:F2}");
        }
    }

    static double Measure(ResonanceRT rt, RlObject probe, int index, RlValue h, RlValue v, RlValue n)
    {
        string method = $"C{index}";
        var args = new[] { h, v, n };
        rt.TryCallMethod(probe, method, out _, args); // warm-up: compiles the method and fills call-site caches

        double best = double.MaxValue;
        for (int r = 0; r < Repeats; r++)
        {
            var sw = Stopwatch.StartNew();
            if (!rt.TryCallMethod(probe, method, out _, args))
                throw new Exception($"{method} call failed");
            sw.Stop();
            double ns = sw.Elapsed.TotalMilliseconds * 1_000_000.0 / ((double)Iterations * Unroll);
            best = Math.Min(best, ns);
        }
        return best;
    }
}
