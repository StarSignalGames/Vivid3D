using System.ComponentModel;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.GraphicsLibraryFramework;
using ResonanceLang.Runtime;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using VirtualEngine.Resonance;
using Font = Virtual3D.Draw.Font;

namespace Virtual3D.World;

/// <summary>
/// <see cref="UIControl"/> hosted by Resonance <c>class … &lt; C[UIControl]</c>.
/// Used for HUD widgets and .ui custom controls (ScriptPath / ClassName).
/// </summary>
// Temporary diagnostics: average OnRender cost per RL HUD control, printed every 300 render calls.
internal static class HudRenderProfile
{
    static readonly Dictionary<string, double> Us = new();
    static int _calls;

    public static void Record(string name, long ticks)
    {
        double us = ticks * 1_000_000.0 / System.Diagnostics.Stopwatch.Frequency;
        Us.TryGetValue(name, out double total);
        Us[name] = total + us;
        if (++_calls % 300 != 0)
            return;
        var sb = new System.Text.StringBuilder("[HudProfile] avg/frame over 300:");
        foreach (var kv in Us.OrderByDescending(k => k.Value).Take(8))
            sb.Append($" {kv.Key}={kv.Value / 300:F0}us");
        Virtual3D.Core.GuiFrameProfiler.Print(sb.ToString());
        Us.Clear();
    }
}

public class RlUIControl : UIControl, IRlClrBaseHost
{
    RlObject? _instance;
    bool _bound;
    int _bindGeneration = -1;
    string _scriptPath = "";
    string _className = "";
    int _clrBaseDepth;
    [ThreadStatic] static Draw2D? t_renderDraw;
    [ThreadStatic] static Font? t_renderFont;

    public RlUIControl()
    {
        Name = "RlUIControl";
        CanBeEdited = false;
    }

    public RlUIControl(string scriptPath, string className) : this()
    {
        ScriptPath = scriptPath;
        ClassName = className;
        EnsureBound();
        CallRl("OnInit");
    }

    [ShowInEditor]
    [Category("Resonance")]
    public string ScriptPath
    {
        get => _scriptPath;
        set { _scriptPath = value ?? ""; InvalidateBind(); }
    }

    [ShowInEditor]
    [Category("Resonance")]
    public string ClassName
    {
        get => _className;
        set { _className = value ?? ""; InvalidateBind(); }
    }

    /// <summary>Active Draw2D while <see cref="OnRender"/> runs (RL HostBridge).</summary>
    public static Draw2D? CurrentRenderDraw => t_renderDraw;

    /// <summary>Active font while <see cref="OnRender"/> runs.</summary>
    public static Font? CurrentRenderFont => t_renderFont;

    bool IRlClrBaseHost.IsInClrBaseDispatch => _clrBaseDepth > 0;
    void IRlClrBaseHost.EnterClrBaseDispatch() => _clrBaseDepth++;
    void IRlClrBaseHost.ExitClrBaseDispatch() => _clrBaseDepth = Math.Max(0, _clrBaseDepth - 1);

    /// <summary>Live RL instance when bound (HostBridge must return this, not a GameNode proxy).</summary>
    public bool TryGetInstance(out RlObject instance)
    {
        instance = _instance!;
        return _bound && _instance != null;
    }

    void InvalidateBind()
    {
        _bound = false;
        _instance = null;
    }

    public bool EnsureBound()
    {
        var session = ResonanceSession.Current;
        if (_bound && _instance != null && _bindGeneration == session.RuntimeGeneration)
            return true;
        if (string.IsNullOrWhiteSpace(_scriptPath))
            return false;

        var cls = string.IsNullOrWhiteSpace(_className)
            ? Path.GetFileNameWithoutExtension(_scriptPath)
            : _className;
        if (!session.TryCreateInstance(_scriptPath, cls, out var instance, out var error))
        {
            EngineDiagnostics.PrintError($"[RlUIControl] {Name}: {error}");
            _bound = false;
            return false;
        }

        _instance = instance;
        _instance.Host = this;
        _className = cls;
        _bound = true;
        _bindGeneration = session.RuntimeGeneration;
        return true;
    }

    void CallRl(string method, params object[] args)
    {
        if (!EnsureBound() || _instance == null)
            return;
        _instance.Host = this;
        ResonanceSession.Current.CallEditor(_instance, method, args);
    }

    RlValue CallRlValue(string method, params object[] args)
    {
        if (!EnsureBound() || _instance == null)
            return RlValue.Null;
        _instance.Host = this;
        return ResonanceSession.Current.CallEditorValue(_instance, method, args);
    }

    /// <summary>
    /// RL → RL call on this control (toast Bind, quick-slot gap, TryAcceptDrop, …).
    /// Returns the RL result boxed for HostBridge (bool/number/string/host/null).
    /// </summary>
    public object? InvokeRl(string method, params object[] args)
    {
        var v = CallRlValue(method, args);
        return RlValueToClr(v);
    }

    /// <summary>Same as <see cref="InvokeRl"/> but coerces the result to bool.</summary>
    public bool InvokeRlBool(string method, params object[] args)
    {
        if (!EnsureBound() || _instance == null)
            return false;
        _instance.Host = this;
        return ResonanceSession.Current.CallEditorBool(_instance, method, args);
    }

    static object? RlValueToClr(RlValue v)
    {
        switch (v.Kind)
        {
            case RlValueKind.Null: return null;
            case RlValueKind.Bool: return v.AsBool();
            case RlValueKind.Number: return v.AsNumber();
            case RlValueKind.String: return v.AsString();
            case RlValueKind.List: return v.Raw; // RlList — ToRlArg must restore FromList
            case RlValueKind.Sequence: return v.Raw;
            case RlValueKind.Object:
            {
                var o = v.AsObject();
                return o.Host ?? o;
            }
            default: return v.Raw;
        }
    }

    public override void OnUpdate(FrameEventArgs args)
    {
        // base.OnUpdate early-outs when hidden — do not CallRl afterward (PMQuests Bind spam).
        if (!IsVisible)
            return;
        base.OnUpdate(args);
        CallRl("OnUpdate", (float)args.Time);
    }

    public override void OnMouseDown(MouseButton button)
    {
        base.OnMouseDown(button);
        CallRl("OnMouseDown", button);
    }

    public override void OnMouseUp(MouseButton button)
    {
        base.OnMouseUp(button);
        CallRl("OnMouseUp", button);
    }

    public override void OnMouseMove(OpenTK.Mathematics.Vector2 position)
    {
        base.OnMouseMove(position);
        CallRl("OnMouseMove", position);
    }

    public override void OnMouseEnter()
    {
        base.OnMouseEnter();
        CallRl("OnMouseEnter");
    }

    public override void OnMouseLeave()
    {
        base.OnMouseLeave();
        CallRl("OnMouseLeave");
    }

    public override void OnDoubleClick(MouseButton button)
    {
        base.OnDoubleClick(button);
        CallRl("OnDoubleClick", button);
    }

    public override void OnDragEnter(object data)
    {
        base.OnDragEnter(data);
        CallRl("OnDragEnter", data);
    }

    public override void OnDragLeave(object data)
    {
        base.OnDragLeave(data);
        CallRl("OnDragLeave", data);
    }

    public override void OnDrop(object data)
    {
        // RL owns drop handling for hosted widgets — do not bubble to Parent.
        CallRl("OnDrop", data);
    }

    public override bool OnMouseWheel(OpenTK.Mathematics.Vector2 offset)
    {
        if (!EnsureBound() || _instance == null)
            return base.OnMouseWheel(offset);
        _instance.Host = this;
        return ResonanceSession.Current.CallEditorBool(_instance, "OnMouseWheel", offset)
               || base.OnMouseWheel(offset);
    }

    public override void OnRender(Draw2D renderer, Font? font)
    {
        var prevDraw = t_renderDraw;
        var prevFont = t_renderFont;
        t_renderDraw = renderer;
        t_renderFont = font;
        try
        {
            // RL owns drawing for custom widgets — skip default filled body.
            // Diagnostics: elements listed under Hidden HUD elements are not drawn (their updates still run).
            if (EngineSettings.HudElementHidden(Name ?? GetType().Name))
                return;
            if (EnsureBound())
            {
                if (!RlProfiling.Enabled)
                {
                    CallRl("OnRender");
                    return;
                }
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                // Commands recorded here carry this element's tag, so their flushes are attributed to it later.
                int prevTag = Draw2DCommands.RecordingTag;
                Draw2DCommands.RecordingTag = Draw2DCommands.TagFor(Name ?? GetType().Name);
                try { CallRl("OnRender"); }
                finally { Draw2DCommands.RecordingTag = prevTag; }
                HudRenderProfile.Record(Name ?? GetType().Name, System.Diagnostics.Stopwatch.GetTimestamp() - t0);
            }
            else
                base.OnRender(renderer, font);
        }
        finally
        {
            t_renderDraw = prevDraw;
            t_renderFont = prevFont;
        }
    }

    /// <summary>
    /// Paint child <see cref="UIControl"/>s during RL <c>OnRender</c>
    /// (e.g. panel chrome → children → edge). No-op outside render.
    /// </summary>
    public void RenderHostChildren()
    {
        var renderer = t_renderDraw;
        if (renderer == null)
            return;
        var font = t_renderFont;
        var children = Children;
        for (int i = 0; i < children.Count; i++)
        {
            if (children[i] is UIControl uiChild && uiChild.IsVisible)
                uiChild.Render(renderer, font);
        }
    }

    /// <summary>Cosmetic backdrop children (e.g. IBlurBG) before panel fill — ConvFrame parity.</summary>
    public void RenderBackdropHostChildren()
    {
        var renderer = t_renderDraw;
        if (renderer == null)
            return;
        var font = t_renderFont;
        var children = Children;
        for (int i = 0; i < children.Count; i++)
        {
            if (children[i] is UIControl uiChild && uiChild.IsVisible && uiChild.IsCosmeticBackdrop)
                uiChild.Render(renderer, font);
        }
    }

    /// <summary>Visible children except cosmetic backdrops (dialogue, portrait, replies).</summary>
    public void RenderHostChildrenNonBackdrop()
    {
        var renderer = t_renderDraw;
        if (renderer == null)
            return;
        var font = t_renderFont;
        var children = Children;
        for (int i = 0; i < children.Count; i++)
        {
            if (children[i] is UIControl uiChild && uiChild.IsVisible && !uiChild.IsCosmeticBackdrop)
                uiChild.Render(renderer, font);
        }
    }
}
