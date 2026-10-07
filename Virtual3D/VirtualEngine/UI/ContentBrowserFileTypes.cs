using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Scripting;

namespace Virtual3D.UI
{
    /// <summary>
    /// Implement in a project script. Instantiated after each successful Roslyn compile so the
    /// project can register Content Browser extensions (e.g. NegativePlus <c>.quest.json</c>).
    /// </summary>
    public interface IContentBrowserTypeProvider
    {
        void RegisterContentBrowserTypes();
    }

    /// <summary>One project-registered Content Browser file kind (compound extensions allowed).</summary>
    public sealed class ContentBrowserFileType
    {
        public ContentBrowserFileType(
            string extension,
            string category,
            string labelPlural,
            Func<Tex2D?>? iconFactory = null,
            Vector4? iconTint = null)
        {
            Extension = NormalizeExtension(extension);
            Category = string.IsNullOrWhiteSpace(category) ? Extension.TrimStart('.') : category.Trim();
            LabelPlural = string.IsNullOrWhiteSpace(labelPlural) ? Category + "s" : labelPlural.Trim();
            IconFactory = iconFactory;
            IconTint = iconTint;
        }

        /// <summary>Suffix including leading dot, e.g. <c>.quest.json</c>.</summary>
        public string Extension { get; }

        /// <summary>Stable category id used for icons / folder summaries (e.g. <c>quest</c>).</summary>
        public string Category { get; }

        /// <summary>Plural label for folder tooltips (e.g. <c>quests</c>).</summary>
        public string LabelPlural { get; }

        /// <summary>Optional 32px icon. When null, the browser falls back to a generic file glyph.</summary>
        public Func<Tex2D?>? IconFactory { get; }

        /// <summary>Optional tile tint when no thumbnail is present.</summary>
        public Vector4? IconTint { get; }

        public static string NormalizeExtension(string extension)
        {
            string e = (extension ?? "").Trim().ToLowerInvariant().Replace('\\', '/');
            if (string.IsNullOrEmpty(e))
                return "";
            if (!e.StartsWith('.'))
                e = "." + e;
            return e;
        }
    }

    /// <summary>
    /// Project-extensible Content Browser listing. Built-in types stay in the editor;
    /// games register extra kinds (compound extensions like <c>.quest.json</c>) via
    /// <see cref="IContentBrowserTypeProvider"/>.
    /// </summary>
    public static class ContentBrowserFileTypes
    {
        private static readonly object Gate = new();
        private static readonly List<ContentBrowserFileType> ProjectTypes = new();

        public static IReadOnlyList<ContentBrowserFileType> Registered => ProjectTypes;

        public static void ClearProjectTypes()
        {
            lock (Gate)
                ProjectTypes.Clear();
        }

        /// <summary>
        /// Register a project file type. Longest matching extension wins when several apply.
        /// </summary>
        public static void Register(
            string extension,
            string category,
            string labelPlural,
            Func<Tex2D?>? iconFactory = null,
            Vector4? iconTint = null)
        {
            var entry = new ContentBrowserFileType(extension, category, labelPlural, iconFactory, iconTint);
            if (string.IsNullOrEmpty(entry.Extension))
                return;

            lock (Gate)
            {
                ProjectTypes.RemoveAll(t =>
                    string.Equals(t.Extension, entry.Extension, StringComparison.OrdinalIgnoreCase));
                ProjectTypes.Add(entry);
            }

            EngineDiagnostics.Print(
                $"[ContentBrowserFileTypes] Registered '{entry.Extension}' → category '{entry.Category}'");
        }

        /// <summary>
        /// Clear and re-run every <see cref="IContentBrowserTypeProvider"/> in the compiled script assembly.
        /// </summary>
        public static void ReloadFromScriptAssembly(Assembly? assembly = null)
        {
            ClearProjectTypes();
            assembly ??= ScriptManager.Instance.CurrentAssembly;
            if (assembly == null)
                return;

            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t != null).Cast<Type>().ToArray();
            }
            catch (Exception ex)
            {
                EngineDiagnostics.PrintWarning($"[ContentBrowserFileTypes] Assembly scan failed: {ex.Message}");
                return;
            }

            foreach (var type in types)
            {
                if (type == null || type.IsAbstract || type.IsInterface)
                    continue;
                if (!typeof(IContentBrowserTypeProvider).IsAssignableFrom(type))
                    continue;

                try
                {
                    var provider = (IContentBrowserTypeProvider)Activator.CreateInstance(type)!;
                    provider.RegisterContentBrowserTypes();
                }
                catch (Exception ex)
                {
                    EngineDiagnostics.PrintError(
                        $"[ContentBrowserFileTypes] Provider '{type.Name}' failed: {ex.Message}");
                }
            }
        }

        public static ContentBrowserFileType? MatchPath(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return null;

            string name = Path.GetFileName(filePath);
            return MatchFileName(name);
        }

        public static ContentBrowserFileType? MatchExtension(string? extensionOrSuffix)
        {
            if (string.IsNullOrWhiteSpace(extensionOrSuffix))
                return null;

            string e = ContentBrowserFileType.NormalizeExtension(extensionOrSuffix);
            lock (Gate)
            {
                return ProjectTypes
                    .Where(t => string.Equals(t.Extension, e, StringComparison.OrdinalIgnoreCase)
                                || e.EndsWith(t.Extension, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(t => t.Extension.Length)
                    .FirstOrDefault();
            }
        }

        public static ContentBrowserFileType? MatchFileName(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return null;

            string lower = fileName.ToLowerInvariant();
            lock (Gate)
            {
                return ProjectTypes
                    .Where(t => lower.EndsWith(t.Extension, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(t => t.Extension.Length)
                    .FirstOrDefault();
            }
        }

        public static bool IsListed(string? filePath) => MatchPath(filePath) != null;

        public static ContentBrowserFileType? FindByCategory(string? category)
        {
            if (string.IsNullOrWhiteSpace(category))
                return null;

            lock (Gate)
            {
                return ProjectTypes.FirstOrDefault(t =>
                    string.Equals(t.Category, category, StringComparison.OrdinalIgnoreCase));
            }
        }
    }
}
