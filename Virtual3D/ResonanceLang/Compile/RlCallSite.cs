using System;
using System.Threading;
using ResonanceLang.Runtime;

namespace ResonanceLang.Compile;

/// <summary>
/// One emitted host-method call site (<c>self.Name(args)</c> that reaches the CLR host).
/// <see cref="Cache"/> is owned by the host bridge that resolved it (for CsReflectBridge, the
/// exact-arity method invoker for <see cref="HostType"/>).
/// </summary>
public sealed class RlHostCallSite
{
    public RlHostCallSite(string name, int arity)
    {
        Name = name;
        Arity = arity;
    }

    public string Name { get; }
    public int Arity { get; }
    public Type? HostType { get; set; }
    public object? Cache { get; set; }

    /// <summary>
    /// Value-receiver calls (<c>local.Name(args)</c>): the RL class for which the RL lookups missed and the
    /// CLR bridge was used. Valid while <see cref="Version"/> matches <see cref="RlCallVersion.Current"/>.
    /// </summary>
    public RlClassType? ReceiverType { get; set; }
    public int Version { get; set; }

    /// <summary>
    /// Named static target (<c>Name.Method(args)</c> where <c>Name</c> is not a local): the identifier
    /// (<see cref="TargetName"/>), the class of <c>self</c> it was resolved from (<see cref="OwnerType"/>), and
    /// the CLR type it resolved to (<see cref="StaticType"/>).
    /// </summary>
    public string? TargetName { get; init; }
    public RlClassType? OwnerType { get; set; }
    public Type? StaticType { get; set; }

    /// <summary>
    /// Member sites (<c>obj.Name</c>): for a declared field of <see cref="OwnerType"/>, its slot index. -1 when the
    /// member is not a declared field of the class (host member, or not cached yet).
    /// </summary>
    public int FieldSlot = -1;
}

/// <summary>
/// Global generation counter for compiled code. Any change to compiled methods or functions
/// (recompile, hot reload, class rebuild) bumps it, so every call-site cache created earlier is
/// revalidated on its next call. Reads are a single int compare on the fast path.
/// </summary>
public static class RlCallVersion
{
    private static int _current;

    public static int Current => Volatile.Read(ref _current);

    public static void Bump() => Interlocked.Increment(ref _current);
}

/// <summary>
/// One emitted call site (<c>Name(args)</c> or <c>self.Name(args)</c>) in compiled RL code.
/// Caches the resolved compiled target so repeat calls skip the name-keyed dictionaries, the
/// host reflection probe, and the interpreter entry point. The cache is only used while
/// <see cref="RlCallVersion"/> and the receiver type (and host type, for unqualified calls)
/// still match what was resolved, so resolution order is unchanged.
/// </summary>
public sealed class RlCallSite
{
    /// <summary>Cached host-method site for unqualified calls that resolve to the host (see RlAotOps.CallUnqualifiedAt).</summary>
    public RlHostCallSite? HostSite;

    /// <summary>
    /// Host-only unqualified calls: the class, arity and compiled-code version for which the script-method check
    /// has already come up empty, so the host can be called straight through <see cref="HostSite"/>.
    /// </summary>
    public RlClassType? HostCacheType;
    public int HostCacheVersion;
    public int HostCacheArity;

    public const int MaxDepth = 400;

    [ThreadStatic] private static int _depth;

    public RlCallSite(string name, int arity)
    {
        Name = name;
        Arity = arity;
    }

    public string Name { get; }
    public int Arity { get; }

    // Cached resolution. Written only by the slow path in RlAotOps.
    internal int Version = -1;
    internal RlClassType? ReceiverType;
    internal Type? HostType;
    internal RlCompiledMethod? Target;
    internal bool TargetIsGlobal;

    internal void Store(int version, RlCompiledMethod target, bool global, RlClassType? receiverType, Type? hostType)
    {
        Target = target;
        TargetIsGlobal = global;
        ReceiverType = receiverType;
        HostType = hostType;
        Version = version;
    }

    /// <summary>Recursion guard shared with the interpreter entry point (same limit and message).</summary>
    public static void Enter(string name)
    {
        if (_depth >= MaxDepth)
            throw new RlRuntimeException(
                $"Script recursion limit ({MaxDepth}) reached in '{name}'. " +
                "Check the function for a missing base case or a loop index that never advances.");
        _depth++;
    }

    public static void Exit() => _depth--;
}
