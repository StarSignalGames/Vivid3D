using ResonanceLang.Syntax;

namespace ResonanceLang.Ast;

public sealed class ModuleSyntax : AstNode
{
    public ModuleSyntax(
        string? name,
        SourceSpan nameSpan,
        IReadOnlyList<ImportDecl> imports,
        IReadOnlyList<Decl> declarations,
        SourceSpan span,
        string? filePath = null) : base(span)
    {
        Name = name;
        NameSpan = nameSpan;
        Imports = imports;
        Declarations = declarations;
        FilePath = filePath;
    }

    public string? Name { get; }
    public SourceSpan NameSpan { get; }
    public IReadOnlyList<ImportDecl> Imports { get; }
    public IReadOnlyList<Decl> Declarations { get; }
    public string? FilePath { get; }
}

public sealed class ImportDecl : Decl
{
    public ImportDecl(IReadOnlyList<string> path, string? alias, SourceSpan span) : base(span)
    {
        Path = path;
        Alias = alias;
    }

    public IReadOnlyList<string> Path { get; }
    public string? Alias { get; }
}

public sealed class EnumDecl : Decl
{
    public EnumDecl(string name, IReadOnlyList<(string Name, SourceSpan Span)> members, SourceSpan span)
        : base(span)
    {
        Name = name;
        Members = members;
    }

    public string Name { get; }
    public IReadOnlyList<(string Name, SourceSpan Span)> Members { get; }
}

public enum RlGpuBufferAccess : byte
{
    None = 0,
    Read = 1,
    Write = 2,
    ReadWrite = 3,
}

public sealed class ClassDecl : Decl
{
    public ClassDecl(
        bool isVirtual,
        string name,
        string? baseName,
        string? clrBaseName,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<AstNode> members,
        SourceSpan span,
        bool isGpu = false,
        bool isGStruct = false,
        bool isStruct = false) : base(span)
    {
        IsStruct = isStruct;
        IsVirtual = isVirtual;
        Name = name;
        BaseName = baseName;
        ClrBaseName = clrBaseName;
        TypeParams = typeParams;
        Members = members;
        IsGpu = isGpu;
        IsGStruct = isGStruct;
    }

    public bool IsVirtual { get; }
    /// <summary>
    /// <c>struct</c> declaration: a value type. Assignment copies the instance, so mutating a copy
    /// never changes the original.
    /// </summary>
    public bool IsStruct { get; }
    public string Name { get; }
    /// <summary>RL base class name (<c>class Foo &lt; GameNode</c>), or null.</summary>
    public string? BaseName { get; }
    /// <summary>C# base type name (<c>class Foo &lt; C[FPSController]</c>), or null.</summary>
    public string? ClrBaseName { get; }
    public IReadOnlyList<string> TypeParams { get; }
    public IReadOnlyList<AstNode> Members { get; }
    /// <summary><c>GClass</c> — lowers to a Vulkan compute shader.</summary>
    public bool IsGpu { get; }
    /// <summary><c>GStruct</c> — GPU-compatible plain data layout.</summary>
    public bool IsGStruct { get; }
}

public sealed class FieldDecl : Decl
{
    public FieldDecl(
        string? typeName,
        bool isMut,
        string name,
        Expr? initializer,
        SourceSpan span,
        string? elementTypeName = null,
        RlGpuBufferAccess gpuAccess = RlGpuBufferAccess.None,
        bool isStatic = false)
        : base(span)
    {
        TypeName = typeName;
        IsMut = isMut;
        Name = name;
        Initializer = initializer;
        ElementTypeName = elementTypeName;
        GpuAccess = gpuAccess;
        IsStatic = isStatic;
    }

    public string? TypeName { get; }
    public bool IsMut { get; }
    public bool IsStatic { get; }
    public string Name { get; }
    public Expr? Initializer { get; }
    /// <summary>Element type for <c>List T Name Read|Write</c> GPU buffers.</summary>
    public string? ElementTypeName { get; }
    public RlGpuBufferAccess GpuAccess { get; }
}

public sealed class PropertyDecl : Decl
{
    public PropertyDecl(
        string? typeName,
        string name,
        IReadOnlyList<Stmt>? getter,
        bool setterIsMut,
        IReadOnlyList<Stmt>? setter,
        SourceSpan span) : base(span)
    {
        TypeName = typeName;
        Name = name;
        Getter = getter;
        SetterIsMut = setterIsMut;
        Setter = setter;
    }

    public string? TypeName { get; }
    public string Name { get; }
    public IReadOnlyList<Stmt>? Getter { get; }
    public bool SetterIsMut { get; }
    public IReadOnlyList<Stmt>? Setter { get; }
}

public sealed class ParameterSyntax
{
    public ParameterSyntax(string? typeName, bool isMut, string name, Expr? defaultValue, SourceSpan span)
    {
        TypeName = typeName;
        IsMut = isMut;
        Name = name;
        DefaultValue = defaultValue;
        Span = span;
    }

    public string? TypeName { get; }
    public bool IsMut { get; }
    public string Name { get; }
    public Expr? DefaultValue { get; }
    public SourceSpan Span { get; }
}

public sealed class FuncGuard
{
    public FuncGuard(Expr? condition, string? patternType, string? patternBind, SourceSpan span)
    {
        Condition = condition;
        PatternType = patternType;
        PatternBind = patternBind;
        Span = span;
    }

    public Expr? Condition { get; }
    public string? PatternType { get; }
    public string? PatternBind { get; }
    public SourceSpan Span { get; }
}

public sealed class FuncDecl : Decl
{
    public FuncDecl(
        bool isMut,
        bool isVirtual,
        bool isOverride,
        bool isOperator,
        string name,
        string? operatorLexeme,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<ParameterSyntax> parameters,
        IReadOnlyList<FuncGuard> guards,
        IReadOnlyList<Stmt> body,
        SourceSpan span,
        bool isStatic = false) : base(span)
    {
        IsMut = isMut;
        IsVirtual = isVirtual;
        IsOverride = isOverride;
        IsOperator = isOperator;
        IsStatic = isStatic;
        Name = name;
        OperatorLexeme = operatorLexeme;
        TypeParams = typeParams;
        Parameters = parameters;
        Guards = guards;
        Body = body;
    }

    public bool IsMut { get; }
    public bool IsVirtual { get; }
    public bool IsOverride { get; }
    public bool IsOperator { get; }
    public bool IsStatic { get; }
    public string Name { get; }
    public string? OperatorLexeme { get; }
    public IReadOnlyList<string> TypeParams { get; }
    public IReadOnlyList<ParameterSyntax> Parameters { get; }
    public IReadOnlyList<FuncGuard> Guards { get; }
    public IReadOnlyList<Stmt> Body { get; }
}
