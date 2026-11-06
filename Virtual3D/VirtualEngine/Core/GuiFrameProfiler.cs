using System;
using System.Diagnostics;

namespace Virtual3D.Core;

/// <summary>
/// Opt-in GUI frame stats. Turned on in Engine settings → Diagnostics → GUI Profiler
/// (saved as <c>GuiProfile</c> in the project's <c>engineSettings.json</c>). Every 300 play-HUD frames it prints: average HUD build time,
/// draw-batch flushes per frame, how many frames had a play menu open, and HUD fps.
/// Off by default; when off, the cost is one cached bool check per frame.
/// </summary>
public static class GuiFrameProfiler
{
    const string SettingName = "GuiProfile";
    const int WindowFrames = 300;

    static long _windowStart;
    static int _frames;
    static int _menuFrames;
    static long _uiTicks;
    static long _flushes;
    static long _hostAtWindowStart;

    /// <summary>Set from Engine settings → Diagnostics → GUI Profiler.</summary>
    public static bool Enabled => ResonanceLang.Runtime.RlProfiling.Enabled && EngineSettings.GuiProfileEnabled;

    /// <summary>
    /// Console output switch for the HUD/GUI profiler reports (timers still collect while <see cref="Enabled"/>).
    /// On while HUD performance is being tuned; set to false to silence [GuiProfile] and [HudProfile] lines.
    /// </summary>
    public static bool PrintReports = true;

    /// <summary>Writes a diagnostic line only when <see cref="PrintReports"/> is on.</summary>
    public static void Print(string message)
    {
        if (PrintReports) Console.WriteLine(message);
    }

    public static void BeginFrame()
    {
        if (!Enabled || _windowStart != 0) return;
        _windowStart = Stopwatch.GetTimestamp();
    }

    static readonly System.Collections.Generic.Dictionary<string, long> Timers = new();

    /// <summary>Time spent in child controls during the current control's render (used for exclusive timing).</summary>
    public static long ChildTicks;

    static readonly System.Collections.Generic.HashSet<string> SeenThisHudFrame = new();
    static bool _dupPrinted;
    static bool _inHudTree;

    /// <summary>True while the play HUD tree renders. Per-control timers only count inside it, so editor UI is excluded.</summary>
    public static bool InHudTree
    {
        get => _inHudTree;
        set
        {
            _inHudTree = value;
            if (value) SeenThisHudFrame.Clear();
        }
    }

    /// <summary>Prints one stack trace the first time a control is drawn twice within a single HUD frame.</summary>
    static readonly System.Collections.Generic.Dictionary<string, string> FirstStacks = new();

    /// <summary>Prints the stacks of the first and second draw of a control the first time it is drawn twice in one HUD frame.</summary>
    static readonly System.Collections.Generic.Dictionary<string, int> FirstInstance = new();

    public static void NoteDraw(string name, object instance)
    {
        if (_dupPrinted) return;
        int id = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(instance);
        if (SeenThisHudFrame.Add(name))
        {
            FirstInstance[name] = id;
            FirstStacks[name] = Environment.StackTrace;
            return;
        }
        _dupPrinted = true;
        Print($"[GuiProfile] '{name}' drawn twice in one HUD frame. Instance ids: first={FirstInstance[name]}, second={id}, same object={FirstInstance[name] == id}.\n--- first draw ---\n{FirstStacks[name]}\n--- second draw ---\n{Environment.StackTrace}");
    }

    /// <summary>Per-control timers are collected only for the play HUD tree while the profiler is on.</summary>
    public static bool Profiling => Enabled && InHudTree;

    /// <summary>Adds time to a named timer for the current window (printed as µs/frame). Off unless the profiler is on.</summary>
    public static void AddTimer(string name, long ticks)
    {
        if (!Enabled) return;
        Timers.TryGetValue(name, out long t);
        Timers[name] = t + ticks;
    }

    static readonly System.Collections.Generic.Dictionary<string, int> Counts = new();

    /// <summary>Counts events for the current window (printed as calls/frame). Off unless the profiler is on.</summary>
    public static void AddCount(string name)
    {
        if (!Enabled) return;
        Counts.TryGetValue(name, out int n);
        Counts[name] = n + 1;
    }

    public static void NoteUi(long uiTicks, int flushes, bool menuOpen)
    {
        if (!Enabled) return;
        _uiTicks += uiTicks;
        _flushes += flushes;
        if (menuOpen) _menuFrames++;
    }

    public static void EndFrame()
    {
        if (!Enabled) return;
        _frames++;
        if (_frames < WindowFrames) return;

        double seconds = Stopwatch.GetElapsedTime(_windowStart).TotalSeconds;
        double uiMs = _uiTicks * 1000.0 / Stopwatch.Frequency / _frames;
        long hostNow = ResonanceLang.Compile.RlAotOps.HostCalls;
        double hostPerFrame = (hostNow - _hostAtWindowStart) / (double)_frames;
        _hostAtWindowStart = hostNow;
        Print(
            $"[GuiProfile] {_frames / seconds:0} hud-fps  hud-build {uiMs:0.000} ms/frame  host-calls/frame {hostPerFrame:0}  " +
            $"flushes {(double)_flushes / _frames:0.0}/frame  menu-frames {_menuFrames}/{_frames}  " +
            $"splits/frame texture {Virtual3D.Draw.Draw2DState.FlushByTexture / (double)_frames:0.0} " +
            $"blend {Virtual3D.Draw.Draw2DState.FlushByBlend / (double)_frames:0.0} " +
            $"pipeline {Virtual3D.Draw.Draw2DState.FlushByPipeline / (double)_frames:0.0} " +
            $"scissor {Virtual3D.Draw.Draw2DState.FlushByScissor / (double)_frames:0.0}");
        var opcodes = new System.Text.StringBuilder();
        for (int op = 0; op < Virtual3D.Draw.Draw2DState.FlushByCommand.Length; op++)
        {
            int n = Virtual3D.Draw.Draw2DState.FlushByCommand[op];
            if (n > 0)
                opcodes.Append($" op{op}:{n / (double)_frames:0.0}");
        }
        if (opcodes.Length > 0)
            Print($"[GuiProfile] other command flushes/frame:{opcodes}");
        var byElement = new System.Text.StringBuilder();
        foreach (var kv in Virtual3D.Draw.Draw2DState.FlushByElement.OrderByDescending(k => k.Value).Take(8))
            byElement.Append($" {kv.Key}:{kv.Value / (double)_frames:0.0}");
        if (byElement.Length > 0)
            Print($"[GuiProfile] flushes/frame by element:{byElement}");
        var timerText = new System.Text.StringBuilder();
        foreach (var kv in Timers.OrderBy(k => k.Key))
            timerText.Append($" {kv.Key}={kv.Value * 1_000_000.0 / Stopwatch.Frequency / _frames:0}us");
        if (timerText.Length > 0)
            Print($"[GuiProfile] timers/frame:{timerText}");
        Timers.Clear();
        var countText = new System.Text.StringBuilder();
        foreach (var kv in Counts.OrderBy(k => k.Key))
            countText.Append($" {kv.Key}={kv.Value / (double)_frames:0.00}");
        if (countText.Length > 0)
            Print($"[GuiProfile] calls/frame:{countText}");
        Counts.Clear();
        var pairs = new System.Text.StringBuilder();
        foreach (var kv in Virtual3D.Draw.Draw2DState.FlushByTexturePair.OrderByDescending(k => k.Value).Take(10))
            pairs.Append($"\n    {kv.Key} = {kv.Value / (double)_frames:0.0}");
        if (pairs.Length > 0)
            Print($"[GuiProfile] texture splits/frame by element and pair:{pairs}");
        Virtual3D.Draw.Draw2DState.ResetFlushCounters();

        _windowStart = Stopwatch.GetTimestamp();
        _frames = 0;
        _menuFrames = 0;
        _uiTicks = 0;
        _flushes = 0;
    }
}
