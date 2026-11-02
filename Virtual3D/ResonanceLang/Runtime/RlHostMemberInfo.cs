namespace ResonanceLang.Runtime;

public enum RlHostMemberKind
{
    Property,
    Method,
}

/// <summary>
/// Described C# host member for IntelliSense / semantic analysis
/// (populated by <see cref="IRlHostBridge.TryListMembers"/>).
/// </summary>
public sealed class RlHostMemberInfo
{
    public RlHostMemberInfo(
        string name,
        RlHostMemberKind kind,
        string typeName,
        bool canRead,
        bool canWrite,
        IReadOnlyList<string> parameterTypeNames,
        int requiredParameterCount,
        string? declaringTypeName = null)
    {
        Name = name;
        Kind = kind;
        TypeName = typeName;
        CanRead = canRead;
        CanWrite = canWrite;
        ParameterTypeNames = parameterTypeNames;
        RequiredParameterCount = requiredParameterCount;
        DeclaringTypeName = declaringTypeName;
    }

    public string Name { get; }
    public RlHostMemberKind Kind { get; }
    /// <summary>Property type or method return type (empty for void).</summary>
    public string TypeName { get; }
    public bool CanRead { get; }
    public bool CanWrite { get; }
    public IReadOnlyList<string> ParameterTypeNames { get; }
    public int RequiredParameterCount { get; }
    public string? DeclaringTypeName { get; }

    public override string ToString() =>
        Kind == RlHostMemberKind.Method
            ? $"{Name}({string.Join(", ", ParameterTypeNames)}) : {TypeName}"
            : $"{Name} : {TypeName}";
}
