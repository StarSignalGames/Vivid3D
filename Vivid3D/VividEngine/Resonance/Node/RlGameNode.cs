using System.ComponentModel;
using ResonanceLang.Runtime;
using Vivid3D.Core;
using Vivid3D.UI;
using VirtualEngine.Resonance;

namespace Vivid3D.World;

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

    /// <summary>
    /// Material edits made in the Properties editor's "[Material]" sections (see <see cref="MaterialOverrides"/>).
    /// Saved with the scene and re-applied after init / scene load.
    /// </summary>
    [Browsable(false)]
    public string MaterialOverridesJson { get; set; } = "";

    public bool TryGetInstance(out RlObject instance)
    {
        instance = null!;
        if (!EnsureBound() || _instance == null)
            return false;
        instance = _instance;
        return true;
    }

    /// <summary>
    /// Call a method of this node's Resonance script by name (strings, numbers and bools as arguments). Lets C#
    /// project code (a CustomEvent, an editor tool) hand work to a script class without referencing Resonance.
    /// Returns false when the node has no bound script. A method the script does not define is a no-op.
    /// </summary>
    public bool InvokeScript(string method, params object[] args)
    {
        if (string.IsNullOrWhiteSpace(method) || !EnsureBound() || _instance == null)
            return false;
        CallRl(method, syncProps: false, args);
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
        MaterialOverrides.Apply(this);
    }

    /// <summary>Scene load does not run RL OnInit; give scripts an `OnSceneLoaded` hook (editor + play).</summary>
    internal override void RestoreAfterSceneLoad()
    {
        base.RestoreAfterSceneLoad();
        try
        {
            CallRl("OnSceneLoaded", syncProps: true);
            MaterialOverrides.Apply(this);
        }
        catch (Exception ex)
        {
            EngineDiagnostics.PrintError($"[RlGameNode] {Name}: OnSceneLoaded: {ex.Message}");
        }
    }

    public override void OnPlacedInEditor()
    {
        base.OnPlacedInEditor();
        CallRl("OnPlacedInEditor", syncProps: true);
    }

    /// <summary>Gives scripts an `OnPositionedInEditor` hook, run once the dropped node has its position.</summary>
    public override void OnPositionedInEditor()
    {
        base.OnPositionedInEditor();
        try
        {
            CallRl("OnPositionedInEditor", syncProps: true);
        }
        catch (Exception ex)
        {
            EngineDiagnostics.PrintError($"[RlGameNode] {Name}: OnPositionedInEditor: {ex.Message}");
        }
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
        // Same gate as GraphNode.Update: a hidden or deactivated node must not keep running its script.
        if (IsPlaying && GraphNode.IsEffectivelyVisible(this) && GraphNode.IsEffectivelyUpdateEnabled(this))
            CallRl("OnUpdate", syncProps: false, dt);
        else if (!IsPlaying)
            EditorUpdate(dt);
        if (RlProfiling.Enabled) ExceptionWatch.Tick();
    }

    int _editorHookGeneration = -1;
    bool _hasEditorUpdate;
    bool _editorUpdateFailed;

    /// <summary>
    /// Gives scripts an `OnEditorUpdate(dt)` hook that runs every frame while NOT playing (editing a scene), so a
    /// node can keep itself in step with what the editor changes (e.g. a glow that follows a planet's size).
    /// Only scripts that define the method pay anything; one that throws is switched off until it is reloaded.
    /// </summary>
    void EditorUpdate(float dt)
    {
        if (_editorUpdateFailed && _editorHookGeneration == _bindGeneration)
            return;
        if (!GraphNode.IsEffectivelyVisible(this) || !EnsureBound() || _instance == null)
            return;

        if (_editorHookGeneration != _bindGeneration)
        {
            _editorHookGeneration = _bindGeneration;
            _editorUpdateFailed = false;
            _hasEditorUpdate = false;
            for (var t = _instance.Type; t != null; t = t.BaseType)
            {
                if (t.Methods.ContainsKey("OnEditorUpdate"))
                {
                    _hasEditorUpdate = true;
                    break;
                }
            }
        }

        if (!_hasEditorUpdate)
            return;
        try
        {
            CallRl("OnEditorUpdate", syncProps: false, dt);
        }
        catch (Exception ex)
        {
            _editorUpdateFailed = true;
            EngineDiagnostics.PrintError($"[RlGameNode] {Name}: OnEditorUpdate: {ex.Message}");
        }
    }
}

// Temporary diagnostics: counts first-chance exceptions and prints the top types about every 2 seconds of play.
internal static class ExceptionWatch
{
    static readonly object Gate = new();
    static readonly Dictionary<string, int> Counts = new();
    static int _total;
    static long _lastPrintTicks;
    static bool _installed;

    static void Install()
    {
        _installed = true;
        _lastPrintTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            lock (Gate)
            {
                _total++;
                string msg = e.Exception.Message;
                if (msg.Length > 90) msg = msg[..90];
                string key = e.Exception.GetType().Name + ": " + msg;
                Counts.TryGetValue(key, out int n);
                Counts[key] = n + 1;
            }
        };
    }

    public static void Tick()
    {
        if (!_installed) Install();
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if ((now - _lastPrintTicks) < 2 * System.Diagnostics.Stopwatch.Frequency)
            return;
        lock (Gate)
        {
            _lastPrintTicks = now;
            var sb = new System.Text.StringBuilder($"[Exceptions] last 2s: {_total} first-chance");
            foreach (var kv in Counts.OrderByDescending(k => k.Value).Take(4))
                sb.Append($" | {kv.Value}x {kv.Key}");
            EngineDiagnostics.Print(sb.ToString());
            _total = 0;
            Counts.Clear();
        }
    }
}

