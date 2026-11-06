using System.Collections;

namespace ResonanceLang.Runtime;

/// <summary>Mutable RL list (<c>new List()</c> / <c>[a, b]</c>).</summary>
public sealed class RlList
{
    readonly List<RlValue> _items;

    public RlList(IEnumerable<RlValue>? items = null, bool isArray = false)
    {
        _items = items != null ? new List<RlValue>(items) : new List<RlValue>();
        IsArray = isArray;
    }

    /// <summary>
    /// Deferred element fill (GClass Write output). Runs once, on the first access to the elements, so a
    /// list the script never reads is never unpacked. Cleared before it runs.
    /// </summary>
    public Action<RlList>? Pending { get; set; }

    /// <summary>
    /// Packed bytes behind a pending fill, so a host can read the elements without unpacking them.
    /// Only meaningful while <see cref="Pending"/> is set.
    /// </summary>
    public RlPackedElements? Packed { get; set; }

    void Materialize()
    {
        var pending = Pending;
        if (pending == null)
            return;
        Pending = null;
        Packed = null;
        pending(this);
    }

    /// <summary>Elements. Runs any pending fill first.</summary>
    public List<RlValue> Items
    {
        get
        {
            Materialize();
            return _items;
        }
    }

    /// <summary>When true, behaves as a fixed array (no add/remove).</summary>
    public bool IsArray { get; }

    public int Count
    {
        get
        {
            Materialize();
            return _items.Count;
        }
    }

    /// <summary>Element count without running a pending fill. For the GPU pack/unpack bookkeeping only.</summary>
    internal int RawCount => _items.Count;

    /// <summary>Bumps on Add / Clear / indexer set — GClass pack cache invalidation.</summary>
    public int MutVersion { get; private set; }

    /// <summary>Element access without running a pending fill (GClass unpack writes only).</summary>
    internal RlValue RawGet(int index) => _items[index];

    internal void RawSet(int index, RlValue value)
    {
        _items[index] = value;
        MutVersion++;
    }

    /// <summary>Append without running a pending fill (GClass unpack/defaults only).</summary>
    internal void AddRaw(RlValue value)
    {
        _items.Add(value);
        MutVersion++;
    }

    public RlValue this[int index]
    {
        get
        {
            Materialize();
            if (index < 0 || index >= _items.Count)
                throw new RlRuntimeException($"Index {index} out of range (count {_items.Count})");
            return _items[index];
        }
        set
        {
            Materialize();
            if (index < 0 || index >= _items.Count)
                throw new RlRuntimeException($"Index {index} out of range (count {_items.Count})");
            _items[index] = value;
            MutVersion++;
        }
    }

    public void Add(RlValue value)
    {
        Materialize();
        if (IsArray)
            throw new RlRuntimeException("Cannot add to a fixed Array");
        _items.Add(value);
        MutVersion++;
    }

    public void Clear()
    {
        Materialize();
        if (IsArray)
            throw new RlRuntimeException("Cannot clear a fixed Array");
        _items.Clear();
        MutVersion++;
    }

    public override string ToString() =>
        (IsArray ? "Array" : "List") + "[" + string.Join(", ", Items.Select(i => i.ToString())) + "]";
}

/// <summary>
/// Packed std430 element bytes of a GClass Write output, kept until the list is first read. The offsets
/// locate x, y and z inside each element (-1 when the element has no such member).
/// </summary>
public sealed class RlPackedElements
{
    public RlPackedElements(byte[] data, int count, int stride, int offX, int offY, int offZ)
    {
        Data = data;
        Count = count;
        Stride = stride;
        OffX = offX;
        OffY = offY;
        OffZ = offZ;
    }

    public byte[] Data { get; }
    public int Count { get; }
    public int Stride { get; }
    public int OffX { get; }
    public int OffY { get; }
    public int OffZ { get; }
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
