using System;
using System.ComponentModel;
using OpenTK.Mathematics;
using ResonanceLang.Runtime;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.UI;
using Virtual3D.World;
using VirtualEngine.Resonance;

namespace Virtual3D.World;

/// <summary>
/// <see cref="HudBase"/> hosted by Resonance <c>class … &lt; C[HudBase]</c>.
/// SceneHudRuntime creates this when the scene HUD class resolves to an RL script.
/// </summary>
public sealed class RlHudBase : HudBase, IRlClrBaseHost
{
    RlObject? _instance;
    bool _bound;
    int _bindGeneration = -1;
    string _scriptPath = "";
    string _className = "";
    int _clrBaseDepth;

    public RlHudBase() { }

    public RlHudBase(string scriptPath, string className)
    {
        _scriptPath = scriptPath ?? "";
        _className = className ?? "";
    }

    public string ScriptPath
    {
        get => _scriptPath;
        set { _scriptPath = value ?? ""; InvalidateBind(); }
    }

    public string ClassName
    {
        get => _className;
        set { _className = value ?? ""; InvalidateBind(); }
    }

    public RlObject? Instance => _instance;

    bool IRlClrBaseHost.IsInClrBaseDispatch => _clrBaseDepth > 0;
    void IRlClrBaseHost.EnterClrBaseDispatch() => _clrBaseDepth++;
    void IRlClrBaseHost.ExitClrBaseDispatch() => _clrBaseDepth = Math.Max(0, _clrBaseDepth - 1);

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
            EngineDiagnostics.PrintError($"[RlHudBase] {error}");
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

    public override void OnInit()
    {
        CallRl("OnInit");
    }

    public override void OnUpdate(float dt)
    {
        if (!RlProfiling.Enabled)
        {
            CallRl("OnUpdate", dt);
            return;
        }
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        CallRl("OnUpdate", dt);
        HudRenderProfile.Record("HudBase.OnUpdate", System.Diagnostics.Stopwatch.GetTimestamp() - t0);
    }

    public override void OnDrawHud()
    {
        if (!RlProfiling.Enabled)
        {
            CallRl("OnDrawHud");
            return;
        }
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        CallRl("OnDrawHud");
        HudRenderProfile.Record("DrawHud." + (_instance?.Type.Name ?? "?"), System.Diagnostics.Stopwatch.GetTimestamp() - t0);
    }

    public override void OnDestroy()
    {
        CallRl("OnDestroy");
        base.OnDestroy();
    }

    /// <summary>Mounted play UI. <see cref="HudBase"/> keeps <c>HostUI</c> protected; RL reads this.</summary>
    public GameUI? MountedUI => HostUI;

    /// <summary>RL helper: create an <see cref="RlUIControl"/> bound to a project script and add it as a HUD root.</summary>
    public RlUIControl AddRlHudRoot(string scriptPath, string className)
    {
        var control = new RlUIControl(scriptPath, className);
        AddHudRoot(control);
        return control;
    }

    /// <summary>
    /// Mount a CLR <see cref="UIControl"/> as a HUD root (skip Resonance OnRender — hot play chrome).
    /// </summary>
    public UIControl AddClrHudRoot(UIControl control)
    {
        if (control == null)
            throw new ArgumentNullException(nameof(control));
        AddHudRoot(control);
        return control;
    }

    /// <summary>Remove a root added with <see cref="AddRlHudRoot"/> / <see cref="AddClrHudRoot"/>.</summary>
    public void RemoveRlHudRoot(UIControl? control) => RemoveHudRoot(control);
}
