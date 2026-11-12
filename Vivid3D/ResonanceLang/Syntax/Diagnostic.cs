namespace ResonanceLang.Syntax;

public enum DiagnosticSeverity
{
    Error,
    Warning,
    Info,
}

public sealed class Diagnostic
{
    public Diagnostic(DiagnosticSeverity severity, string message, SourceSpan span, string? code = null)
    {
        Severity = severity;
        Message = message;
        Span = span;
        Code = code;
    }

    public DiagnosticSeverity Severity { get; }
    public string Message { get; }
    public SourceSpan Span { get; }
    public string? Code { get; }

    public static Diagnostic Error(string message, SourceSpan span, string? code = null) =>
        new(DiagnosticSeverity.Error, message, span, code);

    public static Diagnostic Error(string message, SourceLocation location, string? code = null) =>
        Error(message, new SourceSpan(location, location), code);

    public override string ToString() =>
        Span.IsNone ? $"{Severity}: {Message}" : $"{Span}: {Severity}: {Message}";
}
