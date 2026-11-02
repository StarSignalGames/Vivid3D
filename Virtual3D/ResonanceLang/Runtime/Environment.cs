namespace ResonanceLang.Runtime;

public sealed class Environment
{
    readonly Dictionary<string, (RlValue Value, bool IsMut)> _values = new(StringComparer.Ordinal);
    Environment? _enclosing;

    public Environment(Environment? enclosing = null)
    {
        _enclosing = enclosing;
    }

    /// <summary>Reuse a pooled frame: clear locals and retarget enclosing.</summary>
    public void Reset(Environment? enclosing)
    {
        _values.Clear();
        _enclosing = enclosing;
    }

    public void Define(string name, RlValue value, bool isMut)
    {
        _values[name] = (value, isMut);
    }

    public bool TryGet(string name, out RlValue value)
    {
        if (_values.TryGetValue(name, out var entry))
        {
            value = entry.Value;
            return true;
        }

        if (_enclosing != null)
            return _enclosing.TryGet(name, out value);

        value = RlValue.Null;
        return false;
    }

    public RlValue Get(string name)
    {
        if (TryGet(name, out var v)) return v;
        throw new RlRuntimeException($"Undefined name '{name}'");
    }

    public void Assign(string name, RlValue value)
    {
        if (_values.TryGetValue(name, out var entry))
        {
            if (!entry.IsMut)
                throw new RlRuntimeException($"Cannot assign to immutable binding '{name}'");
            _values[name] = (value, true);
            return;
        }

        if (_enclosing != null)
        {
            _enclosing.Assign(name, value);
            return;
        }

        throw new RlRuntimeException($"Undefined name '{name}'");
    }
}
