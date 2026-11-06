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

    RlFieldLayout? _layout;
    int _layoutFieldCount = -1;
    RlFieldLayout? _layoutBase;

    /// <summary>
    /// Slot layout for declared instance fields. Inherited fields come first, so a base method's slot
    /// index is valid on every subclass instance. Redeclared names reuse the base slot. A new layout
    /// object is made whenever the field list or the base layout changes; objects keep the layout they
    /// were built with, so a stale index can never reach another object's slot.
    /// </summary>
    public RlFieldLayout FieldLayout
    {
        get
        {
            var baseLayout = BaseType?.FieldLayout;
            if (_layout == null || _layoutFieldCount != Fields.Count || !ReferenceEquals(_layoutBase, baseLayout))
            {
                _layout = RlFieldLayout.Build(baseLayout, Fields);
                _layoutFieldCount = Fields.Count;
                _layoutBase = baseLayout;
            }
            return _layout;
        }
    }

    /// <summary>Construction plan owned by the interpreter (instance field initialisation order and slots).</summary>
    public object? ConstructPlanCache { get; set; }

    private RlFieldLayout? _xyzLayout;
    private int[]? _xyzSlots;

    /// <summary>Slot indices of x, y, z, w in this class's field layout (-1 when absent). Cached per layout.</summary>
    public int[] XyzSlots
    {
        get
        {
            var layout = FieldLayout;
            if (_xyzSlots == null || !ReferenceEquals(_xyzLayout, layout))
            {
                _xyzSlots = new[]
                {
                    layout.Index.TryGetValue("x", out int sx) ? sx : -1,
                    layout.Index.TryGetValue("y", out int sy) ? sy : -1,
                    layout.Index.TryGetValue("z", out int sz) ? sz : -1,
                    layout.Index.TryGetValue("w", out int sw) ? sw : -1,
                };
                _xyzLayout = layout;
            }
            return _xyzSlots;
        }
    }

    public IReadOnlyList<string> FieldSlotNames => FieldLayout.Names;

    public IReadOnlyDictionary<string, int> FieldSlotIndex => FieldLayout.Index;

    public int FieldSlotCount => FieldLayout.Names.Length;

    /// <summary>AST→CLR compiled methods (name, arity) → delegate. Preferred over the interpreter.</summary>
    public Dictionary<(string Name, int Arity), Compile.RlCompiledMethod> CompiledMethods { get; } =
        new();

    /// <summary>Host bridge captured at compile/bind time for AOT field/host helpers.</summary>
    public IRlHostBridge? AotBridge { get; set; }

    RlObject? _typeScratch;

    /// <summary>Scratch receiver for type-level (static-style) RL methods such as <c>Matrix4.CreateFromQuaternion</c>.</summary>
    public RlObject TypeScratch => _typeScratch ??= new RlObject(this);

    /// <summary>Compiled method on this type or an RL base (prefer most-derived).</summary>
    public bool TryGetCompiled(string name, int arity, out Compile.RlCompiledMethod method)
    {
        for (var t = this; t != null; t = t.BaseType)
        {
            if (t.CompiledMethods.TryGetValue((name, arity), out method!))
                return true;
        }

        method = null!;
        return false;
    }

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
    /// <summary>
    /// Struct values only: set when the value is held by more than one local (copy-on-write). A write through a
    /// shared value first clones it, so the other holders keep their value.
    /// </summary>
    public bool Shared { get; set; }

    public RlObject(RlClassType type)
    {
        Type = type;
        Fields = new RlFieldTable(type.FieldLayout);
    }

    public RlClassType Type { get; }

    /// <summary>Field storage: declared fields in slots, see <see cref="RlFieldTable"/>.</summary>
    public RlFieldTable Fields { get; }

    // Field access API. All reads and writes of script fields should go through these methods,
    // so the storage can change (for example to an emitted value type for structs) in one place.

    /// <summary>
    /// Emitted value-type storage for a numeric <c>struct</c> (see <see cref="RlStructLayout"/>).
    /// Null for ordinary objects, which keep their fields in <see cref="Fields"/>.
    /// </summary>
    public object? Payload { get; set; }
    public RlStructInfo? PayloadInfo { get; set; }

    /// <summary>Value of a field, or null when the object has no such field.</summary>
    public RlValue GetField(string name) =>
        TryGetField(name, out var v) ? v : RlValue.Null;

    public bool TryGetField(string name, out RlValue value)
    {
        if (Payload != null)
            return RlStructLayout.TryGetPayloadField(Payload, PayloadInfo!, name, out value);
        return Fields.TryGetValue(name, out value);
    }

    public bool HasField(string name)
    {
        if (Payload != null)
            return PayloadInfo!.HasField(name);
        return Fields.ContainsKey(name);
    }

    /// <summary>Stores a field value. Does not copy structs; callers decide value semantics.</summary>
    public void SetField(string name, RlValue value)
    {
        if (Payload != null)
        {
            RlStructLayout.SetPayloadField(Payload, PayloadInfo!, name, value);
            return;
        }
        Fields[name] = value;
    }

    public IEnumerable<KeyValuePair<string, RlValue>> EnumerateFields()
    {
        if (Payload == null)
            return Fields;
        var list = new List<KeyValuePair<string, RlValue>>(PayloadInfo!.FieldNames.Length);
        foreach (var name in PayloadInfo.FieldNames)
        {
            RlStructLayout.TryGetPayloadField(Payload, PayloadInfo, name, out var v);
            list.Add(new KeyValuePair<string, RlValue>(name, v));
        }
        return list;
    }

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
