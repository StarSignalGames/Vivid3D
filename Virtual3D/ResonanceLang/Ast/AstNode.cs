using ResonanceLang.Syntax;

namespace ResonanceLang.Ast;

public abstract class AstNode
{
    protected AstNode(SourceSpan span)
    {
        Span = span;
    }

    public SourceSpan Span { get; }

    public int StartLine => Span.StartLine;
    public int EndLine => Span.EndLine;
}

public abstract class Expr : AstNode
{
    protected Expr(SourceSpan span) : base(span) { }
}

public abstract class Stmt : AstNode
{
    protected Stmt(SourceSpan span) : base(span) { }
}

public abstract class Decl : AstNode
{
    protected Decl(SourceSpan span) : base(span) { }
}
