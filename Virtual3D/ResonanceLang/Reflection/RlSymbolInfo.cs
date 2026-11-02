using ResonanceLang.Syntax;

namespace ResonanceLang.Reflection;

public enum RlSymbolKind
{
    Keyword,
    Module,
    Type,
    Enum,
    EnumMember,
    Field,
    Property,
    Method,
    Function,
    Parameter,
    Local,
    HostProperty,
    HostMethod,
}

public enum RlSymbolSource
{
    Language,
    Script,
    Package,
    Host,
}

/// <summary>Unified symbol for completions, hover, and outline.</summary>
public sealed class RlSymbolInfo
{
    public RlSymbolInfo(
        string name,
        RlSymbolKind kind,
        RlSymbolSource source,
        string? typeName = null,
        string? declaringType = null,
        bool isMut = false,
        bool canRead = true,
        bool canWrite = false,
        IReadOnlyList<string>? parameterTypes = null,
        int requiredParameterCount = 0,
        string? detail = null,
        SourceSpan span = default)
    {
        Name = name;
        Kind = kind;
        Source = source;
        TypeName = typeName;
        DeclaringType = declaringType;
        IsMut = isMut;
        CanRead = canRead;
        CanWrite = canWrite;
        ParameterTypes = parameterTypes ?? Array.Empty<string>();
        RequiredParameterCount = requiredParameterCount;
        Detail = detail;
        Span = span.IsNone ? SourceSpan.None : span;
    }

    public string Name { get; }
    public RlSymbolKind Kind { get; }
    public RlSymbolSource Source { get; }
    public string? TypeName { get; }
    public string? DeclaringType { get; }
    public bool IsMut { get; }
    public bool CanRead { get; }
    public bool CanWrite { get; }
    public IReadOnlyList<string> ParameterTypes { get; }
    public int RequiredParameterCount { get; }
    public string? Detail { get; }
    public SourceSpan Span { get; }

    public string InsertText =>
        Kind is RlSymbolKind.Method or RlSymbolKind.HostMethod or RlSymbolKind.Function
            ? Name + "("
            : Name;

    public override string ToString() =>
        string.IsNullOrEmpty(Detail) ? $"{Kind} {Name}" : $"{Kind} {Name} — {Detail}";
}
