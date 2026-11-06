using OpenTK.Windowing.Common;
using ResonanceLang.Runtime;
using Virtual3D.Core;
using Virtual3D.States;
using VirtualEngine.Resonance;

namespace Virtual3D.World;

/// <summary>
/// <see cref="GameState"/> hosted by Resonance <c>class … &lt; C[GameState]</c>.
/// </summary>
public sealed class RlGameState : GameState, IRlClrBaseHost
{
    RlObject? _instance;
    bool _bound;
    int _bindGeneration = -1;
    string _scriptPath = "";
    string _className = "";
    int _clrBaseDepth;

    public RlGameState() { }

    public RlGameState(string scriptPath, string className)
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

    bool IRlClrBaseHost.IsInClrBaseDispatch => _clrBaseDepth > 0;
    void IRlClrBaseHost.EnterClrBaseDispatch() => _clrBaseDepth++;
    void IRlClrBaseHost.ExitClrBaseDispatch() => _clrBaseDepth = Math.Max(0, _clrBaseDepth - 1);

    void InvalidateBind()
    {
        _bound = false;
        _instance = null;
    }

    bool EnsureBound()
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
            EngineDiagnostics.PrintError($"[RlGameState] {error}");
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

    public override void InitState()
    {
        base.InitState();
        CallRl("InitState");
    }

    public override void UpdateState(FrameEventArgs args)
    {
        base.UpdateState(args);
        CallRl("UpdateState", args.Time);
    }

    public override void RenderState(FrameEventArgs args)
    {
        base.RenderState(args);
        CallRl("RenderState", args.Time);
    }

    public override void ResizeState(ResizeEventArgs e)
    {
        base.ResizeState(e);
        CallRl("ResizeState", e.Width, e.Height);
    }

    public override void DestroyState()
    {
        CallRl("DestroyState");
        base.DestroyState();
    }
}
