namespace ResonanceLang.Syntax;

/// <summary>1-based line/column position into the source text (0-based absolute index).</summary>
public readonly struct SourceLocation : IEquatable<SourceLocation>, IComparable<SourceLocation>
{
    public SourceLocation(int line, int column, int index)
    {
        Line = line;
        Column = column;
        Index = index;
    }

    public int Line { get; }
    public int Column { get; }
    public int Index { get; }

    public static SourceLocation None => new(0, 0, -1);

    public bool IsNone => Index < 0;

    public override string ToString() => IsNone ? "<none>" : $"{Line}:{Column}";

    public bool Equals(SourceLocation other) =>
        Line == other.Line && Column == other.Column && Index == other.Index;

    public override bool Equals(object? obj) => obj is SourceLocation other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Line, Column, Index);

    public int CompareTo(SourceLocation other) => Index.CompareTo(other.Index);

    public static bool operator ==(SourceLocation a, SourceLocation b) => a.Equals(b);
    public static bool operator !=(SourceLocation a, SourceLocation b) => !a.Equals(b);
}
