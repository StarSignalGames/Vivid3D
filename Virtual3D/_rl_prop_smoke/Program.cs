using VirtualEngine.Resonance;
ResonanceSession.Reset();
var s = ResonanceSession.Current;
s.BindProject(@"C:\GameProjects\RLTests");
foreach (var f in new[] { "SpinCubeNode.rl", "TestGameNode.rl", "MyOtherGameNode.rl", "PulseComponent.rl" })
{
  var path = @"C:\GameProjects\RLTests\Scripts\" + f;
  if (!s.TryResolveClass(path, null, out var cls, out var kind, out var err))
  { Console.WriteLine("FAIL " + f + ": " + err); return 1; }
  Console.WriteLine(f + " -> " + cls + " < " + kind);
  if (!s.TryCreateInstance(path, cls, out var inst, out err))
  { Console.WriteLine("new FAIL " + err); return 2; }
  s.Call(null, null, inst, "OnInit");
}
Console.WriteLine("OK packs=" + string.Join(",", s.Runtime.LoadedPackages));
return 0;
