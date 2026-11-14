using System.Diagnostics;
using System.Reflection;
using Vivid3D.Testing;

namespace GuiTests;

/// <summary>
/// Two benchmarks per widget type, both over a series of <see cref="SeriesCount"/> instances of that type:
/// <list type="bullet">
/// <item><b>render</b>: every instance is rendered, <see cref="Iterations"/> times per sample (timed with the
/// record / flush / GPU / total split used by Draw2DTests).</item>
/// <item><b>logic</b>: every instance gets <c>OnUpdate</c>, <see cref="Iterations"/> times per sample, with no drawing.</item>
/// </list>
/// Types are found by reflection, so every concrete UIControl in the engine is covered, including internal and nested
/// types, which are built through their smallest constructor.
/// </summary>
public static class WidgetBenchmarks
{
    /// <summary>Instances of one widget type in the series.</summary>
    public const int SeriesCount = 25;

    /// <summary>Times the whole series is rendered or updated per sample.</summary>
    public const int Iterations = 50;

    /// <summary>
    /// Iterations per canvas submission. Each submission records one batch of draws; splitting the 1,000 iterations
    /// keeps every batch inside the renderer's command buffer. Times are summed over the submissions.
    /// </summary>
    public const int IterationsPerSubmission = 1;

    private const int W = 1280;
    private const int H = 720;
    private const int Columns = 10;
    private static readonly Vector4 Black = new(0f, 0f, 0f, 1f);
    private static HiddenWindowHost? _host;
    private static OffscreenCanvas.Target? _target;
    private static bool _inventoryPrinted;

    /// <summary>Timing of the most recent benchmark sample. Read by the runner after each <c>Run</c>.</summary>
    public static OffscreenCanvas.DrawTiming LastTiming { get; private set; }
    public static void SetTiming(OffscreenCanvas.DrawTiming t, int items) { LastTiming = t; LastItems = items; LastSkipped = false; }

    /// <summary>
    /// One series iteration longer than this marks the type heavy: it is skipped from the series run and should be
    /// measured with a single-instance benchmark instead.
    /// </summary>
    public const double HeavyIterationMs = double.PositiveInfinity; // every type is measured; the skip is disabled

    /// <summary>True when the last <c>Run</c> was skipped because the type is heavy.</summary>
    public static bool LastSkipped { get; private set; }

    /// <summary>Widget renders or updates in one sample (instances × iterations), for per-item numbers.</summary>
    public static int LastItems { get; private set; } = 1;

    internal static HiddenWindowHost Host => _host ??= new HiddenWindowHost(W, H);

    /// <summary>
    /// Every concrete UIControl type in the engine: public, internal and nested. Abstract types are excluded
    /// because they cannot be instantiated.
    /// </summary>
    public static List<Type> WidgetTypes()
    {
        return typeof(UIControl).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(UIControl).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Builds one widget of the type with its smallest constructor. Constructor parameters take default values
    /// (null for references). A type that cannot be built this way throws, and its benchmark reports that failure.
    /// </summary>
    private static UIControl TreeNodeWithTarget()
    {
        var target = new Vivid3D.World.GameSprite { Name = "Node" };
        target.AddChild(new Vivid3D.World.GameSprite { Name = "Child" });
        return new Vivid3D.UI.ITreeNode(target, 0);
    }

    private static UIControl WithOneTab(Vivid3D.UI.EditorTabGroup group)
    {
        group.AddWindow(new Vivid3D.UI.IWindow { Size = new Vector2(320, 200), Title = "Tab" });
        return group;
    }

    public static UIControl Build(Type type)
    {
        // Types whose constructors need real arguments get explicit, valid arguments.
        UIControl? special = type.Name switch
        {
            "EnumSelector" => (UIControl)Activator.CreateInstance(type, typeof(Vivid3D.UI.UIAlignment))!,
            "FileBrowserWindow" => (UIControl)Activator.CreateInstance(type, new VirtualEditor.UI.FileBrowserOptions(), new Action<string?>(_ => { }))!,
            "FolderBrowserWindow" => (UIControl)Activator.CreateInstance(type, new VirtualEditor.UI.FolderBrowserOptions(), new Action<string?>(_ => { }))!,
            "IAnimationSelector" => (UIControl)Activator.CreateInstance(type, new Vivid3D.World.GameSprite())!,
            // Rendering an empty tab group reads Windows[0] (engine bug, see notes): give it one tab.
            "EditorTabGroup" => WithOneTab(new Vivid3D.UI.EditorTabGroup()),
            // Tree nodes read their target object; the object needs a name, and the node needs one child to draw the indicator.
            "ITreeNode" => TreeNodeWithTarget(),
            "INodeControl" => new Vivid3D.UI.INodeControl(new Vivid3D.UI.EditorNode("Node", "Node")),
            "PropertyCategorySection" => (UIControl)Activator.CreateInstance(type, "Category", 240f, true, new Action<bool>(_ => { }))!,
            // Private parts of a parent widget: they read state the parent creates, so they are measured through that parent.
            "ListViewContent" => throw new TestSkippedException("owned by IListView; measured through its render"),
            "PaletteHeader" => throw new TestSkippedException("owned by ICommandPalette; measured through its render"),
            // The message box splits its text in its constructor, so it needs a real message.
            "IMessageBox" => new Vivid3D.UI.IMessageBox("Title", "Message text"),
            "FolderBrowserCaptionLabel" => (UIControl)Activator.CreateInstance(type, new Func<(string text, Vector4 color)>(() => ("Caption", Vector4.One)), 1f, (Vector2?)null)!,
            _ => null,
        };
        if (special != null)
        {
            if (special.Size.X <= 0f || special.Size.Y <= 0f)
                special.Size = special.DefaultSize;
            return special;
        }

        var ctor = type
            .GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .OrderBy(c => c.GetParameters().Length)
            .First();
        var args = ctor.GetParameters()
            .Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null)
            .ToArray();
        var widget = (UIControl)ctor.Invoke(args);
        if (widget.Size.X <= 0f || widget.Size.Y <= 0f)
            widget.Size = widget.DefaultSize;
        return widget;
    }

    /// <summary>
    /// A series of <see cref="SeriesCount"/> instances of one type, placed on a grid, and updated once so animated
    /// state settles before timing.
    /// </summary>
    public static List<UIControl> BuildSeries(Type type)
    {
        var list = new List<UIControl>(SeriesCount);
        for (int i = 0; i < SeriesCount; i++)
        {
            var w = Build(type);
            // Every instance sits at the origin, so each one is on screen and drawn. A grid by widget size pushed large
            // widgets off the canvas, where they are culled and cost nothing (see bugfixes).
            w.Position = Vector2.Zero;
            w.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(1.0));
            list.Add(w);
        }
        return list;
    }

    /// <summary>
    /// Diagnostic: renders a widget and each of its descendants on their own, <see cref="Iterations"/> times, and
    /// prints the cost per control. Shows where a widget's render time goes.
    /// </summary>
    public static List<string> Breakdown(string typeName)
    {
        var lines = new List<string>();
        var type = WidgetTypes().FirstOrDefault(t => t.Name == typeName);
        if (type == null)
        {
            lines.Add($"no widget type named {typeName}");
            return lines;
        }
        _ = Host;
        _target ??= new OffscreenCanvas.Target(W, H);
        UiTest.PrepareTextures();
        var root = Build(type);
        root.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(1.0));

        void Visit(UIControl c, int depth)
        {
            var node = c;
            // One render per canvas: several renders in one canvas overflow the UI vertex budget and drop draws.
            // Warm-up renders first: a control's first renders build caches (glyph runs, icons, layout).
            for (int i = 0; i < 20; i++)
                _target.Draw(canvas => node.Render(canvas, UiTest.Font), Black);
            double flushMs = 0;
            for (int i = 0; i < Iterations; i++)
            {
                var timing = _target.Draw(canvas => node.Render(canvas, UiTest.Font), Black);
                flushMs += timing.FlushMs;
            }
            // Flush is the renderer's own work for this control and its children. The total also includes the GPU
            // submission wait for the batch, which is a fixed cost per submission and not part of the control.
            double perRenderUs = flushMs * 1000.0 / Iterations;
            lines.Add($"{new string(' ', depth * 2)}{c.GetType().Name} ({c.Children.Count} children): {perRenderUs:F2} us per render (flush, incl. children)");
            if (depth < 3)
                foreach (var child in c.Children)
                    Visit(child, depth + 1);
        }
        Visit(root, 0);
        return lines;
    }

    public static void Register(List<TestCase> tests)
    {
        tests.Add(new TestCase
        {
            Area = "Inventory",
            Name = "Widget types found in the engine",
            Run = () =>
            {
                if (_inventoryPrinted)
                    return;
                _inventoryPrinted = true;
                var types = WidgetTypes();
                int publicCount = types.Count(t => t.IsPublic);
                Console.WriteLine($"      {types.Count} concrete widget types ({publicCount} public, {types.Count - publicCount} internal or nested)");
                foreach (var t in types)
                    Console.WriteLine($"      widget: {t.FullName}");
            }
        });

        foreach (var type in WidgetTypes())
        {
            var t = type;
            List<UIControl>? series = null;

            tests.Add(new TestCase
            {
                Area = "Render",
                Name = $"{t.Name}: render {SeriesCount} x {Iterations}",
                Run = () =>
                {
                    _ = Host;
                    _target ??= new OffscreenCanvas.Target(W, H);
                    series ??= BuildSeries(t);
                    var list = series;
                    UiTest.PrepareTextures();
                    LastItems = list.Count * Iterations;
                    LastSkipped = false;

                    // Probe: one submission of one iteration, to recognise heavy types before the full run.
                    var probe = _target.Draw(c => { for (int i = 0; i < list.Count; i++) list[i].Render(c, UiTest.Font); }, Black);
                    if (probe.TotalMs > HeavyIterationMs)
                    {
                        LastSkipped = true;
                        LastTiming = new OffscreenCanvas.DrawTiming(0, 0, 0, 0);
                        return;
                    }

                    double record = 0, flush = 0, gpu = 0, total = 0;
                    int submissions = Iterations / IterationsPerSubmission;
                    for (int s = 0; s < submissions; s++)
                    {
                        var timing = _target.Draw(c =>
                        {
                            for (int it = 0; it < IterationsPerSubmission; it++)
                                for (int i = 0; i < list.Count; i++)
                                    list[i].Render(c, UiTest.Font);
                        }, Black);
                        record += timing.RecordMs;
                        flush += timing.FlushMs;
                        total += timing.TotalMs;
                    }
                    gpu = total - record;
                    LastTiming = new OffscreenCanvas.DrawTiming(record, total, flush, 0);
                }
            });

            List<UIControl>? logicSeries = null;
            tests.Add(new TestCase
            {
                Area = "Logic",
                Name = $"{t.Name}: logic {SeriesCount} x {Iterations}",
                Run = () =>
                {
                    logicSeries ??= BuildSeries(t);
                    var list = logicSeries;
                    var args = new OpenTK.Windowing.Common.FrameEventArgs(1.0 / 60.0);
                    LastItems = list.Count * Iterations;
                    LastSkipped = false;
                    var probe = Stopwatch.StartNew();
                    for (int i = 0; i < list.Count; i++) list[i].OnUpdate(args);
                    probe.Stop();
                    if (probe.Elapsed.TotalMilliseconds > HeavyIterationMs)
                    {
                        LastSkipped = true;
                        LastTiming = new OffscreenCanvas.DrawTiming(0, 0, 0, 0);
                        return;
                    }
                    var sw = Stopwatch.StartNew();
                    for (int it = 0; it < Iterations; it++)
                        for (int i = 0; i < list.Count; i++)
                            list[i].OnUpdate(args);
                    sw.Stop();
                    double ms = sw.Elapsed.TotalMilliseconds;
                    LastTiming = new OffscreenCanvas.DrawTiming(ms, ms, 0, 0);
                }
            });
        }

        tests.Add(new TestCase
        {
            Area = "Layout",
            Name = "IVBox layout of 500 children (CPU)",
            Run = () =>
            {
                var box = new Vivid3D.UI.IVBox { Size = new Vector2(200, 20000), Interval = 2f, AutoSizeChildren = false };
                for (int i = 0; i < 500; i++)
                    box.AddChild(new TextPanel { Size = new Vector2(180, 18) });
                var sw = Stopwatch.StartNew();
                box.RecalculateLayout();
                sw.Stop();
                double ms = sw.Elapsed.TotalMilliseconds;
                LastTiming = new OffscreenCanvas.DrawTiming(ms, ms, 0, 0);
            }
        });
    }
}



