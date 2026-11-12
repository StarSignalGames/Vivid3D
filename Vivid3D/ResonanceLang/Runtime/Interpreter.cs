using System.Globalization;
using ResonanceLang.Ast;
using ResonanceLang.Gpu;
using ResonanceLang.Syntax;

namespace ResonanceLang.Runtime;

/// <summary>Tree-walking interpreter for ResonanceTests / early demos (pre-bytecode).</summary>
public sealed class Interpreter
{
    readonly Environment _globals = new();
    readonly Dictionary<string, RlClassType> _classes = new(StringComparer.Ordinal);
    readonly Dictionary<string, RlEnumType> _enums = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<RlFunction>> _functions = new(StringComparer.Ordinal);
    readonly List<string> _output = new();
    readonly Dictionary<string, Func<IReadOnlyList<RlValue>, RlValue>> _natives =
        new(StringComparer.Ordinal);

    /// <summary>Module-level functions lowered to CLR delegates.</summary>
    public Dictionary<(string Name, int Arity), Compile.RlCompiledMethod> CompiledFunctions { get; } = new();

    RlObject? _moduleScratch;
    public RlObject ModuleScratch
    {
        get
        {
            if (_moduleScratch != null) return _moduleScratch;
            var decl = new ClassDecl(false, "__module__", null, null, Array.Empty<string>(),
                Array.Empty<AstNode>(), default);
            _moduleScratch = new RlObject(new RlClassType("__module__", null, decl));
            return _moduleScratch;
        }
    }
    Environment _env;
    RlObject? _self;
    RlClassType? _selfType;
    /// <summary>Ops remaining for the current top-level call (OnUpdate, main, etc.).</summary>
    int _budget = DefaultBudget;
    int _ops;
    /// <summary>Nesting depth so nested method calls share one budget; only the outer entry resets.</summary>
    int _callDepth;
    const int DefaultBudget = 1_000_000;

    readonly Stack<Environment> _envPool = new();
    readonly Stack<List<RlValue>> _argListPool = new();
    readonly Dictionary<string, RlValue> _clrNameCache = new(StringComparer.Ordinal);
    readonly Dictionary<(RlClassType Type, string Name, int Arity), (FuncDecl Method, RlClassType Owner)?> _methodCache = new();

    public Interpreter()
    {
        _env = _globals;
        // print is handled as a native in EvalCall / InvokeNative
    }

    Environment RentEnv(Environment enclosing)
    {
        if (_envPool.Count > 0)
        {
            var e = _envPool.Pop();
            e.Reset(enclosing);
            return e;
        }
        return new Environment(enclosing);
    }

    void ReturnEnv(Environment env)
    {
        if (!ReferenceEquals(env, _globals))
            _envPool.Push(env);
    }

    List<RlValue> RentArgList()
    {
        if (_argListPool.Count > 0)
        {
            var list = _argListPool.Pop();
            list.Clear();
            return list;
        }
        return new List<RlValue>(8);
    }

    void ReturnArgList(List<RlValue> list)
    {
        if (list.Capacity <= 64)
            _argListPool.Push(list);
    }

    public IReadOnlyList<string> Output => _output;

    /// <summary>Optional sink for <c>print</c> (e.g. editor console). Always still appends to <see cref="Output"/>.</summary>
    public Action<string>? PrintSink { get; set; }

    /// <summary>Global CLR type catalog (inheritance bases + bare static class names).</summary>
    public IRlClrTypeResolver? ClrTypes { get; set; }

    /// <summary>Host that builds retained UI from declarative <c>ui … end</c> blocks.</summary>
    public UiBlockHost? UiHost { get; set; }

    /// <summary>Optional C# host member bridge (GameNode / GameComponent reflection).</summary>
    public IRlHostBridge? HostBridge { get; set; }

    public bool HasFunction(string name) =>
        _functions.TryGetValue(name, out var list) && list.Count > 0;

    public bool TryGetFunctionOverloads(string name, out IReadOnlyList<RlFunction> overloads)
    {
        if (_functions.TryGetValue(name, out var list) && list.Count > 0)
        {
            overloads = list;
            return true;
        }
        overloads = Array.Empty<RlFunction>();
        return false;
    }

    public void DefineGlobal(string name, RlValue value, bool isMut) =>
        _globals.Define(name, value, isMut);

    public bool TryGetGlobal(string name, out RlValue value) => _globals.TryGet(name, out value);

    public RlValue GetGlobal(string name) => _globals.Get(name);

    public bool TryGetEnum(string name, out RlEnumType type) => _enums.TryGetValue(name, out type!);

    public bool TryGetClass(string name, out RlClassType type) =>
        _classes.TryGetValue(name, out type!);

    public IEnumerable<string> ClassNames => _classes.Keys;

    public IEnumerable<string> EnumNames => _enums.Keys;

    public IEnumerable<string> FunctionNames => _functions.Keys;

    public void RegisterNative(string name, Func<IReadOnlyList<RlValue>, RlValue> handler) =>
        _natives[name] = handler;

    /// <summary>
    /// Read <paramref name="name"/> on <paramref name="target"/> (properties, fields, list Count, …).
    /// Used by AOT <c>GetMember</c> so duck-typed Maths and RL properties stay consistent.
    /// </summary>
    public RlValue ReadMember(RlValue target, string name)
    {
        if (target.Kind == RlValueKind.Object)
        {
            var obj = target.AsObject();
            if (obj.Type.Properties.TryGetValue(name, out var prop) && prop.Getter != null)
            {
                var prev = _env;
                var prevSelf = _self;
                _env = new Environment(_env);
                _self = obj;
                try
                {
                    try { ExecBlock(prop.Getter); }
                    catch (RlReturnSignal ret) { return ret.Value; }
                    return RlValue.Null;
                }
                finally
                {
                    _env = prev;
                    _self = prevSelf;
                }
            }

            if (obj.TryGetField(name, out var field))
                return field;

            for (var t = obj.Type; t != null; t = t.BaseType)
            {
                if (t.Methods.TryGetValue(name, out var list) && list.Count > 0)
                    return RlValue.FromFunction(new RlFunction(list[0].Name, list[0], t));
            }

            if (obj.Host != null && HostBridge != null && HostBridge.TryGet(obj.Host, name, out var hostMember))
                return hostMember;

            throw new RlRuntimeException($"Unknown member '{name}' on {DescribeTarget(target)}");
        }

        if (target.Kind == RlValueKind.String && name is "length" or "Count" or "count")
            return RlValue.FromNumber(target.AsString().Length);

        if (target.Kind is RlValueKind.List or RlValueKind.Sequence)
        {
            if (name is "Count" or "count" or "Length" or "length")
            {
                if (RlIterate.TryGetCount(target, out var n))
                    return RlValue.FromNumber(n);
            }
            if (target.Kind == RlValueKind.List && name is "IsArray" or "isArray")
                return RlValue.FromBool(((RlList)target.Raw!).IsArray);
        }

        if (target.Kind == RlValueKind.Type)
        {
            var rtType = (RlClassType)target.Raw!;
            if (rtType.TypeScratch.TryGetField(name, out var scratchField))
                return scratchField;
            for (var t = rtType; t != null; t = t.BaseType)
            {
                if (t.Methods.TryGetValue(name, out var list) && list.Count > 0)
                    return RlValue.FromFunction(new RlFunction(list[0].Name, list[0], t));
            }
        }

        if (target.Kind == RlValueKind.ClrType && HostBridge != null &&
            HostBridge.TryGetStatic((Type)target.Raw!, name, out var staticMember))
            return staticMember;

        // Non-object missing members must throw (Maths try/catch duck-typing).
        throw new RlRuntimeException($"Unknown member '{name}' on {DescribeTarget(target)}");
    }

    /// <summary>Short description of a member-access target for error messages.</summary>
    static string DescribeTarget(RlValue target)
    {
        if (target.Kind != RlValueKind.Object)
            return $"value of kind {target.Kind}";
        var o = target.AsObject();
        return $"object '{o.Type.Name}' (fields: [{string.Join(", ", o.Fields.Keys)}], " +
               $"host: {o.Host?.GetType().FullName ?? "none"}, methods: {o.Type.Methods.Count})";
    }

    public bool TryCallStatic(string className, string name, IReadOnlyList<RlValue> args, out RlValue result)
    {
        result = RlValue.Null;
        if (!_classes.TryGetValue(className, out var type))
            return false;
        if (!FindMethod(type, name, args.Count, out var method, out var owner))
            return false;
        result = InvokeFunction(method, owner, args, receiver: null);
        return true;
    }

    /// <summary>
    /// Call an RL method only (compiled or AST). Never HostBridge-fallthrough —
    /// C# hosts use this so <c>OnMouseEnter</c> → RL miss does not re-enter the CLR override.
    /// </summary>
    public bool TryCallRlMethod(RlObject obj, string name, IReadOnlyList<RlValue> args, out RlValue result)
    {
        // GClass.Process(count, …) → Vulkan compute (or CPU fallback).
        if (obj.Type.IsGpu && string.Equals(name, "Process", StringComparison.Ordinal))
        {
            result = RlGpuRuntime.Process(this, obj, args);
            return true;
        }

        // Prefer AST→CLR compiled delegates when present (walks RL bases).
        if (obj.Type.TryGetCompiled(name, args.Count, out var compiled))
        {
            RlValue[] arr;
            if (args is RlValue[] typed)
                arr = typed;
            else
            {
                arr = new RlValue[args.Count];
                for (int i = 0; i < args.Count; i++)
                    arr[i] = args[i];
            }
            result = compiled.Invoke(obj, arr);
            return true;
        }

        if (FindMethod(obj.Type, name, args.Count, out var method, out var owner))
        {
            result = InvokeFunction(method, owner, args, obj);
            return true;
        }

        result = RlValue.Null;
        return false;
    }

    static readonly System.Collections.Generic.HashSet<string> _interpretedNoted = new();

    /// <summary><c>base.method</c> — search starting at <see cref="RlClassType.BaseType"/> (skip self override).</summary>
    public bool TryCallBaseMethod(RlObject obj, string name, IReadOnlyList<RlValue> args, out RlValue result)
    {
        result = RlValue.Null;
        var start = obj.Type.BaseType;
        if (start == null)
            return false;
        if (!FindMethod(start, name, args.Count, out var method, out var owner))
            return false;
        result = InvokeFunction(method, owner, args, obj);
        return true;
    }

    /// <summary>
    /// RL peer / member call: RL method first, then HostBridge (e.g. <c>this.AddChild</c>).
    /// </summary>
    public bool TryCallMethod(RlObject obj, string name, IReadOnlyList<RlValue> args, out RlValue result)
    {
        if (TryCallRlMethod(obj, name, args, out result))
            return true;

        if (obj.Host != null && HostBridge != null &&
            HostBridge.TryInvoke(obj.Host, name, args, out result))
            return true;

        result = RlValue.Null;
        return false;
    }

    /// <summary>
    /// Wire <c>class A &lt; B</c> when B was loaded after A (common for project .rl load order).
    /// Preserves CompiledMethods / AotBridge on rebuilt types.
    /// </summary>
    public int RelinkInheritance()
    {
        int fixedCount = 0;
        foreach (var name in _classes.Keys.ToList())
        {
            if (!_classes.TryGetValue(name, out var type))
                continue;
            var baseName = type.Decl.BaseName;
            if (string.IsNullOrEmpty(baseName))
                continue;
            if (!_classes.TryGetValue(baseName, out var baseType))
                continue;
            if (ReferenceEquals(type.BaseType, baseType))
                continue;

            var rebuilt = new RlClassType(name, baseType, type.Decl);
            foreach (var kv in type.Methods)
                rebuilt.Methods[kv.Key] = new List<Ast.FuncDecl>(kv.Value);
            rebuilt.Fields.AddRange(type.Fields);
            foreach (var kv in type.Properties)
                rebuilt.Properties[kv.Key] = kv.Value;
            rebuilt.ClrBaseName = type.ClrBaseName;
            rebuilt.ClrBaseType = type.ClrBaseType;
            rebuilt.AotBridge = type.AotBridge;
            rebuilt.CachedGlsl = type.CachedGlsl;
            rebuilt.CachedShaderKey = type.CachedShaderKey;
            foreach (var kv in type.CompiledMethods)
                rebuilt.CompiledMethods[kv.Key] = kv.Value;
                Compile.RlCallVersion.Bump();
            _classes[name] = rebuilt;
            _globals.Define(name, RlValue.FromType(rebuilt), false);
            InitStaticFields(rebuilt);
            fixedCount++;
        }

        return fixedCount;
    }

    public RlValue Construct(RlClassType type, IReadOnlyList<RlValue>? args = null) =>
        ConstructInternal(type, args ?? Array.Empty<RlValue>());

    public bool TryGetFunctionValue(string name, out RlValue value)
    {
        if (_functions.TryGetValue(name, out var list) && list.Count > 0)
        {
            value = RlValue.FromFunction(list[0]);
            return true;
        }

        value = RlValue.Null;
        return false;
    }

    /// <summary>Register declarations from a parsed module/.mod/.rl (imports handled by <see cref="ModuleSystem"/>).</summary>
    public void LoadDeclarations(ModuleSyntax module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case EnumDecl e:
                    RegisterEnum(e);
                    break;
                case ClassDecl c:
                    RegisterClass(c);
                    break;
                case FuncDecl f:
                    RegisterFunction(f);
                    break;
                case FieldDecl g:
                    RegisterGlobalBinding(g);
                    break;
            }
        }

        // Second pass: wire inheritance after all class names exist
        foreach (var decl in module.Declarations.OfType<ClassDecl>())
        {
            if (!_classes.TryGetValue(decl.Name, out var type))
                continue;

            RlClassType? baseType = null;
            if (decl.BaseName != null)
                _classes.TryGetValue(decl.BaseName, out baseType);

            if (baseType != null || decl.ClrBaseName != null)
            {
                var rebuilt = new RlClassType(decl.Name, baseType, decl);
                foreach (var kv in type.Methods)
                    rebuilt.Methods[kv.Key] = new List<Ast.FuncDecl>(kv.Value);
                rebuilt.Fields.AddRange(type.Fields);
                foreach (var kv in type.Properties) rebuilt.Properties[kv.Key] = kv.Value;
                rebuilt.ClrBaseName = decl.ClrBaseName;
                if (decl.ClrBaseName != null && ClrTypes != null &&
                    ClrTypes.TryResolve(decl.ClrBaseName, out var clr))
                    rebuilt.ClrBaseType = clr;
                _classes[decl.Name] = rebuilt;
                _globals.Define(decl.Name, RlValue.FromType(rebuilt), false);
            }
        }

        // Static fields live on TypeScratch — init after inheritance rebuild (fresh scratch).
        foreach (var decl in module.Declarations.OfType<ClassDecl>())
        {
            if (_classes.TryGetValue(decl.Name, out var type))
                InitStaticFields(type);
        }
    }

    void RegisterGlobalBinding(FieldDecl field)
    {
        RlValue init;
        if (field.Initializer != null)
            init = Eval(field.Initializer);
        else if (string.Equals(field.TypeName, "List", StringComparison.Ordinal))
            init = RlValue.FromList(new RlList());
        else
            init = RlValue.Null;
        _globals.Define(field.Name, init, field.IsMut);
    }

    void InitStaticFields(RlClassType type)
    {
        var scratch = type.TypeScratch;
        foreach (var field in type.Fields)
        {
            if (!field.IsStatic) continue;
            RlValue init;
            if (field.Initializer != null)
                init = Eval(field.Initializer);
            else if (string.Equals(field.TypeName, "List", StringComparison.Ordinal))
                init = RlValue.FromList(new RlList());
            else
                init = RlValue.Null;
            scratch.SetField(field.Name, init);
        }
    }

    /// <summary>Legacy entry used by smoke tests — no import resolution.</summary>
    public void Load(ModuleSyntax module) => LoadDeclarations(module);

    public bool TryCallCompiledFunction(string name, RlValue[] args, out RlValue result)
    {
        if (CompiledFunctions.TryGetValue((name, args.Length), out var compiled))
        {
            result = compiled.Invoke(ModuleScratch, args);
            return true;
        }
        result = default;
        return false;
    }

    // Nesting depth of compiled function calls by name. Unbounded script recursion otherwise kills
    // the process with StackOverflowException, which cannot be caught and names no function.
    [ThreadStatic] private static int _callByNameDepth;
    private const int MaxCallByNameDepth = 400;

    public RlValue Call(string functionName, params RlValue[] args)
    {
        if (CompiledFunctions.TryGetValue((functionName, args.Length), out var compiled))
        {
            if (_callByNameDepth >= MaxCallByNameDepth)
                throw new RlRuntimeException(
                    $"Script recursion limit ({MaxCallByNameDepth}) reached in '{functionName}'. " +
                    "Check the function for a missing base case or a loop index that never advances.");
            _callByNameDepth++;
            try
            {
                return compiled.Invoke(ModuleScratch, args);
            }
            finally
            {
                _callByNameDepth--;
            }
        }

        if (functionName == "print")
            return NativePrint(args);
        if (_natives.TryGetValue(functionName, out var native))
            return native(args);

        // Unqualified host call while a script instance is bound (AddTag / Move / …)
        if (_self != null && TryCallMethod(_self, functionName, args, out var selfCall))
            return selfCall;

        if (!_functions.TryGetValue(functionName, out var overloads) || overloads.Count == 0)
            throw new RlRuntimeException($"Function '{functionName}' not found");

        var fn = ResolveOverload(overloads, args.Length);
        return InvokeFunction(fn, args, receiver: null);
    }

    public RlValue EvaluateExpression(Expr expr) => Eval(expr);

    void RegisterEnum(EnumDecl decl)
    {
        var members = new Dictionary<string, RlEnumMember>(StringComparer.Ordinal);
        var type = new RlEnumType(decl.Name, members);
        for (int i = 0; i < decl.Members.Count; i++)
        {
            var m = new RlEnumMember(type, decl.Members[i].Name, i);
            members[m.Name] = m;
        }

        _enums[decl.Name] = type;
        // Expose Enum.Member via nested lookup on name as a pseudo-object map
        _globals.Define(decl.Name, RlValue.FromString(decl.Name), false); // marker; member access special-cased
    }

    void RegisterClass(ClassDecl decl)
    {
        var type = new RlClassType(decl.Name, null, decl);
        foreach (var member in decl.Members)
        {
            switch (member)
            {
                case FieldDecl f:
                    type.Fields.Add(f);
                    break;
                case PropertyDecl p:
                    type.Properties[p.Name] = p;
                    break;
                case FuncDecl f:
                    if (!type.Methods.TryGetValue(f.Name, out var overloads))
                    {
                        overloads = new List<Ast.FuncDecl>();
                        type.Methods[f.Name] = overloads;
                    }

                    overloads.Add(f);
                    break;
            }
        }

        _classes[decl.Name] = type;
        _globals.Define(decl.Name, RlValue.FromType(type), false);
    }

    void RegisterFunction(FuncDecl decl)
    {
        if (!_functions.TryGetValue(decl.Name, out var list))
        {
            list = new List<RlFunction>();
            _functions[decl.Name] = list;
        }

        list.Add(new RlFunction(decl.Name, decl));
    }

    static RlFunction ResolveOverload(List<RlFunction> overloads, int arity)
    {
        for (int i = 0; i < overloads.Count; i++)
            if (overloads[i].Decl.Parameters.Count == arity)
                return overloads[i];
        for (int i = 0; i < overloads.Count; i++)
            if (overloads[i].Decl.Parameters.Count <= arity)
                return overloads[i];
        throw new RlRuntimeException($"No overload with arity {arity}");
    }

    RlValue InvokeFunction(RlFunction fn, IReadOnlyList<RlValue> args, RlObject? receiver) =>
        InvokeFunction(fn.Decl, fn.Owner, args, receiver);

    RlValue InvokeFunction(FuncDecl decl, RlClassType? owner, IReadOnlyList<RlValue> args, RlObject? receiver)
    {
        // Host invokes OnUpdate every frame on a long-lived Interpreter — reset only at the
        // outermost call so a single frame cannot leak budget into the next (was: crash after ~30s).
        bool topLevel = _callDepth == 0;
        if (topLevel)
        {
            _budget = DefaultBudget;
            _ops = 0;
        }
        _callDepth++;

        Tick();
        var previous = _env;
        var previousSelf = _self;
        var previousType = _selfType;
        var frame = RentEnv(_globals);
        _env = frame;
        _self = receiver;
        // Owner = class where this method was defined (critical for correct `base.` dispatch).
        _selfType = owner ?? receiver?.Type;

        try
        {
            for (int i = 0; i < decl.Parameters.Count; i++)
            {
                var p = decl.Parameters[i];
                var val = i < args.Count ? args[i] : (p.DefaultValue != null ? Eval(p.DefaultValue) : RlValue.Null);
                _env.Define(p.Name, val, p.IsMut);
            }

            for (int g = 0; g < decl.Guards.Count; g++)
                CheckGuard(decl.Guards[g]);

            try
            {
                ExecBlock(decl.Body);
                return RlValue.Null;
            }
            catch (RlReturnSignal ret)
            {
                return ret.Value;
            }
        }
        finally
        {
            _env = previous;
            _self = previousSelf;
            _selfType = previousType;
            _callDepth--;
            ReturnEnv(frame);
        }
    }

    void CheckGuard(FuncGuard guard)
    {
        if (guard.PatternType != null)
        {
            // Pattern guards on params are limited in demo interpreter
            return;
        }

        if (guard.Condition != null && !Eval(guard.Condition).AsBool())
            throw new RlGuardException("Function guard failed");
    }

    void ExecBlock(IReadOnlyList<Stmt> stmts)
    {
        foreach (var stmt in stmts)
            Exec(stmt);
    }

    void Exec(Stmt stmt)
    {
        Tick();
        switch (stmt)
        {
            case ExpressionStmt e:
                Eval(e.Expression);
                break;
            case BindingStmt b:
            {
                var init = b.Initializer != null ? Eval(b.Initializer) : RlValue.Null;
                _env.Define(b.Name, init, b.IsMut);
                break;
            }
            case ReturnStmt r:
                throw new RlReturnSignal(r.Value != null ? Eval(r.Value) : RlValue.Null);
            case ThrowStmt t:
                throw new RlRuntimeException(Eval(t.Value).AsString());
            case IfStmt i:
                if (Eval(i.Condition).AsBool())
                {
                    ExecBlock(i.ThenBody);
                }
                else
                {
                    foreach (var (cond, body) in i.Elifs)
                    {
                        if (Eval(cond).AsBool())
                        {
                            ExecBlock(body);
                            return;
                        }
                    }

                    if (i.ElseBody != null)
                        ExecBlock(i.ElseBody);
                }

                break;
            case MatchStmt m:
            {
                var value = Eval(m.Expression);
                foreach (var arm in m.Arms)
                {
                    if (arm.TypeName != null)
                    {
                        bool matched = false;
                        if (value.Kind == RlValueKind.EnumMember)
                        {
                            var em = (RlEnumMember)value.Raw!;
                            var full = $"{em.Type.Name}.{em.Name}";
                            matched = full == arm.TypeName || em.Name == arm.TypeName;
                        }
                        else if (value.Kind == RlValueKind.Object)
                        {
                            matched = value.AsObject().Type.Name == arm.TypeName ||
                                      value.AsObject().Type.IsInstanceOf(
                                          _classes.GetValueOrDefault(arm.TypeName));
                        }

                        if (!matched) continue;
                        if (arm.BindName != null)
                            _env.Define(arm.BindName, value, false);
                    }

                    if (arm.Guard != null && !Eval(arm.Guard).AsBool())
                        continue;

                    ExecBlock(arm.Body);
                    return;
                }

                if (m.ElseBody != null)
                    ExecBlock(m.ElseBody);
                break;
            }
            case TryStmt t:
                try
                {
                    ExecBlock(t.Body);
                }
                catch (Exception ex) when (ex is not RlReturnSignal && t.CatchBody != null)
                {
                    var catchEnv = new Environment(_env);
                    var prev = _env;
                    _env = catchEnv;
                    try
                    {
                        if (t.CatchName != null)
                            _env.Define(t.CatchName, RlValue.FromString(ex.Message), false);
                        ExecBlock(t.CatchBody);
                    }
                    finally
                    {
                        _env = prev;
                    }
                }
                finally
                {
                    if (t.FinallyBody != null)
                        ExecBlock(t.FinallyBody);
                }

                break;
            case UiBlockStmt ui:
                ExecUiBlock(ui);
                break;
            case ForeachStmt fe:
                ExecForeach(fe);
                break;
            case WhileStmt w:
                ExecWhile(w);
                break;
            default:
                throw new RlRuntimeException($"Unsupported statement {stmt.GetType().Name}");
        }
    }

    void ExecWhile(WhileStmt w)
    {
        while (Eval(w.Condition).AsBool())
            ExecBlock(w.Body);
    }

    void ExecForeach(ForeachStmt fe)
    {
        var collection = Eval(fe.Collection);
        RlClassType? filterType = null;
        if (!string.IsNullOrEmpty(fe.ElementTypeName))
        {
            var simple = fe.ElementTypeName.Split('.').Last();
            _classes.TryGetValue(simple, out filterType);
            if (filterType == null)
                _classes.TryGetValue(fe.ElementTypeName, out filterType);
        }

        foreach (var item in RlIterate.Enumerate(collection))
        {
            if (filterType != null && !MatchesElementType(item, filterType, fe.ElementTypeName!))
                continue;

            var loopEnv = new Environment(_env);
            var prev = _env;
            _env = loopEnv;
            try
            {
                _env.Define(fe.ItemName, item, isMut: false);
                ExecBlock(fe.Body);
            }
            finally
            {
                _env = prev;
            }
        }
    }

    bool MatchesElementType(RlValue item, RlClassType filterType, string typeName)
    {
        if (item.Kind != RlValueKind.Object)
            return false;

        var obj = item.AsObject();
        if (obj.Type.IsInstanceOf(filterType))
            return true;

        if (obj.Host == null)
            return false;

        // Walk CLR inheritance names — ResonanceLang must not reference Virtual3D types.
        for (Type? t = obj.Host.GetType(); t != null && t != typeof(object); t = t.BaseType)
        {
            if (string.Equals(t.Name, filterType.Name, StringComparison.Ordinal) ||
                string.Equals(t.Name, typeName, StringComparison.Ordinal) ||
                string.Equals(t.Name, typeName.Split('.').Last(), StringComparison.Ordinal))
                return true;

            // GameNode filter: accept GraphNode hierarchy hosts
            if (filterType.Name == "GameNode" && t.Name is "GraphNode" or "GameNode" or "RlGameNode" or "RlFpsController" or "FPSController")
                return true;
            if (filterType.Name == "FPSController" && t.Name is "FPSController" or "RlFpsController")
                return true;
            if (filterType.Name == "GameComponent" &&
                t.Name is "GameComponent" or "NodeComponent" or "RlGameComponent")
                return true;
        }

        return false;
    }

    /// <summary>
    /// Run a declarative <c>ui … end</c> block for an AOT-compiled method (AST held as constant).
    /// Binds <paramref name="self"/> and evaluates prop expressions against globals.
    /// </summary>
    public void RunUiBlock(RlObject self, UiBlockStmt block)
    {
        var prevSelf = _self;
        var prevEnv = _env;
        _self = self ?? throw new ArgumentNullException(nameof(self));
        _env = _globals;
        try
        {
            ExecUiBlock(block);
        }
        finally
        {
            _self = prevSelf;
            _env = prevEnv;
        }
    }

    void ExecUiBlock(UiBlockStmt block)
    {
        if (UiHost == null)
            throw new RlRuntimeException("ui blocks require a host Gui builder (EditorWindow / Gui pack)");

        var roots = new List<UiRuntimeElement>(block.Elements.Count);
        foreach (var el in block.Elements)
            roots.Add(EvalUiElement(el));
        UiHost(roots, _self);
    }

    UiRuntimeElement EvalUiElement(UiElementNode node)
    {
        var named = new Dictionary<string, RlValue>(StringComparer.OrdinalIgnoreCase);
        var positional = new List<RlValue>();
        string? onClick = null;
        string? bind = null;

        foreach (var prop in node.Props)
        {
            var key = prop.Name;
            if (key != null && key.Equals("on_click", StringComparison.OrdinalIgnoreCase))
            {
                onClick = ExtractUiNameRef(prop.Value, "on_click");
                continue;
            }

            if (key != null && key.Equals("bind", StringComparison.OrdinalIgnoreCase))
            {
                bind = ExtractUiNameRef(prop.Value, "bind");
                continue;
            }

            if (key != null && key.Equals("style", StringComparison.OrdinalIgnoreCase) &&
                prop.Value is NameExpr styleName)
            {
                named[key] = RlValue.FromString(styleName.Name);
                continue;
            }

            var value = Eval(prop.Value);
            if (key == null)
                positional.Add(value);
            else
                named[key] = value;
        }

        var children = node.Children == null
            ? (IReadOnlyList<UiRuntimeElement>)Array.Empty<UiRuntimeElement>()
            : node.Children.Select(EvalUiElement).ToList();

        return new UiRuntimeElement(node.Kind, named, positional, onClick, bind, children, node.Span);
    }

    static string ExtractUiNameRef(Expr expr, string propName)
    {
        if (expr is NameExpr n)
            return n.Name;
        if (expr is StringExpr s)
            return s.Value;
        throw new RlRuntimeException($"{propName}: expected a method/field name (not a call)");
    }

    RlValue Eval(Expr expr)
    {
        // Budget checked in Exec / InvokeFunction — not every AST node (was a major frame cost).
        switch (expr)
        {
            case NumberExpr n:
                if (n.CachedNumber is double cached)
                    return RlValue.FromNumber(cached);
                var parsed = double.Parse(n.Literal, CultureInfo.InvariantCulture);
                n.CachedNumber = parsed;
                return RlValue.FromNumber(parsed);
            case StringExpr s:
                return RlValue.FromString(s.Value);
            case BoolExpr b:
                return RlValue.FromBool(b.Value);
            case NullExpr:
                return RlValue.Null;
            case NameExpr name:
                return LookupName(name.Name);
            case SelfExpr se:
                return _self != null
                    ? RlValue.FromObject(_self)
                    : throw new RlRuntimeException($"'{se.Keyword}' outside method");
            case BaseExpr:
                return _self != null ? RlValue.FromObject(_self) : throw new RlRuntimeException("'base' outside method");
            case GroupedExpr g:
                return Eval(g.Inner);
            case UnaryExpr u:
            {
                var v = Eval(u.Operand);
                if (v.Kind == RlValueKind.Object && u.Op is UnaryOp.Minus or UnaryOp.Plus)
                {
                    var opName = "operator" + (u.Op == UnaryOp.Minus ? "-" : "+");
                    if (TryCallMethod(v.AsObject(), opName, Array.Empty<RlValue>(), out var overloaded))
                        return overloaded;
                }

                return u.Op switch
                {
                    UnaryOp.Minus => RlValue.FromNumber(-v.AsNumber()),
                    UnaryOp.Plus => RlValue.FromNumber(v.AsNumber()),
                    UnaryOp.Not => RlValue.FromBool(!v.AsBool()),
                    _ => throw new RlRuntimeException("Unknown unary op")
                };
            }
            case BinaryExpr b:
                return EvalBinary(b);
            case AssignExpr a:
                return EvalAssign(a);
            case CallExpr c:
                return EvalCall(c);
            case MemberExpr m:
                return EvalMember(m);
            case IndexExpr i:
            {
                var target = Eval(i.Target);
                var index = (int)Eval(i.Index).AsNumber();
                if (RlIterate.TryIndex(target, index, out var item))
                    return item;
                throw new RlRuntimeException($"Cannot index {target.Kind}");
            }
            case ListLiteralExpr lit:
            {
                var items = lit.Elements.Select(Eval).ToList();
                return RlValue.FromList(new RlList(items, isArray: lit.IsArray));
            }
            case NewExpr n:
                return EvalNew(n);
            case AwaitExpr:
                throw new RlRuntimeException("await requires host scheduler (HOST)");
            case IsExpr isExpr:
            {
                var v = Eval(isExpr.Expression);
                bool ok = false;
                if (v.Kind == RlValueKind.Object)
                {
                    var obj = v.AsObject();
                    if (_classes.TryGetValue(isExpr.TypeName, out var t))
                        ok = obj.Type.IsInstanceOf(t);
                    // CLR host type check (e.g. `active is PlayerMenu` when Host is C# InGameUI).
                    if (!ok && obj.Host != null && ClrTypes != null &&
                        ClrTypes.TryResolve(isExpr.TypeName, out var clr))
                        ok = clr.IsInstanceOfType(obj.Host);
                }
                if (ok && isExpr.BindName != null)
                    _env.Define(isExpr.BindName, v, false);
                return RlValue.FromBool(ok);
            }
            case ErrorExpr:
                throw new RlRuntimeException("Error expression");
            default:
                throw new RlRuntimeException($"Unsupported expression {expr.GetType().Name}");
        }
    }

    RlValue LookupName(string name)
    {
        if (_env.TryGet(name, out var v)) return v;
        if (_self != null && _self.TryGetField(name, out var field)) return field;
        if (_self?.Host != null && HostBridge != null && HostBridge.TryGet(_self.Host, name, out var hostVal))
            return hostVal;
        if (_functions.TryGetValue(name, out var fns)) return RlValue.FromFunction(fns[0]);
        if (_classes.TryGetValue(name, out var cls)) return RlValue.FromType(cls);
        if (_clrNameCache.TryGetValue(name, out var cachedClr))
            return cachedClr;
        // Final fallback: global CLR type (PlayerBag, GameInput, MathF, …) — cache after resolve.
        if (ClrTypes != null && ClrTypes.TryResolve(name, out var clr))
        {
            var cv = RlValue.FromClrType(clr);
            _clrNameCache[name] = cv;
            return cv;
        }
        throw new RlRuntimeException($"Undefined name '{name}'");
    }

    RlValue EvalBinary(BinaryExpr b)
    {
        // short-circuit
        if (b.Op == BinaryOp.And)
            return RlValue.FromBool(Eval(b.Left).AsBool() && Eval(b.Right).AsBool());
        if (b.Op == BinaryOp.Or)
            return RlValue.FromBool(Eval(b.Left).AsBool() || Eval(b.Right).AsBool());

        var left = Eval(b.Left);
        var right = Eval(b.Right);

        // operator overload on objects (left-biased)
        if (left.Kind == RlValueKind.Object)
        {
            var opName = "operator" + OpLexeme(b.Op);
            if (TryCallMethod(left.AsObject(), opName, new[] { right }, out var overloaded))
                return overloaded;
        }

        // Commutative scalar*obj / scalar+obj: 2 * vec, 1 + vec
        if (right.Kind == RlValueKind.Object && left.Kind == RlValueKind.Number &&
            b.Op is BinaryOp.Mul or BinaryOp.Add)
        {
            var opName = "operator" + OpLexeme(b.Op);
            if (TryCallMethod(right.AsObject(), opName, new[] { left }, out var swapped))
                return swapped;
        }

        return b.Op switch
        {
            BinaryOp.Add when left.Kind == RlValueKind.String || right.Kind == RlValueKind.String =>
                RlValue.FromString(left.AsString() + right.AsString()),
            BinaryOp.Add => RlValue.FromNumber(left.AsNumber() + right.AsNumber()),
            BinaryOp.Sub => RlValue.FromNumber(left.AsNumber() - right.AsNumber()),
            BinaryOp.Mul => RlValue.FromNumber(left.AsNumber() * right.AsNumber()),
            BinaryOp.Div => RlValue.FromNumber(left.AsNumber() / right.AsNumber()),
            BinaryOp.Mod => RlValue.FromNumber(left.AsNumber() % right.AsNumber()),
            BinaryOp.Equal => RlValue.FromBool(EqualsValue(left, right)),
            BinaryOp.NotEqual => RlValue.FromBool(!EqualsValue(left, right)),
            BinaryOp.Less => RlValue.FromBool(left.AsNumber() < right.AsNumber()),
            BinaryOp.LessEqual => RlValue.FromBool(left.AsNumber() <= right.AsNumber()),
            BinaryOp.Greater => RlValue.FromBool(left.AsNumber() > right.AsNumber()),
            BinaryOp.GreaterEqual => RlValue.FromBool(left.AsNumber() >= right.AsNumber()),
            _ => throw new RlRuntimeException($"Unsupported binary op {b.Op}")
        };
    }

    static string OpLexeme(BinaryOp op) => op switch
    {
        BinaryOp.Add => "+",
        BinaryOp.Sub => "-",
        BinaryOp.Mul => "*",
        BinaryOp.Div => "/",
        BinaryOp.Mod => "%",
        BinaryOp.Equal => "==",
        BinaryOp.NotEqual => "!=",
        BinaryOp.Less => "<",
        BinaryOp.LessEqual => "<=",
        BinaryOp.Greater => ">",
        BinaryOp.GreaterEqual => ">=",
        _ => "?"
    };

    static bool EqualsValue(RlValue a, RlValue b)
    {
        if (a.Kind != b.Kind) return a.IsNull && b.IsNull;
        return a.Kind switch
        {
            RlValueKind.Null => true,
            RlValueKind.Bool => a.AsBool() == b.AsBool(),
            RlValueKind.Number => Math.Abs(a.AsNumber() - b.AsNumber()) < 1e-12,
            RlValueKind.String => a.AsString() == b.AsString(),
            RlValueKind.EnumMember => ReferenceEquals(a.Raw, b.Raw) || a.AsString() == b.AsString(),
            RlValueKind.Object => ReferenceEquals(a.Raw, b.Raw),
            _ => Equals(a.Raw, b.Raw)
        };
    }

    RlValue EvalAssign(AssignExpr a)
    {
        var value = Eval(a.Value);
        // Struct values are copied on plain assignment (value semantics), as in compiled code.
        if (a.Op == AssignOp.Assign)
            value = Compile.RlAotOps.CopyIfStruct(value);
        if (a.Op != AssignOp.Assign)
        {
            var current = Eval(a.Target);
            value = a.Op switch
            {
                AssignOp.AddAssign => RlValue.FromNumber(current.AsNumber() + value.AsNumber()),
                AssignOp.SubAssign => RlValue.FromNumber(current.AsNumber() - value.AsNumber()),
                AssignOp.MulAssign => RlValue.FromNumber(current.AsNumber() * value.AsNumber()),
                AssignOp.DivAssign => RlValue.FromNumber(current.AsNumber() / value.AsNumber()),
                _ => value
            };
        }

        switch (a.Target)
        {
            case NameExpr n:
                if (_env.TryGet(n.Name, out _))
                    _env.Assign(n.Name, value);
                else if (_self != null && _self.HasField(n.Name))
                    _self.SetField(n.Name, value);
                else if (_self?.Host != null && HostBridge != null && HostBridge.TrySet(_self.Host, n.Name, value))
                { /* host property */ }
                else if (_self != null)
                    _self.SetField(n.Name, value);
                else
                    _env.Assign(n.Name, value);
                break;
            case IndexExpr ix:
            {
                var target = Eval(ix.Target);
                var index = (int)Eval(ix.Index).AsNumber();
                if (target.Kind != RlValueKind.List)
                    throw new RlRuntimeException("Index assignment requires a List/Array");
                ((RlList)target.Raw!)[index] = value;
                break;
            }
            case MemberExpr m:
            {
                var target = m.Target is SelfExpr ? RlValue.FromObject(_self!) : Eval(m.Target);
                if (target.Kind == RlValueKind.ClrType && HostBridge != null)
                {
                    if (!HostBridge.TrySetStatic((Type)target.Raw!, m.Name, value))
                        throw new RlRuntimeException($"Cannot set static '{m.Name}' on {(Type)target.Raw!}");
                    break;
                }
                if (target.Kind != RlValueKind.Object)
                    throw new RlRuntimeException($"Cannot assign member '{m.Name}' on {target.Kind}");
                var o = target.AsObject();
                if (o.Type.Properties.TryGetValue(m.Name, out var prop) && prop.Setter != null)
                {
                    var prev = _env;
                    _env = new Environment(_env);
                    _env.Define("value", value, false);
                    var prevSelf = _self;
                    _self = o;
                    try { ExecBlock(prop.Setter); }
                    finally { _env = prev; _self = prevSelf; }
                }
                else if (o.HasField(m.Name))
                    o.SetField(m.Name, value);
                else if (o.Host != null && HostBridge != null && HostBridge.TrySet(o.Host, m.Name, value))
                { /* C# host property */ }
                else
                    o.SetField(m.Name, value);
                break;
            }
            default:
                throw new RlRuntimeException("Invalid assignment target");
        }

        return value;
    }

    RlValue EvalCall(CallExpr c)
    {
        var callArgs = RentArgList();
        try
        {
            for (int i = 0; i < c.Args.Count; i++)
                callArgs.Add(Eval(c.Args[i]));
            return EvalCallWithArgs(c, callArgs);
        }
        finally
        {
            ReturnArgList(callArgs);
        }
    }

    RlValue EvalCallWithArgs(CallExpr c, List<RlValue> callArgs)
    {
        // Native print / host builtins
        if (c.Callee is NameExpr nativeName)
        {
            if (nativeName.Name == "print")
                return NativePrint(callArgs);
            if (_natives.TryGetValue(nativeName.Name, out var native))
                return native(callArgs);

            // Unqualified call on current instance: RL method, then C# HostBridge
            // (e.g. Move(...), LookAt(...), AddTag("x") on GameNode).
            if (_self != null && TryCallMethod(_self, nativeName.Name, callArgs, out var selfCall))
                return selfCall;
        }

        if (c.Callee is MemberExpr member)
        {
            if (member.Target is BaseExpr)
            {
                if (_self == null) throw new RlRuntimeException("'base' outside method");
                var baseType = _selfType?.BaseType;
                if (baseType != null && FindMethod(baseType, member.Name, callArgs.Count, out var baseMethod, out var owner))
                    return InvokeFunction(baseMethod, owner, callArgs, _self);
                // C[Type] base: invoke host method without re-entering the RL override.
                if (_self.Host != null && HostBridge != null &&
                    (_selfType?.ClrBaseName != null || _selfType?.ClrBaseType != null))
                {
                    if (TryInvokeClrBase(_self, member.Name, callArgs, out var clrBaseResult))
                        return clrBaseResult;
                }
                // Host methods are not on the RL base type — fall through to self host.
                if (TryCallMethod(_self, member.Name, callArgs, out var baseHost))
                    return baseHost;
                throw new RlRuntimeException($"base method '{member.Name}' not found");
            }

            var target = Eval(member.Target);
            if (target.Kind == RlValueKind.String)
            {
                if (TryCallStringMethod(target.AsString(), member.Name, callArgs, out var strResult))
                    return strResult;
                throw new RlRuntimeException($"Cannot call '{member.Name}' on String");
            }
            if (target.Kind == RlValueKind.Object)
            {
                if (TryCallMethod(target.AsObject(), member.Name, callArgs, out var result))
                    return result;
                throw new RlRuntimeException($"Method '{member.Name}' not found on {target.AsObject().Type.Name}");
            }

            // Type.Method(...) — static-style call on an RL class (e.g. Matrix4.CreateFromQuaternion)
            if (target.Kind == RlValueKind.Type)
            {
                var rtType = (RlClassType)target.Raw!;
                if (FindMethod(rtType, member.Name, callArgs.Count, out var typeMethod, out var typeOwner))
                    return InvokeFunction(typeMethod, typeOwner, callArgs, receiver: null);
                throw new RlRuntimeException($"Type method '{member.Name}' not found on {rtType.Name}");
            }

            // C[Type].StaticMethod(...) — then RL twin class with the same simple name.
            if (target.Kind == RlValueKind.ClrType)
            {
                var clr = (Type)target.Raw!;
                if (HostBridge != null &&
                    HostBridge.TryInvokeStatic(clr, member.Name, callArgs, out var staticResult))
                    return staticResult;
                if (_classes.TryGetValue(clr.Name, out var rlTwin) &&
                    FindMethod(rlTwin, member.Name, callArgs.Count, out var twinMethod, out var twinOwner))
                    return InvokeFunction(twinMethod, twinOwner, callArgs, receiver: null);
                throw new RlRuntimeException($"Static method '{member.Name}' not found on {clr.Name}");
            }

            if (target.Kind == RlValueKind.List &&
                TryCallListMethod((RlList)target.Raw!, member.Name, callArgs, out var listResult))
                return listResult;

            if (target.Kind == RlValueKind.Sequence)
            {
                var seq = (RlHostSequence)target.Raw!;
                if (HostBridge != null && HostBridge.TryInvoke(seq.Source, member.Name, callArgs, out var seqResult))
                    return seqResult;
            }

            throw new RlRuntimeException(
                $"Cannot call '{member.Name}' on non-object (got {target.Kind})");
        }

        if (c.Callee is NameExpr ne && _functions.TryGetValue(ne.Name, out var overloads))
            return InvokeFunction(ResolveOverload(overloads, callArgs.Count), callArgs, null);

        var callee = Eval(c.Callee);

        if (callee.Kind == RlValueKind.Function)
        {
            var fn = (RlFunction)callee.Raw!;
            return InvokeFunction(fn, callArgs, _self != null && fn.Owner != null ? _self : null);
        }

        if (callee.Kind == RlValueKind.Type)
            return Construct((RlClassType)callee.Raw!, callArgs);

        throw new RlRuntimeException("Callee is not callable");
    }

    /// <summary>Built-in string methods for RL (<c>text.ToUpperInvariant()</c>, EqualsIgnoreCase, …).</summary>
    public static bool TryCallStringMethod(string s, string name, IReadOnlyList<RlValue> args, out RlValue result)
    {
        result = RlValue.Null;
        switch (name)
        {
            case "ToUpperInvariant" or "toUpperInvariant":
                result = RlValue.FromString(s.ToUpperInvariant());
                return true;
            case "ToLowerInvariant" or "toLowerInvariant":
                result = RlValue.FromString(s.ToLowerInvariant());
                return true;
            case "ToUpper" or "toUpper":
                result = RlValue.FromString(s.ToUpperInvariant());
                return true;
            case "ToLower" or "toLower":
                result = RlValue.FromString(s.ToLowerInvariant());
                return true;
            case "Trim" or "trim":
                result = RlValue.FromString(s.Trim());
                return true;
            case "EqualsIgnoreCase" or "equalsIgnoreCase":
            {
                var other = args.Count > 0 ? args[0].AsString() : "";
                result = RlValue.FromBool(string.Equals(s, other, StringComparison.OrdinalIgnoreCase));
                return true;
            }
            case "Contains" or "contains":
            {
                var other = args.Count > 0 ? args[0].AsString() : "";
                result = RlValue.FromBool(s.Contains(other, StringComparison.Ordinal));
                return true;
            }
            case "IndexOf" or "indexOf":
            {
                // IndexOf(needle[, start]) → index or -1. Lets scripts jump between line breaks
                // instead of stepping one character at a time.
                var needle = args.Count > 0 ? args[0].AsString() : "";
                int from = args.Count > 1 ? Math.Clamp((int)args[1].AsNumber(), 0, s.Length) : 0;
                result = RlValue.FromNumber(string.IsNullOrEmpty(needle) ? from : s.IndexOf(needle, from, StringComparison.Ordinal));
                return true;
            }
            case "StartsWith" or "startsWith":
            {
                var other = args.Count > 0 ? args[0].AsString() : "";
                result = RlValue.FromBool(s.StartsWith(other, StringComparison.Ordinal));
                return true;
            }
            case "EndsWith" or "endsWith":
            {
                var other = args.Count > 0 ? args[0].AsString() : "";
                result = RlValue.FromBool(s.EndsWith(other, StringComparison.Ordinal));
                return true;
            }
            case "Replace" or "replace":
                if (args.Count < 2) throw new RlRuntimeException("Replace expects 2 arguments");
                result = RlValue.FromString(s.Replace(args[0].AsString(), args[1].AsString()));
                return true;
            case "Substring" or "substring":
            {
                int start = args.Count > 0 ? (int)args[0].AsNumber() : 0;
                if (args.Count >= 2)
                {
                    int len = (int)args[1].AsNumber();
                    start = Math.Clamp(start, 0, s.Length);
                    len = Math.Clamp(len, 0, s.Length - start);
                    result = RlValue.FromString(s.Substring(start, len));
                }
                else
                {
                    start = Math.Clamp(start, 0, s.Length);
                    result = RlValue.FromString(s.Substring(start));
                }
                return true;
            }
            default:
                return false;
        }
    }

    public static bool TryCallListMethod(RlList list, string name, IReadOnlyList<RlValue> args, out RlValue result)
    {
        result = RlValue.Null;
        switch (name)
        {
            case "add" or "Add" or "push" or "Push":
                if (args.Count < 1) throw new RlRuntimeException($"{name} expects 1 argument");
                list.Add(args[0]);
                return true;
            case "clear" or "Clear":
                list.Clear();
                return true;
            case "get" or "Get":
                if (args.Count < 1) throw new RlRuntimeException($"{name} expects 1 argument");
                result = list[(int)args[0].AsNumber()];
                return true;
            case "set" or "Set":
                if (args.Count < 2) throw new RlRuntimeException($"{name} expects 2 arguments");
                list[(int)args[0].AsNumber()] = args[1];
                return true;
            case "contains" or "Contains":
                result = RlValue.FromBool(list.Items.Any(x => ValuesEqual(x, args.Count > 0 ? args[0] : RlValue.Null)));
                return true;
            default:
                return false;
        }
    }

    static bool ValuesEqual(RlValue a, RlValue b)
    {
        if (a.Kind != b.Kind) return false;
        return a.Kind switch
        {
            RlValueKind.Null => true,
            RlValueKind.Bool => a.AsBool() == b.AsBool(),
            RlValueKind.Number => Math.Abs(a.AsNumber() - b.AsNumber()) < 1e-9,
            RlValueKind.String => a.AsString() == b.AsString(),
            RlValueKind.Object => ReferenceEquals(a.Raw, b.Raw),
            _ => Equals(a.Raw, b.Raw)
        };
    }

    RlValue NativePrint(IReadOnlyList<RlValue> args)
    {
        var line = string.Join(" ", args.Select(a => a.AsString()));
        _output.Add(line);
        Console.WriteLine(line);
        PrintSink?.Invoke(line);
        return RlValue.Null;
    }

    bool FindMethod(RlClassType start, string name, int arity, out FuncDecl method, out RlClassType owner)
    {
        var key = (start, name, arity);
        if (_methodCache.TryGetValue(key, out var cached))
        {
            if (cached == null)
            {
                method = null!;
                owner = null!;
                return false;
            }
            method = cached.Value.Method;
            owner = cached.Value.Owner;
            return true;
        }

        for (var t = start; t != null; t = t.BaseType)
        {
            if (!t.Methods.TryGetValue(name, out var list))
                continue;

            FuncDecl? match = null;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Parameters.Count == arity)
                {
                    match = list[i];
                    break;
                }
            }
            if (match == null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i].Parameters.Count <= arity)
                    {
                        match = list[i];
                        break;
                    }
                }
            }

            if (match != null)
            {
                method = match;
                owner = t;
                _methodCache[key] = (method, owner);
                return true;
            }
        }

        _methodCache[key] = null;
        method = null!;
        owner = null!;
        return false;
    }


    RlValue EvalMember(MemberExpr m)
    {
        // Module.Export  (after `import Combat` or package auto-bind).
        // Prefer instance field / C# host member when the name collides with a
        // package (e.g. NodeInteraction.Node vs `import Node`).
        if (m.Target is NameExpr modName)
        {
            bool instanceWins = false;
            if (_self != null && _self.HasField(modName.Name))
                instanceWins = true;
            else if (_self?.Host != null && HostBridge != null &&
                     HostBridge.TryGet(_self.Host, modName.Name, out _))
                instanceWins = true;

            if (!instanceWins &&
                _globals.TryGet(modName.Name, out var modVal) &&
                modVal.Kind == RlValueKind.Module)
            {
                var package = (RlModulePackage)modVal.Raw!;
                if (package.Exports.TryGetValue(m.Name, out var export))
                    return export;
                throw new RlRuntimeException($"Module '{package.Name}' has no export '{m.Name}'");
            }
        }

        // EnumType.Member
        if (m.Target is NameExpr en && _enums.TryGetValue(en.Name, out var et) &&
            et.Members.TryGetValue(m.Name, out var em))
            return RlValue.FromEnum(em);

        if (m.Target is BaseExpr)
        {
            // base.method handled in call; base.field → self field
            if (_self == null) throw new RlRuntimeException("'base' outside method");
            return _self.GetField(m.Name);
        }

        var target = Eval(m.Target);

        // C[Type].StaticField / StaticProp
        if (target.Kind == RlValueKind.ClrType && HostBridge != null)
        {
            var clr = (Type)target.Raw!;
            if (HostBridge.TryGetStatic(clr, m.Name, out var staticMember))
                return staticMember;
            throw new RlRuntimeException($"Static member '{m.Name}' not found on {clr.Name}");
        }

        // Type.Method group / TypeScratch static fields (PlayerMenu.BackgroundVideo)
        if (target.Kind == RlValueKind.Type)
        {
            var rtType = (RlClassType)target.Raw!;
            if (rtType.TypeScratch.TryGetField(m.Name, out var scratchField))
                return scratchField;
            for (var t = rtType; t != null; t = t.BaseType)
            {
                if (t.Methods.TryGetValue(m.Name, out var list) && list.Count > 0)
                    return RlValue.FromFunction(new RlFunction(list[0].Name, list[0], t));
            }
        }

        if (target.Kind == RlValueKind.Object)
        {
            var obj = target.AsObject();
            if (obj.Type.Properties.TryGetValue(m.Name, out var prop) && prop.Getter != null)
            {
                var prev = _env;
                var prevSelf = _self;
                _env = new Environment(_env);
                _self = obj;
                try
                {
                    try { ExecBlock(prop.Getter); }
                    catch (RlReturnSignal ret) { return ret.Value; }
                    return RlValue.Null;
                }
                finally
                {
                    _env = prev;
                    _self = prevSelf;
                }
            }

            if (obj.TryGetField(m.Name, out var field))
                return field;

            // method group (first overload; call site resolves arity)
            for (var t = obj.Type; t != null; t = t.BaseType)
            {
                if (t.Methods.TryGetValue(m.Name, out var list) && list.Count > 0)
                    return RlValue.FromFunction(new RlFunction(list[0].Name, list[0], t));
            }

            if (obj.Host != null && HostBridge != null && HostBridge.TryGet(obj.Host, m.Name, out var hostMember))
                return hostMember;
        }

        if (target.Kind == RlValueKind.String && m.Name is "length" or "Count" or "count")
            return RlValue.FromNumber(target.AsString().Length);

        if (target.Kind is RlValueKind.List or RlValueKind.Sequence)
        {
            if (m.Name is "Count" or "count" or "Length" or "length")
            {
                if (RlIterate.TryGetCount(target, out var n))
                    return RlValue.FromNumber(n);
                return RlValue.Null;
            }
            if (target.Kind == RlValueKind.List && m.Name is "IsArray" or "isArray")
                return RlValue.FromBool(((RlList)target.Raw!).IsArray);
        }

        throw new RlRuntimeException($"Unknown member '{m.Name}' on {DescribeTarget(target)}");
    }

    RlValue EvalNew(NewExpr n) =>
        ConstructByName(n.TypeName, n.Args.Select(Eval).ToList());

    /// <summary>Shared by interpreter <c>new</c> and AST→CLR <c>RlAotOps.Construct</c>.</summary>
    /// <summary>Resolves a script class name the same way <see cref="ConstructByName"/> does, for call-site caching.</summary>
    public bool TryGetConstructClass(string typeName, out RlClassType type)
    {
        var simple = typeName.Contains('.') ? typeName.Split('.').Last() : typeName;
        return _classes.TryGetValue(simple, out type!) || _classes.TryGetValue(typeName, out type!);
    }

    public RlValue ConstructByName(string typeName, IReadOnlyList<RlValue> args)
    {
        var simple = typeName.Split('.').Last();

        // Built-in collections (no .mod required)
        if (simple is "List" or "list")
        {
            var list = new RlList(isArray: false);
            foreach (var a in args)
                list.Add(a);
            return RlValue.FromList(list);
        }
        if (simple is "Array" or "array")
        {
            // new Array(a, b, c) — fixed; or new Array(n) with numeric size of nulls
            if (args.Count == 1 && args[0].Kind == RlValueKind.Number)
            {
                var size = Math.Max(0, (int)args[0].AsNumber());
                var items = Enumerable.Repeat(RlValue.Null, size);
                return RlValue.FromList(new RlList(items, isArray: true));
            }
            return RlValue.FromList(new RlList(args, isArray: true));
        }

        if (_classes.TryGetValue(simple, out var type) || _classes.TryGetValue(typeName, out type))
            return Construct(type, args);

        // Aliased imports: `import Maths.Matrix4 as M4` → global Type binding
        if (_globals.TryGet(simple, out var aliased) && aliased.Kind == RlValueKind.Type)
            return Construct((RlClassType)aliased.Raw!, args);
        if (_globals.TryGet(typeName, out aliased) && aliased.Kind == RlValueKind.Type)
            return Construct((RlClassType)aliased.Raw!, args);

        // CLR types from the catalog (e.g. `new SecurityKeypadBindOptions()`)
        if (ClrTypes != null && HostBridge != null &&
            (ClrTypes.TryResolve(simple, out var clr) || ClrTypes.TryResolve(typeName, out clr)) &&
            HostBridge.TryConstruct(clr, args, out var constructed))
            return constructed;

        throw new RlRuntimeException($"Unknown type '{typeName}'");
    }

    bool TryInvokeClrBase(RlObject self, string name, IReadOnlyList<RlValue> args, out RlValue result)
    {
        result = RlValue.Null;
        if (self.Host is not IRlClrBaseHost clrHost || HostBridge == null)
            return false;
        clrHost.EnterClrBaseDispatch();
        try
        {
            return HostBridge.TryInvoke(self.Host, name, args, out result);
        }
        finally
        {
            clrHost.ExitClrBaseDispatch();
        }
    }

    /// <summary>
    /// Per-class construction plan: the instance fields in inheritance order (base first), with literal
    /// initializers evaluated once. Rebuilt when the compiled-code version changes.
    /// </summary>
    sealed class ConstructPlan
    {
        public int Version;
        // Mode 0: fixed value (literal or null) · 1: new empty list · 3: evaluate Init on each construction
        // Slot: index in the instance's field table (-1 when the name is not a declared slot).
        public (string Name, int Mode, RlValue Value, Ast.Expr? Init, int Slot)[] Fields =
            Array.Empty<(string, int, RlValue, Ast.Expr?, int)>();
    }

    ConstructPlan GetConstructPlan(RlClassType type)
    {
        int version = ResonanceLang.Compile.RlCallVersion.Current;
        if (type.ConstructPlanCache is ConstructPlan cached && cached.Version == version)
            return cached;

        var chain = new List<RlClassType>();
        for (var t = type; t != null; t = t.BaseType) chain.Add(t);
        chain.Reverse();

        var slots = type.FieldLayout.Index;
        var fields = new List<(string Name, int Mode, RlValue Value, Ast.Expr? Init, int Slot)>();
        foreach (var t in chain)
        {
            foreach (var field in t.Fields)
            {
                if (field.IsStatic) continue;
                int slot = slots.TryGetValue(field.Name, out int s) ? s : -1;
                if (field.Initializer is Ast.NumberExpr or Ast.StringExpr or Ast.BoolExpr or Ast.NullExpr)
                    fields.Add((field.Name, 0, Eval(field.Initializer), null, slot));
                else if (field.Initializer != null)
                    fields.Add((field.Name, 3, RlValue.Null, field.Initializer, slot));
                else if (field.GpuAccess != Ast.RlGpuBufferAccess.None ||
                         string.Equals(field.TypeName, "List", StringComparison.Ordinal))
                    fields.Add((field.Name, 1, RlValue.Null, null, slot));
                else
                    fields.Add((field.Name, 0, RlValue.Null, null, slot));
            }
        }

        var plan = new ConstructPlan { Version = version, Fields = fields.ToArray() };
        type.ConstructPlanCache = plan;
        return plan;
    }

    RlValue ConstructInternal(RlClassType type, IReadOnlyList<RlValue> args)
    {
        var obj = new RlObject(type);
        // Numeric structs live in an emitted value type; field initializers below write into it.
        if (type.Decl.IsStruct && RlStructLayout.TryEmit(type, out var layout))
        {
            obj.PayloadInfo = layout;
            obj.Payload = layout.NewBox();
        }
        // init fields along inheritance chain (base first), from the cached plan
        foreach (var f in GetConstructPlan(type).Fields)
        {
            RlValue init = f.Mode switch
            {
                0 => f.Value,
                1 => RlValue.FromList(new RlList()),
                _ => Eval(f.Init!),
            };
            if (obj.Payload == null && f.Slot >= 0)
                obj.Fields.SetSlot(f.Slot, init);
            else
                obj.SetField(f.Name, init);
        }

        // Maths Vec2/3/4: `new Vec3(20, 30, 40)` fills x/y/z (host bridge converts to OpenTK only at C# boundary)
        if (args.Count > 0)
            TryApplyMathsVecConstructor(obj, args);

        return RlValue.FromObject(obj);
    }

    static void TryApplyMathsVecConstructor(RlObject obj, IReadOnlyList<RlValue> args)
    {
        // x/y/z by declared slot when the class has them (no name lookup per component).
        var slots = obj.Type.XyzSlots;
        bool bySlot = obj.Payload == null;
        switch (obj.Type.Name)
        {
            case "Vec2" when args.Count >= 2:
                SetVecComponent(obj, bySlot, slots, 0, "x", AsNumberValue(args[0]));
                SetVecComponent(obj, bySlot, slots, 1, "y", AsNumberValue(args[1]));
                break;
            case "Vec3" when args.Count >= 3:
                SetVecComponent(obj, bySlot, slots, 0, "x", AsNumberValue(args[0]));
                SetVecComponent(obj, bySlot, slots, 1, "y", AsNumberValue(args[1]));
                SetVecComponent(obj, bySlot, slots, 2, "z", AsNumberValue(args[2]));
                break;
            case "Vec4" when args.Count >= 4:
                obj.SetField("x", AsNumberValue(args[0]));
                obj.SetField("y", AsNumberValue(args[1]));
                obj.SetField("z", AsNumberValue(args[2]));
                obj.SetField("w", AsNumberValue(args[3]));
                break;
        }
    }

    static void SetVecComponent(RlObject obj, bool bySlot, int[] slots, int which, string name, RlValue value)
    {
        if (bySlot && slots[which] >= 0)
            obj.Fields.SetSlot(slots[which], value);
        else
            obj.SetField(name, value);
    }

    static RlValue AsNumberValue(RlValue v) =>
        v.Kind == RlValueKind.Number ? v : RlValue.FromNumber(v.AsNumber());

    void Tick()
    {
        // Sample every 8 Exec/Invoke steps — still bounds runaway scripts cheaply.
        if ((++_ops & 7) != 0)
            return;
        if (--_budget <= 0)
            throw new RlRuntimeException("Execution budget exceeded");
    }
}
