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
    static readonly MethodInfo OpsGetMember = Require(typeof(RlAotOps), nameof(RlAotOps.GetMember));
    static readonly MethodInfo OpsGetNamedMember = Require(typeof(RlAotOps), nameof(RlAotOps.GetNamedMember));
    static readonly MethodInfo OpsSetMember = Require(typeof(RlAotOps), nameof(RlAotOps.SetMember));
    static readonly MethodInfo OpsCallPeer = Require(typeof(RlAotOps), nameof(RlAotOps.CallPeer));
    static readonly MethodInfo OpsCallGlobal = Require(typeof(RlAotOps), nameof(RlAotOps.CallGlobal));
    static readonly MethodInfo OpsCallUnqualified = Require(typeof(RlAotOps), nameof(RlAotOps.CallUnqualified));
    static readonly MethodInfo OpsCallHost = Require(typeof(RlAotOps), nameof(RlAotOps.CallHost));
    static readonly MethodInfo OpsCallClrBase = Require(typeof(RlAotOps), nameof(RlAotOps.CallClrBase));
    static readonly MethodInfo OpsCallStatic = Require(typeof(RlAotOps), nameof(RlAotOps.CallStatic));
    static readonly MethodInfo OpsGetStatic = Require(typeof(RlAotOps), nameof(RlAotOps.GetStatic));
    static readonly MethodInfo OpsSetStatic = Require(typeof(RlAotOps), nameof(RlAotOps.SetStatic));
    static readonly MethodInfo OpsConstruct = Require(typeof(RlAotOps), nameof(RlAotOps.Construct));
    static readonly MethodInfo OpsResolveName = Require(typeof(RlAotOps), nameof(RlAotOps.ResolveName));
    static readonly MethodInfo OpsBinary = Require(typeof(RlAotOps), nameof(RlAotOps.Binary));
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
                }
                catch (Exception ex)
                {
                    errors.Add($"{type.Name}.{decl.Name}/{decl.Parameters.Count}: {ex.Message}");
                }
            }
        }

        return new RlCompileResult(errors.Count == 0, errors);
    }

    public RlCompiledMethod CompileMethod(RlClassType owner, FuncDecl decl)
    {
        var selfParam = Expression.Parameter(typeof(RlObject), "self");
        var argsParam = Expression.Parameter(typeof(RlValue[]), "args");
        var locals = new Dictionary<string, ParameterExpression>(StringComparer.Ordinal);
        var returnLabel = Expression.Label(typeof(RlValue), "ret");
        var vars = new List<ParameterExpression>();

        // Bind parameters from args[]
        var preamble = new List<Expression>();
        for (int i = 0; i < decl.Parameters.Count; i++)
        {
            var p = decl.Parameters[i];
            var local = Expression.Variable(typeof(RlValue), p.Name);
            locals[p.Name] = local;
            vars.Add(local);
            var idx = Expression.Constant(i);
            var load = Expression.ArrayIndex(argsParam, idx);
            preamble.Add(Expression.Assign(local, load));
        }

        var bodyExprs = new List<Expression>();
        bodyExprs.AddRange(preamble);
        EmitBlock(decl.Body, selfParam, locals, vars, returnLabel, bodyExprs, owner);

        // Implicit return null
        bodyExprs.Add(Expression.Label(returnLabel, Expression.Constant(RlValue.Null)));

        var body = Expression.Block(typeof(RlValue), vars, bodyExprs);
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

        return new RlCompiledMethod(decl.Name, decl.Parameters.Count, typed, fn);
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
                return Expression.Block(Expression.Assign(local, init), Expression.Empty());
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
            case MatchStmt m:
                return EmitMatch(m, self, locals, vars, returnLabel, owner);
            case TryStmt t:
                return EmitTry(t, self, locals, vars, returnLabel, owner);
            case ThrowStmt th:
                return Expression.Throw(
                    Expression.Call(OpsMakeThrow, EmitExpr(th.Value, self, locals, owner)));
            case UiBlockStmt:
                throw new NotSupportedException("ui blocks are not AOT-lowered yet");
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
                // Optimize Type.StaticMember when target is a known CLR name
                if (m.Target is NameExpr ne && TryResolveClr(ne.Name, out var clr))
                {
                    // Prefer direct static property if possible
                    if (TryEmitDirectStaticGet(clr, m.Name, out var direct))
                        return direct;
                    return Expression.Call(OpsGetStatic, Expression.Constant(clr, typeof(Type)), Expression.Constant(m.Name));
                }
                // Local.Member → GetMember on the local; Name.Member → enum / field / type
                if (m.Target is NameExpr named)
                {
                    if (locals.TryGetValue(named.Name, out var local))
                        return Expression.Call(OpsGetMember, local, Expression.Constant(m.Name));
                    return Expression.Call(OpsGetNamedMember, self, Expression.Constant(named.Name), Expression.Constant(m.Name));
                }
                return Expression.Call(OpsGetMember, EmitExpr(m.Target, self, locals, owner), Expression.Constant(m.Name));
            }
            case AssignExpr a:
                return EmitAssign(a, self, locals, owner);
            case CallExpr c:
                return EmitCall(c, self, locals, owner);
            case NewExpr n:
            {
                var args = EmitArgsArray(n.Args, self, locals, owner);
                return Expression.Call(OpsConstruct, Expression.Constant(n.TypeName), args);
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

    Expression EmitAssign(
        AssignExpr a,
        ParameterExpression self,
        Dictionary<string, ParameterExpression> locals,
        RlClassType owner)
    {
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
                    Expression.Call(OpsGetMember, EmitExpr(m.Target, self, locals, owner), Expression.Constant(m.Name)),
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
            value = Expression.Call(OpsBinary, Expression.Constant(op), cur, value);
        }

        switch (a.Target)
        {
            case NameExpr n when locals.TryGetValue(n.Name, out var local):
                return Expression.Assign(local, value);
            case NameExpr n:
                // assign to field on self
                return Expression.Block(
                    Expression.Call(OpsSetField, self, Expression.Constant(n.Name), value),
                    value);
            case MemberExpr m when m.Target is SelfExpr:
                return Expression.Block(
                    Expression.Call(OpsSetField, self, Expression.Constant(m.Name), value),
                    value);
            case MemberExpr m when m.Target is NameExpr ne && TryResolveClr(ne.Name, out var clr):
                return Expression.Block(
                    Expression.Call(OpsSetStatic, Expression.Constant(clr, typeof(Type)), Expression.Constant(m.Name), value),
                    value);
            case MemberExpr m:
            {
                var t = EmitExpr(m.Target, self, locals, owner);
                return Expression.Block(
                    Expression.Call(OpsSetMember, t, Expression.Constant(m.Name), value),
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

    Expression EmitCall(
        CallExpr c,
        ParameterExpression self,
        Dictionary<string, ParameterExpression> locals,
        RlClassType owner)
    {
        var argsExpr = EmitArgsArray(c.Args, self, locals, owner);

        // Unqualified: peer / host-on-self / free fn / native
        if (c.Callee is NameExpr ne)
        {
            if (owner.Name == "__module__")
                return Expression.Call(OpsCallGlobal, Expression.Constant(ne.Name), argsExpr);
            return Expression.Call(OpsCallUnqualified, self, Expression.Constant(ne.Name), argsExpr);
        }

        if (c.Callee is MemberExpr member)
        {
            if (member.Target is BaseExpr)
                return Expression.Call(OpsCallClrBase, self, Expression.Constant(member.Name), argsExpr);

            // CLR Type.StaticMethod(...) — HostBridge static cache (no GetMethods per call)
            if (member.Target is NameExpr tname && TryResolveClr(tname.Name, out var clr))
            {
                return Expression.Call(OpsCallStatic, Expression.Constant(clr, typeof(Type)),
                    Expression.Constant(member.Name), argsExpr);
            }

            if (member.Target is SelfExpr)
            {
                if (owner.Methods.ContainsKey(member.Name))
                    return Expression.Call(OpsCallPeer, self, Expression.Constant(member.Name), argsExpr);
                return Expression.Call(OpsCallHost, self, Expression.Constant(member.Name), argsExpr);
            }

            var target = EmitExpr(member.Target, self, locals, owner);
            return Expression.Call(OpsCallValue, target, self, Expression.Constant(member.Name, typeof(string)), argsExpr);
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
