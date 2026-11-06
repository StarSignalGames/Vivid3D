using System;
using System.Collections.Generic;
using ResonanceLang.Ast;
using ResonanceLang.Runtime;

namespace ResonanceLang.Compile;

/// <summary>Static kind of an RL expression, as far as the analysis can prove it.</summary>
public enum RlStaticKind : byte
{
    /// <summary>Not proven. Always safe: code must use the dynamic path.</summary>
    Unknown,
    Number,
    Bool,
    String,
    Null,
    /// <summary>An instance of a known class (see <see cref="RlStaticType.Class"/>).</summary>
    Object,
    /// <summary>
    /// Internal to the fixed point: a local whose kind is not yet known this round. It is neutral when
    /// merged with assignments and never reaches callers (<see cref="RlTypeInference.TypeOf"/> maps it to Unknown).
    /// </summary>
    Bottom,
}

public readonly struct RlStaticType : IEquatable<RlStaticType>
{
    public RlStaticType(RlStaticKind kind, RlClassType? cls = null)
    {
        Kind = kind;
        Class = cls;
    }

    public RlStaticKind Kind { get; }
    public RlClassType? Class { get; }

    public static readonly RlStaticType Unknown = new(RlStaticKind.Unknown);
    public static readonly RlStaticType Number = new(RlStaticKind.Number);
    public static readonly RlStaticType Bool = new(RlStaticKind.Bool);
    public static readonly RlStaticType String = new(RlStaticKind.String);
    public static readonly RlStaticType Null = new(RlStaticKind.Null);
    public static readonly RlStaticType Bottom = new(RlStaticKind.Bottom);

    public bool Equals(RlStaticType other) =>
        Kind == other.Kind && ReferenceEquals(Class, other.Class);

    public override bool Equals(object? obj) => obj is RlStaticType t && Equals(t);
    public override int GetHashCode() => HashCode.Combine(Kind, Class);
    public override string ToString() =>
        Kind == RlStaticKind.Object ? $"Object<{Class?.Name}>" : Kind.ToString();
}

/// <summary>
/// Stage 1 of typed compilation: infers a static type for every expression in one function body.
/// Pure analysis: it reads the AST and produces a table. Compiled output changes only where the
/// emitter asks for a typed form (see RlIlCompiler.TryEmitTypedBinary).
/// <para>
/// Rules are conservative. A local is typed only when every assignment to it produces the same kind
/// (assignments whose kind depends on the local itself are resolved by iteration). Parameters, call
/// results, and loop variables are Unknown.
/// </para>
/// </summary>
public sealed class RlTypeInference
{
    private readonly RlClassType? _owner;
    private readonly Func<string, RlClassType?>? _resolve;
    private readonly Dictionary<string, RlStaticType> _names = new(StringComparer.Ordinal);
    private readonly HashSet<string> _declared = new(StringComparer.Ordinal);
    private readonly Dictionary<Expr, RlStaticType> _types = new(ReferenceEqualityComparer.Instance);

    private RlTypeInference(RlClassType? owner, Func<string, RlClassType?>? resolve)
    {
        _owner = owner;
        _resolve = resolve;
    }

    /// <summary>Static types of the names declared in the function (after the fixed point).</summary>
    public IReadOnlyDictionary<string, RlStaticType> Names => _names;

    /// <summary>Static type of an expression from the analysed function, or Unknown.</summary>
    public RlStaticType TypeOf(Expr expr)
    {
        var t = Raw(expr);
        return t.Kind == RlStaticKind.Bottom ? RlStaticType.Unknown : t;
    }

    private RlStaticType Raw(Expr expr) =>
        _types.TryGetValue(expr, out var t) ? t : RlStaticType.Unknown;

    /// <summary>Number of expressions proven to be numbers or bools (a measure of how much typed code is possible).</summary>
    public int ProvenScalarCount
    {
        get
        {
            int n = 0;
            foreach (var t in _types.Values)
                if (t.Kind is RlStaticKind.Number or RlStaticKind.Bool)
                    n++;
            return n;
        }
    }

    /// <param name="resolve">Looks up a class by name. Used to type <c>new T()</c> for emitted structs only.</param>
    public static RlTypeInference Analyze(RlClassType? owner, FuncDecl decl, Func<string, RlClassType?>? resolve = null)
    {
        var inf = new RlTypeInference(owner, resolve);

        // Parameters are dynamic (callers pass any RlValue).
        foreach (var p in decl.Parameters)
            inf._names[p.Name] = RlStaticType.Unknown;

        // Fixed point over local kinds. A local's kind depends on its assignments, which may read the
        // local itself (`i = i + 1.0`). The first round has no kinds yet, so a declared-but-untyped local
        // reads as Bottom: neutral in the merge. Later rounds use the previous round's kinds.
        for (int round = 0; round < 8; round++)
        {
            var assigned = new Dictionary<string, RlStaticType>(StringComparer.Ordinal);
            var conflicted = new HashSet<string>(StringComparer.Ordinal);
            inf._types.Clear();
            inf.WalkStatements(decl.Body, (name, type) =>
            {
                inf._declared.Add(name);
                if (type.Kind == RlStaticKind.Bottom || conflicted.Contains(name))
                    return;
                if (assigned.TryGetValue(name, out var prev))
                {
                    if (!prev.Equals(type))
                    {
                        conflicted.Add(name);
                        assigned.Remove(name);
                    }
                }
                else
                {
                    assigned[name] = type;
                }
            });

            var next = new Dictionary<string, RlStaticType>(StringComparer.Ordinal);
            foreach (var p in decl.Parameters)
                next[p.Name] = RlStaticType.Unknown;
            foreach (var kv in assigned)
                next[kv.Key] = kv.Value;
            foreach (var name in conflicted)
                next[name] = RlStaticType.Unknown;

            bool stable = next.Count == inf._names.Count;
            if (stable)
            {
                foreach (var kv in next)
                {
                    if (!inf._names.TryGetValue(kv.Key, out var old) || !old.Equals(kv.Value))
                    {
                        stable = false;
                        break;
                    }
                }
            }

            inf._names.Clear();
            foreach (var kv in next)
                inf._names[kv.Key] = kv.Value;
            if (stable)
                break;
        }

        // Final pass: record a type for every expression under the settled name table.
        inf._types.Clear();
        inf.WalkStatements(decl.Body, null);
        return inf;
    }

    // ---- statements -------------------------------------------------------------------------

    /// <summary>
    /// Visits every statement and expression. <paramref name="onAssign"/> receives each name kind
    /// (from bindings and plain or compound assignments to simple names) when it is not null.
    /// </summary>
    private void WalkStatements(IReadOnlyList<Stmt> stmts, Action<string, RlStaticType>? onAssign)
    {
        foreach (var stmt in stmts)
            WalkStatement(stmt, onAssign);
    }

    private void WalkStatement(Stmt stmt, Action<string, RlStaticType>? onAssign)
    {
        switch (stmt)
        {
            case ExpressionStmt e:
                WalkExpr(e.Expression, onAssign);
                break;
            case BindingStmt b:
                if (b.Initializer != null)
                    WalkExpr(b.Initializer, onAssign);
                if (onAssign != null)
                    onAssign(b.Name, b.Initializer != null ? Raw(b.Initializer) : RlStaticType.Null);
                break;
            case ReturnStmt r:
                if (r.Value != null)
                    WalkExpr(r.Value, onAssign);
                break;
            case ThrowStmt t:
                WalkExpr(t.Value, onAssign);
                break;
            case IfStmt i:
                WalkExpr(i.Condition, onAssign);
                WalkStatements(i.ThenBody, onAssign);
                foreach (var (cond, body) in i.Elifs)
                {
                    WalkExpr(cond, onAssign);
                    WalkStatements(body, onAssign);
                }
                if (i.ElseBody != null)
                    WalkStatements(i.ElseBody, onAssign);
                break;
            case WhileStmt w:
                WalkExpr(w.Condition, onAssign);
                WalkStatements(w.Body, onAssign);
                break;
            case ForeachStmt f:
                WalkExpr(f.Collection, onAssign);
                // The loop variable takes element values of unknown kind.
                onAssign?.Invoke(f.ItemName, RlStaticType.Unknown);
                WalkStatements(f.Body, onAssign);
                break;
            case MatchStmt m:
                WalkExpr(m.Expression, onAssign);
                foreach (var arm in m.Arms)
                {
                    if (arm.Guard != null)
                        WalkExpr(arm.Guard, onAssign);
                    if (arm.BindName != null)
                        onAssign?.Invoke(arm.BindName, RlStaticType.Unknown);
                    WalkStatements(arm.Body, onAssign);
                }
                if (m.ElseBody != null)
                    WalkStatements(m.ElseBody, onAssign);
                break;
            case TryStmt t:
                WalkStatements(t.Body, onAssign);
                if (t.CatchName != null)
                    onAssign?.Invoke(t.CatchName, RlStaticType.Unknown);
                if (t.CatchBody != null)
                    WalkStatements(t.CatchBody, onAssign);
                if (t.FinallyBody != null)
                    WalkStatements(t.FinallyBody, onAssign);
                break;
            default:
                // Other statements (ui blocks, errors) carry no typed locals; their expressions stay Unknown.
                break;
        }
    }

    // ---- expressions ------------------------------------------------------------------------

    private RlStaticType WalkExpr(Expr expr, Action<string, RlStaticType>? onAssign)
    {
        // Children first, so parent rules can read their types.
        if (expr is AssignExpr a)
        {
            WalkExpr(a.Value, onAssign);
            if (a.Target is not NameExpr)
                WalkExpr(a.Target, onAssign);
            var valueType = Raw(a.Value);
            if (a.Target is NameExpr target && onAssign != null)
            {
                var kind = a.Op == AssignOp.Assign ? valueType : CombineCompound(a.Op, valueType, Raw(target));
                onAssign(target.Name, kind);
            }
            return _types[expr] = a.Op == AssignOp.Assign ? valueType : RlStaticType.Unknown;
        }

        foreach (var child in Children(expr))
            WalkExpr(child, onAssign);

        return _types[expr] = TypeOfNode(expr);
    }

    private RlStaticType TypeOfNode(Expr expr)
    {
        switch (expr)
        {
            case NumberExpr:
                return RlStaticType.Number;
            case BoolExpr:
                return RlStaticType.Bool;
            case StringExpr:
                return RlStaticType.String;
            case NullExpr:
                return RlStaticType.Null;
            case GroupedExpr g:
                return Raw(g.Inner);
            case NameExpr n:
                if (_names.TryGetValue(n.Name, out var nt))
                    return nt;
                // Declared in this function but not typed yet this round: no information, not Unknown.
                return _declared.Contains(n.Name) ? RlStaticType.Bottom : RlStaticType.Unknown;
            case SelfExpr when _owner != null:
                return new RlStaticType(RlStaticKind.Object, _owner);
            case MemberExpr m when m.Target is SelfExpr && _owner != null:
                return FieldType(_owner, m.Name);
            case MemberExpr m when Raw(m.Target) is { Kind: RlStaticKind.Object, Class: not null } recv:
                return FieldType(recv.Class!, m.Name);
            case UnaryExpr u:
                return UnaryKind(u.Op, Raw(u.Operand));
            case BinaryExpr b:
                return BinaryKind(b.Op, Raw(b.Left), Raw(b.Right));
            case NewExpr ne:
                return NewType(ne.TypeName);
            case IsExpr:
                return RlStaticType.Bool;
            default:
                return RlStaticType.Unknown;
        }
    }

    /// <summary>Declared type of a field on the class, when it is a plain number or bool.</summary>
    private static RlStaticType FieldType(RlClassType owner, string name)
    {
        foreach (var f in owner.Fields)
        {
            if (f.IsStatic || f.Name != name)
                continue;
            return f.TypeName switch
            {
                "float" or "double" or "int" => RlStaticType.Number,
                "bool" => RlStaticType.Bool,
                _ => RlStaticType.Unknown,
            };
        }
        return RlStaticType.Unknown;
    }

    private static RlStaticType UnaryKind(UnaryOp op, RlStaticType operand)
    {
        if (operand.Kind == RlStaticKind.Bottom)
            return RlStaticType.Bottom;
        return op switch
        {
            UnaryOp.Not => RlStaticType.Bool,
            UnaryOp.Minus or UnaryOp.Plus => operand.Kind == RlStaticKind.Number ? RlStaticType.Number : RlStaticType.Unknown,
            _ => RlStaticType.Unknown,
        };
    }

    private static RlStaticType BinaryKind(BinaryOp op, RlStaticType l, RlStaticType r)
    {
        if (l.Kind == RlStaticKind.Bottom || r.Kind == RlStaticKind.Bottom)
            return RlStaticType.Bottom;
        bool bothNumber = l.Kind == RlStaticKind.Number && r.Kind == RlStaticKind.Number;
        switch (op)
        {
            case BinaryOp.Add:
                if (bothNumber) return RlStaticType.Number;
                // String concatenation: either side a string gives a string.
                if (l.Kind == RlStaticKind.String || r.Kind == RlStaticKind.String) return RlStaticType.String;
                return RlStaticType.Unknown;
            case BinaryOp.Sub:
            case BinaryOp.Mul:
            case BinaryOp.Div:
            case BinaryOp.Mod:
                return bothNumber ? RlStaticType.Number : RlStaticType.Unknown;
            case BinaryOp.Equal:
            case BinaryOp.NotEqual:
            case BinaryOp.And:
            case BinaryOp.Or:
                return RlStaticType.Bool;
            case BinaryOp.Less:
            case BinaryOp.LessEqual:
            case BinaryOp.Greater:
            case BinaryOp.GreaterEqual:
                return bothNumber ? RlStaticType.Bool : RlStaticType.Unknown;
            default:
                return RlStaticType.Unknown;
        }
    }

    private static RlStaticType CombineCompound(AssignOp op, RlStaticType valueType, RlStaticType targetType)
    {
        if (valueType.Kind == RlStaticKind.Bottom || targetType.Kind == RlStaticKind.Bottom)
            return RlStaticType.Bottom;
        // `x += v` with x and v numbers stays a number. Any other combination is not proven.
        return valueType.Kind == RlStaticKind.Number && targetType.Kind == RlStaticKind.Number && op != AssignOp.Assign
            ? RlStaticType.Number
            : RlStaticType.Unknown;
    }

    /// <summary>
    /// <c>new T()</c> is typed only for structs that are emitted as value types. Those are the only
    /// instances whose field storage the typed path reads directly. Everything else stays Unknown.
    /// </summary>
    private RlStaticType NewType(string typeName)
    {
        if (_resolve == null)
            return RlStaticType.Unknown;
        var cls = _resolve(typeName);
        if (cls == null || !cls.Decl.IsStruct || !RlStructLayout.TryEmit(cls, out _))
            return RlStaticType.Unknown;
        return new RlStaticType(RlStaticKind.Object, cls);
    }

    /// <summary>Direct child expressions of a node (not statements).</summary>
    private static IEnumerable<Expr> Children(Expr expr)
    {
        switch (expr)
        {
            case UnaryExpr u:
                yield return u.Operand;
                break;
            case BinaryExpr b:
                yield return b.Left;
                yield return b.Right;
                break;
            case CallExpr c:
                yield return c.Callee;
                foreach (var arg in c.Args)
                    yield return arg;
                break;
            case MemberExpr m:
                yield return m.Target;
                break;
            case IndexExpr i:
                yield return i.Target;
                yield return i.Index;
                break;
            case NewExpr n:
                foreach (var arg in n.Args)
                    yield return arg;
                break;
            case AwaitExpr aw:
                yield return aw.Expression;
                break;
            case IsExpr ie:
                yield return ie.Expression;
                break;
            case GroupedExpr g:
                yield return g.Inner;
                break;
            case ListLiteralExpr l:
                foreach (var el in l.Elements)
                    yield return el;
                break;
        }
    }
}
