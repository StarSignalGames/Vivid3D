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

    // Direct entries take the arguments as parameters (no argument array). Compiled on first use.
    Func<int, Delegate>? _directFactory;
    Func<RlObject, RlValue, RlValue>? _direct1;
    Func<RlObject, RlValue, RlValue, RlValue>? _direct2;
    bool _direct1Tried, _direct2Tried;

    /// <summary>Set by the compiler: builds the direct entry for an arity (1 or 2).</summary>
    public void SetDirectFactory(Func<int, Delegate> factory) => _directFactory = factory;

    /// <summary>One-argument direct entry, or null when this method does not take exactly one argument.</summary>
    public Func<RlObject, RlValue, RlValue>? Direct1
    {
        get
        {
            if (!_direct1Tried)
            {
                _direct1Tried = true;
                if (Arity == 1 && _directFactory != null)
                    _direct1 = (Func<RlObject, RlValue, RlValue>)_directFactory(1);
            }
            return _direct1;
        }
    }

    /// <summary>Two-argument direct entry, or null when this method does not take exactly two arguments.</summary>
    public Func<RlObject, RlValue, RlValue, RlValue>? Direct2
    {
        get
        {
            if (!_direct2Tried)
            {
                _direct2Tried = true;
                if (Arity == 2 && _directFactory != null)
                    _direct2 = (Func<RlObject, RlValue, RlValue, RlValue>)_directFactory(2);
            }
            return _direct2;
        }
    }
}
