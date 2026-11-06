using ResonanceLang.Runtime;
using Virtual3D.Core;
using VirtualEngine.Resonance;

namespace Virtual3D.World;

/// <summary>
/// <see cref="GameGlobal"/> hosted by Resonance <c>class … &lt; C[GameGlobal]</c>.
/// </summary>
public sealed class RlGameGlobal : GameGlobal, IRlClrBaseHost
{
    RlObject? _instance;
    bool _bound;
    int _bindGeneration = -1;
    string _scriptPath = "";
    string _className = "";
    int _clrBaseDepth;

    public RlGameGlobal() { }

    public RlGameGlobal(string scriptPath, string className)
    {
        _scriptPath = scriptPath ?? "";
        _className = className ?? "";
    }

    public string ScriptPath => _scriptPath;
    public string ClassName => _className;
    public RlObject? Instance => _instance;

    bool IRlClrBaseHost.IsInClrBaseDispatch => _clrBaseDepth > 0;
    void IRlClrBaseHost.EnterClrBaseDispatch() => _clrBaseDepth++;
    void IRlClrBaseHost.ExitClrBaseDispatch() => _clrBaseDepth = Math.Max(0, _clrBaseDepth - 1);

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
            EngineDiagnostics.PrintError($"[RlGameGlobal] {error}");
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

    public override void OnStart() => CallRl("OnStart");
    public override void OnStop() => CallRl("OnStop");
    public override void OnUpdate(float deltaSeconds) => CallRl("OnUpdate", deltaSeconds);
    public override void OnSceneLoaded(GameGraph? graph) => CallRl("OnSceneLoaded", graph!);
}
