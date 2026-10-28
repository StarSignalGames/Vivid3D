using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Virtual3D.AI
{
    public sealed class GameSubStateInfo
    {
        public Type Type { get; init; } = null!;
        public string TypeName { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public string Category { get; init; } = "General";
        public string Description { get; init; } = "";
    }

    public static class GameSubStateRegistry
    {
        private static readonly List<GameSubStateInfo> _entries = new();
        private static bool _initialized;

        public static IReadOnlyList<GameSubStateInfo> All
        {
            get
            {
                EnsureInitialized();
                return _entries;
            }
        }

        public static void Invalidate()
        {
            _initialized = false;
            _entries.Clear();
        }

        public static void EnsureInitialized()
        {
            if (_initialized) return;
            _initialized = true;
            _entries.Clear();

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray()!; }
                catch { continue; }

                foreach (var type in types)
                {
                    if (type == null || type.IsAbstract || !typeof(GameSubState).IsAssignableFrom(type))
                        continue;

                    var attr = type.GetCustomAttribute<GameSubStateAttribute>();
                    _entries.Add(new GameSubStateInfo
                    {
                        Type = type,
                        TypeName = type.FullName ?? type.Name,
                        DisplayName = attr?.DisplayName ?? type.Name,
                        Category = attr?.Category ?? "General",
                        Description = attr?.Description ?? ""
                    });
                }
            }

            _entries.Sort((a, b) =>
            {
                int c = string.Compare(a.Category, b.Category, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });
        }

        public static GameSubStateInfo? FindByTypeName(string? typeName)
        {
            if (string.IsNullOrWhiteSpace(typeName)) return null;
            EnsureInitialized();
            for (int i = 0; i < _entries.Count; i++)
            {
                if (string.Equals(_entries[i].TypeName, typeName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(_entries[i].Type.Name, typeName, StringComparison.OrdinalIgnoreCase))
                    return _entries[i];
            }
            return null;
        }

        public static GameSubState? Create(string? typeName)
        {
            var info = FindByTypeName(typeName);
            if (info == null) return null;
            try
            {
                return Activator.CreateInstance(info.Type) as GameSubState;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GameSubStateRegistry] Create '{typeName}': {ex.Message}");
                return null;
            }
        }
    }
}
