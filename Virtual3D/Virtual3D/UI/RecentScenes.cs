using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Virtual3D.Core;

namespace VirtualEditor.UI
{
    /// <summary>
    /// MRU list of recently opened/saved .scene paths for S3DEditor File → Load Recent.
    /// Persists under the editor writable overlay so it survives restarts.
    /// </summary>
    public static class RecentScenes
    {
        public const int MaxEntries = 12;

        private static readonly object Gate = new();
        private static List<string>? _paths;
        private static bool _dirty;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        private static string StorePath =>
            VirtualInstall.ResolveWritableFilePath(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "editor", "recent_scenes.json"));

        /// <summary>Most-recent-first absolute paths (may include missing files).</summary>
        public static IReadOnlyList<string> GetPaths()
        {
            EnsureLoaded();
            lock (Gate)
            {
                return _paths != null && _paths.Count > 0
                    ? _paths.ToArray()
                    : Array.Empty<string>();
            }
        }

        /// <summary>Push <paramref name="path"/> to the front of the MRU list and save.</summary>
        public static void Remember(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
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

            if (!full.EndsWith(".scene", StringComparison.OrdinalIgnoreCase))
                return;

            EnsureLoaded();
            lock (Gate)
            {
                _paths ??= new List<string>();
                _paths.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
                _paths.Insert(0, full);
                while (_paths.Count > MaxEntries)
                    _paths.RemoveAt(_paths.Count - 1);
                _dirty = true;
                FlushUnlocked();
            }
        }

        /// <summary>Empty the MRU list and save.</summary>
        public static void Clear()
        {
            EnsureLoaded();
            lock (Gate)
            {
                if (_paths == null || _paths.Count == 0)
                    return;
                _paths.Clear();
                _dirty = true;
                FlushUnlocked();
            }
        }

        /// <summary>Drop a path from the list (e.g. missing file on click).</summary>
        public static void Remove(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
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
                if (_paths == null)
                    return;

                int removed = _paths.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
                if (removed == 0)
                    return;

                _dirty = true;
                FlushUnlocked();
            }
        }

        private static void EnsureLoaded()
        {
            lock (Gate)
            {
                if (_paths != null)
                    return;

                _paths = new List<string>();
                try
                {
                    string store = StorePath;
                    if (!File.Exists(store))
                        return;

                    string json = File.ReadAllText(store);
                    var loaded = JsonSerializer.Deserialize<List<string>>(json);
                    if (loaded == null)
                        return;

                    foreach (string entry in loaded)
                    {
                        if (string.IsNullOrWhiteSpace(entry))
                            continue;
                        try
                        {
                            string full = Path.GetFullPath(entry.Trim());
                            if (!_paths.Exists(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase)))
                                _paths.Add(full);
                        }
                        catch
                        {
                            // skip bad entries
                        }
                        if (_paths.Count >= MaxEntries)
                            break;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[RecentScenes] Load failed: {ex.Message}");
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

                string json = JsonSerializer.Serialize(_paths, JsonOptions);
                File.WriteAllText(store, json);
                _dirty = false;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RecentScenes] Save failed: {ex.Message}");
            }
        }
    }
}
