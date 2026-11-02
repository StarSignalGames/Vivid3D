namespace ResonanceLang.Runtime;

/// <summary>
/// Resolves CLR type names for <c>class X &lt; C[Type]</c> inheritance and bare global statics
/// (<c>PlayerBag</c>, <c>GameInput</c>, …). Host provides an eager O(1) cache.
/// </summary>
public interface IRlClrTypeResolver
{
    bool TryResolve(string typeName, out Type type);
}
