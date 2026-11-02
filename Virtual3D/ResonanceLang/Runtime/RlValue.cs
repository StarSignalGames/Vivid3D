using System.Globalization;
using System.Runtime.CompilerServices;

namespace ResonanceLang.Runtime;

public enum RlValueKind : byte
{
    Null,
    Bool,
    Number,
    String,
    Object,
    EnumMember,
    Type,
    Function,
    Module,
    /// <summary>RL <see cref="RlList"/> (mutable List or fixed Array).</summary>
    List,
    /// <summary>Host <see cref="RlHostSequence"/> — any C# IEnumerable from HostBridge.</summary>
    Sequence,
    /// <summary>Resolved CLR <see cref="System.Type"/> (global static class / inheritance catalog).</summary>
    ClrType,
}

/// <summary>
/// Tagged RL value. Numbers and bools are stored unboxed (no per-literal heap alloc).
/// </summary>
public readonly struct RlValue : IEquatable<RlValue>
{
    public static RlValue Null => default;

    readonly RlValueKind _kind;
    readonly double _num;
    readonly object? _ref;

    RlValue(RlValueKind kind, double num, object? refPayload)
    {
        _kind = kind;
        _num = num;
        _ref = refPayload;
    }

    public RlValueKind Kind => _kind;

    /// <summary>Boxed view for legacy call sites — prefer typed accessors on hot paths.</summary>
    public object? Raw => _kind switch
    {
        RlValueKind.Null => null,
        RlValueKind.Bool => _num != 0d,
        RlValueKind.Number => _num,
        _ => _ref
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue FromBool(bool v) => new(RlValueKind.Bool, v ? 1d : 0d, null);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue FromNumber(double v) => new(RlValueKind.Number, v, null);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue FromString(string v) => new(RlValueKind.String, 0d, v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue FromObject(RlObject obj) => new(RlValueKind.Object, 0d, obj);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue FromEnum(RlEnumMember m) => new(RlValueKind.EnumMember, 0d, m);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue FromType(RlClassType t) => new(RlValueKind.Type, 0d, t);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue FromFunction(RlFunction fn) => new(RlValueKind.Function, 0d, fn);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue FromModule(RlModulePackage mod) => new(RlValueKind.Module, 0d, mod);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue FromList(RlList list) => new(RlValueKind.List, 0d, list);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue FromSequence(RlHostSequence seq) => new(RlValueKind.Sequence, 0d, seq);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue FromClrType(Type type) => new(RlValueKind.ClrType, 0d, type);

    public bool IsNull => _kind == RlValueKind.Null;
    public bool IsIterable => _kind is RlValueKind.List or RlValueKind.Sequence or RlValueKind.String;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool AsBool() => _kind switch
    {
        RlValueKind.Bool => _num != 0d,
        RlValueKind.Null => false,
        RlValueKind.Number => _num != 0d,
        RlValueKind.String => !string.IsNullOrEmpty((string?)_ref),
        _ => _ref != null
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double AsNumber() => _kind switch
    {
        RlValueKind.Number => _num,
        RlValueKind.Bool => _num,
        RlValueKind.String when double.TryParse((string)_ref!, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) => n,
        _ => throw new RlRuntimeException($"Cannot convert {_kind} to number")
    };

    public string AsString() => _kind switch
    {
        RlValueKind.Null => "null",
        RlValueKind.Bool => _num != 0d ? "true" : "false",
        RlValueKind.Number => _num.ToString(CultureInfo.InvariantCulture),
        RlValueKind.String => (string)_ref!,
        RlValueKind.Object => ((RlObject)_ref!).ToString()!,
        RlValueKind.EnumMember => ((RlEnumMember)_ref!).ToString(),
        RlValueKind.Type => ((RlClassType)_ref!).Name,
        RlValueKind.Function => ((RlFunction)_ref!).Name,
        RlValueKind.Module => ((RlModulePackage)_ref!).ToString(),
        RlValueKind.List => ((RlList)_ref!).ToString(),
        RlValueKind.Sequence => ((RlHostSequence)_ref!).ToString(),
        RlValueKind.ClrType => "C[" + ((Type)_ref!).Name + "]",
        _ => _ref?.ToString() ?? "null"
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public RlObject AsObject() =>
        _kind == RlValueKind.Object
            ? (RlObject)_ref!
            : throw new RlRuntimeException($"Expected object, got {_kind}");

    public override string ToString() => AsString();

    public bool Equals(RlValue other) => _kind == other._kind && _kind switch
    {
        RlValueKind.Null => true,
        RlValueKind.Bool or RlValueKind.Number => _num.Equals(other._num),
        _ => Equals(_ref, other._ref)
    };

    public override bool Equals(object? obj) => obj is RlValue v && Equals(v);

    public override int GetHashCode() => _kind switch
    {
        RlValueKind.Null => 0,
        RlValueKind.Bool or RlValueKind.Number => HashCode.Combine((int)_kind, _num),
        _ => HashCode.Combine((int)_kind, _ref)
    };
}

public sealed class RlEnumType
{
    public RlEnumType(string name, IReadOnlyDictionary<string, RlEnumMember> members)
    {
        Name = name;
        Members = members;
    }

    public string Name { get; }
    public IReadOnlyDictionary<string, RlEnumMember> Members { get; }
}

public sealed class RlEnumMember
{
    public RlEnumMember(RlEnumType type, string name, int value)
    {
        Type = type;
        Name = name;
        Value = value;
    }

    public RlEnumType Type { get; }
    public string Name { get; }
    public int Value { get; }
    public override string ToString() => Name;
}

public sealed class RlClassType
{
    public RlClassType(string name, RlClassType? baseType, Ast.ClassDecl decl)
    {
        Name = name;
        BaseType = baseType;
        Decl = decl;
        ClrBaseName = decl.ClrBaseName;
        IsGpu = decl.IsGpu;
        IsGStruct = decl.IsGStruct;
    }

    public string Name { get; }
    public RlClassType? BaseType { get; }
    public Ast.ClassDecl Decl { get; }
    /// <summary>Unresolved C# base name from <c>C[Name]</c>, if any.</summary>
    public string? ClrBaseName { get; set; }
    /// <summary>Resolved C# base <see cref="Type"/> when a resolver is available.</summary>
    public Type? ClrBaseType { get; set; }
    /// <summary><c>GClass</c> — <c>Process</c> dispatches Vulkan compute (or CPU fallback).</summary>
    public bool IsGpu { get; }
    public bool IsGStruct { get; }
    /// <summary>Cached GLSL from <see cref="Gpu.RlGpuGlslEmitter"/> (invalidated on hot-reload type replace).</summary>
    public string? CachedGlsl { get; set; }
    /// <summary>Cache key / spv stem (<c>Class_HASH</c>) after first GLSL hash — skips SHA every Process.</summary>
    public string? CachedShaderKey { get; set; }
    public Dictionary<string, List<Ast.FuncDecl>> Methods { get; } = new(StringComparer.Ordinal);
    public List<Ast.FieldDecl> Fields { get; } = new();
    public Dictionary<string, Ast.PropertyDecl> Properties { get; } = new(StringComparer.Ordinal);

    /// <summary>AST→CLR compiled methods (name, arity) → delegate. Preferred over the interpreter.</summary>
    public Dictionary<(string Name, int Arity), Compile.RlCompiledMethod> CompiledMethods { get; } =
        new();

    /// <summary>Host bridge captured at compile/bind time for AOT field/host helpers.</summary>
    public IRlHostBridge? AotBridge { get; set; }

    RlObject? _typeScratch;

    /// <summary>Scratch receiver for type-level (static-style) RL methods such as <c>Matrix4.CreateFromQuaternion</c>.</summary>
    public RlObject TypeScratch => _typeScratch ??= new RlObject(this);

    public bool TryGetCompiled(string name, int arity, out Compile.RlCompiledMethod method) =>
        CompiledMethods.TryGetValue((name, arity), out method!);

    public bool IsInstanceOf(RlClassType? other)
    {
        for (var t = this; t != null; t = t.BaseType)
            if (ReferenceEquals(t, other) || t.Name == other?.Name)
                return true;
        return false;
    }
}

public sealed class RlObject
{
    public RlObject(RlClassType type)
    {
        Type = type;
    }

    public RlClassType Type { get; }
    public Dictionary<string, RlValue> Fields { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Optional C# host (e.g. GraphNode / NodeComponent). Member get/set/call fall through
    /// to <see cref="Interpreter.HostBridge"/> after RL fields/methods miss.
    /// </summary>
    public object? Host { get; set; }

    public override string ToString() => $"<{Type.Name}>";
}

public sealed class RlFunction
{
    public RlFunction(string name, Ast.FuncDecl decl, RlClassType? owner = null)
    {
        Name = name;
        Decl = decl;
        Owner = owner;
    }

    public string Name { get; }
    public Ast.FuncDecl Decl { get; }
    public RlClassType? Owner { get; }
}

public class RlRuntimeException : Exception
{
    public RlRuntimeException(string message) : base(message) { }
}

public sealed class RlGuardException : RlRuntimeException
{
    public RlGuardException(string message) : base(message) { }
}

public sealed class RlReturnSignal : Exception
{
    public RlReturnSignal(RlValue value) => Value = value;
    public RlValue Value { get; }
}
