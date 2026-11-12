using ResonanceLang.Ast;
using ResonanceLang.Reflection;
using ResonanceLang.Syntax;

namespace ResonanceLang;

/// <summary>Public entry points for compiling / inspecting ResonanceLang source.</summary>
public static class Resonance
{
    public static LexResult Lex(string source)
    {
        var lexer = new Lexer(source);
        var tokens = lexer.Tokenize();
        return new LexResult(source, tokens, lexer.Diagnostics);
    }

    public static LexResult LexFile(string path) => Lex(File.ReadAllText(path));

    public static ParseResult Parse(string source, string? filePath = null)
    {
        var lex = Lex(source);
        var parser = new Parser(source, lex.Tokens.ToList(), filePath);
        ModuleSyntax module;
        try
        {
            module = parser.ParseModule();
        }
        catch
        {
            module = new ModuleSyntax(null, SourceSpan.None, Array.Empty<ImportDecl>(),
                Array.Empty<Decl>(), SourceSpan.None, filePath);
        }

        var diagnostics = lex.Diagnostics.Concat(parser.Diagnostics).ToList();
        return new ParseResult(source, filePath, module, lex.Tokens, diagnostics);
    }

    public static ParseResult ParseFile(string path) =>
        Parse(File.ReadAllText(path), path);

    /// <summary>Parse a standalone expression (e.g. <c>5 + -2</c>).</summary>
    public static ExpressionParseResult ParseExpression(string source)
    {
        var lex = Lex(source);
        var parser = new Parser(source, lex.Tokens.ToList());
        Expr expr;
        try
        {
            expr = parser.ParseExpression();
        }
        catch
        {
            expr = new ErrorExpr(SourceSpan.None);
        }

        var diagnostics = lex.Diagnostics.Concat(parser.Diagnostics).ToList();
        return new ExpressionParseResult(source, expr, lex.Tokens, diagnostics);
    }

    /// <summary>
    /// Parse + semantic analyze for the script editor. Pass a live
    /// <see cref="ResonanceRT"/> so HostBridge / loaded packs feed IntelliSense.
    /// </summary>
    public static RlAnalysisResult Analyze(
        string source,
        ResonanceRT runtime,
        string? filePath = null,
        string? preferredClass = null,
        Type? hostClrType = null) =>
        runtime.Reflect.Analyze(source, filePath, preferredClass, hostClrType);
}

public sealed class LexResult
{
    public LexResult(string source, IReadOnlyList<Token> tokens, IReadOnlyList<Diagnostic> diagnostics)
    {
        Source = source;
        Tokens = tokens;
        Diagnostics = diagnostics;
    }

    public string Source { get; }
    public IReadOnlyList<Token> Tokens { get; }
    public IReadOnlyList<Diagnostic> Diagnostics { get; }
    public bool Success => Diagnostics.Count == 0;
}

public sealed class ParseResult
{
    public ParseResult(
        string source,
        string? filePath,
        ModuleSyntax module,
        IReadOnlyList<Token> tokens,
        IReadOnlyList<Diagnostic> diagnostics)
    {
        Source = source;
        FilePath = filePath;
        Module = module;
        Tokens = tokens;
        Diagnostics = diagnostics;
    }

    public string Source { get; }
    public string? FilePath { get; }
    public ModuleSyntax Module { get; }
    public IReadOnlyList<Token> Tokens { get; }
    public IReadOnlyList<Diagnostic> Diagnostics { get; }
    public bool Success => Diagnostics.All(d => d.Severity != DiagnosticSeverity.Error);
}

public sealed class ExpressionParseResult
{
    public ExpressionParseResult(
        string source,
        Expr expression,
        IReadOnlyList<Token> tokens,
        IReadOnlyList<Diagnostic> diagnostics)
    {
        Source = source;
        Expression = expression;
        Tokens = tokens;
        Diagnostics = diagnostics;
    }

    public string Source { get; }
    public Expr Expression { get; }
    public IReadOnlyList<Token> Tokens { get; }
    public IReadOnlyList<Diagnostic> Diagnostics { get; }
    public bool Success => Diagnostics.All(d => d.Severity != DiagnosticSeverity.Error);
}
