namespace ResonanceLang.Syntax;

public readonly struct Token
{
    public Token(TokenKind kind, string text, SourceSpan span, string? lexeme = null)
    {
        Kind = kind;
        Text = text;
        Span = span;
        Lexeme = lexeme ?? text;
    }

    public TokenKind Kind { get; }

    /// <summary>Semantic text (decoded string contents, number digits, keyword spelling, etc.).</summary>
    public string Text { get; }

    /// <summary>Exact source slice including quotes for strings.</summary>
    public string Lexeme { get; }

    public SourceSpan Span { get; }

    public SourceLocation Start => Span.Start;
    public SourceLocation End => Span.End;
    public int StartLine => Span.StartLine;
    public int EndLine => Span.EndLine;

    public bool Is(TokenKind kind) => Kind == kind;
    public bool IsEof => Kind == TokenKind.EndOfFile;

    public override string ToString() => $"{Kind} '{Lexeme}' @ {Span}";
}
