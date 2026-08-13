using System;
using System.Collections.Generic;
using System.Linq;

namespace Virtual3D.Core
{
    /// <summary>Kind of mutation reported by <see cref="Register.Changed"/>.</summary>
    public enum RegisterChangeKind
    {
        Set,
        Remove,
        Clear
    }

    /// <summary>Payload for <see cref="Register.Changed"/>.</summary>
    public readonly struct RegisterChange
    {
        public RegisterChangeKind Kind { get; init; }
        public Type? NameType { get; init; }
        public object? Name { get; init; }
        public Type? ValueType { get; init; }
        public object? OldValue { get; init; }
        public object? NewValue { get; init; }
    }

    /// <summary>One entry produced by <see cref="Register.Export"/> / consumed by <see cref="Register.Import"/>.</summary>
    public sealed class RegisterSnapshotEntry
    {
        public string NameType { get; set; } = "";
        public object? Name { get; set; }
        public string ValueType { get; set; } = "";
        public object? Value { get; set; }
    }

    /// <summary>Portable snapshot of the global register (in-memory; serialize with System.Text.Json as needed).</summary>
    public sealed class RegisterSnapshot
    {
        public List<RegisterSnapshotEntry> Entries { get; set; } = new();
    }

    /// <summary>
    /// Global typed key/value store for gameplay flags and values (e.g. "Found Red Key").
    /// Survives map/graph reloads; distinct from per-graph <c>LogicContext.Variables</c>.
    /// </summary>
    public static class Register
    {
        private sealed class Entry
        {
            public required Type ValueType { get; init; }
            public object? Value { get; set; }
        }

        private readonly struct EntryKey : IEquatable<EntryKey>
        {
            public readonly Type NameType;
            public readonly object Name;

            public EntryKey(Type nameType, object name)
            {
                NameType = nameType;
                Name = name;
            }

            public bool Equals(EntryKey other) =>
                NameType == other.NameType && Equals(Name, other.Name);

            public override bool Equals(object? obj) =>
                obj is EntryKey other && Equals(other);

            public override int GetHashCode() => HashCode.Combine(NameType, Name);
        }

        private static readonly Dictionary<EntryKey, Entry> Entries = new();

        /// <summary>Raised after Set, Remove, or Clear mutates the store.</summary>
        public static event Action<RegisterChange>? Changed;

        /// <summary>Total number of entries.</summary>
        public static int Count => Entries.Count;

        /// <summary>Number of entries whose name type is <typeparamref name="TName"/>.</summary>
        public static int CountOf<TName>() where TName : notnull
        {
            var nameType = typeof(TName);
            int n = 0;
            foreach (var key in Entries.Keys)
            {
                if (key.NameType == nameType)
                    n++;
            }
            return n;
        }

        /// <summary>Insert or overwrite a typed value.</summary>
        public static void Set<TName, TValue>(TName name, TValue value) where TName : notnull
        {
            var key = MakeKey(name);
            Entries.TryGetValue(key, out var existing);
            object? oldValue = existing?.Value;

            Entries[key] = new Entry
            {
                ValueType = typeof(TValue),
                Value = value
            };

            Raise(new RegisterChange
            {
                Kind = RegisterChangeKind.Set,
                NameType = typeof(TName),
                Name = name,
                ValueType = typeof(TValue),
                OldValue = oldValue,
                NewValue = value
            });
        }

        /// <summary>
        /// Untyped set for events/graph nodes. Stores under <paramref name="value"/>'s runtime type
        /// (or <see cref="string"/> when null).
        /// </summary>
        public static void SetDynamic<TName>(TName name, object? value) where TName : notnull
        {
            if (value == null)
            {
                Set<TName, string?>(name, null);
                return;
            }

            var valueType = value.GetType();
            var key = MakeKey(name);
            Entries.TryGetValue(key, out var existing);

            Entries[key] = new Entry
            {
                ValueType = valueType,
                Value = value
            };

            Raise(new RegisterChange
            {
                Kind = RegisterChangeKind.Set,
                NameType = typeof(TName),
                Name = name,
                ValueType = valueType,
                OldValue = existing?.Value,
                NewValue = value
            });
        }

        /// <summary>Untyped read for events/graph nodes.</summary>
        public static bool TryGetDynamic<TName>(TName name, out object? value) where TName : notnull
        {
            if (Entries.TryGetValue(MakeKey(name), out var entry))
            {
                value = entry.Value;
                return true;
            }
            value = null;
            return false;
        }

        /// <summary>Write only if the name is not already present. Returns true when written.</summary>
        public static bool SetOnce<TName, TValue>(TName name, TValue value) where TName : notnull
        {
            if (ValueExists(name))
                return false;
            Set(name, value);
            return true;
        }

        /// <summary>
        /// Sets <paramref name="newValue"/> only if the current value equals <paramref name="expected"/>.
        /// Returns false if missing or not equal.
        /// </summary>
        public static bool CompareAndSet<TName, TValue>(TName name, TValue expected, TValue newValue) where TName : notnull
        {
            if (!TryGet(name, out TValue current))
                return false;
            if (!EqualityComparer<TValue>.Default.Equals(current, expected))
                return false;
            Set(name, newValue);
            return true;
        }

        /// <summary>Safe typed read. Returns false if missing or value type mismatches.</summary>
        public static bool TryGet<TName, TValue>(TName name, out TValue value) where TName : notnull
        {
            value = default!;
            if (!Entries.TryGetValue(MakeKey(name), out var entry))
                return false;
            if (entry.ValueType != typeof(TValue))
                return false;

            if (entry.Value is TValue typed)
            {
                value = typed;
                return true;
            }

            if (entry.Value == null)
            {
                value = default!;
                return true;
            }

            return false;
        }

        /// <summary>Typed read. Throws if missing or wrong value type.</summary>
        public static TValue Get<TName, TValue>(TName name) where TName : notnull
        {
            if (!Entries.TryGetValue(MakeKey(name), out var entry))
                throw new KeyNotFoundException($"Register has no entry for name '{name}' ({typeof(TName).Name}).");

            if (entry.ValueType != typeof(TValue))
            {
                throw new InvalidCastException(
                    $"Register entry '{name}' is {entry.ValueType.Name}, not {typeof(TValue).Name}.");
            }

            if (entry.Value is TValue typed)
                return typed;

            if (entry.Value == null)
                return default!;

            throw new InvalidCastException(
                $"Register entry '{name}' could not be cast to {typeof(TValue).Name}.");
        }

        /// <summary>Typed read with fallback when missing or wrong type.</summary>
        public static TValue GetOrDefault<TName, TValue>(TName name, TValue defaultValue) where TName : notnull =>
            TryGet(name, out TValue value) ? value : defaultValue;

        /// <summary>True if a key of this name type exists (any value type).</summary>
        public static bool ValueExists<TName>(TName name) where TName : notnull =>
            Entries.ContainsKey(MakeKey(name));

        /// <summary>True if the key exists and its stored value type is <typeparamref name="TValue"/>.</summary>
        public static bool ValueIs<TName, TValue>(TName name) where TName : notnull
        {
            if (!Entries.TryGetValue(MakeKey(name), out var entry))
                return false;
            return entry.ValueType == typeof(TValue);
        }

        /// <summary>Gets the runtime value type for a name, if present.</summary>
        public static bool TryGetValueType<TName>(TName name, out Type type) where TName : notnull
        {
            if (Entries.TryGetValue(MakeKey(name), out var entry))
            {
                type = entry.ValueType;
                return true;
            }
            type = null!;
            return false;
        }

        /// <summary>Removes one entry. Returns true if it existed.</summary>
        public static bool Remove<TName>(TName name) where TName : notnull
        {
            var key = MakeKey(name);
            if (!Entries.Remove(key, out var entry))
                return false;

            Raise(new RegisterChange
            {
                Kind = RegisterChangeKind.Remove,
                NameType = typeof(TName),
                Name = name,
                ValueType = entry.ValueType,
                OldValue = entry.Value,
                NewValue = null
            });
            return true;
        }

        /// <summary>Removes all entries.</summary>
        public static void Clear()
        {
            if (Entries.Count == 0)
                return;

            Entries.Clear();
            Raise(new RegisterChange
            {
                Kind = RegisterChangeKind.Clear,
                NameType = null,
                Name = null,
                ValueType = null,
                OldValue = null,
                NewValue = null
            });
        }

        /// <summary>Removes all entries whose name type is <typeparamref name="TName"/>.</summary>
        public static void Clear<TName>() where TName : notnull
        {
            var nameType = typeof(TName);
            var toRemove = Entries.Keys.Where(k => k.NameType == nameType).ToList();
            if (toRemove.Count == 0)
                return;

            foreach (var key in toRemove)
                Entries.Remove(key);

            Raise(new RegisterChange
            {
                Kind = RegisterChangeKind.Clear,
                NameType = nameType,
                Name = null,
                ValueType = null,
                OldValue = null,
                NewValue = null
            });
        }

        /// <summary>
        /// Removes entries whose string name starts with <paramref name="prefix"/> (ordinal ignore-case).
        /// Empty/null prefix clears the entire register. Returns how many were removed.
        /// </summary>
        public static int ClearByNamePrefix(string? prefix)
        {
            if (string.IsNullOrEmpty(prefix))
            {
                int before = Count;
                Clear();
                return before;
            }

            var toRemove = GetKeys<string>()
                .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var name in toRemove)
                Remove(name);
            return toRemove.Count;
        }

        /// <summary>Flips a bool entry. Throws if missing or not a bool.</summary>
        public static bool Toggle<TName>(TName name) where TName : notnull
        {
            if (!TryGet(name, out bool current))
            {
                throw new InvalidOperationException(
                    $"Register.Toggle requires an existing bool entry for '{name}'.");
            }

            bool next = !current;
            Set(name, next);
            return next;
        }

        /// <summary>
        /// Adds <paramref name="delta"/> to an existing numeric entry (or treats missing as zero).
        /// Supports int, long, float, and double.
        /// </summary>
        public static TValue Add<TName, TValue>(TName name, TValue delta) where TName : notnull
        {
            TryGet(name, out TValue current);

            object result;
            if (typeof(TValue) == typeof(int))
            {
                int a = current is int i ? i : 0;
                int b = delta is int d ? d : 0;
                result = a + b;
            }
            else if (typeof(TValue) == typeof(long))
            {
                long a = current is long i ? i : 0L;
                long b = delta is long d ? d : 0L;
                result = a + b;
            }
            else if (typeof(TValue) == typeof(float))
            {
                float a = current is float i ? i : 0f;
                float b = delta is float d ? d : 0f;
                result = a + b;
            }
            else if (typeof(TValue) == typeof(double))
            {
                double a = current is double i ? i : 0d;
                double b = delta is double d ? d : 0d;
                result = a + b;
            }
            else
            {
                throw new InvalidOperationException(
                    $"Register.Add is not supported for value type {typeof(TValue).Name}.");
            }

            var typed = (TValue)result;
            Set(name, typed);
            return typed;
        }

        /// <summary>All names of type <typeparamref name="TName"/> currently stored.</summary>
        public static IReadOnlyList<TName> GetKeys<TName>() where TName : notnull
        {
            var nameType = typeof(TName);
            var list = new List<TName>();
            foreach (var key in Entries.Keys)
            {
                if (key.NameType == nameType)
                    list.Add((TName)key.Name);
            }
            return list;
        }

        /// <summary>Exports a portable snapshot of all entries.</summary>
        public static RegisterSnapshot Export()
        {
            var snapshot = new RegisterSnapshot();
            foreach (var (key, entry) in Entries)
            {
                snapshot.Entries.Add(new RegisterSnapshotEntry
                {
                    NameType = TypeName(key.NameType),
                    Name = key.Name,
                    ValueType = TypeName(entry.ValueType),
                    Value = entry.Value
                });
            }
            return snapshot;
        }

        /// <summary>
        /// Loads a snapshot. When <paramref name="merge"/> is false, clears first.
        /// When true, overwrites matching names and leaves others intact.
        /// </summary>
        public static void Import(RegisterSnapshot snapshot, bool merge = false)
        {
            ArgumentNullException.ThrowIfNull(snapshot);

            if (!merge)
                Clear();

            foreach (var item in snapshot.Entries)
            {
                var nameType = ResolveType(item.NameType)
                    ?? throw new InvalidOperationException($"Unknown name type '{item.NameType}'.");
                var valueType = ResolveType(item.ValueType)
                    ?? throw new InvalidOperationException($"Unknown value type '{item.ValueType}'.");

                if (item.Name == null)
                    throw new InvalidOperationException("Register snapshot entry has a null name.");

                object name = Coerce(item.Name, nameType);
                object? value = item.Value == null ? null : Coerce(item.Value, valueType);

                var key = new EntryKey(nameType, name);
                Entries.TryGetValue(key, out var existing);

                Entries[key] = new Entry
                {
                    ValueType = valueType,
                    Value = value
                };

                Raise(new RegisterChange
                {
                    Kind = RegisterChangeKind.Set,
                    NameType = nameType,
                    Name = name,
                    ValueType = valueType,
                    OldValue = existing?.Value,
                    NewValue = value
                });
            }
        }

        private static EntryKey MakeKey<TName>(TName name) where TName : notnull =>
            new(typeof(TName), name);

        private static void Raise(RegisterChange change) => Changed?.Invoke(change);

        private static string TypeName(Type type) =>
            type.AssemblyQualifiedName ?? type.FullName ?? type.Name;

        private static Type? ResolveType(string? typeName)
        {
            if (string.IsNullOrWhiteSpace(typeName))
                return null;

            var resolved = Type.GetType(typeName, throwOnError: false);
            if (resolved != null)
                return resolved;

            // Fallbacks for common short names / FullName without assembly.
            return typeName switch
            {
                "System.String" or "string" => typeof(string),
                "System.Boolean" or "bool" => typeof(bool),
                "System.Int32" or "int" => typeof(int),
                "System.Int64" or "long" => typeof(long),
                "System.Single" or "float" => typeof(float),
                "System.Double" or "double" => typeof(double),
                _ => AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => a.GetType(typeName, throwOnError: false, ignoreCase: false))
                    .FirstOrDefault(t => t != null)
            };
        }

        private static object Coerce(object value, Type targetType)
        {
            if (targetType.IsInstanceOfType(value))
                return value;

            if (value is System.Text.Json.JsonElement element)
                return CoerceJsonElement(element, targetType);

            try
            {
                if (targetType.IsEnum)
                {
                    if (value is string s)
                        return Enum.Parse(targetType, s, ignoreCase: true);
                    return Enum.ToObject(targetType, value);
                }

                return Convert.ChangeType(value, targetType);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Cannot coerce value of type {value.GetType().Name} to {targetType.Name}.", ex);
            }
        }

        private static object CoerceJsonElement(System.Text.Json.JsonElement element, Type targetType)
        {
            if (targetType == typeof(string))
                return element.ValueKind == System.Text.Json.JsonValueKind.String
                    ? element.GetString() ?? ""
                    : element.ToString();

            if (targetType == typeof(bool))
                return element.GetBoolean();

            if (targetType == typeof(int))
                return element.GetInt32();

            if (targetType == typeof(long))
                return element.GetInt64();

            if (targetType == typeof(float))
                return element.GetSingle();

            if (targetType == typeof(double))
                return element.GetDouble();

            if (targetType.IsEnum)
            {
                if (element.ValueKind == System.Text.Json.JsonValueKind.String)
                    return Enum.Parse(targetType, element.GetString()!, ignoreCase: true);
                return Enum.ToObject(targetType, element.GetInt64());
            }

            return System.Text.Json.JsonSerializer.Deserialize(element.GetRawText(), targetType)
                ?? throw new InvalidOperationException($"Failed to deserialize JsonElement as {targetType.Name}.");
        }
    }
}
