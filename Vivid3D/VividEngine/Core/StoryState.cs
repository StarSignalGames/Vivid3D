using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vivid3D.Core
{
    /// <summary>
    /// The game's persistent story facts: a thread-safe key/value store that is NOT touched by scene changes (unlike
    /// <see cref="Register"/>, which every scene start clears). Missions, landing contexts, conditions and scripts read and
    /// write it; it survives landings, scene swaps and re-plays, and is only emptied by <see cref="Clear"/> (a new game, or
    /// the project changing). It can be saved and loaded as JSON text (<see cref="ExportJson"/> / <see cref="ImportJson"/>).
    ///
    /// Values are bool, number (double) or string. Keys are free text, case-insensitive, by convention dotted:
    /// "mission.helpscout.state", "site.badlands.visits", "kill.hero.Arkos".
    /// </summary>
    public static class StoryState
    {
        private static readonly object Gate = new();
        private static readonly Dictionary<string, object> Values = new(StringComparer.OrdinalIgnoreCase);
        private static long _version;

        /// <summary>Raised (on the calling thread, outside the lock) after any change. Argument: the key ("" = cleared / imported).</summary>
        public static event Action<string>? Changed;

        /// <summary>Goes up by one on every change: poll it to find out cheaply whether anything changed.</summary>
        public static long Version { get { lock (Gate) return _version; } }

        public static void Clear()
        {
            lock (Gate) { Values.Clear(); _version++; }
            Changed?.Invoke("");
        }

        public static bool Has(string key)
        {
            lock (Gate) return Values.ContainsKey(key ?? "");
        }

        public static void SetBool(string key, bool value) => Put(key, value);
        public static void SetNumber(string key, double value) => Put(key, value);
        public static void SetString(string key, string value) => Put(key, value ?? "");

        public static bool GetBool(string key, bool fallback = false)
        {
            lock (Gate)
            {
                if (!Values.TryGetValue(key ?? "", out object? v)) return fallback;
                return v switch { bool b => b, double d => d != 0, string s => s.Equals("true", StringComparison.OrdinalIgnoreCase), _ => fallback };
            }
        }

        public static double GetNumber(string key, double fallback = 0)
        {
            lock (Gate)
            {
                if (!Values.TryGetValue(key ?? "", out object? v)) return fallback;
                return v switch
                {
                    double d => d,
                    bool b => b ? 1 : 0,
                    string s when double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double p) => p,
                    _ => fallback
                };
            }
        }

        public static string GetString(string key, string fallback = "")
        {
            lock (Gate)
            {
                if (!Values.TryGetValue(key ?? "", out object? v)) return fallback;
                return v switch
                {
                    string s => s,
                    bool b => b ? "true" : "false",
                    double d => d.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    _ => fallback
                };
            }
        }

        /// <summary>Add to a number (a counter); returns the new value.</summary>
        public static double Add(string key, double amount)
        {
            double result;
            lock (Gate)
            {
                double cur = 0;
                if (Values.TryGetValue(key ?? "", out object? v) && v is double d) cur = d;
                result = cur + amount;
                Values[key ?? ""] = result;
                _version++;
            }
            Changed?.Invoke(key ?? "");
            return result;
        }

        public static void Remove(string key)
        {
            bool removed;
            lock (Gate) { removed = Values.Remove(key ?? ""); if (removed) _version++; }
            if (removed) Changed?.Invoke(key ?? "");
        }

        /// <summary>Keys that start with <paramref name="prefix"/> (sorted), e.g. all of a mission's.</summary>
        public static List<string> Keys(string prefix = "")
        {
            var list = new List<string>();
            lock (Gate)
                foreach (string k in Values.Keys)
                    if (k.StartsWith(prefix ?? "", StringComparison.OrdinalIgnoreCase))
                        list.Add(k);
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        private static void Put(string key, object value)
        {
            key ??= "";
            lock (Gate)
            {
                if (Values.TryGetValue(key, out object? old) && old.Equals(value)) return;
                Values[key] = value;
                _version++;
            }
            Changed?.Invoke(key);
        }

        // ------------------------------------------------------------------ save / load

        public static string ExportJson()
        {
            var obj = new JsonObject();
            lock (Gate)
                foreach (var kv in Values)
                    obj[kv.Key] = kv.Value switch { bool b => JsonValue.Create(b), double d => JsonValue.Create(d), string s => JsonValue.Create(s), _ => null };
            return obj.ToJsonString();
        }

        /// <summary>Replace the store with saved JSON text (see <see cref="ExportJson"/>). False when the text is not valid.</summary>
        public static bool ImportJson(string json)
        {
            try
            {
                if (JsonNode.Parse(json) is not JsonObject obj) return false;
                lock (Gate)
                {
                    Values.Clear();
                    foreach (var kv in obj)
                    {
                        if (kv.Value is not JsonValue jv) continue;
                        if (jv.TryGetValue(out bool b)) Values[kv.Key] = b;
                        else if (jv.TryGetValue(out double d)) Values[kv.Key] = d;
                        else if (jv.TryGetValue(out string? s)) Values[kv.Key] = s ?? "";
                    }
                    _version++;
                }
                Changed?.Invoke("");
                return true;
            }
            catch (JsonException) { return false; }
        }
    }
}
