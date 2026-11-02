using ResonanceLang.Syntax;

namespace ResonanceLang.Ast;

public enum UnaryOp
{
    Plus,
    Minus,
    Not,
}

public enum BinaryOp
{
    Add,
    Sub,
    Mul,
    Div,
    Mod,
    Equal,
    NotEqual,
    Less,
    LessEqual,
    Greater,
    GreaterEqual,
    And,
    Or,
}

public enum AssignOp
{
    Assign,
    AddAssign,
    SubAssign,
    MulAssign,
    DivAssign,
}

public sealed class NumberExpr : Expr
{
    public NumberExpr(string literal, SourceSpan span) : base(span)
    {
        Literal = literal;
    }

    public string Literal { get; }
    /// <summary>Parsed once — avoids double.Parse on every Eval.</summary>
    public double? CachedNumber;
}

public sealed class StringExpr : Expr
{
    public StringExpr(string value, SourceSpan span) : base(span)
    {
        Value = value;
    }

    public string Value { get; }
}

public sealed class BoolExpr : Expr
{
    public BoolExpr(bool value, SourceSpan span) : base(span)
    {
        Value = value;
    }

    public bool Value { get; }
}

public sealed class NullExpr : Expr
{
    public NullExpr(SourceSpan span) : base(span) { }
}

public sealed class NameExpr : Expr
{
    public NameExpr(string name, SourceSpan span) : base(span)
    {
        Name = name;
    }

    public string Name { get; }
}

public sealed class SelfExpr : Expr
{
    /// <param name="keyword">Source spelling: <c>self</c> or <c>this</c> (identical at runtime).</param>
    public SelfExpr(SourceSpan span, string keyword = "self") : base(span)
    {
        Keyword = string.IsNullOrEmpty(keyword) ? "self" : keyword;
    }

    /// <summary><c>self</c> or <c>this</c> — both bind the current receiver (RL fields + HostBridge).</summary>
    public string Keyword { get; }
}

public sealed class BaseExpr : Expr
{
    public BaseExpr(SourceSpan span) : base(span) { }
}

public sealed class UnaryExpr : Expr
{
    public UnaryExpr(UnaryOp op, Expr operand, SourceSpan span) : base(span)
    {
        Op = op;
        Operand = operand;
    }

    public UnaryOp Op { get; }
    public Expr Operand { get; }
}

public sealed class BinaryExpr : Expr
{
    public BinaryExpr(Expr left, BinaryOp op, Expr right, SourceSpan span) : base(span)
    {
        Left = left;
        Op = op;
        Right = right;
    }

    public Expr Left { get; }
    public BinaryOp Op { get; }
    public Expr Right { get; }
}

public sealed class AssignExpr : Expr
{
    public AssignExpr(Expr target, AssignOp op, Expr value, SourceSpan span) : base(span)
    {
        Target = target;
        Op = op;
        Value = value;
    }

    public Expr Target { get; }
    public AssignOp Op { get; }
    public Expr Value { get; }
}

public sealed class CallExpr : Expr
{
    public CallExpr(Expr callee, IReadOnlyList<Expr> args, SourceSpan span) : base(span)
    {
        Callee = callee;
        Args = args;
    }

    public Expr Callee { get; }
    public IReadOnlyList<Expr> Args { get; }

    /// <summary>Monomorphic inline-cache slot filled by the interpreter.</summary>
    public object? IC;
}

public sealed class MemberExpr : Expr
{
    public MemberExpr(Expr target, string name, SourceSpan span) : base(span)
    {
        Target = target;
        Name = name;
    }

    public Expr Target { get; }
    public string Name { get; }

    /// <summary>Monomorphic inline-cache slot filled by the interpreter.</summary>
    public object? IC;
}

public sealed class IndexExpr : Expr
{
    public IndexExpr(Expr target, Expr index, SourceSpan span) : base(span)
    {
        Target = target;
        Index = index;
    }

    public Expr Target { get; }
    public Expr Index { get; }
}

public sealed class NewExpr : Expr
{
    public NewExpr(string typeName, IReadOnlyList<Expr> args, SourceSpan span)
        : base(span)
    {
        TypeName = typeName;
        Args = args;
    }

    public string TypeName { get; }
    public IReadOnlyList<Expr> Args { get; }
}

public sealed class AwaitExpr : Expr
{
    public AwaitExpr(Expr expression, SourceSpan span) : base(span)
    {
        Expression = expression;
    }

    public Expr Expression { get; }
}

public sealed class IsExpr : Expr
{
    public IsExpr(Expr expression, string typeName, string? bindName, SourceSpan span) : base(span)
    {
        Expression = expression;
        TypeName = typeName;
        BindName = bindName;
    }

    public Expr Expression { get; }
    public string TypeName { get; }
    public string? BindName { get; }
}

public sealed class GroupedExpr : Expr
{
    public GroupedExpr(Expr inner, SourceSpan span) : base(span)
    {
        Inner = inner;
    }

    public Expr Inner { get; }
}

public sealed class ErrorExpr : Expr
{
    public ErrorExpr(SourceSpan span) : base(span) { }
}

/// <summary>List/array literal: <c>[a, b, c]</c>. <see cref="IsArray"/> selects fixed Array vs List.</summary>
public sealed class ListLiteralExpr : Expr
{
    public ListLiteralExpr(IReadOnlyList<Expr> elements, bool isArray, SourceSpan span) : base(span)
    {
        Elements = elements;
        IsArray = isArray;
    }

    public IReadOnlyList<Expr> Elements { get; }
    public bool IsArray { get; }
}
