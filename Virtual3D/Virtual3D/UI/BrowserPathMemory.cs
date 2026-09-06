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
        private static readonly object Gate = new();
        private static Dictionary<string, string>? _paths;
        private static bool _dirty;

        private static string StorePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor", "browser_path_memory.json");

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
            if (string.IsNullOrWhiteSpace(memoryKey) || string.IsNullOrWhiteSpace(selectedPath))
                return;

            try
            {
                string full = Path.GetFullPath(selectedPath.Trim());
                if (Directory.Exists(full))
                {
                    Set(memoryKey, full);
                    return;
                }

                string? dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrWhiteSpace(dir))
                    Set(memoryKey, dir);
            }
            catch
            {
                // ignore bad paths
            }
        }

        /// <summary>Remember a selected folder path.</summary>
        public static void RememberFolderSelection(string? memoryKey, string? selectedPath)
        {
            if (string.IsNullOrWhiteSpace(memoryKey) || string.IsNullOrWhiteSpace(selectedPath))
                return;

            try
            {
                string full = Path.GetFullPath(selectedPath.Trim());
                if (Directory.Exists(full))
                    Set(memoryKey, full);
            }
            catch
            {
                // ignore bad paths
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
    }
}
