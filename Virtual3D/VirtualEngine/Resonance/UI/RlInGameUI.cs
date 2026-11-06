using OpenTK.Mathematics;
using ResonanceLang.Runtime;
using Virtual3D.Core;
using Virtual3D.UI;
using VirtualEngine.Resonance;

namespace Virtual3D.World;

/// <summary>
/// <see cref="InGameUI"/> hosted by Resonance <c>class … &lt; C[InGameUI]</c>.
/// </summary>
public sealed class RlInGameUI : InGameUI, IRlClrBaseHost
{
    RlObject? _instance;
    bool _bound;
    int _bindGeneration = -1;
    string _scriptPath = "";
    string _className = "";
    int _clrBaseDepth;
    [ThreadStatic] static UICollection? t_buildUi;
    [ThreadStatic] static Vector2 t_buildViewport;

    public RlInGameUI() { }

    public RlInGameUI(string scriptPath, string className)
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

    public static UICollection? CurrentBuildUi => t_buildUi;
    public static Vector2 CurrentBuildViewport => t_buildViewport;

    bool IRlClrBaseHost.IsInClrBaseDispatch => _clrBaseDepth > 0;
    void IRlClrBaseHost.EnterClrBaseDispatch() => _clrBaseDepth++;
    void IRlClrBaseHost.ExitClrBaseDispatch() => _clrBaseDepth = Math.Max(0, _clrBaseDepth - 1);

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
            EngineDiagnostics.PrintError($"[RlInGameUI] {error}");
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

    bool CallRlBool(string method, params object[] args)
    {
        if (!EnsureBound() || _instance == null)
            return false;
        _instance.Host = this;
        return ResonanceSession.Current.CallEditorBool(_instance, method, args);
    }

    /// <summary>Factory used from RL / C# to open a menu.</summary>
    public static RlInGameUI Open(string scriptPath, string className)
    {
        var ui = new RlInGameUI(scriptPath, className);
        ui.Show();
        return ui;
    }

    /// <summary>True when this host runs the given RL class (for UIComponent type checks).</summary>
    public bool IsRlClass(string className) =>
        !string.IsNullOrEmpty(className) &&
        string.Equals(_className, className, StringComparison.OrdinalIgnoreCase);

    protected override void OnBuild(UICollection ui, Vector2 viewport)
    {
        t_buildUi = ui;
        t_buildViewport = viewport;
        try
        {
            CallRl("OnBuild");
        }
        finally
        {
            t_buildUi = null;
        }
    }

    protected override void OnShown() => CallRl("OnShown");

    protected override void OnRemoved() => CallRl("OnRemoved");

    protected override void OnLayoutApplied() => CallRl("OnLayoutApplied");

    /// <summary>Optional per-frame tick; RL <c>UpdateFrame</c> may return true to consume Tab/Esc.</summary>
    public bool UpdateFrame(float dt) => CallRlBool("UpdateFrame", dt);

    /// <summary>RL <c>PlayerMenu.ShowItemView</c> (3D item preview).</summary>
    public void ShowItemView(object? item) => CallRl("ShowItemView", item!);

    // Public Place* wrappers so RL HostBridge can layout controls during OnBuild.
    public void RlPlaceFill(UIControl control) => PlaceFill(control);
    public void RlPlace(UIControl control, Vector2 anchor, Vector2 size) => Place(control, anchor, size);
    public void RlPlaceCentered(UIControl control, Vector2 anchor, Vector2 size) =>
        PlaceCentered(control, anchor, size);
    public void RlPlace(UIControl control, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax) =>
        Place(control, anchorMin, anchorMax, offsetMin, offsetMax);
}
