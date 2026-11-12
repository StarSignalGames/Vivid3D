using ResonanceLang.Ast;
using ResonanceLang.Syntax;

namespace ResonanceLang.Reflection;

/// <summary>
/// Best-effort semantic checks for the script editor (unknown types/members,
/// override mistakes, call arity). Does not execute code.
/// </summary>
public sealed class RlSemanticAnalyzer
{
    readonly RlReflect _reflect;
    readonly Type? _hostClrType;
    readonly List<Diagnostic> _diagnostics = new();
    readonly HashSet<string> _knownTypes;

    public RlSemanticAnalyzer(RlReflect reflect, Type? hostClrType = null)
    {
        _reflect = reflect;
        _hostClrType = hostClrType;
        _knownTypes = new HashSet<string>(_reflect.ClassNames, StringComparer.Ordinal);
        foreach (var e in _reflect.EnumNames)
            _knownTypes.Add(e);
        foreach (var t in new[] { "float", "int", "bool", "string", "void" })
            _knownTypes.Add(t);
    }

    public IReadOnlyList<Diagnostic> Analyze(ModuleSyntax? module, string? preferredClass = null)
    {
        _diagnostics.Clear();
        if (module == null) return _diagnostics;

        foreach (var decl in module.Declarations)
        {
            if (decl is ClassDecl c) _knownTypes.Add(c.Name);
            else if (decl is EnumDecl e) _knownTypes.Add(e.Name);
        }

        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case ClassDecl c:
                    AnalyzeClass(c);
                    break;
                case FuncDecl fn:
                    AnalyzeFunc(fn, enclosingClass: preferredClass, localFields: null);
                    break;
            }
        }

        return _diagnostics.ToList();
    }

    void AnalyzeClass(ClassDecl c)
    {
        if (c.BaseName != null && !_knownTypes.Contains(c.BaseName) &&
            !_reflect.TryGetClass(c.BaseName, out _))
        {
            Error($"Unknown base type '{c.BaseName}'", c.Span, "RL2001");
        }

        var fieldNames = new HashSet<string>(StringComparer.Ordinal);
        var localFields = new Dictionary<string, string?>(StringComparer.Ordinal);

        foreach (var m in c.Members)
        {
            switch (m)
            {
                case FieldDecl f:
                    if (!fieldNames.Add(f.Name))
                        Error($"Duplicate field '{f.Name}'", f.Span, "RL2002");
                    if (f.TypeName != null && !IsKnownTypeName(f.TypeName))
                        Warning($"Unknown type '{f.TypeName}' on field '{f.Name}'", f.Span, "RL2101");
                    localFields[f.Name] = f.TypeName;
                    break;
                case PropertyDecl p:
                    if (p.TypeName != null && !IsKnownTypeName(p.TypeName))
                        Warning($"Unknown type '{p.TypeName}' on property '{p.Name}'", p.Span, "RL2101");
                    localFields[p.Name] = p.TypeName;
                    break;
                case FuncDecl fn:
                    if (fn.IsOverride)
                        CheckOverride(c, fn);
                    AnalyzeFunc(fn, c.Name, localFields);
                    break;
            }
        }
    }

    void CheckOverride(ClassDecl c, FuncDecl fn)
    {
        if (c.BaseName == null)
        {
            Warning($"'{fn.Name}' is marked override but class has no base", fn.Span, "RL2003");
            return;
        }

        if (_reflect.TryGetClass(c.BaseName, out var baseType))
        {
            bool found = false;
            for (var t = baseType; t != null; t = t.BaseType)
            {
                if (t.Methods.TryGetValue(fn.Name, out var list) &&
                    list.Any(m => m.IsVirtual || m.IsOverride))
                {
                    found = true;
                    break;
                }
            }
            if (!found)
                Warning($"No virtual '{fn.Name}' found on base '{c.BaseName}'", fn.Span, "RL2004");
        }
    }

    void AnalyzeFunc(FuncDecl fn, string? enclosingClass, Dictionary<string, string?>? localFields)
    {
        var locals = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (localFields != null)
        {
            foreach (var kv in localFields)
                locals[kv.Key] = kv.Value;
        }

        foreach (var p in fn.Parameters)
        {
            locals[p.Name] = p.TypeName;
            if (p.TypeName != null && !IsKnownTypeName(p.TypeName))
                Warning($"Unknown parameter type '{p.TypeName}'", p.Span, "RL2101");
        }

        // Prefer host+RL catalog; if the buffer class is not loaded into RT yet,
        // still attach HostBridge members via hostClrType.
        var members = _reflect.GetInstanceMembers(enclosingClass, _hostClrType);
        var memberMap = members
            .GroupBy(m => m.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        // Fields/params from this buffer (may not be registered on the runtime yet)
        foreach (var kv in locals)
        {
            if (memberMap.ContainsKey(kv.Key)) continue;
            memberMap[kv.Key] = new RlSymbolInfo(
                kv.Key, RlSymbolKind.Field, RlSymbolSource.Script,
                typeName: kv.Value, declaringType: enclosingClass, isMut: true, canWrite: true);
        }

        foreach (var stmt in fn.Body)
            WalkStmt(stmt, enclosingClass, locals, memberMap);
    }

    void WalkStmt(
        Stmt stmt,
        string? enclosingClass,
        Dictionary<string, string?> locals,
        Dictionary<string, RlSymbolInfo> members)
    {
        switch (stmt)
        {
            case ExpressionStmt e:
                WalkExpr(e.Expression, enclosingClass, locals, members);
                break;
            case ForeachStmt fe:
                WalkExpr(fe.Collection, enclosingClass, locals, members);
                locals[fe.ItemName] = fe.ElementTypeName;
                foreach (var s in fe.Body) WalkStmt(s, enclosingClass, locals, members);
                break;
            case WhileStmt w:
                WalkExpr(w.Condition, enclosingClass, locals, members);
                foreach (var s in w.Body) WalkStmt(s, enclosingClass, locals, members);
                break;
            case ReturnStmt r when r.Value != null:
                WalkExpr(r.Value, enclosingClass, locals, members);
                break;
            case ThrowStmt t:
                WalkExpr(t.Value, enclosingClass, locals, members);
                break;
            case IfStmt i:
                WalkExpr(i.Condition, enclosingClass, locals, members);
                foreach (var s in i.ThenBody) WalkStmt(s, enclosingClass, locals, members);
                foreach (var (cond, body) in i.Elifs)
                {
                    WalkExpr(cond, enclosingClass, locals, members);
                    foreach (var s in body) WalkStmt(s, enclosingClass, locals, members);
                }
                if (i.ElseBody != null)
                    foreach (var s in i.ElseBody) WalkStmt(s, enclosingClass, locals, members);
                break;
            case BindingStmt v:
                locals[v.Name] = v.TypeName;
                if (v.TypeName != null && !IsKnownTypeName(v.TypeName))
                    Warning($"Unknown type '{v.TypeName}'", v.Span, "RL2101");
                if (v.Initializer != null)
                    WalkExpr(v.Initializer, enclosingClass, locals, members);
                break;
            case MatchStmt m:
                WalkExpr(m.Expression, enclosingClass, locals, members);
                foreach (var arm in m.Arms)
                {
                    if (arm.TypeName != null && !IsKnownTypeName(arm.TypeName))
                        Warning($"Unknown type '{arm.TypeName}' in match", arm.Span, "RL2101");
                    foreach (var s in arm.Body) WalkStmt(s, enclosingClass, locals, members);
                }
                if (m.ElseBody != null)
                    foreach (var s in m.ElseBody) WalkStmt(s, enclosingClass, locals, members);
                break;
            case TryStmt t:
                foreach (var s in t.Body) WalkStmt(s, enclosingClass, locals, members);
                if (t.CatchBody != null)
                    foreach (var s in t.CatchBody) WalkStmt(s, enclosingClass, locals, members);
                if (t.FinallyBody != null)
                    foreach (var s in t.FinallyBody) WalkStmt(s, enclosingClass, locals, members);
                break;
            case UiBlockStmt ui:
                foreach (var el in ui.Elements)
                    WalkUi(el, enclosingClass, locals, members);
                break;
        }
    }

    void WalkUi(
        UiElementNode el,
        string? enclosingClass,
        Dictionary<string, string?> locals,
        Dictionary<string, RlSymbolInfo> members)
    {
        foreach (var p in el.Props)
            WalkExpr(p.Value, enclosingClass, locals, members);
        if (el.Children != null)
            foreach (var c in el.Children)
                WalkUi(c, enclosingClass, locals, members);
    }

    void WalkExpr(
        Expr expr,
        string? enclosingClass,
        Dictionary<string, string?> locals,
        Dictionary<string, RlSymbolInfo> members)
    {
        switch (expr)
        {
            case CallExpr c:
                WalkExpr(c.Callee, enclosingClass, locals, members);
                foreach (var a in c.Args) WalkExpr(a, enclosingClass, locals, members);
                CheckCall(c, members);
                break;
            case MemberExpr m:
                WalkExpr(m.Target, enclosingClass, locals, members);
                CheckMember(m, enclosingClass, members);
                break;
            case AssignExpr a:
                WalkExpr(a.Target, enclosingClass, locals, members);
                WalkExpr(a.Value, enclosingClass, locals, members);
                break;
            case BinaryExpr b:
                WalkExpr(b.Left, enclosingClass, locals, members);
                WalkExpr(b.Right, enclosingClass, locals, members);
                break;
            case UnaryExpr u:
                WalkExpr(u.Operand, enclosingClass, locals, members);
                break;
            case NewExpr n:
            {
                var simple = SimpleType(n.TypeName);
                if (simple is not ("List" or "list" or "Array" or "array") && !IsKnownTypeName(simple))
                    Error($"Unknown type '{n.TypeName}' in new", n.Span, "RL2005");
                foreach (var a in n.Args) WalkExpr(a, enclosingClass, locals, members);
                break;
            }
            case ListLiteralExpr lit:
                foreach (var a in lit.Elements) WalkExpr(a, enclosingClass, locals, members);
                break;
            case GroupedExpr g:
                WalkExpr(g.Inner, enclosingClass, locals, members);
                break;
            case IndexExpr i:
                WalkExpr(i.Target, enclosingClass, locals, members);
                WalkExpr(i.Index, enclosingClass, locals, members);
                break;
            case IsExpr isExpr:
                WalkExpr(isExpr.Expression, enclosingClass, locals, members);
                if (!IsKnownTypeName(isExpr.TypeName))
                    Warning($"Unknown type '{isExpr.TypeName}' in is-check", isExpr.Span, "RL2101");
                break;
            case AwaitExpr a:
                WalkExpr(a.Expression, enclosingClass, locals, members);
                break;
        }
    }

    void CheckMember(MemberExpr m, string? enclosingClass, Dictionary<string, RlSymbolInfo> members)
    {
        if (m.Target is not SelfExpr) return;
        if (members.ContainsKey(m.Name) || IsAmbientName(m.Name)) return;

        Warning(
            $"Unknown member '{m.Name}' on this/self" +
            (enclosingClass != null ? $" ({enclosingClass})" : ""),
            m.Span, "RL2201");
    }

    void CheckCall(CallExpr c, Dictionary<string, RlSymbolInfo> members)
    {
        string? name = null;
        if (c.Callee is NameExpr ne)
            name = ne.Name;
        else if (c.Callee is MemberExpr { Target: SelfExpr or BaseExpr } me)
            name = me.Name;

        if (name == null || name == "print") return;

        if (members.TryGetValue(name, out var sym) &&
            sym.Kind is RlSymbolKind.Method or RlSymbolKind.HostMethod or RlSymbolKind.Function)
        {
            var arity = c.Args.Count;
            var max = sym.ParameterTypes.Count;
            if (max == 0 && sym.Kind == RlSymbolKind.HostMethod)
                max = Math.Max(sym.RequiredParameterCount, arity); // host may omit empty param list detail
            if (arity < sym.RequiredParameterCount || (max > 0 && arity > max))
            {
                Warning(
                    $"'{name}' expects {sym.RequiredParameterCount}…{max} args, got {arity}",
                    c.Span, "RL2202");
            }
        }
    }

    bool IsKnownTypeName(string name)
    {
        var simple = SimpleType(name);
        if (_knownTypes.Contains(simple)) return true;
        if (_reflect.TryGetClass(simple, out _)) return true;
        if (_reflect.TryGetEnum(simple, out _)) return true;
        return false;
    }

    static string SimpleType(string name)
    {
        var i = name.LastIndexOf('.');
        return i >= 0 ? name[(i + 1)..] : name;
    }

    static bool IsAmbientName(string name) =>
        name is "print" or "self" or "this" or "base";

    void Error(string message, SourceSpan span, string code) =>
        _diagnostics.Add(Diagnostic.Error(message, span, code));

    void Warning(string message, SourceSpan span, string code) =>
        _diagnostics.Add(new Diagnostic(DiagnosticSeverity.Warning, message, span, code));
}
