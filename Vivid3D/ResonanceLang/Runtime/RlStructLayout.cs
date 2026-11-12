using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using ResonanceLang.Ast;

namespace ResonanceLang.Runtime;

/// <summary>
/// Emits a real .NET value type for a <c>struct</c> whose fields are all numeric or boolean
/// (<c>float</c>, <c>double</c>, <c>int</c>, <c>bool</c>). The emitted type has one public field per
/// script field, in declaration order, so an instance is stored inline with no dictionary.
/// Structs with other field types are not emitted (<see cref="TryEmit"/> returns false) and keep
/// the object representation.
/// </summary>
public static class RlStructLayout
{
    private static readonly object Gate = new();
    private static readonly Dictionary<RlClassType, RlStructInfo?> Cache = new(ReferenceEqualityComparer.Instance);
    private static AssemblyBuilder? _assembly;
    private static ModuleBuilder? _module;

    /// <summary>Emitted layout for a struct type, or false when the type is not eligible.</summary>
    public static bool TryEmit(RlClassType type, out RlStructInfo info)
    {
        lock (Gate)
        {
            if (!Cache.TryGetValue(type, out var cached))
            {
                cached = Build(type);
                Cache[type] = cached;
            }
            info = cached!;
            return cached != null;
        }
    }

    private static RlStructInfo? Build(RlClassType type)
    {
        var decl = type.Decl;
        if (!decl.IsStruct)
            return null;

        var names = new List<string>();
        var clrTypes = new List<Type>();
        foreach (var member in decl.Members)
        {
            if (member is not FieldDecl field || field.IsStatic)
                continue;
            if (!TryNumericType(field.TypeName, out var clr))
                return null;   // non-numeric field: not eligible for emission
            names.Add(field.Name);
            clrTypes.Add(clr);
        }

        EnsureModule();
        var tb = _module!.DefineType(
            "RlStruct_" + type.Name + "_" + Guid.NewGuid().ToString("N"),
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.SequentialLayout,
            typeof(ValueType));
        var fields = new FieldBuilder[names.Count];
        for (int i = 0; i < names.Count; i++)
            fields[i] = tb.DefineField(names[i], clrTypes[i], FieldAttributes.Public);
        Type emitted = tb.CreateType();
        return new RlStructInfo(emitted, names.ToArray(), clrTypes.ToArray());
    }

    private static void EnsureModule()
    {
        if (_module != null)
            return;
        _assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("RlStructs"), AssemblyBuilderAccess.Run);
        _module = _assembly.DefineDynamicModule("RlStructs");
    }

    /// <summary>Reads a field of an emitted struct instance as an RL value.</summary>
    public static bool TryGetPayloadField(object box, RlStructInfo info, string name, out RlValue value)
    {
        int index = info.IndexOf(name);
        if (index < 0)
        {
            value = RlValue.Null;
            return false;
        }
        // Compiled accessor: no reflection and no boxing of the field value.
        double n = info.ReadNumber(box, index);
        value = info.FieldTypes[index] == typeof(bool)
            ? RlValue.FromBool(n != 0)
            : RlValue.FromNumber(n);
        return true;
    }

    /// <summary>Writes a field of an emitted struct instance. The boxed instance is updated in place.</summary>
    public static void SetPayloadField(object box, RlStructInfo info, string name, RlValue value)
    {
        int index = info.IndexOf(name);
        if (index < 0)
            throw new RlRuntimeException($"Struct '{info.ClrType.Name}' has no field '{name}'");
        // bool → 0/1, int truncates like the C# cast, float narrows in the accessor.
        double n = info.FieldTypes[index] == typeof(bool) ? (value.AsBool() ? 1 : 0) : value.AsNumber();
        info.WriteNumber(box, index, n);
    }

    /// <summary>Copies an emitted struct instance (value semantics: the copy is independent).</summary>
    public static object ClonePayload(object box, RlStructInfo info)
    {
        return info.CloneBox(box);
    }

    private static bool TryNumericType(string? typeName, out Type clr)
    {
        switch (typeName)
        {
            case null:
            case "float":
                clr = typeof(float);
                return typeName != null;
            case "double":
                clr = typeof(double);
                return true;
            case "int":
                clr = typeof(int);
                return true;
            case "bool":
                clr = typeof(bool);
                return true;
            default:
                clr = typeof(void);
                return false;
        }
    }
}

/// <summary>Emitted value type for one struct: its CLR type, field order and field lookup.</summary>
public sealed class RlStructInfo
{
    private readonly Dictionary<string, FieldInfo> _fields = new(StringComparer.Ordinal);

    public RlStructInfo(Type clrType, string[] fieldNames, Type[] fieldTypes)
    {
        ClrType = clrType;
        FieldNames = fieldNames;
        FieldTypes = fieldTypes;
        for (int i = 0; i < fieldNames.Length; i++)
        {
            _fields[fieldNames[i]] = clrType.GetField(fieldNames[i])!;
            _index[fieldNames[i]] = i;
        }
    }

    public Type ClrType { get; }
    public string[] FieldNames { get; }
    public Type[] FieldTypes { get; }

    public bool HasField(string name) => _fields.ContainsKey(name);

    readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    Func<object, double>[]? _readers;
    Action<object, double>[]? _writers;

    Action<object, byte[], int>? _bulkCopy;
    bool _bulkChecked;

    /// <summary>
    /// Copies one std430 element from a byte array straight into a boxed instance, in one block copy.
    /// Null when the CLR layout differs from std430: a <c>bool</c> field is one byte in the CLR but four in std430.
    /// For float, double and int fields the sequential CLR layout and std430 agree, offset for offset and in size.
    /// </summary>
    public Action<object, byte[], int>? BulkCopy
    {
        get
        {
            if (!_bulkChecked)
            {
                _bulkChecked = true;
                if (FieldTypes.All(t => t != typeof(bool)))
                    _bulkCopy = (Action<object, byte[], int>)typeof(RlStructInfo)
                        .GetMethod(nameof(CopyBox), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                        .MakeGenericMethod(ClrType)
                        .CreateDelegate(typeof(Action<object, byte[], int>));
            }
            return _bulkCopy;
        }
    }

    static void CopyBox<T>(object box, byte[] src, int offset) where T : struct
    {
        ref T value = ref System.Runtime.CompilerServices.Unsafe.Unbox<T>(box);
        ref byte dst = ref System.Runtime.CompilerServices.Unsafe.As<T, byte>(ref value);
        System.Runtime.CompilerServices.Unsafe.CopyBlockUnaligned(
            ref dst, ref src[offset], (uint)System.Runtime.CompilerServices.Unsafe.SizeOf<T>());
    }

    /// <summary>Position of a field in declaration (slot) order, or -1.</summary>
    public int IndexOf(string name) => _index.TryGetValue(name, out int i) ? i : -1;

    /// <summary>Reads a numeric field of a boxed instance as a double. Field must be float, double or int.</summary>
    public double ReadNumber(object box, int index) =>
        (_readers ??= BuildReaders())[index](box);

    /// <summary>Writes a numeric field of a boxed instance in place (no copy, no boxing of the value).</summary>
    public void WriteNumber(object box, int index, double value) =>
        (_writers ??= BuildWriters())[index](box, value);

    // The accessors are emitted once per field with DynamicMethod. Unsafe.Unbox<T> returns a managed
    // reference into the box, so loads and stores touch the boxed struct directly.
    static readonly System.Reflection.MethodInfo UnboxMethod =
        typeof(System.Runtime.CompilerServices.Unsafe).GetMethods()
            .First(m => m.Name == "Unbox" && m.IsGenericMethodDefinition);

    Func<object, double>[] BuildReaders()
    {
        var result = new Func<object, double>[_fields.Count];
        for (int i = 0; i < FieldNames.Length; i++)
        {
            var fi = _fields[FieldNames[i]];
            var dm = new System.Reflection.Emit.DynamicMethod(
                "rl_get_" + FieldNames[i], typeof(double), new[] { typeof(object) }, typeof(RlStructInfo).Module, skipVisibility: true);
            var il = dm.GetILGenerator();
            il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
            il.Emit(System.Reflection.Emit.OpCodes.Call, UnboxMethod.MakeGenericMethod(ClrType));
            il.Emit(System.Reflection.Emit.OpCodes.Ldfld, fi);
            il.Emit(System.Reflection.Emit.OpCodes.Conv_R8);
            il.Emit(System.Reflection.Emit.OpCodes.Ret);
            result[i] = (Func<object, double>)dm.CreateDelegate(typeof(Func<object, double>));
        }
        return result;
    }

    Action<object, double>[] BuildWriters()
    {
        var result = new Action<object, double>[_fields.Count];
        for (int i = 0; i < FieldNames.Length; i++)
        {
            var fi = _fields[FieldNames[i]];
            var dm = new System.Reflection.Emit.DynamicMethod(
                "rl_set_" + FieldNames[i], typeof(void), new[] { typeof(object), typeof(double) }, typeof(RlStructInfo).Module, skipVisibility: true);
            var il = dm.GetILGenerator();
            il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
            il.Emit(System.Reflection.Emit.OpCodes.Call, UnboxMethod.MakeGenericMethod(ClrType));
            il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
            if (fi.FieldType == typeof(float))
                il.Emit(System.Reflection.Emit.OpCodes.Conv_R4);
            else if (fi.FieldType == typeof(int) || fi.FieldType == typeof(bool))
                il.Emit(System.Reflection.Emit.OpCodes.Conv_I4);
            // double: value is already the field type
            il.Emit(System.Reflection.Emit.OpCodes.Stfld, fi);
            il.Emit(System.Reflection.Emit.OpCodes.Ret);
            result[i] = (Action<object, double>)dm.CreateDelegate(typeof(Action<object, double>));
        }
        return result;
    }

    public FieldInfo? GetFieldInfo(string name) =>
        _fields.TryGetValue(name, out var fi) ? fi : null;

    Func<object>? _newBox;
    Func<object, object>? _copyBox;

    /// <summary>A new zero-initialised boxed instance (compiled once; replaces Activator.CreateInstance per construction).</summary>
    public object NewBox() => (_newBox ??= BuildNewBox())();

    /// <summary>A new boxed copy with its own storage (compiled once; replaces reflection-based field copies).</summary>
    public object CloneBox(object box) => (_copyBox ??= BuildCopyBox())(box);

    Func<object> BuildNewBox()
    {
        var body = System.Linq.Expressions.Expression.Convert(
            System.Linq.Expressions.Expression.New(ClrType), typeof(object));
        return System.Linq.Expressions.Expression.Lambda<Func<object>>(body).Compile();
    }

    Func<object, object> BuildCopyBox()
    {
        var p = System.Linq.Expressions.Expression.Parameter(typeof(object), "box");
        // Unbox into a value copy, then box it again: the result never shares storage with the source.
        var body = System.Linq.Expressions.Expression.Convert(
            System.Linq.Expressions.Expression.Convert(p, ClrType), typeof(object));
        return System.Linq.Expressions.Expression.Lambda<Func<object, object>>(body, p).Compile();
    }
}
