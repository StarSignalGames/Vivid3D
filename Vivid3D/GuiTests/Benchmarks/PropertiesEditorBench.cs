using System.Diagnostics;
using Vivid3D.Draw;

namespace GuiTests;

/// <summary>
/// Whole-panel benchmark: a populated IPropertiesEditor (complex selection) rendered as a full panel, with draw-call
/// (flush) counts, fast GUI path on vs off, plus a pixel comparison between the two paths.
/// Run: GuiTests --bench --filter "panel"   (timings)   |   GuiTests --filter "fast path"   (pixel equality)
/// </summary>
public static class PropertiesEditorBench
{
    private static OffscreenCanvas.Target? _target;

    private static int CountControls(UIControl c)
    {
        int n = 1;
        foreach (var ch in c.Children)
            if (ch is UIControl u) n += CountControls(u);
        return n;
    }

    /// <summary>240 mixed rows in 12 categories (floats with ranges, ints, bools, strings, vectors).</summary>
    private static List<CustomProperty> ComplexManual()
    {
        var list = new List<CustomProperty>();
        for (int cat = 0; cat < 12; cat++)
            for (int i = 0; i < 20; i++)
            {
                int k = i % 5; string nm = $"Prop {cat}-{i}";
                float f = i * 0.37f; int n = i; bool b = i % 2 == 0; string s = "text " + i; var v = new Vector3(i, cat, 1f);
                list.Add(k switch
                {
                    0 => new CustomProperty { Name = nm, Category = $"Category {cat}", PropertyType = typeof(float), Range = (0f, 10f), Getter = () => f, Setter = x => f = (float)x! },
                    1 => new CustomProperty { Name = nm, Category = $"Category {cat}", PropertyType = typeof(int), Getter = () => n, Setter = x => n = (int)x! },
                    2 => new CustomProperty { Name = nm, Category = $"Category {cat}", PropertyType = typeof(bool), Getter = () => b, Setter = x => b = (bool)x! },
                    3 => new CustomProperty { Name = nm, Category = $"Category {cat}", PropertyType = typeof(string), Getter = () => s, Setter = x => s = (string)x! },
                    _ => new CustomProperty { Name = nm, Category = $"Category {cat}", PropertyType = typeof(Vector3), Getter = () => v, Setter = x => v = (Vector3)x! },
                });
            }
        return list;
    }

    internal static IPropertiesEditor Build(string kind, bool scrolled)
    {
        var ed = new IPropertiesEditor { Size = new Vector2(380, 700) };
        if (kind.StartsWith("Complex240")) ed.ManualProperties = ComplexManual();
        else if (kind == "Sliders")
        {
            var vals = new float[16];
            ed.ManualProperties = Enumerable.Range(0, 16).Select(i => new CustomProperty { Name = "Slider " + i, Category = "Star BG", PropertyType = typeof(float), Range = (0f, 2f), Getter = () => vals[i], Setter = x => vals[i] = (float)x! }).ToList();
        }
        else if (kind == "Transform")
        {
            var p = Vector3.Zero; var r = Vector3.Zero; var sc3 = Vector3.One;
            ed.ManualProperties = new List<CustomProperty>
            {
                new() { Name = "Local Position", Category = "Transform", PropertyType = typeof(Vector3), Getter = () => p, Setter = x => p = (Vector3)x! },
                new() { Name = "Euler Rotation", Category = "Transform", PropertyType = typeof(Vector3), Getter = () => r, Setter = x => r = (Vector3)x! },
                new() { Name = "Local Scale", Category = "Transform", PropertyType = typeof(Vector3), Getter = () => sc3, Setter = x => sc3 = (Vector3)x! },
                new() { Name = "Moving", Category = "Transform", PropertyType = typeof(bool), Getter = () => false, Setter = _ => { } },
            };
        }
        else if (kind == "GameNode") ed.TargetObject = new Vivid3D.World.GameNode { Name = "Node" };
        else if (kind == "BigNode")
        {
            var root = new Vivid3D.World.GameNode { Name = "Big" };
            for (int i = 0; i < 3000; i++) root.AddChild(new Vivid3D.World.GameNode { Name = "c" + i });
            ed.TargetObject = root;
        }
        else if (kind == "GameLight3D") ed.TargetObject = new Vivid3D.World.GameLight3D { Name = "Light" };
        else ed.TargetObject = new Vivid3D.World.GameSprite { Name = "Sprite" };
        var args = new OpenTK.Windowing.Common.FrameEventArgs(1.0 / 60.0);
        var bf = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        for (int i = 0; i < 6; i++) ed.OnUpdate(args);
        typeof(IPropertiesEditor).GetMethod("SetAllCategoriesExpanded", bf)!.Invoke(ed, new object[] { !kind.EndsWith("Closed") });
        for (int i = 0; i < 120; i++) ed.OnUpdate(args);
        if (scrolled)
        {
            var sc = (IScrollContainer)typeof(IPropertiesEditor).GetField("_scroller", bf)!.GetValue(ed)!;
            sc.Scroller.Value = 0.4f;
            for (int i = 0; i < 6; i++) ed.OnUpdate(args);
        }
        return ed;
    }

    public static void Register(List<TestCase> tests)
    {
        foreach (var kind in new[] { "Sliders", "Transform", "GameNode", "BigNode", "GameLight3D", "Complex240", "Complex240Closed" })
        foreach (var scrolled in new[] { false, true })
        foreach (var fastOn in new[] { false, true })
        {
            var kd = kind; bool sc = scrolled; bool fo = fastOn;
            IPropertiesEditor? ed = null;
            tests.Add(new TestCase
            {
                Area = "PropertiesEditor",
                Name = $"{kd} panel {(sc ? "scrolled 40%" : "top")} fast={(fo ? "on" : "off")}",
                Run = () =>
                {
                    _ = WidgetBenchmarks.Host;
                    _target ??= new OffscreenCanvas.Target(1280, 720);
                    UiTest.PrepareTextures();
                    ed ??= Build(kd, sc);
                    var e = ed; UIControl.FastGuiEnabled = fo; Draw2D.FastNestedClipStats = new();
                    double rec = 0, flush = 0, total = 0; int flushes = 0;
                    const int N = 20;
                    for (int i = 0; i < N; i++)
                    {
                        Draw2DState.ResetFlushCounters();
                        var tm = _target.Draw(c => e.Render(c, UiTest.Font), new Vector4(0, 0, 0, 1));
                        rec += tm.RecordMs; flush += tm.FlushMs; total += tm.TotalMs;
                        flushes = Draw2D.LastFrameFlushCount;
                    }
                    Console.WriteLine($"      nested clips left in fast section: [{string.Join(", ", Draw2D.FastNestedClipStats!.Select(kv => kv.Key + ":" + kv.Value))}]");
                    long allocU0 = GC.GetAllocatedBytesForCurrentThread(); var swU = Stopwatch.StartNew(); var ua = new OpenTK.Windowing.Common.FrameEventArgs(1.0 / 60.0); for (int i = 0; i < 50; i++) e.OnUpdate(ua); swU.Stop();
                    Console.WriteLine($"      UPDATE per frame: {swU.Elapsed.TotalMilliseconds / 50 * 1000:F0}us, alloc {(GC.GetAllocatedBytesForCurrentThread() - allocU0) / 50}B");
                    Console.WriteLine($"      RESULT controls={CountControls(e)} drawcalls/frame={flushes} cpu-record/frame={rec / N * 1000:F0}us total/frame={total / N * 1000:F0}us");
                    WidgetBenchmarks.SetTiming(new OffscreenCanvas.DrawTiming(rec, total, flush, 0), N);
                }
            });
        }

    }

    public static void RegisterCompliance(List<TestCase> tests)
    {
        foreach (var kind in new[] { "Sliders", "Transform", "GameNode", "BigNode", "GameLight3D", "Complex240" })
        foreach (var scrolled in new[] { false, true })
        {
            var kd = kind; bool sc = scrolled;
            tests.Add(new TestCase
            {
                Area = "PropertiesEditor",
                Name = $"fast path pixels match legacy: {kd} {(sc ? "scrolled" : "top")}",
                Run = () =>
                {
                    _ = WidgetBenchmarks.Host;
                    UiTest.PrepareTextures();
                    var ed = Build(kd, sc);
                    UIControl.FastGuiEnabled = false;
                    var a = OffscreenCanvas.Render(400, 720, c => ed.Render(c, UiTest.Font), new Vector4(0, 0, 0, 1));
                    UIControl.FastGuiEnabled = true;
                    var b = OffscreenCanvas.Render(400, 720, c => ed.Render(c, UiTest.Font), new Vector4(0, 0, 0, 1));
                    int diff = 0, big = 0;
                    for (int i = 0; i < a.Length; i++)
                    {
                        int d = Math.Abs(a[i] - b[i]);
                        if (d > 0) diff++;
                        if (d > 8) big++;
                    }
                    Console.WriteLine($"      differing bytes: {diff} of {a.Length}, >8 levels: {big}, lit bytes: {a.Count(x => x > 16)}");
                    if (big > a.Length / 500) throw new TestFailure($"fast path differs visibly ({big} bytes > 8 levels)");
                }
            });
        }
    }
}

public static class PropertiesBreakdown
{
    /// <summary>Cost per descendant control (own subtree render) for the GameSprite properties panel. Run: --bench --filter "breakdown".</summary>
    public static void Register(List<TestCase> tests)
    {
        tests.Add(new TestCase
        {
            Area = "PropertiesEditor",
            Name = "breakdown GameSprite",
            Run = () =>
            {
                _ = WidgetBenchmarks.Host;
                UiTest.PrepareTextures();
                var target = new OffscreenCanvas.Target(1280, 720);
                var ed = PropertiesEditorBench.Build("Transform", false);
                var args = new OpenTK.Windowing.Common.FrameEventArgs(1.0 / 60.0);
                for (int i = 0; i < 30; i++) ed.OnUpdate(args);
                UIControl.FastGuiEnabled = true;
                double Time(UIControl n)
                {
                    for (int i = 0; i < 10; i++) target.Draw(c => n.Render(c, UiTest.Font), new Vector4(0, 0, 0, 1));
                    double f = 0; const int N = 60;
                    for (int i = 0; i < N; i++) f += target.Draw(c => { c.BeginFastSection(Vector2.Zero, new Vector2(1280, 720)); n.Render(c, UiTest.Font); c.EndFastSection(); }, new Vector4(0, 0, 0, 1)).RecordMs;
                    return f / N * 1000;
                }
                double baseline = Time(new UIControl { Size = new Vector2(10, 10) });
                Console.WriteLine($"      baseline (empty control): {baseline:F1}us");
                var byType = new Dictionary<string, (int n, double us)>();
                void Visit(UIControl c, int d)
                {
                    if (!c.IsVisible) return;
                    string key = c.GetType().Name;
                    // own cost = subtree cost minus children subtree costs is expensive to compute; time leaf-ish controls only
                    bool leafish = c.Children.Count == 0 || c is NumberInput || c is TextInput;
                    if (leafish && c.Size.X > 0.5f && c.Size.Y > 0.5f)
                    {
                        double us = Time(c) - baseline;
                        byType.TryGetValue(key, out var v);
                        byType[key] = (v.n + 1, v.us + us);
                    }
                    if (!(c is NumberInput || c is TextInput))
                        foreach (var ch in c.Children) if (ch is UIControl u) Visit(u, d + 1);
                }
                Visit(ed, 0);
                foreach (var kv in byType.OrderByDescending(k => k.Value.us))
                    Console.WriteLine($"      {kv.Key,-28} x{kv.Value.n,-3} total {kv.Value.us,7:F1}us  each {kv.Value.us / kv.Value.n,6:F1}us");
                // update cost
                var sw = Stopwatch.StartNew(); for (int i = 0; i < 200; i++) ed.OnUpdate(args); sw.Stop();
                Console.WriteLine($"      editor OnUpdate: {sw.Elapsed.TotalMilliseconds / 200 * 1000:F1}us/frame");
            }
        });
    }
}

public static class PropertiesDump
{
    /// <summary>Prints category -> property rows the editor actually shows for core node types. Run: --filter "dump props".</summary>
    public static void Register(List<TestCase> tests)
    {
        tests.Add(new TestCase
        {
            Area = "PropertiesEditor",
            Name = "dump props",
            Run = () =>
            {
                _ = WidgetBenchmarks.Host;
                UiTest.PrepareTextures();
                var items = new (string, Func<object>)[]
                {
                    ("GameNode", () => new Vivid3D.World.GameNode { Name = "n" }),
                    ("GameSprite", () => new Vivid3D.World.GameSprite { Name = "s" }),
                    ("GameCamera", () => new Vivid3D.World.GameCamera()),
                    ("GameLight", () => new Vivid3D.World.GameLight { Name = "l" }),
                    ("GameLight3D", () => new Vivid3D.World.GameLight3D { Name = "l3" }),
                };
                var bf = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                foreach (var (name, make) in items)
                {
                    var ed = new IPropertiesEditor { Size = new Vector2(380, 700) };
                    ed.TargetObject = make();
                    var args = new OpenTK.Windowing.Common.FrameEventArgs(1.0 / 60.0);
                    for (int i = 0; i < 6; i++) ed.OnUpdate(args);
                    var binders = (System.Collections.IList)typeof(IPropertiesEditor).GetField("_binders", bf)!.GetValue(ed)!;
                    var cats = new Dictionary<string, List<string>>();
                    foreach (var b in binders)
                    {
                        var pd = b.GetType().GetProperty("Property")!.GetValue(b)!;
                        string pn = (string)pd.GetType().GetProperty("Name")!.GetValue(pd)!;
                        string cat = (string)(pd.GetType().GetProperty("Category")?.GetValue(pd) ?? "?");
                        if (!cats.TryGetValue(cat, out var l)) cats[cat] = l = new();
                        if (!l.Contains(pn)) l.Add(pn);
                    }
                    Console.WriteLine($"      == {name}: {cats.Count} categories, {cats.Sum(c => c.Value.Count)} props");
                    foreach (var kv in cats)
                        Console.WriteLine($"         [{kv.Key}] ({kv.Value.Count}) {string.Join(", ", kv.Value)}");
                }
            }
        });
    }
}

public static class PropertiesDumpAll
{
    /// <summary>Category -> props for every concrete GraphNode subclass with a parameterless ctor. Run: --filter "dump all".</summary>
    public static void Register(List<TestCase> tests)
    {
        tests.Add(new TestCase
        {
            Area = "PropertiesEditor",
            Name = "dump all nodes",
            Run = () =>
            {
                _ = WidgetBenchmarks.Host;
                UiTest.PrepareTextures();
                var bf = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var types = typeof(Vivid3D.World.GraphNode).Assembly.GetTypes()
                    .Where(t => !t.IsAbstract && typeof(Vivid3D.World.GraphNode).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null)
                    .OrderBy(t => t.Name).ToList();
                var lightNode = new Vivid3D.World.GameNode { Name = "Light" }; lightNode.AddComponent(new Vivid3D.World.GameLight3D());
                var camNode = new Vivid3D.World.GameNode { Name = "Cam" }; camNode.AddComponent(new Vivid3D.World.CameraComponent());
                DumpOne("[node+GameLight3D]", lightNode, bf);
                DumpOne("[node+CameraComponent]", camNode, bf);
                foreach (var t in types)
                {
                    try { DumpOne(t.Name, Activator.CreateInstance(t)!, bf); }
                    catch (Exception ex) { Console.WriteLine($"      == {t.Name}: ERR {ex.GetType().Name}"); }
                }
            }
        });
    }

    private static void DumpOne(string name, object obj, System.Reflection.BindingFlags bf)
    {
        var ed = new IPropertiesEditor { Size = new Vector2(380, 700) };
        ed.TargetObject = obj;
        var args = new OpenTK.Windowing.Common.FrameEventArgs(1.0 / 60.0);
        for (int i = 0; i < 4; i++) ed.OnUpdate(args);
        var binders = (System.Collections.IList)typeof(IPropertiesEditor).GetField("_binders", bf)!.GetValue(ed)!;
        var cats = new Dictionary<string, List<string>>();
        foreach (var b in binders)
        {
            var pd = b.GetType().GetProperty("Property")!.GetValue(b)!;
            string pn = (string)pd.GetType().GetProperty("Name")!.GetValue(pd)!;
            string cat = (string)(pd.GetType().GetProperty("Category")?.GetValue(pd) ?? "?");
            if (!cats.TryGetValue(cat, out var l)) cats[cat] = l = new();
            if (!l.Contains(pn)) l.Add(pn);
        }
        Console.WriteLine($"      == {name}: " + string.Join(" | ", cats.Select(c => $"{c.Key}({c.Value.Count})")));
    }
}
