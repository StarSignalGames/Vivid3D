using ResonanceLang.Syntax;

namespace ResonanceLang.Ast;

public sealed class ExpressionStmt : Stmt
{
    public ExpressionStmt(Expr expression, SourceSpan span) : base(span)
    {
        Expression = expression;
    }

    public Expr Expression { get; }
}

/// <summary>
/// <c>foreach (Type? name in expr) … end</c> or <c>foreach Type? name in expr … end</c>.
/// Iterates RL List/Array and any host <c>IEnumerable</c> (List&lt;T&gt;, arrays, Children, …).
/// </summary>
public sealed class ForeachStmt : Stmt
{
    public ForeachStmt(
        string? elementTypeName,
        string itemName,
        Expr collection,
        IReadOnlyList<Stmt> body,
        SourceSpan span) : base(span)
    {
        ElementTypeName = elementTypeName;
        ItemName = itemName;
        Collection = collection;
        Body = body;
    }

    public string? ElementTypeName { get; }
    public string ItemName { get; }
    public Expr Collection { get; }
    public IReadOnlyList<Stmt> Body { get; }
}

/// <summary>
/// <c>while condition … end</c> — condition re-checked each iteration.
/// </summary>
public sealed class WhileStmt : Stmt
{
    public WhileStmt(Expr condition, IReadOnlyList<Stmt> body, SourceSpan span) : base(span)
    {
        Condition = condition;
        Body = body;
    }

    public Expr Condition { get; }
    public IReadOnlyList<Stmt> Body { get; }
}

public sealed class ReturnStmt : Stmt
{
    public ReturnStmt(Expr? value, SourceSpan span) : base(span)
    {
        Value = value;
    }

    public Expr? Value { get; }
}

public sealed class ThrowStmt : Stmt
{
    public ThrowStmt(Expr value, SourceSpan span) : base(span)
    {
        Value = value;
    }

    public Expr Value { get; }
}

public sealed class BindingStmt : Stmt
{
    public BindingStmt(string? typeName, bool isMut, string name, Expr? initializer, SourceSpan span)
        : base(span)
    {
        TypeName = typeName;
        IsMut = isMut;
        Name = name;
        Initializer = initializer;
    }

    public string? TypeName { get; }
    public bool IsMut { get; }
    public string Name { get; }
    public Expr? Initializer { get; }
}

public sealed class IfStmt : Stmt
{
    public IfStmt(
        Expr condition,
        IReadOnlyList<Stmt> thenBody,
        IReadOnlyList<(Expr Condition, IReadOnlyList<Stmt> Body)> elifs,
        IReadOnlyList<Stmt>? elseBody,
        SourceSpan span) : base(span)
    {
        Condition = condition;
        ThenBody = thenBody;
        Elifs = elifs;
        ElseBody = elseBody;
    }

    public Expr Condition { get; }
    public IReadOnlyList<Stmt> ThenBody { get; }
    public IReadOnlyList<(Expr Condition, IReadOnlyList<Stmt> Body)> Elifs { get; }
    public IReadOnlyList<Stmt>? ElseBody { get; }
}

public sealed class MatchArm
{
    public MatchArm(string? typeName, string? bindName, Expr? guard, IReadOnlyList<Stmt> body, SourceSpan span)
    {
        TypeName = typeName;
        BindName = bindName;
        Guard = guard;
        Body = body;
        Span = span;
    }

    public string? TypeName { get; }
    public string? BindName { get; }
    public Expr? Guard { get; }
    public IReadOnlyList<Stmt> Body { get; }
    public SourceSpan Span { get; }
}

public sealed class MatchStmt : Stmt
{
    public MatchStmt(Expr expression, IReadOnlyList<MatchArm> arms, IReadOnlyList<Stmt>? elseBody, SourceSpan span)
        : base(span)
    {
        Expression = expression;
        Arms = arms;
        ElseBody = elseBody;
    }

    public Expr Expression { get; }
    public IReadOnlyList<MatchArm> Arms { get; }
    public IReadOnlyList<Stmt>? ElseBody { get; }
}

public sealed class TryStmt : Stmt
{
    public TryStmt(
        IReadOnlyList<Stmt> body,
        string? catchName,
        IReadOnlyList<Stmt>? catchBody,
        IReadOnlyList<Stmt>? finallyBody,
        SourceSpan span) : base(span)
    {
        Body = body;
        CatchName = catchName;
        CatchBody = catchBody;
        FinallyBody = finallyBody;
    }

    public IReadOnlyList<Stmt> Body { get; }
    public string? CatchName { get; }
    public IReadOnlyList<Stmt>? CatchBody { get; }
    public IReadOnlyList<Stmt>? FinallyBody { get; }
}

public sealed class ErrorStmt : Stmt
{
    public ErrorStmt(SourceSpan span) : base(span) { }
}

/// <summary>Tagged property on a <see cref="UiElementNode"/> (<c>title: "x"</c> or positional <c>"Run"</c>).</summary>
public sealed class UiProp
{
    public UiProp(string? name, Expr value, SourceSpan span)
    {
        Name = name;
        Value = value;
        Span = span;
    }

    /// <summary>Null for a positional value (usually the control label).</summary>
    public string? Name { get; }
    public Expr Value { get; }
    public SourceSpan Span { get; }
}

/// <summary>One control in a declarative <c>ui … end</c> tree.</summary>
public sealed class UiElementNode
{
    public UiElementNode(
        string kind,
        IReadOnlyList<UiProp> props,
        IReadOnlyList<UiElementNode>? children,
        SourceSpan span)
    {
        Kind = kind;
        Props = props;
        Children = children;
        Span = span;
    }

    public string Kind { get; }
    public IReadOnlyList<UiProp> Props { get; }
    public IReadOnlyList<UiElementNode>? Children { get; }
    public SourceSpan Span { get; }
}

/// <summary>Declarative retained-UI builder block: <c>ui … end</c>.</summary>
public sealed class UiBlockStmt : Stmt
{
    public UiBlockStmt(IReadOnlyList<UiElementNode> elements, SourceSpan span) : base(span)
    {
        Elements = elements;
    }

    public IReadOnlyList<UiElementNode> Elements { get; }
}
