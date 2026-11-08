using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using OpenTK.Mathematics;
using ResonanceLang;
using ResonanceLang.Compile;
using ResonanceLang.Runtime;
using Virtual3D.UI;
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
        "HudBase" => typeof(HudBase),
        "UIControl" => typeof(UIControl),
        "InGameUI" => typeof(InGameUI),
        "GameGlobal" => typeof(GameGlobal),
        "CustomEvent" => typeof(CustomEvent),
        "State" => typeof(Virtual3D.States.State),
        "GameState" => typeof(Virtual3D.States.GameState),
        _ => null
    };

    /// <summary>Box a CLR value the way host member reads do (Vec*, enums, opaque objects).</summary>
    public RlValue Export(object? value) => ToRl(value);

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

    /// <summary>
    /// Static call from a compiled call site: caches the single exact-arity overload on the site, like
    /// <see cref="TryInvokeSite"/> does for instance methods.
    /// </summary>
    public bool TryInvokeStaticSite(Type clrType, RlHostCallSite site, IReadOnlyList<RlValue> args, out RlValue result)
    {
        result = RlValue.Null;
        if (clrType == null || string.IsNullOrEmpty(site.Name)) return false;

        if (ReferenceEquals(site.HostType, clrType) && site.Cache is MethodInvoker variadic
            && ArityApplies(variadic, args.Count) && (variadic.IsParamArray || variadic.ParamTypes.Length != args.Count))
        {
            var vt = variadic.TypedFor(args.Count, _rt);
            if (vt != null && vt.KindsMatch(args) && vt.Invoke(null!, args) is { } tv)
            {
                result = tv;
                return true;
            }
        }

        if (ReferenceEquals(site.HostType, clrType) && site.Cache is MethodInvoker cached
            && !cached.IsParamArray && cached.ParamTypes.Length == args.Count)
        {
            var typed = cached.TypedFor(args.Count, _rt);
            if (typed != null && typed.KindsMatch(args) && typed.Invoke(null!, args) is { } tv)
            {
                // Exceptions are not caught here: the method already ran, and a retry would duplicate its side effects.
                result = tv;
                return true;
            }

            var buf = new object?[args.Count];
            bool ok = true;
            for (int i = 0; i < args.Count; i++)
            {
                if (!TryFromRl(args[i], cached.ParamTypes[i], out buf[i]!))
                {
                    ok = false;
                    break;
                }
            }
            if (ok)
            {
                // Exceptions are not caught here: the method already ran, and a retry would duplicate its side effects.
                var raw = cached.Invoke(null!, buf);
                result = cached.ReturnType == typeof(void) ? RlValue.Null : ToRl(raw);
                return true;
            }
        }

        var members = GetStaticMembers(clrType);
        if (!members.Methods.TryGetValue(site.Name, out var overloads) || overloads.Count == 0)
            return false;

        MethodInvoker? unique = null;
        int matches = 0;
        for (int o = 0; o < overloads.Count; o++)
        {
            var inv = overloads[o];
            if (!ArityApplies(inv, args.Count)) continue;
            unique = inv;
            matches++;
        }
        if (matches == 1 && unique != null)
        {
            site.HostType = clrType;
            site.Cache = unique;
        }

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

    /// <summary>
    /// Property read from a compiled site: the resolved accessor is cached on the site, keyed by the host's type.
    /// </summary>
    public bool TryGetSite(object host, RlHostCallSite site, out RlValue value)
    {
        value = RlValue.Null;
        if (host == null || string.IsNullOrEmpty(site.Name)) return false;

        var hostType = host.GetType();
        PropAccessor? prop;
        if (ReferenceEquals(site.HostType, hostType) && site.Cache is PropAccessor cached && cached.Getter != null)
        {
            prop = cached;
        }
        else
        {
            var members = GetMembers(hostType);
            if (!members.Properties.TryGetValue(site.Name, out prop) || prop.Getter == null)
                return false;
            site.HostType = hostType;
            site.Cache = prop;
        }

        object? raw;
        try { raw = prop.Getter!(host); }
        catch { return false; }

        value = ToRl(raw);
        return true;
    }

    /// <summary>Property write from a compiled site, with the accessor cached on the site (see <see cref="TryGetSite"/>).</summary>
    public bool TrySetSite(object host, RlHostCallSite site, RlValue value)
    {
        if (host == null || string.IsNullOrEmpty(site.Name)) return false;

        var hostType = host.GetType();
        PropAccessor prop;
        if (ReferenceEquals(site.HostType, hostType) && site.Cache is PropAccessor cached && cached.Setter != null)
        {
            prop = cached;
        }
        else
        {
            var members = GetMembers(hostType);
            if (!members.Properties.TryGetValue(site.Name, out prop) || prop.Setter == null || prop.PropertyType == null)
                return false;
            site.HostType = hostType;
            site.Cache = prop;
        }

        if (!TryFromRl(value, prop.PropertyType!, out var clr))
            return false;
        try
        {
            prop.Setter!(host, clr);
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

        // Exact arity (non-params) first.
        for (int o = 0; o < overloads.Count; o++)
        {
            var inv = overloads[o];
            if (inv.IsParamArray) continue;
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
            // Exceptions are not caught here: the method already ran, and a retry would duplicate its side effects.
            var raw = inv.Invoke(host!, buf);
            result = inv.ReturnType == typeof(void) ? RlValue.Null : ToRl(raw);
            return true;
        }

        // `params` methods: pack trailing RL args into the final array parameter.
        for (int o = 0; o < overloads.Count; o++)
        {
            var inv = overloads[o];
            if (!inv.IsParamArray || inv.ParamTypes.Length == 0) continue;
            int fixedCount = inv.ParamTypes.Length - 1;
            if (args.Count < inv.RequiredCount) continue;
            if (args.Count < fixedCount) continue;

            var elemType = inv.ParamTypes[^1].GetElementType() ?? typeof(object);
            var buf = new object?[inv.ParamTypes.Length];
            bool ok = true;
            for (int i = 0; i < fixedCount; i++)
            {
                if (!TryFromRl(args[i], inv.ParamTypes[i], out buf[i]!))
                {
                    ok = false;
                    break;
                }
            }
            if (!ok) continue;

            int packLen = args.Count - fixedCount;
            var packed = Array.CreateInstance(elemType, packLen);
            for (int i = 0; i < packLen; i++)
            {
                if (!TryFromRl(args[fixedCount + i], elemType, out var el) || el == null && elemType.IsValueType)
                {
                    ok = false;
                    break;
                }
                packed.SetValue(el, i);
            }
            if (!ok) continue;
            buf[^1] = packed;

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
            if (inv.IsParamArray) continue;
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
        bool paramArray = ps.Length > 0 && Attribute.IsDefined(ps[^1], typeof(ParamArrayAttribute));
        for (int i = 0; i < ps.Length; i++)
        {
            types[i] = ps[i].ParameterType;
            if (ps[i].HasDefaultValue)
            {
                if (required == ps.Length) required = i;
                defaults[i] = ps[i].DefaultValue;
            }
        }
        // `params T[]` — fixed prefix is required; the array itself may be empty.
        if (paramArray && required == ps.Length)
            required = ps.Length - 1;

        var method = m;
        return new MethodInvoker(
            types,
            required,
            defaults,
            method.ReturnType,
            LazyCompiledInvoke(method, ps),
            paramArray,
            method);
    }

    /// <summary>
    /// Compiled call delegate built on first use (not at member-scan time, so large host types do not
    /// compile hundreds of methods up front). Falls back to reflection if compilation fails.
    /// </summary>
    static Func<object, object?[], object?> LazyCompiledInvoke(MethodInfo method, ParameterInfo[] ps)
    {
        Func<object, object?[], object?>? compiled = null;
        return (o, a) =>
        {
            compiled ??= CompileInvoke(method, ps);
            return compiled(o, a);
        };
    }

    static Func<object, object?[], object?> CompileInvoke(MethodInfo method, ParameterInfo[] ps)
    {
        try
        {
            var oP = System.Linq.Expressions.Expression.Parameter(typeof(object), "o");
            var aP = System.Linq.Expressions.Expression.Parameter(typeof(object?[]), "a");
            var callArgs = new System.Linq.Expressions.Expression[ps.Length];
            for (int i = 0; i < ps.Length; i++)
            {
                callArgs[i] = System.Linq.Expressions.Expression.Convert(
                    System.Linq.Expressions.Expression.ArrayIndex(aP, System.Linq.Expressions.Expression.Constant(i)),
                    ps[i].ParameterType);
            }
            System.Linq.Expressions.Expression call = method.IsStatic
                ? System.Linq.Expressions.Expression.Call(method, callArgs)
                : System.Linq.Expressions.Expression.Call(
                    System.Linq.Expressions.Expression.Convert(oP, method.DeclaringType!), method, callArgs);
            System.Linq.Expressions.Expression body = method.ReturnType == typeof(void)
                ? System.Linq.Expressions.Expression.Block(call, System.Linq.Expressions.Expression.Constant(null, typeof(object)))
                : System.Linq.Expressions.Expression.Convert(call, typeof(object));
            return System.Linq.Expressions.Expression
                .Lambda<Func<object, object?[], object?>>(body, oP, aP)
                .Compile();
        }
        catch
        {
            return (o, a) => method.Invoke(o, a);
        }
    }

    /// <summary>
    /// Host call from a compiled RL call site. Caches the single exact-arity overload for the host's
    /// CLR type on the site; anything else goes through full overload resolution as before.
    /// </summary>
    public bool TryInvokeSite(object host, RlHostCallSite site, IReadOnlyList<RlValue> args, out RlValue result)
    {
        result = RlValue.Null;
        if (host == null || string.IsNullOrEmpty(site.Name)) return false;

        var hostType = host.GetType();
        if (ReferenceEquals(site.HostType, hostType) && site.Cache is MethodInvoker variadic
            && ArityApplies(variadic, args.Count) && (variadic.IsParamArray || variadic.ParamTypes.Length != args.Count))
        {
            var vt = variadic.TypedFor(args.Count, _rt);
            if (vt != null && vt.KindsMatch(args) && vt.Invoke(host, args) is { } tv)
            {
                result = tv;
                return true;
            }
        }

        if (ReferenceEquals(site.HostType, hostType) && site.Cache is MethodInvoker cached
            && !cached.IsParamArray && cached.ParamTypes.Length == args.Count)
        {
            var typed = cached.TypedFor(args.Count, _rt);
            if (typed != null && typed.KindsMatch(args) && typed.Invoke(host, args) is { } tv)
            {
                // Exceptions are not caught here: the method already ran, and a retry would duplicate its side effects.
                result = tv;
                return true;
            }

            var buf = new object?[args.Count];
            bool ok = true;
            for (int i = 0; i < args.Count; i++)
            {
                if (!TryFromRl(args[i], cached.ParamTypes[i], out buf[i]!))
                {
                    ok = false;
                    break;
                }
            }
            if (ok)
            {
                // Exceptions are not caught here: the method already ran, and a retry would duplicate its side effects.
                var raw = cached.Invoke(host, buf);
                result = cached.ReturnType == typeof(void) ? RlValue.Null : ToRl(raw);
                return true;
            }
        }

        var members = GetMembers(hostType);
        if (!members.Methods.TryGetValue(site.Name, out var overloads) || overloads.Count == 0)
            return false;

        // Cache only when the match is unambiguous: one non-params overload with this arity.
        MethodInvoker? unique = null;
        int matches = 0;
        for (int o = 0; o < overloads.Count; o++)
        {
            var inv = overloads[o];
            if (!ArityApplies(inv, args.Count)) continue;
            unique = inv;
            matches++;
        }
        if (matches == 1 && unique != null)
        {
            site.HostType = hostType;
            site.Cache = unique;
        }

        return TryInvokeOverloads(host, overloads, args, out result);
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
        // Struct DTOs (GameNotifyEntry and similar). Boxed values round-trip through WrapOpaque.
        if (type.IsValueType && !type.IsPrimitive && !type.IsPointer && !type.IsByRef)
            return true;
        if (type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Vector4)) return true;
        if (type == typeof(Matrix3) || type == typeof(Matrix4)) return true;
        if (type == typeof(Quaternion)) return true;
        // RL script / GClass instances passed into HostBridge (SetMeshFromComputeWrite, …)
        if (type == typeof(RlObject)) return true;
        if (typeof(GraphNode).IsAssignableFrom(type)) return true;
        if (typeof(NodeComponent).IsAssignableFrom(type)) return true;
        if (typeof(GameObject).IsAssignableFrom(type)) return true;
        // Any C# list / array / enumerable for foreach + HostBridge get
        if (typeof(IEnumerable).IsAssignableFrom(type) && type != typeof(string)) return true;
        // Interface-typed members (e.g. State.Window : IStateHost) — exposed as opaque host references.
        if (type.IsInterface) return true;
        // System.Object — params object[] / boxed host args.
        if (type == typeof(object)) return true;
        // Opaque CLR option/DTO classes (e.g. SecurityKeypadBindOptions); not delegates.
        if (type.IsClass && !typeof(Delegate).IsAssignableFrom(type))
            return true;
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
            // Never WrapOpaque an RL instance — that stamped GameNode+Host=RlObject and broke Bag.Clear().
            case RlObject ro: return RlValue.FromObject(ro);
            // InvokeRl(params object[]) boxes RlList — must stay List for foreach in Bind, etc.
            case RlList list: return RlValue.FromList(list);
            case RlHostSequence seq: return RlValue.FromSequence(seq);
            // Before GameObject: return live script instance, not a GameNode proxy.
            case RlUIControl uiCtrl:
                if (uiCtrl.TryGetInstance(out var uiInst))
                {
                    uiInst.Host = uiCtrl;
                    return RlValue.FromObject(uiInst);
                }
                return WrapOpaque(uiCtrl);
            case RlInGameUI inGame:
                if (inGame.TryGetInstance(out var menuInst))
                {
                    menuInst.Host = inGame;
                    return RlValue.FromObject(menuInst);
                }
                return WrapOpaque(inGame);
            case GraphNode gn: return WrapHost(gn, PreferClass(gn, "GameNode"));
            case NodeComponent nc: return WrapHost(nc, PreferClass(nc, "GameComponent"));
            case GameObject go: return WrapHost(go, PreferClass(go, "GameNode"));
            default:
                if (raw.GetType().IsEnum)
                    return RlValue.FromNumber(Convert.ToDouble(raw, CultureInfo.InvariantCulture));
                // List<T>, T[], IList, UICollection, GraphChildren — Sequence (foreach) + host methods via CallValue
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
        if (host is RlUIControl rlu && !string.IsNullOrWhiteSpace(rlu.ClassName) &&
            _rt.TryGetClass(rlu.ClassName, out _))
            return rlu.ClassName;
        if (host is RlInGameUI rli && !string.IsNullOrWhiteSpace(rli.ClassName) &&
            _rt.TryGetClass(rli.ClassName, out _))
            return rli.ClassName;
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
        if (host is RlUIControl boundUi && boundUi.TryGetInstance(out var existingUi))
        {
            existingUi.Host = boundUi;
            return RlValue.FromObject(existingUi);
        }
        if (host is RlInGameUI boundMenu && boundMenu.TryGetInstance(out var existingMenu))
        {
            existingMenu.Host = boundMenu;
            return RlValue.FromObject(existingMenu);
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
            // Box anything for `object` / `params object[]` element conversion.
            if (targetType == typeof(object))
            {
                switch (value.Kind)
                {
                    case RlValueKind.Bool:
                        clr = value.AsBool();
                        return true;
                    case RlValueKind.Number:
                        clr = value.AsNumber();
                        return true;
                    case RlValueKind.String:
                        clr = value.AsString();
                        return true;
                    case RlValueKind.Object:
                    {
                        var obj = value.AsObject();
                        clr = obj.Host ?? (object)obj;
                        return true;
                    }
                    default:
                        clr = value.Raw;
                        return true;
                }
            }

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

            // Interface target (e.g. IStateHost): hand back the live host when it implements the interface.
            if (targetType.IsInterface && value.Kind == RlValueKind.Object)
            {
                var ifaceHost = value.AsObject().Host;
                if (ifaceHost != null && targetType.IsInstanceOfType(ifaceHost))
                {
                    clr = ifaceHost;
                    return true;
                }
                return false;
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

            // GClass output not yet read by the script: take x/y/z straight from the packed GPU bytes, so the list
            // is never unpacked for the mesh.
            if (targetType == typeof(Vector3[]) && value.Kind == RlValueKind.List &&
                value.Raw is RlList packedList && packedList.Pending != null &&
                packedList.Packed is { OffX: >= 0, OffY: >= 0 } pk)
            {
                int n = pk.Count;
                var arr = t_vec3Scratch;
                if (arr == null || arr.Length != n)
                    t_vec3Scratch = arr = new Vector3[n];
                var data = pk.Data;
                for (int i = 0; i < n; i++)
                {
                    int o = i * pk.Stride;
                    arr[i] = new Vector3(
                        BitConverter.ToSingle(data, o + pk.OffX),
                        BitConverter.ToSingle(data, o + pk.OffY),
                        pk.OffZ >= 0 ? BitConverter.ToSingle(data, o + pk.OffZ) : 0f);
                }
                clr = arr;
                return true;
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
                    if (!RlMathInterop.TryReadVector3(rlList[i], out arr[i]))
                        return false;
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

            // Host sequence (UICollection / List<T> / …) → original CLR enumerable
            if (value.Kind == RlValueKind.Sequence)
            {
                var src = ((RlHostSequence)value.Raw!).Source;
                if (targetType.IsInstanceOfType(src))
                {
                    clr = src;
                    return true;
                }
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
            Func<object, object?[], object?> invoke,
            bool isParamArray = false,
            MethodInfo? method = null)
        {
            ParamTypes = paramTypes;
            RequiredCount = requiredCount;
            DefaultValues = defaultValues;
            ReturnType = returnType;
            Invoke = invoke;
            IsParamArray = isParamArray;
            Method = method;
        }

        public Type[] ParamTypes { get; }
        public int RequiredCount { get; }
        public object?[] DefaultValues { get; }
        public Type ReturnType { get; }
        public Func<object, object?[], object?> Invoke { get; }
        public bool IsParamArray { get; }

        /// <summary>The method this invoker calls (null when not known).</summary>
        public MethodInfo? Method { get; }

        Dictionary<int, TypedCall?>? _typedByCount;

        /// <summary>
        /// Typed call for an argument count, built on first use. Null when the signature is not covered.
        /// </summary>
        public TypedCall? TypedFor(int argc, ResonanceRT rt)
        {
            // Most call sites repeat one argument count: check the last one before the dictionary.
            if (_lastArgc == argc && _lastTypedSet)
                return _lastTyped;
            var found = TypedForSlow(argc, rt);
            _lastArgc = argc;
            _lastTyped = found;
            _lastTypedSet = true;
            return found;
        }

        int _lastArgc;
        TypedCall? _lastTyped;
        bool _lastTypedSet;

        TypedCall? TypedForSlow(int argc, ResonanceRT rt)
        {
            _typedByCount ??= new Dictionary<int, TypedCall?>();
            if (!_typedByCount.TryGetValue(argc, out var t))
            {
                t = CsReflectBridge.BuildTypedCore(this, argc, rt);
                _typedByCount[argc] = t;
            }
            return t;
        }
    }

    /// <summary>Compiled call with its per-argument kinds. Invoke returns null when a vector argument fails its check.</summary>
    public sealed class TypedCall
    {
        public TypedCall(Func<object, IReadOnlyList<RlValue>, RlValue?> invoke, RlValueKind[] kinds)
        {
            Invoke = invoke;
            Kinds = kinds;
        }

        public Func<object, IReadOnlyList<RlValue>, RlValue?> Invoke { get; }
        public RlValueKind[] Kinds { get; }

        public bool KindsMatch(IReadOnlyList<RlValue> args)
        {
            for (int i = 0; i < Kinds.Length; i++)
                if (Kinds[i] != CsReflectBridge.AnyKind && args[i].Kind != Kinds[i])
                    return false;
            return true;
        }
    }

    /// <summary>True when the overload can take <paramref name="argc"/> arguments (exact, defaulted, or params).</summary>
    static bool ArityApplies(MethodInvoker inv, int argc) =>
        inv.IsParamArray
            ? argc >= inv.ParamTypes.Length - 1
            : argc >= inv.RequiredCount && argc <= inv.ParamTypes.Length;

    /// <summary>Kind and optional structural reader for one parameter type; false when the type is not covered.</summary>
    static bool ArgKindFor(Type pt, out RlValueKind kind, out Func<RlValue, bool>? reader)
    {
        reader = null;
        kind = default;
        var scalar = ScalarKind(pt);
        if (scalar != null) { kind = scalar.Value; return true; }
        if (pt.IsEnum) { kind = RlValueKind.Number; return true; }
        if (pt == typeof(Vector2)) { kind = RlValueKind.Object; reader = v => RlMathInterop.TryReadVector2Arg(v, out _); return true; }
        if (pt == typeof(Vector3)) { kind = RlValueKind.Object; reader = v => RlMathInterop.TryReadVector3Arg(v, out _); return true; }
        if (pt == typeof(Vector4)) { kind = RlValueKind.Object; reader = v => RlMathInterop.TryReadVector4Arg(v, out _); return true; }
        if (pt == typeof(object)) { kind = AnyKind; return true; }
        if (!pt.IsValueType && pt != typeof(string)) { kind = RlValueKind.Null; return true; }
        return false;
    }

    /// <summary>Kind marker for parameters that accept any value (object parameters: null, host object, or RL object).</summary>
    internal const RlValueKind AnyKind = (RlValueKind)255;

    /// <summary>The host object of an RL object, or the RL object itself when it wraps no host; null for an RL null (same rule as TryFromRl for object).</summary>
    static object? HostOrSelf(RlValue value)
    {
        if (value.Kind == RlValueKind.Null) return null;
        var obj = value.AsObject();
        return obj.Host ?? obj;
    }

    static readonly MethodInfo HostOrSelfMethod = typeof(CsReflectBridge).GetMethod(nameof(HostOrSelf), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;

    /// <summary>Argument expression for one supplied RL value converted to the parameter type.</summary>
    static System.Linq.Expressions.Expression ArgExpression(System.Linq.Expressions.ParameterExpression argsP, int index, Type pt, RlValueKind kind)
    {
        var value = System.Linq.Expressions.Expression.Call(argsP, ReadOnlyListItemMethod,
            System.Linq.Expressions.Expression.Constant(index));
        System.Linq.Expressions.Expression arg;
        if (pt == typeof(Vector2))
            arg = System.Linq.Expressions.Expression.Call(ReadVector2Method, value);
        else if (pt == typeof(Vector3))
            arg = System.Linq.Expressions.Expression.Call(ReadVector3Method, value);
        else if (pt == typeof(Vector4))
            arg = System.Linq.Expressions.Expression.Call(ReadVector4Method, value);
        else if (pt.IsEnum)
            arg = System.Linq.Expressions.Expression.Convert(
                System.Linq.Expressions.Expression.Convert(
                    System.Linq.Expressions.Expression.Call(value, RlAsNumberMethod), typeof(int)), pt);
        else if (pt == typeof(object))
            arg = System.Linq.Expressions.Expression.Call(HostOrSelfMethod, value);
        else if (kind == RlValueKind.Null)
            arg = System.Linq.Expressions.Expression.Constant(null, pt);
        else if (kind == RlValueKind.Number)
            arg = System.Linq.Expressions.Expression.Call(value, RlAsNumberMethod);
        else if (kind == RlValueKind.Bool)
            arg = System.Linq.Expressions.Expression.Call(value, RlAsBoolMethod);
        else
            arg = System.Linq.Expressions.Expression.Call(value, RlAsStringMethod);
        if (arg.Type != pt)
            arg = System.Linq.Expressions.Expression.Convert(arg, pt);
        return arg;
    }

    /// <summary>
    /// Typed call for one argument count of an overload (exact, defaulted, or params). Vector arguments are
    /// checked and converted in a single read; a failed check returns null, which sends the call down the general path.
    /// </summary>
    static TypedCall? BuildTypedCore(MethodInvoker inv, int argc, ResonanceRT rt)
    {
        var m = inv.Method;
        if (m == null || m.ContainsGenericParameters) return null;
        if (!m.IsStatic && (m.DeclaringType == null || m.DeclaringType.IsValueType)) return null;
        if (!ArityApplies(inv, argc)) return null;

        var ps = inv.ParamTypes;
        int fixedCount = inv.IsParamArray ? ps.Length - 1 : ps.Length;
        Type? elemType = inv.IsParamArray ? ps[^1].GetElementType() : null;
        if (inv.IsParamArray && elemType == null) return null;

        var kinds = new RlValueKind[argc];
        for (int i = 0; i < argc; i++)
        {
            var argType = i < fixedCount ? ps[i] : elemType!;
            if (!ArgKindFor(argType, out var kind, out _)) return null;
            kinds[i] = kind;
        }
        if (inv.ReturnType != typeof(void) && ScalarKind(inv.ReturnType) == null
            && inv.ReturnType != typeof(Vector2) && inv.ReturnType != typeof(Vector3) && inv.ReturnType != typeof(Vector4))
            return null;

        try
        {
            var hostP = System.Linq.Expressions.Expression.Parameter(typeof(object), "host");
            var argsP = System.Linq.Expressions.Expression.Parameter(typeof(IReadOnlyList<RlValue>), "args");
            var variables = new List<System.Linq.Expressions.ParameterExpression>();
            var checks = new List<System.Linq.Expressions.Expression>();

            System.Linq.Expressions.Expression ArgFor(int index, Type pt)
            {
                if (pt == typeof(Vector2) || pt == typeof(Vector3) || pt == typeof(Vector4))
                {
                    var value = System.Linq.Expressions.Expression.Call(argsP, ReadOnlyListItemMethod,
                        System.Linq.Expressions.Expression.Constant(index));
                    var tmp = System.Linq.Expressions.Expression.Variable(pt, "v" + index);
                    variables.Add(tmp);
                    var tryRead = pt == typeof(Vector2) ? TryReadVector2Method
                        : pt == typeof(Vector3) ? TryReadVector3Method : TryReadVector4Method;
                    checks.Add(System.Linq.Expressions.Expression.Call(tryRead, value, tmp));
                    return tmp;
                }
                return ArgExpression(argsP, index, pt, kinds[index]);
            }

            var callArgs = new System.Linq.Expressions.Expression[ps.Length];
            int supplied = Math.Min(argc, fixedCount);
            for (int i = 0; i < supplied; i++)
                callArgs[i] = ArgFor(i, ps[i]);
            for (int i = supplied; i < fixedCount; i++)
                callArgs[i] = System.Linq.Expressions.Expression.Constant(inv.DefaultValues[i], ps[i]);
            if (inv.IsParamArray)
            {
                int packed = argc - fixedCount;
                var items = new System.Linq.Expressions.Expression[packed];
                for (int j = 0; j < packed; j++)
                    items[j] = ArgFor(fixedCount + j, elemType!);
                callArgs[ps.Length - 1] = System.Linq.Expressions.Expression.NewArrayInit(elemType!, items);
            }

            System.Linq.Expressions.Expression call = m.IsStatic
                ? System.Linq.Expressions.Expression.Call(m, callArgs)
                : System.Linq.Expressions.Expression.Call(
                    System.Linq.Expressions.Expression.Convert(hostP, m.DeclaringType!), m, callArgs);

            var returnType = inv.ReturnType;
            System.Linq.Expressions.Expression body;
            if (returnType == typeof(void))
                body = System.Linq.Expressions.Expression.Block(call,
                    System.Linq.Expressions.Expression.Constant(RlValue.Null));
            else if (returnType == typeof(bool))
                body = System.Linq.Expressions.Expression.Call(RlFromBoolMethod, call);
            else if (returnType == typeof(string))
                body = System.Linq.Expressions.Expression.Call(RlFromStringMethod, call);
            else if (ScalarKind(returnType) != null)
                body = System.Linq.Expressions.Expression.Call(RlFromNumberMethod,
                    System.Linq.Expressions.Expression.Convert(call, typeof(double)));
            else if (returnType == typeof(Vector2) || returnType == typeof(Vector3) || returnType == typeof(Vector4))
                body = System.Linq.Expressions.Expression.Call(
                    returnType == typeof(Vector2) ? VectorResult2Method
                    : returnType == typeof(Vector3) ? VectorResult3Method : VectorResult4Method,
                    System.Linq.Expressions.Expression.Constant(rt, typeof(ResonanceRT)), call);
            else
                return null;

            System.Linq.Expressions.Expression condition = checks.Count == 0
                ? System.Linq.Expressions.Expression.Constant(true)
                : checks.Aggregate((a, b) => System.Linq.Expressions.Expression.AndAlso(a, b));
            var guarded = System.Linq.Expressions.Expression.Condition(condition,
                System.Linq.Expressions.Expression.Convert(body, typeof(RlValue?)),
                System.Linq.Expressions.Expression.Constant(null, typeof(RlValue?)));
            var block = System.Linq.Expressions.Expression.Block(typeof(RlValue?), variables, guarded);

            var lambda = System.Linq.Expressions.Expression
                .Lambda<Func<object, IReadOnlyList<RlValue>, RlValue?>>(block, hostP, argsP)
                .Compile();
            return new TypedCall(lambda, kinds);
        }
        catch
        {
            return null;
        }
    }

    static readonly MethodInfo VectorResult2Method = typeof(RlMathInterop).GetMethod(nameof(RlMathInterop.VectorResult2))!;
    static readonly MethodInfo VectorResult3Method = typeof(RlMathInterop).GetMethod(nameof(RlMathInterop.VectorResult3))!;
    static readonly MethodInfo VectorResult4Method = typeof(RlMathInterop).GetMethod(nameof(RlMathInterop.VectorResult4))!;
    static readonly MethodInfo TryReadVector2Method = typeof(RlMathInterop).GetMethod(nameof(RlMathInterop.TryReadVector2Arg))!;
    static readonly MethodInfo TryReadVector3Method = typeof(RlMathInterop).GetMethod(nameof(RlMathInterop.TryReadVector3Arg))!;
    static readonly MethodInfo TryReadVector4Method = typeof(RlMathInterop).GetMethod(nameof(RlMathInterop.TryReadVector4Arg))!;

    static readonly MethodInfo ReadVector2Method = typeof(RlMathInterop).GetMethod(nameof(RlMathInterop.ReadVector2Unchecked))!;
    static readonly MethodInfo ReadVector3Method = typeof(RlMathInterop).GetMethod(nameof(RlMathInterop.ReadVector3Unchecked))!;
    static readonly MethodInfo ReadVector4Method = typeof(RlMathInterop).GetMethod(nameof(RlMathInterop.ReadVector4Unchecked))!;

    static readonly MethodInfo RlAsNumberMethod = typeof(RlValue).GetMethod(nameof(RlValue.AsNumber), Type.EmptyTypes)!;
    static readonly MethodInfo RlAsBoolMethod = typeof(RlValue).GetMethod(nameof(RlValue.AsBool), Type.EmptyTypes)!;
    static readonly MethodInfo RlAsStringMethod = typeof(RlValue).GetMethod(nameof(RlValue.AsString), Type.EmptyTypes)!;
    static readonly MethodInfo RlFromNumberMethod = typeof(RlValue).GetMethod(nameof(RlValue.FromNumber), new[] { typeof(double) })!;
    static readonly MethodInfo RlFromBoolMethod = typeof(RlValue).GetMethod(nameof(RlValue.FromBool), new[] { typeof(bool) })!;
    static readonly MethodInfo RlFromStringMethod = typeof(RlValue).GetMethod(nameof(RlValue.FromString), new[] { typeof(string) })!;
    static readonly MethodInfo ReadOnlyListItemMethod = typeof(IReadOnlyList<RlValue>).GetProperty("Item")!.GetGetMethod()!;

    static RlValueKind? ScalarKind(Type t)
    {
        if (t == typeof(double) || t == typeof(float) || t == typeof(int) || t == typeof(long)) return RlValueKind.Number;
        if (t == typeof(bool)) return RlValueKind.Bool;
        if (t == typeof(string)) return RlValueKind.String;
        return null;
    }
}
