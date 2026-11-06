using System.ComponentModel;
using System.Text.Json;
using ResonanceLang.Runtime;
using Virtual3D.Core;
using Virtual3D.UI;
using VirtualEngine.Resonance;

namespace Virtual3D.World;

/// <summary>
/// C# host for Resonance <c>class … &lt; NodeInteraction</c> / <c>C[NodeInteraction]</c>.
/// Play-mode <b>E</b> routes through <see cref="Clicked"/> via NodeInteractionSystem.
/// </summary>
public class RlNodeInteraction : NodeInteraction, IRlClrBaseHost
{
    RlObject? _instance;
    bool _bound;
    int _bindGeneration = -1;
    string _scriptPath = "";
    string _className = "";
    string _scriptPropsJson = "{}";
    bool _schemaReady;
    int _clrBaseDepth;
    readonly RlScriptProperties _props = new();

    public RlNodeInteraction()
    {
        Name = "RlNodeInteraction";
        Category = "Resonance";
    }

    public RlScriptProperties ScriptProperties => _props;

    bool IRlClrBaseHost.IsInClrBaseDispatch => _clrBaseDepth > 0;
    void IRlClrBaseHost.EnterClrBaseDispatch() => _clrBaseDepth++;
    void IRlClrBaseHost.ExitClrBaseDispatch() => _clrBaseDepth = Math.Max(0, _clrBaseDepth - 1);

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

    /// <summary>Merge scene Property bag into ScriptPropsJson (Axis, Amount, TopNode refs, …).</summary>
    public void ApplyScenePropertyBag(Dictionary<string, object?>? bag)
    {
        if (bag == null || bag.Count == 0)
            return;
        try
        {
            var filtered = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (k, v) in bag)
            {
                if (k is "Name" or "IsActive" or "ScriptPath" or "ClassName" or "ScriptPropsJson")
                    continue;
                filtered[k] = v;
            }
            if (filtered.Count == 0)
                return;
            var json = JsonSerializer.Serialize(filtered);
            _scriptPropsJson = json;
            _props.LoadJson(json);
            if (_instance != null)
            {
                _props.ResolveNodeRefs(Node?.Graph);
                _props.PushToInstance(_instance, Node?.Graph);
            }
        }
        catch (Exception ex)
        {
            EngineDiagnostics.PrintError($"[RlNodeInteraction] ApplyScenePropertyBag: {ex.Message}");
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
            EngineDiagnostics.PrintError($"[RlNodeInteraction] {Name}: {error}");
            _bound = false;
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
        _props.ResolveNodeRefs(Node?.Graph);
        _props.PushToInstance(instance, Node?.Graph);
        return true;
    }

    void CallRl(string method, params object[] args)
    {
        if (!EnsureBound() || _instance == null)
            return;
        var inst = _instance;
        inst.Host = this;
        // UpdateInteraction is hot (every interactable × every frame). Never Push/Pull/
        // FindNodeByStableId here — NeedsNodeRefResolve retries were walking NYBridge
        // every tick and collapsing play to ~40fps. Refs resolve on EnsureBound/OnAttach/click.
        bool hotTick = string.Equals(method, "UpdateInteraction", StringComparison.Ordinal);
        try
        {
            if (!hotTick)
            {
                _props.ResolveNodeRefs(Node?.Graph);
                _props.PushToInstance(inst, Node?.Graph);
            }
            ResonanceSession.Current.Call(Node, null, inst, method, args);
        }
        finally
        {
            if (!hotTick)
            {
                var live = _instance ?? inst;
                _props.PullFromInstance(live);
                if (_schemaReady)
                    _scriptPropsJson = _props.ToJson();
            }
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

    public override void UpdateInteraction(float dt)
    {
        if (_clrBaseDepth > 0)
        {
            base.UpdateInteraction(dt);
            return;
        }
        CallRl("UpdateInteraction", dt);
    }

    public override void Clicked()
    {
        if (_clrBaseDepth > 0)
        {
            base.Clicked();
            return;
        }
        CallRl("Clicked");
    }

    public override void DoubleClicked()
    {
        if (_clrBaseDepth > 0)
        {
            base.DoubleClicked();
            return;
        }
        CallRl("DoubleClicked");
    }

    public override void Used()
    {
        if (_clrBaseDepth > 0)
        {
            base.Used();
            return;
        }
        CallRl("Used");
    }

    public override void Entered()
    {
        if (_clrBaseDepth > 0)
        {
            base.Entered();
            return;
        }
        CallRl("Entered");
    }

    public override void Left()
    {
        if (_clrBaseDepth > 0)
        {
            base.Left();
            return;
        }
        CallRl("Left");
    }
}
