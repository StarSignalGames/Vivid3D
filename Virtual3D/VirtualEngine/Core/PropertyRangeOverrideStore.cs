using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Virtual3D.Core
{
    public class PropertyRangeOverrideEntry
    {
        public float Min { get; set; }
        public float Max { get; set; }
    }

    public class PropertyRangeOverrideFile
    {
        public Dictionary<string, PropertyRangeOverrideEntry> Overrides { get; set; } = new();
    }

    /// <summary>
    /// Persists per-property slider range overrides to the editor bin folder.
    /// </summary>
    public static class PropertyRangeOverrideStore
    {
        private static readonly Dictionary<string, PropertyRangeOverrideEntry> _overrides = new();
        private static bool _loaded;

        private static string FilePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "property_range_overrides.json");

        public static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            _overrides.Clear();

            try
            {
                if (!File.Exists(FilePath))
                    return;

                string json = File.ReadAllText(FilePath);
                var file = JsonSerializer.Deserialize<PropertyRangeOverrideFile>(json);
                if (file?.Overrides == null)
                    return;

                foreach (var pair in file.Overrides)
                {
                    if (pair.Value == null)
                        continue;
                    if (pair.Value.Max <= pair.Value.Min)
                        continue;
                    _overrides[pair.Key] = pair.Value;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PropertyRangeOverrideStore] Failed to load overrides: {ex.Message}");
            }
        }

        public static void Save()
        {
            try
            {
                var file = new PropertyRangeOverrideFile
                {
                    Overrides = new Dictionary<string, PropertyRangeOverrideEntry>(_overrides)
                };
                string json = JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(FilePath, json);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PropertyRangeOverrideStore] Failed to save overrides: {ex.Message}");
            }
        }

        public static bool TryGetOverride(string key, out float min, out float max)
        {
            Load();
            if (_overrides.TryGetValue(key, out var entry))
            {
                min = entry.Min;
                max = entry.Max;
                return true;
            }

            min = 0;
            max = 0;
            return false;
        }

        public static void SetOverride(string key, float min, float max)
        {
            Load();
            if (max <= min)
                throw new ArgumentException("Range max must be greater than min.");

            _overrides[key] = new PropertyRangeOverrideEntry { Min = min, Max = max };
            Save();
        }

        public static void ClearOverride(string key)
        {
            Load();
            if (!_overrides.Remove(key))
                return;

            Save();
        }

        public static bool HasOverride(string key)
        {
            Load();
            return _overrides.ContainsKey(key);
        }
    }
}
