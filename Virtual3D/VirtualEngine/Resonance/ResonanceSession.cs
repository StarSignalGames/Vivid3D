using System.Globalization;
using System.Linq;
using ResonanceLang;
using ResonanceLang.Ast;
using ResonanceLang.Runtime;
using ResonanceLang.Syntax;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;
using OpenTK.Mathematics;

namespace VirtualEngine.Resonance;

/// <summary>
/// Project-scoped Resonance host for editor/engine play.
/// Engine packs from <see cref="ResonanceEngine"/> plus every project <c>*.mod</c> package
/// discovered under the open project folder. <c>.rl</c> / <c>.editormod</c> scripts load after mods.
/// Hot-reloads when <c>.mod</c> / <c>.rl</c> / <c>.editormod</c> timestamps change (editor <see cref="Update"/>).
/// </summary>
public sealed class ResonanceSession
{
    /// <summary>Raised after a successful hot-reload (editor plugins should rediscover menus).</summary>
    public event Action? Reloaded;
    const double ScanIntervalSeconds = 2.0;

    static readonly string[] SkipDirNames =
    {
        "bin", "obj", ".git", ".vs", ".idea", "node_modules", "packages", "temp", "profiler", "dorment"
    };

    static ResonanceSession? _current;
    readonly object _gate = new();
    ResonanceRT? _rt;
    readonly HashSet<string> _loadedScripts = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> _loadedScriptOrder = new();
    /// <summary>Failed loads remembered so play-frame TryCreateInstance does not re-parse/spam every tick.</summary>
    readonly Dictionary<string, string> _failedScripts =
        new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _classScriptPaths =
        new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, DateTime> _watchTimestamps =
        new(StringComparer.OrdinalIgnoreCase);
    bool _allProjectScriptsLoaded;
    /// <summary>True while <see cref="EnsureAllProjectScriptsLoaded"/> enumerates — skip per-file Relink.</summary>
    bool _bulkLoadingScripts;

    string _projectPath = "";
    string[] _projectModRoots = Array.Empty<string>();
    DateTime _lastScanUtc = DateTime.MinValue;
    bool _watching;
    int _runtimeGeneration;

    [ThreadStatic] static GraphNode? _currentNode;
    [ThreadStatic] static NodeComponent? _currentComponent;

    /// <summary>Scene node for the in-flight <see cref="Call"/> (ThreadStatic).</summary>
    public static GraphNode? CurrentCallNode => _currentNode;

    public static ResonanceSession Current => _current ??= new ResonanceSession();

    /// <summary>Bumped on every full RT rebuild so Rl* hosts rebind instances.</summary>
    public int RuntimeGeneration => _runtimeGeneration;

    public IReadOnlyList<string> ProjectModRoots => _projectModRoots;

    public static void Reset()
    {
        lock (typeof(ResonanceSession))
        {
            _current?._watching = false;
            _current = null;
        }
    }

    public ResonanceRT Runtime
    {
        get
        {
            EnsureRuntime();
            return _rt!;
        }
    }

    /// <summary>
    /// Bind to a project folder: discover <c>*.mod</c> packages, rebuild RT (engine + project),
    /// and start hot-reload watching. Safe to call on every project open / refresh.
    /// </summary>
    public void BindProject(string? projectPath)
    {
        var path = string.IsNullOrWhiteSpace(projectPath) ? "" : Path.GetFullPath(projectPath);
        lock (_gate)
        {
            _projectPath = path;
            _projectModRoots = DiscoverProjectModRoots(path).ToArray();
            RebuildRuntimeUnlocked(reloadScripts: false);
            LoadAllEditorModsUnlocked();
            CaptureWatchSnapshotUnlocked();
            _lastScanUtc = DateTime.UtcNow;
            _watching = !string.IsNullOrEmpty(path) && Directory.Exists(path);
        }

        if (_projectModRoots.Length > 0)
        {
            EngineDiagnostics.Print(
                $"[Resonance] Project mods roots ({_projectModRoots.Length}): {string.Join(" | ", _projectModRoots)}");
        }
        else if (!string.IsNullOrEmpty(path))
        {
            EngineDiagnostics.Print($"[Resonance] No project .mod packages under '{path}' (engine packs only).");
        }
    }

    /// <summary>Editor tick — scan <c>.mod</c>/<c>.rl</c> and hot-reload when changed.</summary>
    public void Update()
    {
        if (!_watching || string.IsNullOrEmpty(_projectPath))
            return;

        // Same as ScriptManager: skip disk scans during play (present-thread hitch ~1 Hz).
        if (Virtual3D.Core.ProjectInfo.IsPlaySession)
            return;

        if ((DateTime.UtcNow - _lastScanUtc).TotalSeconds < ScanIntervalSeconds)
            return;

        _lastScanUtc = DateTime.UtcNow;

        lock (_gate)
        {
            if (!DetectWatchChangesUnlocked())
                return;

            EngineDiagnostics.Print("[Resonance] .mod / .rl / .editormod change detected — hot-reloading…");
            var previousScripts = _loadedScriptOrder.ToList();
            RebuildRuntimeUnlocked(reloadScripts: false);

            foreach (var script in previousScripts)
            {
                if (!File.Exists(script)) continue;
                try
                {
                    LoadScriptUnlocked(script, out _);
                }
                catch (Exception ex)
                {
                    EngineDiagnostics.PrintError($"[Resonance] Reload failed for {Path.GetFileName(script)}: {ex.Message}");
                }
            }

            LoadAllEditorModsUnlocked();
            CaptureWatchSnapshotUnlocked();
            EngineDiagnostics.Print(
                $"[Resonance] Hot-reload complete (gen {_runtimeGeneration}, scripts={_loadedScripts.Count}).");
        }

        Reloaded?.Invoke();
    }

    public void EnsureRuntime()
    {
        if (_rt != null) return;
        lock (_gate)
        {
            if (_rt != null) return;
            if (string.IsNullOrEmpty(_projectPath) &&
                !string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
            {
                _projectPath = Path.GetFullPath(ProjectInfo.CurrentProjectPath);
                _projectModRoots = DiscoverProjectModRoots(_projectPath).ToArray();
                _watching = Directory.Exists(_projectPath);
            }

            RebuildRuntimeUnlocked(reloadScripts: false);
            CaptureWatchSnapshotUnlocked();
            _lastScanUtc = DateTime.UtcNow;
        }
    }

    void RebuildRuntimeUnlocked(bool reloadScripts)
    {
        var previousScripts = reloadScripts ? _loadedScriptOrder.ToList() : null;

        var roots = new List<string?> { ResonanceEngine.GetModsDirectory() };
        roots.AddRange(_projectModRoots);

        try
        {
            _rt = ResonanceEngine.CreateRuntime(roots.ToArray());
        }
        catch (Exception ex)
        {
            EngineDiagnostics.PrintError($"[Resonance] Failed to create runtime: {ex.Message}");
            _rt = ResonanceEngine.CreateRuntime();
        }

        _rt.PrintSink = line => EngineDiagnostics.Print($"[RL] {line}");
        _rt.HostBridge = CsReflectBridge.ForScene(_rt);
        _rt.ClrTypes = new ResonanceClrTypeResolver();
        RlGpuVulkanDispatch.Install();
        RegisterHostNatives(_rt);
        // Engine .mod classes were loaded before HostBridge — compile now for Maths/Node AOT.
        var compileErrors = _rt.TryCompileAllClasses();
        foreach (var err in compileErrors)
            EngineDiagnostics.PrintError($"[Resonance AOT] {err}");

        _loadedScripts.Clear();
        _loadedScriptOrder.Clear();
        _failedScripts.Clear();
        _classScriptPaths.Clear();
        _allProjectScriptsLoaded = false;
        _runtimeGeneration++;

        if (previousScripts == null) return;
        foreach (var script in previousScripts)
        {
            if (File.Exists(script))
                LoadScriptUnlocked(script, out _);
        }
        if (previousScripts.Count > 0)
            _allProjectScriptsLoaded = true;
    }

    static void RegisterHostNatives(ResonanceRT rt)
    {
        // Scene transform / tint / name go through CsReflectBridge on RlObject.Host.
        rt.RegisterNative("set_menu", args =>
        {
            string path = args.Count > 0 ? args[0].AsString() : "";
            RlEditorWindow.LastMenuProbe = path;
            RlEditorWindow.Current?.ApplyMenuFromNative(path);
            return RlValue.Null;
        });
        ResonanceGameplayNatives.Register(rt);
    }

    /// <summary>
    /// Find package roots under the project: any folder that contains subfolders with <c>*.mod</c>
    /// (standard layout <c>mods/PackageName/*.mod</c>, or elsewhere in the tree).
    /// </summary>
    public static List<string> DiscoverProjectModRoots(string? projectPath)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(projectPath) || !Directory.Exists(projectPath))
            return roots.ToList();

        var projectFull = Path.GetFullPath(projectPath);
        var conventional = Path.Combine(projectFull, "mods");
        if (Directory.Exists(conventional))
            roots.Add(conventional);

        foreach (var modFile in EnumerateProjectFiles(projectFull, "*.mod"))
        {
            var packageDir = Path.GetDirectoryName(modFile);
            if (string.IsNullOrEmpty(packageDir)) continue;
            // Require mods/<Package>/*.mod — skip loose .mod sitting on the project root.
            if (string.Equals(packageDir, projectFull, StringComparison.OrdinalIgnoreCase))
                continue;
            var root = Path.GetDirectoryName(packageDir);
            if (string.IsNullOrEmpty(root)) continue;
            roots.Add(Path.GetFullPath(root));
        }

        return roots.OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static IEnumerable<string> EnumerateProjectFiles(string projectRoot, string pattern)
    {
        var stack = new Stack<string>();
        stack.Push(projectRoot);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, pattern, SearchOption.TopDirectoryOnly); }
            catch { continue; }

            foreach (var f in files)
                yield return f;

            IEnumerable<string> children;
            try { children = Directory.EnumerateDirectories(dir); }
            catch { continue; }

            foreach (var child in children)
            {
                var name = Path.GetFileName(child);
                if (string.IsNullOrEmpty(name)) continue;
                if (SkipDirNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                    continue;
                stack.Push(child);
            }
        }
    }

    void CaptureWatchSnapshotUnlocked()
    {
        _watchTimestamps.Clear();
        if (string.IsNullOrEmpty(_projectPath) || !Directory.Exists(_projectPath))
            return;

        foreach (var f in EnumerateProjectFiles(_projectPath, "*.mod"))
            TryStamp(f);
        foreach (var f in EnumerateProjectFiles(_projectPath, "*.rl"))
            TryStamp(f);
        foreach (var f in EnumerateProjectFiles(_projectPath, "*.editormod"))
            TryStamp(f);
    }

    void TryStamp(string file)
    {
        try { _watchTimestamps[file] = File.GetLastWriteTimeUtc(file); }
        catch { /* skip */ }
    }

    bool DetectWatchChangesUnlocked()
    {
        if (string.IsNullOrEmpty(_projectPath) || !Directory.Exists(_projectPath))
            return false;

        var current = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in EnumerateProjectFiles(_projectPath, "*.mod"))
        {
            try { current[f] = File.GetLastWriteTimeUtc(f); }
            catch { }
        }
        foreach (var f in EnumerateProjectFiles(_projectPath, "*.rl"))
        {
            try { current[f] = File.GetLastWriteTimeUtc(f); }
            catch { }
        }
        foreach (var f in EnumerateProjectFiles(_projectPath, "*.editormod"))
        {
            try { current[f] = File.GetLastWriteTimeUtc(f); }
            catch { }
        }

        if (current.Count != _watchTimestamps.Count)
            return true;

        foreach (var kv in current)
        {
            if (!_watchTimestamps.TryGetValue(kv.Key, out var prev) || prev != kv.Value)
                return true;
        }

        return false;
    }

    public string ResolveScriptPath(string scriptPath)
    {
        if (string.IsNullOrWhiteSpace(scriptPath))
            return "";
        if (Path.IsPathRooted(scriptPath) && File.Exists(scriptPath))
            return Path.GetFullPath(scriptPath);

        var project = !string.IsNullOrEmpty(_projectPath) ? _projectPath : ProjectInfo.CurrentProjectPath;
        if (!string.IsNullOrEmpty(project))
        {
            var combined = Path.GetFullPath(Path.Combine(project, scriptPath));
            if (File.Exists(combined))
                return combined;
        }

        var normalized = ResourceManager.GetPath(ResourceManager.NormalizePath(scriptPath));
        if (File.Exists(normalized))
            return Path.GetFullPath(normalized);

        if (File.Exists(scriptPath))
            return Path.GetFullPath(scriptPath);

        return Path.GetFullPath(scriptPath);
    }

    public bool TryLoadScript(string scriptPath, out string error)
    {
        error = "";
        EnsureRuntime();
        var full = ResolveScriptPath(scriptPath);
        if (!File.Exists(full))
        {
            error = $"Script not found: {scriptPath}";
            return false;
        }

        lock (_gate)
            return LoadScriptUnlocked(full, out error);
    }

    /// <summary>
    /// Load every project <c>*.rl</c> / <c>*.editormod</c> into the RT so the script editor
    /// IntelliSense catalog can see cross-file types (e.g. <c>myNode.myOtherNode.Field</c>).
    /// </summary>
    public void EnsureAllProjectScriptsLoaded()
    {
        EnsureRuntime();
        if (string.IsNullOrEmpty(_projectPath) || !Directory.Exists(_projectPath))
            return;

        lock (_gate)
        {
            if (_allProjectScriptsLoaded)
                return;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            int nRl = 0, nMod = 0;
            // Bulk load: skip per-file Relink (O(n²)); one Relink at the end.
            // Each Load already AOTs that module — do NOT TryCompileAllClasses here (was doubling
            // compile cost and stalling scene open / first play HUD for many seconds).
            _bulkLoadingScripts = true;
            try
            {
                foreach (var f in EnumerateProjectFiles(_projectPath, "*.rl"))
                {
                    try
                    {
                        if (LoadScriptUnlocked(f, out _))
                            nRl++;
                    }
                    catch { /* best-effort catalog */ }
                }
                foreach (var f in EnumerateProjectFiles(_projectPath, "*.editormod"))
                {
                    try
                    {
                        if (LoadScriptUnlocked(f, out _))
                            nMod++;
                    }
                    catch { /* best-effort catalog */ }
                }
            }
            finally
            {
                _bulkLoadingScripts = false;
            }

            var relinked = _rt!.RelinkInheritance();
            _allProjectScriptsLoaded = true;
            sw.Stop();
            EngineDiagnostics.Print(
                $"[Resonance] Project scripts loaded: {nRl} .rl + {nMod} .editormod in {sw.ElapsedMilliseconds}ms " +
                $"(class map {_classScriptPaths.Count}, relinked {relinked})");
        }
    }

    bool LoadScriptUnlocked(string fullPath, out string error)
    {
        error = "";
        if (_loadedScripts.Contains(fullPath))
            return true;
        if (_failedScripts.TryGetValue(fullPath, out var priorFail))
        {
            error = priorFail;
            return false;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = _rt!.Load(fullPath);
        sw.Stop();
        if (sw.ElapsedMilliseconds >= 50)
            EngineDiagnostics.Print($"[Resonance] Load {Path.GetFileName(fullPath)}: {sw.ElapsedMilliseconds}ms");

        if (!result.Success)
        {
            var name = Path.GetFileName(fullPath);
            var msg = result.Message ?? "Failed to load .rl script";
            // Ensure the path is visible even if Message already names the file.
            if (!msg.Contains(name, StringComparison.OrdinalIgnoreCase) &&
                !msg.Contains(fullPath, StringComparison.OrdinalIgnoreCase))
                msg = $"{name}: {msg}";
            if (result.Diagnostics is { Count: > 0 } &&
                !msg.Contains("Severity:", StringComparison.Ordinal) &&
                !msg.Contains(": Error:", StringComparison.Ordinal))
            {
                foreach (var d in result.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error).Take(8))
                    msg += "\n  " + d;
            }
            error = msg;
            _failedScripts[fullPath] = msg;
            EngineDiagnostics.PrintError($"[Resonance] {error}");
            return false;
        }

        _failedScripts.Remove(fullPath);
        _loadedScripts.Add(fullPath);
        _loadedScriptOrder.Add(fullPath);
        if (result.Module != null)
        {
            foreach (var d in result.Module.Declarations)
            {
                if (d is ClassDecl c)
                    _classScriptPaths[c.Name] = fullPath;
            }

            // Same-folder base pull-in (PMInventory.rl → PMScreen.rl).
            if (!_bulkLoadingScripts)
            {
                foreach (var d in result.Module.Declarations.OfType<ClassDecl>())
                {
                    if (string.IsNullOrEmpty(d.BaseName))
                        continue;
                    if (_rt!.TryGetClass(d.BaseName, out _))
                        continue;
                    var sibling = Path.Combine(Path.GetDirectoryName(fullPath) ?? "", d.BaseName + ".rl");
                    if (File.Exists(sibling))
                        LoadScriptUnlocked(sibling, out _);
                    else
                        TryLoadClassScriptByName(d.BaseName);
                }

                _rt!.RelinkInheritance();
            }
        }

        return true;
    }

    /// <summary>Load <c>ClassName.rl</c> from the project tree if present (not a full catalog scan).</summary>
    bool TryLoadClassScriptByName(string className)
    {
        if (string.IsNullOrWhiteSpace(className) || string.IsNullOrEmpty(_projectPath))
            return false;
        if (_classScriptPaths.TryGetValue(className, out var mapped))
            return LoadScriptUnlocked(mapped, out _);

        foreach (var file in EnumerateProjectFiles(_projectPath, "*.rl"))
        {
            if (!string.Equals(Path.GetFileNameWithoutExtension(file), className, StringComparison.OrdinalIgnoreCase))
                continue;
            return LoadScriptUnlocked(file, out _);
        }

        return false;
    }

    public bool TryResolveClass(string scriptPath, string? preferredClass, out string className, out string baseKind, out string error)
    {
        className = preferredClass ?? "";
        baseKind = "";
        error = "";
        if (!TryLoadScript(scriptPath, out error))
            return false;

        EnsureRuntime();
        var full = ResolveScriptPath(scriptPath);
        if (string.IsNullOrEmpty(className))
            className = Path.GetFileNameWithoutExtension(full);

        if (_rt!.TryGetClass(className, out var type) && TryGetBaseKind(type, out baseKind))
            return true;

        foreach (var name in _rt.ClassNames)
        {
            if (!_rt.TryGetClass(name, out type)) continue;
            if (!TryGetBaseKind(type, out baseKind)) continue;
            className = name;
            return true;
        }

        error =
            $"No Node-derived class found in '{Path.GetFileName(full)}'.\n" +
            "Expected `class Name < GameNode|FPSController|GameComponent|NodeInteraction`.";
        return false;
    }

    static bool TryGetBaseKind(RlClassType type, out string kind)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            if (!string.IsNullOrEmpty(t.ClrBaseName))
            {
                var mapped = MapClrBaseKind(t.ClrBaseName!);
                if (mapped != null)
                {
                    kind = mapped;
                    return true;
                }
            }

            // Prefer FPSController over GameNode when both appear in the chain.
            if (t.Name is "FPSController" or "GameComponent" or "NodeInteraction" or "GameNode"
                or "HudBase" or "UIControl" or "InGameUI" or "GameGlobal" or "CustomEvent"
                or "State" or "GameState")
            {
                kind = t.Name;
                return true;
            }
        }

        kind = "";
        return false;
    }

    static string? MapClrBaseKind(string clrBaseName)
    {
        var simple = clrBaseName.Split('.').Last();
        return simple switch
        {
            "FPSController" => "FPSController",
            "GameNode" or "GraphNode" => "GameNode",
            "GameComponent" or "NodeComponent" => "GameComponent",
            "NodeInteraction" => "NodeInteraction",
            "HudBase" => "HudBase",
            "UIControl" => "UIControl",
            "InGameUI" => "InGameUI",
            "GameGlobal" => "GameGlobal",
            "CustomEvent" => "CustomEvent",
            "State" => "State",
            "GameState" => "GameState",
            _ => null
        };
    }

    /// <summary>
    /// Invoke a static method on a loaded project RL class (e.g. <c>GameNotify.Show</c> from C#).
    /// </summary>
    public bool TryCallProjectStatic(string className, string method, out RlValue result, params object[] args)
    {
        result = RlValue.Null;
        EnsureRuntime();
        if (!_rt!.TryGetClass(className, out _))
        {
            if (!TryFindScriptForClass(className, out _, out _))
                return false;
        }

        var rlArgs = new RlValue[args.Length];
        for (int i = 0; i < args.Length; i++)
            rlArgs[i] = ToRlArg(args[i]);

        return _rt.TryCallStatic(className, method, out result, rlArgs);
    }

    public void CallProjectStatic(string className, string method, params object[] args)
    {
        TryCallProjectStatic(className, method, out _, args);
    }

    /// <summary>
    /// Find a project <c>.rl</c> whose primary class name matches <paramref name="className"/>
    /// (file name or declared class). Loads scripts as needed.
    /// </summary>
    public bool TryFindScriptForClass(string className, out string scriptPath, out string error)
    {
        scriptPath = "";
        error = "";
        if (string.IsNullOrWhiteSpace(className) || string.IsNullOrEmpty(_projectPath))
        {
            error = "No project or class name.";
            return false;
        }

        EnsureRuntime();
        EnsureAllProjectScriptsLoaded();

        if (_classScriptPaths.TryGetValue(className, out var mapped))
        {
            scriptPath = mapped;
            return true;
        }

        // Prefer exact file name match first.
        foreach (var file in EnumerateProjectFiles(_projectPath, "*.rl"))
        {
            if (string.Equals(Path.GetFileNameWithoutExtension(file), className, StringComparison.OrdinalIgnoreCase))
            {
                if (TryLoadScript(file, out error))
                {
                    scriptPath = file;
                    _classScriptPaths[className] = file;
                    return true;
                }
            }
        }

        if (_rt != null && _rt.TryGetClass(className, out _))
        {
            foreach (var file in _loadedScriptOrder)
            {
                if (!file.EndsWith(".rl", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(Path.GetFileNameWithoutExtension(file), className, StringComparison.OrdinalIgnoreCase))
                {
                    scriptPath = file;
                    _classScriptPaths[className] = file;
                    return true;
                }
            }

            foreach (var kv in _classScriptPaths)
            {
                if (string.Equals(kv.Key, className, StringComparison.OrdinalIgnoreCase))
                {
                    scriptPath = kv.Value;
                    return true;
                }
            }
        }

        error = $"No .rl script found for class '{className}'.";
        return false;
    }

    /// <summary>True if the named RL class inherits the given CLR base (e.g. HudBase).</summary>
    public bool IsRlClassOfKind(string className, string clrBaseKind)
    {
        EnsureRuntime();
        if (_rt == null || !_rt.TryGetClass(className, out var type))
            return false;
        for (var t = type; t != null; t = t.BaseType)
        {
            if (string.Equals(t.Name, clrBaseKind, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(t.ClrBaseName) &&
                string.Equals(t.ClrBaseName.Split('.').Last(), clrBaseKind, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public bool TryCreateInstance(string scriptPath, string className, out RlObject instance, out string error)
    {
        instance = null!;
        error = "";
        // Load this script + RL bases only (sibling / ClassName.rl). Do not force full-project
        // catalog+AOT here — that stalled play/HUD for many seconds after scene prefetch.
        if (!TryLoadScript(scriptPath, out error))
            return false;
        EnsureRuntime();
        EnsureMissingBasesLoaded();
        _rt!.RelinkInheritance();
        if (!_rt!.TryNew(className, out instance))
        {
            error = $"Unknown Resonance class '{className}'";
            return false;
        }
        return true;
    }

    /// <summary>Pull in any still-missing <c>class A &lt; B</c> base scripts, then relink.</summary>
    void EnsureMissingBasesLoaded()
    {
        if (_rt == null) return;
        for (int guard = 0; guard < 32; guard++)
        {
            bool progress = false;
            foreach (var name in _rt.ClassNames.ToList())
            {
                if (!_rt.TryGetClass(name, out var type))
                    continue;
                var baseName = type.Decl.BaseName;
                if (string.IsNullOrEmpty(baseName))
                    continue;
                if (_rt.TryGetClass(baseName, out _))
                    continue;
                if (TryLoadClassScriptByName(baseName))
                    progress = true;
            }
            if (!progress)
                break;
        }
    }

    // Reused for the common Update(dt) / OnUpdate(dt) arity-1 path (avoids per-frame array alloc).
    readonly RlValue[] _callArg1 = new RlValue[1];
    readonly RlValue[] _callArg0 = Array.Empty<RlValue>();

    public void Call(GraphNode? node, NodeComponent? component, RlObject instance, string method, params object[] args)
    {
        EnsureRuntime();
        _rt!.EnsureAotServicesBound();
        var prevNode = _currentNode;
        var prevComp = _currentComponent;
        _currentNode = node;
        _currentComponent = component;
        try
        {
            RlValue[] rlArgs;
            if (args.Length == 0)
                rlArgs = _callArg0;
            else if (args.Length == 1)
            {
                _callArg1[0] = ToRlArg(args[0]);
                rlArgs = _callArg1;
            }
            else
            {
                rlArgs = new RlValue[args.Length];
                for (int i = 0; i < args.Length; i++)
                    rlArgs[i] = ToRlArg(args[i]);
            }
            _rt.CallMethod(instance, method, rlArgs);
        }
        catch (Exception ex)
        {
            EngineDiagnostics.PrintError($"[RL] {method}() on {instance.Type.Name}: {ex.Message}");
        }
        finally
        {
            _currentNode = prevNode;
            _currentComponent = prevComp;
        }
    }

    /// <summary>Invoke an EditorWindow method (no scene node context).</summary>
    public void CallEditor(RlObject instance, string method, params object[] args)
    {
        CallEditorValue(instance, method, args);
    }

    /// <summary>Same as <see cref="CallEditor"/> but returns the RL result (null on miss/error).</summary>
    public RlValue CallEditorValue(RlObject instance, string method, params object[] args)
    {
        EnsureRuntime();
        _rt!.EnsureAotServicesBound();
        try
        {
            var rlArgs = new RlValue[args.Length];
            for (int i = 0; i < args.Length; i++)
                rlArgs[i] = ToRlArg(args[i]);
            if (_rt!.TryCallMethod(instance, method, out var result, rlArgs))
                return result;
            return RlValue.Null;
        }
        catch (Exception ex)
        {
            EngineDiagnostics.PrintError($"[RL Editor] {method}() on {instance.Type.Name}: {ex.Message}");
            return RlValue.Null;
        }
    }

    /// <summary>Call an RL method and coerce the result to bool (false on miss/null/error).</summary>
    public bool CallEditorBool(RlObject instance, string method, params object[] args)
    {
        var v = CallEditorValue(instance, method, args);
        if (v.Kind == RlValueKind.Null) return false;
        try { return v.AsBool(); }
        catch { return false; }
    }

    void LoadAllEditorModsUnlocked()
    {
        if (string.IsNullOrEmpty(_projectPath) || !Directory.Exists(_projectPath) || _rt == null)
            return;

        foreach (var f in EnumerateProjectFiles(_projectPath, "*.editormod"))
        {
            try
            {
                LoadScriptUnlocked(f, out _);
            }
            catch (Exception ex)
            {
                EngineDiagnostics.PrintError($"[Resonance] Failed to load editormod {Path.GetFileName(f)}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Discover project <c>*.editormod</c> EditorWindow classes with menu paths (Top/Sub required).
    /// </summary>
    public List<RlEditorModInfo> DiscoverEditorMods()
    {
        EnsureRuntime();
        var list = new List<RlEditorModInfo>();
        if (string.IsNullOrEmpty(_projectPath) || !Directory.Exists(_projectPath))
            return list;

        lock (_gate)
            LoadAllEditorModsUnlocked();

        foreach (var file in EnumerateProjectFiles(_projectPath, "*.editormod"))
        {
            if (!TryLoadScript(file, out var loadError))
            {
                EngineDiagnostics.PrintWarning($"[Resonance] Skipping editormod: {loadError}");
                continue;
            }

            var className = Path.GetFileNameWithoutExtension(file);
            if (!_rt!.TryGetClass(className, out var type) || !IsEditorWindowType(type))
            {
                EngineDiagnostics.PrintWarning(
                    $"[Resonance] {Path.GetFileName(file)}: expected `class {className} < EditorWindow`");
                continue;
            }

            if (!RlEditorWindow.TryProbe(file, className, out var menuPath, out var title, out var probeError))
            {
                EngineDiagnostics.PrintWarning($"[Resonance] {probeError}");
                continue;
            }

            list.Add(new RlEditorModInfo(file, className, menuPath, title));
            EngineDiagnostics.Print(
                $"[Resonance] EditorWindow {className} → menu '{menuPath}' ({Path.GetFileName(file)})");
        }

        return list;
    }

    static bool IsEditorWindowType(RlClassType type)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            if (t.Name == "EditorWindow")
                return true;
        }

        return false;
    }

    /// <summary>
    /// Arguments into RL. Primitives stay numbers/strings. Enums are numbers.
    /// Other CLR values box through <see cref="CsReflectBridge.Export"/> so scripts
    /// can read <c>GameNotifyEntry</c> / <c>NotifySaveBlob</c> instead of ToString().
    /// </summary>
    RlValue ToRlArg(object? value)
    {
        switch (value)
        {
            case null:
                return RlValue.Null;
            case RlValue v:
                return v;
            case RlObject ro:
                return RlValue.FromObject(ro);
            case RlList list:
                return RlValue.FromList(list);
            case RlHostSequence seq:
                return RlValue.FromSequence(seq);
            case float f:
                return RlValue.FromNumber(f);
            case double d:
                return RlValue.FromNumber(d);
            case int i:
                return RlValue.FromNumber(i);
            case long l:
                return RlValue.FromNumber(l);
            case bool b:
                return RlValue.FromBool(b);
            case string s:
                return RlValue.FromString(s);
            case Enum e:
                return RlValue.FromNumber(Convert.ToDouble(e, CultureInfo.InvariantCulture));
        }

        if (_rt?.HostBridge is CsReflectBridge bridge)
            return bridge.Export(value);

        if (value is IFormattable formattable)
            return RlValue.FromString(formattable.ToString(null, CultureInfo.InvariantCulture) ?? "");
        return RlValue.FromString(value.ToString() ?? "");
    }
}

/// <summary>Discovered Resonance EditorWindow plugin.</summary>
public sealed class RlEditorModInfo
{
    public RlEditorModInfo(string scriptPath, string className, string menuPath, string title)
    {
        ScriptPath = scriptPath;
        ClassName = className;
        MenuPath = menuPath;
        Title = title;
    }

    public string ScriptPath { get; }
    public string ClassName { get; }
    public string MenuPath { get; }
    public string Title { get; }
}
