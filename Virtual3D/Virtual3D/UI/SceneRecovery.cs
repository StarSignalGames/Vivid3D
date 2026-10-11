using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Virtual3D.Core;
using Virtual3D.World;
using VirtualEditor;

namespace VirtualEditor.UI
{
    /// <summary>
    /// Per-project idle recovery snapshots for S3DEditor (scene JSON + nav sidecar, not packed resources).
    /// Max <see cref="MaxEntries"/> files; oldest removed when full. Menu labels use "Recovery n/5".
    /// </summary>
    public static class SceneRecovery
    {
        public const int MaxEntries = 5;
        public const float IdleSeconds = 25f;

        private static readonly object Gate = new();
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        private sealed class Manifest
        {
            public int NextSlot { get; set; } = 1;
            public List<Entry> Entries { get; set; } = new();
        }

        private sealed class Entry
        {
            public int Slot { get; set; }
            public string SceneName { get; set; } = "Untitled";
            public string FileName { get; set; } = "";
            public DateTime SavedUtc { get; set; }
        }

        public sealed class RecoveryItem
        {
            public int Slot { get; init; }
            public string SceneName { get; init; } = "";
            public string DisplayName { get; init; } = "";
            public string Path { get; init; } = "";
            public DateTime SavedUtc { get; init; }
        }

        private static string? ProjectRoot()
        {
            string? root = ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                return null;
            return root;
        }

        private static string? RecoveryDir()
        {
            string? root = ProjectRoot();
            return root == null ? null : Path.Combine(root, ".editor", "recovery");
        }

        private static string? ManifestPath()
        {
            string? dir = RecoveryDir();
            return dir == null ? null : Path.Combine(dir, "recovery_manifest.json");
        }

        public static bool HasAny()
        {
            lock (Gate)
            {
                var m = LoadManifestUnlocked();
                PruneMissingUnlocked(m);
                return m.Entries.Count > 0;
            }
        }

        /// <summary>Newest-first recovery items that still exist on disk.</summary>
        public static IReadOnlyList<RecoveryItem> GetItems()
        {
            lock (Gate)
            {
                string? dir = RecoveryDir();
                if (dir == null)
                    return Array.Empty<RecoveryItem>();

                var m = LoadManifestUnlocked();
                PruneMissingUnlocked(m);

                return m.Entries
                    .OrderByDescending(e => e.SavedUtc)
                    .Select(e => new RecoveryItem
                    {
                        Slot = e.Slot,
                        SceneName = e.SceneName,
                        DisplayName = $"{e.SceneName} Recovery {e.Slot}/{MaxEntries}",
                        Path = Path.Combine(dir, e.FileName),
                        SavedUtc = e.SavedUtc
                    })
                    .Where(i => File.Exists(i.Path))
                    .ToArray();
            }
        }

        public static string ResolveSceneDisplayName()
        {
            if (!string.IsNullOrWhiteSpace(EditorGlobals.CurrentScenePath))
            {
                string name = Path.GetFileNameWithoutExtension(EditorGlobals.CurrentScenePath);
                if (!string.IsNullOrWhiteSpace(name))
                    return name.Trim();
            }

            var graph = EditorGlobals.CurrentGraph;
            if (graph != null && !string.IsNullOrWhiteSpace(graph.SceneName))
                return graph.SceneName.Trim();

            return "Untitled";
        }

        /// <summary>
        /// Write a full scene recovery file for the current graph. Does not change the live
        /// CurrentScenePath / dirty state / recent list. Returns the absolute path, or null.
        /// </summary>
        public static string? WriteSnapshot(
            GameGraph graph,
            CameraComponent? activeGameCamera,
            GraphNode? editorCameraNode,
            float editorCameraYaw,
            float editorCameraPitch,
            NavMeshSettings? navigationSettings)
        {
            if (graph == null)
                return null;

            string? dir = RecoveryDir();
            if (dir == null)
                return null;

            string sceneName = ResolveSceneDisplayName();
            string safeName = SanitizeFileName(sceneName);

            int slot;
            string fileName;
            string absolutePath;
            lock (Gate)
            {
                Directory.CreateDirectory(dir);
                var m = LoadManifestUnlocked();
                PruneMissingUnlocked(m);

                slot = m.NextSlot;
                if (slot < 1 || slot > MaxEntries)
                    slot = 1;

                RemoveSlotFilesUnlocked(m, dir, slot);
                while (m.Entries.Count >= MaxEntries)
                    RemoveOldestUnlocked(m, dir);

                // Reserve the slot in the manifest before the slow write so concurrent
                // ticks don't pick the same slot (S3DEditor is single-threaded; still safe).
                fileName = $"{safeName} Recovery {slot}.scene";
                absolutePath = Path.Combine(dir, fileName);
                m.Entries.Add(new Entry
                {
                    Slot = slot,
                    SceneName = sceneName,
                    FileName = fileName,
                    SavedUtc = DateTime.UtcNow
                });
                m.NextSlot = slot >= MaxEntries ? 1 : slot + 1;
                SaveManifestUnlocked(m);
            }

            string? prevSource = graph.SourceScenePath;
            string? prevNav = graph.NavigationPath;
            string? prevCurrent = EditorGlobals.CurrentScenePath;

            try
            {
                SceneSerializer.SaveScene(
                    graph,
                    absolutePath,
                    activeGameCamera,
                    editorCameraNode,
                    editorCameraYaw,
                    editorCameraPitch,
                    navigationSettings);

                try { SceneNotes.SaveSidecar(absolutePath); }
                catch { /* notes are best-effort */ }

                Console.WriteLine($"[SceneRecovery] Saved: {absolutePath}");
                return absolutePath;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneRecovery] Save failed: {ex.Message}");
                Remove(absolutePath);
                return null;
            }
            finally
            {
                // SaveScene retargets SourceScenePath / NavigationPath onto the recovery file.
                graph.SourceScenePath = prevSource;
                graph.NavigationPath = prevNav;
                EditorGlobals.CurrentScenePath = prevCurrent;
            }
        }

        public static void Remove(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;

            string full;
            try { full = Path.GetFullPath(path.Trim()); }
            catch { return; }

            lock (Gate)
            {
                string? dir = RecoveryDir();
                if (dir == null)
                    return;

                var m = LoadManifestUnlocked();
                string fileName = Path.GetFileName(full);
                var entry = m.Entries.FirstOrDefault(e =>
                    string.Equals(e.FileName, fileName, StringComparison.OrdinalIgnoreCase));
                if (entry == null)
                    return;

                DeleteSceneBundle(Path.Combine(dir, entry.FileName));
                m.Entries.Remove(entry);
                SaveManifestUnlocked(m);
            }
        }

        private static void RemoveSlotFilesUnlocked(Manifest m, string dir, int slot)
        {
            for (int i = m.Entries.Count - 1; i >= 0; i--)
            {
                if (m.Entries[i].Slot != slot)
                    continue;
                DeleteSceneBundle(Path.Combine(dir, m.Entries[i].FileName));
                m.Entries.RemoveAt(i);
            }
        }

        private static void RemoveOldestUnlocked(Manifest m, string dir)
        {
            if (m.Entries.Count == 0)
                return;
            var oldest = m.Entries.OrderBy(e => e.SavedUtc).First();
            DeleteSceneBundle(Path.Combine(dir, oldest.FileName));
            m.Entries.Remove(oldest);
        }

        private static void DeleteSceneBundle(string scenePath)
        {
            try
            {
                if (File.Exists(scenePath))
                    File.Delete(scenePath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneRecovery] Delete failed: {ex.Message}");
            }

            try
            {
                string nav = ResourceManager.GetNavigationPhysicalPath(scenePath);
                if (File.Exists(nav))
                    File.Delete(nav);
            }
            catch { /* ignore */ }

            try
            {
                string notes = SceneNotes.GetNotesPath(scenePath);
                if (File.Exists(notes))
                    File.Delete(notes);
            }
            catch { /* ignore */ }
        }

        private static void PruneMissingUnlocked(Manifest m)
        {
            string? dir = RecoveryDir();
            if (dir == null)
            {
                m.Entries.Clear();
                return;
            }

            bool dirty = false;
            for (int i = m.Entries.Count - 1; i >= 0; i--)
            {
                string path = Path.Combine(dir, m.Entries[i].FileName);
                if (File.Exists(path))
                    continue;
                m.Entries.RemoveAt(i);
                dirty = true;
            }
            if (dirty)
                SaveManifestUnlocked(m);
        }

        private static Manifest LoadManifestUnlocked()
        {
            var empty = new Manifest();
            string? path = ManifestPath();
            if (path == null || !File.Exists(path))
                return empty;

            try
            {
                string json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<Manifest>(json);
                if (loaded == null)
                    return empty;
                loaded.Entries ??= new List<Entry>();
                if (loaded.NextSlot < 1 || loaded.NextSlot > MaxEntries)
                    loaded.NextSlot = 1;
                return loaded;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneRecovery] Manifest load failed: {ex.Message}");
                return empty;
            }
        }

        private static void SaveManifestUnlocked(Manifest m)
        {
            string? path = ManifestPath();
            string? dir = RecoveryDir();
            if (path == null || dir == null)
                return;

            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(path, JsonSerializer.Serialize(m, JsonOptions));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SceneRecovery] Manifest save failed: {ex.Message}");
            }
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "Untitled";

            char[] invalid = Path.GetInvalidFileNameChars();
            var chars = name.Trim().ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (invalid.Contains(chars[i]) || chars[i] == '/' || chars[i] == '\\')
                    chars[i] = '_';
            }

            string cleaned = new string(chars).Trim('.', ' ');
            return string.IsNullOrWhiteSpace(cleaned) ? "Untitled" : cleaned;
        }
    }
}
