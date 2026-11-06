using System.Diagnostics;
using System.Text;
using OpenTK.Mathematics;
using ResonanceLang;
using ResonanceLang.Runtime;
using VirtualEngine.Resonance;
using Virtual3D.World;

namespace ResonanceTests.Language;

/// <summary>Host type with the argument shapes the HUD uses (vectors, colours, scalars, flags, strings, enums, defaults, params).</summary>
public sealed class BenchRenderer
{
    public float Level { get; set; }
    public Vector2 Origin { get; set; }
    public int Calls;
    public BenchMode Mode;

    public void Noop() { }
    public float Scale(float x) => x * 2f;
    public int Add(int a, int b) => a + b;
    public void Draw(Vector2 p, Vector2 s, Vector4 c) { Calls++; }
    public void Draw6(Vector2 p, Vector2 s, Vector4 c, float t, bool flag, string tag) { Calls++; }
    public void Defaults(float a, float b = 1f) { Calls++; }
    public void Params(params float[] v) { Calls++; }
    public Vector2 Pos() => Origin;
    public void SetMode(BenchMode m) { Mode = m; }
    public void DrawTex(Vector2 p, Vector2 s, Vector4 c, object tex, BenchMode m) { Calls++; }
    public void DrawObj(Vector2 p, object tex) { Calls++; }
}

public enum BenchMode { Alpha, Additive }

/// <summary>
/// Cost of every host-call path the bridge can take, one distinct path per case, each repeated
/// <see cref="Unroll"/> times per loop iteration. Covers: self calls, value-receiver calls, unqualified calls,
/// static CLR calls, property reads and writes, and argument/return shapes (scalars, vectors, colours,
/// bools, strings, enums, defaults, params). Run with <c>ResonanceTests.exe --bench</c>.
/// </summary>
public static class RlHostCallBench
{
    const int Iterations = 250_000;
    const int Unroll = 8;
    const int Repeats = 1;

    /// <summary>
    /// One case. <c>Probe</c> selects the RL class (<c>Render</c> hosts <see cref="BenchRenderer"/>, <c>Node</c>
    /// hosts a <see cref="GameNode"/>). <c>Op</c> may use <c>{r}</c> as the receiver: <c>this</c> for a self call,
    /// <c>h</c> for a value-receiver call.
    /// </summary>
    sealed record Case(string Path, string Name, string Probe, string Decls, string Op, string Returns = "i");

    static readonly Case[] Cases =
    {
        new("baseline", "local assignment", "Render", "mut t = 0.0", "t = t"),

        // Self calls: this.X() → CallHostAt / TryInvokeSite (host = this.Host)
        new("self", "Noop()", "Render", "", "{r}.Noop()"),
        new("self", "Scale(float)", "Render", "mut t = 0.0", "t = {r}.Scale(1.5)"),
        new("self", "Add(int,int)", "Render", "mut t = 0.0", "t = {r}.Add(1.0, 2.0)"),
        new("self", "Draw(vec2,vec2,vec4)", "Render", "mut p = new Vec2(1.0, 2.0)\n mut s = new Vec2(3.0, 4.0)\n mut c = new Vec4(0.1, 0.2, 0.3, 1.0)", "{r}.Draw(p, s, c)"),
        new("self", "Draw6(vec,vec,vec4,float,bool,string)", "Render", "mut p = new Vec2(1.0, 2.0)\n mut s = new Vec2(3.0, 4.0)\n mut c = new Vec4(0.1, 0.2, 0.3, 1.0)", "{r}.Draw6(p, s, c, 2.0, true, \"tag\")"),
        new("self", "Defaults(float) (default arg)", "Render", "", "{r}.Defaults(1.0)"),
        new("self", "Params(float,float,float)", "Render", "", "{r}.Params(1.0, 2.0, 3.0)"),
        new("self", "Pos() (Vec2 return)", "Render", "mut p = null", "p = {r}.Pos()", "p"),
        new("self", "SetMode(enum)", "Render", "", "{r}.SetMode(1.0)"),

        // Value-receiver calls: h.X() → CallValueHostAt / TryInvokeSite
        new("value", "h.Noop()", "Render", "", "{r}.Noop()"),
        new("value", "h.Scale(float)", "Render", "mut t = 0.0", "t = {r}.Scale(1.5)"),
        new("value", "h.Add(int,int)", "Render", "mut t = 0.0", "t = {r}.Add(1.0, 2.0)"),
        new("value", "h.Draw(vec2,vec2,vec4)", "Render", "mut p = new Vec2(1.0, 2.0)\n mut s = new Vec2(3.0, 4.0)\n mut c = new Vec4(0.1, 0.2, 0.3, 1.0)", "{r}.Draw(p, s, c)"),
        new("value", "h.Draw6(vec,vec,vec4,float,bool,string)", "Render", "mut p = new Vec2(1.0, 2.0)\n mut s = new Vec2(3.0, 4.0)\n mut c = new Vec4(0.1, 0.2, 0.3, 1.0)", "{r}.Draw6(p, s, c, 2.0, true, \"tag\")"),
        new("value", "h.Defaults(float) (default arg)", "Render", "", "{r}.Defaults(1.0)"),
        new("value", "h.Params(float,float,float)", "Render", "", "{r}.Params(1.0, 2.0, 3.0)"),
        new("value", "h.Pos() (Vec2 return)", "Render", "mut p = null", "p = {r}.Pos()", "p"),
        new("value", "h.SetMode(enum)", "Render", "", "{r}.SetMode(1.0)"),
        new("value", "h.DrawTex(vec,vec,vec4,null,enum) (HUD shape)", "Render", "mut p = new Vec2(1.0, 2.0)\n mut s = new Vec2(3.0, 4.0)\n mut c = new Vec4(0.1, 0.2, 0.3, 1.0)", "{r}.DrawTex(p, s, c, null, 0.0)"),
        new("value", "h.DrawObj(vec, object) (non-null object)", "Render", "mut p = new Vec2(1.0, 2.0)\n mut t = new Vec2(0.0, 0.0)", "{r}.DrawObj(p, t)"),
        new("value", "h.HasTag(string) (node)", "Node", "mut b = false", "b = {r}.HasTag(\"x\")"),
        new("self", "this.HasTag(string) (node)", "Node", "mut b = false", "b = {r}.HasTag(\"x\")"),
        new("value", "h.Move(Vec3) (node)", "Node", "mut v = new Vec3(0.001, 0.0, 0.0)", "{r}.Move(v)"),

        // Unqualified call inside the class (no receiver): CallUnqualifiedAt → host
        new("unqualified", "Noop() (no receiver)", "Render", "", "Noop()"),

        // Static CLR call through a name: MathF.Max → CallNamedHostAt → TryInvokeStaticSite
        new("static", "MathF.Max(float,float)", "Render", "mut t = 0.0", "t = MathF.Max(1.0, 2.0)"),

        // Property read/write on the host object
        new("property", "read float (Level)", "Render", "mut t = 0.0", "t = {r}.Level"),
        new("property", "write float (Level)", "Render", "", "{r}.Level = 2.0"),
        new("property", "read Vec2 (Origin)", "Render", "mut p = null", "p = {r}.Origin", "p"),
        new("property", "read Name (node)", "Node", "mut s = \"\"", "s = {r}.Name"),
        new("property", "write Name (node)", "Node", "", "{r}.Name = \"bench\""),
    };

    static string BuildSource()
    {
        var sb = new StringBuilder();
        sb.AppendLine("module Bench");
        sb.AppendLine("import Maths");
        sb.AppendLine("class RenderProbe");
        sb.AppendLine("    func Noop2()\n        return 0.0\n    end");
        for (int c = 0; c < Cases.Length; c++)
            if (Cases[c].Probe == "Render") AppendCase(sb, c);
        sb.AppendLine("end");
        sb.AppendLine("class NodeProbe < GameNode");
        for (int c = 0; c < Cases.Length; c++)
            if (Cases[c].Probe == "Node") AppendCase(sb, c);
        sb.AppendLine("end");
        return sb.ToString();
    }

    static void AppendCase(StringBuilder sb, int c)
    {
        var k = Cases[c];
        sb.AppendLine($"    func C{c}(h, v, n)");
        if (k.Decls.Length > 0) sb.AppendLine("        " + k.Decls);
        sb.AppendLine("        mut i = 0.0");
        sb.AppendLine("        while i < n");
        string op = k.Op.Replace("{r}", k.Path == "self" ? "this" : "h");
        for (int u = 0; u < Unroll; u++)
            sb.AppendLine("            " + op.Replace("\n", "\n            "));
        sb.AppendLine("            i = i + 1.0");
        sb.AppendLine("        end");
        sb.AppendLine($"        return {k.Returns}");
        sb.AppendLine("    end");
    }

    public static void Run()
    {
        var rt = ResonanceEngine.CreateRuntime();
        rt.HostBridge = CsReflectBridge.ForScene(rt);
        rt.ClrTypes = new ResonanceClrTypeResolver();

        var result = rt.RunSource(BuildSource(), "rl_host_bench.rl");
        if (!result.Success)
            throw new Exception("host-call bench load failed: " + (result.Message ?? ""));
        if (!rt.TryNew("RenderProbe", out var render))
            throw new Exception("new RenderProbe failed");
        render.Host = new BenchRenderer();
        if (!rt.TryNew("NodeProbe", out var node))
            throw new Exception("new NodeProbe failed");
        var gn = new GameNode { Name = "bench" };
        gn.AddTag("x");
        node.Host = gn;

        var n = RlValue.FromNumber(Iterations);
        Console.WriteLine($"BENCH rl-host  {Iterations:N0} loop iterations x {Unroll} ops, best of {Repeats}");
        double baseline = Measure(rt, render, node, 0, n);
        Console.WriteLine($"BENCH rl-host  {Cases[0].Path,-12} {Cases[0].Name,-44} {baseline,9:F2} ns/op");
        for (int c = 1; c < Cases.Length; c++)
        {
            double ns = Measure(rt, render, node, c, n);
            Console.WriteLine($"BENCH rl-host  {Cases[c].Path,-12} {Cases[c].Name,-44} {ns,9:F2} ns/op   net {ns - baseline,8:F2}");
        }
    }

    static double Measure(ResonanceRT rt, RlObject render, RlObject node, int index, RlValue n)
    {
        var k = Cases[index];
        var probe = k.Probe == "Node" ? node : render;
        var args = new[] { RlValue.FromObject(probe), RlValue.Null, n };
        string method = $"C{index}";
        rt.TryCallMethod(probe, method, out _, args); // warm-up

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
