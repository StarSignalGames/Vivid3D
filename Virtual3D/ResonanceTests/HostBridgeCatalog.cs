using OpenTK.Mathematics;
using ResonanceLang;
using ResonanceLang.Compile;
using ResonanceLang.Reflection;
using ResonanceLang.Runtime;
using ResonanceLang.Syntax;
using Virtual3D.World;
using VirtualEngine.Resonance;

namespace ResonanceTests;

/// <summary>
/// Section 4 â€” CsReflectBridge / this+host / foreach host IEnumerable / RlReflect.
/// These need a live C# host; plain <c>rt.Run</c> alone is not enough.
/// </summary>
public static class HostBridgeCatalog
{
    public sealed record HostTest(string Name, string Description, Func<int> Run);

    public static IReadOnlyList<HostTest> All { get; } =
    [
        new("PositionVecInterop", "Position = Vec3 via CsReflectBridge + RlMathInterop", TestPositionVec),
        new("HostMethodsTags", "Move / LookAt / AddTag / HasTag from bridge TryInvoke", TestHostMethods),
        new("ThisOnRlGameNode", "this.Position / this.Move on bound RlGameNode script", TestThisOnRlGameNode),
        new("HostChildrenForeach", "foreach over this.Children (any C# IEnumerable)", TestHostChildrenForeach),
        new("HostListProperty", "Custom List&lt;float&gt; host property â†’ Sequence foreach", TestHostListProperty),
        new("RlReflectAnalyze", "RlReflect completions + Analyze diagnostics API", TestRlReflect),
        new("UnqualifiedHostCall", "Unqualified Move/AddTag resolve via HostBridge", TestUnqualifiedCalls),
        new("AotCompileMethods", "ASTâ†’CLR compile Update/peer; PreferCompiled dispatch", TestAotCompileMethods),
        new("GClassCpu", "GClass Process on CPU (forced); no fallback without a GPU", TestGClassCpu),
        new("GClassGpu", "GClass Process on GPU (headless Vulkan); no CPU fallback", TestGClassGpu),
        new("TypedPathBench", "Typed struct/class arithmetic: typed vs dynamic timing", TestTypedPathBench),
        new("WaveFrameBench", "Wave demo per-frame cost: Process and list-to-mesh conversion", TestWaveFrameBench),
        new("RlGeneralBench", "General RL operation costs: calls, fields, lists, strings, host calls", TestRlGeneralBench),
    ];

    static int TestRlGeneralBench()
    {
        try
        {
            ResonanceTests.Language.RlGeneralBench.Run();
            return Pass("general RL bench");
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    static int TestWaveFrameBench()
    {
        try
        {
            ResonanceTests.Language.WaveFrameBench.Run();
            return Pass("wave frame bench");
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    static int TestGClassCpu()
    {
        try
        {
            ResonanceTests.Language.GClassCpuTests.Run();
            return Pass("GClass CPU");
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    static int TestGClassGpu()
    {
        try
        {
            ResonanceTests.Language.GClassGpuTests.Run();
            return Pass("GClass GPU");
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    static int TestTypedPathBench()
    {
        try
        {
            ResonanceTests.Language.StructTypedBench.Run();
            return Pass("typed path bench");
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    static ResonanceRT MakeRt()
    {
        var rt = ResonanceEngine.CreateRuntime();
        rt.HostBridge = CsReflectBridge.ForScene(rt);
        rt.ClrTypes = new ResonanceClrTypeResolver();
        return rt;
    }

    static int Fail(string msg)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine("FAIL  " + msg);
        Console.ResetColor();
        return 1;
    }

    static int Pass(string detail = "")
    {
        Console.ForegroundColor = ConsoleColor.Green;
        Console.Write("PASS");
        Console.ResetColor();
        if (!string.IsNullOrEmpty(detail))
            Console.Write("  " + detail);
        Console.WriteLine();
        return 0;
    }

    static int TestPositionVec()
    {
        var rt = MakeRt();
        var bridge = (CsReflectBridge)rt.HostBridge!;
        var node = new GameNode { Name = "Probe" };
        if (!rt.TryNew("Vec3", out var pos)) return Fail("no Vec3");
        pos.Fields["x"] = RlValue.FromNumber(1);
        pos.Fields["y"] = RlValue.FromNumber(2);
        pos.Fields["z"] = RlValue.FromNumber(3);
        if (!bridge.TrySet(node, "Position", RlValue.FromObject(pos))) return Fail("set Position");
        if (node.Position != new Vector3(1, 2, 3)) return Fail("Position mismatch " + node.Position);
        if (!bridge.TryGet(node, "Position", out var got) || got.Kind != RlValueKind.Object)
            return Fail("get Position");
        return Pass(node.Position.ToString());
    }

    static int TestHostMethods()
    {
        var rt = MakeRt();
        var bridge = (CsReflectBridge)rt.HostBridge!;
        var node = new GameNode { Name = "M" };
        node.Position = new Vector3(0, 0, 0);

        if (!rt.TryNew("Vec3", out var delta)) return Fail("delta");
        delta.Fields["x"] = RlValue.FromNumber(2);
        delta.Fields["y"] = RlValue.FromNumber(0);
        delta.Fields["z"] = RlValue.FromNumber(0);
        if (!bridge.TryInvoke(node, "Move", new[] { RlValue.FromObject(delta) }, out _))
            return Fail("Move");

        if (!bridge.TryInvoke(node, "ClearTags", Array.Empty<RlValue>(), out _)) return Fail("ClearTags");
        if (!bridge.TryInvoke(node, "AddTag", new[] { RlValue.FromString("t") }, out _)) return Fail("AddTag");
        if (!bridge.TryInvoke(node, "HasTag", new[] { RlValue.FromString("t") }, out var has) || !has.AsBool())
            return Fail("HasTag");

        if (!rt.TryNew("Vec3", out var look)) return Fail("look");
        look.Fields["x"] = RlValue.FromNumber(0);
        look.Fields["y"] = RlValue.FromNumber(1);
        look.Fields["z"] = RlValue.FromNumber(0);
        if (!bridge.TryInvoke(node, "LookAt", new[] { RlValue.FromObject(look) }, out _))
            return Fail("LookAt");

        return Pass($"pos={node.Position}");
    }

    static int TestThisOnRlGameNode()
    {
        var rt = MakeRt();
        var src = """
module T
import Node
import Maths
class HostThis < GameNode
  override func OnInit()
    this.Name = "HostThis"
    this.Position = new Vec3(5.0, 6.0, 7.0)
    this.Tint = new Vec4(1.0, 0.0, 0.0, 1.0)
    this.AddTag("ok")
    this.Move(new Vec3(1.0, 0.0, 0.0))
  end
end
""";
        var load = rt.LoadSource(src, "HostThis.rl");
        if (!load.Success) return Fail("load: " + load.Message);
        if (!rt.TryNew("HostThis", out var inst)) return Fail("TryNew HostThis");
        var gn = new GameNode { Name = "bound" };
        inst.Host = gn;
        rt.TryCallMethod(inst, "OnInit", out _);
        if (gn.Position.X < 5.5f) return Fail("expected Move after Position set, got " + gn.Position);
        if (!gn.HasTag("ok")) return Fail("missing tag");
        if (gn.Name != "HostThis") return Fail("Name=" + gn.Name);
        return Pass(gn.Position.ToString());
    }

    static int TestHostChildrenForeach()
    {
        var rt = MakeRt();
        var parent = new GameNode { Name = "P" };
        parent.AddChild(new GameNode { Name = "A" });
        parent.AddChild(new GameNode { Name = "B" });
        parent.AddChild(new GameNode { Name = "C" });

        var bridge = (CsReflectBridge)rt.HostBridge!;
        if (!bridge.TryGet(parent, "Children", out var kids) || kids.Kind != RlValueKind.Sequence)
            return Fail("Children not Sequence");

        var src = """
module T
import Node
import Maths
func walk(node)
  mut n = 0.0
  foreach(GameNode c in node.Children)
    n = n + 1.0
    c.Move(new Vec3(0.1, 0.0, 0.0))
  end
  return n
end
func main()
  return 0
end
""";
        var load = rt.LoadSource(src, "walk.rl");
        if (!load.Success) return Fail(load.Message ?? "load walk");

        if (!rt.TryNew("GameNode", out var proxy)) return Fail("GameNode proxy");
        proxy.Host = parent;
        var count = rt.Call("walk", RlValue.FromObject(proxy));
        if (Math.Abs(count.AsNumber() - 3.0) > 1e-6)
            return Fail("foreach count=" + count);
        return Pass("children=3");
    }

    static int TestHostListProperty()
    {
        var rt = MakeRt();
        var bridge = (CsReflectBridge)rt.HostBridge!;
        var holder = new ListHostSample { Values = [1.5f, 2.5f, 3.5f] };
        if (!bridge.TryGet(holder, "Values", out var seq) || seq.Kind != RlValueKind.Sequence)
            return Fail("Values not Sequence");

        double sum = 0;
        foreach (var v in ((RlHostSequence)seq.Raw!).Enumerate())
            sum += v.AsNumber();
        if (Math.Abs(sum - 7.5) > 1e-5) return Fail("sum=" + sum);
        return Pass("sum=7.5");
    }

    static int TestRlReflect()
    {
        var rt = MakeRt();
        if (!rt.HostBridge!.TryListMembers("GameNode", typeof(GameNode), out var members) ||
            members.Count == 0)
            return Fail("TryListMembers empty");
        if (!members.Any(m => m.Name == "Position") || !members.Any(m => m.Name == "Move"))
            return Fail("catalog missing Position/Move");

        var reflect = rt.Reflect;
        var comps = reflect.GetCompletions("GameNode", "Pos", afterDot: true, hostClrType: typeof(GameNode));
        if (!comps.Any(c => c.Name == "Position")) return Fail("completion missing Position");

        var analysis = Resonance.Analyze("""
module T
import Node
import Maths
class Demo < GameNode
  override func OnInit()
    this.Position = new Vec3(1.0, 2.0, 3.0)
  end
end
""", rt, "demo.rl", "Demo", typeof(GameNode));
        if (!analysis.Success)
            return Fail("analyze: " + string.Join("; ", analysis.Errors.Select(e => e.Message)));
        return Pass($"hostMembers={members.Count} symbols={analysis.Symbols.Count}");
    }

    static int TestUnqualifiedCalls()
    {
        var rt = MakeRt();
        var src = """
module T
import Node
import Maths
class U < GameNode
  override func OnInit()
    Position = new Vec3(0.0, 0.0, 0.0)
    AddTag("u")
    Move(new Vec3(3.0, 0.0, 0.0))
  end
end
""";
        var load = rt.LoadSource(src, "u.rl");
        if (!load.Success) return Fail(load.Message ?? "load");
        if (!rt.TryNew("U", out var inst)) return Fail("new U");
        var gn = new GameNode();
        inst.Host = gn;
        rt.TryCallMethod(inst, "OnInit", out _);
        if (!gn.HasTag("u")) return Fail("tag");
        if (Math.Abs(gn.Position.X - 3f) > 0.01f) return Fail("pos=" + gn.Position);
        return Pass(gn.Position.ToString());
    }

    static int TestAotCompileMethods()
    {
        var rt = MakeRt();
        rt.TryCompileAllClasses();
        var src = """
module T
class Probe
  float mut Acc = 0.0
  func Add(v)
    this.Acc = this.Acc + v
    return this.Acc
  end
  func Update(dt)
    return Add(dt)
  end
end
""";
        var load = rt.LoadSource(src, "aot_probe.rl");
        if (!load.Success) return Fail(load.Message ?? "load");
        if (!rt.TryGetClass("Probe", out var cls)) return Fail("no Probe");
        if (!cls.TryGetCompiled("Update", 1, out var update)) return Fail("Update not compiled");
        if (!cls.TryGetCompiled("Add", 1, out _)) return Fail("Add not compiled");
        if (!rt.TryNew("Probe", out var inst)) return Fail("new");
        var result = update.Invoke(inst, new[] { RlValue.FromNumber(2.5) });
        if (Math.Abs(result.AsNumber() - 2.5) > 1e-9) return Fail("result=" + result);
        // Second tick accumulates via compiled peer Add
        result = update.Invoke(inst, new[] { RlValue.FromNumber(1.5) });
        if (Math.Abs(result.AsNumber() - 4.0) > 1e-9) return Fail("acc=" + result);
        return Pass($"compiled={cls.CompiledMethods.Count} acc={result.AsNumber()}");
    }
}

/// <summary>Dummy host with a List&lt;float&gt; property for Sequence bridging.</summary>
public sealed class ListHostSample : GameObject
{
    public ListHostSample() => Name = "ListHostSample";
    public List<float> Values { get; set; } = new();
}
