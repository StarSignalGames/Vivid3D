using System.Collections;

namespace ResonanceLang.Runtime;

/// <summary>Mutable RL list (<c>new List()</c> / <c>[a, b]</c>).</summary>
public sealed class RlList
{
    public RlList(IEnumerable<RlValue>? items = null, bool isArray = false)
    {
        Items = items != null ? new List<RlValue>(items) : new List<RlValue>();
        IsArray = isArray;
    }

    public List<RlValue> Items { get; }
    /// <summary>When true, behaves as a fixed array (no add/remove).</summary>
    public bool IsArray { get; }
    public int Count => Items.Count;
    /// <summary>Bumps on Add / Clear / indexer set — GClass pack cache invalidation.</summary>
    public int MutVersion { get; private set; }

    public RlValue this[int index]
    {
        get
        {
            if (index < 0 || index >= Items.Count)
                throw new RlRuntimeException($"Index {index} out of range (count {Items.Count})");
            return Items[index];
        }
        set
        {
            if (index < 0 || index >= Items.Count)
                throw new RlRuntimeException($"Index {index} out of range (count {Items.Count})");
            Items[index] = value;
            MutVersion++;
        }
    }

    public void Add(RlValue value)
    {
        if (IsArray)
            throw new RlRuntimeException("Cannot add to a fixed Array");
        Items.Add(value);
        MutVersion++;
    }

    public void Clear()
    {
        if (IsArray)
            throw new RlRuntimeException("Cannot clear a fixed Array");
        Items.Clear();
        MutVersion++;
    }

    public override string ToString() =>
        (IsArray ? "Array" : "List") + "[" + string.Join(", ", Items.Select(i => i.ToString())) + "]";
}

/// <summary>
/// Lazy wrapper over any C# <see cref="IEnumerable"/> from HostBridge
/// (List&lt;T&gt;, arrays, GraphChildren, etc.).
/// </summary>
public sealed class RlHostSequence
{
    readonly IEnumerable _source;
    readonly Func<object?, RlValue> _convert;

    public RlHostSequence(IEnumerable source, Func<object?, RlValue> convert)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _convert = convert ?? throw new ArgumentNullException(nameof(convert));
    }

    public IEnumerable Source => _source;

    public int? TryCount()
    {
        if (_source is ICollection c) return c.Count;
        if (_source is ICollection<object> co) return co.Count;
        return null;
    }

    public IEnumerable<RlValue> Enumerate()
    {
        foreach (var item in _source)
            yield return _convert(item);
    }

    public override string ToString() =>
        $"Sequence({_source.GetType().Name}, count={TryCount()?.ToString() ?? "?"})";
}

/// <summary>Shared iteration helpers for foreach / indexing.</summary>
public static class RlIterate
{
    public static IEnumerable<RlValue> Enumerate(RlValue value)
    {
        switch (value.Kind)
        {
            case RlValueKind.List:
                return ((RlList)value.Raw!).Items;
            case RlValueKind.Sequence:
                return ((RlHostSequence)value.Raw!).Enumerate();
            case RlValueKind.String:
            {
                var s = value.AsString();
                return s.Select(ch => RlValue.FromString(ch.ToString()));
            }
            case RlValueKind.Null:
                return Array.Empty<RlValue>();
            default:
                throw new RlRuntimeException($"Value of kind {value.Kind} is not iterable");
        }
    }

    public static bool TryGetCount(RlValue value, out int count)
    {
        count = 0;
        switch (value.Kind)
        {
            case RlValueKind.List:
                count = ((RlList)value.Raw!).Count;
                return true;
            case RlValueKind.Sequence:
            {
                var n = ((RlHostSequence)value.Raw!).TryCount();
                if (n == null) return false;
                count = n.Value;
                return true;
            }
            case RlValueKind.String:
                count = value.AsString().Length;
                return true;
            default:
                return false;
        }
    }

    public static bool TryIndex(RlValue value, int index, out RlValue item)
    {
        item = RlValue.Null;
        switch (value.Kind)
        {
            case RlValueKind.List:
                item = ((RlList)value.Raw!)[index];
                return true;
            case RlValueKind.Sequence:
            {
                int i = 0;
                foreach (var v in ((RlHostSequence)value.Raw!).Enumerate())
                {
                    if (i == index)
                    {
                        item = v;
                        return true;
                    }
                    i++;
                }
                return false;
            }
            case RlValueKind.String:
            {
                var s = value.AsString();
                if (index < 0 || index >= s.Length) return false;
                item = RlValue.FromString(s[index].ToString());
                return true;
            }
            default:
                return false;
        }
    }
}
