using System.Runtime.CompilerServices;
using ResonanceLang.Gpu;
using ResonanceLang.Runtime;

namespace ResonanceLang.Compile;

/// <summary>
/// Helpers invoked from AST→CLR compiled delegates. Hot static CLR calls are emitted as
/// direct <c>call</c> sites; these helpers cover RL fields, peer methods, and host/base.
/// </summary>
public static class RlAotOps
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue GetField(RlObject self, string name)
    {
        if (self.Fields.TryGetValue(name, out var v))
            return v;
        if (self.Host != null)
        {
            var bridge = self.Type.AotBridge;
            if (bridge != null && bridge.TryGet(self.Host, name, out v))
                return v;
        }
        return RlValue.Null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetField(RlObject self, string name, RlValue value)
    {
        if (self.Fields.ContainsKey(name))
        {
            self.Fields[name] = value;
            return;
        }
        if (self.Host != null)
        {
            var bridge = self.Type.AotBridge;
            if (bridge != null && bridge.TrySet(self.Host, name, value))
                return;
        }
        self.Fields[name] = value;
    }

    /// <summary>
    /// <c>Name.Member</c> — module exports, enums, then value member.
    /// Matches interpreter EvalMember order.
    /// </summary>
    public static RlValue GetNamedMember(RlObject self, string typeOrName, string member)
    {
        var interp = RlAotServices.Interpreter;
        if (interp != null &&
            interp.TryGetGlobal(typeOrName, out var modVal) &&
            modVal.Kind == RlValueKind.Module)
        {
            var package = (RlModulePackage)modVal.Raw!;
            if (package.Exports.TryGetValue(member, out var export))
                return export;
            throw new RlRuntimeException($"Module '{package.Name}' has no export '{member}'");
        }

        var rt = RlAotServices.Runtime;
        if (rt != null && rt.TryGetEnum(typeOrName, out var et) &&
            et.Members.TryGetValue(member, out var em))
            return RlValue.FromEnum(em);

        var target = ResolveName(self, typeOrName);
        if (target.Kind == RlValueKind.Null && self.Fields.TryGetValue(typeOrName, out var field))
            target = field;
        return GetMember(target, member);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue GetMember(RlValue target, string name)
    {
        // Fast path: plain fields / host (hot)
        if (target.Kind == RlValueKind.Object)
        {
            var obj = target.AsObject();
            if (obj.Fields.TryGetValue(name, out var field))
                return field;
            if (obj.Host != null)
            {
                var bridge = obj.Type.AotBridge ?? RlAotServices.Bridge;
                if (bridge != null && bridge.TryGet(obj.Host, name, out var hostVal))
                    return hostVal;
            }
        }
        else if (target.Kind == RlValueKind.List)
        {
            var list = (RlList)target.Raw!;
            if (name is "Count" or "count" or "Length" or "length")
                return RlValue.FromNumber(list.Count);
            if (name is "IsArray" or "isArray")
                return RlValue.FromBool(list.IsArray);
        }
        else if (target.Kind == RlValueKind.String && name is "length" or "Count" or "count")
            return RlValue.FromNumber(target.AsString().Length);

        // Properties, method groups, duck-type throws for scalars — interpreter parity
        var interp = RlAotServices.Interpreter;
        if (interp != null)
            return interp.ReadMember(target, name);

        throw new RlRuntimeException($"Unknown member '{name}'");
    }

    public static RlValue IndexGet(RlValue target, RlValue index)
    {
        var i = (int)index.AsNumber();
        if (RlIterate.TryIndex(target, i, out var item))
            return item;
        throw new RlRuntimeException($"Cannot index {target.Kind}");
    }

    public static void IndexSet(RlValue target, RlValue index, RlValue value)
    {
        if (target.Kind != RlValueKind.List)
            throw new RlRuntimeException("Index assignment requires a List/Array");
        ((RlList)target.Raw!)[(int)index.AsNumber()] = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetMember(RlValue target, string name, RlValue value)
    {
        if (target.Kind == RlValueKind.Object)
        {
            SetField(target.AsObject(), name, value);
            return;
        }
        if (target.Kind == RlValueKind.ClrType)
        {
            var bridge = RlAotServices.Bridge;
            bridge?.TrySetStatic((Type)target.Raw!, name, value);
        }
    }

    public static RlValue CallPeer(RlObject self, string name, RlValue[] args)
    {
        if (TryGpuProcess(self, name, args, out var gpu))
            return gpu;
        if (self.Type.TryGetCompiled(name, args.Length, out var m))
            return m.Invoke(self, args);
        // Fallback: interpret once if peer wasn't compiled
        var interp = RlAotServices.Interpreter;
        if (interp != null && interp.TryCallMethod(self, name, args, out var result))
            return result;
        throw new RlRuntimeException($"Compiled peer '{name}/{args.Length}' not found on {self.Type.Name}");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool TryGpuProcess(RlObject self, string name, RlValue[] args, out RlValue result)
    {
        result = RlValue.Null;
        if (!self.Type.IsGpu || !string.Equals(name, "Process", StringComparison.Ordinal))
            return false;
        var interp = RlAotServices.Interpreter;
        if (interp == null)
            return false;
        result = RlGpuRuntime.Process(interp, self, args);
        return true;
    }

    /// <summary>Module-level (free) function / native / bound-host call from compiled code.</summary>
    public static RlValue CallGlobal(string name, RlValue[] args)
    {
        var interp = RlAotServices.Interpreter;
        if (interp == null)
            throw new RlRuntimeException($"Global function '{name}' not found");
        // Prefer compiled free fn; Call also resolves print/natives and bound-host methods.
        return interp.Call(name, args);
    }

    /// <summary>Unqualified call from a class method: peer → host → free/native.</summary>
    public static RlValue CallUnqualified(RlObject self, string name, RlValue[] args)
    {
        if (TryGpuProcess(self, name, args, out var gpu))
            return gpu;
        if (self.Type.TryGetCompiled(name, args.Length, out var m))
            return m.Invoke(self, args);

        var interp = RlAotServices.Interpreter;
        if (interp != null && interp.TryCallMethod(self, name, args, out var result))
            return result;

        return CallGlobal(name, args);
    }

    public static RlValue CallHost(RlObject self, string name, RlValue[] args)
    {
        if (self.Host == null) return RlValue.Null;
        var bridge = self.Type.AotBridge ?? RlAotServices.Bridge;
        if (bridge != null && bridge.TryInvoke(self.Host, name, args, out var result))
            return result;
        throw new RlRuntimeException($"Host method '{name}' not found");
    }

    public static RlValue CallClrBase(RlObject self, string name, RlValue[] args)
    {
        if (self.Host is not IRlClrBaseHost clrHost)
            return CallHost(self, name, args);
        var bridge = self.Type.AotBridge ?? RlAotServices.Bridge;
        if (bridge == null) return RlValue.Null;
        clrHost.EnterClrBaseDispatch();
        try
        {
            if (bridge.TryInvoke(self.Host!, name, args, out var result))
                return result;
            return RlValue.Null;
        }
        finally
        {
            clrHost.ExitClrBaseDispatch();
        }
    }

    public static RlValue CallStatic(Type clrType, string name, RlValue[] args)
    {
        var bridge = RlAotServices.Bridge;
        if (bridge != null && bridge.TryInvokeStatic(clrType, name, args, out var result))
            return result;
        throw new RlRuntimeException($"Static method '{name}' not found on {clrType.Name}");
    }

    public static RlValue GetStatic(Type clrType, string name)
    {
        var bridge = RlAotServices.Bridge;
        if (bridge != null && bridge.TryGetStatic(clrType, name, out var result))
            return result;
        return RlValue.Null;
    }

    public static void SetStatic(Type clrType, string name, RlValue value)
    {
        RlAotServices.Bridge?.TrySetStatic(clrType, name, value);
    }

    public static RlValue Construct(string typeName, RlValue[] args)
    {
        var interp = RlAotServices.Interpreter;
        if (interp != null)
            return interp.ConstructByName(typeName, args);

        var rt = RlAotServices.Runtime;
        if (rt != null && rt.TryNew(typeName, out var obj, args))
            return RlValue.FromObject(obj);
        if (RlAotServices.ClrTypes != null && RlAotServices.ClrTypes.TryResolve(typeName, out var clr) &&
            RlAotServices.Bridge != null && RlAotServices.Bridge.TryConstruct(clr, args, out var v))
            return v;
        throw new RlRuntimeException($"Cannot construct '{typeName}'");
    }

    public static RlValue ResolveName(RlObject self, string name)
    {
        if (self.Fields.TryGetValue(name, out var field))
            return field;
        if (self.Host != null)
        {
            var bridge = self.Type.AotBridge ?? RlAotServices.Bridge;
            if (bridge != null && bridge.TryGet(self.Host, name, out var hostVal))
                return hostVal;
        }
        if (self.Type.TryGetCompiled(name, 0, out _))
            return RlValue.FromString(name); // marker — calls go through CallPeer
        if (RlAotServices.ClrTypes != null && RlAotServices.ClrTypes.TryResolve(name, out var clr))
            return RlValue.FromClrType(clr);
        var rt = RlAotServices.Runtime;
        if (rt != null && rt.TryGetClass(name, out var cls))
            return RlValue.FromType(cls);
        return RlValue.Null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsTruthy(RlValue v) => v.AsBool();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue FromBool(bool v) => RlValue.FromBool(v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue FromNumber(double v) => RlValue.FromNumber(v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static RlValue FromString(string v) => RlValue.FromString(v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double AsNumber(RlValue v) => v.AsNumber();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AsBool(RlValue v) => v.AsBool();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool EqualsValue(RlValue a, RlValue b)
    {
        if (a.Kind != b.Kind) return a.IsNull && b.IsNull;
        return a.Kind switch
        {
            RlValueKind.Null => true,
            RlValueKind.Bool => a.AsBool() == b.AsBool(),
            RlValueKind.Number => Math.Abs(a.AsNumber() - b.AsNumber()) < 1e-12,
            RlValueKind.String => a.AsString() == b.AsString(),
            RlValueKind.Object => ReferenceEquals(a.Raw, b.Raw),
            _ => Equals(a.Raw, b.Raw)
        };
    }

    public static RlValue Binary(string op, RlValue left, RlValue right)
    {
        var interp = RlAotServices.Interpreter;
        // Prefer RL operator overload on objects (left-biased)
        if (left.Kind == RlValueKind.Object)
        {
            var name = "operator" + op;
            if (left.AsObject().Type.TryGetCompiled(name, 1, out var m))
                return m.Invoke(left.AsObject(), new[] { right });
            if (interp != null && interp.TryCallMethod(left.AsObject(), name, new[] { right }, out var ov))
                return ov;
        }

        // Commutative scalar*obj / scalar+obj
        if (right.Kind == RlValueKind.Object && left.Kind == RlValueKind.Number &&
            op is "*" or "+")
        {
            var name = "operator" + op;
            if (right.AsObject().Type.TryGetCompiled(name, 1, out var m))
                return m.Invoke(right.AsObject(), new[] { left });
            if (interp != null && interp.TryCallMethod(right.AsObject(), name, new[] { left }, out var swapped))
                return swapped;
        }

        return op switch
        {
            "+" when left.Kind == RlValueKind.String || right.Kind == RlValueKind.String =>
                RlValue.FromString(left.AsString() + right.AsString()),
            "+" => RlValue.FromNumber(left.AsNumber() + right.AsNumber()),
            "-" => RlValue.FromNumber(left.AsNumber() - right.AsNumber()),
            "*" => RlValue.FromNumber(left.AsNumber() * right.AsNumber()),
            "/" => RlValue.FromNumber(left.AsNumber() / right.AsNumber()),
            "%" => RlValue.FromNumber(left.AsNumber() % right.AsNumber()),
            "==" => RlValue.FromBool(EqualsValue(left, right)),
            "!=" => RlValue.FromBool(!EqualsValue(left, right)),
            "<" => RlValue.FromBool(left.AsNumber() < right.AsNumber()),
            "<=" => RlValue.FromBool(left.AsNumber() <= right.AsNumber()),
            ">" => RlValue.FromBool(left.AsNumber() > right.AsNumber()),
            ">=" => RlValue.FromBool(left.AsNumber() >= right.AsNumber()),
            "and" => RlValue.FromBool(left.AsBool() && right.AsBool()),
            "or" => RlValue.FromBool(left.AsBool() || right.AsBool()),
            _ => throw new RlRuntimeException($"Unsupported binary op {op}")
        };
    }

    public static RlValue Unary(string op, RlValue v)
    {
        if (v.Kind == RlValueKind.Object && op is "-" or "+")
        {
            var name = "operator" + op;
            if (v.AsObject().Type.TryGetCompiled(name, 0, out var m))
                return m.Invoke(v.AsObject(), Array.Empty<RlValue>());
            var interp = RlAotServices.Interpreter;
            if (interp != null && interp.TryCallMethod(v.AsObject(), name, Array.Empty<RlValue>(), out var ov))
                return ov;
        }

        return op switch
        {
            "-" => RlValue.FromNumber(-v.AsNumber()),
            "not" or "!" => RlValue.FromBool(!v.AsBool()),
            "+" => v,
            _ => throw new RlRuntimeException($"Unsupported unary op {op}")
        };
    }

    public static RlValue[] Enumerate(RlValue collection)
    {
        var list = new List<RlValue>();
        foreach (var item in RlIterate.Enumerate(collection))
            list.Add(item);
        return list.ToArray();
    }

    public static bool MatchArm(RlValue value, string? typeName)
    {
        if (typeName == null) return true;
        if (value.Kind == RlValueKind.EnumMember)
        {
            var em = (RlEnumMember)value.Raw!;
            var full = $"{em.Type.Name}.{em.Name}";
            return full == typeName || em.Name == typeName;
        }
        if (value.Kind == RlValueKind.Object)
        {
            var o = value.AsObject();
            if (o.Type.Name == typeName) return true;
            var rt = RlAotServices.Runtime;
            if (rt != null && rt.TryGetClass(typeName, out var t))
                return o.Type.IsInstanceOf(t);
        }
        return false;
    }

    public static Exception MakeThrow(RlValue value) =>
        new RlRuntimeException(value.AsString());

    public static RlValue CatchMessage(Exception ex) =>
        RlValue.FromString(ex.Message);

    /// <summary>Mutable slot so nested try lambdas can signal an early <c>return</c>.</summary>
    public sealed class TryReturnSlot
    {
        public bool HasReturn;
        public RlValue Value;
    }

    /// <summary>
    /// Run a try/catch/finally lowered as nested actions so <c>return</c> inside try is legal
    /// (writes <paramref name="slot"/> instead of goto out of a TryCatch expression).
    /// </summary>
    public static void RunTry(Action body, Action<Exception>? onCatch, Action? onFinally, TryReturnSlot slot)
    {
        try
        {
            body();
        }
        catch (Exception ex) when (ex is not RlReturnSignal && onCatch != null)
        {
            onCatch(ex);
        }
        finally
        {
            onFinally?.Invoke();
        }
    }

    public static void SetReturn(TryReturnSlot slot, RlValue value)
    {
        slot.HasReturn = true;
        slot.Value = value;
    }

    public static RlValue CallValue(RlValue callee, RlObject self, string? memberName, RlValue[] args)
    {
        if (memberName != null)
        {
            if (callee.Kind == RlValueKind.List)
            {
                var list = (RlList)callee.Raw!;
                if (Interpreter.TryCallListMethod(list, memberName, args, out var listResult))
                    return listResult;
                throw new RlRuntimeException($"Cannot call '{memberName}' on List");
            }
            if (callee.Kind == RlValueKind.Object)
            {
                var o = callee.AsObject();
                if (TryGpuProcess(o, memberName, args, out var gpu))
                    return gpu;
                if (o.Type.TryGetCompiled(memberName, args.Length, out var m))
                    return m.Invoke(o, args);
                var interp = RlAotServices.Interpreter;
                if (interp != null && interp.TryCallMethod(o, memberName, args, out var r))
                    return r;
                return CallHost(o, memberName, args);
            }
            if (callee.Kind == RlValueKind.ClrType)
                return CallStatic((Type)callee.Raw!, memberName, args);
            if (callee.Kind == RlValueKind.Type)
            {
                var t = (RlClassType)callee.Raw!;
                if (t.TryGetCompiled(memberName, args.Length, out var tm))
                    return tm.Invoke(t.TypeScratch, args);
                var interp = RlAotServices.Interpreter;
                if (interp != null && interp.TryCallMethod(t.TypeScratch, memberName, args, out var tr))
                    return tr;
            }
            throw new RlRuntimeException($"Cannot call '{memberName}' on {callee.Kind}");
        }

        if (callee.Kind == RlValueKind.Function)
        {
            var fn = (RlFunction)callee.Raw!;
            if (fn.Owner != null && fn.Owner.TryGetCompiled(fn.Name, args.Length, out var cm))
                return cm.Invoke(self, args);
        }
        throw new RlRuntimeException("Callee is not callable");
    }
}

/// <summary>Process-wide services for AOT helpers (set by ResonanceSession).</summary>
public static class RlAotServices
{
    public static IRlHostBridge? Bridge { get; set; }
    public static IRlClrTypeResolver? ClrTypes { get; set; }
    public static Interpreter? Interpreter { get; set; }
    public static ResonanceRT? Runtime { get; set; }
}
