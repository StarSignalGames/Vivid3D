using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Remembers the last confirmed path per unique file/folder browser use
    /// (<see cref="FileBrowserOptions.MemoryKey"/> / <see cref="FolderBrowserOptions.MemoryKey"/>).
    /// Persists under the editor install so choices survive restarts.
    /// </summary>
    public static class BrowserPathMemory
    {
        public const int MaxRecentFolders = 4;

        private static readonly object Gate = new();
        private static Dictionary<string, string>? _paths;
        private static List<string>? _recentFolders;
        private static bool _dirty;
        private static bool _recentDirty;

        private static string StorePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor", "browser_path_memory.json");

        private static string RecentStorePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor", "browser_recent_folders.json");

        /// <summary>Last remembered directory (file browsers) or folder path (folder browsers).</summary>
        public static string? Get(string? memoryKey)
        {
            if (string.IsNullOrWhiteSpace(memoryKey))
                return null;

            EnsureLoaded();
            lock (Gate)
            {
                return _paths != null && _paths.TryGetValue(memoryKey, out string? path)
                    ? path
                    : null;
            }
        }

        /// <summary>Store a directory or folder path for the given key and flush to disk.</summary>
        public static void Set(string? memoryKey, string? path)
        {
            if (string.IsNullOrWhiteSpace(memoryKey) || string.IsNullOrWhiteSpace(path))
                return;

            string full;
            try
            {
                full = Path.GetFullPath(path.Trim());
            }
            catch
            {
                return;
            }

            EnsureLoaded();
            lock (Gate)
            {
                _paths ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (_paths.TryGetValue(memoryKey, out string? existing)
                    && string.Equals(existing, full, StringComparison.OrdinalIgnoreCase))
                    return;

                _paths[memoryKey] = full;
                _dirty = true;
                FlushUnlocked();
            }
        }

        /// <summary>
        /// Prefer a remembered, existing directory for <paramref name="memoryKey"/>;
        /// otherwise return <paramref name="fallback"/>.
        /// When <paramref name="clampToProjectRoot"/> is true and a project is open,
        /// remembered paths outside that project are discarded.
        /// </summary>
        public static string? ResolveDirectory(string? memoryKey, string? fallback, bool clampToProjectRoot = true)
        {
            string? remembered = Get(memoryKey);
            if (!string.IsNullOrWhiteSpace(remembered))
            {
                try
                {
                    string? candidate = null;
                    if (Directory.Exists(remembered))
                        candidate = Path.GetFullPath(remembered);
                    else if (File.Exists(remembered))
                    {
                        string? dir = Path.GetDirectoryName(remembered);
                        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                            candidate = Path.GetFullPath(dir);
                    }

                    if (!string.IsNullOrWhiteSpace(candidate))
                    {
                        if (!clampToProjectRoot
                            || Virtual3D.Core.ResourceManager.IsUnderCurrentProject(candidate))
                            return candidate;
                    }
                }
                catch
                {
                    // fall through to fallback
                }
            }

            if (!string.IsNullOrWhiteSpace(fallback))
            {
                try
                {
                    string fullFallback = Path.GetFullPath(fallback);
                    if (Directory.Exists(fullFallback))
                    {
                        if (!clampToProjectRoot
                            || Virtual3D.Core.ResourceManager.IsUnderCurrentProject(fullFallback))
                            return fullFallback;
                    }
                    else if (File.Exists(fullFallback))
                    {
                        string? dir = Path.GetDirectoryName(fullFallback);
                        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)
                            && (!clampToProjectRoot || Virtual3D.Core.ResourceManager.IsUnderCurrentProject(dir)))
                            return Path.GetFullPath(dir);
                    }
                }
                catch
                {
                    // fall through to project root
                }
            }

            if (clampToProjectRoot
                && !string.IsNullOrEmpty(Virtual3D.Core.ProjectInfo.CurrentProjectPath)
                && Directory.Exists(Virtual3D.Core.ProjectInfo.CurrentProjectPath))
                return Path.GetFullPath(Virtual3D.Core.ProjectInfo.CurrentProjectPath);

            return fallback;
        }

        /// <summary>Remember the folder containing a selected file (or the file's path if it is a directory).</summary>
        public static void RememberFileSelection(string? memoryKey, string? selectedPath)
        {
            if (string.IsNullOrWhiteSpace(selectedPath))
                return;

            try
            {
                string full = Path.GetFullPath(selectedPath.Trim());
                if (Directory.Exists(full))
                {
                    if (!string.IsNullOrWhiteSpace(memoryKey))
                        Set(memoryKey, full);
                    PushRecentFolder(full);
                    return;
                }

                string? dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    if (!string.IsNullOrWhiteSpace(memoryKey))
                        Set(memoryKey, dir);
                    PushRecentFolder(dir);
                }
            }
            catch
            {
                // ignore bad paths
            }
        }

        /// <summary>Remember a selected folder path.</summary>
        public static void RememberFolderSelection(string? memoryKey, string? selectedPath)
        {
            if (string.IsNullOrWhiteSpace(selectedPath))
                return;

            try
            {
                string full = Path.GetFullPath(selectedPath.Trim());
                if (!Directory.Exists(full))
                    return;

                if (!string.IsNullOrWhiteSpace(memoryKey))
                    Set(memoryKey, full);
                PushRecentFolder(full);
            }
            catch
            {
                // ignore bad paths
            }
        }

        /// <summary>Most recently chosen folders (newest first), up to <see cref="MaxRecentFolders"/>.</summary>
        public static IReadOnlyList<string> GetRecentFolders(int max = MaxRecentFolders)
        {
            EnsureRecentLoaded();
            lock (Gate)
            {
                if (_recentFolders == null || _recentFolders.Count == 0)
                    return Array.Empty<string>();

                int take = Math.Clamp(max, 0, _recentFolders.Count);
                if (take == 0)
                    return Array.Empty<string>();

                var result = new string[take];
                for (int i = 0; i < take; i++)
                    result[i] = _recentFolders[i];
                return result;
            }
        }

        /// <summary>Push a folder to the front of the recent list (deduped, capped).</summary>
        public static void PushRecentFolder(string? folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
                return;

            string full;
            try
            {
                full = Path.GetFullPath(folderPath.Trim());
                if (!Directory.Exists(full))
                    return;
            }
            catch
            {
                return;
            }

            EnsureRecentLoaded();
            lock (Gate)
            {
                _recentFolders ??= new List<string>();
                _recentFolders.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
                _recentFolders.Insert(0, full);
                while (_recentFolders.Count > MaxRecentFolders)
                    _recentFolders.RemoveAt(_recentFolders.Count - 1);
                _recentDirty = true;
                FlushRecentUnlocked();
            }
        }

        public static bool RemoveRecentFolder(string? folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
                return false;

            string full;
            try
            {
                full = Path.GetFullPath(folderPath.Trim());
            }
            catch
            {
                return false;
            }

            EnsureRecentLoaded();
            lock (Gate)
            {
                if (_recentFolders == null)
                    return false;

                int removed = _recentFolders.RemoveAll(p =>
                    string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
                if (removed == 0)
                    return false;

                _recentDirty = true;
                FlushRecentUnlocked();
                return true;
            }
        }

        private static void EnsureLoaded()
        {
            lock (Gate)
            {
                if (_paths != null)
                    return;

                _paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    string store = StorePath;
                    if (!File.Exists(store))
                        return;

                    string json = File.ReadAllText(store);
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                    if (loaded == null)
                        return;

                    foreach (var kv in loaded)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                            _paths[kv.Key] = kv.Value;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[BrowserPathMemory] Load failed: {ex.Message}");
                }
            }
        }

        private static void FlushUnlocked()
        {
            if (!_dirty || _paths == null)
                return;

            try
            {
                string store = StorePath;
                string? dir = Path.GetDirectoryName(store);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                string json = JsonSerializer.Serialize(_paths, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(store, json);
                _dirty = false;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BrowserPathMemory] Save failed: {ex.Message}");
            }
        }

        private static void EnsureRecentLoaded()
        {
            lock (Gate)
            {
                if (_recentFolders != null)
                    return;

                _recentFolders = new List<string>();
                try
                {
                    string store = RecentStorePath;
                    if (!File.Exists(store))
                        return;

                    string json = File.ReadAllText(store);
                    var loaded = JsonSerializer.Deserialize<List<string>>(json);
                    if (loaded == null)
                        return;

                    foreach (string path in loaded)
                    {
                        try
                        {
                            string full = Path.GetFullPath(path.Trim());
                            if (!Directory.Exists(full))
                                continue;
                            if (!_recentFolders.Exists(p =>
                                    string.Equals(p, full, StringComparison.OrdinalIgnoreCase)))
                                _recentFolders.Add(full);
                            if (_recentFolders.Count >= MaxRecentFolders)
                                break;
                        }
                        catch
                        {
                            // skip bad entry
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[BrowserPathMemory] Recent load failed: {ex.Message}");
                }
            }
        }

        private static void FlushRecentUnlocked()
        {
            if (!_recentDirty || _recentFolders == null)
                return;

            try
            {
                string store = RecentStorePath;
                string? dir = Path.GetDirectoryName(store);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                File.WriteAllText(
                    store,
                    JsonSerializer.Serialize(_recentFolders, new JsonSerializerOptions { WriteIndented = true }));
                _recentDirty = false;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BrowserPathMemory] Recent save failed: {ex.Message}");
            }
        }
    }
}
