using System.Runtime.CompilerServices;
using ResonanceLang.Ast;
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
        if (self.TryGetField(name, out var v))
            return v;
        if (self.Host != null)
        {
            var bridge = self.Type.AotBridge ?? RlAotServices.Bridge;
            if (bridge != null && bridge.TryGet(self.Host, name, out v))
                return v;
        }
        return RlValue.Null;
    }

    /// <summary>
    /// Value semantics for <c>struct</c>: storing a struct copies it (fields that are structs are
    /// copied too). Other values are returned unchanged.
    /// </summary>
    public static RlValue CopyIfStruct(RlValue value)
    {
        if (value.Kind != RlValueKind.Object || value.Raw is not RlObject src || !src.Type.Decl.IsStruct)
            return value;
        var copy = new RlObject(src.Type);
        if (src.Payload != null)
        {
            // Emitted struct: copy the value type itself.
            copy.PayloadInfo = src.PayloadInfo;
            copy.Payload = RlStructLayout.ClonePayload(src.Payload, src.PayloadInfo!);
        }
        else
        {
            foreach (var kv in src.EnumerateFields())
                copy.SetField(kv.Key, CopyIfStruct(kv.Value));
        }
        copy.Host = src.Host;
        return RlValue.FromObject(copy);
    }

    /// <summary>
    /// A local is taking another local's struct: share the value and mark it, so writes through either name clone first.
    /// Non-struct values are returned unchanged.
    /// </summary>
    public static RlValue ShareStruct(RlValue value)
    {
        if (value.Kind == RlValueKind.Object && value.Raw is RlObject src && src.Type.Decl.IsStruct)
            src.Shared = true;
        return value;
    }

    /// <summary>
    /// <c>local.Name = value</c> for a local holding a struct: a shared value is cloned before the write, and the
    /// (possibly new) value is returned so the caller stores it back in the local.
    /// </summary>
    public static RlValue Unshare(RlValue value)
    {
        if (value.Kind == RlValueKind.Object && value.Raw is RlObject held && held.Shared && held.Type.Decl.IsStruct)
            return CopyIfStruct(value);
        return value;
    }

    public static RlValue SetMemberCow(RlValue target, RlHostCallSite site, RlValue value)
    {
        if (target.Kind == RlValueKind.Object && target.Raw is RlObject held && held.Shared && held.Type.Decl.IsStruct)
            target = CopyIfStruct(target);   // a fresh object, not shared
        SetMemberAt(target, site, value);
        return target;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetField(RlObject self, string name, RlValue value)
    {
        value = CopyIfStruct(value);
        if (self.HasField(name))
        {
            // Declared RL fields win; host props (EulerRotation on GraphNode proxies) have no field slot.
            self.SetField(name, value);
            return;
        }
        if (self.Host != null)
        {
            var bridge = self.Type.AotBridge ?? RlAotServices.Bridge;
            if (bridge != null && bridge.TrySet(self.Host, name, value))
                return;
        }
        self.SetField(name, value);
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

        // CLR static props first (PlayerBag.Equipped) — before Null instance fields.
        if (TryResolveClrType(typeOrName, out var clr))
        {
            var bridge = RlAotServices.Bridge;
            if (bridge != null && bridge.TryGetStatic(clr, member, out var clrStatic))
                return clrStatic;
        }

        // RL class static / TypeScratch fields (PlayerMenu.BackgroundVideo).
        var rtClass = RlAotServices.Runtime;
        if (rtClass != null && rtClass.TryGetClass(typeOrName, out var rlCls) &&
            rlCls.TypeScratch.Fields.TryGetValue(member, out var scratchField))
            return scratchField;

        var target = ResolveName(self, typeOrName);
        if (target.Kind == RlValueKind.Null && self.Fields.TryGetValue(typeOrName, out var field))
            target = field;
        return GetMember(target, member);
    }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
    /// <summary>
    /// <c>target.Name</c> read with a per-site cache for host properties. A declared field of the object always
    /// wins (checked on the slow path, and fixed for a class version), so the cache only covers host members.
    /// </summary>
    public static RlValue GetMemberAt(RlValue target, RlHostCallSite site)
    {
        if (target.Kind == RlValueKind.Object)
        {
            var obj = target.AsObject();
            // Numeric struct payload: read the cached field index straight from the emitted storage.
            if (obj.Payload != null && site.FieldSlot >= 0 && site.Version == RlCallVersion.Current
                && ReferenceEquals(site.OwnerType, obj.Type) && obj.PayloadInfo != null)
            {
                double n = obj.PayloadInfo.ReadNumber(obj.Payload, site.FieldSlot);
                return obj.PayloadInfo.FieldTypes[site.FieldSlot] == typeof(bool)
                    ? RlValue.FromBool(n != 0) : RlValue.FromNumber(n);
            }
            if (obj.Payload != null && obj.PayloadInfo != null && obj.PayloadInfo.IndexOf(site.Name) is var pIndex && pIndex >= 0)
            {
                site.FieldSlot = pIndex;
                site.OwnerType = obj.Type;
                site.Version = RlCallVersion.Current;
                double n0 = obj.PayloadInfo.ReadNumber(obj.Payload, pIndex);
                return obj.PayloadInfo.FieldTypes[pIndex] == typeof(bool)
                    ? RlValue.FromBool(n0 != 0) : RlValue.FromNumber(n0);
            }
            // Declared field of a known class: read by slot (any class, any object; no name lookup).
            if (site.FieldSlot >= 0 && site.Version == RlCallVersion.Current && ReferenceEquals(site.OwnerType, obj.Type)
                && obj.Payload == null && obj.Fields.TryGetSlot(site.FieldSlot, out var fieldValue))
                return fieldValue;
            if (obj.Payload == null && obj.Type.FieldLayout.Index.TryGetValue(site.Name, out int declaredSlot)
                && obj.Fields.TryGetSlot(declaredSlot, out var declared))
            {
                site.FieldSlot = declaredSlot;
                site.OwnerType = obj.Type;
                site.Version = RlCallVersion.Current;
                return declared;
            }
            var bridge = obj.Type.AotBridge ?? RlAotServices.Bridge;
            if (bridge != null && site.Version == RlCallVersion.Current && ReferenceEquals(site.ReceiverType, obj.Type)
                && obj.Host is { } host && host is not RlObject
                && bridge.TryGetSite(host, site, out var fast))
                return fast;

            if (bridge != null && obj.Host is { } slowHost && slowHost is not RlObject
                && !obj.Fields.ContainsKey(site.Name)
                && bridge.TryGetSite(slowHost, site, out var value))
            {
                if (!obj.Type.IsGpu)
                {
                    site.ReceiverType = obj.Type;
                    site.Version = RlCallVersion.Current;
                }
                return value;
            }
        }
        return GetMember(target, site.Name);
    }

    /// <summary><c>target.Name = value</c> with the same per-site host cache as <see cref="GetMemberAt"/>.</summary>
    public static void SetMemberAt(RlValue target, RlHostCallSite site, RlValue value)
    {
        if (target.Kind == RlValueKind.Object)
        {
            var obj = target.AsObject();
            value = CopyIfStruct(value);
            if (site.FieldSlot >= 0 && site.Version == RlCallVersion.Current && ReferenceEquals(site.OwnerType, obj.Type)
                && obj.Payload == null)
            {
                obj.Fields.SetSlot(site.FieldSlot, value);
                return;
            }
            // Numeric struct payload: write the cached field index in place (same rule as SetPayloadField).
            if (obj.Payload != null && obj.PayloadInfo != null)
            {
                int pSlot = site.FieldSlot >= 0 && site.Version == RlCallVersion.Current && ReferenceEquals(site.OwnerType, obj.Type)
                    ? site.FieldSlot : obj.PayloadInfo.IndexOf(site.Name);
                if (pSlot >= 0)
                {
                    double n = obj.PayloadInfo.FieldTypes[pSlot] == typeof(bool) ? (value.AsBool() ? 1 : 0) : value.AsNumber();
                    obj.PayloadInfo.WriteNumber(obj.Payload, pSlot, n);
                    site.FieldSlot = pSlot;
                    site.OwnerType = obj.Type;
                    site.Version = RlCallVersion.Current;
                    return;
                }
            }
            // Host member already resolved for this class and version: no layout lookup needed.
            var bridge = obj.Type.AotBridge ?? RlAotServices.Bridge;
            if (bridge != null && site.Version == RlCallVersion.Current && ReferenceEquals(site.ReceiverType, obj.Type)
                && obj.Host is { } host && host is not RlObject
                && bridge.TrySetSite(host, site, value))
                return;

            if (obj.Payload == null && obj.Type.FieldLayout.Index.TryGetValue(site.Name, out int declaredSlot))
            {
                obj.Fields.SetSlot(declaredSlot, value);
                site.FieldSlot = declaredSlot;
                site.OwnerType = obj.Type;
                site.Version = RlCallVersion.Current;
                return;
            }

            if (bridge != null && obj.Host is { } slowHost && slowHost is not RlObject
                && !obj.HasField(site.Name)
                && bridge.TrySetSite(slowHost, site, value))
            {
                if (!obj.Type.IsGpu)
                {
                    site.ReceiverType = obj.Type;
                    site.Version = RlCallVersion.Current;
                }
                return;
            }
        }
        SetMember(target, site.Name, value);
    }

    public static RlValue GetMember(RlValue target, string name)
    {
        // Fast path: plain fields / host (hot)
        if (target.Kind == RlValueKind.Object)
        {
            var obj = target.AsObject();
            if (obj.Fields.TryGetValue(name, out var field))
                return field;
            if (obj.Host is RlObject nestedHost)
                return GetMember(RlValue.FromObject(nestedHost), name);
            if (obj.Host != null)
            {
                var bridge = obj.Type.AotBridge ?? RlAotServices.Bridge;
                if (bridge != null && bridge.TryGet(obj.Host, name, out var hostVal))
                    return hostVal;
            }
        }
        else if (target.Kind == RlValueKind.Type)
        {
            var t = (RlClassType)target.Raw!;
            if (t.TypeScratch.Fields.TryGetValue(name, out var scratch))
                return scratch;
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

        return CallUnqualifiedFallback(self, name, args);
    }

    /// <summary>
    /// Last step of an unqualified call: the free function or native. When that is not found, the
    /// error names the receiver and the argument kinds, because the host and peer lookups already failed.
    /// </summary>
    static RlValue CallUnqualifiedFallback(RlObject self, string name, RlValue[] args)
    {
        try
        {
            return CallGlobal(name, args);
        }
        catch (RlRuntimeException ex) when (ex.Message.Contains("not found", StringComparison.Ordinal))
        {
            string kinds = string.Join(", ", args.Select(a => a.Kind.ToString()));
            throw new RlRuntimeException(
                $"{ex.Message} (unqualified call from '{self.Type.Name}', host: {self.Host?.GetType().FullName ?? "none"}, " +
                $"args: [{kinds}])");
        }
    }

    // ---- Cached call sites (see RlCallSite). Same resolution order as the uncached helpers above. ----

    /// <summary>Peer call <c>self.Name(args)</c> with a per-site cache.</summary>
    public static RlValue CallPeerAt(RlObject self, RlCallSite site, RlValue[] args)
    {
        if (site.Version == RlCallVersion.Current && site.Target != null && !site.TargetIsGlobal
            && ReferenceEquals(site.ReceiverType, self.Type))
            return InvokeSite(site, self, args);

        if (self.Type.IsGpu)
            return CallPeer(self, site.Name, args);
        int version = RlCallVersion.Current;
        if (self.Type.TryGetCompiled(site.Name, args.Length, out var m))
        {
            site.Store(version, m, global: false, self.Type, null);
            return InvokeSite(site, self, args);
        }
        return CallPeer(self, site.Name, args);
    }

    /// <summary>Unqualified call <c>Name(args)</c> from a class method (peer → host → free fn) with a per-site cache.</summary>
    public static RlValue CallUnqualifiedAt(RlObject self, RlCallSite site, RlValue[] args)
    {
        if (site.Version == RlCallVersion.Current && site.Target != null
            && ReferenceEquals(site.ReceiverType, self.Type)
            && ReferenceEquals(site.HostType, self.Host?.GetType()))
            return InvokeSite(site, self, args);

        if (self.Type.IsGpu)
            return CallUnqualified(self, site.Name, args);

        // Host-only call already resolved for this class, arity and compiled-code version.
        if (site.HostSite != null && site.HostCacheVersion == RlCallVersion.Current
            && ReferenceEquals(site.HostCacheType, self.Type) && site.HostCacheArity == args.Length
            && self.Host is { } cachedHost && cachedHost is not RlObject)
        {
            var cachedBridge = self.Type.AotBridge ?? RlAotServices.Bridge;
            if (cachedBridge != null && cachedBridge.TryInvokeSite(cachedHost, site.HostSite, args, out var cachedResult))
                return cachedResult;
        }

        int version = RlCallVersion.Current;
        if (self.Type.TryGetCompiled(site.Name, args.Length, out var m))
        {
            site.Store(version, m, global: false, self.Type, self.Host?.GetType());
            return InvokeSite(site, self, args);
        }

        // Host method with no script method of that name: use the per-site cached host invoker instead of
        // matching overloads on every call. Script methods keep their existing lookup order.
        if (self.Host != null && !HasScriptMethod(self.Type, site.Name))
        {
            var bridge = self.Type.AotBridge ?? RlAotServices.Bridge;
            if (bridge != null)
            {
                site.HostSite ??= new RlHostCallSite(site.Name, args.Length);
                if (bridge.TryInvokeSite(self.Host, site.HostSite, args, out var hostResult))
                {
                    // Same class and version: the script-method check cannot change, so later calls skip it.
                    if (!self.Type.IsGpu && self.Host is not RlObject)
                    {
                        site.HostCacheType = self.Type;
                        site.HostCacheVersion = version;
                        site.HostCacheArity = args.Length;
                    }
                    return hostResult;
                }
            }
        }

        var interp = RlAotServices.Interpreter;
        if (interp != null && interp.TryCallMethod(self, site.Name, args, out var result))
            return result;

        if (interp != null && interp.CompiledFunctions.TryGetValue((site.Name, args.Length), out var fn))
        {
            // Host probe above returned false for this receiver/host type, so the free function wins
            // on later calls with the same key.
            site.Store(version, fn, global: true, self.Type, self.Host?.GetType());
            return InvokeSite(site, self, args);
        }
        return CallUnqualifiedFallback(self, site.Name, args);
    }

    /// <summary>True when the script class or an RL base declares a method with this name.</summary>
    static bool HasScriptMethod(RlClassType type, string name)
    {
        for (var t = type; t != null; t = t.BaseType)
            if (t.Methods.ContainsKey(name))
                return true;
        return false;
    }

    /// <summary>Module-level call <c>Name(args)</c> with a per-site cache.</summary>
    public static RlValue CallGlobalAt(RlCallSite site, RlValue[] args)
    {
        if (site.Version == RlCallVersion.Current && site.Target != null && site.TargetIsGlobal)
            return InvokeSite(site, null, args);

        int version = RlCallVersion.Current;
        var interp = RlAotServices.Interpreter;
        if (interp != null && interp.CompiledFunctions.TryGetValue((site.Name, args.Length), out var fn))
        {
            site.Store(version, fn, global: true, null, null);
            return InvokeSite(site, null, args);
        }
        return CallGlobal(site.Name, args);
    }

    /// <summary>
    /// Host call <c>self.Name(args)</c> with a cached host member. Same order as <see cref="CallHost"/>:
    /// compiled RL peer, interpreted RL peer, then the CLR host bridge.
    /// </summary>
    public static RlValue CallHostAt(RlObject self, RlHostCallSite site, RlValue[] args)
    {
        // Same cache as the value-receiver path: once the RL lookups have missed for this class and the
        // CLR bridge answered, later calls go straight to the bridge while the compiled-code version holds.
        var bridge = self.Type.AotBridge ?? RlAotServices.Bridge;
        if (bridge != null && site.Version == RlCallVersion.Current && ReferenceEquals(site.ReceiverType, self.Type)
            && self.Host is { } host && host is not RlObject
            && bridge.TryInvokeSite(host, site, args, out var fast))
            return fast;

        if (self.Type.TryGetCompiled(site.Name, args.Length, out var compiled))
            return compiled.Invoke(self, args);
        var interp = RlAotServices.Interpreter;
        if (interp != null && interp.TryCallRlMethod(self, site.Name, args, out var rl))
            return rl;

        if (self.Host == null) return RlValue.Null;
        if (self.Host is RlObject)
            return CallHost(self, site.Name, args);   // rare wrapped-instance recovery path, uncached

        if (bridge != null && bridge.TryInvokeSite(self.Host, site, args, out var result))
        {
            if (!self.Type.IsGpu)
            {
                site.ReceiverType = self.Type;
                site.Version = RlCallVersion.Current;
            }
            return result;
        }
        throw new RlRuntimeException($"Host method '{site.Name}' not found");
    }

    // ---- Direct calls: one or two arguments, no argument array. Each falls back to the array path, which also
    // fills the call-site cache, so the next call takes the direct route.

    static bool CanDirectPeer(RlObject self, RlCallSite site) =>
        site.Version == RlCallVersion.Current && site.Target != null && !site.TargetIsGlobal
        && ReferenceEquals(site.ReceiverType, self.Type);

    static bool CanDirectUnqualified(RlObject self, RlCallSite site) =>
        CanDirectPeer(self, site) && ReferenceEquals(site.HostType, self.Host?.GetType());

    public static RlValue CallPeerAt1(RlObject self, RlCallSite site, RlValue a0)
    {
        if (CanDirectPeer(self, site) && site.Target!.Direct1 is { } d)
        {
            RlCallSite.Enter(site.Name);
            try { return d(self, a0); }
            finally { RlCallSite.Exit(); }
        }
        return CallPeerAt(self, site, new[] { a0 });
    }

    public static RlValue CallPeerAt2(RlObject self, RlCallSite site, RlValue a0, RlValue a1)
    {
        if (CanDirectPeer(self, site) && site.Target!.Direct2 is { } d)
        {
            RlCallSite.Enter(site.Name);
            try { return d(self, a0, a1); }
            finally { RlCallSite.Exit(); }
        }
        return CallPeerAt(self, site, new[] { a0, a1 });
    }

    public static RlValue CallUnqualifiedAt1(RlObject self, RlCallSite site, RlValue a0)
    {
        if (CanDirectUnqualified(self, site) && site.Target!.Direct1 is { } d)
        {
            RlCallSite.Enter(site.Name);
            try { return d(self, a0); }
            finally { RlCallSite.Exit(); }
        }
        return CallUnqualifiedAt(self, site, new[] { a0 });
    }

    public static RlValue CallUnqualifiedAt2(RlObject self, RlCallSite site, RlValue a0, RlValue a1)
    {
        if (CanDirectUnqualified(self, site) && site.Target!.Direct2 is { } d)
        {
            RlCallSite.Enter(site.Name);
            try { return d(self, a0, a1); }
            finally { RlCallSite.Exit(); }
        }
        return CallUnqualifiedAt(self, site, new[] { a0, a1 });
    }

    static RlValue InvokeSite(RlCallSite site, RlObject? self, RlValue[] args)
    {
        RlCallSite.Enter(site.Name);
        try
        {
            if (site.TargetIsGlobal)
                return site.Target!.Invoke(RlAotServices.Interpreter!.ModuleScratch, args);
            return site.Target!.Invoke(self!, args);
        }
        finally
        {
            RlCallSite.Exit();
        }
    }

    public static RlValue CallHost(RlObject self, string name, RlValue[] args)
    {
        // Inherited RL peers (InitScreen on PMScreen) may be lowered to CallHost when BaseType
        // was still null at AOT time — prefer RL (incl. bases) before CLR.
        if (self.Type.TryGetCompiled(name, args.Length, out var compiled))
            return compiled.Invoke(self, args);
        var interp = RlAotServices.Interpreter;
        if (interp != null && interp.TryCallRlMethod(self, name, args, out var rl))
            return rl;

        if (self.Host == null) return RlValue.Null;
        // Recover from accidental WrapOpaque(RlObject): Host is another RL instance.
        if (self.Host is RlObject nested)
            return CallValue(RlValue.FromObject(nested), nested, name, args);
        var bridge = self.Type.AotBridge ?? RlAotServices.Bridge;
        if (bridge != null && bridge.TryInvoke(self.Host, name, args, out var result))
            return result;
        throw new RlRuntimeException($"Host method '{name}' not found");
    }

    public static RlValue CallClrBase(RlObject self, string name, RlValue[] args)
    {
        // RL `base.Foo` — start at BaseType so we do not re-enter the override on self.
        for (var t = self.Type.BaseType; t != null; t = t.BaseType)
        {
            if (t.CompiledMethods.TryGetValue((name, args.Length), out var compiled))
                return compiled.Invoke(self, args);
        }

        var interp = RlAotServices.Interpreter;
        if (interp != null && interp.TryCallBaseMethod(self, name, args, out var rlBase))
            return rlBase;
            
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

    /// <summary>Runtime CLR/RL static call by type simple name (PlayerBag.Tick after late script load).</summary>
    public static RlValue CallStaticByName(string typeName, string name, RlValue[] args)
    {
        if (TryResolveClrType(typeName, out var clr))
            return CallStatic(clr, name, args);

        var rt = RlAotServices.Runtime;
        if (rt != null && rt.TryGetClass(typeName, out var cls))
        {
            if (cls.TryGetCompiled(name, args.Length, out var tm))
                return tm.Invoke(cls.TypeScratch, args);
            var interp = RlAotServices.Interpreter;
            if (interp != null && interp.TryCallMethod(cls.TypeScratch, name, args, out var tr))
                return tr;
        }

        throw new RlRuntimeException($"Host type '{typeName}' not found for static call '{name}'");
    }

    /// <summary>Runtime static property/field/enum get by type simple name (PlayerBag.Equipped, MouseButton.Left).</summary>
    public static RlValue GetStaticByName(string typeName, string member)
    {
        var interp = RlAotServices.Interpreter;
        if (interp != null &&
            interp.TryGetGlobal(typeName, out var modVal) &&
            modVal.Kind == RlValueKind.Module)
        {
            var package = (RlModulePackage)modVal.Raw!;
            if (package.Exports.TryGetValue(member, out var export))
                return export;
        }

        var rt = RlAotServices.Runtime;
        if (rt != null && rt.TryGetEnum(typeName, out var et) &&
            et.Members.TryGetValue(member, out var em))
            return RlValue.FromEnum(em);

        if (TryResolveClrType(typeName, out var clr))
        {
            var bridge = RlAotServices.Bridge;
            if (bridge != null && bridge.TryGetStatic(clr, member, out var clrStatic))
                return clrStatic;
        }

        if (rt != null && rt.TryGetClass(typeName, out var cls) &&
            cls.TypeScratch.Fields.TryGetValue(member, out var field))
            return field;

        return RlValue.Null;
    }

    // Bare names are resolved on every read. Most are not CLR types (fields such as _time or Amp), and the
    // uncached lookup scans every type in every loaded assembly. Results are cached per name, including
    // misses, and the cache is dropped when the set of loaded assemblies changes.
    static readonly Dictionary<string, (Type? Type, bool Found)> ClrTypeCache = new(StringComparer.Ordinal);
    static int _clrCacheAssemblyCount = -1;

    static bool TryResolveClrType(string typeName, out Type clr)
    {
        int assemblies = AppDomain.CurrentDomain.GetAssemblies().Length;
        lock (ClrTypeCache)
        {
            if (assemblies != _clrCacheAssemblyCount)
            {
                ClrTypeCache.Clear();
                _clrCacheAssemblyCount = assemblies;
            }
            if (ClrTypeCache.TryGetValue(typeName, out var hit))
            {
                clr = hit.Type!;
                return hit.Found;
            }
        }

        bool found = TryResolveClrTypeUncached(typeName, out clr!);
        lock (ClrTypeCache)
            ClrTypeCache[typeName] = (found ? clr : null, found);
        return found;
    }

    static bool TryResolveClrTypeUncached(string typeName, out Type clr)
    {
        if (RlAotServices.ClrTypes != null && RlAotServices.ClrTypes.TryResolve(typeName, out clr))
            return true;
        var rt = RlAotServices.Runtime;
        if (rt?.ClrTypes != null && rt.ClrTypes.TryResolve(typeName, out clr))
            return true;

        // Script assemblies can load after catalog build; scan AppDomain once.
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                Type? t = asm.GetType(typeName);
                if (t == null)
                {
                    foreach (var candidate in asm.GetTypes())
                    {
                        if (candidate != null && candidate.IsPublic && !candidate.IsNested &&
                            string.Equals(candidate.Name, typeName, StringComparison.Ordinal))
                        {
                            t = candidate;
                            break;
                        }
                    }
                }
                if (t == null || !t.IsPublic) continue;
                clr = t;
                return true;
            }
            catch
            {
                // reflection-only / unloadable
            }
        }

        clr = null!;
        return false;
    }

    public static RlValue CallStatic(Type clrType, string name, RlValue[] args)
    {
        var bridge = RlAotServices.Bridge;
        if (bridge != null && bridge.TryInvokeStatic(clrType, name, args, out var result))
            return result;

        // CLR catalog wins ResolveName, but many twins live in .rl (QuestObjectiveTarget, …).
        // Fall back when HostBridge miss/arg mismatch so RL statics still run.
        var rt = RlAotServices.Runtime;
        if (rt != null && rt.TryGetClass(clrType.Name, out var cls))
        {
            if (cls.TryGetCompiled(name, args.Length, out var tm))
                return tm.Invoke(cls.TypeScratch, args);
            var interp = RlAotServices.Interpreter;
            if (interp != null && interp.TryCallMethod(cls.TypeScratch, name, args, out var tr))
                return tr;
        }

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

    /// <summary>
    /// <c>new Name(args)</c> with the script class cached on the call site (rebuilt when the compiled-code
    /// version changes). Built-in collections and CLR types take the general <see cref="Construct"/> path.
    /// </summary>
    public static RlValue ConstructAt(RlHostCallSite site, RlValue[] args)
    {
        var interp = RlAotServices.Interpreter;
        if (interp != null && site.Version == RlCallVersion.Current && site.ReceiverType != null)
            return interp.Construct(site.ReceiverType, args);
        if (interp != null && site.Name is not ("List" or "list" or "Array" or "array")
            && interp.TryGetConstructClass(site.Name, out var cls))
        {
            site.ReceiverType = cls;
            site.Version = RlCallVersion.Current;
            return interp.Construct(cls, args);
        }
        return Construct(site.Name, args);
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
        // A declared field with a value wins over a CLR type of the same name (`Size` the field
        // vs `System.Numerics.Size`). Null field placeholders must not shadow catalog types used
        // as `PlayerBag.Tick`, so they fall through to the CLR type check.
        if (self.TryGetField(name, out var field) && field.Kind != RlValueKind.Null)
            return field;

        if (TryResolveClrType(name, out var clr))
            return RlValue.FromClrType(clr);
        if (self.Host != null)
        {
            var bridge = self.Type.AotBridge ?? RlAotServices.Bridge;
            if (bridge != null && bridge.TryGet(self.Host, name, out var hostVal) &&
                hostVal.Kind != RlValueKind.Null)
                return hostVal;
        }
        if (self.Type.TryGetCompiled(name, 0, out _))
            return RlValue.FromString(name); // marker — calls go through CallPeer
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

    // Depth of nested operator-overload dispatch on this thread. An operator body that applies the
    // same operator to an object re-enters Binary; without a bound this recursed until the process
    // died with StackOverflowException.
    [ThreadStatic] private static int _binaryOverloadDepth;
    private const int MaxBinaryOverloadDepth = 32;

    // Per-operator entry points for untyped operands. Two numbers are computed inline; everything else
    // (strings, vectors, script operator overloads, errors) goes through the generic Binary path unchanged.
    public static RlValue OpAdd(RlValue l, RlValue r) =>
        l.Kind == RlValueKind.Number && r.Kind == RlValueKind.Number
            ? RlValue.FromNumber(l.AsNumber() + r.AsNumber()) : Binary("+", l, r);
    public static RlValue OpSub(RlValue l, RlValue r) =>
        l.Kind == RlValueKind.Number && r.Kind == RlValueKind.Number
            ? RlValue.FromNumber(l.AsNumber() - r.AsNumber()) : Binary("-", l, r);
    public static RlValue OpMul(RlValue l, RlValue r) =>
        l.Kind == RlValueKind.Number && r.Kind == RlValueKind.Number
            ? RlValue.FromNumber(l.AsNumber() * r.AsNumber()) : Binary("*", l, r);
    public static RlValue OpDiv(RlValue l, RlValue r) =>
        l.Kind == RlValueKind.Number && r.Kind == RlValueKind.Number
            ? RlValue.FromNumber(l.AsNumber() / r.AsNumber()) : Binary("/", l, r);
    public static RlValue OpMod(RlValue l, RlValue r) =>
        l.Kind == RlValueKind.Number && r.Kind == RlValueKind.Number
            ? RlValue.FromNumber(l.AsNumber() % r.AsNumber()) : Binary("%", l, r);
    public static RlValue OpLess(RlValue l, RlValue r) =>
        l.Kind == RlValueKind.Number && r.Kind == RlValueKind.Number
            ? RlValue.FromBool(l.AsNumber() < r.AsNumber()) : Binary("<", l, r);
    public static RlValue OpLessEqual(RlValue l, RlValue r) =>
        l.Kind == RlValueKind.Number && r.Kind == RlValueKind.Number
            ? RlValue.FromBool(l.AsNumber() <= r.AsNumber()) : Binary("<=", l, r);
    public static RlValue OpGreater(RlValue l, RlValue r) =>
        l.Kind == RlValueKind.Number && r.Kind == RlValueKind.Number
            ? RlValue.FromBool(l.AsNumber() > r.AsNumber()) : Binary(">", l, r);
    public static RlValue OpGreaterEqual(RlValue l, RlValue r) =>
        l.Kind == RlValueKind.Number && r.Kind == RlValueKind.Number
            ? RlValue.FromBool(l.AsNumber() >= r.AsNumber()) : Binary(">=", l, r);

    public static RlValue Binary(string op, RlValue left, RlValue right)
    {
        if (_binaryOverloadDepth >= MaxBinaryOverloadDepth)
        {
            throw new RlRuntimeException(
                $"Operator '{op}' recursed {MaxBinaryOverloadDepth} times on an object. " +
                "A script operator body is probably applying the same operator to 'self'.");
        }

        _binaryOverloadDepth++;
        try
        {
            return BinaryDispatch(op, left, right);
        }
        finally
        {
            _binaryOverloadDepth--;
        }
    }

    // Operator names that were probed on an object's type and not found. Looking them up again
    // every frame cost a reflection probe per operation. Entries expire with RlCallVersion.
    static readonly Dictionary<(RlClassType, Type?, string), int> NoOperatorVersion = new();

    static bool IsKnownNoOperator(RlObject o, string name) =>
        NoOperatorVersion.TryGetValue((o.Type, o.Host?.GetType(), name), out int v)
        && v == RlCallVersion.Current;

    static void MarkNoOperator(RlObject o, string name) =>
        NoOperatorVersion[(o.Type, o.Host?.GetType(), name)] = RlCallVersion.Current;

    private static RlValue BinaryDispatch(string op, RlValue left, RlValue right)
    {
        // String + string: no operator lookup, no vector check.
        if (left.Kind == RlValueKind.String && right.Kind == RlValueKind.String && op == "+")
            return RlValue.FromString(left.AsString() + right.AsString());

        // Vec2/Vec3 with numbers: compute natively. The script operators pick between vector and
        // scalar by reading `other.x` inside a try, so every scalar operand throws and catches.
        if (TryNativeVecBinary(op, left, right, out var native))
            return native;

        var interp = RlAotServices.Interpreter;
        // Prefer RL operator overload on objects (left-biased)
        if (left.Kind == RlValueKind.Object)
        {
            var name = "operator" + op;
            var lo = left.AsObject();
            if (lo.Type.TryGetCompiled(name, 1, out var m))
                return m.Invoke(lo, new[] { right });
            if (interp != null && !IsKnownNoOperator(lo, name)
                && interp.TryCallMethod(lo, name, new[] { right }, out var ov))
                return ov;
            if (interp != null)
                MarkNoOperator(lo, name);
        }

        // Commutative scalar*obj / scalar+obj
        if (right.Kind == RlValueKind.Object && left.Kind == RlValueKind.Number &&
            op is "*" or "+")
        {
            var name = "operator" + op;
            var ro = right.AsObject();
            if (ro.Type.TryGetCompiled(name, 1, out var m))
                return m.Invoke(ro, new[] { left });
            if (interp != null && !IsKnownNoOperator(ro, name)
                && interp.TryCallMethod(ro, name, new[] { left }, out var swapped))
                return swapped;
            if (interp != null)
                MarkNoOperator(ro, name);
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

    /// <summary>
    /// Native Vec2/Vec3 arithmetic with scalars. Returns false (so the script operator runs) for
    /// any other shape: mismatched vector sizes, Vec4, or non-numeric operands.
    /// </summary>
    static bool TryNativeVecBinary(string op, RlValue left, RlValue right, out RlValue result)
    {
        result = RlValue.Null;
        if (op is not ("+" or "-" or "*" or "/"))
            return false;

        bool lv = TryReadMathsVec(left, out int ld, out float lx, out float ly, out float lz);
        bool rv = TryReadMathsVec(right, out int rd, out float rx, out float ry, out float rz);
        bool ln = left.Kind == RlValueKind.Number;
        bool rn = right.Kind == RlValueKind.Number;

        if (!((lv && rv) || (lv && rn) || (ln && rv)))
            return false;
        if (lv && rv && ld != rd)
            return false;

        int dim = lv ? ld : rd;
        float ax = lv ? lx : (float)left.AsNumber();
        float ay = lv ? ly : (float)left.AsNumber();
        float az = lv ? lz : (float)left.AsNumber();
        float bx = rv ? rx : (float)right.AsNumber();
        float by = rv ? ry : (float)right.AsNumber();
        float bz = rv ? rz : (float)right.AsNumber();

        float cx, cy, cz;
        switch (op)
        {
            case "+": cx = ax + bx; cy = ay + by; cz = az + bz; break;
            case "-": cx = ax - bx; cy = ay - by; cz = az - bz; break;
            case "*": cx = ax * bx; cy = ay * by; cz = az * bz; break;
            default:
                // Division by zero stays with the script operator's behavior.
                if (bx == 0f || (dim == 3 && (by == 0f || bz == 0f)) || (dim == 2 && by == 0f))
                    return false;
                cx = ax / bx; cy = ay / by; cz = az / bz;
                break;
        }

        return TryMakeMathsVec(dim, cx, cy, cz, out result);
    }

    /// <summary>Reads a Vec2/Vec3 RL value's components. Other values (including Vec4) return false.</summary>
    static bool TryReadMathsVec(RlValue v, out int dim, out float x, out float y, out float z)
    {
        dim = 0;
        x = y = z = 0f;
        if (v.Kind != RlValueKind.Object)
            return false;
        var obj = v.AsObject();
        if (obj?.Type == null)
            return false;
        string name = obj.Type.Name;
        if (name == "Vec3") dim = 3;
        else if (name == "Vec2") dim = 2;
        else return false;
        var slots = obj.Type.XyzSlots;
        if (obj.Payload == null && slots[0] >= 0 && slots[1] >= 0 && (dim == 2 || slots[2] >= 0))
        {
            // Declared slots: read by index, no name lookup.
            var xs = obj.Fields.GetSlot(slots[0]);
            var ys = obj.Fields.GetSlot(slots[1]);
            if (xs.Kind != RlValueKind.Number || ys.Kind != RlValueKind.Number) return false;
            x = (float)xs.AsNumber();
            y = (float)ys.AsNumber();
            if (dim == 3)
            {
                var zs = obj.Fields.GetSlot(slots[2]);
                if (zs.Kind != RlValueKind.Number) return false;
                z = (float)zs.AsNumber();
            }
            return true;
        }
        if (!obj.TryGetField("x", out var xv) || xv.Kind != RlValueKind.Number) return false;
        if (!obj.TryGetField("y", out var yv) || yv.Kind != RlValueKind.Number) return false;
        x = (float)xv.AsNumber();
        y = (float)yv.AsNumber();
        if (dim == 3)
        {
            if (!obj.TryGetField("z", out var zv) || zv.Kind != RlValueKind.Number) return false;
            z = (float)zv.AsNumber();
        }
        return true;
    }

    static object? _vecOwner;
    static RlClassType? _vec2Class;
    static RlClassType? _vec3Class;

    static bool TryMakeMathsVec(int dim, float x, float y, float z, out RlValue result)
    {
        result = RlValue.Null;
        var rt = RlAotServices.Runtime;
        if (rt == null)
            return false;
        // Build the object straight from its class. Going through TryNew runs the script
        // constructor for every result, which dominated the cost of each vector operation.
        // Vec2/Vec3 class per runtime, looked up once (the name lookup was per operation).
        if (!ReferenceEquals(_vecOwner, rt))
        {
            _vecOwner = rt;
            _vec2Class = rt.TryGetClass("Vec2", out var c2) ? c2 : null;
            _vec3Class = rt.TryGetClass("Vec3", out var c3) ? c3 : null;
        }
        var type = dim == 3 ? _vec3Class : _vec2Class;
        if (type == null)
            return false;
        var obj = new RlObject(type);
        var slots = type.XyzSlots;
        if (slots[0] >= 0 && slots[1] >= 0 && (dim == 2 || slots[2] >= 0))
        {
            obj.Fields.SetSlot(slots[0], RlValue.FromNumber(x));
            obj.Fields.SetSlot(slots[1], RlValue.FromNumber(y));
            if (dim == 3)
                obj.Fields.SetSlot(slots[2], RlValue.FromNumber(z));
        }
        else
        {
            obj.SetField("x", RlValue.FromNumber(x));
            obj.SetField("y", RlValue.FromNumber(y));
            if (dim == 3)
                obj.SetField("z", RlValue.FromNumber(z));
        }
        result = RlValue.FromObject(obj);
        return true;
    }

    public static RlValue Unary(string op, RlValue v)
    {
        if (op == "-" && TryReadMathsVec(v, out int ud, out float ux, out float uy, out float uz))
        {
            if (TryMakeMathsVec(ud, -ux, -uy, -uz, out var negated))
                return negated;
        }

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
        // Plain lists: one copy of the element list (same snapshot the iterator takes), no intermediate list.
        if (collection.Kind == RlValueKind.List)
        {
            var items = ((RlList)collection.Raw!).Items;
            var copy = new RlValue[items.Count];
            items.CopyTo(copy);
            return copy;
        }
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

    /// <summary>
    /// Declarative <c>ui … end</c> from AOT methods — keeps the AST and evaluates via the interpreter
    /// (prop exprs / binds) while <see cref="Interpreter.UiHost"/> builds retained controls.
    /// </summary>
    public static void ExecUiBlock(RlObject self, UiBlockStmt block)
    {
        var interp = RlAotServices.Interpreter;
        if (interp == null)
            throw new RlRuntimeException("ui blocks require an active interpreter");
        interp.RunUiBlock(self, block);
    }

    /// <summary>
    /// <c>target.Name(args)</c> for a value target, with a per-site cache for CLR host objects. Once a call has
    /// reached the CLR bridge (every RL lookup missed), later calls from the same class go straight to the bridge's
    /// cached invoker while the compiled-code version is unchanged. Other value kinds take <see cref="CallValue"/>.
    /// </summary>
    /// <summary>Count of value-receiver host calls (diagnostics: calls per HUD frame).</summary>
    public static long HostCalls;

    /// <summary>
    /// <c>Name.Method(args)</c> where <c>Name</c> is not a local (a CLR type such as <c>MathF</c>, or an RL class).
    /// Once it has resolved to a CLR type, later calls skip <see cref="ResolveName"/> and go straight to the
    /// bridge's cached overload, while the compiled-code version and the class of <c>self</c> are unchanged.
    /// </summary>
    public static RlValue CallNamedHostAt(RlObject self, RlHostCallSite site, RlValue[] args)
    {
        var bridge = RlAotServices.Bridge;
        if (bridge != null && site.Version == RlCallVersion.Current && site.StaticType != null
            && ReferenceEquals(site.OwnerType, self.Type)
            && bridge.TryInvokeStaticSite(site.StaticType, site, args, out var fast))
            return fast;

        var callee = ResolveName(self, site.TargetName ?? "");
        if (callee.Kind == RlValueKind.ClrType && bridge != null)
        {
            var clrType = (Type)callee.Raw!;
            if (bridge.TryInvokeStaticSite(clrType, site, args, out var result))
            {
                site.StaticType = clrType;
                site.OwnerType = self.Type;
                site.Version = RlCallVersion.Current;
                return result;
            }
        }
        return CallValueHostAt(callee, self, site, args);
    }

    /// <summary>
    /// <c>target.Name(a0)</c>: a plain list <c>Add</c> appends with no argument array; everything else goes through
    /// <see cref="CallValueHostAt"/> with the single argument packed as before.
    /// </summary>
    public static RlValue CallValueHostAt1(RlValue callee, RlObject self, RlHostCallSite site, RlValue a0)
    {
        if (callee.Kind == RlValueKind.List && site.Name is "Add" or "add")
        {
            // The list holds its own copy of a struct, so later writes to the local do not change the element.
            ((RlList)callee.Raw!).Add(CopyIfStruct(a0));
            return RlValue.Null;
        }
        return CallValueHostAt(callee, self, site, new[] { a0 });
    }

    public static RlValue CallValueHostAt(RlValue callee, RlObject self, RlHostCallSite site, RlValue[] args)
    {
        if (callee.Kind == RlValueKind.ClrType)
            return CallStatic((Type)callee.Raw!, site.Name, args);
        if (callee.Kind != RlValueKind.Object)
        {
            if (args.Length == 1)
                return CallValueMember1(callee, self, site.Name, args[0]);
            return CallValue(callee, self, site.Name, args);
        }

        var o = callee.AsObject();
        if (RlProfiling.Enabled) HostCalls++;
        if (ReferenceEquals(site.ReceiverType, o.Type) && site.Version == RlCallVersion.Current
            && o.Host is { } host && host is not RlObject)
        {
            var bridge = RlAotServices.Interpreter?.HostBridge ?? o.Type.AotBridge ?? RlAotServices.Bridge;
            if (bridge != null && bridge.TryInvokeSite(host, site, args, out var fast))
                return fast;
        }
        return CallValueObjectSlow(o, site, args);
    }

    /// <summary>
    /// Same order as <see cref="CallValue"/> then <see cref="CallHost"/>. Records the site only when the
    /// CLR bridge is what answers, because that is the only case where the RL lookups can be skipped later.
    /// </summary>
    static RlValue CallValueObjectSlow(RlObject o, RlHostCallSite site, RlValue[] args)
    {
        if (TryGpuProcess(o, site.Name, args, out var gpu))
            return gpu;
        if (o.Type.TryGetCompiled(site.Name, args.Length, out var m))
            return m.Invoke(o, args);
        // Script methods first (same as Interpreter.TryCallMethod), then the host through the cached site path.
        var interp = RlAotServices.Interpreter;
        if (interp != null && interp.TryCallRlMethod(o, site.Name, args, out var rl))
            return rl;

        if (o.Host == null)
            return RlValue.Null;
        if (o.Host is RlObject nested)
            return CallValue(RlValue.FromObject(nested), nested, site.Name, args);

        var hostBridge = interp?.HostBridge ?? o.Type.AotBridge ?? RlAotServices.Bridge;
        if (hostBridge != null && hostBridge.TryInvokeSite(o.Host, site, args, out var result))
        {
            if (!o.Type.IsGpu)
            {
                site.ReceiverType = o.Type;
                site.Version = RlCallVersion.Current;
            }
            return result;
        }
        throw new RlRuntimeException($"Host method '{site.Name}' not found");
    }

    /// <summary>
    /// <c>target.Name(a0)</c> for a value target. A list <c>Add</c> is done directly; anything else takes the
    /// general <see cref="CallValue"/> path with the same behaviour.
    /// </summary>
    public static RlValue CallValueMember1(RlValue callee, RlObject self, string memberName, RlValue a0)
    {
        if (callee.Kind == RlValueKind.List && (memberName == "Add" || memberName == "add"))
        {
            ((RlList)callee.Raw!).Add(CopyIfStruct(a0));
            return RlValue.Null;
        }
        return CallValue(callee, self, memberName, new[] { a0 });
    }

    public static RlValue CallValue(RlValue callee, RlObject self, string? memberName, RlValue[] args)
    {
        if (memberName != null)
        {
            if (callee.Kind == RlValueKind.String
                && Interpreter.TryCallStringMethod(callee.AsString(), memberName, args, out var strResult))
                return strResult;

            if (callee.Kind == RlValueKind.List)
            {
                var list = (RlList)callee.Raw!;
                if (Interpreter.TryCallListMethod(list, memberName, args, out var listResult))
                    return listResult;
                throw new RlRuntimeException($"Cannot call '{memberName}' on List");
            }
            // Host sequences (UICollection, List<T>, …): foreach uses Sequence; Add/Clear go to CLR Source.
            if (callee.Kind == RlValueKind.Sequence)
            {
                var seq = (RlHostSequence)callee.Raw!;
                var bridge = RlAotServices.Bridge;
                if (bridge != null && bridge.TryInvoke(seq.Source, memberName, args, out var seqResult))
                    return seqResult;
                throw new RlRuntimeException($"Cannot call '{memberName}' on Sequence");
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
