using System;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;
using ResonanceLang;
using ResonanceLang.Reflection;
using ResonanceLang.Runtime;
using VirtualEngine.Resonance;
using Virtual3D.World;

static int Fail(string msg)
{
    Console.WriteLine("FAIL: " + msg);
    return 1;
}

ResonanceSession.Reset();
var session = ResonanceSession.Current;
session.BindProject(@"C:\GameProjects\RLTests");
var rt = session.Runtime;
var bridge = CsReflectBridge.ForScene(rt);

// --- Maths ctor + Position interop ---
var r = rt.RunSource("""
module T
import Maths
func main()
  mut v = new Vec3(20.0, 50.0, 30.0)
  print(v.x, v.y, v.z)
  return v
end
""", "ctor.rl");
Console.WriteLine("ctor_ok=" + r.Success + " out=" + string.Join("|", r.Output));
if (!r.Success) return Fail(r.Message);

var node = new GameNode { Name = "Probe" };
if (!rt.TryNew("Vec3", out var pos)) return Fail("vec3");
pos.Fields["x"] = RlValue.FromNumber(20);
pos.Fields["y"] = RlValue.FromNumber(50);
pos.Fields["z"] = RlValue.FromNumber(30);
if (!bridge.TrySet(node, "Position", RlValue.FromObject(pos))) return Fail("set Position");
if (node.Position != new Vector3(20, 50, 30)) return Fail("Position mismatch " + node.Position);
if (!bridge.TryGet(node, "Position", out _)) return Fail("get Position");
Console.WriteLine($"Position get/set OK -> {node.Position}");

if (!rt.TryNew("Vec4", out var tint)) return Fail("vec4");
tint.Fields["x"] = RlValue.FromNumber(0.2);
tint.Fields["y"] = RlValue.FromNumber(0.9);
tint.Fields["z"] = RlValue.FromNumber(0.5);
tint.Fields["w"] = RlValue.FromNumber(1.0);
if (!bridge.TrySet(node, "Tint", RlValue.FromObject(tint))) return Fail("set Tint");
if (!bridge.TryGet(node, "Tint", out _)) return Fail("get Tint");

if (!bridge.TrySet(node, "CastShadows", RlValue.FromBool(true))) return Fail("set CastShadows");
if (!bridge.TryGet(node, "CastShadows", out var cs) || !cs.AsBool()) return Fail("get CastShadows");
if (!bridge.TrySet(node, "Mass", RlValue.FromNumber(3.25))) return Fail("set Mass");
if (!bridge.TryGet(node, "Mass", out var mass) || Math.Abs(mass.AsNumber() - 3.25) > 1e-5) return Fail("get Mass");
if (!bridge.TrySet(node, "InteractionRange", RlValue.FromNumber(4.5))) return Fail("set InteractionRange");

var empty = Array.Empty<RlValue>();
if (!bridge.TryInvoke(node, "ClearTags", empty, out _)) return Fail("ClearTags");
if (!bridge.TryInvoke(node, "AddTag", new[] { RlValue.FromString("smoke") }, out _)) return Fail("AddTag");
if (!bridge.TryInvoke(node, "HasTag", new[] { RlValue.FromString("smoke") }, out var has) || !has.AsBool())
    return Fail("HasTag");

if (!rt.TryNew("Vec3", out var delta)) return Fail("delta");
delta.Fields["x"] = RlValue.FromNumber(1);
delta.Fields["y"] = RlValue.FromNumber(0);
delta.Fields["z"] = RlValue.FromNumber(0);
var before = node.Position;
if (!bridge.TryInvoke(node, "Move", new[] { RlValue.FromObject(delta) }, out _)) return Fail("Move");
Console.WriteLine($"Move {before} -> {node.Position}");

if (!rt.TryNew("Vec3", out var look)) return Fail("look");
look.Fields["x"] = RlValue.FromNumber(0);
look.Fields["y"] = RlValue.FromNumber(2);
look.Fields["z"] = RlValue.FromNumber(0);
if (!bridge.TryInvoke(node, "LookAt", new[] { RlValue.FromObject(look) }, out _)) return Fail("LookAt");

if (!rt.TryNew("Vec3", out var up)) return Fail("up");
up.Fields["x"] = RlValue.FromNumber(0);
up.Fields["y"] = RlValue.FromNumber(1);
up.Fields["z"] = RlValue.FromNumber(0);
if (!bridge.TryInvoke(node, "LookAt", new[] { RlValue.FromObject(look), RlValue.FromObject(up) }, out _))
    return Fail("LookAt(up)");

if (!rt.TryNew("Vec3", out var face)) return Fail("face");
face.Fields["x"] = RlValue.FromNumber(0);
face.Fields["y"] = RlValue.FromNumber(0);
face.Fields["z"] = RlValue.FromNumber(-1);
if (!bridge.TryInvoke(node, "FaceDirection", new[] { RlValue.FromObject(face) }, out _)) return Fail("FaceDirection");

if (!rt.TryNew("Vec3", out var axis)) return Fail("axis");
axis.Fields["x"] = RlValue.FromNumber(0);
axis.Fields["y"] = RlValue.FromNumber(1);
axis.Fields["z"] = RlValue.FromNumber(0);
if (!bridge.TryInvoke(node, "RotateAround", new[] { RlValue.FromObject(axis), RlValue.FromNumber(0.25) }, out _))
    return Fail("RotateAround");
if (!bridge.TryInvoke(node, "AlignToPoint", new[] { RlValue.FromObject(look) }, out _)) return Fail("AlignToPoint");

if (!bridge.TryGet(node, "WorldMatrix", out var wm) || wm.Kind != RlValueKind.Object)
    return Fail("WorldMatrix");
if (!wm.AsObject().Fields.ContainsKey("m00")) return Fail("WorldMatrix fields");
Console.WriteLine("WorldMatrix m00=" + wm.AsObject().Fields["m00"]);

// --- this keyword parse ---
var thisParse = Resonance.Parse("""
module T
import Node
class C < GameNode
  override func OnInit()
    this.Position = new Vec3(1.0, 2.0, 3.0)
    this.Move(new Vec3(0.0, 1.0, 0.0))
  end
end
""", "this.rl");
if (!thisParse.Success) return Fail("this parse: " + string.Join("; ", thisParse.Diagnostics));
Console.WriteLine("this_keyword_parse_ok");

// --- foreach + List/Array + host IEnumerable ---
var foreachRun = rt.RunSource("""
module T
import Maths
func main()
  mut L = [1.0, 2.0, 3.0]
  L.add(4.0)
  mut s = 0.0
  foreach x in L
    s = s + x
  end
  mut A = new Array(10.0, 20.0)
  foreach(y in A)
    s = s + y
  end
  print("sum", s, "count", L.Count)
  return s
end
""", "foreach_list.rl");
Console.WriteLine("foreach_list_ok=" + foreachRun.Success + " out=" + string.Join("|", foreachRun.Output));
if (!foreachRun.Success) return Fail(foreachRun.Message ?? "foreach list");

var parent = new GameNode { Name = "P" };
parent.AddChild(new GameNode { Name = "C1" });
parent.AddChild(new GameNode { Name = "C2" });
if (!bridge.TryGet(parent, "Children", out var kids) || kids.Kind != RlValueKind.Sequence)
    return Fail("Children should be Sequence");
var nKids = 0;
foreach (var _ in ((RlHostSequence)kids.Raw!).Enumerate()) nKids++;
if (nKids < 2) return Fail("Children enumerate count=" + nKids);
Console.WriteLine("host_children_sequence_ok count=" + nKids);

var fePath = @"C:\GameProjects\RLTests\Scripts\ForeachScanNode.rl";
if (!session.TryResolveClass(fePath, null, out var feCls, out var feKind, out var feErr))
    return Fail("ForeachScan resolve: " + feErr);
Console.WriteLine("foreach_scan_resolve_ok " + feCls + " < " + feKind);

// --- Reflection / IntelliSense catalog ---
if (!bridge.TryListMembers("GameNode", null, out var hostMembers) || hostMembers.Count == 0)
    return Fail("TryListMembers GameNode");
if (!hostMembers.Any(m => m.Name == "Position") || !hostMembers.Any(m => m.Name == "Move"))
    return Fail("host catalog missing Position/Move");
Console.WriteLine($"host_members={hostMembers.Count}");

var reflect = rt.Reflect;
var completions = reflect.GetCompletions("GameNode", prefix: "Pos", afterDot: true, hostClrType: typeof(GameNode));
if (!completions.Any(c => c.Name == "Position"))
    return Fail("completion missing Position");
var analysis = Resonance.Analyze(
    File.ReadAllText(@"C:\GameProjects\RLTests\Scripts\HostReflectDemo.rl"),
    rt,
    @"C:\GameProjects\RLTests\Scripts\HostReflectDemo.rl",
    preferredClass: "HostReflectDemo",
    hostClrType: typeof(GameNode));
Console.WriteLine($"analyze_ok={analysis.Success} diags={analysis.Diagnostics.Count} symbols={analysis.Symbols.Count}");
if (analysis.Errors.Any())
    return Fail("analyze errors: " + string.Join("; ", analysis.Errors.Select(e => e.Message)));

// --- Load Reflect*.rl + HostReflectDemo + ThisKeywordDemo ---
var scriptsDir = @"C:\GameProjects\RLTests\Scripts";
var scripts = Directory.GetFiles(scriptsDir, "Reflect*.rl")
    .Concat(new[]
    {
        Path.Combine(scriptsDir, "HostReflectDemo.rl"),
        Path.Combine(scriptsDir, "ThisKeywordDemo.rl"),
        Path.Combine(scriptsDir, "ForeachScanNode.rl"),
    })
    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
    .ToList();

int loaded = 0;
foreach (var path in scripts)
{
    var file = Path.GetFileName(path);
    if (!session.TryResolveClass(path, null, out var cls, out var kind, out var err))
        return Fail($"{file}: resolve {err}");

    switch (kind)
    {
        case "GameNode":
        {
            var host = new RlGameNode
            {
                Name = cls + "_Host",
                ScriptPath = "Scripts/" + file,
                ClassName = cls
            };
            if (!host.EnsureBound()) return Fail($"{file}: EnsureBound");
            host.OnInit();
            break;
        }
        case "GameComponent":
        {
            var owner = new GameNode { Name = "Owner_" + cls };
            var comp = new RlGameComponent
            {
                Name = cls,
                ScriptPath = "Scripts/" + file,
                ClassName = cls
            };
            owner.AddComponent(comp);
            comp.OnAttach();
            break;
        }
        case "NodeInteraction":
        {
            var owner = new GameNode { Name = "InteractOwner_" + cls };
            var ni = new RlNodeInteraction
            {
                Name = cls,
                ScriptPath = "Scripts/" + file,
                ClassName = cls
            };
            owner.AddInteraction(ni);
            ni.OnAttach();
            break;
        }
        default:
            return Fail($"{file}: unexpected kind {kind}");
    }

    Console.WriteLine($"OK {file} -> {cls} < {kind}");
    loaded++;
}

Console.WriteLine($"INTEROP_OK scripts={loaded}");
return 0;
