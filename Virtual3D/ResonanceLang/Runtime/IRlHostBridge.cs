namespace ResonanceLang.Runtime;

/// <summary>
/// Optional host reflection bridge. Invoked only after RL fields / methods miss,
/// so script state stays fast and host lookup can be cached per CLR type.
/// Also supplies member catalogs for IntelliSense / semantic analysis.
/// </summary>
public interface IRlHostBridge
{
    bool TryGet(object host, string name, out RlValue value);
    bool TrySet(object host, string name, RlValue value);
    bool TryInvoke(object host, string name, IReadOnlyList<RlValue> args, out RlValue result);

    /// <summary>
    /// Host method call from a compiled call site. Bridges that can cache the resolved member on the
    /// site override this; the default resolves by name every time.
    /// </summary>
    bool TryInvokeSite(object host, Compile.RlHostCallSite site, IReadOnlyList<RlValue> args, out RlValue result) =>
        TryInvoke(host, site.Name, args, out result);

    /// <summary>Property read from a compiled member site. Bridges that cache the accessor on the site override this.</summary>
    bool TryGetSite(object host, Compile.RlHostCallSite site, out RlValue value) => TryGet(host, site.Name, out value);

    /// <summary>Property write from a compiled member site. Bridges that cache the accessor on the site override this.</summary>
    bool TrySetSite(object host, Compile.RlHostCallSite site, RlValue value) => TrySet(host, site.Name, value);

    /// <summary>Static property / field get (e.g. <c>PlayerBag.Equipped</c> via global CLR resolve).</summary>
    bool TryGetStatic(Type clrType, string name, out RlValue value);

    /// <summary>Static property / field set (e.g. <c>NodeInteractionSystem.PlayHoverOutlineTarget = null</c>).</summary>
    bool TrySetStatic(Type clrType, string name, RlValue value);

    /// <summary>Static method invoke (e.g. <c>PlayerBag.Tick(dt)</c>).</summary>
    bool TryInvokeStatic(Type clrType, string name, IReadOnlyList<RlValue> args, out RlValue result);

    /// <summary>
    /// Static method call from a compiled call site (e.g. <c>MathF.Sqrt(x)</c>). Bridges that can cache the
    /// resolved overload on the site override this; the default resolves by name every time.
    /// </summary>
    bool TryInvokeStaticSite(Type clrType, Compile.RlHostCallSite site, IReadOnlyList<RlValue> args, out RlValue result) =>
        TryInvokeStatic(clrType, site.Name, args, out result);

    /// <summary>Construct a CLR instance when needed by host interop.</summary>
    bool TryConstruct(Type clrType, IReadOnlyList<RlValue> args, out RlValue value);

    /// <summary>
    /// List public host members for IntelliSense.
    /// Prefer <paramref name="clrType"/> when known; otherwise map
    /// <paramref name="rlHostKind"/> (<c>GameNode</c> / <c>GameComponent</c> /
    /// <c>NodeInteraction</c>) to the CLR host type.
    /// </summary>
    bool TryListMembers(string? rlHostKind, Type? clrType, out IReadOnlyList<RlHostMemberInfo> members);
}
