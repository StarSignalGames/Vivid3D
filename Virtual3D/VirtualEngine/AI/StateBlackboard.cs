using System;
using System.Collections.Generic;

namespace Virtual3D.AI
{
    /// <summary>Per-instance key/value bag shared by all active substates on one machine.</summary>
    public sealed class StateBlackboard
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.OrdinalIgnoreCase);

        public void Set<T>(string key, T value) => _values[key] = value;

        public bool TryGet<T>(string key, out T? value)
        {
            if (_values.TryGetValue(key, out var raw) && raw is T typed)
            {
                value = typed;
                return true;
            }
            value = default;
            return false;
        }

        public T Get<T>(string key, T fallback = default!)
            => TryGet<T>(key, out var v) && v is not null ? v : fallback;

        /// <summary>Bool lookup for transition guards (missing key = false).</summary>
        public bool GetBool(string key)
        {
            if (!_values.TryGetValue(key, out var raw) || raw == null) return false;
            if (raw is bool b) return b;
            if (raw is int i) return i != 0;
            if (raw is string s)
                return bool.TryParse(s, out var pb) && pb;
            return false;
        }

        public bool Has(string key) => _values.ContainsKey(key);

        public void Remove(string key) => _values.Remove(key);

        public void Clear() => _values.Clear();
    }
}
