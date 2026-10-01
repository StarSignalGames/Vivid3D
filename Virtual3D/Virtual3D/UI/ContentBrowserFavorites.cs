using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Virtual3D.Core;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Per-project Content Browser folder favorites. Stored as relative paths under the
    /// project root so the list survives moves; file lives in the editor writable overlay.
    /// </summary>
    public static class ContentBrowserFavorites
    {
        private static readonly object Gate = new();
        private static Dictionary<string, List<string>>? _byProject;
        private static bool _dirty;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        private static string StorePath =>
            VirtualInstall.ResolveWritableFilePath(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor", "content_browser_favorites.json"));

        /// <summary>Relative folder paths for <paramref name="projectRoot"/> (may be empty).</summary>
        public static IReadOnlyList<string> GetRelativeFolders(string? projectRoot)
        {
            string key = NormalizeProjectKey(projectRoot);
            if (string.IsNullOrEmpty(key))
                return Array.Empty<string>();

            EnsureLoaded();
            lock (Gate)
            {
                if (_byProject != null && _byProject.TryGetValue(key, out var list) && list.Count > 0)
                    return list.ToArray();
                return Array.Empty<string>();
            }
        }

        public static bool Contains(string? projectRoot, string? absoluteFolderPath)
        {
            string? rel = ToRelative(projectRoot, absoluteFolderPath);
            if (rel == null)
                return false;

            string key = NormalizeProjectKey(projectRoot);
            EnsureLoaded();
            lock (Gate)
            {
                return _byProject != null
                    && _byProject.TryGetValue(key, out var list)
                    && list.Exists(p => string.Equals(p, rel, StringComparison.OrdinalIgnoreCase));
            }
        }

        /// <summary>Adds a folder favorite. Returns false if invalid or already present.</summary>
        public static bool Add(string? projectRoot, string? absoluteFolderPath)
        {
            string? rel = ToRelative(projectRoot, absoluteFolderPath);
            if (rel == null)
                return false;

            string key = NormalizeProjectKey(projectRoot);
            EnsureLoaded();
            lock (Gate)
            {
                _byProject ??= new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                if (!_byProject.TryGetValue(key, out var list))
                {
                    list = new List<string>();
                    _byProject[key] = list;
                }

                if (list.Exists(p => string.Equals(p, rel, StringComparison.OrdinalIgnoreCase)))
                    return false;

                list.Add(rel);
                _dirty = true;
                FlushUnlocked();
                return true;
            }
        }

        /// <summary>Removes a folder favorite by absolute or relative path.</summary>
        public static bool Remove(string? projectRoot, string? absoluteOrRelativeFolderPath)
        {
            string key = NormalizeProjectKey(projectRoot);
            if (string.IsNullOrEmpty(key) || string.IsNullOrWhiteSpace(absoluteOrRelativeFolderPath))
                return false;

            string? rel = ToRelative(projectRoot, absoluteOrRelativeFolderPath)
                ?? NormalizeRelative(absoluteOrRelativeFolderPath);
            if (string.IsNullOrEmpty(rel))
                return false;

            EnsureLoaded();
            lock (Gate)
            {
                if (_byProject == null || !_byProject.TryGetValue(key, out var list))
                    return false;

                int removed = list.RemoveAll(p => string.Equals(p, rel, StringComparison.OrdinalIgnoreCase));
                if (removed == 0)
                    return false;

                if (list.Count == 0)
                    _byProject.Remove(key);

                _dirty = true;
                FlushUnlocked();
                return true;
            }
        }

        public static string? ToAbsolute(string? projectRoot, string? relativeFolder)
        {
            string root = NormalizeProjectKey(projectRoot);
            string? rel = NormalizeRelative(relativeFolder);
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(rel))
                return null;

            try
            {
                string combined = Path.GetFullPath(Path.Combine(root, rel));
                string rootFull = Path.GetFullPath(root);
                if (!combined.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                    return null;
                return combined;
            }
            catch
            {
                return null;
            }
        }

        public static string? ToRelative(string? projectRoot, string? absoluteFolderPath)
        {
            string root = NormalizeProjectKey(projectRoot);
            if (string.IsNullOrEmpty(root) || string.IsNullOrWhiteSpace(absoluteFolderPath))
                return null;

            try
            {
                string full = Path.GetFullPath(absoluteFolderPath.Trim());
                if (!Directory.Exists(full))
                    return null;

                string rootFull = Path.GetFullPath(root);
                if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                    return null;

                if (string.Equals(full, rootFull, StringComparison.OrdinalIgnoreCase))
                    return ".";

                string rel = Path.GetRelativePath(rootFull, full);
                return NormalizeRelative(rel);
            }
            catch
            {
                return null;
            }
        }

        private static string NormalizeProjectKey(string? projectRoot)
        {
            if (string.IsNullOrWhiteSpace(projectRoot))
                return "";
            try
            {
                return Path.GetFullPath(projectRoot.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return "";
            }
        }

        private static string? NormalizeRelative(string? relative)
        {
            if (string.IsNullOrWhiteSpace(relative))
                return null;
            string r = relative.Trim().Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            while (r.StartsWith("." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                r = r.Substring(2);
            return string.IsNullOrEmpty(r) ? "." : r;
        }

        private static void EnsureLoaded()
        {
            lock (Gate)
            {
                if (_byProject != null)
                    return;

                _byProject = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    string store = StorePath;
                    if (!File.Exists(store))
                        return;

                    string json = File.ReadAllText(store);
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(json);
                    if (loaded == null)
                        return;

                    foreach (var kv in loaded)
                    {
                        if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null)
                            continue;
                        var cleaned = new List<string>();
                        foreach (string entry in kv.Value)
                        {
                            string? rel = NormalizeRelative(entry);
                            if (rel != null
                                && !cleaned.Exists(p => string.Equals(p, rel, StringComparison.OrdinalIgnoreCase)))
                                cleaned.Add(rel);
                        }
                        if (cleaned.Count > 0)
                            _byProject[NormalizeProjectKey(kv.Key)] = cleaned;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ContentBrowserFavorites] Load failed: {ex.Message}");
                }
            }
        }

        private static void FlushUnlocked()
        {
            if (!_dirty || _byProject == null)
                return;

            try
            {
                string store = StorePath;
                string? dir = Path.GetDirectoryName(store);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                string json = JsonSerializer.Serialize(_byProject, JsonOptions);
                File.WriteAllText(store, json);
                _dirty = false;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ContentBrowserFavorites] Save failed: {ex.Message}");
            }
        }
    }
}
