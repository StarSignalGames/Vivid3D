using System.ComponentModel;
using ResonanceLang.Runtime;
using Virtual3D.Core;
using Virtual3D.UI;
using VirtualEngine.Resonance;

namespace Virtual3D.World;

/// <summary>
/// <see cref="FPSController"/> hosted by Resonance
/// <c>class … &lt; C[FPSController]</c> (or legacy <c>&lt; FPSController</c> mod).
/// </summary>
public class RlFpsController : FPSController, IRlClrBaseHost
{
    RlObject? _instance;
    bool _bound;
    int _bindGeneration = -1;
    string _scriptPath = "";
    string _className = "";
    string _scriptPropsJson = "{}";
    bool _schemaReady;
    int _clrBaseDepth;
    bool _hasUpdate;
    bool _hasStop;
    bool _hasOnStop;
    bool _hasGetTargetMoveSpeed;
    bool _hasSnapAimToHip;
    readonly RlScriptProperties _props = new();

    public RlFpsController()
    {
        Name = "RlFpsController";
    }

    public RlScriptProperties ScriptProperties => _props;

    bool IRlClrBaseHost.IsInClrBaseDispatch => _clrBaseDepth > 0;
    void IRlClrBaseHost.EnterClrBaseDispatch() => _clrBaseDepth++;
    void IRlClrBaseHost.ExitClrBaseDispatch() => _clrBaseDepth = Math.Max(0, _clrBaseDepth - 1);

    [ShowInEditor]
    [Category("Resonance")]
    [Description("Project-relative or absolute path to the .rl script.")]
    public string ScriptPath
    {
        get => _scriptPath;
        set
        {
            _scriptPath = value ?? "";
            InvalidateBind();
        }
    }

    [ShowInEditor]
    [Category("Resonance")]
    [Description("RL class name (defaults to file name without extension).")]
    public string ClassName
    {
        get => _className;
        set
        {
            _className = value ?? "";
            InvalidateBind();
        }
    }

    [Browsable(false)]
    public string ScriptPropsJson
    {
        get
        {
            PersistPropsToJson();
            return _scriptPropsJson;
        }
        set
        {
            _scriptPropsJson = string.IsNullOrWhiteSpace(value) ? "{}" : value;
            _props.LoadJson(_scriptPropsJson);
        }
    }

    public bool TryGetInstance(out RlObject instance)
    {
        instance = null!;
        if (!EnsureBound() || _instance == null)
            return false;
        instance = _instance;
        return true;
    }

    void InvalidateBind()
    {
        _bound = false;
        _instance = null;
    }

    void PersistPropsToJson()
    {
        if (_schemaReady)
            _scriptPropsJson = _props.ToJson();
    }

    public bool EnsureBound()
    {
        var session = ResonanceSession.Current;
        if (_bound && _instance != null && _bindGeneration == session.RuntimeGeneration)
            return true;
        if (string.IsNullOrWhiteSpace(ScriptPath))
            return false;

        var cls = string.IsNullOrWhiteSpace(ClassName)
            ? Path.GetFileNameWithoutExtension(ScriptPath)
            : ClassName;
        if (!session.TryCreateInstance(ScriptPath, cls, out var instance, out var error))
        {
            EngineDiagnostics.PrintError($"[RlFpsController] {Name}: {error}");
            _bound = false;
            // Keep any prior _instance — Stop/Update may still be mid CallRl.
            return false;
        }

        _instance = instance;
        _instance.Host = this;
        _className = cls;
        _bound = true;
        _bindGeneration = session.RuntimeGeneration;
        CacheMethodFlags(instance.Type);
        _props.RebuildSchemaFrom(instance.Type);
        _props.LoadJson(_scriptPropsJson);
        _schemaReady = true;
        _props.ResolveNodeRefs(Graph);
        _props.PushToInstance(instance, Graph);
        return true;
    }

    void CacheMethodFlags(RlClassType type)
    {
        _hasUpdate = FindRlMethod(type, "Update");
        _hasStop = FindRlMethod(type, "Stop");
        _hasOnStop = FindRlMethod(type, "OnStop");
        _hasGetTargetMoveSpeed = FindRlMethod(type, "GetTargetMoveSpeed");
        _hasSnapAimToHip = FindRlMethod(type, "SnapAimToHip");
    }

    bool HasRlMethod(string method) =>
        EnsureBound() && _instance != null &&
        FindRlMethod(_instance.Type, method);

    static bool FindRlMethod(RlClassType type, string name)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            if (t.Methods.ContainsKey(name))
                return true;
        }
        return false;
    }

    /// <param name="syncProps">
    /// When false (per-frame Update), skip Push/Pull/JSON — editor props are not mutated in play tick.
    /// </param>
    void CallRl(string method, bool syncProps, params object[] args)
    {
        if (!EnsureBound() || _instance == null) return;
        var inst = _instance;
        inst.Host = this;
        try
        {
            if (syncProps)
            {
                _props.ResolveNodeRefs(Graph);
                _props.PushToInstance(inst, Graph);
            }
            ResonanceSession.Current.Call(this, null, inst, method, args);
        }
        finally
        {
            if (syncProps)
            {
                var live = _instance ?? inst;
                _props.PullFromInstance(live);
                _props.PullLinkedNodeRefs();
                PersistPropsToJson();
            }
        }
    }

    public override void OnInit()
    {
        if (_clrBaseDepth > 0)
        {
            base.OnInit();
            EnsurePlayUiComponent();
            return;
        }
        if (HasRlMethod("OnInit"))
            CallRl("OnInit", syncProps: true);
        else
            base.OnInit();
        EnsurePlayUiComponent();
    }

    /// <summary>
    /// Tab/Esc overlays live on <c>UIComponent.rl</c>. NYBridge scenes serialize it on the player;
    /// Depot1 and other scenes often ship with an empty Components list — attach it here so play UI works.
    /// </summary>
    void EnsurePlayUiComponent()
    {
        var children = Children;
        for (int i = 0; i < children.Count; i++)
        {
            if (children[i] is RlGameComponent rl &&
                string.Equals(rl.ClassName, "UIComponent", StringComparison.OrdinalIgnoreCase))
                return;
            if (children[i] is GameComponent gc &&
                string.Equals(gc.GetType().Name, "UIComponent", StringComparison.OrdinalIgnoreCase))
                return;
        }

        const string relative = "Code/GameUI/PlayerMenu/UIComponent.rl";
        var session = ResonanceSession.Current;
        string scriptPath = relative;
        if (session.TryFindScriptForClass("UIComponent", out var found, out _))
            scriptPath = found;

        try
        {
            AddComponent(new RlGameComponent
            {
                Name = "UIComponent",
                ScriptPath = scriptPath,
                ClassName = "UIComponent",
                Category = "Gameplay"
            });
        }
        catch (Exception ex)
        {
            EngineDiagnostics.PrintError($"[RlFpsController] Failed to attach UIComponent: {ex.Message}");
        }
    }

    public override void OnPlacedInEditor()
    {
        if (_clrBaseDepth > 0)
        {
            base.OnPlacedInEditor();
            return;
        }
        base.OnPlacedInEditor();
        if (HasRlMethod("OnPlacedInEditor"))
            CallRl("OnPlacedInEditor", syncProps: true);
    }

    public override void Play()
    {
        if (_clrBaseDepth > 0)
        {
            base.Play();
            return;
        }
        bool wasPlaying = IsPlaying;
        base.Play();
        if (!wasPlaying && HasRlMethod("OnPlay"))
            CallRl("OnPlay", syncProps: true);
    }

    public override void Stop()
    {
        if (_clrBaseDepth > 0)
        {
            base.Stop();
            return;
        }
        if (EnsureBound() && _hasStop && _instance != null)
        {
            if (_instance.Type.TryGetCompiled("Stop", 0, out var compiled) &&
                compiled.Entry is Action<RlObject> fast)
            {
                _instance.Host = this;
                fast(_instance);
            }
            else
                CallRl("Stop", syncProps: true);
        }
        else if (EnsureBound() && _hasOnStop)
            CallRl("OnStop", syncProps: true);
        else
            base.Stop();
    }

    public override void Update(float dt)
    {
        if (_clrBaseDepth > 0)
        {
            base.Update(dt);
            return;
        }
        // Fast path: AST→CLR compiled Update (no interpreter / no Push-Pull).
        if (IsPlaying && _bound && _hasUpdate && _instance != null &&
            _bindGeneration == ResonanceSession.Current.RuntimeGeneration)
        {
            if (_instance.Type.TryGetCompiled("Update", 1, out var compiled) &&
                compiled.Entry is Action<RlObject, float> fast)
            {
                _instance.Host = this;
                fast(_instance, dt);
                return;
            }
            CallRl("Update", syncProps: false, dt);
            return;
        }
        if (IsPlaying && HasRlMethod("Update"))
            CallRl("Update", syncProps: false, dt);
        else
            base.Update(dt);
    }

    /// <inheritdoc />
    public override float WeaponAimBlend
    {
        get
        {
            if (!EnsureBound() || _instance == null)
                return 0f;
            if (_instance.Fields.TryGetValue("_aim", out var v))
            {
                try { return (float)v.AsNumber(); }
                catch { return 0f; }
            }
            return 0f;
        }
    }

    /// <inheritdoc />
    public override void SnapAimToHip()
    {
        if (EnsureBound() && _hasSnapAimToHip && _instance != null)
        {
            if (_instance.Type.TryGetCompiled("SnapAimToHip", 0, out var compiled) &&
                compiled.Entry is Action<RlObject> fast)
            {
                _instance.Host = this;
                fast(_instance);
            }
            else
                CallRl("SnapAimToHip", syncProps: false);
        }
    }

    public override float GetTargetMoveSpeed()
    {
        if (_clrBaseDepth > 0)
            return base.GetTargetMoveSpeed();
        if (_bound && _hasGetTargetMoveSpeed && _instance != null)
        {
            _instance.Host = this;
            if (_instance.Type.TryGetCompiled("GetTargetMoveSpeed", 0, out var compiled) &&
                compiled.Entry is Func<RlObject, float> fast)
                return fast(_instance);
            if (ResonanceSession.Current.Runtime.TryCallMethod(_instance, "GetTargetMoveSpeed", out var result))
            {
                try { return (float)result.AsNumber(); }
                catch { }
            }
        }
        else if (HasRlMethod("GetTargetMoveSpeed") && _instance != null)
        {
            _instance.Host = this;
            if (ResonanceSession.Current.Runtime.TryCallMethod(_instance, "GetTargetMoveSpeed", out var result))
            {
                try { return (float)result.AsNumber(); }
                catch { }
            }
        }
        return base.GetTargetMoveSpeed();
    }
}
