using System.ComponentModel;
using OpenTK.Mathematics;
using ResonanceLang.Runtime;
using Virtual3D.Core;
using Virtual3D.Draw;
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
        // RL field initializers (ViewModelPath, AimSpeed, …) live on the new instance.
        // Schema defaults are 0 / "" — pushing those first wiped the path, so the arms never spawned.
        _props.PullFromInstance(instance);
        _props.LoadJson(_scriptPropsJson);
        // Saved ScriptPropsJson used to be "" because schema defaults were pushed
        // over the script initializer. Fill those blanks back from the script.
        bool restoredPaths = _props.RestoreBlankStringsFromInstance(instance);
        _schemaReady = true;
        if (restoredPaths)
            PersistPropsToJson();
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
        EnsureFpsViewModel();
    }

    /// <summary>
    /// Scene load does not run RL OnInit. Spawn the pistol arms once the camera child exists.
    /// </summary>
    internal override void RestoreAfterSceneLoad()
    {
        base.RestoreAfterSceneLoad();
        try
        {
            EnsureFpsViewModel();
        }
        catch (Exception ex)
        {
            EngineDiagnostics.PrintError($"[RlFpsController] Viewmodel: {ex.Message}");
        }
    }

    void EnsureFpsViewModel()
    {
        var existing = FindChildByName("FPS View");
        if (existing != null)
        {
            EnsureViewModelIdlePlayer(existing);
            return;
        }
        if (HasRlMethod("EnsureViewModel"))
            CallRl("EnsureViewModel", syncProps: true);
        var view = FindChildByName("FPS View");
        if (view != null)
            EnsureViewModelIdlePlayer(view);
    }

    /// <summary>
    /// Drop every FPS View under this controller so play snapshots never store mid-idle bones.
    /// </summary>
    public void DestroyFpsViewModelForPlaySnapshot()
    {
        DestroyFpsViewModel();
    }

    public static void DestroyAllViewModelsInGraph(GameGraph? graph)
    {
        if (graph == null)
            return;
        // SpawnModel/RemoveRoot mutates Roots — never foreach the live list.
        var controllers = new List<RlFpsController>();
        CollectFpsControllers(graph, controllers);
        for (int i = 0; i < controllers.Count; i++)
            controllers[i].DestroyFpsViewModel();
    }

    public static void EnsureAllViewModelsInGraph(GameGraph? graph)
    {
        if (graph == null)
            return;
        var controllers = new List<RlFpsController>();
        CollectFpsControllers(graph, controllers);
        for (int i = 0; i < controllers.Count; i++)
        {
            try { controllers[i].EnsureFpsViewModel(); }
            catch (Exception ex)
            {
                EngineDiagnostics.PrintError($"[RlFpsController] Ensure viewmodel: {ex.Message}");
            }
        }
    }

    static void CollectFpsControllers(GameGraph graph, List<RlFpsController> into)
    {
        var roots = graph.Roots;
        for (int i = 0; i < roots.Count; i++)
        {
            var root = roots[i];
            if (root != null)
                CollectFpsControllersUnder(root, into);
        }
    }

    static void CollectFpsControllersUnder(GraphNode node, List<RlFpsController> into)
    {
        if (node is RlFpsController fps)
            into.Add(fps);
        var children = node.Children;
        for (int i = 0; i < children.Count; i++)
        {
            if (children[i] is GraphNode child)
                CollectFpsControllersUnder(child, into);
        }
    }

    void EnsureViewModelIdlePlayer(GraphNode view)
    {
        // Viewmodel should not cast traditional/VSM shadows — that forces an early skin
        // CB and doubles GPU skin work for a first-person mesh the player never sees lit.
        if (view.CastShadows)
            view.CastShadows = false;
        foreach (var n in ModelImporter.GetAllNodes(view))
        {
            if (n.CastShadows)
                n.CastShadows = false;
        }

        var player = view.GetComponent<ViewModelIdlePlayer>();
        if (player == null)
        {
            player = view.AddComponent<ViewModelIdlePlayer>();
            player.ClipName = IdleClipFromScript();
        }
        player.ExternallyDriven = true;
    }

    /// <summary>
    /// Tab/Esc overlays live on <c>UIComponent.rl</c>. NYBridge scenes serialize it on the player;
    /// Depot1 and other scenes often ship with an empty Components list — attach it here so play UI works.
    /// </summary>
    void EnsurePlayUiComponent()
    {
        var session = ResonanceSession.Current;
        bool hasScript = session.TryFindScriptForClass("UIComponent", out var scriptPath, out _)
            && !string.IsNullOrWhiteSpace(scriptPath);

        // Drop a stale serialized UIComponent that points at NegativePlus's path
        // (SpyGame has no Code/GameUI/PlayerMenu/UIComponent.rl).
        var children = Children;
        for (int i = children.Count - 1; i >= 0; i--)
        {
            if (children[i] is not RlGameComponent rl
                || !string.Equals(rl.ClassName, "UIComponent", StringComparison.OrdinalIgnoreCase))
                continue;
            if (hasScript)
                return;
            RemoveComponent(rl);
        }

        for (int i = 0; i < children.Count; i++)
        {
            if (children[i] is GameComponent gc &&
                string.Equals(gc.GetType().Name, "UIComponent", StringComparison.OrdinalIgnoreCase))
                return;
        }

        if (!hasScript)
            return;

        try
        {
            AddComponent(new RlGameComponent
            {
                Name = "UIComponent",
                ScriptPath = scriptPath!,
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

        // Play restore can leave bone locals from a mid-clip / pre-retarget sample.
        // Drop the runtime viewmodel and spawn a fresh clone from the cooked FBX.
        DestroyFpsViewModel();
        try { EnsureFpsViewModel(); }
        catch (Exception ex)
        {
            EngineDiagnostics.PrintError($"[RlFpsController] Viewmodel after stop: {ex.Message}");
        }
    }

    void DestroyFpsViewModel()
    {
        var view = FindChildByName("FPS View");
        if (view == null)
            return;
        if (view.Parent is GraphNode parent)
            parent.RemoveChild(view);
        else
            view.Graph?.RemoveRoot(view);
        if (_instance != null && _instance.Fields.ContainsKey("_viewReady"))
            _instance.Fields["_viewReady"] = RlValue.FromBool(false);
    }

    public override void Update(float dt)
    {
        if (_clrBaseDepth > 0)
        {
            base.Update(dt);
            return;
        }
        // Clock the viewmodel here so a one-shot PlayAnimation cannot leave the clip stuck,
        // and so the graph child walk does not advance the same clip a second time.
        PrepareViewModelClock();
        // Fast path: AST→CLR compiled Update (no interpreter / no Push-Pull).
        if (IsPlaying && _bound && _hasUpdate && _instance != null &&
            _bindGeneration == ResonanceSession.Current.RuntimeGeneration)
        {
            if (_instance.Type.TryGetCompiled("Update", 1, out var compiled) &&
                compiled.Entry is Action<RlObject, float> fast)
            {
                _instance.Host = this;
                fast(_instance, dt);
                AdvanceViewModel(dt);
                return;
            }
            CallRl("Update", syncProps: false, dt);
            AdvanceViewModel(dt);
            return;
        }
        if (IsPlaying && HasRlMethod("Update"))
        {
            CallRl("Update", syncProps: false, dt);
            AdvanceViewModel(dt);
            return;
        }

        base.Update(dt);
        // Editor does not run the RL Update, so a controller already in the scene
        // never reached EnsureViewModel until play. Spawn the arms as soon as the head exists.
        EnsureFpsViewModel();
        AdvanceViewModel(dt);
    }

    const string DefaultIdleClip = "FPS_Arms_Rig|Pistol_Idle";

    void PrepareViewModelClock()
    {
        var anim = FindViewModelAnimator();
        if (anim != null)
            anim.ManualAdvance = true;
    }

    /// <summary>
    /// Keep the viewmodel placed and ensure <see cref="ViewModelIdlePlayer"/> is attached.
    /// Idle sampling lives on that component so the graph child walk always clocks it.
    /// </summary>
    void AdvanceViewModel(float dt)
    {
        var view = FindChildByName("FPS View");
        if (view == null)
            return;

        // Sight-on-crosshair placement put the root ~0.57 m below the lens.
        if (view.LocalPosition.Y < -0.35f)
            view.LocalPosition = new Vector3(0f, -0.08f, -0.15f);

        EnsureViewModelIdlePlayer(view);
        view.GetComponent<ViewModelIdlePlayer>()?.Tick(dt);
    }

    string IdleClipFromScript()
    {
        if (_instance != null && _instance.Fields.TryGetValue("IdleClip", out var v))
        {
            try
            {
                string s = v.AsString();
                if (!string.IsNullOrWhiteSpace(s))
                    return s;
            }
            catch { /* use the authored idle name */ }
        }
        return DefaultIdleClip;
    }

    AnimatorComponent? FindViewModelAnimator()
    {
        var view = FindChildByName("FPS View");
        return view == null ? null : FindAnimator(view);
    }

    static AnimatorComponent? FindAnimator(GraphNode node)
    {
        var direct = node.GetComponent<AnimatorComponent>();
        if (direct != null && direct.Animations.Count > 0)
            return direct;

        foreach (var n in ModelImporter.GetAllNodes(node))
        {
            var anim = n.GetComponent<AnimatorComponent>();
            if (anim != null && anim.Animations.Count > 0)
                return anim;
        }
        return direct;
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
