using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using OpenTK.Mathematics;
using ResonanceLang;
using ResonanceLang.Runtime;
using Virtual3D.World;

namespace VirtualEngine.Resonance;

/// <summary>
/// Reusable cached reflection bridge: RL member get/set/call → public C# instance
/// properties and methods, walking the CLR type chain until a ceiling type.
/// </summary>
public sealed class CsReflectBridge : IRlHostBridge
{
    static readonly ConcurrentDictionary<Type, TypeMembers> Cache = new();
    static readonly ConcurrentDictionary<Type, TypeMembers> StaticCache = new();
    [ThreadStatic] static Vector3[]? t_vec3Scratch;

    readonly ResonanceRT _rt;
    readonly HashSet<Type> _ceilings;
    readonly ConcurrentDictionary<object, RlObject> _hostWrappers = new(ReferenceEqualityComparer.Instance);

    /// <param name="rt">Runtime used to allocate Maths Vec* wrappers and RL class stubs.</param>
    /// <param name="ceilings">Inclusive stop types (members on the ceiling are included; base of ceiling is not).</param>
    public CsReflectBridge(ResonanceRT rt, params Type[] ceilings)
    {
        _rt = rt ?? throw new ArgumentNullException(nameof(rt));
        _ceilings = new HashSet<Type>(ceilings.Length == 0
            ? new[] { typeof(GameObject) }
            : ceilings);
    }

    /// <summary>
    /// Default scene ceiling is <see cref="GameObject"/> so GraphNode/GameNode and
    /// NodeComponent/GameComponent walk up through Name/IsActive, stopping before <c>object</c>.
    /// Most-derived members win (e.g. GraphNode.Position Vector3 over GameObject.Position Vector2).
    /// </summary>
    public static CsReflectBridge ForScene(ResonanceRT rt) =>
        new(rt, typeof(GameObject));

    /// <summary>Map RL host base kind → CLR type used for IntelliSense catalogs.</summary>
    public static Type? ResolveHostClrType(string? rlHostKind) => rlHostKind switch
    {
        "GameNode" => typeof(GameNode),
        "FPSController" => typeof(FPSController),
        "GameComponent" => typeof(GameComponent),
        "NodeInteraction" => typeof(NodeInteraction),
        "GraphNode" => typeof(GraphNode),
        _ => null
    };

    public bool TryGetStatic(Type clrType, string name, out RlValue value)
    {
        value = RlValue.Null;
        if (clrType == null || string.IsNullOrEmpty(name)) return false;

        var members = GetStaticMembers(clrType);
        if (members.Properties.TryGetValue(name, out var prop) && prop.Getter != null)
        {
            try
            {
                value = ToRl(prop.Getter(null!));
                return true;
            }
            catch { return false; }
        }

        if (members.Fields.TryGetValue(name, out var field))
        {
            try
            {
                value = ToRl(field.Getter());
                return true;
            }
            catch { return false; }
        }

        return false;
    }

    public bool TrySetStatic(Type clrType, string name, RlValue value)
    {
        if (clrType == null || string.IsNullOrEmpty(name)) return false;

        var members = GetStaticMembers(clrType);
        if (members.Properties.TryGetValue(name, out var prop) && prop.Setter != null && prop.PropertyType != null)
        {
            if (!TryFromRl(value, prop.PropertyType, out var clr))
                return false;
            try
            {
                prop.Setter(null!, clr);
                return true;
            }
            catch { return false; }
        }

        if (members.Fields.TryGetValue(name, out var field) && field.Setter != null && field.FieldType != null)
        {
            if (!TryFromRl(value, field.FieldType, out var clr))
                return false;
            try
            {
                field.Setter(clr);
                return true;
            }
            catch { return false; }
        }

        return false;
    }

    public bool TryInvokeStatic(Type clrType, string name, IReadOnlyList<RlValue> args, out RlValue result)
    {
        result = RlValue.Null;
        if (clrType == null || string.IsNullOrEmpty(name)) return false;

        var members = GetStaticMembers(clrType);
        if (!members.Methods.TryGetValue(name, out var overloads) || overloads.Count == 0)
            return false;

        return TryInvokeOverloads(null, overloads, args, out result);
    }

    public bool TryConstruct(Type clrType, IReadOnlyList<RlValue> args, out RlValue value)
    {
        value = RlValue.Null;
        if (clrType == null) return false;

        try
        {
            foreach (var ctor in clrType.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
            {
                var ps = ctor.GetParameters();
                if (ps.Length != args.Count) continue;
                if (ps.Any(p => p.ParameterType.IsByRef || p.IsOut)) continue;
                var converted = new object?[ps.Length];
                bool ok = true;
                for (int i = 0; i < ps.Length; i++)
                {
                    if (!TryFromRl(args[i], ps[i].ParameterType, out converted[i]!))
                    {
                        ok = false;
                        break;
                    }
                }
                if (!ok) continue;
                value = ToRl(ctor.Invoke(converted));
                return true;
            }

            if (args.Count == 0)
            {
                value = ToRl(Activator.CreateInstance(clrType));
                return value.Kind != RlValueKind.Null || !clrType.IsValueType;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    public bool TryListMembers(string? rlHostKind, Type? clrType, out IReadOnlyList<RlHostMemberInfo> members)
    {
        members = Array.Empty<RlHostMemberInfo>();
        var type = clrType ?? ResolveHostClrType(rlHostKind);
        if (type == null) return false;

        var tm = GetMembers(type);
        var list = new List<RlHostMemberInfo>();

        foreach (var (name, prop) in tm.Properties)
        {
            list.Add(new RlHostMemberInfo(
                name,
                RlHostMemberKind.Property,
                FriendlyTypeName(prop.PropertyType),
                canRead: prop.Getter != null,
                canWrite: prop.Setter != null,
                parameterTypeNames: Array.Empty<string>(),
                requiredParameterCount: 0,
                declaringTypeName: type.Name));
        }

        foreach (var (name, overloads) in tm.Methods)
        {
            // Prefer the overload with the fewest required params for the catalog row
            var inv = overloads.OrderBy(o => o.RequiredCount).ThenBy(o => o.ParamTypes.Length).First();
            list.Add(new RlHostMemberInfo(
                name,
                RlHostMemberKind.Method,
                inv.ReturnType == typeof(void) ? "" : FriendlyTypeName(inv.ReturnType),
                canRead: false,
                canWrite: false,
                parameterTypeNames: inv.ParamTypes.Select(FriendlyTypeName).ToList(),
                requiredParameterCount: inv.RequiredCount,
                declaringTypeName: type.Name));
        }

        members = list;
        return true;
    }

    static string FriendlyTypeName(Type? t)
    {
        if (t == null) return "?";
        t = Nullable.GetUnderlyingType(t) ?? t;
        if (t == typeof(void)) return "";
        if (t == typeof(float) || t == typeof(double) || t == typeof(decimal)) return "float";
        if (t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte)) return "int";
        if (t == typeof(bool)) return "bool";
        if (t == typeof(string)) return "string";
        if (t == typeof(Vector2)) return "Vec2";
        if (t == typeof(Vector3)) return "Vec3";
        if (t == typeof(Vector4)) return "Vec4";
        if (t == typeof(Matrix3)) return "Matrix3";
        if (t == typeof(Matrix4)) return "Matrix4";
        if (t == typeof(Quaternion)) return "Quaternion";
        return t.Name;
    }

    public bool TryGet(object host, string name, out RlValue value)
    {
        value = RlValue.Null;
        if (host == null || string.IsNullOrEmpty(name)) return false;

        var members = GetMembers(host.GetType());
        if (!members.Properties.TryGetValue(name, out var prop) || prop.Getter == null)
            return false;

        object? raw;
        try { raw = prop.Getter(host); }
        catch { return false; }

        value = ToRl(raw);
        return true;
    }

    public bool TrySet(object host, string name, RlValue value)
    {
        if (host == null || string.IsNullOrEmpty(name)) return false;

        var members = GetMembers(host.GetType());
        if (!members.Properties.TryGetValue(name, out var prop) || prop.Setter == null || prop.PropertyType == null)
            return false;

        if (!TryFromRl(value, prop.PropertyType, out var clr))
            return false;

        try
        {
            prop.Setter(host, clr);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool TryInvoke(object host, string name, IReadOnlyList<RlValue> args, out RlValue result)
    {
        result = RlValue.Null;
        if (host == null || string.IsNullOrEmpty(name)) return false;

        var members = GetMembers(host.GetType());
        if (!members.Methods.TryGetValue(name, out var overloads) || overloads.Count == 0)
            return false;

        return TryInvokeOverloads(host, overloads, args, out result);
    }

    bool TryInvokeOverloads(object? host, List<MethodInvoker> overloads, IReadOnlyList<RlValue> args, out RlValue result)
    {
        result = RlValue.Null;

        for (int o = 0; o < overloads.Count; o++)
        {
            var inv = overloads[o];
            if (inv.ParamTypes.Length != args.Count) continue;
            var buf = new object?[args.Count];
            bool ok = true;
            for (int i = 0; i < args.Count; i++)
            {
                if (!TryFromRl(args[i], inv.ParamTypes[i], out buf[i]!))
                {
                    ok = false;
                    break;
                }
            }
            if (!ok) continue;
            try
            {
                var raw = inv.Invoke(host!, buf);
                result = inv.ReturnType == typeof(void) ? RlValue.Null : ToRl(raw);
                return true;
            }
            catch { return false; }
        }

        for (int o = 0; o < overloads.Count; o++)
        {
            var inv = overloads[o];
            if (args.Count > inv.ParamTypes.Length) continue;
            if (args.Count < inv.RequiredCount) continue;
            var buf = new object?[inv.ParamTypes.Length];
            bool ok = true;
            for (int i = 0; i < args.Count; i++)
            {
                if (!TryFromRl(args[i], inv.ParamTypes[i], out buf[i]!))
                {
                    ok = false;
                    break;
                }
            }
            if (!ok) continue;
            for (int i = args.Count; i < inv.ParamTypes.Length; i++)
                buf[i] = inv.DefaultValues[i];
            try
            {
                var raw = inv.Invoke(host!, buf);
                result = inv.ReturnType == typeof(void) ? RlValue.Null : ToRl(raw);
                return true;
            }
            catch { return false; }
        }

        return false;
    }

    TypeMembers GetMembers(Type type) =>
        Cache.GetOrAdd(type, BuildMembers);

    TypeMembers GetStaticMembers(Type type) =>
        StaticCache.GetOrAdd(type, BuildStaticMembers);

    TypeMembers BuildMembers(Type runtimeType)
    {
        var props = new Dictionary<string, PropAccessor>(StringComparer.Ordinal);
        var methods = new Dictionary<string, List<MethodInvoker>>(StringComparer.Ordinal);

        for (Type? t = runtimeType; t != null && t != typeof(object); t = t.BaseType)
        {
            foreach (var p in t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                if (p.GetIndexParameters().Length > 0) continue;
                if (props.ContainsKey(p.Name)) continue; // most-derived wins
                if (!IsConvertibleType(p.PropertyType) && p.GetMethod != null) continue;

                Func<object, object?>? getter = null;
                Action<object, object?>? setter = null;
                if (p.CanRead && p.GetMethod != null && p.GetMethod.IsPublic)
                    getter = CompileInstanceGetter(p.GetMethod);
                if (p.CanWrite && p.SetMethod != null && p.SetMethod.IsPublic && IsConvertibleType(p.PropertyType))
                    setter = CompileInstanceSetter(p.SetMethod);

                if (getter == null && setter == null) continue;
                props[p.Name] = new PropAccessor(getter, setter, p.PropertyType);
            }

            foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                if (m.IsSpecialName) continue; // property accessors
                if (m.IsGenericMethodDefinition) continue;
                if (m.ReturnType != typeof(void) && !IsConvertibleType(m.ReturnType)) continue;

                var ps = m.GetParameters();
                if (HasByRef(ps)) continue;
                if (!ParamsConvertible(ps)) continue;

                if (!methods.TryGetValue(m.Name, out var list))
                {
                    list = new List<MethodInvoker>();
                    methods[m.Name] = list;
                }

                // Skip exact duplicate signatures already collected from a more-derived type
                if (HasExactParams(list, ps)) continue;

                list.Add(CreateInvoker(m, ps));
            }

            if (_ceilings.Contains(t))
                break;
        }

        return new TypeMembers(props, methods);
    }

    TypeMembers BuildStaticMembers(Type runtimeType)
    {
        var props = new Dictionary<string, PropAccessor>(StringComparer.Ordinal);
        var methods = new Dictionary<string, List<MethodInvoker>>(StringComparer.Ordinal);
        var fields = new Dictionary<string, FieldAccessor>(StringComparer.Ordinal);

        const BindingFlags flags = BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy;

        foreach (var p in runtimeType.GetProperties(flags))
        {
            if (p.GetIndexParameters().Length > 0) continue;
            if (props.ContainsKey(p.Name)) continue;
            if (!IsConvertibleType(p.PropertyType) && p.GetMethod != null) continue;

            Func<object, object?>? getter = null;
            Action<object, object?>? setter = null;
            if (p.CanRead && p.GetMethod != null && p.GetMethod.IsPublic)
            {
                var get = p.GetMethod;
                getter = _ => get.Invoke(null, null);
            }
            if (p.CanWrite && p.SetMethod != null && p.SetMethod.IsPublic && IsConvertibleType(p.PropertyType))
            {
                var set = p.SetMethod;
                setter = (_, v) => set.Invoke(null, new[] { v });
            }
            if (getter == null && setter == null) continue;
            props[p.Name] = new PropAccessor(getter, setter, p.PropertyType);
        }

        foreach (var f in runtimeType.GetFields(flags))
        {
            if (fields.ContainsKey(f.Name)) continue;
            if (!IsConvertibleType(f.FieldType) && !f.FieldType.IsEnum) continue;
            var field = f;
            Func<object?> get = () => field.GetValue(null);
            Action<object?>? set = null;
            if (!field.IsLiteral && !field.IsInitOnly)
                set = v => field.SetValue(null, v);
            fields[f.Name] = new FieldAccessor(get, set, field.FieldType);
        }

        foreach (var m in runtimeType.GetMethods(flags))
        {
            if (m.IsSpecialName) continue;
            if (m.IsGenericMethodDefinition) continue;
            if (m.ReturnType != typeof(void) && !IsConvertibleType(m.ReturnType)) continue;

            var ps = m.GetParameters();
            if (HasByRef(ps)) continue;
            if (!ParamsConvertible(ps)) continue;

            if (!methods.TryGetValue(m.Name, out var list))
            {
                list = new List<MethodInvoker>();
                methods[m.Name] = list;
            }
            if (HasExactParams(list, ps)) continue;
            list.Add(CreateInvoker(m, ps));
        }

        return new TypeMembers(props, methods, fields);
    }

    static bool HasByRef(ParameterInfo[] ps)
    {
        for (int i = 0; i < ps.Length; i++)
            if (ps[i].ParameterType.IsByRef || ps[i].IsOut) return true;
        return false;
    }

    static bool ParamsConvertible(ParameterInfo[] ps)
    {
        for (int i = 0; i < ps.Length; i++)
            if (!IsConvertibleType(ps[i].ParameterType)) return false;
        return true;
    }

    static bool HasExactParams(List<MethodInvoker> list, ParameterInfo[] ps)
    {
        for (int i = 0; i < list.Count; i++)
            if (ParamsEqual(list[i].ParamTypes, ps)) return true;
        return false;
    }

    static MethodInvoker CreateInvoker(MethodInfo m, ParameterInfo[] ps)
    {
        var types = new Type[ps.Length];
        var defaults = new object?[ps.Length];
        int required = ps.Length;
        for (int i = 0; i < ps.Length; i++)
        {
            types[i] = ps[i].ParameterType;
            if (ps[i].HasDefaultValue)
            {
                if (required == ps.Length) required = i;
                defaults[i] = ps[i].DefaultValue;
            }
        }

        var method = m;
        return new MethodInvoker(
            types,
            required,
            defaults,
            method.ReturnType,
            (o, a) => method.Invoke(o, a));
    }

    static Func<object, object?> CompileInstanceGetter(MethodInfo get)
    {
        try
        {
            var obj = System.Linq.Expressions.Expression.Parameter(typeof(object), "o");
            var cast = System.Linq.Expressions.Expression.Convert(obj, get.DeclaringType!);
            var call = System.Linq.Expressions.Expression.Call(cast, get);
            var box = get.ReturnType.IsValueType
                ? System.Linq.Expressions.Expression.Convert(call, typeof(object))
                : (System.Linq.Expressions.Expression)call;
            return System.Linq.Expressions.Expression.Lambda<Func<object, object?>>(box, obj).Compile();
        }
        catch
        {
            return o => get.Invoke(o, null);
        }
    }

    static Action<object, object?> CompileInstanceSetter(MethodInfo set)
    {
        try
        {
            var obj = System.Linq.Expressions.Expression.Parameter(typeof(object), "o");
            var val = System.Linq.Expressions.Expression.Parameter(typeof(object), "v");
            var castObj = System.Linq.Expressions.Expression.Convert(obj, set.DeclaringType!);
            var paramType = set.GetParameters()[0].ParameterType;
            var castVal = System.Linq.Expressions.Expression.Convert(val, paramType);
            var call = System.Linq.Expressions.Expression.Call(castObj, set, castVal);
            return System.Linq.Expressions.Expression.Lambda<Action<object, object?>>(call, obj, val).Compile();
        }
        catch
        {
            return (o, v) => set.Invoke(o, new[] { v });
        }
    }

    static bool ParamsEqual(Type[] a, ParameterInfo[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i].ParameterType) return false;
        return true;
    }

    static bool IsConvertibleType(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsPrimitive || type == typeof(string) || type == typeof(decimal)) return true;
        if (type.IsEnum) return true;
        if (type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Vector4)) return true;
        if (type == typeof(Matrix3) || type == typeof(Matrix4)) return true;
        if (type == typeof(Quaternion)) return true;
        if (typeof(GraphNode).IsAssignableFrom(type)) return true;
        if (typeof(NodeComponent).IsAssignableFrom(type)) return true;
        if (typeof(GameObject).IsAssignableFrom(type)) return true;
        // Any C# list / array / enumerable for foreach + HostBridge get
        if (typeof(IEnumerable).IsAssignableFrom(type) && type != typeof(string)) return true;
        return false;
    }

    static bool IsEnumerableHost(object raw) =>
        raw is IEnumerable and not string and not GraphNode and not NodeComponent and not GameObject;

    RlValue ToRl(object? raw)
    {
        if (raw == null) return RlValue.Null;

        // OpenTK maths → RL Maths Vec/Matrix (only at this host boundary)
        if (RlMathInterop.TryToRl(_rt, raw, out var mathVal))
            return mathVal;

        switch (raw)
        {
            case bool b: return RlValue.FromBool(b);
            case string s: return RlValue.FromString(s);
            case float f: return RlValue.FromNumber(f);
            case double d: return RlValue.FromNumber(d);
            case int i: return RlValue.FromNumber(i);
            case long l: return RlValue.FromNumber(l);
            case short sh: return RlValue.FromNumber(sh);
            case byte by: return RlValue.FromNumber(by);
            case uint ui: return RlValue.FromNumber(ui);
            // Numeric enum values so RL can pass MouseButton/Keys into int/enum params
            // (e.g. GameInput.IsButtonDown(MouseButton.Right)) without a cast.
            case Enum e: return RlValue.FromNumber(Convert.ToDouble(e, CultureInfo.InvariantCulture));
            case GraphNode gn: return WrapHost(gn, PreferClass(gn, "GameNode"));
            case NodeComponent nc: return WrapHost(nc, PreferClass(nc, "GameComponent"));
            case GameObject go: return WrapHost(go, "GameNode");
            default:
                if (raw.GetType().IsEnum)
                    return RlValue.FromNumber(Convert.ToDouble(raw, CultureInfo.InvariantCulture));
                // List<T>, T[], IList, GraphChildren, and any other IEnumerable from C#
                if (IsEnumerableHost(raw))
                    return RlValue.FromSequence(new RlHostSequence((IEnumerable)raw, ToRl));
                // Opaque CLR reference (RayCastHit, etc.) — HostBridge reflects members
                if (raw.GetType().IsClass || raw.GetType().IsValueType)
                    return WrapOpaque(raw);
                return RlValue.FromString(Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "");
        }
    }

    RlValue WrapOpaque(object host)
    {
        if (_hostWrappers.TryGetValue(host, out var cached))
        {
            cached.Host = host;
            return RlValue.FromObject(cached);
        }

        if (!_rt.TryGetClass("GameNode", out var type))
            return RlValue.FromString(host.ToString() ?? "");

        if (!_rt.TryNew(type.Name, out var proxy))
            proxy = new RlObject(type);
        proxy.Host = host;
        _hostWrappers[host] = proxy;
        return RlValue.FromObject(proxy);
    }

    string PreferClass(object host, string fallback)
    {
        // Prefer matching RL class name when host is an Rl* bridge with ClassName set.
        if (host is RlFpsController rlf && !string.IsNullOrWhiteSpace(rlf.ClassName) &&
            _rt.TryGetClass(rlf.ClassName, out _))
            return rlf.ClassName;
        if (host is RlGameNode rln && !string.IsNullOrWhiteSpace(rln.ClassName) &&
            _rt.TryGetClass(rln.ClassName, out _))
            return rln.ClassName;
        if (host is RlGameComponent rlc && !string.IsNullOrWhiteSpace(rlc.ClassName) &&
            _rt.TryGetClass(rlc.ClassName, out _))
            return rlc.ClassName;
        if (host is FPSController && _rt.TryGetClass("FPSController", out _)) return "FPSController";
        if (host is GameNode && _rt.TryGetClass("GameNode", out _)) return "GameNode";
        if (host is GameComponent && _rt.TryGetClass("GameComponent", out _)) return "GameComponent";
        if (host is GraphNode && _rt.TryGetClass("GameNode", out _)) return "GameNode";
        if (host is NodeComponent && _rt.TryGetClass("GameComponent", out _)) return "GameComponent";
        return fallback;
    }

    RlValue WrapHost(object host, string rlClassName)
    {
        if (host is RlFpsController boundFps && boundFps.TryGetInstance(out var existingFps))
        {
            existingFps.Host = boundFps;
            return RlValue.FromObject(existingFps);
        }
        if (host is RlGameNode boundNode && boundNode.TryGetInstance(out var existingNode))
        {
            existingNode.Host = boundNode;
            return RlValue.FromObject(existingNode);
        }
        if (host is RlGameComponent boundComp)
        {
            // Component instances are rebound each EnsureBound; wrap lightly if no live RL instance API.
        }

        if (_hostWrappers.TryGetValue(host, out var cached))
        {
            cached.Host = host;
            return RlValue.FromObject(cached);
        }

        if (!_rt.TryGetClass(rlClassName, out var type) &&
            !_rt.TryGetClass("GameNode", out type))
            return RlValue.FromString(host.ToString() ?? "");

        if (!_rt.TryNew(type.Name, out var proxy))
            proxy = new RlObject(type);

        proxy.Host = host;
        _hostWrappers[host] = proxy;
        return RlValue.FromObject(proxy);
    }

    static bool TryFromRl(RlValue value, Type targetType, out object? clr)
    {
        clr = null;
        targetType = Nullable.GetUnderlyingType(targetType) ?? targetType;

        if (value.Kind == RlValueKind.Null)
        {
            if (targetType.IsValueType && Nullable.GetUnderlyingType(targetType) == null)
                return false;
            clr = null;
            return true;
        }

        try
        {
            if (targetType == typeof(bool))
            {
                clr = value.AsBool();
                return true;
            }
            if (targetType == typeof(string))
            {
                clr = value.AsString();
                return true;
            }
            if (targetType == typeof(float))
            {
                clr = (float)value.AsNumber();
                return true;
            }
            if (targetType == typeof(double))
            {
                clr = value.AsNumber();
                return true;
            }
            if (targetType == typeof(int))
            {
                clr = (int)value.AsNumber();
                return true;
            }
            if (targetType == typeof(long))
            {
                clr = (long)value.AsNumber();
                return true;
            }
            if (targetType.IsEnum)
            {
                if (value.Kind == RlValueKind.String)
                {
                    clr = Enum.Parse(targetType, value.AsString(), ignoreCase: true);
                    return true;
                }
                clr = Enum.ToObject(targetType, (int)value.AsNumber());
                return true;
            }
            // RL Maths Vec/Matrix → OpenTK (only when the C# member expects OpenTK)
            if (RlMathInterop.TryFromRl(value, targetType, out clr))
                return true;

            // Pass RL GClass / script instances into HostBridge APIs (e.g. SetMeshFromComputeWrite)
            if (targetType == typeof(RlObject) && value.Kind == RlValueKind.Object)
            {
                clr = value.AsObject();
                return true;
            }

            if (typeof(GameObject).IsAssignableFrom(targetType) && value.Kind == RlValueKind.Object)
            {
                var host = value.AsObject().Host;
                if (host != null && targetType.IsInstanceOfType(host))
                {
                    clr = host;
                    return true;
                }
                return false;
            }

            // RL List of Maths Vec3/Vec4 → Vector3[] (mesh deformation, etc.)
            if (targetType == typeof(Vector3[]) && value.Kind == RlValueKind.List)
            {
                var rlList = (RlList)value.Raw!;
                int n = rlList.Count;
                var arr = t_vec3Scratch;
                if (arr == null || arr.Length != n)
                    t_vec3Scratch = arr = new Vector3[n];
                for (int i = 0; i < n; i++)
                {
                    if (!RlMathInterop.TryFromRl(rlList[i], typeof(Vector3), out var v) || v is not Vector3 v3)
                        return false;
                    arr[i] = v3;
                }
                clr = arr;
                return true;
            }

            // RL List → IEnumerable / List<GraphNode> for RayCast ignore lists, etc.
            if (typeof(IEnumerable).IsAssignableFrom(targetType) && targetType != typeof(string) &&
                value.Kind == RlValueKind.List)
            {
                var rlList = (RlList)value.Raw!;
                var items = new List<object?>();
                foreach (var item in rlList.Items)
                {
                    if (item.Kind == RlValueKind.Object && item.AsObject().Host != null)
                        items.Add(item.AsObject().Host);
                    else if (item.Kind != RlValueKind.Null)
                        items.Add(item.Raw);
                }

                if (targetType.IsAssignableFrom(typeof(List<GraphNode>)))
                {
                    var nodes = new List<GraphNode>();
                    foreach (var o in items)
                        if (o is GraphNode gn) nodes.Add(gn);
                    clr = nodes;
                    return true;
                }

                clr = items;
                return true;
            }

            // Opaque host already boxed
            if (value.Kind == RlValueKind.Object && value.AsObject().Host != null &&
                targetType.IsInstanceOfType(value.AsObject().Host))
            {
                clr = value.AsObject().Host;
                return true;
            }

            if (value.Kind == RlValueKind.Number && targetType.IsPrimitive)
            {
                clr = Convert.ChangeType(value.AsNumber(), targetType, CultureInfo.InvariantCulture);
                return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    sealed class TypeMembers
    {
        public TypeMembers(
            Dictionary<string, PropAccessor> properties,
            Dictionary<string, List<MethodInvoker>> methods,
            Dictionary<string, FieldAccessor>? fields = null)
        {
            Properties = properties;
            Methods = methods;
            Fields = fields ?? new Dictionary<string, FieldAccessor>(StringComparer.Ordinal);
        }

        public Dictionary<string, PropAccessor> Properties { get; }
        public Dictionary<string, List<MethodInvoker>> Methods { get; }
        public Dictionary<string, FieldAccessor> Fields { get; }
    }

    sealed class FieldAccessor
    {
        public FieldAccessor(Func<object?> getter, Action<object?>? setter, Type fieldType)
        {
            Getter = getter;
            Setter = setter;
            FieldType = fieldType;
        }

        public Func<object?> Getter { get; }
        public Action<object?>? Setter { get; }
        public Type FieldType { get; }
    }

    sealed class PropAccessor
    {
        public PropAccessor(Func<object, object?>? getter, Action<object, object?>? setter, Type? propertyType)
        {
            Getter = getter;
            Setter = setter;
            PropertyType = propertyType;
        }

        public Func<object, object?>? Getter { get; }
        public Action<object, object?>? Setter { get; }
        public Type? PropertyType { get; }
    }

    sealed class MethodInvoker
    {
        public MethodInvoker(
            Type[] paramTypes,
            int requiredCount,
            object?[] defaultValues,
            Type returnType,
            Func<object, object?[], object?> invoke)
        {
            ParamTypes = paramTypes;
            RequiredCount = requiredCount;
            DefaultValues = defaultValues;
            ReturnType = returnType;
            Invoke = invoke;
        }

        public Type[] ParamTypes { get; }
        public int RequiredCount { get; }
        public object?[] DefaultValues { get; }
        public Type ReturnType { get; }
        public Func<object, object?[], object?> Invoke { get; }
    }

    sealed class ReferenceEqualityComparer : IEqualityComparer<object>
    {
        public static readonly ReferenceEqualityComparer Instance = new();
        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);
        public int GetHashCode(object obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
