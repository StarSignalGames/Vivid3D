using System.ComponentModel;
using ResonanceLang.Runtime;
using Virtual3D.Core;
using VirtualEngine.Resonance;

namespace Virtual3D.World;

/// <summary>
/// <see cref="CustomEvent"/> hosted by Resonance <c>class … &lt; C[CustomEvent]</c>.
/// </summary>
public sealed class RlCustomEvent : CustomEvent, IRlClrBaseHost
{
    RlObject? _instance;
    bool _bound;
    int _bindGeneration = -1;
    string _scriptPath = "";
    string _className = "";
    int _clrBaseDepth;
    bool _complete;

    public RlCustomEvent() { }

    public RlCustomEvent(string scriptPath, string className)
    {
        _scriptPath = scriptPath ?? "";
        _className = className ?? "";
    }

    [Browsable(false)]
    public string ScriptPath
    {
        get => _scriptPath;
        set { _scriptPath = value ?? ""; InvalidateBind(); }
    }

    [Browsable(false)]
    public string ClassName
    {
        get => _className;
        set { _className = value ?? ""; InvalidateBind(); }
    }

    public override bool Complete => _complete;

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
            EngineDiagnostics.PrintError($"[RlCustomEvent] {error}");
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

    /// <summary>RL scripts call this (via host) when the event finishes.</summary>
    public void MarkComplete() => _complete = true;

    /// <summary>Copy Event Editor property bag onto RL instance fields before Execute.</summary>
    public void ApplyRlProperties(Dictionary<string, object>? properties)
    {
        if (properties == null || properties.Count == 0 || !EnsureBound() || _instance == null)
            return;
        foreach (var (key, val) in properties)
        {
            if (val == null)
                continue;
            if (val is string s)
                _instance.Fields[key] = RlValue.FromString(s);
            else if (val is bool b)
                _instance.Fields[key] = RlValue.FromBool(b);
            else if (val is float f)
                _instance.Fields[key] = RlValue.FromNumber(f);
            else if (val is double d)
                _instance.Fields[key] = RlValue.FromNumber(d);
            else if (val is int i)
                _instance.Fields[key] = RlValue.FromNumber(i);
            else
                _instance.Fields[key] = RlValue.FromString(val.ToString() ?? "");
        }
    }

    public override void Execute(CustomEventContext context)
    {
        _complete = false;
        CallRl("Execute");
        // Sync WaitUntilComplete if RL cleared it during Execute (e.g. AddQuest).
        if (!WaitUntilComplete)
            _complete = true;
        // Host MarkComplete during Execute already set _complete; leave blocking waits intact.
    }

    public override void Update(float dt, CustomEventContext context)
    {
        CallRl("Update", dt);
        // Poll RL `Complete` bool field if present.
        if (_instance != null &&
            _instance.Fields.TryGetValue("Complete", out var v) &&
            v.Kind == RlValueKind.Bool &&
            v.AsBool())
            _complete = true;
    }
}
