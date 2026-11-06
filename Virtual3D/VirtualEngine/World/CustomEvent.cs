using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Virtual3D.Scripting;

namespace Virtual3D.World
{
    /// <summary>
    /// Project-script base for custom event actions. Inherit this in the current project,
    /// expose public settable properties for the Event Editor, and override <see cref="Execute"/>.
    /// </summary>
    public abstract class CustomEvent
    {
        /// <summary>
        /// When true, the event runner blocks until <see cref="Complete"/> returns true.
        /// Shown in the Event Editor for every custom event.
        /// </summary>
        [Category("Playback")]
        [DisplayName("Wait Until Complete")]
        [Description("If true, the action sequence waits until Complete returns true before moving on.")]
        public bool WaitUntilComplete { get; set; } = true;

        /// <summary>
        /// Invoked when the action runs. Override to start work; poll progress via <see cref="Update"/>
        /// and report readiness with <see cref="Complete"/>.
        /// </summary>
        public virtual void Execute(CustomEventContext context) { }

        public virtual void Update(float dt, CustomEventContext context) { }

        /// <summary>True when this custom event has finished and the runner may continue (if waiting).</summary>
        [Browsable(false)]
        public virtual bool Complete => true;

        public static IReadOnlyList<Type> GetProjectTypes()
        {
            var results = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);

            void Consider(Type? t)
            {
                if (t == null || t.IsAbstract || t.IsInterface) return;
                if (t == typeof(CustomEvent)) return;
                if (!IsCustomEventSubclass(t)) return;
                results[t.Name] = t;
            }

            // Only the Roslyn script assembly — never the cosmetic VS project DLL.
            var asm = ScriptManager.Instance.CurrentAssembly;
            if (asm == null)
                return Array.Empty<Type>();

            try
            {
                foreach (var t in asm.GetTypes())
                    Consider(t);
            }
            catch (ReflectionTypeLoadException ex)
            {
                foreach (var t in ex.Types)
                    Consider(t);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CustomEvent] Failed scanning script assembly: {ex.Message}");
            }

            return results.Values
                .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Class names discovered from project .cs sources that inherit <c>CustomEvent</c>.
        /// Used by the Event Editor so newly added files still appear even if a compile is stale.
        /// </summary>
        public static IReadOnlyList<string> GetProjectTypeNamesFromSources()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? dir = ScriptManager.Instance.ScriptsDirectory;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                return Array.Empty<string>();

            // class Foo : CustomEvent  OR  class Foo : CustomEvent, ISomething
            var regex = new System.Text.RegularExpressions.Regex(
                @"\bclass\s+(\w+)\s*:\s*CustomEvent\b",
                System.Text.RegularExpressions.RegexOptions.Multiline);

            foreach (string file in Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                if (!ScriptManager.ShouldCompileGameScript(file))
                    continue;

                string text;
                try { text = File.ReadAllText(file); }
                catch { continue; }

                foreach (System.Text.RegularExpressions.Match match in regex.Matches(text))
                {
                    if (match.Success)
                        names.Add(match.Groups[1].Value);
                }
            }

            // Resonance: class Foo < C[CustomEvent]  or  class Foo < CustomEvent
            var rlRegex = new System.Text.RegularExpressions.Regex(
                @"\bclass\s+(\w+)\s*<\s*(?:C\[)?CustomEvent\]?",
                System.Text.RegularExpressions.RegexOptions.Multiline);
            foreach (string file in Directory.GetFiles(dir, "*.rl", SearchOption.AllDirectories))
            {
                string text;
                try { text = File.ReadAllText(file); }
                catch { continue; }
                foreach (System.Text.RegularExpressions.Match match in rlRegex.Matches(text))
                {
                    if (match.Success)
                        names.Add(match.Groups[1].Value);
                }
            }

            return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Merged display names: compiled types plus source-discovered names.</summary>
        public static IReadOnlyList<string> GetProjectTypeNames()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in GetProjectTypes())
                names.Add(t.Name);
            foreach (var n in GetProjectTypeNamesFromSources())
                names.Add(n);
            return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static bool IsCustomEventSubclass(Type type)
        {
            if (typeof(CustomEvent).IsAssignableFrom(type))
                return true;

            // Fallback for rare type-identity mismatches across loaded VirtualEngine copies.
            for (Type? cur = type.BaseType; cur != null; cur = cur.BaseType)
            {
                if (cur.Name == nameof(CustomEvent) &&
                    string.Equals(cur.Namespace, typeof(CustomEvent).Namespace, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        public static CustomEvent? CreateInstance(string? className)
        {
            if (string.IsNullOrWhiteSpace(className)) return null;

            try
            {
                var session = VirtualEngine.Resonance.ResonanceSession.Current;
                if (session.TryFindScriptForClass(className, out var rlPath, out _) &&
                    session.IsRlClassOfKind(className, "CustomEvent"))
                {
                    return new RlCustomEvent(rlPath, className);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CustomEvent] RL resolve failed for '{className}': {ex.Message}");
            }

            Type? type = ScriptManager.Instance.GetScriptType(className);
            if (type == null)
                type = GetProjectTypes().FirstOrDefault(t =>
                    string.Equals(t.Name, className, StringComparison.OrdinalIgnoreCase));

            if (type == null || type.IsAbstract || !IsCustomEventSubclass(type))
                return null;

            try
            {
                return Activator.CreateInstance(type) as CustomEvent;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CustomEvent] Failed to create '{className}': {ex.Message}");
                return null;
            }
        }

        public static Dictionary<string, object> CaptureProperties(CustomEvent instance)
        {
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var prop in GetEditableProperties(instance.GetType()))
            {
                object? val = prop.GetValue(instance);
                if (val != null) dict[prop.Name] = val;
            }
            return dict;
        }

        public static void ApplyProperties(CustomEvent instance, Dictionary<string, object>? properties)
        {
            if (properties == null || properties.Count == 0) return;

            foreach (var kvp in properties)
            {
                var prop = instance.GetType().GetProperty(kvp.Key, BindingFlags.Public | BindingFlags.Instance);
                if (prop == null || !prop.CanWrite || prop.GetIndexParameters().Length > 0) continue;

                object? val = kvp.Value;
                if (val is JsonElement je)
                    val = GameMap.DeserializeJsonValue(je, prop.PropertyType);

                if (val == null) continue;

                try
                {
                    if (prop.PropertyType.IsEnum && val is string s)
                        prop.SetValue(instance, Enum.Parse(prop.PropertyType, s));
                    else if (prop.PropertyType.IsInstanceOfType(val))
                        prop.SetValue(instance, val);
                    else
                        prop.SetValue(instance, Convert.ChangeType(val, Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType));
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[CustomEvent] Failed to apply '{prop.Name}': {ex.Message}");
                }
            }
        }

        public static IEnumerable<PropertyInfo> GetEditableProperties(Type type)
        {
            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!prop.CanRead || !prop.CanWrite) continue;
                if (prop.GetIndexParameters().Length > 0) continue;

                var browsable = prop.GetCustomAttribute<BrowsableAttribute>();
                if (browsable != null && !browsable.Browsable) continue;

                yield return prop;
            }
        }
    }

    public class CustomEventContext
    {
        public GameMap? Map { get; init; }
        public GameGraph? Graph { get; init; }
        public GameAction Action { get; init; } = null!;
    }
}
