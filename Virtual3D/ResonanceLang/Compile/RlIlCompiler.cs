using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using ResonanceLang.Ast;
using ResonanceLang.Runtime;

namespace ResonanceLang.Compile;

/// <summary>
/// Lowers RL method ASTs to CLR delegates via expression trees (no bytecode VM).
/// Static CLR names resolve at emit time; peer/host/base go through <see cref="RlAotOps"/>.
/// </summary>
public sealed class RlIlCompiler
{
    static readonly MethodInfo OpsGetField = Require(typeof(RlAotOps), nameof(RlAotOps.GetField));
    static readonly MethodInfo OpsSetField = Require(typeof(RlAotOps), nameof(RlAotOps.SetField));
    static readonly MethodInfo OpsCopyIfStruct = Require(typeof(RlAotOps), nameof(RlAotOps.CopyIfStruct));
    static readonly MethodInfo OpsShareStruct = Require(typeof(RlAotOps), nameof(RlAotOps.ShareStruct));
    static readonly MethodInfo OpsUnshare = Require(typeof(RlAotOps), nameof(RlAotOps.Unshare));
    static readonly MethodInfo OpsSetMemberCow = Require(typeof(RlAotOps), nameof(RlAotOps.SetMemberCow));
    static readonly MethodInfo OpsGetMember = Require(typeof(RlAotOps), nameof(RlAotOps.GetMember));
    static readonly MethodInfo OpsGetNamedMember = Require(typeof(RlAotOps), nameof(RlAotOps.GetNamedMember));
    static readonly MethodInfo OpsSetMember = Require(typeof(RlAotOps), nameof(RlAotOps.SetMember));
    static readonly MethodInfo OpsGetMemberAt = Require(typeof(RlAotOps), nameof(RlAotOps.GetMemberAt));
    static readonly MethodInfo OpsSetMemberAt = Require(typeof(RlAotOps), nameof(RlAotOps.SetMemberAt));
    static readonly MethodInfo OpsCallPeer = Require(typeof(RlAotOps), nameof(RlAotOps.CallPeer));
    static readonly MethodInfo OpsCallGlobal = Require(typeof(RlAotOps), nameof(RlAotOps.CallGlobal));
    static readonly MethodInfo OpsCallUnqualified = Require(typeof(RlAotOps), nameof(RlAotOps.CallUnqualified));
    static readonly MethodInfo OpsCallHost = Require(typeof(RlAotOps), nameof(RlAotOps.CallHost));
    static readonly MethodInfo OpsCallHostAt = Require(typeof(RlAotOps), nameof(RlAotOps.CallHostAt));
    static readonly MethodInfo OpsCallGlobalAt = Require(typeof(RlAotOps), nameof(RlAotOps.CallGlobalAt));
    static readonly MethodInfo OpsCallUnqualifiedAt = Require(typeof(RlAotOps), nameof(RlAotOps.CallUnqualifiedAt));
    static readonly MethodInfo OpsCallPeerAt = Require(typeof(RlAotOps), nameof(RlAotOps.CallPeerAt));
    static readonly MethodInfo OpsCallClrBase = Require(typeof(RlAotOps), nameof(RlAotOps.CallClrBase));
    static readonly MethodInfo OpsCallStatic = Require(typeof(RlAotOps), nameof(RlAotOps.CallStatic));
    static readonly MethodInfo OpsCallStaticByName = Require(typeof(RlAotOps), nameof(RlAotOps.CallStaticByName));
    static readonly MethodInfo OpsGetStatic = Require(typeof(RlAotOps), nameof(RlAotOps.GetStatic));
    static readonly MethodInfo OpsGetStaticByName = Require(typeof(RlAotOps), nameof(RlAotOps.GetStaticByName));
    static readonly MethodInfo OpsSetStatic = Require(typeof(RlAotOps), nameof(RlAotOps.SetStatic));
    static readonly MethodInfo OpsConstruct = Require(typeof(RlAotOps), nameof(RlAotOps.Construct));
    static readonly MethodInfo OpsConstructAt = Require(typeof(RlAotOps), nameof(RlAotOps.ConstructAt));
    static readonly MethodInfo OpsResolveName = Require(typeof(RlAotOps), nameof(RlAotOps.ResolveName));
    static readonly MethodInfo OpsBinary = Require(typeof(RlAotOps), nameof(RlAotOps.Binary));

    /// <summary>Per-operator entry point with an inline number fast path (see RlAotOps.OpAdd and friends).</summary>
    static MethodInfo? FastBinaryMethod(BinaryOp op) => op switch
    {
        BinaryOp.Add => Require(typeof(RlAotOps), nameof(RlAotOps.OpAdd)),
        BinaryOp.Sub => Require(typeof(RlAotOps), nameof(RlAotOps.OpSub)),
        BinaryOp.Mul => Require(typeof(RlAotOps), nameof(RlAotOps.OpMul)),
        BinaryOp.Div => Require(typeof(RlAotOps), nameof(RlAotOps.OpDiv)),
        BinaryOp.Mod => Require(typeof(RlAotOps), nameof(RlAotOps.OpMod)),
        BinaryOp.Less => Require(typeof(RlAotOps), nameof(RlAotOps.OpLess)),
        BinaryOp.LessEqual => Require(typeof(RlAotOps), nameof(RlAotOps.OpLessEqual)),
        BinaryOp.Greater => Require(typeof(RlAotOps), nameof(RlAotOps.OpGreater)),
        BinaryOp.GreaterEqual => Require(typeof(RlAotOps), nameof(RlAotOps.OpGreaterEqual)),
        _ => null,
    };
    static readonly MethodInfo OpsUnary = Require(typeof(RlAotOps), nameof(RlAotOps.Unary));
    static readonly MethodInfo OpsCallValue = Require(typeof(RlAotOps), nameof(RlAotOps.CallValue));
    static readonly MethodInfo OpsIsTruthy = Require(typeof(RlAotOps), nameof(RlAotOps.IsTruthy));
    static readonly MethodInfo OpsFromNumber = Require(typeof(RlAotOps), nameof(RlAotOps.FromNumber));
    static readonly MethodInfo OpsFromBool = Require(typeof(RlAotOps), nameof(RlAotOps.FromBool));
    static readonly MethodInfo OpsFromString = Require(typeof(RlAotOps), nameof(RlAotOps.FromString));
    static readonly MethodInfo OpsAsNumber = Require(typeof(RlAotOps), nameof(RlAotOps.AsNumber));
    static readonly MethodInfo OpsIndexGet = Require(typeof(RlAotOps), nameof(RlAotOps.IndexGet));
    static readonly MethodInfo OpsIndexSet = Require(typeof(RlAotOps), nameof(RlAotOps.IndexSet));
    static readonly MethodInfo OpsEnumerate = Require(typeof(RlAotOps), nameof(RlAotOps.Enumerate));
    static readonly MethodInfo OpsMatchArm = Require(typeof(RlAotOps), nameof(RlAotOps.MatchArm));
    static readonly MethodInfo OpsMakeThrow = Require(typeof(RlAotOps), nameof(RlAotOps.MakeThrow));
    static readonly MethodInfo OpsCatchMessage = Require(typeof(RlAotOps), nameof(RlAotOps.CatchMessage));
    static readonly MethodInfo OpsRunTry = Require(typeof(RlAotOps), nameof(RlAotOps.RunTry));
    static readonly MethodInfo OpsSetReturn = Require(typeof(RlAotOps), nameof(RlAotOps.SetReturn));
    static readonly MethodInfo OpsExecUiBlock = Require(typeof(RlAotOps), nameof(RlAotOps.ExecUiBlock));
    static readonly MethodInfo RlValueFromClrType = typeof(RlValue).GetMethod(nameof(RlValue.FromClrType))!;
    static readonly MethodInfo RlValueFromObject = typeof(RlValue).GetMethod(nameof(RlValue.FromObject))!;
    static readonly ConstructorInfo TrySlotCtor = typeof(RlAotOps.TryReturnSlot).GetConstructor(Type.EmptyTypes)!;

    readonly IRlClrTypeResolver? _clrTypes;
    readonly IRlHostBridge? _bridge;
    readonly Dictionary<string, Type> _clrCache = new(StringComparer.Ordinal);

    /// <summary>When emitting a try/catch Action body, returns write the slot and goto this label.</summary>
    ParameterExpression? _tryReturnSlot;
    LabelTarget? _tryActionEnd;

    public RlIlCompiler(IRlClrTypeResolver? clrTypes = null, IRlHostBridge? bridge = null)
    {
        _clrTypes = clrTypes;
        _bridge = bridge;
    }

    static MethodInfo Require(Type type, string name) =>
        type.GetMethod(name, BindingFlags.Public | BindingFlags.Static)
        ?? throw new InvalidOperationException($"Missing {type.Name}.{name}");

    /// <summary>Compile all methods on <paramref name="type"/>; replaces <see cref="RlClassType.CompiledMethods"/>.</summary>
    public RlCompileResult CompileClass(RlClassType type)
    {
        var errors = new List<string>();
        // Invalidate every call-site cache: method tables are about to change.
        RlCallVersion.Bump();
        type.CompiledMethods.Clear();
        type.AotBridge = _bridge;

        foreach (var (name, overloads) in type.Methods)
        {
            foreach (var decl in overloads)
            {
                // GProcess is dispatched by RlGpuRuntime (built-in `index` + Vulkan/CPU).
                // Never lower it to a plain CLR delegate — CallPeer would skip GPU path.
                if (type.IsGpu && string.Equals(decl.Name, "Process", StringComparison.Ordinal))
                    continue;

                try
                {
                    var compiled = CompileMethod(type, decl);
                    type.CompiledMethods[(decl.Name, decl.Parameters.Count)] = compiled;
                    RlCallVersion.Bump();
                }
                catch (Exception ex)
                {
                    errors.Add($"{type.Name}.{decl.Name}/{decl.Parameters.Count}: {ex.Message}");
                }
            }
        }

        return new RlCompileResult(errors.Count == 0, errors);
    }

    // Static types for the method being compiled (stage 1 analysis). Null outside CompileMethod,
    // which disables the typed path so the dynamic emitter is used everywhere else.
    RlTypeInference? _types;

    static readonly MethodInfo RlValueAsNumber = typeof(RlValue).GetMethod(nameof(RlValue.AsNumber), Type.EmptyTypes)!;
    static readonly MethodInfo RlValueAsObject = typeof(RlValue).GetMethod(nameof(RlValue.AsObject), Type.EmptyTypes)!;
    static readonly MethodInfo FieldGetSlot = typeof(RlFieldTable).GetMethod(nameof(RlFieldTable.GetSlot))!;
    static readonly MethodInfo FieldSetSlot = typeof(RlFieldTable).GetMethod(nameof(RlFieldTable.SetSlot))!;

    // Owner class and self parameter of the method being compiled (null outside CompileMethod).
    RlClassType? _compileOwner;
    ParameterExpression? _compileSelf;
    RlFieldLayout? _compileLayout;

    /// <summary>
    /// Slot of a numeric field on <c>self</c> of an ordinary (non-struct) class. The slot index is fixed
    /// per class (base fields first), so it is valid for every instance the method can run on.
    /// </summary>
    bool TrySelfNumberSlot(string name, out int slot)
    {
        slot = -1;
        var owner = _compileOwner;
        if (owner == null || _compileSelf == null || owner.Decl.IsStruct)
            return false;
        if (_compileLayout == null || !_compileLayout.Index.TryGetValue(name, out slot))
            return false;
        // The most-derived declaration of the name decides its type.
        for (var t = owner; t != null; t = t.BaseType)
        {
            foreach (var f in t.Fields)
            {
                if (f.IsStatic || f.Name != name)
                    continue;
                return f.TypeName is "float" or "double" or "int";
            }
        }
        return false;
    }

    /// <summary>
    /// Test that <c>self</c> was built with the layout this method was compiled against. A class whose
    /// fields changed later, or an object from another layout, takes the name-based path instead.
    /// </summary>
    Expression SelfLayoutMatches()
    {
        var fields = Expression.Property(_compileSelf!, nameof(RlObject.Fields));
        return Expression.ReferenceEqual(
            Expression.Property(fields, nameof(RlFieldTable.Layout)),
            Expression.Constant(_compileLayout, typeof(RlFieldLayout)));
    }

    /// <summary>Slot of any declared instance field of self (numeric or not), for bare-name reads and writes.</summary>
    bool TrySelfFieldSlot(string name, out int slot)
    {
        slot = -1;
        if (_compileOwner == null || _compileSelf == null || _compileLayout == null || _compileOwner.Decl.IsStruct)
            return false;
        return _compileLayout.Index.TryGetValue(name, out slot);
    }

    Expression SelfSlotRead(int slot, string name)
    {
        var fast = Expression.Call(
            Expression.Call(Expression.Property(_compileSelf!, nameof(RlObject.Fields)), FieldGetSlot, Expression.Constant(slot)),
            RlValueAsNumber);
        var slow = Expression.Call(
            Expression.Call(OpsGetField, _compileSelf!, Expression.Constant(name)),
            RlValueAsNumber);
        return Expression.Condition(SelfLayoutMatches(), fast, slow);
    }

    static RlClassType? ResolveClassForTyping(string name) =>
        RlAotServices.Interpreter != null && RlAotServices.Interpreter.TryGetClass(name, out var cls) ? cls : null;

    /// <summary>
    /// True when <paramref name="field"/> of an emitted struct can be read directly as a number.
    /// Only float, double and int fields qualify; bool fields stay on the dynamic path.
    /// </summary>
    static bool TryStructNumberField(RlClassType cls, string name, out RlStructInfo layout, out FieldInfo field)
    {
        field = null!;
        layout = null!;
        if (!RlStructLayout.TryEmit(cls, out layout))
            return false;
        var fi = layout.GetFieldInfo(name);
        if (fi == null || !(fi.FieldType == typeof(float) || fi.FieldType == typeof(double) || fi.FieldType == typeof(int)))
            return false;
        field = fi;
        return true;
    }

    /// <summary>
    /// Typed double expression for a numeric subtree whose every leaf is a proven number: a number
    /// literal, a local the analysis typed as Number, or arithmetic/negation over those. Returns null
    /// when any leaf is not provably numeric, so the caller falls back to the dynamic path.
    /// </summary>
    Expression? TryEmitNumber(Expr e, Dictionary<string, ParameterExpression> locals)
    {
        switch (e)
        {
            case NumberExpr n:
            {
                var d = n.CachedNumber ?? double.Parse(n.Literal, CultureInfo.InvariantCulture);
                n.CachedNumber = d;
                return Expression.Constant(d);
            }
            case GroupedExpr g:
                return TryEmitNumber(g.Inner, locals);
            case MemberExpr sm when sm.Target is SelfExpr && _types != null && TrySelfNumberSlot(sm.Name, out var selfSlot):
                return SelfSlotRead(selfSlot, sm.Name);
            case NameExpr name when locals.TryGetValue(name.Name, out var local)
                                    && _types != null
                                    && _types.TypeOf(e).Kind == RlStaticKind.Number:
                return Expression.Call(local, RlValueAsNumber);
            case MemberExpr m when m.Target is NameExpr tn
                                    && _types != null
                                    && locals.TryGetValue(tn.Name, out var holder)
                                    && _types.TypeOf(m.Target) is { Kind: RlStaticKind.Object, Class: not null } recv
                                    && TryStructNumberField(recv.Class!, m.Name, out var layout, out var field):
            {
                // Direct read of a numeric field of an emitted struct: unbox the payload and load the field.
                // The payload always exists for a value typed as an emitted struct (see ConstructInternal).
                var payload = Expression.Property(Expression.Call(holder, RlValueAsObject), nameof(RlObject.Payload));
                return Expression.Convert(
                    Expression.Field(Expression.Unbox(payload, layout.ClrType), field),
                    typeof(double));
            }
            case NameExpr fname when !locals.ContainsKey(fname.Name) && _types != null
                                     && TrySelfNumberSlot(fname.Name, out var fieldSlot):
                // Bare name of a numeric field of self: typed slot read.
                return SelfSlotRead(fieldSlot, fname.Name);
            case UnaryExpr u when u.Op == UnaryOp.Minus:
            {
                var inner = TryEmitNumber(u.Operand, locals);
                return inner == null ? null : Expression.Negate(inner);
            }
            case UnaryExpr u when u.Op == UnaryOp.Plus:
                return TryEmitNumber(u.Operand, locals);
            case BinaryExpr b when b.Op is BinaryOp.Add or BinaryOp.Sub or BinaryOp.Mul or BinaryOp.Div or BinaryOp.Mod:
            {
                var l = TryEmitNumber(b.Left, locals);
                if (l == null) return null;
                var r = TryEmitNumber(b.Right, locals);
                if (r == null) return null;
                return ArithmeticNode(b.Op, l, r);
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// Typed form of a binary expression whose operands are both proven numbers. Arithmetic returns
    /// an RlValue number, comparisons an RlValue bool. Returns null for anything else.
    /// </summary>
    /// <summary>Turns the typed path off so the dynamic emitter can be measured against it (benchmarks).</summary>
    public static bool TypedPathEnabled = true;

    /// <summary>Number of binary expressions emitted through the typed path (diagnostics).</summary>
    public static int TypedEmitCount;

    Expression? TryEmitTypedBinary(BinaryExpr b, Dictionary<string, ParameterExpression> locals)
    {
        if (!TypedPathEnabled || _types == null || b.Op is BinaryOp.And or BinaryOp.Or)
            return null;
        var l = TryEmitNumber(b.Left, locals);
        if (l == null) return null;
        var r = TryEmitNumber(b.Right, locals);
        if (r == null) return null;
        TypedEmitCount++;

        switch (b.Op)
        {
            case BinaryOp.Add:
            case BinaryOp.Sub:
            case BinaryOp.Mul:
            case BinaryOp.Div:
            case BinaryOp.Mod:
                return Expression.Call(OpsFromNumber, ArithmeticNode(b.Op, l, r));
            case BinaryOp.Less:
                return Expression.Call(OpsFromBool, Expression.LessThan(l, r));
            case BinaryOp.LessEqual:
                return Expression.Call(OpsFromBool, Expression.LessThanOrEqual(l, r));
            case BinaryOp.Greater:
                return Expression.Call(OpsFromBool, Expression.GreaterThan(l, r));
            case BinaryOp.GreaterEqual:
                return Expression.Call(OpsFromBool, Expression.GreaterThanOrEqual(l, r));
            case BinaryOp.Equal:
                return Expression.Call(OpsFromBool, Expression.Equal(l, r));
            case BinaryOp.NotEqual:
                return Expression.Call(OpsFromBool, Expression.NotEqual(l, r));
            default:
                return null;
        }
    }

    static Expression ArithmeticNode(BinaryOp op, Expression l, Expression r) => op switch
    {
        BinaryOp.Add => Expression.Add(l, r),
        BinaryOp.Sub => Expression.Subtract(l, r),
        BinaryOp.Mul => Expression.Multiply(l, r),
        BinaryOp.Div => Expression.Divide(l, r),
        _ => Expression.Modulo(l, r),
    };

    /// <summary>
    /// Builds the body of a method. <paramref name="argAt"/> gives the expression for each parameter's value:
    /// an element of the argument array, or a direct lambda parameter.
    /// </summary>
    Expression BuildBody(RlClassType? owner, FuncDecl decl, ParameterExpression selfParam, Func<int, Expression> argAt)
    {
        var locals = new Dictionary<string, ParameterExpression>(StringComparer.Ordinal);
        var returnLabel = Expression.Label(typeof(RlValue), "ret");
        var vars = new List<ParameterExpression>();
        var bodyExprs = new List<Expression>();

        for (int i = 0; i < decl.Parameters.Count; i++)
        {
            var p = decl.Parameters[i];
            var local = Expression.Variable(typeof(RlValue), p.Name);
            locals[p.Name] = local;
            vars.Add(local);
            // Struct arguments are copied on entry: the callee's writes must not reach the caller's value.
            // Only objects can be structs, so scalar arguments skip the call entirely.
            var source = argAt(i);
            if (!RlParamWrites.NeedsCopy(p.Name, decl))
            {
                // Read-only in this body and nothing it calls can reach the caller's value: no copy needed.
                bodyExprs.Add(Expression.Assign(local, source));
            }
            else if (source is ParameterExpression)
            {
                // Plain argument parameter: no temporary needed.
                bodyExprs.Add(Expression.Assign(local, Expression.Condition(
                    Expression.Equal(Expression.Property(source, nameof(RlValue.Kind)),
                        Expression.Constant(RlValueKind.Object)),
                    Expression.Call(OpsCopyIfStruct, source),
                    source)));
            }
            else
            {
                var argValue = Expression.Variable(typeof(RlValue), "arg" + i + "v");
                vars.Add(argValue);
                bodyExprs.Add(Expression.Block(
                    Expression.Assign(argValue, source),
                    Expression.Assign(local, Expression.Condition(
                        Expression.Equal(Expression.Property(argValue, nameof(RlValue.Kind)),
                            Expression.Constant(RlValueKind.Object)),
                        Expression.Call(OpsCopyIfStruct, argValue),
                        argValue))));
            }
        }

        var prevTypes = _types;
        var prevOwner = _compileOwner;
        var prevSelf = _compileSelf;
        var prevLayout = _compileLayout;
        _types = RlTypeInference.Analyze(owner, decl, ResolveClassForTyping);
        _compileOwner = owner;
        _compileSelf = selfParam;
        _compileLayout = owner?.FieldLayout;
        try
        {
            EmitBlock(decl.Body, selfParam, locals, vars, returnLabel, bodyExprs, owner);
        }
        finally
        {
            _types = prevTypes;
            _compileOwner = prevOwner;
            _compileSelf = prevSelf;
            _compileLayout = prevLayout;
        }

        // Implicit return null
        bodyExprs.Add(Expression.Label(returnLabel, Expression.Constant(RlValue.Null)));
        return Expression.Block(typeof(RlValue), vars, bodyExprs);
    }

    /// <summary>Direct entry for a method with exactly <paramref name="arity"/> parameters (1 or 2): no argument array.</summary>
    public Delegate CompileDirect(RlClassType owner, FuncDecl decl, int arity)
    {
        if (decl.Parameters.Count != arity)
            throw new ArgumentException($"'{decl.Name}' has {decl.Parameters.Count} parameters, not {arity}");
        var selfParam = Expression.Parameter(typeof(RlObject), "self");
        var argParams = new List<ParameterExpression>();
        for (int i = 0; i < arity; i++)
            argParams.Add(Expression.Parameter(typeof(RlValue), "arg" + i));
        var body = BuildBody(owner, decl, selfParam, i => argParams[i]);
        var parameters = new List<ParameterExpression> { selfParam };
        parameters.AddRange(argParams);
        return Expression.Lambda(body, parameters).Compile();
    }

    public RlCompiledMethod CompileMethod(RlClassType owner, FuncDecl decl)
    {
        var selfParam = Expression.Parameter(typeof(RlObject), "self");
        var argsParam = Expression.Parameter(typeof(RlValue[]), "args");
        var body = BuildBody(owner, decl, selfParam, i => Expression.ArrayIndex(argsParam, Expression.Constant(i)));
        var lambda = Expression.Lambda<Func<RlObject, RlValue[], RlValue>>(body, selfParam, argsParam);
        var fn = lambda.Compile();

        Delegate typed = fn;
        // Fast typed wrappers for common host signatures
        if (decl.Parameters.Count == 1 &&
            (decl.Name is "Update" or "OnUpdate" or "UpdateWeaponAim" or "UpdateWeaponFire"
                or "UpdateCarryAndHighlight" or "UpdateCarriedItem"))
        {
            Action<RlObject, float> fast = (self, dt) =>
                fn(self, new[] { RlValue.FromNumber(dt) });
            typed = fast;
        }
        else if (decl.Parameters.Count == 0 &&
                 decl.Name is "Stop" or "OnStop" or "OnInit" or "SnapAimToHip" or "OnPlay")
        {
            Action<RlObject> fast = self => fn(self, Array.Empty<RlValue>());
            typed = fast;
        }
        else if (decl.Parameters.Count == 0 && decl.Name == "GetTargetMoveSpeed")
        {
            Func<RlObject, float> fast = self => (float)fn(self, Array.Empty<RlValue>()).AsNumber();
            typed = fast;
        }

        var compiled = new RlCompiledMethod(decl.Name, decl.Parameters.Count, typed, fn);
        if (decl.Parameters.Count is 1 or 2)
            compiled.SetDirectFactory(arity => CompileDirect(owner, decl, arity));
        return compiled;
    }

    void EmitBlock(
        IReadOnlyList<Stmt> stmts,
        ParameterExpression self,
        Dictionary<string, ParameterExpression> locals,
        List<ParameterExpression> vars,
        LabelTarget returnLabel,
        List<Expression> into,
        RlClassType owner)
    {
        foreach (var stmt in stmts)
            into.Add(EmitStmt(stmt, self, locals, vars, returnLabel, owner));
    }

    Expression EmitStmt(
        Stmt stmt,
        ParameterExpression self,
        Dictionary<string, ParameterExpression> locals,
        List<ParameterExpression> vars,
        LabelTarget returnLabel,
        RlClassType owner)
    {
        switch (stmt)
        {
            case ExpressionStmt e:
                // Statement context — discard value (void block).
                return Expression.Block(EmitExpr(e.Expression, self, locals, owner), Expression.Empty());
            case BindingStmt b:
            {
                if (!locals.TryGetValue(b.Name, out var local))
                {
                    local = Expression.Variable(typeof(RlValue), b.Name);
                    locals[b.Name] = local;
                    vars.Add(local);
                }
                var init = b.Initializer != null
                    ? EmitExpr(b.Initializer, self, locals, owner)
                    : Expression.Constant(RlValue.Null);
                // Struct values: a local taking another local's struct shares it (copy-on-write); a fresh value is
                // taken as is; anything else is copied.
                var bound = b.Initializer is NameExpr bsrc && locals.ContainsKey(bsrc.Name) ? Expression.Call(OpsShareStruct, init)
                    : b.Initializer is NewExpr ? init
                    : Expression.Call(OpsCopyIfStruct, init);
                return Expression.Block(Expression.Assign(local, bound), Expression.Empty());
            }
            case ReturnStmt r:
            {
                var val = r.Value != null
                    ? EmitExpr(r.Value, self, locals, owner)
                    : Expression.Constant(RlValue.Null);
                if (_tryReturnSlot != null && _tryActionEnd != null)
                {
                    return Expression.Block(
                        Expression.Call(OpsSetReturn, _tryReturnSlot, val),
                        Expression.Return(_tryActionEnd));
                }
                return Expression.Return(returnLabel, val);
            }
            case IfStmt i:
            {
                var parts = new List<(Expression cond, List<Expression> body)>();
                var thenBody = new List<Expression>();
                EmitBlock(i.ThenBody, self, locals, vars, returnLabel, thenBody, owner);
                if (thenBody.Count == 0) thenBody.Add(Expression.Empty());
                Expression thenBlock = Expression.Block(thenBody);

                Expression elseExpr = Expression.Empty();
                if (i.ElseBody != null && i.ElseBody.Count > 0)
                {
                    var elseList = new List<Expression>();
                    EmitBlock(i.ElseBody, self, locals, vars, returnLabel, elseList, owner);
                    elseExpr = Expression.Block(elseList);
                }

                for (int ei = i.Elifs.Count - 1; ei >= 0; ei--)
                {
                    var (cond, body) = i.Elifs[ei];
                    var elifList = new List<Expression>();
                    EmitBlock(body, self, locals, vars, returnLabel, elifList, owner);
                    if (elifList.Count == 0) elifList.Add(Expression.Empty());
                    var elifBlock = Expression.Block(elifList);
                    var c = Expression.Call(OpsIsTruthy, EmitExpr(cond, self, locals, owner));
                    elseExpr = Expression.IfThenElse(c, elifBlock, elseExpr);
                }

                var ifCond = Expression.Call(OpsIsTruthy, EmitExpr(i.Condition, self, locals, owner));
                return Expression.IfThenElse(ifCond, thenBlock, elseExpr);
            }
            case ForeachStmt fe:
                return EmitForeach(fe, self, locals, vars, returnLabel, owner);
            case WhileStmt w:
                return EmitWhile(w, self, locals, vars, returnLabel, owner);
            case MatchStmt m:
                return EmitMatch(m, self, locals, vars, returnLabel, owner);
            case TryStmt t:
                return EmitTry(t, self, locals, vars, returnLabel, owner);
            case ThrowStmt th:
                return Expression.Throw(
                    Expression.Call(OpsMakeThrow, EmitExpr(th.Value, self, locals, owner)));
            case UiBlockStmt ui:
                // Hold the AST; runtime evaluates props via Interpreter + UiHost (EditorWindow).
                return Expression.Call(OpsExecUiBlock, self, Expression.Constant(ui));
            default:
                throw new NotSupportedException($"{stmt.GetType().Name} is not AOT-lowered yet");
        }
    }

    Expression EmitForeach(
        ForeachStmt fe,
        ParameterExpression self,
        Dictionary<string, ParameterExpression> locals,
        List<ParameterExpression> vars,
        LabelTarget returnLabel,
        RlClassType owner)
    {
        var items = Expression.Variable(typeof(RlValue[]), "feItems");
        var idx = Expression.Variable(typeof(int), "feIdx");
        vars.Add(items);
        vars.Add(idx);

        if (!locals.TryGetValue(fe.ItemName, out var itemLocal))
        {
            itemLocal = Expression.Variable(typeof(RlValue), fe.ItemName);
            locals[fe.ItemName] = itemLocal;
            vars.Add(itemLocal);
        }

        var bodyList = new List<Expression>();
        EmitBlock(fe.Body, self, locals, vars, returnLabel, bodyList, owner);
        if (bodyList.Count == 0) bodyList.Add(Expression.Empty());

        var breakLabel = Expression.Label("feBreak");
        var loopBody = Expression.Block(
            Expression.IfThen(
                Expression.GreaterThanOrEqual(idx, Expression.ArrayLength(items)),
                Expression.Break(breakLabel)),
            Expression.Assign(itemLocal, Expression.ArrayIndex(items, idx)),
            Expression.Block(bodyList),
            Expression.PostIncrementAssign(idx));

        return Expression.Block(
            Expression.Assign(items, Expression.Call(OpsEnumerate, EmitExpr(fe.Collection, self, locals, owner))),
            Expression.Assign(idx, Expression.Constant(0)),
            Expression.Loop(loopBody, breakLabel));
    }

    Expression EmitWhile(
        WhileStmt w,
        ParameterExpression self,
        Dictionary<string, ParameterExpression> locals,
        List<ParameterExpression> vars,
        LabelTarget returnLabel,
        RlClassType owner)
    {
        var bodyList = new List<Expression>();
        EmitBlock(w.Body, self, locals, vars, returnLabel, bodyList, owner);
        if (bodyList.Count == 0) bodyList.Add(Expression.Empty());

        var breakLabel = Expression.Label("whileBreak");
        var cond = Expression.Call(OpsIsTruthy, EmitExpr(w.Condition, self, locals, owner));
        var loopBody = Expression.Block(
            Expression.IfThen(Expression.Not(cond), Expression.Break(breakLabel)),
            Expression.Block(bodyList));
        return Expression.Loop(loopBody, breakLabel);
    }

    Expression EmitMatch(
        MatchStmt m,
        ParameterExpression self,
        Dictionary<string, ParameterExpression> locals,
        List<ParameterExpression> vars,
        LabelTarget returnLabel,
        RlClassType owner)
    {
        var valueLocal = Expression.Variable(typeof(RlValue), "matchVal");
        vars.Add(valueLocal);
        Expression elseExpr = Expression.Empty();
        if (m.ElseBody != null && m.ElseBody.Count > 0)
        {
            var elseList = new List<Expression>();
            EmitBlock(m.ElseBody, self, locals, vars, returnLabel, elseList, owner);
            elseExpr = Expression.Block(elseList);
        }

        Expression chain = elseExpr;
        for (int ai = m.Arms.Count - 1; ai >= 0; ai--)
        {
            var arm = m.Arms[ai];
            var armBody = new List<Expression>();
            if (arm.BindName != null)
            {
                if (!locals.TryGetValue(arm.BindName, out var bindLocal))
                {
                    bindLocal = Expression.Variable(typeof(RlValue), arm.BindName);
                    locals[arm.BindName] = bindLocal;
                    vars.Add(bindLocal);
                }
                armBody.Add(Expression.Assign(bindLocal, valueLocal));
            }
            EmitBlock(arm.Body, self, locals, vars, returnLabel, armBody, owner);
            if (armBody.Count == 0) armBody.Add(Expression.Empty());

            Expression cond = Expression.Call(
                OpsMatchArm, valueLocal, Expression.Constant(arm.TypeName, typeof(string)));
            if (arm.Guard != null)
            {
                cond = Expression.AndAlso(
                    cond,
                    Expression.Call(OpsIsTruthy, EmitExpr(arm.Guard, self, locals, owner)));
            }

            chain = Expression.IfThenElse(cond, Expression.Block(armBody), chain);
        }

        return Expression.Block(
            Expression.Assign(valueLocal, EmitExpr(m.Expression, self, locals, owner)),
            chain);
    }

    Expression EmitTry(
        TryStmt t,
        ParameterExpression self,
        Dictionary<string, ParameterExpression> locals,
        List<ParameterExpression> vars,
        LabelTarget returnLabel,
        RlClassType owner)
    {
        // Nested Actions + TryReturnSlot: cannot Expression.Return out of a TryCatch tree.
        var slot = Expression.Variable(typeof(RlAotOps.TryReturnSlot), "trySlot");
        vars.Add(slot);

        Expression bodyLambda = EmitTryAction(t.Body, self, locals, slot, owner);

        Expression catchLambda;
        if (t.CatchBody != null)
        {
            var exParam = Expression.Parameter(typeof(Exception), "ex");
            var catchLocals = new Dictionary<string, ParameterExpression>(locals, StringComparer.Ordinal);
            var catchList = new List<Expression>();
            var catchVars = new List<ParameterExpression>();
            if (t.CatchName != null)
            {
                var catchLocal = Expression.Variable(typeof(RlValue), t.CatchName);
                catchLocals[t.CatchName] = catchLocal;
                catchVars.Add(catchLocal);
                catchList.Add(Expression.Assign(catchLocal, Expression.Call(OpsCatchMessage, exParam)));
            }
            catchList.AddRange(EmitTryActionBody(t.CatchBody, self, catchLocals, catchVars, slot, owner));
            catchLambda = Expression.Lambda<Action<Exception>>(
                Expression.Block(catchVars, catchList), exParam);
        }
        else
        {
            catchLambda = Expression.Constant(null, typeof(Action<Exception>));
        }

        Expression finallyLambda;
        if (t.FinallyBody != null)
        {
            var finLocals = new Dictionary<string, ParameterExpression>(locals, StringComparer.Ordinal);
            var finVars = new List<ParameterExpression>();
            var finList = EmitTryActionBody(t.FinallyBody, self, finLocals, finVars, slot: null, owner);
            if (finList.Count == 0) finList.Add(Expression.Empty());
            finallyLambda = Expression.Lambda<Action>(Expression.Block(finVars, finList));
        }
        else
        {
            finallyLambda = Expression.Constant(null, typeof(Action));
        }

        // If we are already inside a try-action lambda (void Action), bubble the return
        // through the outer TryReturnSlot — do not Expression.Return to a typed label
        // that was never emitted (unusedRet) or that would exit a void lambda.
        Expression onInnerReturn =
            _tryReturnSlot != null && _tryActionEnd != null
                ? Expression.Block(
                    Expression.Call(
                        OpsSetReturn,
                        _tryReturnSlot,
                        Expression.Field(slot, nameof(RlAotOps.TryReturnSlot.Value))),
                    Expression.Return(_tryActionEnd))
                : Expression.Return(
                    returnLabel,
                    Expression.Field(slot, nameof(RlAotOps.TryReturnSlot.Value)));

        return Expression.Block(
            Expression.Assign(slot, Expression.New(TrySlotCtor)),
            Expression.Call(OpsRunTry, bodyLambda, catchLambda, finallyLambda, slot),
            Expression.IfThen(
                Expression.Field(slot, nameof(RlAotOps.TryReturnSlot.HasReturn)),
                onInnerReturn));
    }

    Expression EmitTryAction(
        IReadOnlyList<Stmt> body,
        ParameterExpression self,
        Dictionary<string, ParameterExpression> outerLocals,
        ParameterExpression slot,
        RlClassType owner)
    {
        var nestedLocals = new Dictionary<string, ParameterExpression>(outerLocals, StringComparer.Ordinal);
        var nestedVars = new List<ParameterExpression>();
        var list = EmitTryActionBody(body, self, nestedLocals, nestedVars, slot, owner);
        if (list.Count == 0) list.Add(Expression.Empty());
        return Expression.Lambda<Action>(Expression.Block(nestedVars, list));
    }

    List<Expression> EmitTryActionBody(
        IReadOnlyList<Stmt> body,
        ParameterExpression self,
        Dictionary<string, ParameterExpression> locals,
        List<ParameterExpression> vars,
        ParameterExpression? slot,
        RlClassType owner)
    {
        var end = Expression.Label("tryActionEnd");
        var prevSlot = _tryReturnSlot;
        var prevEnd = _tryActionEnd;
        _tryReturnSlot = slot;
        _tryActionEnd = end;
        try
        {
            var list = new List<Expression>();
            // Void try-action: returns use slot + tryActionEnd (see ReturnStmt / EmitTry).
            // Placeholder label must not be jumped to — nested tries bubble via the slot.
            var deadRet = Expression.Label(typeof(RlValue), "tryActionDeadRet");
            EmitBlock(body, self, locals, vars, deadRet, list, owner);
            list.Add(Expression.Label(end));
            return list;
        }
        finally
        {
            _tryReturnSlot = prevSlot;
            _tryActionEnd = prevEnd;
        }
    }

    Expression EmitExpr(
        Expr expr,
        ParameterExpression self,
        Dictionary<string, ParameterExpression> locals,
        RlClassType owner)
    {
        switch (expr)
        {
            case NumberExpr n:
            {
                var d = n.CachedNumber ?? double.Parse(n.Literal, CultureInfo.InvariantCulture);
                n.CachedNumber = d;
                return Expression.Call(OpsFromNumber, Expression.Constant(d));
            }
            case StringExpr s:
                return Expression.Call(OpsFromString, Expression.Constant(s.Value));
            case BoolExpr b:
                return Expression.Call(OpsFromBool, Expression.Constant(b.Value));
            case NullExpr:
                return Expression.Constant(RlValue.Null);
            case SelfExpr:
                return Expression.Call(RlValueFromObject, self);
            case NameExpr name:
            {
                if (locals.TryGetValue(name.Name, out var local))
                    return local;
                // Declared field of self: read the slot directly when the layout matches and the field is set.
                // Otherwise (null, other layout, or not a field) use the runtime resolver, as before.
                if (ReferenceEquals(self, _compileSelf) && TrySelfFieldSlot(name.Name, out int fieldSlot))
                {
                    var fv = Expression.Variable(typeof(RlValue), "fld");
                    var read = Expression.Call(Expression.Property(self, nameof(RlObject.Fields)), FieldGetSlot, Expression.Constant(fieldSlot));
                    var isSet = Expression.NotEqual(Expression.Property(fv, nameof(RlValue.Kind)), Expression.Constant(RlValueKind.Null));
                    return Expression.Block(
                        new[] { fv },
                        Expression.Assign(fv, read),
                        Expression.Condition(
                            Expression.AndAlso(SelfLayoutMatches(), isSet),
                            fv,
                            Expression.Call(OpsResolveName, self, Expression.Constant(name.Name))));
                }
                // Unqualified call name or global — resolve at runtime (CLR cache / field / host)
                return Expression.Call(OpsResolveName, self, Expression.Constant(name.Name));
            }
            case UnaryExpr u:
            {
                var op = u.Op switch
                {
                    UnaryOp.Minus => "-",
                    UnaryOp.Not => "not",
                    UnaryOp.Plus => "+",
                    _ => "?"
                };
                return Expression.Call(OpsUnary, Expression.Constant(op), EmitExpr(u.Operand, self, locals, owner));
            }
            case BinaryExpr b:
            {
                var typedBinary = TryEmitTypedBinary(b, locals);
                if (typedBinary != null)
                    return typedBinary;
                var op = BinOp(b.Op);
                // Short-circuit and/or
                if (b.Op == BinaryOp.And)
                {
                    var l = EmitExpr(b.Left, self, locals, owner);
                    var r = EmitExpr(b.Right, self, locals, owner);
                    var lv = Expression.Variable(typeof(RlValue), "andL");
                    return Expression.Block(
                        new[] { lv },
                        Expression.Assign(lv, l),
                        Expression.Condition(
                            Expression.Call(OpsIsTruthy, lv),
                            r,
                            lv));
                }
                if (b.Op == BinaryOp.Or)
                {
                    var l = EmitExpr(b.Left, self, locals, owner);
                    var r = EmitExpr(b.Right, self, locals, owner);
                    var lv = Expression.Variable(typeof(RlValue), "orL");
                    return Expression.Block(
                        new[] { lv },
                        Expression.Assign(lv, l),
                        Expression.Condition(
                            Expression.Call(OpsIsTruthy, lv),
                            lv,
                            r));
                }
                var fast = FastBinaryMethod(b.Op);
                if (fast != null)
                    return Expression.Call(fast,
                        EmitExpr(b.Left, self, locals, owner),
                        EmitExpr(b.Right, self, locals, owner));
                return Expression.Call(OpsBinary, Expression.Constant(op),
                    EmitExpr(b.Left, self, locals, owner),
                    EmitExpr(b.Right, self, locals, owner));
            }
            case MemberExpr m:
            {
                if (m.Target is BaseExpr)
                    throw new RlRuntimeException("'base.member' without call is unsupported in AOT");
                if (m.Target is SelfExpr)
                    return Expression.Call(OpsGetField, self, Expression.Constant(m.Name));
                // Local.Member → GetMember; bare Name.Member → GetNamedMember (CLR type or instance field)
                if (m.Target is NameExpr named)
                {
                    if (locals.TryGetValue(named.Name, out var local))
                        return Expression.Call(OpsGetMemberAt, local, Expression.Constant(new RlHostCallSite(m.Name, 0)));
                    return Expression.Call(OpsGetNamedMember, self, Expression.Constant(named.Name), Expression.Constant(m.Name));
                }
                return Expression.Call(OpsGetMemberAt, EmitExpr(m.Target, self, locals, owner), Expression.Constant(new RlHostCallSite(m.Name, 0)));
            }
            case AssignExpr a:
                return EmitAssign(a, self, locals, owner);
            case CallExpr c:
                return EmitCall(c, self, locals, owner);
            case NewExpr n:
            {
                var args = EmitArgsArray(n.Args, self, locals, owner);
                return Expression.Call(OpsConstructAt, Expression.Constant(new RlHostCallSite(n.TypeName, n.Args.Count)), args);
            }
            case GroupedExpr g:
                return EmitExpr(g.Inner, self, locals, owner);
            case ListLiteralExpr lit:
            {
                var args = EmitArgsArray(lit.Elements, self, locals, owner);
                return Expression.Call(OpsConstruct, Expression.Constant(lit.IsArray ? "Array" : "List"), args);
            }
            case IndexExpr ix:
                return Expression.Call(
                    OpsIndexGet,
                    EmitExpr(ix.Target, self, locals, owner),
                    EmitExpr(ix.Index, self, locals, owner));
            default:
                return Expression.Constant(RlValue.Null);
        }
    }

    static BinaryOp? CompoundBinaryOp(AssignOp op) => op switch
    {
        AssignOp.AddAssign => BinaryOp.Add,
        AssignOp.SubAssign => BinaryOp.Sub,
        AssignOp.MulAssign => BinaryOp.Mul,
        AssignOp.DivAssign => BinaryOp.Div,
        _ => null,
    };

    /// <summary>
    /// Typed assignment for number locals and numeric fields of emitted structs, plain or compound.
    /// Returns null when the target or the value is not proven numeric; the dynamic path then runs.
    /// </summary>
    Expression? TryEmitTypedAssign(AssignExpr a, Dictionary<string, ParameterExpression> locals)
    {
        if (!TypedPathEnabled || _types == null)
            return null;
        var compound = CompoundBinaryOp(a.Op);

        if (a.Target is NameExpr n
            && locals.TryGetValue(n.Name, out var local)
            && _types.Names.TryGetValue(n.Name, out var nt) && nt.Kind == RlStaticKind.Number)
        {
            var rhs = TryEmitNumber(a.Value, locals);
            if (rhs == null) return null;
            Expression next = compound is { } op
                ? ArithmeticNode(op, Expression.Call(local, RlValueAsNumber), rhs)
                : rhs;
            return Expression.Assign(local, Expression.Call(OpsFromNumber, next));
        }

        // Bare name of a numeric field of self (`_time = _time + dt`): typed slot write.
        if (a.Target is NameExpr fn
            && !locals.ContainsKey(fn.Name)
            && TrySelfNumberSlot(fn.Name, out var fieldSlot))
        {
            var rhs = TryEmitNumber(a.Value, locals);
            if (rhs == null) return null;
            var tmp = Expression.Variable(typeof(double), "fv");
            var fields = Expression.Property(_compileSelf!, nameof(RlObject.Fields));
            Expression next = compound is { } opf
                ? ArithmeticNode(opf, SelfSlotRead(fieldSlot, fn.Name), rhs)
                : rhs;
            var boxed = Expression.Call(OpsFromNumber, tmp);
            return Expression.Block(
                new[] { tmp },
                Expression.Assign(tmp, next),
                Expression.IfThenElse(
                    SelfLayoutMatches(),
                    Expression.Call(fields, FieldSetSlot, Expression.Constant(fieldSlot), boxed),
                    Expression.Call(OpsSetField, _compileSelf!, Expression.Constant(fn.Name), boxed)),
                boxed);
        }

        if (a.Target is MemberExpr sm
            && sm.Target is SelfExpr
            && TrySelfNumberSlot(sm.Name, out var selfSlot))
        {
            var rhs = TryEmitNumber(a.Value, locals);
            if (rhs == null) return null;
            // Ordinary objects store values unchanged (no int/float narrowing), like the dynamic SetField.
            var fields = Expression.Property(_compileSelf!, nameof(RlObject.Fields));
            var tmp = Expression.Variable(typeof(double), "sv");
            Expression current = Expression.Call(
                Expression.Call(fields, FieldGetSlot, Expression.Constant(selfSlot)), RlValueAsNumber);
            Expression next = compound is { } op3
                ? ArithmeticNode(op3, current, rhs)
                : rhs;
            var storeFast = Expression.Call(fields, FieldSetSlot, Expression.Constant(selfSlot),
                Expression.Call(OpsFromNumber, tmp));
            var storeSlow = Expression.Call(OpsSetField, _compileSelf!, Expression.Constant(sm.Name),
                Expression.Call(OpsFromNumber, tmp));
            return Expression.Block(
                new[] { tmp },
                Expression.Assign(tmp, next),
                Expression.IfThenElse(SelfLayoutMatches(), storeFast, storeSlow),
                Expression.Call(OpsFromNumber, tmp));
        }

        if (a.Target is MemberExpr m
            && m.Target is NameExpr tn
            && locals.TryGetValue(tn.Name, out var holder)
            && _types.TypeOf(m.Target) is { Kind: RlStaticKind.Object, Class: not null } recv
            && TryStructNumberField(recv.Class!, m.Name, out var layout, out var field))
        {
            var rhs = TryEmitNumber(a.Value, locals);
            if (rhs == null) return null;

            // Value types live in the boxed payload: unbox a copy, store the field, box it back.
            var payload = Expression.Property(Expression.Call(holder, RlValueAsObject), nameof(RlObject.Payload));
            var box = Expression.Variable(layout.ClrType, "sv");
            var result = Expression.Variable(typeof(double), "sr");
            var current = Expression.Convert(Expression.Field(box, field), typeof(double));
            Expression next = compound is { } op2
                ? ArithmeticNode(op2, current, rhs)
                : rhs;
            return Expression.Block(
                new[] { box, result },
                // Copy-on-write: a shared struct is cloned into this local before the field is written.
                Expression.Assign(holder, Expression.Call(OpsUnshare, holder)),
                Expression.Assign(box, Expression.Unbox(payload, layout.ClrType)),
                Expression.Assign(result, next),
                Expression.Assign(Expression.Field(box, field), Expression.Convert(result, field.FieldType)),
                Expression.Assign(payload, Expression.Convert(box, typeof(object))),
                Expression.Call(OpsFromNumber, result));
        }

        return null;
    }

    Expression EmitAssign(
        AssignExpr a,
        ParameterExpression self,
        Dictionary<string, ParameterExpression> locals,
        RlClassType owner)
    {
        var typedAssign = TryEmitTypedAssign(a, locals);
        if (typedAssign != null)
            return typedAssign;

        var value = EmitExpr(a.Value, self, locals, owner);
        if (a.Op != AssignOp.Assign)
        {
            var cur = a.Target switch
            {
                NameExpr n when locals.TryGetValue(n.Name, out var loc) => (Expression)loc,
                NameExpr n => Expression.Call(OpsResolveName, self, Expression.Constant(n.Name)),
                MemberExpr m when m.Target is SelfExpr =>
                    Expression.Call(OpsGetField, self, Expression.Constant(m.Name)),
                MemberExpr m =>
                    Expression.Call(OpsGetMemberAt, EmitExpr(m.Target, self, locals, owner), Expression.Constant(new RlHostCallSite(m.Name, 0))),
                _ => Expression.Constant(RlValue.Null)
            };
            var op = a.Op switch
            {
                AssignOp.AddAssign => "+",
                AssignOp.SubAssign => "-",
                AssignOp.MulAssign => "*",
                AssignOp.DivAssign => "/",
                _ => "+"
            };
            var fastCompound = FastBinaryMethod(a.Op switch
            {
                AssignOp.AddAssign => BinaryOp.Add,
                AssignOp.SubAssign => BinaryOp.Sub,
                AssignOp.MulAssign => BinaryOp.Mul,
                _ => BinaryOp.Div,
            });
            value = fastCompound != null
                ? Expression.Call(fastCompound, cur, value)
                : Expression.Call(OpsBinary, Expression.Constant(op), cur, value);
        }

        switch (a.Target)
        {
            case NameExpr n when locals.TryGetValue(n.Name, out var local):
                // Struct values: a local taking another local's struct shares it (copy-on-write); a fresh value is
                // taken as is; anything else is copied (value semantics).
                if (a.Op == AssignOp.Assign)
                    value = a.Value is NameExpr vsrc && locals.ContainsKey(vsrc.Name) ? Expression.Call(OpsShareStruct, value)
                        : a.Value is NewExpr ? value
                        : Expression.Call(OpsCopyIfStruct, value);
                return Expression.Assign(local, value);
            case MemberExpr m when m.Target is NameExpr holder && locals.TryGetValue(holder.Name, out var holderLocal):
            {
                // local.Name = value: a shared struct held by the local is cloned first, and the local is updated.
                var written = Expression.Variable(typeof(RlValue), "written");
                return Expression.Block(new[] { written },
                    Expression.Assign(written, value),
                    Expression.Assign(holderLocal, Expression.Call(OpsSetMemberCow, holderLocal,
                        Expression.Constant(new RlHostCallSite(m.Name, 0)), written)),
                    written);
            }
            case NameExpr n:
            {
                // assign to field on self: evaluate the value once, store to the slot when the layout matches
                var stored = Expression.Variable(typeof(RlValue), "stored");
                var setName = Expression.Call(OpsSetField, self, Expression.Constant(n.Name), stored);
                Expression store = ReferenceEquals(self, _compileSelf) && TrySelfFieldSlot(n.Name, out int wSlot)
                    ? Expression.IfThenElse(
                        SelfLayoutMatches(),
                        Expression.Call(Expression.Property(self, nameof(RlObject.Fields)), FieldSetSlot, Expression.Constant(wSlot), stored),
                        setName)
                    : setName;
                return Expression.Block(new[] { stored }, Expression.Assign(stored, value), store, stored);
            }
            case MemberExpr m when m.Target is SelfExpr:
            {
                // Evaluate the value once: store it, then return the same temporary. Using `value` twice
                // would run its side effects twice (e.g. this._x = this.AddRlHudRoot(...) added the root twice).
                var selfStored = Expression.Variable(typeof(RlValue), "selfStored");
                return Expression.Block(new[] { selfStored },
                    Expression.Assign(selfStored, value),
                    Expression.Call(OpsSetField, self, Expression.Constant(m.Name), selfStored),
                    selfStored);
            }
            case MemberExpr m when m.Target is NameExpr ne && TryResolveClr(ne.Name, out var clr):
                return Expression.Block(
                    Expression.Call(OpsSetStatic, Expression.Constant(clr, typeof(Type)), Expression.Constant(m.Name), value),
                    value);
            case MemberExpr m when m.Target is IndexExpr nix:
            {
                // list[i].Name = value: read the element, clone it if shared, write the element back.
                var container = Expression.Variable(typeof(RlValue), "wContainer");
                var index = Expression.Variable(typeof(RlValue), "wIndex");
                var element = Expression.Variable(typeof(RlValue), "wElement");
                var written = Expression.Variable(typeof(RlValue), "wValue");
                return Expression.Block(new[] { container, index, element, written },
                    Expression.Assign(container, EmitExpr(nix.Target, self, locals, owner)),
                    Expression.Assign(index, EmitExpr(nix.Index, self, locals, owner)),
                    Expression.Assign(written, value),
                    Expression.Assign(element, Expression.Call(OpsIndexGet, container, index)),
                    Expression.Assign(element, Expression.Call(OpsSetMemberCow, element,
                        Expression.Constant(new RlHostCallSite(m.Name, 0)), written)),
                    Expression.Call(OpsIndexSet, container, index, element),
                    written);
            }
            case MemberExpr m when m.Target is MemberExpr { Target: SelfExpr } holdingField:
            {
                // this.Field.Name = value: clone a shared struct held by the field, then store it back in the field.
                var element = Expression.Variable(typeof(RlValue), "fElement");
                var written = Expression.Variable(typeof(RlValue), "fValue");
                return Expression.Block(new[] { element, written },
                    Expression.Assign(written, value),
                    Expression.Assign(element, Expression.Call(OpsGetField, self, Expression.Constant(holdingField.Name))),
                    Expression.Assign(element, Expression.Call(OpsSetMemberCow, element,
                        Expression.Constant(new RlHostCallSite(m.Name, 0)), written)),
                    Expression.Call(OpsSetField, self, Expression.Constant(holdingField.Name), element),
                    written);
            }
            case MemberExpr m:
            {
                var t = EmitExpr(m.Target, self, locals, owner);
                return Expression.Block(
                    Expression.Call(OpsSetMemberAt, t, Expression.Constant(new RlHostCallSite(m.Name, 0)), value),
                    value);
            }
            case IndexExpr ix:
            {
                var t = EmitExpr(ix.Target, self, locals, owner);
                var i = EmitExpr(ix.Index, self, locals, owner);
                return Expression.Block(
                    Expression.Call(OpsIndexSet, t, i, value),
                    value);
            }
            default:
                return value;
        }
    }

    static readonly MethodInfo OpsCallValueMember1 = Require(typeof(RlAotOps), nameof(RlAotOps.CallValueMember1));
    static readonly MethodInfo OpsCallValueHostAt = Require(typeof(RlAotOps), nameof(RlAotOps.CallValueHostAt));
    static readonly MethodInfo OpsCallValueHostAt1 = Require(typeof(RlAotOps), nameof(RlAotOps.CallValueHostAt1));
    static readonly MethodInfo OpsCallNamedHostAt = Require(typeof(RlAotOps), nameof(RlAotOps.CallNamedHostAt));

    /// <summary>A method call on a value: one argument goes through the direct member path, otherwise the array path.</summary>
    Expression EmitValueMember(
        Expression target, CallExpr c, string name, ParameterExpression self,
        Dictionary<string, ParameterExpression> locals, RlClassType owner, Expression argsExpr)
    {
        var site = Expression.Constant(new RlHostCallSite(name, c.Args.Count));
        if (c.Args.Count == 1)
            return Expression.Call(OpsCallValueHostAt1, target, self, site,
                EmitExpr(c.Args[0], self, locals, owner));
        return Expression.Call(OpsCallValueHostAt, target, self, site, argsExpr);
    }

    static readonly MethodInfo OpsCallPeerAt1 = Require(typeof(RlAotOps), nameof(RlAotOps.CallPeerAt1));
    static readonly MethodInfo OpsCallPeerAt2 = Require(typeof(RlAotOps), nameof(RlAotOps.CallPeerAt2));
    static readonly MethodInfo OpsCallUnqualifiedAt1 = Require(typeof(RlAotOps), nameof(RlAotOps.CallUnqualifiedAt1));
    static readonly MethodInfo OpsCallUnqualifiedAt2 = Require(typeof(RlAotOps), nameof(RlAotOps.CallUnqualifiedAt2));

    Expression EmitCall(
        CallExpr c,
        ParameterExpression self,
        Dictionary<string, ParameterExpression> locals,
        RlClassType owner)
    {
        // One or two arguments to a method of this class: pass the values directly (no argument array).
        if (c.Args.Count is 1 or 2 && owner.Name != "__module__")
        {
            bool unqualified = c.Callee is NameExpr;
            bool peer = c.Callee is MemberExpr { Target: SelfExpr } pm && HasRlMethodInHierarchy(owner, pm.Name);
            if (unqualified || peer)
            {
                string calleeName = c.Callee is NameExpr dn ? dn.Name : ((MemberExpr)c.Callee).Name;
                var directSite = Expression.Constant(new RlCallSite(calleeName, c.Args.Count));
                var directArgs = c.Args.Select(a => EmitExpr(a, self, locals, owner)).ToArray();
                var method = (c.Args.Count, unqualified) switch
                {
                    (1, true) => OpsCallUnqualifiedAt1,
                    (2, true) => OpsCallUnqualifiedAt2,
                    (1, false) => OpsCallPeerAt1,
                    _ => OpsCallPeerAt2,
                };
                var callArgs = new List<Expression> { self, directSite };
                callArgs.AddRange(directArgs);
                return Expression.Call(method, callArgs);
            }
        }

        var argsExpr = EmitArgsArray(c.Args, self, locals, owner);

        // Unqualified: peer / host-on-self / free fn / native
        if (c.Callee is NameExpr ne)
        {
            var site = Expression.Constant(new RlCallSite(ne.Name, c.Args.Count));
            if (owner.Name == "__module__")
                return Expression.Call(OpsCallGlobalAt, site, argsExpr);
            return Expression.Call(OpsCallUnqualifiedAt, self, site, argsExpr);
        }

        if (c.Callee is MemberExpr member)
        {
            if (member.Target is BaseExpr)
                return Expression.Call(OpsCallClrBase, self, Expression.Constant(member.Name), argsExpr);

            // local.method → CallValue; bare Name.method → ResolveName (CLR PlayerBag / instance field).
            if (member.Target is NameExpr tname)
            {
                if (locals.ContainsKey(tname.Name))
                {
                    var localTarget = EmitExpr(member.Target, self, locals, owner);
                    return EmitValueMember(localTarget, c, member.Name, self, locals, owner, argsExpr);
                }
                // Runtime resolve: CLR statics (PlayerBag.Tick) or instance field receivers.
                var namedSite = Expression.Constant(new RlHostCallSite(member.Name, c.Args.Count) { TargetName = tname.Name });
                return Expression.Call(OpsCallNamedHostAt, self, namedSite, argsExpr);
            }

            if (member.Target is SelfExpr)
            {
                // Walk RL bases (PMInventory → PMScreen.InitScreen); host only if no RL peer.
                if (HasRlMethodInHierarchy(owner, member.Name))
                    return Expression.Call(OpsCallPeerAt, self,
                        Expression.Constant(new RlCallSite(member.Name, c.Args.Count)), argsExpr);
                return Expression.Call(OpsCallHostAt, self,
                    Expression.Constant(new RlHostCallSite(member.Name, c.Args.Count)), argsExpr);
            }

            var target = EmitExpr(member.Target, self, locals, owner);
            return EmitValueMember(target, c, member.Name, self, locals, owner, argsExpr);
        }

        var callee = EmitExpr(c.Callee, self, locals, owner);
        return Expression.Call(OpsCallValue, callee, self, Expression.Constant(null, typeof(string)), argsExpr);
    }

    Expression EmitArgsArray(
        IReadOnlyList<Expr> args,
        ParameterExpression self,
        Dictionary<string, ParameterExpression> locals,
        RlClassType owner)
    {
        if (args.Count == 0)
            return Expression.Constant(Array.Empty<RlValue>());

        var elems = new Expression[args.Count];
        for (int i = 0; i < args.Count; i++)
            elems[i] = EmitExpr(args[i], self, locals, owner);
        return Expression.NewArrayInit(typeof(RlValue), elems);
    }

    bool TryResolveClr(string name, out Type type)
    {
        if (_clrCache.TryGetValue(name, out type!))
            return true;
        if (_clrTypes != null && _clrTypes.TryResolve(name, out type!))
        {
            _clrCache[name] = type;
            return true;
        }
        type = null!;
        return false;
    }

    bool TryEmitDirectStaticGet(Type clr, string member, out Expression expr)
    {
        expr = null!;
        const BindingFlags f = BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy;
        var prop = clr.GetProperty(member, f);
        if (prop?.GetMethod != null)
        {
            // Wrap CLR value → RlValue via ops From* or bridge
            // Use GetStatic for correctness across types (enums, objects)
            expr = Expression.Call(OpsGetStatic, Expression.Constant(clr, typeof(Type)), Expression.Constant(member));
            return true;
        }
        var field = clr.GetField(member, f);
        if (field != null)
        {
            expr = Expression.Call(OpsGetStatic, Expression.Constant(clr, typeof(Type)), Expression.Constant(member));
            return true;
        }
        return false;
    }

    static string BinOp(BinaryOp op) => op switch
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
        BinaryOp.And => "and",
        BinaryOp.Or => "or",
        _ => "?"
    };

    static bool HasRlMethodInHierarchy(RlClassType type, string name)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            if (t.Methods.ContainsKey(name))
                return true;
        }
        return false;
    }
}

public readonly struct RlCompileResult
{
    public RlCompileResult(bool success, IReadOnlyList<string> errors)
    {
        Success = success;
        Errors = errors;
    }

    public bool Success { get; }
    public IReadOnlyList<string> Errors { get; }
}
