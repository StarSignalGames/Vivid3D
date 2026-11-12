namespace ResonanceLang.Syntax;

/// <summary>
/// Inclusive start / exclusive end span over source text.
/// End points at the first character after the element (or EOF).
/// </summary>
public readonly struct SourceSpan : IEquatable<SourceSpan>
{
    public SourceSpan(SourceLocation start, SourceLocation end)
    {
        Start = start;
        End = end;
    }

    public SourceLocation Start { get; }
    public SourceLocation End { get; }

    public int StartLine => Start.Line;
    public int StartColumn => Start.Column;
    public int EndLine => End.Line;
    public int EndColumn => End.Column;
    public int StartIndex => Start.Index;
    public int EndIndex => End.Index;
    public int Length => Math.Max(0, End.Index - Start.Index);

    public static SourceSpan None => new(SourceLocation.None, SourceLocation.None);

    public bool IsNone => Start.IsNone || End.IsNone;

    public static SourceSpan From(SourceLocation start, SourceLocation end) => new(start, end);

    public static SourceSpan From(Token token) => token.Span;

    public static SourceSpan Combine(SourceSpan a, SourceSpan b)
    {
        if (a.IsNone) return b;
        if (b.IsNone) return a;
        var start = a.Start.Index <= b.Start.Index ? a.Start : b.Start;
        var end = a.End.Index >= b.End.Index ? a.End : b.End;
        return new SourceSpan(start, end);
    }

    public static SourceSpan Combine(params SourceSpan[] spans)
    {
        var result = None;
        foreach (var span in spans)
            result = Combine(result, span);
        return result;
    }

    public string Slice(string source)
    {
        if (IsNone || source.Length == 0) return string.Empty;
        int start = Math.Clamp(Start.Index, 0, source.Length);
        int end = Math.Clamp(End.Index, start, source.Length);
        return source[start..end];
    }

    public override string ToString() =>
        IsNone ? "<none>" : $"{StartLine}:{StartColumn}-{EndLine}:{EndColumn}";

    public bool Equals(SourceSpan other) => Start == other.Start && End == other.End;
    public override bool Equals(object? obj) => obj is SourceSpan other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Start, End);
}
