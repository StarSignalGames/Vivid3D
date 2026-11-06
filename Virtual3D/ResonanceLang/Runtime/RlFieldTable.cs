using System;
using System.Collections;
using System.Collections.Generic;

namespace ResonanceLang.Runtime;

/// <summary>
/// Declared-field slot layout for one class: names in slot order and name → slot index. Immutable.
/// A new layout object is made when the class's field list changes (see <c>RlClassType.FieldLayout</c>).
/// </summary>
public sealed class RlFieldLayout
{
    private RlFieldLayout(string[] names, Dictionary<string, int> index)
    {
        Names = names;
        Index = index;
    }

    public string[] Names { get; }
    public IReadOnlyDictionary<string, int> Index { get; }

    /// <summary>Builds the layout: inherited names first, then this class's own non-static fields.</summary>
    public static RlFieldLayout Build(RlFieldLayout? baseLayout, IEnumerable<Ast.FieldDecl> fields)
    {
        var names = new List<string>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        if (baseLayout != null)
        {
            for (int i = 0; i < baseLayout.Names.Length; i++)
            {
                names.Add(baseLayout.Names[i]);
                index[baseLayout.Names[i]] = i;
            }
        }
        foreach (var f in fields)
        {
            if (f.IsStatic || index.ContainsKey(f.Name))
                continue;
            index[f.Name] = names.Count;
            names.Add(f.Name);
        }
        return new RlFieldLayout(names.ToArray(), index);
    }
}

/// <summary>
/// Field storage for ordinary (non-struct) objects. It implements <see cref="IDictionary{TKey,TValue}"/>
/// so existing code that reads <c>Fields</c> keeps working. Declared fields live in fixed slots
/// (see <see cref="RlClassType.FieldSlotIndex"/>), so compiled code can address them by index with no
/// hashing. Names the class does not declare go to an overflow dictionary.
/// </summary>
public sealed class RlFieldTable : IDictionary<string, RlValue>
{
    private struct Cell
    {
        public RlValue Value;
        public bool Present;
    }

    private readonly Cell[] _cells;
    private Dictionary<string, RlValue>? _extra;
    private int _slotCount;

    /// <summary>The layout this table was built with. Lookups use it, never the class's current layout.</summary>
    public RlFieldLayout Layout { get; }

    public RlFieldTable(RlFieldLayout layout)
    {
        Layout = layout;
        int n = layout.Names.Length;
        _cells = n == 0 ? Array.Empty<Cell>() : new Cell[n];
    }

    /// <summary>Value of a declared field by slot index. Unset slots read as the default value.</summary>
    public RlValue GetSlot(int index) => _cells[index].Value;

    /// <summary>Declared field by slot index, with the same presence rule as <see cref="TryGetValue"/>.</summary>
    public bool TryGetSlot(int index, out RlValue value)
    {
        if (_cells[index].Present)
        {
            value = _cells[index].Value;
            return true;
        }
        value = RlValue.Null;
        return false;
    }

    /// <summary>Stores a declared field by slot index.</summary>
    public void SetSlot(int index, RlValue value)
    {
        if (!_cells[index].Present)
        {
            _cells[index].Present = true;
            _slotCount++;
        }
        _cells[index].Value = value;
    }

    public RlValue this[string key]
    {
        get
        {
            if (TryGetValue(key, out var v))
                return v;
            throw new KeyNotFoundException(key);
        }
        set
        {
            if (Layout.Index.TryGetValue(key, out int slot))
            {
                SetSlot(slot, value);
                return;
            }
            (_extra ??= new Dictionary<string, RlValue>(StringComparer.Ordinal))[key] = value;
        }
    }

    public int Count => _slotCount + (_extra?.Count ?? 0);
    public bool IsReadOnly => false;

    public bool TryGetValue(string key, out RlValue value)
    {
        if (Layout.Index.TryGetValue(key, out int slot))
        {
            if (_cells[slot].Present)
            {
                value = _cells[slot].Value;
                return true;
            }
            value = default;
            return false;
        }
        if (_extra != null && _extra.TryGetValue(key, out value!))
            return true;
        value = default;
        return false;
    }

    public bool ContainsKey(string key)
    {
        if (Layout.Index.TryGetValue(key, out int slot))
            return _cells[slot].Present;
        return _extra != null && _extra.ContainsKey(key);
    }

    public void Add(string key, RlValue value)
    {
        if (ContainsKey(key))
            throw new ArgumentException($"Field '{key}' already exists", nameof(key));
        this[key] = value;
    }

    public bool Remove(string key)
    {
        if (Layout.Index.TryGetValue(key, out int slot))
        {
            if (!_cells[slot].Present)
                return false;
            _cells[slot].Present = false;
            _cells[slot].Value = default;
            _slotCount--;
            return true;
        }
        return _extra != null && _extra.Remove(key);
    }

    public void Clear()
    {
        Array.Clear(_cells);
        _slotCount = 0;
        _extra = null;
    }

    public ICollection<string> Keys
    {
        get
        {
            var list = new List<string>(Count);
            foreach (var kv in this)
                list.Add(kv.Key);
            return list;
        }
    }

    public ICollection<RlValue> Values
    {
        get
        {
            var list = new List<RlValue>(Count);
            foreach (var kv in this)
                list.Add(kv.Value);
            return list;
        }
    }

    public bool Contains(KeyValuePair<string, RlValue> item) =>
        TryGetValue(item.Key, out var v) && EqualityComparer<RlValue>.Default.Equals(v, item.Value);

    public void Add(KeyValuePair<string, RlValue> item) => Add(item.Key, item.Value);

    public bool Remove(KeyValuePair<string, RlValue> item) =>
        Contains(item) && Remove(item.Key);

    public void CopyTo(KeyValuePair<string, RlValue>[] array, int arrayIndex)
    {
        foreach (var kv in this)
            array[arrayIndex++] = kv;
    }

    public IEnumerator<KeyValuePair<string, RlValue>> GetEnumerator()
    {
        var names = Layout.Names;
        for (int i = 0; i < _cells.Length; i++)
        {
            if (_cells[i].Present)
                yield return new KeyValuePair<string, RlValue>(names[i], _cells[i].Value);
        }
        if (_extra != null)
        {
            foreach (var kv in _extra)
                yield return kv;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
