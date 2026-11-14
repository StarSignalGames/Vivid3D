using System.ComponentModel;
using ResonanceLang.Runtime;
using Vivid3D.Core;
using Vivid3D.UI;
using VirtualEngine.Resonance;

namespace Vivid3D.World;

/// <summary>GameComponent hosted by Resonance <c>class … &lt; GameComponent</c>.</summary>
public class RlGameComponent : GameComponent
{
    RlObject? _instance;
    bool _bound;
    int _bindGeneration = -1;
    string _scriptPath = "";
    string _className = "";
    string _scriptPropsJson = "{}";
    bool _schemaReady;
    readonly RlScriptProperties _props = new();

    public RlGameComponent()
    {
        Name = "RlGameComponent";
        Category = "Resonance";
    }

    public RlScriptProperties ScriptProperties => _props;

    [ShowInEditor]
    [Category("Resonance")]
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
            if (_schemaReady)
                _scriptPropsJson = _props.ToJson();
            return _scriptPropsJson;
        }
        set
        {
            _scriptPropsJson = string.IsNullOrWhiteSpace(value) ? "{}" : value;
            _props.LoadJson(_scriptPropsJson);
        }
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
        if (string.IsNullOrWhiteSpace(ScriptPath))
            return false;

        var cls = string.IsNullOrWhiteSpace(ClassName)
            ? Path.GetFileNameWithoutExtension(ScriptPath)
            : ClassName;
        if (!session.TryCreateInstance(ScriptPath, cls, out var instance, out var error))
        {
            EngineDiagnostics.PrintError($"[RlGameComponent] {Name}: {error}");
            _bound = false;
            // Keep any prior _instance — detach/update may still be mid CallRl.
            return false;
        }

        // The JSON mirror is refreshed on demand (ScriptPropsJson getter); capture the live values before a rebind reloads them.
        _instance = instance;
        _instance.Host = this;
        _className = cls;
        _bound = true;
        _bindGeneration = session.RuntimeGeneration;
        if (_schemaReady)
            _scriptPropsJson = _props.ToJson();
        _props.RebuildSchemaFrom(instance.Type);
        _props.LoadJson(_scriptPropsJson);
        _schemaReady = true;
        _props.ResolveNodeRefs(Owner?.Graph);
        _props.PushToInstance(instance, Owner?.Graph);
        return true;
    }

    void CallRl(string method, params object[] args)
    {
        if (!EnsureBound() || _instance == null) return;
        var inst = _instance;
        inst.Host = this;
        var owner = Owner as GraphNode;
        try
        {
            _props.ResolveNodeRefs(owner?.Graph);
            _props.PushToInstance(inst, owner?.Graph);
            ResonanceSession.Current.Call(owner, this, inst, method, args);
        }
        finally
        {
            var live = _instance ?? inst;
            _props.PullFromInstance(live);
        }
    }

    public override void OnAttach()
    {
        base.OnAttach();
        CallRl("OnAttach");
    }

    public override void OnDetach()
    {
        CallRl("OnDetach");
        base.OnDetach();
    }

    public override void OnUpdate(float dt)
    {
        base.OnUpdate(dt);
        if (Owner is GraphNode { IsPlaying: true })
            CallRl("OnUpdate", dt);
    }

    public override void OnRender()
    {
        base.OnRender();
        CallRl("OnRender");
    }
}
