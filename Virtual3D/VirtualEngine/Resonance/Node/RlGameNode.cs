using System.ComponentModel;
using ResonanceLang.Runtime;
using Virtual3D.Core;
using Virtual3D.UI;
using VirtualEngine.Resonance;

namespace Virtual3D.World;

/// <summary>
/// GameNode hosted by a Resonance <c>class … &lt; GameNode</c> script — same lifecycle as a C# GameNode.
/// </summary>
public class RlGameNode : GameNode
{
    RlObject? _instance;
    bool _bound;
    int _bindGeneration = -1;
    string _scriptPath = "";
    string _className = "";
    string _scriptPropsJson = "{}";
    readonly RlScriptProperties _props = new();

    public RlGameNode()
    {
        Name = "RlGameNode";
    }

    public RlScriptProperties ScriptProperties => _props;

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

    /// <summary>Serialized mirror of RL fields (floats, Vec*, node refs).</summary>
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

    bool _schemaReady;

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
            EngineDiagnostics.PrintError($"[RlGameNode] {Name}: {error}");
            _bound = false;
            // Keep any prior _instance — Stop/Update may still be mid CallRl.
            return false;
        }

        _instance = instance;
        _instance.Host = this;
        _className = cls;
        _bound = true;
        _bindGeneration = session.RuntimeGeneration;
        _props.RebuildSchemaFrom(instance.Type);
        _props.LoadJson(_scriptPropsJson);
        _schemaReady = true;
        _props.ResolveNodeRefs(Graph);
        _props.PushToInstance(instance, Graph);
        return true;
    }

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
        base.OnInit();
        CallRl("OnInit", syncProps: true);
    }

    public override void OnPlacedInEditor()
    {
        base.OnPlacedInEditor();
        CallRl("OnPlacedInEditor", syncProps: true);
    }

    public override void Play()
    {
        bool wasPlaying = IsPlaying;
        base.Play();
        if (!wasPlaying)
            CallRl("OnPlay", syncProps: true);
    }

    public override void Stop()
    {
        bool wasPlaying = IsPlaying;
        if (wasPlaying)
            CallRl("OnStop", syncProps: true);
        base.Stop();
    }

    public override void Update(float dt)
    {
        base.Update(dt);
        if (IsPlaying)
            CallRl("OnUpdate", syncProps: false, dt);
    }
}
