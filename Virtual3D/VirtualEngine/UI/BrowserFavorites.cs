using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Global folder favorites for the engine file/folder requestors.
    /// Absolute paths, persisted under the editor install.
    /// </summary>
    public static class BrowserFavorites
    {
        private static readonly object Gate = new();
        private static List<string>? _folders;
        private static bool _dirty;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        private static string StorePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor", "browser_favorites.json");

        public static IReadOnlyList<string> GetFolders()
        {
            EnsureLoaded();
            lock (Gate)
            {
                if (_folders == null || _folders.Count == 0)
                    return Array.Empty<string>();
                return _folders.ToArray();
            }
        }

        public static bool Contains(string? absoluteFolderPath)
        {
            string? full = NormalizeExistingFolder(absoluteFolderPath);
            if (full == null)
                return false;

            EnsureLoaded();
            lock (Gate)
            {
                return _folders != null
                    && _folders.Exists(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
            }
        }

        public static bool Add(string? absoluteFolderPath)
        {
            string? full = NormalizeExistingFolder(absoluteFolderPath);
            if (full == null)
                return false;

            EnsureLoaded();
            lock (Gate)
            {
                _folders ??= new List<string>();
                if (_folders.Exists(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase)))
                    return false;

                _folders.Add(full);
                _dirty = true;
                FlushUnlocked();
                return true;
            }
        }

        public static bool Remove(string? absoluteFolderPath)
        {
            if (string.IsNullOrWhiteSpace(absoluteFolderPath))
                return false;

            string candidate;
            try
            {
                candidate = Path.GetFullPath(absoluteFolderPath.Trim());
            }
            catch
            {
                return false;
            }

            EnsureLoaded();
            lock (Gate)
            {
                if (_folders == null)
                    return false;

                int removed = _folders.RemoveAll(p =>
                    string.Equals(p, candidate, StringComparison.OrdinalIgnoreCase));
                if (removed == 0)
                    return false;

                _dirty = true;
                FlushUnlocked();
                return true;
            }
        }

        private static string? NormalizeExistingFolder(string? absoluteFolderPath)
        {
            if (string.IsNullOrWhiteSpace(absoluteFolderPath))
                return null;

            try
            {
                string full = Path.GetFullPath(absoluteFolderPath.Trim());
                return Directory.Exists(full) ? full : null;
            }
            catch
            {
                return null;
            }
        }

        private static void EnsureLoaded()
        {
            lock (Gate)
            {
                if (_folders != null)
                    return;

                _folders = new List<string>();
                try
                {
                    string store = StorePath;
                    if (!File.Exists(store))
                        return;

                    string json = File.ReadAllText(store);
                    var loaded = JsonSerializer.Deserialize<List<string>>(json);
                    if (loaded == null)
                        return;

                    foreach (string path in loaded)
                    {
                        string? full = NormalizeExistingFolder(path);
                        if (full == null)
                            continue;
                        if (!_folders.Exists(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase)))
                            _folders.Add(full);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[BrowserFavorites] Load failed: {ex.Message}");
                }
            }
        }

        private static void FlushUnlocked()
        {
            if (!_dirty || _folders == null)
                return;

            try
            {
                string store = StorePath;
                string? dir = Path.GetDirectoryName(store);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                File.WriteAllText(store, JsonSerializer.Serialize(_folders, JsonOptions));
                _dirty = false;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BrowserFavorites] Save failed: {ex.Message}");
            }
        }
    }
}
