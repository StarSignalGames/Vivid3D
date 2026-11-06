using ResonanceLang.Ast;
using ResonanceLang.Reflection;
using ResonanceLang.Runtime;
using ResonanceLang.Syntax;

namespace ResonanceLang;

/// <summary>
/// Instance ResonanceLang runtime. Loads every <c>mods/*/*.mod</c> package from
/// one or more roots at construction — ready for any <c>.rl</c> script.
/// <code>
/// var rt = new ResonanceRT(engineModsDir, projectModsDir);
/// rt.Run("play.rl");
/// </code>
/// </summary>
public sealed class ResonanceRT
{
    readonly Interpreter _interpreter = new();
    readonly ModuleSystem _modules;

    /// <summary>Create a runtime and preload all packages under the given mods roots.</summary>
    public ResonanceRT(params string?[] modsDirectories)
    {
        var roots = new List<string>();
        foreach (var dir in modsDirectories)
        {
            var resolved = ModuleSystem.ResolveModsDirectory(dir);
            if (resolved != null)
                roots.Add(resolved);
        }

        // If nothing explicit, try default discovery
        if (roots.Count == 0)
        {
            var fallback = ModuleSystem.ResolveModsDirectory(null);
            if (fallback != null)
                roots.Add(fallback);
        }

        ModsDirectories = roots;
        ResolvedModsDirectory = roots.Count > 0 ? roots[0] : null;
        _modules = new ModuleSystem(_interpreter, roots);
        _modules.LoadAllPackages();
        Diagnostics = _modules.Diagnostics.ToList();
        if (Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            var first = Diagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
            throw new InvalidOperationException($"Failed to preload mods: {first}");
        }
    }

    public IReadOnlyList<string> ModsDirectories { get; }
    public string? ModsDirectory => ResolvedModsDirectory;
    public string? ResolvedModsDirectory { get; }
    public IReadOnlyCollection<string> LoadedPackages => _modules.Packages.Keys.ToList();
    public IReadOnlyList<string> Output => _interpreter.Output;
    public IReadOnlyList<Diagnostic> Diagnostics { get; private set; }
    public ModuleSyntax? Module { get; private set; }

    public RunResult Run(string scriptPath)
    {
        if (string.IsNullOrWhiteSpace(scriptPath))
            return RunResult.Fail("Script path is empty.", Diagnostics);

        var full = Path.GetFullPath(scriptPath);
        if (!File.Exists(full))
            return RunResult.Fail($"Script not found: {full}", Diagnostics);

        return RunSource(File.ReadAllText(full), full);
    }

    public RunResult RunSource(string source, string? filePath = null) =>
        Execute(source, filePath, invokeMain: true);

    public RlValue Call(string functionName, params RlValue[] args) =>
        _interpreter.Call(functionName, args);

    public Action<string>? PrintSink
    {
        get => _interpreter.PrintSink;
        set => _interpreter.PrintSink = value;
    }

    public void RegisterNative(string name, Func<IReadOnlyList<RlValue>, RlValue> handler) =>
        _interpreter.RegisterNative(name, handler);

    /// <summary>Host that materializes declarative <c>ui … end</c> trees (EditorWindow / Gui).</summary>
    public UiBlockHost? UiHost
    {
        get => _interpreter.UiHost;
        set => _interpreter.UiHost = value;
    }

    /// <summary>C# host reflection bridge for GameNode / GameComponent members.</summary>
    public IRlHostBridge? HostBridge
    {
        get => _interpreter.HostBridge;
        set => _interpreter.HostBridge = value;
    }

    /// <summary>CLR type catalog for <c>C[Type]</c> inheritance and bare global statics.</summary>
    public IRlClrTypeResolver? ClrTypes
    {
        get => _interpreter.ClrTypes;
        set => _interpreter.ClrTypes = value;
    }

    /// <summary>Internal interpreter — used by <see cref="RlReflect"/> for catalogs.</summary>
    internal Interpreter Interpreter => _interpreter;

    public bool TryGetClass(string name, out RlClassType type) =>
        _interpreter.TryGetClass(name, out type);

    public bool TryGetEnum(string name, out RlEnumType type) =>
        _interpreter.TryGetEnum(name, out type);

    public IEnumerable<string> ClassNames => _interpreter.ClassNames;

    public IEnumerable<string> EnumNames => _interpreter.EnumNames;

    /// <summary>Reflection / IntelliSense / analyze API for the script editor.</summary>
    public RlReflect Reflect => new(this);

    public bool TryNew(string className, out RlObject instance, params RlValue[] args)
    {
        instance = null!;
        if (!_interpreter.TryGetClass(className, out var type))
            return false;
        instance = _interpreter.Construct(type, args).AsObject();
        return true;
    }

    /// <summary>Host→RL entry (events / ticks): RL methods only — no CLR HostBridge bounce.</summary>
    public bool TryCallMethod(RlObject obj, string methodName, out RlValue result, params RlValue[] args) =>
        _interpreter.TryCallRlMethod(obj, methodName, args, out result);

    public bool TryCallStatic(string className, string methodName, out RlValue result, params RlValue[] args) =>
        _interpreter.TryCallStatic(className, methodName, args, out result);

    public void CallMethod(RlObject obj, string methodName, params RlValue[] args) =>
        _interpreter.TryCallRlMethod(obj, methodName, args, out _);

    /// <summary>Re-wire <c>class A &lt; B</c> after out-of-order project script loads.</summary>
    public int RelinkInheritance() => _interpreter.RelinkInheritance();

    /// <summary>Errors from the most recent <see cref="TryCompileAllClasses"/> (empty = full AOT).</summary>
    public IReadOnlyList<string> LastAotErrors { get; private set; } = Array.Empty<string>();

    public bool HasFunction(string name) => _interpreter.HasFunction(name);

    public bool HasCompiledFunction(string name, int arity) =>
        _interpreter.CompiledFunctions.ContainsKey((name, arity));

    public IEnumerable<string> FunctionNames => _interpreter.FunctionNames;

    public bool TryGetFunctionOverloads(string name, out IReadOnlyList<RlFunction> overloads) =>
        _interpreter.TryGetFunctionOverloads(name, out overloads);

    /// <summary>
    /// Compile all loaded RL classes and free functions to CLR delegates (AST→expression trees).
    /// Safe to call repeatedly; failures leave those methods on the interpreter fallback path.
    /// </summary>
    /// <summary>Bind AOT ops globals for play Update (PlayerBag.Tick runtime resolve).</summary>
    public void EnsureAotServicesBound()
    {
        Compile.RlAotServices.Interpreter = _interpreter;
        Compile.RlAotServices.Runtime = this;
        Compile.RlAotServices.Bridge = HostBridge;
        Compile.RlAotServices.ClrTypes = ClrTypes;
    }

    public IReadOnlyList<string> TryCompileAllClasses()
    {
        EnsureAotServicesBound();

        var errors = new List<string>();
        var compiler = new Compile.RlIlCompiler(ClrTypes, HostBridge);

        foreach (var name in _interpreter.ClassNames.ToList())
        {
            if (!_interpreter.TryGetClass(name, out var type))
                continue;
            var result = compiler.CompileClass(type);
            if (!result.Success)
                errors.AddRange(result.Errors);
        }

        // Module-level functions (e.g. main) — same AST→CLR path
        Compile.RlCallVersion.Bump();
        _interpreter.CompiledFunctions.Clear();
        CompileFreeFunctions(compiler, errors);
        LastAotErrors = errors;
        return errors;
    }

    /// <summary>AOT only classes (and entry free funcs) declared in <paramref name="module"/>.</summary>
    public IReadOnlyList<string> TryCompileModule(ModuleSyntax module)
    {
        EnsureAotServicesBound();

        var errors = new List<string>();
        var compiler = new Compile.RlIlCompiler(ClrTypes, HostBridge);
        var names = new HashSet<string>(StringComparer.Ordinal);
        CollectClassNames(module.Declarations, names);
        foreach (var name in names)
        {
            if (!_interpreter.TryGetClass(name, out var type))
                continue;
            var result = compiler.CompileClass(type);
            if (!result.Success)
                errors.AddRange(result.Errors);
        }

        CompileFreeFunctions(compiler, errors);
        if (errors.Count > 0)
            LastAotErrors = LastAotErrors.Concat(errors).ToList();
        return errors;
    }

    static void CollectClassNames(IEnumerable<AstNode> nodes, HashSet<string> names)
    {
        foreach (var d in nodes)
        {
            if (d is ClassDecl c)
            {
                names.Add(c.Name);
                CollectClassNames(c.Members, names);
            }
        }
    }

    void CompileFreeFunctions(Compile.RlIlCompiler compiler, List<string> errors)
    {
        // Only AOT free functions from the current entry module (not every package helper).
        HashSet<string>? entryOnly = null;
        if (Module != null)
        {
            entryOnly = new HashSet<string>(StringComparer.Ordinal);
            foreach (var d in Module.Declarations)
            {
                if (d is FuncDecl f)
                    entryOnly.Add(f.Name);
            }
        }

        foreach (var name in _interpreter.FunctionNames.ToList())
        {
            if (entryOnly != null && !entryOnly.Contains(name))
                continue;
            if (!_interpreter.TryGetFunctionOverloads(name, out var overloads))
                continue;
            foreach (var fn in overloads)
            {
                try
                {
                    var compiled = compiler.CompileMethod(_interpreter.ModuleScratch.Type, fn.Decl);
                    _interpreter.CompiledFunctions[(fn.Name, fn.Decl.Parameters.Count)] = compiled;
                    Compile.RlCallVersion.Bump();
                }
                catch (Exception ex)
                {
                    errors.Add($"__module__.{fn.Name}/{fn.Decl.Parameters.Count}: {ex.Message}");
                }
            }
        }
    }

    public RunResult Load(string scriptPath)
    {
        var full = Path.GetFullPath(scriptPath);
        if (!File.Exists(full))
            return RunResult.Fail($"Script not found: {full}", Diagnostics);

        return LoadSource(File.ReadAllText(full), full);
    }

    static string FormatDiagnostics(IReadOnlyList<Diagnostic> diagnostics, int max)
    {
        if (diagnostics == null || diagnostics.Count == 0)
            return "";
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(max).ToList();
        if (errors.Count == 0)
            errors = diagnostics.Take(max).ToList();
        return string.Join("\n", errors.Select(d => "  " + d));
    }

    public RunResult LoadSource(string source, string? filePath = null) =>
        Execute(source, filePath, invokeMain: false);

    RunResult Execute(string source, string? filePath, bool invokeMain)
    {
        var parsed = Resonance.Parse(source, filePath);

        if (!parsed.Success)
        {
            // Do not accumulate prior-file errors into this failure message — they masked real spans.
            Diagnostics = parsed.Diagnostics.ToList();
            var label = string.IsNullOrEmpty(filePath) ? "<buffer>" : Path.GetFileName(filePath);
            var detail = FormatDiagnostics(parsed.Diagnostics, max: 8);
            var msg = string.IsNullOrEmpty(detail)
                ? $"Parse failed: {label}"
                : $"Parse failed: {label}\n{detail}";
            return RunResult.Fail(msg, parsed.Diagnostics, parsed.Module, filePath);
        }

        Module = parsed.Module;
        var diagnostics = Diagnostics.Concat(parsed.Diagnostics).ToList();

        try
        {
            _modules.LoadEntry(parsed.Module);
            diagnostics = Diagnostics.Concat(_modules.Diagnostics).ToList();
            Diagnostics = diagnostics;

            // Only AOT classes/funcs from this file — recompiling every loaded class on each
            // Load was O(n²) and dominated project/scene open after large NP→RL ports.
            TryCompileModule(parsed.Module);

            RlValue? returnValue = null;
            if (invokeMain && _interpreter.HasFunction("main"))
                returnValue = _interpreter.Call("main");

            return RunResult.Ok(returnValue, _interpreter.Output.ToList(), diagnostics, parsed.Module, filePath);
        }
        catch (Exception ex)
        {
            Diagnostics = diagnostics;
            return RunResult.Fail(
                ex.Message,
                diagnostics,
                parsed.Module,
                filePath,
                _interpreter.Output.ToList(),
                ex);
        }
    }
}

public sealed class RunResult
{
    RunResult(
        bool success,
        string? message,
        RlValue? returnValue,
        IReadOnlyList<string> output,
        IReadOnlyList<Diagnostic> diagnostics,
        ModuleSyntax? module,
        string? filePath,
        Exception? exception)
    {
        Success = success;
        Message = message;
        ReturnValue = returnValue;
        Output = output;
        Diagnostics = diagnostics;
        Module = module;
        FilePath = filePath;
        Exception = exception;
    }

    public bool Success { get; }
    public string? Message { get; }
    public RlValue? ReturnValue { get; }
    public IReadOnlyList<string> Output { get; }
    public IReadOnlyList<Diagnostic> Diagnostics { get; }
    public ModuleSyntax? Module { get; }
    public string? FilePath { get; }
    public Exception? Exception { get; }

    public static RunResult Ok(
        RlValue? returnValue,
        IReadOnlyList<string> output,
        IReadOnlyList<Diagnostic> diagnostics,
        ModuleSyntax module,
        string? filePath) =>
        new(true, null, returnValue, output, diagnostics, module, filePath, null);

    public static RunResult Fail(
        string message,
        IReadOnlyList<Diagnostic> diagnostics,
        ModuleSyntax? module = null,
        string? filePath = null,
        IReadOnlyList<string>? output = null,
        Exception? exception = null) =>
        new(false, message, null, output ?? Array.Empty<string>(), diagnostics, module, filePath, exception);
}
