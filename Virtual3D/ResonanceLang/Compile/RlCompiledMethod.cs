using ResonanceLang.Runtime;

namespace ResonanceLang.Compile;

/// <summary>One RL function lowered to a CLR delegate (no bytecode).</summary>
public sealed class RlCompiledMethod
{
    public RlCompiledMethod(string name, int arity, Delegate entry, Func<RlObject, RlValue[], RlValue> invoke)
    {
        Name = name;
        Arity = arity;
        Entry = entry;
        Invoke = invoke;
    }

    public string Name { get; }
    public int Arity { get; }

    /// <summary>Typed entry when available (e.g. <see cref="Action{RlObject,float}"/>).</summary>
    public Delegate Entry { get; }

    /// <summary>Uniform invoke used by the runtime dispatch table.</summary>
    public Func<RlObject, RlValue[], RlValue> Invoke { get; }
}
