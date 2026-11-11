using Virtual3D.Draw;
using Virtual3D.Graphs;
using Virtual3D.IO;
using Virtual3D.UI;
using Virtual3D.World;
using OpenTK.Mathematics;
using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Collections.Generic;
using System.IO.Compression;
using System.Diagnostics;
using System.Linq;
using StbImageSharp;

namespace Virtual3D.Core
{
    public static class ResourceManager
    {
        private struct VfsEntry
        {
            public long Offset;
            public int SizeOnDisk;
            public int OriginalSize;
            public byte Flags;
            public byte[] Nonce;
            public byte[] Tag;

            public bool IsCompressed => (Flags & ContentEncryption.FlagCompressed) != 0;
            public bool IsEncrypted => (Flags & ContentEncryption.FlagEncrypted) != 0;
        }

        private static System.Collections.Concurrent.ConcurrentDictionary<string, VfsEntry> _vfsIndex = new System.Collections.Concurrent.ConcurrentDictionary<string, VfsEntry>(StringComparer.OrdinalIgnoreCase);
        private static System.Collections.Concurrent.ConcurrentDictionary<string, VfsEntry> _engineIndex = new System.Collections.Concurrent.ConcurrentDictionary<string, VfsEntry>(StringComparer.OrdinalIgnoreCase);
        private static System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _vfsCache = new System.Collections.Concurrent.ConcurrentDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        private static System.Collections.Concurrent.ConcurrentDictionary<string, Tex2D> _texCache = new System.Collections.Concurrent.ConcurrentDictionary<string, Tex2D>(StringComparer.OrdinalIgnoreCase);
        private static System.Collections.Concurrent.ConcurrentDictionary<string, ImportedModel> _modelCache = new System.Collections.Concurrent.ConcurrentDictionary<string, ImportedModel>(StringComparer.OrdinalIgnoreCase);
        private static System.Collections.Concurrent.ConcurrentDictionary<string, Font> _fontCache = new System.Collections.Concurrent.ConcurrentDictionary<string, Font>(StringComparer.OrdinalIgnoreCase);
        private static string _vfsContentPath = "";
        private static string _engineContentPath = "";
        private static byte[]? _engineContentBlob;
        private static object _cacheLock = new object();

        // Cache settings
        private static long _maxCacheBytes = 256 * 1024 * 1024; // 256MB default cache limit
        private static long _memoryThresholdBytes = 1024 * 1024 * 1024; // 1GB threshold to trigger aggressive clearing

        /// <summary>
        /// Recreate owned VulkanTexture samplers with the current FSR mipLODBias (0 when Off).
        /// </summary>
        public static void RefreshCachedTextureFsrMipBias()
        {
            foreach (var tex in _texCache.Values)
            {
                try { tex?.VulkanTexture?.RefreshFsrMipLodBias(); }
                catch { /* disposed/racy */ }
            }
        }

        /// <summary>Snapshot for <see cref="MemDiag"/> — VFS cache bytes, texture/model counts, retained CPU tex pixels.</summary>
        public static (long vfsBytes, int vfsCount, int texCount, int modelCount, long texCpuBytes) GetMemoryDiagStats()
        {
            long vfsBytes = 0;
            foreach (var item in _vfsCache.Values)
                vfsBytes += item.Length;

            long texCpu = 0;
            foreach (var tex in _texCache.Values)
            {
                try { texCpu += tex.EstimatedCpuPixelBytes; }
                catch { /* disposed/racy */ }
            }

            return (vfsBytes, _vfsCache.Count, _texCache.Count, _modelCache.Count, texCpu);
        }

        /// <summary>Push current texture/model caches into <see cref="ResourceLoadTrace"/> before a dump.</summary>
        public static void SyncLoadTraceFromCaches()
        {
            foreach (var kv in _texCache)
            {
                try
                {
                    var tex = kv.Value;
                    if (tex == null) continue;
                    long cpu = tex.EstimatedCpuPixelBytes;
                    if (cpu <= 0 && tex.Width > 0 && tex.Height > 0)
                        cpu = (long)tex.Width * tex.Height * 4L;
                    ResourceLoadTrace.NoteTextureCpu(tex.Path ?? kv.Key.Replace("\0gui", "", StringComparison.Ordinal), tex.Width, tex.Height, cpu, tex.IsGuiPreview, "cache-sync");
                    // Prefer real GPU residency when the texture has been uploaded.
                    if (tex.VulkanTexture != null || tex.HalTexture != null)
                        tex.NotifyGpuResident();
                }
                catch { /* disposed */ }
            }

            foreach (var kv in _modelCache)
            {
                try
                {
                    if (kv.Value == null) continue;
                    ResourceLoadTrace.NoteModel(kv.Key, kv.Value);
                }
                catch { /* disposed */ }
            }
        }

        public static bool IsVFSLoaded => !string.IsNullOrEmpty(_vfsContentPath);
        public static bool IsEngineVFSLoaded =>
            _engineContentBlob != null || !string.IsNullOrEmpty(_engineContentPath);

        /// <summary>
        /// Dispose owned model prototypes and drop the cache so a scene replace does not
        /// keep mesh GPU/CPU from the previous graph.
        /// </summary>
        public static void ClearModelCache()
        {
            foreach (var kv in _modelCache)
            {
                try
                {
                    kv.Value?.Dispose();
                }
                catch (Exception ex)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] ClearModelCache dispose '{kv.Key}': {ex.Message}");
                }
            }
            _modelCache.Clear();
        }

        /// <summary>
        /// Dispose and remove scene material textures from <see cref="_texCache"/> after a
        /// graph replace. Keeps GUI preview entries (<c>\0gui</c>) and engine blank Tex2D
        /// instances so HUD / fallbacks stay alive.
        /// </summary>
        public static void PurgeSceneTextureCache()
        {
            var keep = new HashSet<Tex2D>();
            TryKeep(GameManager.BlankWhite);
            TryKeep(GameManager.BlankNormal);
            TryKeep(GameManager.BlankDepth);
            TryKeep(GameManager.BlankFloorDepth);
            TryKeep(GameManager.BlankBlack);
            TryKeep(GameManager.BlankFlatTileDepth);
            TryKeep(GameManager.DefaultMetallic);
            TryKeep(GameManager.DefaultRoughness);
            TryKeep(Tex2D.WhiteTexture);

            void TryKeep(Tex2D? tex)
            {
                if (tex != null)
                    keep.Add(tex);
            }

            int purged = 0;
            foreach (var kv in _texCache)
            {
                string key = kv.Key;
                Tex2D? tex = kv.Value;
                if (tex == null)
                {
                    _texCache.TryRemove(key, out _);
                    continue;
                }

                // GUI / HUD preview cache must survive scene swaps.
                if (key.Contains("\0gui", StringComparison.Ordinal) || tex.IsGuiPreview)
                    continue;

                if (keep.Contains(tex))
                    continue;

                if (!_texCache.TryRemove(key, out var removed) || removed == null)
                    continue;

                try
                {
                    removed.Dispose();
                    purged++;
                }
                catch (Exception ex)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] PurgeSceneTextureCache dispose '{key}': {ex.Message}");
                }
            }

            if (purged > 0)
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] PurgeSceneTextureCache: disposed {purged} scene texture(s).");
        }

        /// <summary>True when <paramref name="path"/> exists in engine.content (e.g. ShadersVK/foo.spv).</summary>
        public static bool EngineFileExists(string path)
        {
            if (string.IsNullOrEmpty(_engineContentPath))
                return false;
            string normalizedPath = NormalizePath(path);
            if (_engineIndex.ContainsKey(normalizedPath))
                return true;
            if (!normalizedPath.Contains('/'))
            {
                string searchSuffix = "/" + normalizedPath;
                return _engineIndex.Keys.Any(k => k.EndsWith(searchSuffix, StringComparison.OrdinalIgnoreCase));
            }
            return false;
        }

        /// <summary>Lists paths stored in engine.content (e.g. ShadersVK/foo.frag).</summary>
        public static IEnumerable<string> EnumerateEngineFilePaths()
        {
            if (string.IsNullOrEmpty(_engineContentPath))
                yield break;

            foreach (string path in _engineIndex.Keys)
                yield return path;
        }

        /// <summary>Reads a file from engine.content only (no project disk / game data VFS).</summary>
        public static byte[]? LoadEngineFileData(string path)
        {
            if (string.IsNullOrEmpty(_engineContentPath))
                return null;

            string normalizedPath = NormalizePath(path);
            string cacheKey = "engine:" + normalizedPath;
            if (_vfsCache.TryGetValue(cacheKey, out var cachedData))
                return cachedData;

            if (!TryReadEngineVfsEntry(normalizedPath, out var data) && !normalizedPath.Contains('/'))
            {
                string searchSuffix = "/" + normalizedPath;
                var match = _engineIndex.Keys.FirstOrDefault(k => k.EndsWith(searchSuffix, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                    TryReadEngineVfsEntry(match, out data);
            }

            if (data != null)
            {
                _vfsCache[cacheKey] = data;
                MaintainCacheMemory();
            }

            return data;
        }

        private static VfsEntry FromYpakEntry(YpakEntry entry) => new VfsEntry
        {
            Offset = entry.Offset,
            SizeOnDisk = entry.SizeOnDisk,
            OriginalSize = entry.OriginalSize,
            Flags = entry.Flags,
            Nonce = entry.Nonce,
            Tag = entry.Tag,
        };

        private static byte[]? ReadRawVfsBytes(string contentPath, VfsEntry entry)
        {
            if (_engineContentBlob != null && contentPath == _engineContentPath)
            {
                byte[] embedded = new byte[entry.SizeOnDisk];
                Buffer.BlockCopy(_engineContentBlob, (int)entry.Offset, embedded, 0, entry.SizeOnDisk);
                return embedded;
            }

            using var fs = new FileStream(contentPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            fs.Seek(entry.Offset, SeekOrigin.Begin);
            byte[] buffer = new byte[entry.SizeOnDisk];
            int bytesRead = 0;
            while (bytesRead < entry.SizeOnDisk)
            {
                int read = fs.Read(buffer, bytesRead, entry.SizeOnDisk - bytesRead);
                if (read <= 0) break;
                bytesRead += read;
            }
            return buffer;
        }

        private static byte[]? ProcessVfsPayload(byte[] buffer, VfsEntry entry, string normalizedPath, bool useEngineKey)
        {
            byte[]? masterKey = useEngineKey ? ContentKeyStore.GetEngineKey() : ContentKeyStore.GetProjectContentKey();
            byte[]? decrypted = ContentEncryption.TryDecryptEntry(
                buffer,
                entry.Nonce,
                entry.Tag,
                normalizedPath,
                masterKey,
                entry.IsEncrypted);
            if (decrypted == null)
                return null;

            return ContentEncryption.DecompressIfNeeded(decrypted, entry.IsCompressed, entry.OriginalSize);
        }

        private static bool TryReadEngineVfsEntry(string normalizedPath, out byte[]? data)
        {
            data = null;
            if (!_engineIndex.TryGetValue(normalizedPath, out var entry))
                return false;

            try
            {
                byte[] buffer = ReadRawVfsBytes(_engineContentPath, entry)!;
                data = ProcessVfsPayload(buffer, entry, normalizedPath, useEngineKey: true);
                return data != null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ResourceManager] Engine VFS Read Error for {normalizedPath}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Initializes the Virtual File System by parsing data.index if it exists in the project path's data directory.
        /// </summary>
        public static void InitVFS(string projectPath)
        {
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] InitVFS REQUESTED for path: '{projectPath}'");
            _vfsIndex.Clear();
            _vfsCache.Clear();
            _vfsContentPath = "";

            if (string.IsNullOrEmpty(projectPath)) return;

            // Prefer LocalAppData mirror when the project lives under Program Files.
            string dataDir = VirtualInstall.ResolveProjectDataDirectory(projectPath);
            string indexPath = Path.Combine(dataDir, "data.index");
            string contentPath = Path.Combine(dataDir, "data.content");

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] InitVFS Checking Path A: {indexPath}");

            // If not in resolved data/, check project-local data/ then project root.
            if (!File.Exists(indexPath) || !File.Exists(contentPath))
            {
                string localDataDir = Path.Combine(projectPath, "data");
                if (!string.Equals(localDataDir, dataDir, StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"[ResourceManager] InitVFS Path A not found. Checking project-local data/");
                    indexPath = Path.Combine(localDataDir, "data.index");
                    contentPath = Path.Combine(localDataDir, "data.content");
                }
            }

            if (!File.Exists(indexPath) || !File.Exists(contentPath))
            {
                Console.WriteLine($"[ResourceManager] InitVFS data/ not found. Checking Path B (Project Root)");
                indexPath = Path.Combine(projectPath, "data.index");
                contentPath = Path.Combine(projectPath, "data.content");
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] InitVFS Checking Path B: {indexPath}");
            }

            if (File.Exists(indexPath) && File.Exists(contentPath))
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] VFS Initialization: Found packages at {contentPath}");
                try
                {
                    // Load project pack key when present (encrypted Create Content / game data).
                    string keyBesideContent = Path.Combine(
                        Path.GetDirectoryName(contentPath) ?? dataDir,
                        ContentKeyStore.ProjectContentKeyFileName);
                    if (ContentKeyStore.TryLoadProjectContentKeyFile(keyBesideContent, out byte[]? projectKey) && projectKey != null)
                        ContentKeyStore.SetProjectContentKey(projectKey);

                    _vfsContentPath = contentPath; // SET THE PATH
                    using (FileStream fs = new FileStream(indexPath, FileMode.Open, FileAccess.Read))
                    using (BinaryReader br = new BinaryReader(fs, Encoding.UTF8))
                    {
                        var (version, fileCount) = YpakIndexIO.ReadHeader(br);

                        for (int i = 0; i < fileCount; i++)
                        {
                            var ypakEntry = YpakIndexIO.ReadEntry(br, version);
                            _vfsIndex[ypakEntry.RelativePath] = FromYpakEntry(ypakEntry);
                        }

                        _vfsContentPath = contentPath;
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] VFS Initialized. Loaded {fileCount} files from index.");

                        // 3. Scan for scripts/materials on disk and add them to the virtual index 
                        // so systems like GetVfsFiles can find them even if they haven't been baked into a PAK yet.
                        System.Threading.Tasks.Task.Run(() =>
                        {
                            try
                            {
                                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Indexing local script files from: {projectPath}");
                                string[] csFiles = Directory.GetFiles(projectPath, "*.cs", SearchOption.AllDirectories);
                                int addedCount = 0;
                                foreach (var file in csFiles)
                                {
                                    // Guard against project path changing while indexing in the background
                                    if (ProjectInfo.CurrentProjectPath != projectPath)
                                    {
                                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Background script indexing cancelled: project path changed from '{projectPath}' to '{ProjectInfo.CurrentProjectPath}'");
                                        return;
                                    }

                                    string relative = NormalizePath(file);
                                    if (!Virtual3D.Scripting.ScriptManager.ShouldCompileGameScript(relative))
                                        continue;

                                    if (!_vfsIndex.ContainsKey(relative))
                                    {
                                        // Dummy entry: Size -1 signals it's a "Virtual" disk-only file for now
                                        _vfsIndex[relative] = new VfsEntry { Offset = -1, SizeOnDisk = -1, OriginalSize = -1 };
                                        addedCount++;
                                    }
                                }
                                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] VFS Virtual Index expanded with {addedCount} local script files.");
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"[ResourceManager] Warning: Failed to scan project for .cs files: {ex.Message}");
                            }
                        });
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ResourceManager] Failed to init VFS: {ex.Message}");
                }
            }

            EngineSettings.Load(projectPath);
        }

        public static void InitEngineVFS(string exeDir)
        {
            _engineIndex.Clear();
            _engineContentPath = "";
            _engineContentBlob = null;

            string dataDir = Path.Combine(exeDir, "data");
            string indexPath = Path.Combine(dataDir, "engine.index");
            string contentPath = Path.Combine(dataDir, "engine.content");

            if (File.Exists(indexPath) && File.Exists(contentPath))
            {
                try
                {
                    LoadEngineVfsIndexFromStream(
                        new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read));
                    _engineContentPath = contentPath;
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Engine VFS Initialized from disk. Loaded {_engineIndex.Count} files.");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ResourceManager] Failed to init Engine VFS: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Loads engine.content from memory (for single-file installers with embedded engine pack).
        /// </summary>
        public static void InitEngineVFSFromMemory(byte[] indexBytes, byte[] contentBytes)
        {
            if (indexBytes == null || indexBytes.Length == 0)
                throw new ArgumentException("Engine index bytes are empty.", nameof(indexBytes));
            if (contentBytes == null || contentBytes.Length == 0)
                throw new ArgumentException("Engine content bytes are empty.", nameof(contentBytes));

            _engineIndex.Clear();
            _engineContentPath = "";
            _engineContentBlob = null;

            using var indexStream = new MemoryStream(indexBytes, writable: false);
            LoadEngineVfsIndexFromStream(indexStream);

            _engineContentBlob = contentBytes;
            _engineContentPath = ":embedded:";
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                $"[ResourceManager] Engine VFS Initialized from embedded pack. Loaded {_engineIndex.Count} files ({contentBytes.Length / (1024 * 1024)} MB).");
        }

        private static void LoadEngineVfsIndexFromStream(Stream indexStream)
        {
            using var br = new BinaryReader(indexStream, Encoding.UTF8, leaveOpen: true);
            var (version, fileCount) = YpakIndexIO.ReadHeader(br);

            for (int i = 0; i < fileCount; i++)
            {
                var ypakEntry = YpakIndexIO.ReadEntry(br, version);
                _engineIndex[ypakEntry.RelativePath] = FromYpakEntry(ypakEntry);
            }
        }

        /// <summary>
        /// Roots searched for loose project files. Standalone players set CurrentProjectPath to
        /// game/ while scenes and assets live in the parent project folder.
        /// </summary>
        public static IEnumerable<string> GetAssetSearchRoots()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var roots = new List<string>();
            void Add(string? root)
            {
                if (string.IsNullOrEmpty(root))
                    return;
                try
                {
                    string full = Path.GetFullPath(root);
                    if (seen.Add(full))
                        roots.Add(full);
                }
                catch { }
            }

            Add(ProjectInfo.CurrentProjectPath);
            Add(GameManager.ProjectPath);
            if (!string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
                Add(TryGetParentProjectAssetRoot(ProjectInfo.CurrentProjectPath));
            if (!string.IsNullOrEmpty(GameManager.ProjectPath))
                Add(TryGetParentProjectAssetRoot(GameManager.ProjectPath));

            foreach (string r in roots)
                yield return r;
        }

        private static string? TryGetParentProjectAssetRoot(string projectPath)
        {
            try
            {
                string trimmed = projectPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string folderName = Path.GetFileName(trimmed);
                if (!folderName.Equals("game", StringComparison.OrdinalIgnoreCase))
                    return null;

                string? parent = Directory.GetParent(trimmed)?.FullName;
                if (string.IsNullOrEmpty(parent))
                    return null;

                if (File.Exists(Path.Combine(parent, "project.info"))
                    || Directory.EnumerateFiles(parent, "*.scene", SearchOption.TopDirectoryOnly).Any())
                {
                    return parent;
                }
            }
            catch { }

            return null;
        }

        /// <summary>
        /// Resolves a project-relative asset to an on-disk file, including parent-folder layouts.
        /// </summary>
        public static string? ResolvePhysicalAssetPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return null;

            string normalizedPath = NormalizePath(path);
            if (Path.IsPathRooted(normalizedPath) && File.Exists(normalizedPath))
                return normalizedPath;

            if (VirtualInstall.IsInstallerRuntime)
            {
                string? installerPath = ResolveInstallerExeRelativePath(normalizedPath);
                return !string.IsNullOrEmpty(installerPath) && File.Exists(installerPath)
                    ? installerPath
                    : null;
            }

            string directPath = GetPath(normalizedPath);
            if (File.Exists(directPath))
                return directPath;

            if (!VirtualInstall.IsInstallerRuntime && !string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
            {
                foreach (string candidate in EnumerateProjectRelativePathCandidates(normalizedPath))
                {
                    string full = Path.Combine(ProjectInfo.CurrentProjectPath, candidate);
                    if (File.Exists(full))
                        return full;
                }
            }

            if (!normalizedPath.Contains('/'))
            {
                foreach (string root in GetAssetSearchRoots())
                {
                    try
                    {
                        string[] matches = Directory.GetFiles(root, normalizedPath, SearchOption.AllDirectories);
                        if (matches.Length > 0)
                            return matches[0];
                    }
                    catch { }
                }
            }

            return null;
        }

        /// <summary>
        /// Reads a raw byte array from the VFS content file if it exists.
        /// Falls back to physical disk if not found in VFS or VFS not initialized.
        /// </summary>
        public static byte[]? LoadVFileData(string path)
        {
            string normalizedPath = NormalizePath(path);

            if (VirtualInstall.IsInstallerRuntime)
                return LoadInstallerFileData(normalizedPath);
            
            // 1. Disk First (Priority for development/hot-reloading)
            string? physicalPath = ResolvePhysicalAssetPath(normalizedPath);

            if (!string.IsNullOrEmpty(physicalPath) && File.Exists(physicalPath))
            {
                try
                {
                    return File.ReadAllBytes(physicalPath);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ResourceManager] Disk Read Error for {path}: {ex.Message}");
                }
            }

            // 2. VFS Fallback
            if (!string.IsNullOrEmpty(_vfsContentPath))
            {
                // Check Cache
                if (_vfsCache.TryGetValue(normalizedPath, out var cachedData))
                {
                    return cachedData;
                }

                if (TryGetVfsEntry(normalizedPath, out var entry, out string vfsKey))
                {
                    try
                    {
                        byte[] buffer = ReadRawVfsBytes(_vfsContentPath, entry)!;
                        // Decrypt with the packed relative path (HKDF info), not the caller alias.
                        byte[]? data = ProcessVfsPayload(buffer, entry, vfsKey, useEngineKey: false);
                        if (data != null)
                        {
                            _vfsCache[normalizedPath] = data;
                            MaintainCacheMemory();
                        }

                        return data;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[ResourceManager] VFS Read Error for {path}: {ex.Message}");
                    }
                }

                // Smart resolve for simple filenames (no directory path provided)
                if (!normalizedPath.Contains("/"))
                {
                    string searchSuffix = "/" + normalizedPath;
                    // Look for ANY file in the VFS with this name in any subdirectory
                    var match = _vfsIndex.Keys.FirstOrDefault(k => k.EndsWith(searchSuffix, StringComparison.OrdinalIgnoreCase));
                    if (match != null)
                    {
                        return LoadVFileData(match);
                    }
                }
            }

            // 2.5 Engine VFS Fallback
            if (!string.IsNullOrEmpty(_engineContentPath))
            {
                byte[]? engineData = LoadEngineFileData(normalizedPath);
                if (engineData != null)
                    return engineData;
            }

            return null;
        }

        private static byte[]? LoadInstallerFileData(string normalizedPath)
        {
            byte[]? engineData = LoadEngineFileData(normalizedPath);
            if (engineData != null)
                return engineData;

            string? exeRelativePath = ResolveInstallerExeRelativePath(normalizedPath);
            if (!string.IsNullOrEmpty(exeRelativePath) && File.Exists(exeRelativePath))
            {
                try
                {
                    return File.ReadAllBytes(exeRelativePath);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ResourceManager] Installer read error for {normalizedPath}: {ex.Message}");
                }
            }

            return null;
        }

        private static string? ResolveInstallerExeRelativePath(string normalizedPath)
        {
            if (string.IsNullOrEmpty(normalizedPath))
                return null;

            return Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                normalizedPath.Replace('/', Path.DirectorySeparatorChar));
        }

        private static void MaintainCacheMemory()
        {
            // Simple memory management
            long currentUsage = Process.GetCurrentProcess().WorkingSet64;
            
            // Calculate current cache size
            long cacheSize = 0;
            foreach (var item in _vfsCache.Values) cacheSize += item.Length;

            // If we are over our cache limit or total system pressure is high
            // (Note: we don't have a direct "free ram" API here without extra refs, so we use a usage threshold)
            if (cacheSize > _maxCacheBytes || currentUsage > _memoryThresholdBytes)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Memory pressure detected. Clearing VFS file cache. (Usage: {currentUsage / (1024*1024)}MB)");
                _vfsCache.Clear();
                // Do not clear _texCache / _modelCache: materials still hold those instances.
                // Dropping the dictionary only forces duplicate decode under pressure (OOM spiral).
                GC.Collect();
            }
        }

        /// <summary>
        /// Reads file as text from VFS, checking VFS first, then falling back to disk. Use for scripts.
        /// </summary>
        public static string? LoadVFileText(string path)
        {
            byte[]? data = LoadVFileData(path);
            if (data != null)
            {
                return Encoding.UTF8.GetString(data);
            }
            return null;
        }
        /// <summary>
        /// Gets the absolute path for an asset, resolving it against the current project path
        /// if one is set; otherwise, falls back to the application base directory.
        /// Standalone GamePlayer sets CurrentProjectPath to .../game while many assets are
        /// requested as game/... — also try stripping that redundant prefix.
        /// </summary>
        public static string GetPath(string relativePath)
        {
            if (string.IsNullOrEmpty(relativePath)) return "";
            
            if (Path.IsPathRooted(relativePath))
                return relativePath;

            if (!VirtualInstall.IsInstallerRuntime && !string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
            {
                foreach (string candidate in EnumerateProjectRelativePathCandidates(relativePath))
                {
                    string projectRelative = Path.Combine(ProjectInfo.CurrentProjectPath, candidate);
                    if (File.Exists(projectRelative) || Directory.Exists(projectRelative))
                        return projectRelative;
                }
            }

            // Test Project / early boot: GameManager.ProjectPath may be set before ProjectInfo.
            if (!VirtualInstall.IsInstallerRuntime && !string.IsNullOrEmpty(GameManager.ProjectPath))
            {
                foreach (string candidate in EnumerateProjectRelativePathCandidates(relativePath))
                {
                    string gameRelative = Path.Combine(GameManager.ProjectPath, candidate);
                    if (File.Exists(gameRelative) || Directory.Exists(gameRelative))
                        return gameRelative;
                }
            }
            
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, relativePath);
        }

        /// <summary>
        /// Project-relative path variants for standalone layouts where CurrentProjectPath is the
        /// game/ folder but content keys still use a game/ prefix (project-root packing).
        /// </summary>
        private static IEnumerable<string> EnumerateProjectRelativePathCandidates(string relativePath)
        {
            string forward = NormalizePath(relativePath);
            string normalized = forward.Replace('/', Path.DirectorySeparatorChar);
            yield return normalized;

            // NegativePlus (and similar) keep designer UI under Code/ui/... while scripts ask for ui/...
            if (!forward.StartsWith("Code/", StringComparison.OrdinalIgnoreCase) &&
                !forward.StartsWith("Content/", StringComparison.OrdinalIgnoreCase) &&
                !forward.StartsWith("game/", StringComparison.OrdinalIgnoreCase))
            {
                yield return Path.Combine("Code", normalized);
            }

            if (string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
                yield break;

            string folderName = Path.GetFileName(
                ProjectInfo.CurrentProjectPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!folderName.Equals("game", StringComparison.OrdinalIgnoreCase))
                yield break;

            if (forward.StartsWith("game/", StringComparison.OrdinalIgnoreCase))
            {
                string stripped = forward.Substring("game/".Length).Replace('/', Path.DirectorySeparatorChar);
                if (!string.IsNullOrEmpty(stripped))
                    yield return stripped;
            }
        }

        /// <summary>
        /// Absolute disk path for writing a project-relative or absolute path.
        /// Unlike <see cref="GetPath"/>, does not require the target to already exist under the project.
        /// </summary>
        public static string ResolveWritablePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return path;

            if (Path.IsPathRooted(path))
            {
                try { return Path.GetFullPath(path); }
                catch { return path; }
            }

            string normalized = NormalizePath(path).Replace('/', Path.DirectorySeparatorChar);
            string root = !string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath)
                ? ProjectInfo.CurrentProjectPath
                : AppDomain.CurrentDomain.BaseDirectory;

            try { return Path.GetFullPath(Path.Combine(root, normalized)); }
            catch { return Path.Combine(root, normalized); }
        }

        /// <summary>
        /// Locate a cooked <c>.lfm</c> on disk. Unlike <see cref="GetPath"/>, this prefers the
        /// project folder even when the extensionless source (FBX/OBJ) never existed.
        /// </summary>
        private static string? ResolveLfmDiskPath(string relativeOrAbsoluteLfm)
        {
            if (string.IsNullOrWhiteSpace(relativeOrAbsoluteLfm))
                return null;

            string normalized = NormalizePath(relativeOrAbsoluteLfm);
            if (!normalized.EndsWith(".lfm", StringComparison.OrdinalIgnoreCase))
                normalized += ".lfm";

            string? resolved = ResolvePhysicalAssetPath(normalized);
            if (!string.IsNullOrEmpty(resolved) && File.Exists(resolved))
                return resolved;

            if (!VirtualInstall.IsInstallerRuntime && !string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
            {
                string projectLfm = Path.Combine(
                    ProjectInfo.CurrentProjectPath,
                    normalized.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(projectLfm))
                    return projectLfm;
            }

            if (!VirtualInstall.IsInstallerRuntime && !string.IsNullOrEmpty(GameManager.ProjectPath))
            {
                string gameLfm = Path.Combine(
                    GameManager.ProjectPath,
                    normalized.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(gameLfm))
                    return gameLfm;
            }

            return null;
        }

        /// <summary>True when <paramref name="path"/> is under <see cref="ProjectInfo.CurrentProjectPath"/> (or no project is open).</summary>
        public static bool IsUnderCurrentProject(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
                return true;

            try
            {
                string full = Path.GetFullPath(path);
                string root = Path.GetFullPath(ProjectInfo.CurrentProjectPath);
                if (!root.EndsWith(Path.DirectorySeparatorChar) && !root.EndsWith(Path.AltDirectorySeparatorChar))
                    root += Path.DirectorySeparatorChar;
                return full.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(
                        Path.GetFullPath(full).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                        Path.GetFullPath(ProjectInfo.CurrentProjectPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                        StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Normalizes a path to be relative to the project root if it is absolute.
        /// Also replaces backslashes with forward slashes and trims leading ./ or /.
        /// </summary>
        public static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";

            // Replace all backslashes with forward slashes immediately
            string normalized = path.Replace('\\', '/');

            // Handle absolute paths by making them relative to the project root
            if (Path.IsPathRooted(normalized) && !string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
            {
                string projectPath = ProjectInfo.CurrentProjectPath.Replace('\\', '/');
                if (!projectPath.EndsWith("/")) projectPath += "/";

                if (normalized.StartsWith(projectPath, StringComparison.OrdinalIgnoreCase))
                {
                    normalized = normalized.Substring(projectPath.Length);
                }
            }

            // Clean up the relative path: trim leading/trailing spaces and leading standard relative markers
            normalized = normalized.Trim();
            
            while (normalized.StartsWith("./")) normalized = normalized.Substring(2);
            while (normalized.StartsWith("/")) normalized = normalized.Substring(1);

            // Replace double slashes which can occur from bad joins
            while (normalized.Contains("//")) normalized = normalized.Replace("//", "/");

            return normalized;
        }

        /// <summary>
        /// Checks if a file exists specifically in the VFS index.
        /// </summary>
        public static bool FileExistsInVFS(string path)
        {
            if (string.IsNullOrEmpty(_vfsContentPath)) return false;
            foreach (string key in EnumerateVfsLookupKeys(path))
            {
                if (_vfsIndex.ContainsKey(key))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// VFS keys are packed from the project root (game/images/...), while standalone
        /// CurrentProjectPath is often the game/ folder. Try both forms.
        /// </summary>
        private static IEnumerable<string> EnumerateVfsLookupKeys(string path)
        {
            string normalized = NormalizePath(path);
            yield return normalized;

            if (normalized.StartsWith("game/", StringComparison.OrdinalIgnoreCase))
                yield return normalized.Substring("game/".Length);
            else if (!string.IsNullOrEmpty(normalized))
                yield return "game/" + normalized;
        }

        private static bool TryGetVfsEntry(string path, out VfsEntry entry, out string vfsKey)
        {
            foreach (string key in EnumerateVfsLookupKeys(path))
            {
                if (_vfsIndex.TryGetValue(key, out entry!))
                {
                    vfsKey = key;
                    return true;
                }
            }
            entry = default!;
            vfsKey = "";
            return false;
        }

        public static bool VFileExists(string path)
        {
            if (FileExistsInVFS(path)) return true;
            return File.Exists(GetPath(path));
        }

        /// <summary>
        /// Drops the GUI-preview cache entry for <paramref name="relativePath"/> so the next
        /// <see cref="LoadTexture"/>(..., forGuiPreview: true) reloads from disk/VFS.
        /// Used when an async GUI load stays stuck in <see cref="Tex2D.IsLoading"/>.
        /// </summary>
        public static void InvalidateGuiTexture(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                return;
            string key = NormalizePath(relativePath) + "\0gui";
            _texCache.TryRemove(key, out _);
        }

        /// <summary>
        /// Drop retained CPU RGBA mirrors for cached textures that already have a GPU image.
        /// Call when entering Test Project / play so the open scene does not keep multi-GB copies.
        /// </summary>
        public static void ReleaseRetainedTextureCpuPixels()
        {
            foreach (var tex in _texCache.Values)
            {
                try
                {
                    if (tex == null)
                        continue;
                    if (tex.VulkanTexture != null || tex.HalTexture != null)
                        tex.ReleaseRetainedCpuPixels();
                }
                catch { /* ignore */ }
            }
        }

        /// <summary>
        /// Loads a texture from the given path, checking VFS first, then resolving against the project directory.
        /// Throws <see cref="ImageLoadException"/> if the source file is missing or cannot be decoded.
        /// </summary>
        /// <param name="forGuiPreview">
        /// When true, returns a GUI-only cache entry (<see cref="Tex2D.IsGuiPreview"/>) so HUD/UI
        /// loads do not mutate material textures that share the same path.
        /// </param>
        /// <param name="applyTextureQuality">
        /// When true (3D model / material maps), cooks and loads via <see cref="EngineSettings.TextureQuality"/>.
        /// GUI and particle textures should leave this false so they keep inherent resolution.
        /// </param>
        public static Tex2D LoadTexture(string relativePath, bool forGuiPreview = false, bool applyTextureQuality = false)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new ImageLoadException(relativePath, "Required image path is empty.");

            // GUI preview never applies model texture quality.
            if (forGuiPreview)
                applyTextureQuality = false;

            string normalizedPath = NormalizePath(relativePath);
            TextureQuality? requiredQuality = applyTextureQuality
                ? EngineSettings.Current.TextureQuality
                : null;
            // Non-model loads only reuse Ultra caches; quality-scaled .tex stays for materials.
            TextureQuality? diskRequiredQuality = applyTextureQuality
                ? requiredQuality
                : TextureQuality.Ultra;

            // Separate cache entries so model (quality-scaled) and GUI/particle (full-res) never share.
            // Quality tier is not part of the key — RebuildQualityScaledTextures updates these in place.
            string cacheKey = forGuiPreview
                ? normalizedPath + "\0gui"
                : applyTextureQuality
                    ? normalizedPath + "\0tq"
                    : normalizedPath;

            if (_texCache.TryGetValue(cacheKey, out var cachedTex))
            {
                // A prior decode failure leaves a 1×1 transparent placeholder forever under this key.
                // Drop it so the next request can reload (GUI TitleScreen etc. after a bad Ultra/.tex miss).
                if (!cachedTex.IsLoading && cachedTex.Width <= 1 && cachedTex.Height <= 1)
                {
                    _texCache.TryRemove(cacheKey, out _);
                }
                else
                {
                    return cachedTex;
                }
            }

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Requesting Texture: {relativePath} (Normalized: {normalizedPath}, GuiPreview: {forGuiPreview}, Quality: {(applyTextureQuality ? requiredQuality.ToString() : "n/a")})");
            ImageLoadException.ThrowIfMissing(relativePath, TextureSourceExists(normalizedPath));

            Tex2D loadingTex = Tex2D.CreateLoading();
            loadingTex.Path = normalizedPath;
            loadingTex.IsGuiPreview = forGuiPreview;
            loadingTex.UsesTextureQuality = applyTextureQuality;
            loadingTex.LoadedTextureQuality = applyTextureQuality ? requiredQuality : null;
            // HUD/menu images do not need mip chains — skip to keep sync GUI upload cheap/reliable.
            if (forGuiPreview)
                loadingTex.GenerateMipmaps = false;
            ResourceLoadTrace.NoteTextureCpu(normalizedPath, 0, 0, 0, forGuiPreview, "request");

            // Prefer on-disk pixels when present. VFS may only have a dataless png stub
            // (index entry, empty payload) which would otherwise poison the GUI cache as 1×1.
            string diskPathEarly = ResolveTextureDiskPath(normalizedPath);
            bool hasDiskImage = !string.IsNullOrEmpty(diskPathEarly) && File.Exists(diskPathEarly);

            // GUI TitleScreen / HUD: decode on the calling thread so IImage can draw immediately.
            // Async Task.Run left menus on a stuck IsLoading / 1×1 placeholder in Test Project.
            long guiT0 = System.Diagnostics.Stopwatch.GetTimestamp();
            if (forGuiPreview
                && TryLoadTexturePixelsFromDisk(normalizedPath, applyQuality: false,
                    TextureQuality.Ultra, diskRequiredQuality,
                    out int guiW, out int guiH, out byte[] guiRgba, out string guiSrc))
            {
                double guiReadMs = System.Diagnostics.Stopwatch.GetElapsedTime(guiT0).TotalMilliseconds;
                loadingTex.SetLoadingData(guiW, guiH, guiRgba);
                _texCache[cacheKey] = loadingTex;
                // Upload + drop CPU mirror immediately so menus do not keep 1536² RGBA twice.
                try
                {
                    loadingTex.EnsureGpuUpload();
                    loadingTex.ReleaseRetainedCpuPixels();
                }
                catch { /* GPU may not be ready yet — IImage.EnsureGpuUpload retries */ }
                Console.WriteLine($"[LoadTiming] GUI texture {normalizedPath} {guiW}x{guiH} via {guiSrc}: read {guiReadMs:F0} ms, upload {System.Diagnostics.Stopwatch.GetElapsedTime(guiT0).TotalMilliseconds - guiReadMs:F0} ms");
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Sync GUI texture: {normalizedPath} ({guiW}x{guiH}) via {guiSrc}");
                return loadingTex;
            }

            // VFS: packed .tex sidecar + optional dataless png/jpg stub under the original key.
            string texKey = GetVfsTexSidecarKey(normalizedPath);
            bool vfsHasImage = FileExistsInVFS(normalizedPath);
            bool vfsHasTex = !string.IsNullOrEmpty(texKey)
                && !texKey.Equals(normalizedPath, StringComparison.OrdinalIgnoreCase)
                && FileExistsInVFS(texKey);

            if ((vfsHasImage || vfsHasTex) && !hasDiskImage)
            {
                bool applyQuality = applyTextureQuality;
                TextureQuality quality = requiredQuality ?? TextureQuality.Ultra;
                System.Threading.Tasks.Task.Run(() => {
                    try
                    {
                        if (TryLoadVfsTexturePixels(normalizedPath, texKey, vfsHasImage, vfsHasTex, applyQuality, quality,
                                out int w, out int h, out byte[] rgba, out string source))
                        {
                            loadingTex.SetLoadingData(w, h, rgba);
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Loaded VFS texture: {normalizedPath} ({w}x{h}) via {source}");
                            return;
                        }

                        // VFS stub/empty — try disk via asset search roots before giving up.
                        if (TryLoadTexturePixelsFromDisk(normalizedPath, applyTextureQuality, requiredQuality ?? TextureQuality.Ultra,
                                diskRequiredQuality, out int dw, out int dh, out byte[] drgba, out string dsrc))
                        {
                            loadingTex.SetLoadingData(dw, dh, drgba);
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] VFS miss → disk texture: {normalizedPath} ({dw}x{dh}) via {dsrc}");
                            return;
                        }

                        MarkTextureLoadFailed(loadingTex, relativePath, "VFS payload was empty or invalid.");
                    }
                    catch (Exception ex)
                    {
                        MarkTextureLoadFailed(loadingTex, relativePath, ex.Message);
                    }
                });

                _texCache[cacheKey] = loadingTex;
                return loadingTex;
            }

            // Otherwise, load from disk as a standard encoded image (PNG/JPG/HDR),
            // preferring a sidecar .tex cache when present at the required quality.
            bool isHDR = normalizedPath.EndsWith(".hdr", StringComparison.OrdinalIgnoreCase);
            string diskPath = hasDiskImage ? diskPathEarly : ResolveTextureDiskPath(normalizedPath);
            bool applyQualityDisk = applyTextureQuality;
            TextureQuality qualityDisk = requiredQuality ?? TextureQuality.Ultra;

            // Non-GUI disk: still async (models/particles). GUI already returned above on success;
            // if we reach here for GUI, disk sync missed — try once more on this thread before async.
            if (forGuiPreview)
            {
                try
                {
                    if (TryLoadTexturePixelsFromDisk(normalizedPath, applyQualityDisk, qualityDisk, diskRequiredQuality,
                            out int outW, out int outH, out byte[] pixels, out string source))
                    {
                        loadingTex.SetLoadingData(outW, outH, pixels);
                        _texCache[cacheKey] = loadingTex;
                        try
                        {
                            loadingTex.EnsureGpuUpload();
                            loadingTex.ReleaseRetainedCpuPixels();
                        }
                        catch { /* retry on draw */ }
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Sync GUI texture (retry): {normalizedPath} ({outW}x{outH}) via {source}");
                        return loadingTex;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ResourceManager] Sync GUI texture failed: {normalizedPath} — {ex.Message}");
                }
            }

            System.Threading.Tasks.Task.Run(() => {
                try
                {
                    if (TryLoadTexturePixelsFromDisk(normalizedPath, applyQualityDisk, qualityDisk, diskRequiredQuality,
                            out int outW, out int outH, out byte[] pixels, out string source))
                    {
                        loadingTex.SetLoadingData(outW, outH, pixels);
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Successfully background loaded texture: {normalizedPath} ({outW}x{outH}) via {source}");
                        return;
                    }

                    // HDR float path (not handled by TryLoadTexturePixelsFromDisk RGBA helper).
                    if (isHDR)
                    {
                        byte[]? diskData = LoadVFileData(normalizedPath);
                        if ((diskData == null || diskData.Length == 0)
                            && !string.IsNullOrEmpty(diskPath)
                            && File.Exists(diskPath))
                        {
                            diskData = File.ReadAllBytes(diskPath);
                        }
                        if (diskData != null && diskData.Length > 0)
                        {
                            using var ms = new MemoryStream(diskData);
                            var image = StbImageSharp.ImageResultFloat.FromStream(ms, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
                            loadingTex.SetLoadingData(image.Width, image.Height, image.Data);
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Successfully background loaded HDR: {normalizedPath} ({image.Width}x{image.Height})");
                            return;
                        }
                    }

                    MarkTextureLoadFailed(loadingTex, relativePath, "File data was empty.");
                }
                catch (Exception ex)
                {
                    MarkTextureLoadFailed(loadingTex, relativePath, ex.Message);
                }
            });
            _texCache[cacheKey] = loadingTex;
            return loadingTex;
        }

        /// <summary>
        /// Loads RGBA8 pixels from .tex sidecar or PNG/JPG on disk (project + parent-of-game roots).
        /// </summary>
        private static bool TryLoadTexturePixelsFromDisk(
            string normalizedPath,
            bool applyQuality,
            TextureQuality quality,
            TextureQuality? diskRequiredQuality,
            out int width,
            out int height,
            out byte[] rgba,
            out string source)
        {
            width = 0;
            height = 0;
            rgba = Array.Empty<byte>();
            source = "";

            string diskPath = ResolveTextureDiskPath(normalizedPath);
            if (string.IsNullOrEmpty(diskPath) || !File.Exists(diskPath))
                return false;

            bool isHDR = normalizedPath.EndsWith(".hdr", StringComparison.OrdinalIgnoreCase);
            if (isHDR)
                return false;

            if (TexDiskCache.TryLoad(diskPath, out width, out height, out rgba, diskRequiredQuality))
            {
                if (!applyQuality)
                    EnsureOpaqueAlphaIfFullyTransparent(rgba);
                source = $".tex/{diskRequiredQuality}";
                return true;
            }

            byte[]? diskData = null;
            try { diskData = File.ReadAllBytes(diskPath); }
            catch { return false; }
            if (diskData == null || diskData.Length == 0)
                return false;

            using var ms = new MemoryStream(diskData);
            var image = ImageResult.FromStream(ms, ColorComponents.RedGreenBlueAlpha);
            if (image == null)
                return false;

            if (applyQuality)
            {
                rgba = TexDiskCache.CookRgba8(image.Data, image.Width, image.Height, quality, out width, out height);
                TexDiskCache.SaveAsync(diskPath, image.Width, image.Height, image.Data, quality);
                source = $"decoded+{quality}";
            }
            else
            {
                width = image.Width;
                height = image.Height;
                rgba = image.Data;
                // 24bpp PNG via Stb should already be opaque; if every A is 0 the SrcAlpha UI
                // path draws nothing (TitleScreen black while text still shows).
                EnsureOpaqueAlphaIfFullyTransparent(rgba);
                TexDiskCache.SaveAsync(diskPath, image.Width, image.Height, image.Data, TextureQuality.Ultra);
                source = "decoded";
            }
            return width > 0 && height > 0 && rgba.Length > 0;
        }

        /// <summary>If an RGBA buffer is fully A=0, force A=255 (opaque). No-op when any texel has alpha.</summary>
        private static void EnsureOpaqueAlphaIfFullyTransparent(byte[] rgba)
        {
            if (rgba == null || rgba.Length < 4 || (rgba.Length & 3) != 0)
                return;
            for (int i = 3; i < rgba.Length; i += 4)
            {
                if (rgba[i] != 0)
                    return;
            }
            for (int i = 3; i < rgba.Length; i += 4)
                rgba[i] = 255;
        }

        private static string ResolveTextureDiskPath(string normalizedPath)
        {
            string? physical = ResolvePhysicalAssetPath(normalizedPath);
            if (!string.IsNullOrEmpty(physical) && File.Exists(physical))
                return physical;

            string diskPath = GetPath(normalizedPath);
            if (File.Exists(diskPath))
                return diskPath;

            foreach (string candidate in EnumerateProjectRelativePathCandidates(normalizedPath))
            {
                foreach (string root in GetAssetSearchRoots())
                {
                    string alt = Path.Combine(root, candidate);
                    if (File.Exists(alt))
                        return alt;
                }
            }

            return diskPath;
        }

        private static bool TryLoadVfsTexturePixels(
            string normalizedPath,
            string texKey,
            bool vfsHasImage,
            bool vfsHasTex,
            bool applyTextureQuality,
            TextureQuality quality,
            out int width,
            out int height,
            out byte[] rgba,
            out string source)
        {
            width = 0;
            height = 0;
            rgba = Array.Empty<byte>();
            source = "";

            // Model textures: prefer matching-quality .tex.
            if (applyTextureQuality && vfsHasTex)
            {
                byte[]? texData = LoadVFileData(texKey);
                if (texData != null
                    && texData.Length > 0
                    && TexDiskCache.TryLoadFromBytes(texData, out width, out height, out rgba, out TextureQuality cachedQuality)
                    && cachedQuality == quality)
                {
                    source = $".tex/{quality}";
                    return true;
                }
            }

            // Full original image when present (GUI / particle / quality mismatch rebuild).
            if (vfsHasImage)
            {
                byte[]? imageData = LoadVFileData(normalizedPath);
                if (imageData != null && imageData.Length > 0)
                {
                    if (TexDiskCache.TryLoadFromBytes(imageData, out width, out height, out rgba, out TextureQuality embeddedQuality))
                    {
                        if (!applyTextureQuality || embeddedQuality == quality)
                        {
                            source = "image-as-tex";
                            return true;
                        }

                        if (applyTextureQuality)
                        {
                            rgba = TexDiskCache.RescaleCookedRgba8(
                                rgba, width, height, embeddedQuality, quality, out width, out height);
                            source = $"image-as-tex→{quality}";
                            return true;
                        }
                    }
                    else
                    {
                        using var ms = new MemoryStream(imageData);
                        var image = ImageResult.FromStream(ms, ColorComponents.RedGreenBlueAlpha);
                        if (image != null)
                        {
                            if (applyTextureQuality)
                            {
                                rgba = TexDiskCache.CookRgba8(image.Data, image.Width, image.Height, quality, out width, out height);
                                source = $"decoded+{quality}";
                            }
                            else
                            {
                                width = image.Width;
                                height = image.Height;
                                rgba = image.Data;
                                source = "decoded";
                            }
                            return true;
                        }
                    }
                }
            }

            // Packed games often only ship one .tex tier. Rescale that buffer to the
            // requested quality so Settings → Texture Quality actually changes pixels.
            if (vfsHasTex)
            {
                byte[]? texData = LoadVFileData(texKey);
                if (texData != null
                    && texData.Length > 0
                    && TexDiskCache.TryLoadFromBytes(texData, out width, out height, out rgba, out TextureQuality cachedQuality))
                {
                    if (!applyTextureQuality || cachedQuality == quality)
                    {
                        source = cachedQuality == quality ? $".tex/{quality}" : ".tex/fallback";
                        return true;
                    }

                    rgba = TexDiskCache.RescaleCookedRgba8(
                        rgba, width, height, cachedQuality, quality, out width, out height);
                    source = $".tex/{cachedQuality}→{quality}";
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Re-cooks every quality-managed texture to the current <see cref="EngineSettings.TextureQuality"/>
        /// in-place so materials keep their <see cref="Tex2D"/> references.
        /// Also walks <paramref name="graph"/> mesh materials so scene models pick up the new tier
        /// even if a Tex2D was not registered under the expected cache key.
        /// </summary>
        public static void RebuildQualityScaledTextures(GameGraph? graph = null)
        {
            var job = BeginQualityScaledTextureRebuild(graph);
            while (!job.IsComplete)
                job.Tick(int.MaxValue);
        }

        /// <summary>
        /// Starts a chunkable texture-quality rebuild (for Settings Apply progress UI).
        /// Call <see cref="QualityScaledTextureRebuild.Tick"/> each frame until <see cref="QualityScaledTextureRebuild.IsComplete"/>.
        /// </summary>
        public static QualityScaledTextureRebuild BeginQualityScaledTextureRebuild(GameGraph? graph = null)
        {
            TextureQuality quality = EngineSettings.Current.TextureQuality;
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Rebuilding model textures for TextureQuality={quality}");

            var list = new List<Tex2D>(256);
            var seen = new HashSet<Tex2D>();

            foreach (var kv in _texCache.ToArray())
            {
                if (kv.Key.IndexOf("\0gui", StringComparison.Ordinal) >= 0)
                    continue;

                Tex2D tex = kv.Value;
                if (tex == null || string.IsNullOrEmpty(tex.Path))
                    continue;
                if (!tex.UsesTextureQuality && tex.LoadedTextureQuality == null && kv.Key.IndexOf("\0tq", StringComparison.Ordinal) < 0)
                    continue;

                if (!seen.Add(tex))
                    continue;
                list.Add(tex);
            }

            if (graph != null)
            {
                foreach (var root in graph.Roots)
                    CollectMaterialTexturesInNode(root, seen, list);
            }

            return new QualityScaledTextureRebuild(list, quality);
        }

        private static void CollectMaterialTexturesInNode(GraphNode node, HashSet<Tex2D> seen, List<Tex2D> list)
        {
            foreach (var comp in node.Components)
            {
                if (comp is StaticMeshComponent sm)
                    CollectMaterialTextures(sm.Material, seen, list);
                else if (comp is SkeletalMeshComponent sk)
                    CollectMaterialTextures(sk.Material, seen, list);
            }

            foreach (var child in node.Children.OfType<GraphNode>())
                CollectMaterialTexturesInNode(child, seen, list);
        }

        private static void CollectMaterialTextures(Material? mat, HashSet<Tex2D> seen, List<Tex2D> list)
        {
            if (mat == null)
                return;

            void Consider(Tex2D? tex)
            {
                if (tex == null || string.IsNullOrEmpty(tex.Path) || tex.IsGuiPreview)
                    return;
                if (!seen.Add(tex))
                    return;
                tex.UsesTextureQuality = true;
                list.Add(tex);
            }

            if (mat is MaterialPBR pbr)
            {
                Consider(pbr.AlbedoMap);
                Consider(pbr.NormalMap);
                Consider(pbr.MetallicMap);
                Consider(pbr.RoughnessMap);
                Consider(pbr.AOMap);
                Consider(pbr.EmissiveMap);
                Consider(pbr.HeightMap);
                Consider(pbr.LightmapMap);
            }
            else if (mat is MaterialSimple simple)
            {
                Consider(simple.DiffuseTexture);
                Consider(simple.NormalMap);
            }
            else if (mat is UserMaterial userMat)
            {
                foreach (var kvp in userMat.Textures)
                    Consider(kvp.Value);
            }
        }

        /// <summary>Chunkable quality-tier texture reload for Settings Apply progress.</summary>
        public sealed class QualityScaledTextureRebuild
        {
            private readonly List<Tex2D> _textures;
            private readonly TextureQuality _quality;
            private int _index;
            private int _rebuilt;

            internal QualityScaledTextureRebuild(List<Tex2D> textures, TextureQuality quality)
            {
                _textures = textures;
                _quality = quality;
            }

            public bool IsComplete => _index >= _textures.Count;
            public int Total => _textures.Count;
            public int Done => _index;
            public float Progress01 => Total <= 0 ? 1f : Math.Clamp(Done / (float)Total, 0f, 1f);

            /// <summary>Reload up to <paramref name="maxItems"/> textures. Returns true when finished.</summary>
            public bool Tick(int maxItems)
            {
                if (IsComplete)
                    return true;

                int end = Math.Min(_textures.Count, _index + Math.Max(1, maxItems));
                for (; _index < end; _index++)
                {
                    if (TryReloadTexturePixelsInPlace(_textures[_index], _quality))
                        _rebuilt++;
                }

                if (IsComplete)
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Quality rebuild finished: {_rebuilt} texture(s) at {_quality}");
                return IsComplete;
            }
        }

        private static int RebuildMaterialTexturesInNode(GraphNode node, TextureQuality quality, HashSet<Tex2D> seen)
        {
            int rebuilt = 0;
            foreach (var comp in node.Components)
            {
                if (comp is StaticMeshComponent sm)
                    rebuilt += RebuildMaterialTextures(sm.Material, quality, seen);
                else if (comp is SkeletalMeshComponent sk)
                    rebuilt += RebuildMaterialTextures(sk.Material, quality, seen);
            }

            foreach (var child in node.Children.OfType<GraphNode>())
                rebuilt += RebuildMaterialTexturesInNode(child, quality, seen);

            return rebuilt;
        }

        private static int RebuildMaterialTextures(Material? mat, TextureQuality quality, HashSet<Tex2D> seen)
        {
            if (mat == null)
                return 0;

            int rebuilt = 0;
            void Consider(Tex2D? tex)
            {
                if (tex == null || string.IsNullOrEmpty(tex.Path) || tex.IsGuiPreview)
                    return;
                if (!seen.Add(tex))
                    return;

                // Scene model maps with a source path are quality-managed going forward.
                tex.UsesTextureQuality = true;
                if (TryReloadTexturePixelsInPlace(tex, quality))
                    rebuilt++;
            }

            if (mat is MaterialPBR pbr)
            {
                Consider(pbr.AlbedoMap);
                Consider(pbr.NormalMap);
                Consider(pbr.MetallicMap);
                Consider(pbr.RoughnessMap);
                Consider(pbr.AOMap);
                Consider(pbr.EmissiveMap);
                Consider(pbr.HeightMap);
                Consider(pbr.LightmapMap);
            }
            else if (mat is MaterialSimple simple)
            {
                Consider(simple.DiffuseTexture);
                Consider(simple.NormalMap);
            }
            else if (mat is UserMaterial userMat)
            {
                foreach (var kvp in userMat.Textures)
                    Consider(kvp.Value);
            }

            return rebuilt;
        }

        private static bool TryReloadTexturePixelsInPlace(Tex2D tex, TextureQuality quality)
        {
            if (tex.LoadedTextureQuality == quality && !tex.IsLoading && tex.Width > 1)
            {
                // Already at the requested tier (still mark managed).
                tex.UsesTextureQuality = true;
                tex.LoadedTextureQuality = quality;
                return false;
            }

            string normalizedPath = NormalizePath(tex.Path!);
            string diskPath = ResolveTextureDiskPath(normalizedPath);

            // Prefer original image on disk so we can re-scale from full resolution.
            if (!string.IsNullOrEmpty(diskPath) && File.Exists(diskPath)
                && !diskPath.EndsWith(".hdr", StringComparison.OrdinalIgnoreCase))
            {
                // Never reuse a .tex that was cooked for a different quality — decode source and recook.
                if (TexDiskCache.TryLoad(diskPath, out int cacheW, out int cacheH, out byte[] cacheRgba, quality))
                {
                    tex.UsesTextureQuality = true;
                    tex.LoadedTextureQuality = quality;
                    tex.InvalidateGpu();
                    tex.SetLoadingData(cacheW, cacheH, cacheRgba);
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Reloaded .tex at {quality}: {normalizedPath} ({cacheW}x{cacheH})");
                    return true;
                }

                using var fs = File.OpenRead(diskPath);
                var image = ImageResult.FromStream(fs, ColorComponents.RedGreenBlueAlpha);
                if (image == null)
                    return false;

                byte[] pixels = TexDiskCache.CookRgba8(image.Data, image.Width, image.Height, quality, out int outW, out int outH);
                TexDiskCache.Save(diskPath, image.Width, image.Height, image.Data, quality);
                tex.UsesTextureQuality = true;
                tex.LoadedTextureQuality = quality;
                tex.InvalidateGpu();
                tex.SetLoadingData(outW, outH, pixels);
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Recooked texture at {quality}: {normalizedPath} ({image.Width}x{image.Height} → {outW}x{outH})");
                return true;
            }

            string texKey = GetVfsTexSidecarKey(normalizedPath);
            bool vfsHasImage = FileExistsInVFS(normalizedPath);
            bool vfsHasTex = !string.IsNullOrEmpty(texKey)
                && !texKey.Equals(normalizedPath, StringComparison.OrdinalIgnoreCase)
                && FileExistsInVFS(texKey);

            if (TryLoadVfsTexturePixels(normalizedPath, texKey, vfsHasImage, vfsHasTex, applyTextureQuality: true, quality,
                    out int w, out int h, out byte[] rgba, out string source))
            {
                tex.UsesTextureQuality = true;
                tex.LoadedTextureQuality = quality;
                tex.InvalidateGpu();
                tex.SetLoadingData(w, h, rgba);
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Reloaded VFS texture at {quality}: {normalizedPath} ({w}x{h}) via {source}");
                return true;
            }

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Quality rebuild skipped (no source): {tex.Path}");
            return false;
        }

        private static void MarkTextureLoadFailed(Tex2D loadingTex, string relativePath, string reason)
        {
            Console.WriteLine($"[ResourceManager] Texture load failed: {relativePath} — {reason}");
            // 1x1 transparent pixel so consumers stop waiting on IsLoading and draw nothing.
            loadingTex.SetLoadingData(1, 1, new byte[] { 0, 0, 0, 0 });
        }

        /// <summary>
        /// VFS key for a cooked texture sidecar next to an image path (forward-slash normalized).
        /// </summary>
        private static string GetVfsTexSidecarKey(string normalizedImagePath)
        {
            if (string.IsNullOrEmpty(normalizedImagePath))
                return "";
            string? changed = Path.ChangeExtension(normalizedImagePath, ".tex");
            return string.IsNullOrEmpty(changed) ? "" : changed.Replace('\\', '/');
        }

        private static bool TextureSourceExists(string normalizedPath)
        {
            if (FileExistsInVFS(normalizedPath))
                return true;

            string texKey = GetVfsTexSidecarKey(normalizedPath);
            if (!string.IsNullOrEmpty(texKey)
                && !texKey.Equals(normalizedPath, StringComparison.OrdinalIgnoreCase)
                && FileExistsInVFS(texKey))
            {
                return true;
            }

            if (EngineFileExists(normalizedPath))
                return true;

            if (VirtualInstall.IsInstallerRuntime)
            {
                string? installerPath = ResolveInstallerExeRelativePath(normalizedPath);
                return !string.IsNullOrEmpty(installerPath) && File.Exists(installerPath);
            }

            string fullPath = GetPath(normalizedPath);
            if (File.Exists(fullPath))
                return true;

            foreach (string candidate in EnumerateProjectRelativePathCandidates(normalizedPath))
            {
                foreach (string root in GetAssetSearchRoots())
                {
                    if (File.Exists(Path.Combine(root, candidate)))
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Loads a texture and ensures it is queued for Vulkan import/layout transition.
        /// Applies project <see cref="EngineSettings.TextureQuality"/>.
        /// </summary>
        public static Tex2D? LoadMaterialTexture(string relativePath)
        {
            var tex = LoadTexture(relativePath, forGuiPreview: false, applyTextureQuality: true);
            VulkanRTManager.Current?.GetOrImportTexture(tex);
            return tex;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> _modelLoadLocks =
            new System.Collections.Concurrent.ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Returns the cached model prototype (shared meshes/materials). Use for scene
        /// StaticMesh/SkeletalMesh references — do not clone a hierarchy per instance.
        /// Thread-safe; concurrent callers for the same path share one load.
        /// </summary>
        public static ImportedModel? GetSharedModel(string relativePath, Shader? shaderBound = null)
        {
            string normalizedPath = NormalizePath(relativePath);
            if (_modelCache.TryGetValue(normalizedPath, out var cached))
                return cached;

            object gate = _modelLoadLocks.GetOrAdd(normalizedPath, _ => new object());
            lock (gate)
            {
                if (_modelCache.TryGetValue(normalizedPath, out cached))
                    return cached;

                ImportedModel? prototype = LoadModelPrototype(relativePath, normalizedPath, shaderBound);
                if (prototype == null)
                    return null;

                _modelCache[normalizedPath] = prototype;
                return prototype;
            }
        }

        /// <summary>Ensure a model is in the shared cache (for parallel scene prewarm).</summary>
        public static void PreloadModel(string relativePath) => GetSharedModel(relativePath);

        /// <summary>
        /// Loads a 3D model from the given path, checking VFS first, then resolving against the project directory.
        /// Returns a placement clone that shares GPU mesh/material assets with the cached prototype.
        /// Prefer <see cref="GetSharedModel"/> when only mesh/material handles are needed (scene load).
        /// </summary>
        public static ImportedModel? LoadModel(string relativePath, Shader? shaderBound = null)
        {
            var prototype = GetSharedModel(relativePath, shaderBound);
            if (prototype == null)
                return null;
            return CloneImportedModelForPlacement(prototype);
        }

        private static ImportedModel? LoadModelPrototype(string relativePath, string normalizedPath, Shader? shaderBound)
        {
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Requesting Model: {relativePath} (Normalized: {normalizedPath})");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            byte[]? data = LoadVFileData(normalizedPath);
            ImportedModel? model = null;

            try
            {
                string ext = Path.GetExtension(normalizedPath);

                // Cooked-only meshes (e.g. merged/merged001.lfm) — load native cache directly.
                // Do not treat the .lfm as an Assimp source or look for path+".lfm".
                if (ext.Equals(".lfm", StringComparison.OrdinalIgnoreCase))
                {
                    string? lfmDisk = ResolveLfmDiskPath(normalizedPath);
                    if (lfmDisk != null)
                        model = NativeModelCache.Load(lfmDisk, shaderBound);

                    if (model != null)
                    {
                        sw.Stop();
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Loaded cooked .lfm: {normalizedPath} - {sw.Elapsed.TotalMilliseconds:F2}ms");
                        SetModelPathRecursive(model.RootNode, model, normalizedPath);
                        long diskBytes = 0;
                        try { diskBytes = new FileInfo(lfmDisk!).Length; } catch { /* ignore */ }
                        ResourceLoadTrace.NoteModel(normalizedPath, model, diskBytes);
                    }
                    else
                    {
                        Console.WriteLine($"[ResourceManager] FAILED to load cooked .lfm: {normalizedPath}");
                    }
                }
                else
                {
                    string physicalPath = GetPath(normalizedPath);
                    string modelDir = Path.GetDirectoryName(physicalPath) ?? "";
                    string diskCachePath = physicalPath + ".lfm";

                    // Extensionless / missing source: still find project-relative .lfm sidecar
                    // (merged/merged001 → merged/merged001.lfm). GetPath only resolves existing files.
                    if (!File.Exists(diskCachePath))
                    {
                        string? sidecar = ResolveLfmDiskPath(normalizedPath + ".lfm");
                        if (sidecar != null)
                            diskCachePath = sidecar;
                    }

                    // 1. Primary Priority: Local Disk Cache (Ideal for development/iteration)
                    // Skip when source FBX/OBJ is newer than the .lfm (forces Assimp recook below).
                    bool diskSourceExists = File.Exists(physicalPath);
                    bool diskCacheUsable = File.Exists(diskCachePath)
                        && NativeModelCache.IsUsableCacheForSource(diskCachePath, diskSourceExists ? physicalPath : null);
                    if (diskCacheUsable)
                    {
                        model = NativeModelCache.Load(diskCachePath, shaderBound);
                        if (model != null)
                        {
                            sw.Stop();
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Loaded from local disk cache: {normalizedPath} - {sw.Elapsed.TotalMilliseconds:F2}ms");
                        }
                    }
                    else if (File.Exists(diskCachePath) && diskSourceExists)
                    {
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Stale .lfm for {normalizedPath} — will recook from source.");
                    }

                    // 2. Local disk source when cache missing/stale (before VFS so an edited FBX
                    // is not shadowed by an older packed .lfm in engine.content).
                    if (model == null && diskSourceExists && !diskCacheUsable)
                    {
                        model = ModelImporter.Load(physicalPath, shaderBound);
                        if (model != null)
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Successfully loaded disk model: {normalizedPath} (First-Time Cook / Recook)");
                    }

                    // 3. VFS/Content Package (Production / no local source)
                    if (model == null && data != null && FileExistsInVFS(normalizedPath))
                    {
                        using (var ms = new MemoryStream(data))
                        {
                            // Try high-speed Native Induction from packed content
                            model = NativeModelCache.LoadFromStream(ms, shaderBound, normalizedPath);

                            if (model != null)
                            {
                                sw.Stop();
                                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Loaded from content file: {normalizedPath} (Native Induction Path) - {sw.Elapsed.TotalMilliseconds:F2}ms");
                            }
                            else
                            {
                                // Fallback to Assimp Stream Parser (if content is raw)
                                ms.Position = 0;
                                model = ModelImporter.LoadFromStream(ms, ext, modelDir, shaderBound);
                                sw.Stop();
                                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Successfully loaded VFS model: {normalizedPath} (Assimp Fallback Path) - {sw.Elapsed.TotalMilliseconds:F2}ms");
                            }
                        }
                    }
                    else if (model == null && data == null && FileExistsInVFS(normalizedPath))
                    {
                        Console.WriteLine($"[ResourceManager] VFS Lookup Missed for {normalizedPath}. Resource not found in content package.");
                    }

                    // 4. Local disk when cache was usable but Load failed, or no VFS hit
                    if (model == null && diskSourceExists)
                    {
                        model = ModelImporter.Load(physicalPath, shaderBound);
                        if (model != null)
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Successfully loaded disk model: {normalizedPath} (Disk Fallback)");
                    }

                    if (model == null)
                    {
                        bool existsOnDisk = File.Exists(physicalPath) || File.Exists(diskCachePath);
                        bool existsInVfs = FileExistsInVFS(normalizedPath);
                        Console.WriteLine($"[ResourceManager] FAILED to load model: {normalizedPath}. Disk: {existsOnDisk}, VFS: {existsInVfs}, VPath: {_vfsContentPath}");
                    }

                    if (model != null)
                    {
                        SetModelPathRecursive(model.RootNode, model, normalizedPath);
                        long diskBytes = 0;
                        try
                        {
                            if (File.Exists(diskCachePath))
                                diskBytes = new FileInfo(diskCachePath).Length;
                            else if (File.Exists(physicalPath))
                                diskBytes = new FileInfo(physicalPath).Length;
                            else if (data != null)
                                diskBytes = data.Length;
                        }
                        catch { /* ignore */ }
                        ResourceLoadTrace.NoteModel(normalizedPath, model, diskBytes);
                    }
                }
            }
            catch (SkeletalImportException)
            {
                throw;
            }
            catch (MeshOptimizerUnavailableException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ResourceManager] Error loading model {normalizedPath}: {ex.Message}");
            }

            return model;
        }

        /// <summary>
        /// Creates a new scene placement that shares GPU mesh/material assets with the cached prototype.
        /// </summary>
        private static ImportedModel CloneImportedModelForPlacement(ImportedModel prototype)
        {
            var instance = new ImportedModel
            {
                OwnsSharedAssets = false,
                Skeleton = prototype.Skeleton,
                RootNode = CloneGraphNodeHierarchy(prototype.RootNode)
            };
            if (prototype.Skeleton != null)
            {
                var boneNodes = new Dictionary<int, GraphNode>();
                ModelImporter.LinkBoneNodes(instance.RootNode, prototype.Skeleton, boneNodes);
                // Same as PostLoadSetup: one BoneMatrices array for every skinned mesh on this
                // instance. Without this, fpsPistol's 35 meshes each upload 100 slots and the
                // strip-era skin path treated them as independent (and blew CPU/GPU bone work).
                var sharedMatrices = new Matrix4[100];
                for (int i = 0; i < 100; i++) sharedMatrices[i] = Matrix4.Identity;
                ApplyBoneNodesRecursive(instance.RootNode, boneNodes, sharedMatrices);
                FixSkeletalModelRoots(instance.RootNode, instance.RootNode);
            }
            instance.Meshes.AddRange(prototype.Meshes);
            instance.Materials.AddRange(prototype.Materials);
            instance.LoadedTextures.AddRange(prototype.LoadedTextures);
            instance.Animations.AddRange(prototype.Animations);
            instance.RestBindPoses = prototype.RestBindPoses;
            return instance;
        }

        private static GraphNode CloneGraphNodeHierarchy(GraphNode source)
        {
            // Armature LocalRotation getter multiplies Offset — copy the raw animation local
            // into a non-armature clone so rest pose survives LinkBoneNodes.
            Matrix4 srcRot = source.IsArmatureNode
                ? source.GetAnimationLocalRotation()
                : source.LocalRotation;

            var node = new GraphNode
            {
                Name = source.Name,
                LocalPosition = source.LocalPosition,
                LocalScale = source.LocalScale,
                RenderKind = source.RenderKind,
                UseODO = source.UseODO,
                EnvironmentMapping = source.EnvironmentMapping,
                Interaction = source.Interaction,
                InteractionRange = source.InteractionRange,
                InteractionCollision = source.InteractionCollision,
                UseOnce = source.UseOnce,
                DisplayInteraction = source.DisplayInteraction,
                Carryable = source.Carryable,
                Pickupable = source.Pickupable,
                PhysicsType = source.PhysicsType,
                IsStatic = source.IsStatic,
                MovementType = source.MovementType,
                Friction = source.Friction,
                Restitution = source.Restitution
            };
            node.SetLocalRotationFromAnimation(srcRot);

            foreach (var comp in source.Components)
            {
                switch (comp)
                {
                    case StaticMeshComponent sm:
                    {
                        var clone = node.AddComponent<StaticMeshComponent>();
                        clone.Mesh = sm.Mesh;
                        clone.Material = sm.Material;
                        clone.RaytracedMaterial = sm.RaytracedMaterial;
                        clone.ModelPath = sm.ModelPath;
                        clone.MeshIndex = sm.MeshIndex;
                        clone.IsVisible = sm.IsVisible;
                        clone.Queue = sm.Queue;
                        break;
                    }
                    case SkeletalMeshComponent sk:
                    {
                        var clone = node.AddComponent<SkeletalMeshComponent>();
                        clone.Mesh = sk.Mesh;
                        clone.Material = sk.Material;
                        clone.RaytracedMaterial = sk.RaytracedMaterial;
                        clone.ModelPath = sk.ModelPath;
                        clone.MeshIndex = sk.MeshIndex;
                        clone.Skeleton = sk.Skeleton;
                        clone.IsVisible = sk.IsVisible;
                        clone.Queue = sk.Queue;
                        break;
                    }
                    case AnimatorComponent anim:
                    {
                        var clone = node.AddComponent<AnimatorComponent>();
                        clone.Animations.AddRange(anim.Animations);
                        clone.CurrentAnimation = anim.CurrentAnimation;
                        clone.CurrentTime = 0f;
                        // Never let a placement clone auto-play absolute FBX keys — that
                        // corrupts Assimp rest before ViewModelIdlePlayer captures bind.
                        clone.IsPlaying = false;
                        clone.ManualAdvance = true;
                        clone.PlaybackMode = anim.PlaybackMode;
                        break;
                    }
                }
            }

            foreach (var child in source.Children.OfType<GraphNode>())
                node.AddChild(CloneGraphNodeHierarchy(child));

            return node;
        }

        private static void ApplyBoneNodesRecursive(
            GraphNode node,
            Dictionary<int, GraphNode> boneNodes,
            Matrix4[] sharedMatrices)
        {
            foreach (var comp in node.Components)
            {
                if (comp is SkeletalMeshComponent sk)
                {
                    sk.BoneNodes = boneNodes;
                    sk.BoneMatrices = sharedMatrices;
                }
            }

            foreach (var child in node.Children.OfType<GraphNode>())
                ApplyBoneNodesRecursive(child, boneNodes, sharedMatrices);
        }

        private static void FixSkeletalModelRoots(GraphNode node, GraphNode modelRoot)
        {
            foreach (var comp in node.Components)
            {
                if (comp is SkeletalMeshComponent sk)
                    sk.ModelRoot = modelRoot;
            }

            foreach (var child in node.Children.OfType<GraphNode>())
                FixSkeletalModelRoots(child, modelRoot);
        }

        /// <summary>
        /// Loads a Virtual3D scene exported from Blender (.v3d).
        /// </summary>
        public static V3dSceneLoader.V3dLoadResult? LoadV3d(string relativePath)
        {
            string normalizedPath = NormalizePath(relativePath);
            string physicalPath = GetPath(normalizedPath);

            if (!File.Exists(physicalPath))
            {
                Console.WriteLine($"[ResourceManager] V3D file not found: {physicalPath}");
                return null;
            }

            return V3dSceneLoader.Load(physicalPath);
        }

        private static void SetModelPathRecursive(GraphNode node, ImportedModel model, string modelPath)
        {
            if (node == null) return;
            foreach (var comp in node.Components)
            {
                if (comp is StaticMeshComponent sm && sm.Mesh != null)
                {
                    sm.ModelPath = modelPath;
                    sm.MeshIndex = model.Meshes.IndexOf(sm.Mesh);
                }
                else if (comp is SkeletalMeshComponent sk && sk.Mesh != null)
                {
                    sk.ModelPath = modelPath;
                    sk.MeshIndex = model.Meshes.IndexOf(sk.Mesh);
                }
            }
            foreach (var child in node.Children)
            {
                if (child is GraphNode childNode)
                {
                    SetModelPathRecursive(childNode, model, modelPath);
                }
            }
        }

        /// <summary>
        /// Loads a font from the given path, checking VFS first, then resolving against the project directory.
        /// Returns null if the file does not exist.
        /// </summary>
        public static List<string> GetVfsFiles(string folderPath)
        {
            var results = new List<string>();
            string normalizedFolder = NormalizePath(folderPath);
            if (!normalizedFolder.EndsWith("/") && !string.IsNullOrEmpty(normalizedFolder)) 
                normalizedFolder += "/";
            
            foreach (var key in _vfsIndex.Keys)
            {
                if (key.StartsWith(normalizedFolder, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(key);
                }
            }
            return results;
        }

        /// <summary>
        /// Loads a font from the given path, checking VFS first, then resolving against the project directory.
        /// Fonts are cached by path+size — callers must not assume a fresh instance each time.
        /// Returns null if the file does not exist.
        /// </summary>
        public static Font? LoadFont(string relativePath, int size)
        {
            string normalizedPath = NormalizePath(relativePath);
            string cacheKey = normalizedPath + "|" + size.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (_fontCache.TryGetValue(cacheKey, out Font? cached))
                return cached;

            Font? font = null;
            byte[]? vfsData = LoadVFileData(normalizedPath);
            if (vfsData != null)
            {
                font = new Font(vfsData, size);
            }
            else if (VirtualInstall.IsInstallerRuntime)
            {
                throw new FileNotFoundException(
                    $"Required installer font not found in embedded resources: {relativePath}");
            }
            else
            {
                string fullPath = GetPath(normalizedPath);
                if (File.Exists(fullPath))
                    font = new Font(fullPath, size);
                else
                    Console.WriteLine($"Warning: Font not found at {fullPath} or in VFS (Normalized: {normalizedPath})");
            }

            if (font != null)
            {
                font.SourcePath = normalizedPath;
                _fontCache[cacheKey] = font;
            }
            return font;
        }

        /// <summary>
        /// Returns <paramref name="referenceFont"/> if its baked size already matches
        /// <paramref name="pixelSize"/>; otherwise loads/caches the same face at that size.
        /// </summary>
        public static Font? GetFontAtPixelSize(Font? referenceFont, int pixelSize)
        {
            if (referenceFont == null || pixelSize < 1)
                return referenceFont;

            if (Math.Abs(referenceFont.PixelHeight - pixelSize) < 0.51f)
                return referenceFont;

            string? source = referenceFont.SourcePath;
            if (string.IsNullOrWhiteSpace(source))
                source = Virtual3D.World.CurrentScene.Graph?.GuiFontPath;
            if (string.IsNullOrWhiteSpace(source))
                return referenceFont;

            string cacheKey = NormalizePath(source) + "|" + pixelSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (_fontCache.TryGetValue(cacheKey, out Font? cached) && cached != null)
                return cached;

            // Absolute disk path (editor chrome fonts often use full paths).
            if (File.Exists(source))
            {
                var fromDisk = new Font(source, pixelSize);
                fromDisk.SourcePath = source;
                _fontCache[cacheKey] = fromDisk;
                return fromDisk;
            }

            Font? loaded = LoadFont(source, pixelSize);
            return loaded ?? referenceFont;
        }

        /// <summary>
        /// Loads a shader from vertex and fragment source files present in the VFS or on disk.
        /// </summary>
        public static Shader? LoadShader(string vertPath, string fragPath)
        {
            try
            {
                string? vSource = LoadVFileText(vertPath);
                string? fSource = LoadVFileText(fragPath);

                if (string.IsNullOrEmpty(vSource) || string.IsNullOrEmpty(fSource))
                {
                    Console.WriteLine($"[ResourceManager] LoadShader Error: Could not find sources for {vertPath} or {fragPath}");
                    return null;
                }

                return new Shader(vSource, fSource, Path.GetFileNameWithoutExtension(fragPath), true);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ResourceManager] LoadShader Exception: {ex.Message}");
                return null;
            }
        }

        public static UICollection LoadUI(string path, Vector2? targetResolution = null)
        {
            string normalizedPath = NormalizePath(path);
            string physicalPath = GetPath(normalizedPath);
            string? json = null;

            if (File.Exists(physicalPath))
            {
                try
                {
                    json = File.ReadAllText(physicalPath);
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Loaded UI from disk: {physicalPath}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ResourceManager] Error reading UI from disk: {ex.Message}");
                }
            }

            if (string.IsNullOrEmpty(json))
            {
                json = LoadVFileText(path);
                if (!string.IsNullOrEmpty(json))
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Loaded UI from VFS: {path}");
                }
            }

            if (!string.IsNullOrEmpty(json))
            {
                long uiT0 = System.Diagnostics.Stopwatch.GetTimestamp();
                var uiResult = UISerializer.LoadFromJson(json, targetResolution);
                Console.WriteLine($"[LoadTiming] LoadUI {path}: {System.Diagnostics.Stopwatch.GetElapsedTime(uiT0).TotalMilliseconds:F0} ms");
                return uiResult;
            }

            Console.WriteLine($"[ResourceManager] Warning: UI file not found: {path}");
            return new UICollection();
        }

        /// <summary>
        /// Loads a particle effect from a .pfx file, checking the physical disk first (for dev) and then VFS.
        /// </summary>
        public static ParticleEmitter? LoadParticleEffect(string path)
        {
            string normalizedPath = NormalizePath(path);
            string physicalPath = GetPath(normalizedPath);
            string? json = null;

            if (File.Exists(physicalPath))
            {
                try
                {
                    json = File.ReadAllText(physicalPath);
                }
                catch { }
            }

            if (string.IsNullOrEmpty(json))
            {
                json = LoadVFileText(normalizedPath);
            }

            if (!string.IsNullOrEmpty(json))
            {
                return ParticleFXSerializer.Load(json);
            }

            return null;
        }

        /// <summary>
        /// Loads a conversation from a .conv file, checking the physical disk first and then VFS.
        /// </summary>
        public static Conversation? LoadConversation(string path)
        {
            string normalizedPath = NormalizePath(path);
            string physicalPath = GetPath(normalizedPath);
            string? json = null;

            if (File.Exists(physicalPath))
            {
                try
                {
                    json = File.ReadAllText(physicalPath);
                }
                catch { }
            }

            if (string.IsNullOrEmpty(json))
            {
                json = LoadVFileText(normalizedPath);
            }

            if (!string.IsNullOrEmpty(json))
            {
                return Conversation.Load(json);
            }

            return null;
        }

        /// <summary>
        /// Loads a cinematic from a .cine file, checking the physical disk first and then VFS.
        /// </summary>
        public static GameCine? LoadCinematic(string path)
        {
            string normalizedPath = NormalizePath(path);
            string physicalPath = GetPath(normalizedPath);
            string? json = null;

            if (File.Exists(physicalPath))
            {
                try { json = File.ReadAllText(physicalPath); } catch { }
            }

            if (string.IsNullOrEmpty(json))
            {
                json = LoadVFileText(normalizedPath);
            }

            if (!string.IsNullOrEmpty(json))
            {
                return GameCine.Load(json);
            }

            return null;
        }

        /// <summary>
        /// Loads and compiles a material from a .cs script. 
        /// Prioritizes disk, then falls back to VFS content.
        /// </summary>
        public static UserMaterial? LoadMaterial(string path)
        {
            try
            {
                // 1. Get source code (Disk first via updated priority in LoadVFileText -> LoadVFileData)
                string? source = LoadVFileText(path);
                if (string.IsNullOrEmpty(source))
                {
                    Console.WriteLine($"[ResourceManager] LoadMaterial Error: Source not found for '{path}'");
                    return null;
                }

                string normalizedPath = NormalizePath(path);
                string className = Path.GetFileNameWithoutExtension(normalizedPath);

                // 2. Resolve material type — game scripts can share the same class name (e.g. States/test1.cs
                // vs assets/materials/test1.cs), so only accept types that are actually UserMaterial.
                var scriptManager = Virtual3D.Scripting.ScriptManager.Instance;
                Type? type = scriptManager.GetScriptType(className);
                if (type != null && !typeof(UserMaterial).IsAssignableFrom(type))
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Type '{className}' exists in game scripts but is not a UserMaterial. Compiling material from '{normalizedPath}'...");
                    type = null;
                }

                // 3. Compile from source in an isolated assembly (does not replace game-script assembly)
                if (type == null)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Compiling material '{className}' from '{normalizedPath}'...");
                    type = scriptManager.CompileMaterialSource(source, className, normalizedPath);
                }

                if (type != null && typeof(UserMaterial).IsAssignableFrom(type))
                {
                    object? instance = null;
                    
                    // Check which constructor to use
                    var ctors = type.GetConstructors();
                    bool needsShader = ctors.Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(Shader)));

                    if (needsShader)
                    {
                        string vertPath = Path.ChangeExtension(path, ".vert");
                        string fragPath = Path.ChangeExtension(path, ".frag");
                        var shader = LoadShader(vertPath, fragPath);
                        
                        if (shader != null)
                        {
                            instance = Activator.CreateInstance(type, shader);
                        }
                        else
                        {
                            Console.WriteLine($"[ResourceManager] LoadMaterial Error: Required shader not found for {className}");
                            return null;
                        }
                    }
                    else
                    {
                        instance = Activator.CreateInstance(type);
                    }

                    if (instance != null)
                    {
                        var matInstance = (UserMaterial)instance;
                        matInstance.Name = className;
                        matInstance.FilePath = normalizedPath;
                        PrepareUserMaterialForVulkan(matInstance);
                        return matInstance;
                    }
                }
                else
                {
                    Console.WriteLine($"[ResourceManager] LoadMaterial Error: '{className}' is not a valid UserMaterial type.");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ResourceManager] LoadMaterial Exception for '{path}': {ex.Message}");
                if (ex.InnerException != null)
                {
                    Console.WriteLine($"  -> Inner: {ex.InnerException.Message}");
                }
            }

            return null;
        }

        /// <summary>
        /// Strips a legacy template bug that forced custom graph albedo/emissive to white after user code ran.
        /// </summary>
        private static bool TryPatchLegacyResolveFrag(string fragPath)
        {
            string source = File.ReadAllText(fragPath);
            const string legacyOverride = "    albedo = vec3(1.0);\n    emissive = vec3(1.0);\n";
            if (!source.Contains(legacyOverride, StringComparison.Ordinal))
                return false;

            File.WriteAllText(fragPath, source.Replace(legacyOverride, "", StringComparison.Ordinal));
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Patched legacy resolve shader: {fragPath}");
            return true;
        }

        /// <summary>
        /// Resolves a project asset to a real on-disk path. Prefer existing disk files; otherwise
        /// extract from packed VFS into a writable cache (GamePlayer builds).
        /// </summary>
        public static string MaterializeProjectAssetPath(string? pathOrRelative)
        {
            if (string.IsNullOrWhiteSpace(pathOrRelative))
                return "";

            string trimmed = pathOrRelative.Trim().Replace('\\', '/');
            string disk = GetPath(trimmed);
            if (File.Exists(disk))
                return disk;
            if (Path.IsPathRooted(pathOrRelative) && File.Exists(pathOrRelative))
                return Path.GetFullPath(pathOrRelative);

            string vfsKey = ToProjectVfsKey(trimmed);
            byte[]? bytes = LoadVFileData(vfsKey);
            if ((bytes == null || bytes.Length == 0) && !string.Equals(vfsKey, NormalizePath(trimmed), StringComparison.OrdinalIgnoreCase))
                bytes = LoadVFileData(NormalizePath(trimmed));
            if (bytes == null || bytes.Length == 0)
                return "";

            try
            {
                string cacheDir = Path.Combine(VirtualInstall.ResolveWritableCacheDirectory("project_spv"), "materials");
                Directory.CreateDirectory(cacheDir);
                string safeName = vfsKey.Replace('/', '_').Replace('\\', '_');
                string cachePath = Path.Combine(cacheDir, safeName);
                if (!File.Exists(cachePath) || new FileInfo(cachePath).Length != bytes.Length)
                    File.WriteAllBytes(cachePath, bytes);
                return cachePath;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ResourceManager] MaterializeProjectAssetPath failed for '{vfsKey}': {ex.Message}");
                return "";
            }
        }

        /// <summary>Convert an absolute-under-project or relative path to a VFS key (forward slashes).</summary>
        public static string ToProjectVfsKey(string pathOrRelative)
        {
            string trimmed = (pathOrRelative ?? "").Trim().Replace('\\', '/');
            if (string.IsNullOrEmpty(trimmed))
                return "";

            if (!Path.IsPathRooted(trimmed))
                return NormalizePath(trimmed);

            try
            {
                string full = Path.GetFullPath(trimmed);
                foreach (string? root in new[] { ProjectInfo.CurrentProjectPath, GameManager.ProjectPath })
                {
                    if (string.IsNullOrEmpty(root))
                        continue;
                    string rootFull = Path.GetFullPath(root)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                    {
                        string rel = full.Substring(rootFull.Length).TrimStart('\\', '/');
                        return NormalizePath(rel);
                    }
                }
            }
            catch { /* fall through */ }

            return NormalizePath(trimmed);
        }

        /// <summary>
        /// Resolves a custom material SPIR-V path against the project root and compiles .frag when stale or missing.
        /// GamePlayer: loads packed <c>.spv</c> from VFS when loose files are absent.
        /// </summary>
        public static void PrepareUserMaterialForVulkan(UserMaterial material)
        {
            if (!string.IsNullOrEmpty(material.VulkanResolveSpvPath))
            {
                string authored = material.VulkanResolveSpvPath.Replace('\\', '/');
                string fragKey = authored.EndsWith(".frag.spv", StringComparison.OrdinalIgnoreCase)
                    ? authored[..^4]
                    : Path.ChangeExtension(authored, ".frag")?.Replace('\\', '/') ?? "";

                string fragPath = MaterializeProjectAssetPath(fragKey);
                string spvPath = MaterializeProjectAssetPath(authored);

                if (!string.IsNullOrEmpty(fragPath) && File.Exists(fragPath))
                {
                    // Prefer writing SPIR-V beside the frag (editor / Test Project); else beside cache.
                    if (string.IsNullOrEmpty(spvPath) || !File.Exists(spvPath))
                    {
                        spvPath = Path.Combine(
                            Path.GetDirectoryName(fragPath)!,
                            Path.GetFileName(authored.Replace('/', Path.DirectorySeparatorChar)));
                    }

                    bool patched = TryPatchLegacyResolveFrag(fragPath);
                    bool upgraded = MaterialCompiler.TryUpgradeResolveFragForOdo(fragPath);
                    if (!File.Exists(spvPath) || patched || upgraded
                        || File.GetLastWriteTimeUtc(spvPath) < File.GetLastWriteTimeUtc(fragPath))
                    {
                        // CompileShader throws on glslang failure — catch so LoadMaterial still
                        // returns the UserMaterial (otherwise CustomGraph skips resolve → sky hole).
                        try
                        {
                            if (VulkanShaderCompiler.CompileShader(fragPath, spvPath, out string errors))
                            {
                                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Compiled user material shader: {spvPath}");
                            }
                            else
                            {
                                Console.WriteLine(
                                    $"[ResourceManager] Failed to compile user material shader '{fragPath}': {errors}");
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine(
                                $"[ResourceManager] Failed to compile user material shader '{fragPath}': {ex.Message}");
                        }
                    }
                }

                if (string.IsNullOrEmpty(spvPath) || !File.Exists(spvPath))
                {
                    Console.WriteLine($"[ResourceManager] User material SPIR-V missing (disk/VFS): {authored}");
                }
                else
                {
                    material.VulkanResolveSpvPath = spvPath;
                }

                VulkanRasterManager.QueueUserMaterialPipelineBuildAll(material);
            }

            EnsureTransparentPathShadowShaders(material);
            EnsureRefractionPathShaders(material);

            if (!string.IsNullOrEmpty(material.VulkanChitSpvPath))
            {
                string chitSpvPath = GetPath(material.VulkanChitSpvPath);
                string rchitPath = chitSpvPath.EndsWith(".rchit.spv", StringComparison.OrdinalIgnoreCase)
                    ? chitSpvPath[..^4]
                    : Path.ChangeExtension(chitSpvPath, ".rchit");

                if (File.Exists(rchitPath))
                {
                    string source = File.ReadAllText(rchitPath);
                    string migrated = MaterialCompiler.MigrateRtChitDescriptorSetToSet2(source);
                    if (!string.Equals(source, migrated, StringComparison.Ordinal))
                    {
                        File.WriteAllText(rchitPath, migrated);
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Migrated RT chit descriptor set 3→2: {rchitPath}");
                    }

                    bool upgradedRt = MaterialCompiler.TryUpgradeRtChitForRtSettings(rchitPath);
                    if (!File.Exists(chitSpvPath) || upgradedRt || File.GetLastWriteTimeUtc(chitSpvPath) < File.GetLastWriteTimeUtc(rchitPath))
                    {
                        if (VulkanShaderCompiler.CompileShader(rchitPath, chitSpvPath, out string errors))
                        {
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Compiled user material chit shader: {chitSpvPath}");
                        }
                        else
                        {
                            Console.WriteLine($"[ResourceManager] Failed to compile user material chit shader '{rchitPath}': {errors}");
                        }
                    }
                }

                material.VulkanChitSpvPath = chitSpvPath;
            }
        }

        /// <summary>
        /// Compiles Transparent Path forward-alpha / colored-shadow siblings next to the resolve shader.
        /// Older exports may lack <see cref="UserMaterial.VulkanShadowColorSpvPath"/>.
        /// </summary>
        private static void EnsureTransparentPathShadowShaders(UserMaterial material)
        {
            string? alphaSpv = material.VulkanForwardAlphaSpvPath;
            if (string.IsNullOrEmpty(alphaSpv) && !string.IsNullOrEmpty(material.VulkanResolveSpvPath))
            {
                string resolve = GetPath(material.VulkanResolveSpvPath);
                string guess = resolve.Replace(".frag.spv", "_alpha.frag.spv", StringComparison.OrdinalIgnoreCase);
                if (!string.Equals(guess, resolve, StringComparison.OrdinalIgnoreCase)
                    && (File.Exists(guess) || File.Exists(guess.EndsWith(".spv", StringComparison.OrdinalIgnoreCase) ? guess[..^4] : guess)))
                {
                    alphaSpv = guess;
                    material.VulkanForwardAlphaSpvPath = guess;
                    material.UsesAlphaBlend = true;
                }
            }

            if (!string.IsNullOrEmpty(alphaSpv))
            {
                string alphaSpvPath = GetPath(alphaSpv);
                string alphaFrag = alphaSpvPath.EndsWith(".spv", StringComparison.OrdinalIgnoreCase)
                    ? alphaSpvPath[..^4]
                    : alphaSpvPath;
                if (File.Exists(alphaFrag)
                    && (!File.Exists(alphaSpvPath) || File.GetLastWriteTimeUtc(alphaSpvPath) < File.GetLastWriteTimeUtc(alphaFrag)))
                {
                    if (VulkanShaderCompiler.CompileShader(alphaFrag, alphaSpvPath, out string alphaErrors))
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Compiled forward alpha shader: {alphaSpvPath}");
                    else
                        Console.WriteLine($"[ResourceManager] Failed to compile forward alpha '{alphaFrag}': {alphaErrors}");
                }
                if (File.Exists(alphaSpvPath))
                {
                    material.VulkanForwardAlphaSpvPath = alphaSpvPath;
                    material.UsesAlphaBlend = true;
                }
            }

            string? shadowSpv = material.VulkanShadowColorSpvPath;
            if (string.IsNullOrEmpty(shadowSpv) && !string.IsNullOrEmpty(material.VulkanForwardAlphaSpvPath))
            {
                string alpha = GetPath(material.VulkanForwardAlphaSpvPath);
                shadowSpv = alpha.Replace("_alpha.frag.spv", "_shadow.frag.spv", StringComparison.OrdinalIgnoreCase);
                if (string.Equals(shadowSpv, alpha, StringComparison.OrdinalIgnoreCase))
                    shadowSpv = null;
            }

            if (string.IsNullOrEmpty(shadowSpv) && !string.IsNullOrEmpty(material.VulkanResolveSpvPath))
            {
                string resolve = GetPath(material.VulkanResolveSpvPath);
                string guess = resolve.Replace(".frag.spv", "_shadow.frag.spv", StringComparison.OrdinalIgnoreCase);
                if (!string.Equals(guess, resolve, StringComparison.OrdinalIgnoreCase))
                    shadowSpv = guess;
            }

            if (string.IsNullOrEmpty(shadowSpv))
                return;

            string shadowSpvPath = GetPath(shadowSpv);
            string shadowFrag = shadowSpvPath.EndsWith(".spv", StringComparison.OrdinalIgnoreCase)
                ? shadowSpvPath[..^4]
                : shadowSpvPath;
            if (File.Exists(shadowFrag)
                && (!File.Exists(shadowSpvPath) || File.GetLastWriteTimeUtc(shadowSpvPath) < File.GetLastWriteTimeUtc(shadowFrag)))
            {
                if (VulkanShaderCompiler.CompileShader(shadowFrag, shadowSpvPath, out string shadowErrors))
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Compiled colored shadow shader: {shadowSpvPath}");
                else
                    Console.WriteLine($"[ResourceManager] Failed to compile colored shadow '{shadowFrag}': {shadowErrors}");
            }

            if (File.Exists(shadowSpvPath))
                material.VulkanShadowColorSpvPath = shadowSpvPath;
        }

        /// <summary>
        /// Compiles Refraction Path sibling shaders next to the resolve shader.
        /// </summary>
        private static void EnsureRefractionPathShaders(UserMaterial material)
        {
            string? refractSpv = material.VulkanRefractionSpvPath;
            if (string.IsNullOrEmpty(refractSpv) && !string.IsNullOrEmpty(material.VulkanResolveSpvPath))
            {
                string resolve = GetPath(material.VulkanResolveSpvPath);
                string guess = resolve.Replace(".frag.spv", "_refract.frag.spv", StringComparison.OrdinalIgnoreCase);
                if (!string.Equals(guess, resolve, StringComparison.OrdinalIgnoreCase)
                    && (File.Exists(guess) || File.Exists(guess.EndsWith(".spv", StringComparison.OrdinalIgnoreCase) ? guess[..^4] : guess)))
                {
                    refractSpv = guess;
                    material.VulkanRefractionSpvPath = guess;
                    material.UsesRefraction = true;
                }
            }

            if (string.IsNullOrEmpty(refractSpv))
                return;

            string refractSpvPath = GetPath(refractSpv);
            string refractFrag = refractSpvPath.EndsWith(".spv", StringComparison.OrdinalIgnoreCase)
                ? refractSpvPath[..^4]
                : refractSpvPath;
            if (File.Exists(refractFrag)
                && (!File.Exists(refractSpvPath) || File.GetLastWriteTimeUtc(refractSpvPath) < File.GetLastWriteTimeUtc(refractFrag)))
            {
                if (VulkanShaderCompiler.CompileShader(refractFrag, refractSpvPath, out string refractErrors))
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Compiled refraction shader: {refractSpvPath}");
                else
                    Console.WriteLine($"[ResourceManager] Failed to compile refraction '{refractFrag}': {refractErrors}");
            }

            string refractVert = refractFrag.EndsWith(".frag", StringComparison.OrdinalIgnoreCase)
                ? string.Concat(refractFrag.AsSpan(0, refractFrag.Length - 5), ".vert")
                : Path.ChangeExtension(refractFrag, ".vert");
            string refractVertSpv = refractVert + ".spv";
            if (File.Exists(refractVert)
                && (!File.Exists(refractVertSpv) || File.GetLastWriteTimeUtc(refractVertSpv) < File.GetLastWriteTimeUtc(refractVert)))
            {
                if (VulkanShaderCompiler.CompileShader(refractVert, refractVertSpv, out string vertErrors))
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Compiled refraction vertex shader: {refractVertSpv}");
                else
                    Console.WriteLine($"[ResourceManager] Failed to compile refraction vert '{refractVert}': {vertErrors}");
            }

            if (File.Exists(refractSpvPath))
            {
                material.VulkanRefractionSpvPath = refractSpvPath;
                material.UsesRefraction = true;
            }
        }

        /// <summary>
        /// Queues GPU texture imports for all textures referenced by a user material. Call on the main thread before rendering.
        /// </summary>
        public static void EnsureUserMaterialTexturesReady(UserMaterial material)
        {
            var rt = VulkanRTManager.Current;
            if (rt == null) return;

            foreach (var tex in material.Textures.Values)
            {
                if (tex != null)
                {
                    rt.GetOrImportTexture(tex);
                }
            }
        }

        /// <summary>
        /// Loads blend space JSON from disk first, then content VFS.
        /// </summary>
        public static string? LoadBlendSpaceJson(string path)
        {
            string normalizedPath = NormalizePath(path);
            string physicalPath = GetPath(normalizedPath);
            string? json = null;

            if (File.Exists(physicalPath))
            {
                try
                {
                    json = File.ReadAllText(physicalPath);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ResourceManager] Disk read error for blend space {path}: {ex.Message}");
                }
            }

            if (string.IsNullOrEmpty(json))
                json = LoadVFileText(normalizedPath);

            return json;
        }

        /// <summary>Relative navigation sidecar path for a scene file (e.g. maps/level.scene → maps/level.navigation).</summary>
        public static string GetNavigationRelativePath(string sceneFilePath)
        {
            return NormalizePath(Path.ChangeExtension(sceneFilePath, ".navigation"));
        }

        /// <summary>
        /// Absolute path for a navigation sidecar on disk, always beside the scene file when possible.
        /// </summary>
        public static string GetNavigationPhysicalPath(string sceneFilePath)
        {
            string relative = GetNavigationRelativePath(sceneFilePath);
            string? sceneDir = Path.GetDirectoryName(sceneFilePath);
            if (!string.IsNullOrEmpty(sceneDir))
                return Path.Combine(sceneDir, Path.GetFileName(relative));

            if (!string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
            {
                return Path.Combine(
                    ProjectInfo.CurrentProjectPath,
                    relative.Replace('/', Path.DirectorySeparatorChar));
            }

            return relative;
        }

        /// <summary>
        /// Loads navigation JSON from local project disk first, then packed content (VFS).
        /// Prefer <see cref="LoadNavigationBytes"/> for binary V3DN sidecars.
        /// </summary>
        public static string? LoadNavigationJson(string path)
        {
            byte[]? bytes = LoadNavigationBytes(path);
            if (bytes == null || bytes.Length == 0)
                return null;
            if (NavigationSerializer.IsBinary(bytes))
                return null;
            return Encoding.UTF8.GetString(bytes);
        }

        /// <summary>
        /// Raw .navigation bytes (binary V3DN or legacy JSON) from disk, then VFS.
        /// </summary>
        public static byte[]? LoadNavigationBytes(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            string normalizedPath = NormalizePath(path);
            byte[]? bytes = TryReadNavigationBytesFromDisk(normalizedPath);
            if (bytes != null)
                return bytes;

            if (Path.IsPathRooted(path))
            {
                bytes = TryReadNavigationBytesFromDisk(path);
                if (bytes != null)
                    return bytes;
            }

            return LoadVFileData(normalizedPath);
        }

        /// <summary>Absolute disk path for a project-relative .navigation file, if writable.</summary>
        public static string? ResolveNavigationDiskPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            string normalizedPath = NormalizePath(path);
            if (Path.IsPathRooted(normalizedPath))
                return File.Exists(normalizedPath) || Directory.Exists(Path.GetDirectoryName(normalizedPath) ?? "")
                    ? normalizedPath
                    : normalizedPath;

            if (string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
                return null;

            return Path.Combine(
                ProjectInfo.CurrentProjectPath,
                normalizedPath.Replace('/', Path.DirectorySeparatorChar));
        }

        private static byte[]? TryReadNavigationBytesFromDisk(string filePath)
        {
            string normalizedPath = NormalizePath(filePath);
            string localPath = Path.IsPathRooted(normalizedPath)
                ? normalizedPath
                : !string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath)
                    ? Path.Combine(
                        ProjectInfo.CurrentProjectPath,
                        normalizedPath.Replace('/', Path.DirectorySeparatorChar))
                    : normalizedPath;

            if (!File.Exists(localPath))
                return null;

            try
            {
                return File.ReadAllBytes(localPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ResourceManager] Disk read error for navigation {filePath}: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Loads a .navigation sidecar and applies it to the scene graph.
        /// </summary>
        public static bool LoadNavigation(GameGraph graph, string path)
        {
            var data = NavigationSerializer.LoadFromPath(path);
            if (data == null)
                return false;

            if (!NavigationSerializer.ApplyToGraph(graph, data))
                return false;

            graph.NavigationPath = NormalizePath(path);
            NavigationSerializer.PersistBinaryUpgradeIfNeeded(path, graph, data);

            OnNavigationLoaded?.Invoke(graph, data);
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] Loaded navigation from: {path}");
            return true;
        }

        /// <summary>Editor hook to sync bake settings / debug overlay after navigation load.</summary>
        public static Action<GameGraph, NavigationSerializer.NavigationData>? OnNavigationLoaded;

        /// <summary>
        /// Prefers <c>.lgraph</c> when the caller passed a bare name or a legacy <c>.json</c> path,
        /// then falls back to the original path (and a <c>.json</c> sibling if they asked for <c>.lgraph</c>).
        /// </summary>
        private static string? TryLoadLogicGraphText(string path)
        {
            string? json = null;
            bool isLgraph = path.EndsWith(LogicGraphSerializer.FileExtension, StringComparison.OrdinalIgnoreCase);

            if (!isLgraph)
            {
                string lgraphPath = LogicGraphSerializer.EnsureExtension(path);
                if (!string.Equals(lgraphPath, path, StringComparison.OrdinalIgnoreCase))
                    json = LoadVFileText(lgraphPath);
            }

            if (string.IsNullOrEmpty(json))
                json = LoadVFileText(path);

            if (string.IsNullOrEmpty(json) && isLgraph)
                json = LoadVFileText(Path.ChangeExtension(path, LogicGraphSerializer.LegacyFileExtension));

            return json;
        }

        /// <summary>
        /// Loads a logic graph from <c>.lgraph</c> (legacy <c>.json</c> still accepted), checking disk first
        /// (including test/graphs/) and then VFS.
        /// </summary>
        public static Virtual3D.UI.EditorGraph? LoadLogicGraph(string path)
        {
            string? json = TryLoadLogicGraphText(path);

            if (string.IsNullOrEmpty(json) && !path.Contains("test/graphs/"))
            {
                string fileName = Path.GetFileName(path);
                json = TryLoadLogicGraphText("test/graphs/" + fileName);
            }

            if (!string.IsNullOrEmpty(json))
            {
                try
                {
                    return Virtual3D.Graphs.LogicGraphSerializer.LoadFromJson(json);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ResourceManager] Error parsing logic graph {path}: {ex.Message}");
                }
            }

            return null;
        }

        /// <summary>
        /// Loads a scene from a .scene file, checking the physical disk first and then VFS.
        /// </summary>
        public static SceneSerializer.LoadSceneResult? LoadScene(GameGraph graph, string path, IGameRenderer? renderer = null, SceneSerializer.SceneLoadOptions? options = null)
        {
            var swTotal = System.Diagnostics.Stopwatch.StartNew();
            string normalizedPath = NormalizePath(path);
            string? physicalPath = ResolvePhysicalAssetPath(normalizedPath);
            string? json = null;

            options?.OnProgress?.Invoke(0.02f, "Reading scene file...");

            var swRead = System.Diagnostics.Stopwatch.StartNew();
            if (!string.IsNullOrEmpty(physicalPath) && File.Exists(physicalPath))
            {
                try
                {
                    json = File.ReadAllText(physicalPath);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ResourceManager] Disk Read Error for scene {path}: {ex.Message}");
                }
            }

            if (string.IsNullOrEmpty(json))
            {
                json = LoadVFileText(normalizedPath);
            }
            swRead.Stop();

            if (!string.IsNullOrEmpty(json))
            {
                // Prefetch RL catalog once so per-node TryFindScriptForClass is O(1).
                var swRl = System.Diagnostics.Stopwatch.StartNew();
                try { VirtualEngine.Resonance.ResonanceSession.Current.EnsureAllProjectScriptsLoaded(); }
                catch (Exception ex) { EngineDiagnostics.PrintError($"[ResourceManager] RL prefetch: {ex.Message}"); }
                swRl.Stop();

                options?.OnProgress?.Invoke(0.06f, "Parsing scene...");
                var swParse = System.Diagnostics.Stopwatch.StartNew();
                var result = SceneSerializer.LoadSceneFromJson(graph, json, renderer, path, options);
                swParse.Stop();
                swTotal.Stop();
                EngineDiagnostics.Print(
                    $"[ResourceManager] LoadScene '{Path.GetFileName(path)}': read {swRead.ElapsedMilliseconds}ms, RL prefetch {swRl.ElapsedMilliseconds}ms, deserialize {swParse.ElapsedMilliseconds}ms, total {swTotal.ElapsedMilliseconds}ms");
                return result;
            }

            return null;
        }

        /// <summary>
        /// Reads <c>SceneName</c> from a .scene JSON without fully deserializing the graph.
        /// </summary>
        public static string? PeekSceneName(string path)
        {
            string? json = TryReadSceneJson(path);
            if (string.IsNullOrEmpty(json))
                return null;

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("SceneName", out var prop)
                    && prop.ValueKind == JsonValueKind.String)
                {
                    string? name = prop.GetString();
                    if (!string.IsNullOrWhiteSpace(name))
                        return name.Trim();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ResourceManager] PeekSceneName failed for '{path}': {ex.Message}");
            }

            return null;
        }

        /// <summary>
        /// Project-relative .scene whose <c>SceneName</c> matches. Used when a save has no stored scene path.
        /// </summary>
        public static string? FindSceneFileByDisplayName(string? sceneName)
        {
            if (string.IsNullOrWhiteSpace(sceneName) || string.IsNullOrEmpty(ProjectInfo.CurrentProjectPath))
                return null;
            if (!Directory.Exists(ProjectInfo.CurrentProjectPath))
                return null;

            string wanted = sceneName.Trim();
            try
            {
                foreach (string file in Directory.EnumerateFiles(ProjectInfo.CurrentProjectPath, "*.scene", SearchOption.AllDirectories))
                {
                    string? name = PeekSceneName(file);
                    if (string.Equals(name?.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
                        return NormalizePath(file);
                }
            }
            catch (Exception ex)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] FindSceneFileByDisplayName: {ex.Message}");
            }

            return null;
        }

        /// <summary>
        /// Display name for loading UI: scene <c>SceneName</c>, else file name without extension.
        /// </summary>
        public static string ResolveSceneDisplayName(string path)
        {
            string? peeked = PeekSceneName(path);
            if (!string.IsNullOrWhiteSpace(peeked))
                return peeked!;

            string file = Path.GetFileNameWithoutExtension(NormalizePath(path));
            return string.IsNullOrWhiteSpace(file) ? "Scene" : file;
        }

        /// <summary>
        /// Reads <c>SceneImage</c> texture path from a .scene JSON without fully deserializing.
        /// </summary>
        public static string? PeekSceneImagePath(string path)
        {
            string? json = TryReadSceneJson(path);
            if (string.IsNullOrEmpty(json))
                return null;

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("SceneImage", out var prop)
                    && prop.ValueKind == JsonValueKind.String)
                {
                    string? img = prop.GetString();
                    if (!string.IsNullOrWhiteSpace(img))
                        return NormalizePath(img.Trim());
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ResourceManager] PeekSceneImagePath failed for '{path}': {ex.Message}");
            }

            return null;
        }

        /// <summary>
        /// Reads <c>SceneScenario</c> from a .scene JSON without fully deserializing.
        /// </summary>
        public static string? PeekSceneScenario(string path)
        {
            string? json = TryReadSceneJson(path);
            if (string.IsNullOrEmpty(json))
                return null;

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("SceneScenario", out var prop)
                    && prop.ValueKind == JsonValueKind.String)
                {
                    string? text = prop.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                        return text;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ResourceManager] PeekSceneScenario failed for '{path}': {ex.Message}");
            }

            return null;
        }

        private static string? TryReadSceneJson(string path)
        {
            string normalizedPath = NormalizePath(path);
            string? physicalPath = ResolvePhysicalAssetPath(normalizedPath);
            if (!string.IsNullOrEmpty(physicalPath) && File.Exists(physicalPath))
            {
                try { return File.ReadAllText(physicalPath); }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ResourceManager] Disk Read Error for scene {path}: {ex.Message}");
                }
            }

            return LoadVFileText(normalizedPath);
        }

        /// <summary>
        /// Finds, loads, and compiles a state dynamically.
        /// </summary>
        public static Virtual3D.States.State? GetState(string name)
        {
            try
            {
                var session = VirtualEngine.Resonance.ResonanceSession.Current;
                if (session.TryFindScriptForClass(name, out var rlPath, out _))
                {
                    if (session.IsRlClassOfKind(name, "GameState"))
                        return new Virtual3D.World.RlGameState(rlPath, name);
                    if (session.IsRlClassOfKind(name, "State"))
                        return new Virtual3D.World.RlState(rlPath, name);
                }
            }
            catch (Exception ex)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ResourceManager] RL state resolve for '{name}': {ex.Message}");
            }

            // 1. Check if type is already loaded in current assemblies
            var scriptManager = Virtual3D.Scripting.ScriptManager.Instance;
            Type? type = scriptManager.GetScriptType(name);
            
            if (type == null)
            {
                type = Type.GetType(name) ??
                       AppDomain.CurrentDomain.GetAssemblies()
                       .Select(a => a.GetType(name) ?? a.GetType("Y.States." + name) ?? a.GetType("Virtual3D.States." + name))
                       .FirstOrDefault(t => t != null);
            }

            // 2. If not found, load source using ResourceManager and compile
            if (type == null)
            {
                string? source = LoadVFileText(name + ".cs");
                if (string.IsNullOrEmpty(source))
                {
                    // Common layout: Code/States/.../SMainMenu.cs
                    string projectDir = ProjectInfo.CurrentProjectPath ?? "";
                    if (!string.IsNullOrEmpty(projectDir))
                    {
                        try
                        {
                            foreach (string file in Directory.GetFiles(projectDir, name + ".cs", SearchOption.AllDirectories))
                            {
                                source = File.ReadAllText(file);
                                break;
                            }
                        }
                        catch { /* ignore */ }
                    }
                }

                if (!string.IsNullOrEmpty(source))
                {
                    Console.WriteLine($"[ResourceManager] State type '{name}' not found. Attempting on-the-fly compilation...");
                    type = scriptManager.AddAndCompileSource(source, name);
                    if (type == null)
                    {
                        string details = string.IsNullOrWhiteSpace(scriptManager.LastCompilationError)
                            ? $"Could not compile state '{name}'."
                            : scriptManager.LastCompilationError;
                        Virtual3D.Scripting.ScriptRuntimeErrors.Present($"State compile failed: {name}", details);
                        return null;
                    }
                }
            }

            if (type != null && typeof(Virtual3D.States.State).IsAssignableFrom(type))
            {
                return (Virtual3D.States.State?)Activator.CreateInstance(type);
            }

            string failDetails = string.IsNullOrWhiteSpace(scriptManager.LastCompilationError)
                ? $"State type '{name}' was not found in the compiled game scripts. List all States in Project Manager / game.info, or ensure Code/States is compiled."
                : scriptManager.LastCompilationError;
            Virtual3D.Scripting.ScriptRuntimeErrors.Present($"GetState failed: {name}", failDetails);
            Console.WriteLine($"[ResourceManager] ERROR: GetState failed to load or compile state '{name}'");
            return null;
        }
    }
}
