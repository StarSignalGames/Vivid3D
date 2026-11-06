using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using Virtual3D.Core;
using Virtual3D.Draw;

namespace Virtual3D.IO
{
    public static class ContentSystem
    {
        /// <summary>
        /// Scans the source directory and packs all files into data.content and data.index in the output directory.
        /// </summary>
        public static void PackDirectory(string sourceDir, string outputDir)
        {
            PackDirectory(sourceDir, outputDir, null);
        }

        /// <summary>
        /// Scans the source directory and packs all files into data.content and data.index with progress reporting.
        /// </summary>
        public static void PackDirectory(string sourceDir, string outputDir, Action<int, int, string>? onProgress)
        {
            PackDirectory(sourceDir, outputDir, onProgress, ContentPackOptions.Plaintext);
        }

        /// <summary>
        /// Packs project content. Use <see cref="ContentPackOptions.Encrypted"/> for shipped game builds.
        /// </summary>
        public static void PackDirectory(string sourceDir, string outputDir, Action<int, int, string>? onProgress, ContentPackOptions? options)
        {
            if (!Directory.Exists(outputDir))
                Directory.CreateDirectory(outputDir);

            // Load project settings (resolution etc.). Embedded .tex sidecars are always Ultra
            // so GamePlayer can rescale down at runtime from the highest resolution.
            EngineSettings.Load(sourceDir);
            string settingsPath = Path.Combine(sourceDir, EngineSettings.FileName);
            if (!File.Exists(settingsPath))
                EngineSettings.Save(sourceDir);

            string contentPath = Path.Combine(outputDir, "data.content");
            string indexPath = Path.Combine(outputDir, "data.index");
            string logPath = Path.Combine(outputDir, "buildlog.txt");

            // GamePlayer only loads packed .spv for custom materials — compile beside GLSL before pack.
            EnsureProjectMaterialSpvMatchesSources(sourceDir);

            var packItems = BuildProjectPackItems(sourceDir, contentPath, indexPath);

            var buildLog = PackItemList(
                packItems,
                contentPath,
                indexPath,
                lastWriteFactory: GetPackItemLastWriteTicks,
                payloadFactory: ReadProjectPackItemPayload,
                options: options ?? ContentPackOptions.Plaintext,
                onProgress: onProgress);

            WriteBuildLog(logPath, buildLog, outputDir, packItems.Count);
        }

        /// <summary>Result of an incremental content pack (Rebuild).</summary>
        public sealed class IncrementalPackResult
        {
            public int Total { get; init; }
            public int Reused { get; init; }
            public int Rebuilt { get; init; }
            public bool FellBackToFull { get; init; }
            public string OutputDir { get; init; } = "";
        }

        /// <summary>
        /// Incremental pack into an existing <paramref name="outputDir"/> that already has
        /// <c>data.content</c> / <c>data.index</c>. Unchanged entries keep their bytes in place;
        /// only changed/new payloads are written (overwrite slot, reuse holes, or append). The
        /// index is rewritten. Falls back to a full <see cref="PackDirectory"/> when the old
        /// pack is missing or incompatible (YPAK version / encrypt mode).
        /// </summary>
        public static IncrementalPackResult PackDirectoryIncremental(
            string sourceDir,
            string outputDir,
            Action<int, int, string>? onProgress,
            ContentPackOptions? options)
        {
            if (!Directory.Exists(outputDir))
                Directory.CreateDirectory(outputDir);

            EngineSettings.Load(sourceDir);
            string settingsPath = Path.Combine(sourceDir, EngineSettings.FileName);
            if (!File.Exists(settingsPath))
                EngineSettings.Save(sourceDir);

            ContentPackOptions packOptions = options ?? ContentPackOptions.Plaintext;
            string contentPath = Path.Combine(outputDir, "data.content");
            string indexPath = Path.Combine(outputDir, "data.index");
            string logPath = Path.Combine(outputDir, "buildlog.txt");

            int wantVersion = packOptions.Encrypt && packOptions.EncryptionKey != null
                && packOptions.EncryptionKey.Length == ContentEncryption.KeySize
                ? ContentEncryption.YpakVersionEncrypted
                : ContentEncryption.YpakVersionPlain;

            if (!TryLoadExistingPackIndex(indexPath, contentPath, wantVersion,
                    out Dictionary<string, YpakEntry> oldEntries, out string? fallbackReason))
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ContentSystem] Incremental pack falling back to full pack: {fallbackReason}");
                PackDirectory(sourceDir, outputDir, onProgress, packOptions);
                var items = BuildProjectPackItems(sourceDir, contentPath, indexPath);
                return new IncrementalPackResult
                {
                    Total = items.Count,
                    Reused = 0,
                    Rebuilt = items.Count,
                    FellBackToFull = true,
                    OutputDir = outputDir
                };
            }

            EnsureProjectMaterialSpvMatchesSources(sourceDir);

            var packItems = BuildProjectPackItems(sourceDir, contentPath, indexPath);
            bool encrypt = wantVersion >= ContentEncryption.YpakVersionEncrypted;
            byte[]? encryptionKey = encrypt ? packOptions.EncryptionKey : null;

            long contentLength;
            try
            {
                contentLength = new FileInfo(contentPath).Length;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ContentSystem] Incremental in-place failed ({ex.Message}); falling back to full pack.");
                PackDirectory(sourceDir, outputDir, onProgress, packOptions);
                return new IncrementalPackResult
                {
                    Total = packItems.Count,
                    Reused = 0,
                    Rebuilt = packItems.Count,
                    FellBackToFull = true,
                    OutputDir = outputDir
                };
            }

            var newPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var kept = new Dictionary<string, YpakEntry>(StringComparer.OrdinalIgnoreCase);
            var dirty = new List<(ProjectPackItem Item, long SourceWrite)>();
            int reused = 0;

            foreach (ProjectPackItem item in packItems)
            {
                string relativePath = item.RelativePath.Replace('\\', '/');
                newPaths.Add(relativePath);
                long sourceWrite = GetPackItemLastWriteTicks(item);

                bool canReuse = oldEntries.TryGetValue(relativePath, out YpakEntry oldEntry)
                    && oldEntry.LastWriteTime == sourceWrite
                    && oldEntry.SizeOnDisk >= 0
                    && oldEntry.Offset >= 0
                    && oldEntry.Offset + (long)oldEntry.SizeOnDisk <= contentLength
                    && (!oldEntry.IsEncrypted
                        || (oldEntry.Nonce != null && oldEntry.Nonce.Length == ContentEncryption.NonceSize
                            && oldEntry.Tag != null && oldEntry.Tag.Length == ContentEncryption.TagSize));

                if (canReuse)
                {
                    kept[relativePath] = oldEntry;
                    reused++;
                }
                else
                {
                    dirty.Add((item, sourceWrite));
                }
            }

            // Free space from removed entries + slots about to be rewritten.
            var free = new List<FreeRegion>();
            foreach (var kv in oldEntries)
            {
                if (kv.Value.SizeOnDisk <= 0 || kv.Value.Offset < 0)
                    continue;
                if (kv.Value.Offset + (long)kv.Value.SizeOnDisk > contentLength)
                    continue;
                if (kept.ContainsKey(kv.Key))
                    continue;
                AddFreeRegion(free, kv.Value.Offset, kv.Value.SizeOnDisk);
            }

            var buildLog = new List<string>();
            var finalByPath = new Dictionary<string, YpakEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in kept)
                finalByPath[kv.Key] = kv.Value;

            int rebuilt = 0;
            string indexTmp = indexPath + ".tmp";
            TryDeleteQuiet(indexTmp);

            try
            {
                using (FileStream contentStream = new FileStream(
                    contentPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                {
                    int dirtyDone = 0;
                    int dirtyTotal = Math.Max(1, dirty.Count);
                    onProgress?.Invoke(0, dirtyTotal, dirty.Count == 0 ? "(no content changes)" : "patching...");

                    foreach (var (item, sourceWrite) in dirty)
                    {
                        dirtyDone++;
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        string relativePath = item.RelativePath.Replace('\\', '/');
                        onProgress?.Invoke(dirtyDone, dirtyTotal, relativePath);

                        StoredPayload cooked = CookStoredPayload(
                            item, relativePath, packOptions, encrypt, encryptionKey);

                        // Prefer overwriting the previous slot when the new blob fits.
                        long writeOffset;
                        bool usedOldSlot = false;
                        if (oldEntries.TryGetValue(relativePath, out YpakEntry prev)
                            && prev.SizeOnDisk >= cooked.Stored.Length
                            && prev.Offset >= 0
                            && prev.Offset + (long)prev.SizeOnDisk <= contentStream.Length)
                        {
                            writeOffset = prev.Offset;
                            usedOldSlot = true;
                            // Slot was reserved in the free list — claim it back, leave slack free.
                            RemoveFreeRegionExact(free, prev.Offset, prev.SizeOnDisk);
                            int slack = prev.SizeOnDisk - cooked.Stored.Length;
                            if (slack > 0)
                                AddFreeRegion(free, prev.Offset + cooked.Stored.Length, slack);
                        }
                        else
                        {
                            if (oldEntries.TryGetValue(relativePath, out YpakEntry relocating)
                                && relocating.SizeOnDisk > 0)
                            {
                                // Already in free list from the removed/dirty pass.
                            }

                            if (cooked.Stored.Length == 0)
                            {
                                writeOffset = 0;
                            }
                            else if (TryAllocFreeRegion(free, cooked.Stored.Length, out writeOffset))
                            {
                                // allocated from hole
                            }
                            else
                            {
                                writeOffset = contentStream.Length;
                                contentStream.SetLength(writeOffset + cooked.Stored.Length);
                            }
                        }

                        if (cooked.Stored.Length > 0)
                        {
                            contentStream.Seek(writeOffset, SeekOrigin.Begin);
                            contentStream.Write(cooked.Stored, 0, cooked.Stored.Length);
                            if (!usedOldSlot && writeOffset + cooked.Stored.Length > contentStream.Length)
                                contentStream.SetLength(writeOffset + cooked.Stored.Length);
                        }

                        sw.Stop();
                        rebuilt++;
                        string buildStatus = string.IsNullOrWhiteSpace(cooked.BuildStatus)
                            ? "patched"
                            : cooked.BuildStatus;
                        buildLog.Add(FormatBuildLogLine(
                            relativePath,
                            cooked.OriginalLength,
                            cooked.Stored.Length,
                            sw.Elapsed.TotalMilliseconds,
                            (cooked.Flags & ContentEncryption.FlagEncrypted) != 0,
                            buildStatus));

                        finalByPath[relativePath] = new YpakEntry
                        {
                            RelativePath = relativePath,
                            Offset = cooked.Stored.Length == 0 ? 0 : writeOffset,
                            SizeOnDisk = cooked.Stored.Length,
                            OriginalSize = cooked.OriginalLength,
                            Flags = cooked.Flags,
                            LastWriteTime = sourceWrite,
                            Nonce = cooked.Nonce,
                            Tag = cooked.Tag,
                        };
                    }

                    // Truncate trailing unused bytes when the last payloads shrank / moved.
                    long maxEnd = 0;
                    foreach (var e in finalByPath.Values)
                    {
                        if (e.SizeOnDisk <= 0)
                            continue;
                        long end = e.Offset + e.SizeOnDisk;
                        if (end > maxEnd)
                            maxEnd = end;
                    }
                    if (maxEnd > 0 && maxEnd < contentStream.Length)
                        contentStream.SetLength(maxEnd);
                }

                // Rewrite index only (small); content was patched in place.
                using (FileStream indexStream = new FileStream(indexTmp, FileMode.Create, FileAccess.Write))
                using (BinaryWriter indexWriter = new BinaryWriter(indexStream, Encoding.UTF8))
                {
                    YpakIndexIO.WriteHeader(indexWriter, wantVersion, packItems.Count);
                    foreach (ProjectPackItem item in packItems)
                    {
                        string relativePath = item.RelativePath.Replace('\\', '/');
                        if (!finalByPath.TryGetValue(relativePath, out YpakEntry entry))
                            throw new InvalidOperationException($"Missing packed entry for '{relativePath}'");
                        YpakIndexIO.WriteEntry(indexWriter, entry, wantVersion);

                        if (kept.ContainsKey(relativePath))
                        {
                            buildLog.Add(FormatBuildLogLine(
                                relativePath,
                                entry.OriginalSize,
                                entry.SizeOnDisk,
                                0,
                                entry.IsEncrypted,
                                "reused-inplace"));
                        }
                    }
                }

                ReplaceFile(indexTmp, indexPath);
            }
            catch (Exception ex)
            {
                TryDeleteQuiet(indexTmp);
                Console.WriteLine(
                    $"[ContentSystem] In-place patch failed ({ex.Message}); falling back to full pack.");
                PackDirectory(sourceDir, outputDir, onProgress, packOptions);
                return new IncrementalPackResult
                {
                    Total = packItems.Count,
                    Reused = 0,
                    Rebuilt = packItems.Count,
                    FellBackToFull = true,
                    OutputDir = outputDir
                };
            }

            buildLog.Insert(0,
                $"# incremental-inplace reused={reused} patched={rebuilt} total={packItems.Count}");
            WriteBuildLog(logPath, buildLog, outputDir, packItems.Count);
            EngineDiagnostics.LogVerbose(
                $"[ContentSystem] Incremental in-place: reused={reused}, patched={rebuilt}, total={packItems.Count} -> {outputDir}");

            return new IncrementalPackResult
            {
                Total = packItems.Count,
                Reused = reused,
                Rebuilt = rebuilt,
                FellBackToFull = false,
                OutputDir = outputDir
            };
        }

        private readonly struct StoredPayload
        {
            public byte[] Stored { get; init; }
            public int OriginalLength { get; init; }
            public byte Flags { get; init; }
            public byte[] Nonce { get; init; }
            public byte[] Tag { get; init; }
            public string? BuildStatus { get; init; }
        }

        private static StoredPayload CookStoredPayload(
            ProjectPackItem item,
            string relativePath,
            ContentPackOptions packOptions,
            bool encrypt,
            byte[]? encryptionKey)
        {
            PayloadReadResult payloadResult = ReadProjectPackItemPayload(item);
            byte[] payload = payloadResult.Payload ?? Array.Empty<byte>();
            int originalLength = payload.Length;
            string ext = Path.GetExtension(relativePath).ToLowerInvariant();

            byte[] storedPayload;
            bool compressed = false;
            if (item.DataLess || payload.Length == 0)
            {
                storedPayload = Array.Empty<byte>();
            }
            else if (packOptions.Compress)
            {
                storedPayload = ContentEncryption.CompressIfBeneficial(payload, ext, out compressed);
            }
            else
            {
                storedPayload = payload;
            }

            byte flags = compressed ? ContentEncryption.FlagCompressed : (byte)0;
            byte[] nonce = Array.Empty<byte>();
            byte[] tag = Array.Empty<byte>();

            if (encrypt && storedPayload.Length > 0)
            {
                var encrypted = ContentEncryption.Encrypt(storedPayload, relativePath, encryptionKey!);
                storedPayload = encrypted.Ciphertext;
                nonce = encrypted.Nonce;
                tag = encrypted.Tag;
                flags |= ContentEncryption.FlagEncrypted;
            }

            return new StoredPayload
            {
                Stored = storedPayload,
                OriginalLength = originalLength,
                Flags = flags,
                Nonce = nonce,
                Tag = tag,
                BuildStatus = payloadResult.BuildStatus
            };
        }

        private struct FreeRegion
        {
            public long Offset;
            public int Size;
        }

        private static void AddFreeRegion(List<FreeRegion> free, long offset, int size)
        {
            if (size <= 0 || offset < 0)
                return;

            free.Add(new FreeRegion { Offset = offset, Size = size });
            free.Sort((a, b) => a.Offset.CompareTo(b.Offset));

            // Merge adjacent / overlapping.
            for (int i = 0; i < free.Count - 1;)
            {
                FreeRegion a = free[i];
                FreeRegion b = free[i + 1];
                long aEnd = a.Offset + a.Size;
                if (b.Offset <= aEnd)
                {
                    long newEnd = Math.Max(aEnd, b.Offset + b.Size);
                    free[i] = new FreeRegion { Offset = a.Offset, Size = (int)(newEnd - a.Offset) };
                    free.RemoveAt(i + 1);
                }
                else
                {
                    i++;
                }
            }
        }

        private static void RemoveFreeRegionExact(List<FreeRegion> free, long offset, int size)
        {
            if (size <= 0)
                return;

            for (int i = 0; i < free.Count; i++)
            {
                FreeRegion r = free[i];
                long rEnd = r.Offset + r.Size;
                long cutEnd = offset + size;
                if (cutEnd <= r.Offset || offset >= rEnd)
                    continue;

                free.RemoveAt(i);

                // Left remainder
                if (offset > r.Offset)
                    AddFreeRegion(free, r.Offset, (int)(offset - r.Offset));
                // Right remainder
                if (cutEnd < rEnd)
                    AddFreeRegion(free, cutEnd, (int)(rEnd - cutEnd));
                return;
            }
        }

        private static bool TryAllocFreeRegion(List<FreeRegion> free, int size, out long offset)
        {
            offset = 0;
            if (size <= 0)
                return false;

            for (int i = 0; i < free.Count; i++)
            {
                FreeRegion r = free[i];
                if (r.Size < size)
                    continue;

                offset = r.Offset;
                free.RemoveAt(i);
                int rem = r.Size - size;
                if (rem > 0)
                    AddFreeRegion(free, r.Offset + size, rem);
                return true;
            }

            return false;
        }

        private static long GetPackItemLastWriteTicks(ProjectPackItem item)
        {
            // Dataless stubs track the source image mtime so incremental rebuild can reuse them.
            if (string.IsNullOrEmpty(item.SourcePath) || !File.Exists(item.SourcePath))
                return item.DataLess ? 0L : DateTime.UtcNow.Ticks;
            return File.GetLastWriteTimeUtc(item.SourcePath).Ticks;
        }

        private static bool TryLoadExistingPackIndex(
            string indexPath,
            string contentPath,
            int wantVersion,
            out Dictionary<string, YpakEntry> entries,
            out string? fallbackReason)
        {
            entries = new Dictionary<string, YpakEntry>(StringComparer.OrdinalIgnoreCase);
            fallbackReason = null;

            if (!File.Exists(indexPath) || !File.Exists(contentPath))
            {
                fallbackReason = "missing data.content/data.index";
                return false;
            }

            try
            {
                using var fs = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var br = new BinaryReader(fs, Encoding.UTF8);
                var (version, fileCount) = YpakIndexIO.ReadHeader(br);
                if (version != wantVersion)
                {
                    fallbackReason = $"YPAK version {version} != wanted {wantVersion}";
                    return false;
                }

                for (int i = 0; i < fileCount; i++)
                {
                    var entry = YpakIndexIO.ReadEntry(br, version);
                    entries[entry.RelativePath] = entry;
                }

                return true;
            }
            catch (Exception ex)
            {
                fallbackReason = ex.Message;
                entries.Clear();
                return false;
            }
        }

        private static void ReplaceFile(string sourceTemp, string destination)
        {
            if (File.Exists(destination))
            {
                try
                {
                    File.Replace(sourceTemp, destination, null);
                    return;
                }
                catch
                {
                    File.Delete(destination);
                }
            }

            File.Move(sourceTemp, destination);
        }

        private static void TryDeleteQuiet(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch { /* ignore */ }
        }

        private readonly struct ProjectPackItem
        {
            /// <summary>Physical file to read (ignored when <see cref="DataLess"/>).</summary>
            public string SourcePath { get; init; }
            /// <summary>VFS key stored in the index (project-relative, forward slashes).</summary>
            public string RelativePath { get; init; }
            /// <summary>Index-only stub so original png/jpg paths resolve; payload is empty.</summary>
            public bool DataLess { get; init; }
        }

        /// <summary>
        /// Builds pack entries. Cookable images are decoded and written to a build-local Ultra
        /// <c>.tex</c> cache (same WxH as the PNG/JPG). Project sidecars are never packed —
        /// they may be Mid/Low from the editor Texture Quality setting.
        /// </summary>
        private static List<ProjectPackItem> BuildProjectPackItems(string sourceDir, string contentPath, string indexPath)
        {
            var items = new List<ProjectPackItem>();
            var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? outputDir = Path.GetDirectoryName(contentPath);
            string packTexRoot = string.IsNullOrEmpty(outputDir)
                ? Path.Combine(Path.GetTempPath(), "Virtual3DPackTex")
                : Path.Combine(outputDir, ".pack_tex_cache");

            foreach (string file in EnumerateProjectPackCandidateFiles(sourceDir))
            {
                if (!IsProjectPackableFile(file, contentPath, indexPath))
                    continue;

                string ext = Path.GetExtension(file);
                if (TexDiskCache.IsCookableImageExtension(ext))
                {
                    string relativeImage = GetRelativePath(file, sourceDir).Replace('\\', '/');
                    string relativeTex = Path.ChangeExtension(relativeImage, ".tex")?.Replace('\\', '/') ?? string.Empty;
                    string? texPhysical = CookFullResolutionPackTex(file, relativeImage, packTexRoot);

                    if (!string.IsNullOrEmpty(relativeTex)
                        && !string.IsNullOrEmpty(texPhysical)
                        && File.Exists(texPhysical))
                    {
                        if (included.Add(relativeTex))
                        {
                            items.Add(new ProjectPackItem
                            {
                                SourcePath = texPhysical,
                                RelativePath = relativeTex,
                                DataLess = false
                            });
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ContentSystem] Packing {relativeTex} (full-res pack cache)");
                        }

                        if (included.Add(relativeImage))
                        {
                            items.Add(new ProjectPackItem
                            {
                                SourcePath = file,
                                RelativePath = relativeImage,
                                DataLess = true
                            });
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ContentSystem] Packing {relativeImage} (dataless stub → {relativeTex})");
                        }
                        continue;
                    }

                    if (included.Add(relativeImage))
                    {
                        items.Add(new ProjectPackItem
                        {
                            SourcePath = file,
                            RelativePath = relativeImage,
                            DataLess = false
                        });
                        Console.WriteLine($"[ContentSystem] Packing {relativeImage} (raw image — pack .tex cook failed)");
                    }
                    continue;
                }

                string relative = GetRelativePath(file, sourceDir).Replace('\\', '/');
                if (included.Add(relative))
                {
                    items.Add(new ProjectPackItem
                    {
                        SourcePath = file,
                        RelativePath = relative,
                        DataLess = false
                    });
                }
            }

            return items;
        }

        private static PayloadReadResult ReadProjectPackItemPayload(ProjectPackItem item)
        {
            if (item.DataLess)
            {
                return new PayloadReadResult
                {
                    Payload = Array.Empty<byte>(),
                    BuildStatus = "dataless-stub"
                };
            }

            return ReadProjectPayload(item.SourcePath, item.RelativePath);
        }

        /// <summary>
        /// Force-rebuild engine.content from local shader sources (compile + pack).
        /// </summary>
        public static void RebuildEngineContent(string exeDir)
        {
            string dataDir = Path.Combine(exeDir, "data");
            Directory.CreateDirectory(dataDir);
            string contentPath = Path.Combine(dataDir, "engine.content");
            string indexPath = Path.Combine(dataDir, "engine.index");
            if (File.Exists(contentPath)) File.Delete(contentPath);
            if (File.Exists(indexPath)) File.Delete(indexPath);
            PackEngineFolders(exeDir, contentPath, indexPath);
            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ContentSystem] engine.content rebuilt at {contentPath}");
        }

        public static void CheckAndBuildEngineContent(string exeDir)
        {
            string dataDir = Path.Combine(exeDir, "data");
            string contentPath = Path.Combine(dataDir, "engine.content");
            string indexPath = Path.Combine(dataDir, "engine.index");

            string editorDir = Path.Combine(exeDir, "editor");
            string? shadersDir = ResolvePackableShadersDir(exeDir);

            if (!Directory.Exists(editorDir) && string.IsNullOrEmpty(shadersDir))
            {
                Console.WriteLine("[ContentSystem] Local editor/ShadersVK directories not found. Running from packed VFS.");
                return;
            }

            if (!Directory.Exists(dataDir))
                Directory.CreateDirectory(dataDir);

            bool rebuildNeeded = false;

            if (!File.Exists(contentPath) || !File.Exists(indexPath))
            {
                rebuildNeeded = true;
                Console.WriteLine("[ContentSystem] engine.content or engine.index not found. Rebuilding...");
            }
            else
            {
                try
                {
                    using (FileStream fs = new FileStream(indexPath, FileMode.Open, FileAccess.Read))
                    using (BinaryReader br = new BinaryReader(fs, Encoding.UTF8))
                    {
                        var (version, _) = YpakIndexIO.ReadHeader(br);
                        if (version < ContentEncryption.YpakVersionEncrypted)
                        {
                            rebuildNeeded = true;
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[ContentSystem] engine.content is not encrypted (YPAK v2). Rebuilding with encryption...");
                        }
                    }
                }
                catch
                {
                    rebuildNeeded = true;
                }
            }

            if (!rebuildNeeded && File.Exists(contentPath) && File.Exists(indexPath))
            {
                try
                {
                    var packedFiles = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                    using (FileStream fs = new FileStream(indexPath, FileMode.Open, FileAccess.Read))
                    using (BinaryReader br = new BinaryReader(fs, Encoding.UTF8))
                    {
                        var (version, fileCount) = YpakIndexIO.ReadHeader(br);
                        for (int i = 0; i < fileCount; i++)
                        {
                            var entry = YpakIndexIO.ReadEntry(br, version);
                            packedFiles[entry.RelativePath] = entry.LastWriteTime;
                        }
                    }

                    var localFiles = new List<string>();
                    if (Directory.Exists(editorDir)) localFiles.AddRange(Directory.GetFiles(editorDir, "*.*", SearchOption.AllDirectories));
                    if (!string.IsNullOrEmpty(shadersDir)) localFiles.AddRange(Directory.GetFiles(shadersDir, "*.*", SearchOption.AllDirectories));

                    var validLocalFiles = localFiles.Where(file =>
                    {
                        string ext = Path.GetExtension(file).ToLowerInvariant();
                        return ext != ".bin" && ext != ".lfm";
                    }).ToList();

                    if (validLocalFiles.Count != packedFiles.Count)
                    {
                        rebuildNeeded = true;
                        global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ContentSystem] File count mismatch (local: {validLocalFiles.Count}, packed: {packedFiles.Count}). Rebuilding...");
                    }
                    else
                    {
                        foreach (var file in validLocalFiles)
                        {
                            string relative = GetEnginePackRelativePath(file, exeDir, shadersDir).Replace('\\', '/');
                            if (!packedFiles.TryGetValue(relative, out long packedTime))
                            {
                                rebuildNeeded = true;
                                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ContentSystem] New file detected: {relative}. Rebuilding...");
                                break;
                            }

                            long localTime = File.GetLastWriteTimeUtc(file).Ticks;
                            if (Math.Abs(localTime - packedTime) > TimeSpan.FromMilliseconds(10).Ticks && localTime > packedTime)
                            {
                                rebuildNeeded = true;
                                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ContentSystem] Updated file detected: {relative}. Rebuilding...");
                                break;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ContentSystem] Error checking engine files: {ex.Message}. Rebuilding...");
                    rebuildNeeded = true;
                }
            }

            if (rebuildNeeded)
            {
                try
                {
                    PackEngineFolders(exeDir, contentPath, indexPath);
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[ContentSystem] engine.content rebuild completed successfully.");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ContentSystem] ERROR: Failed to rebuild engine content: {ex.Message}");
                }
            }
        }

        private static void PackEngineFolders(string exeDir, string contentPath, string indexPath)
        {
            string editorDir = Path.Combine(exeDir, "editor");
            string? shadersDir = ResolvePackableShadersDir(exeDir);

            if (!string.IsNullOrEmpty(shadersDir))
            {
                VulkanShaderCompiler.CompileSplashShaders(shadersDir);
                VulkanShaderCompiler.CompileAllShaders(shadersDir);
                EnsurePackedSpvMatchesSources(shadersDir);
            }

            var validFiles = new List<string>();
            if (Directory.Exists(editorDir)) validFiles.AddRange(Directory.GetFiles(editorDir, "*.*", SearchOption.AllDirectories));
            if (!string.IsNullOrEmpty(shadersDir)) validFiles.AddRange(Directory.GetFiles(shadersDir, "*.*", SearchOption.AllDirectories));

            validFiles = validFiles.Where(file =>
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                return ext != ".bin" && ext != ".lfm";
            }).ToList();

            PackFileList(
                validFiles,
                exeDir,
                contentPath,
                indexPath,
                relativePathFactory: (file, root) => GetEnginePackRelativePath(file, root, shadersDir).Replace('\\', '/'),
                lastWriteFactory: file => File.GetLastWriteTimeUtc(file).Ticks,
                payloadFactory: (file, relativePath) => new PayloadReadResult
                {
                    Payload = File.ReadAllBytes(file),
                    BuildStatus = null
                },
                options: ContentPackOptions.EngineDefault);
        }

        /// <summary>
        /// Recompile stale/missing SPIR-V beside GLSL sources before packing engine.content.
        /// Create Build / GamePlayer only load packed .spv — live editor compile does not help them.
        /// </summary>
        private static void EnsurePackedSpvMatchesSources(string shadersDir) =>
            EnsureGlslSpvBesideSources(shadersDir, logPrefix: "engine");

        /// <summary>
        /// Compile project custom-material GLSL (<c>.frag</c>/<c>.vert</c>/…) to sibling <c>.spv</c>
        /// so Create Build packs them into <c>data.content</c> for GamePlayer.
        /// </summary>
        private static void EnsureProjectMaterialSpvMatchesSources(string projectDir)
        {
            if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
                return;
            EnsureGlslSpvBesideSources(projectDir, logPrefix: "project material");
        }

        private static void EnsureGlslSpvBesideSources(string rootDir, string logPrefix)
        {
            foreach (string src in Directory.GetFiles(rootDir, "*.*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(src);
                if (ext is not (".vert" or ".frag" or ".comp" or ".task" or ".mesh" or ".rgen" or ".rchit" or ".rmiss" or ".rahit" or ".rint"))
                    continue;

                // Skip engine shader trees when scanning a whole project (handled separately).
                string rel = src.Replace('\\', '/');
                if (logPrefix.StartsWith("project", StringComparison.OrdinalIgnoreCase)
                    && (rel.Contains("/ShadersVK/", StringComparison.OrdinalIgnoreCase)
                        || rel.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
                        || rel.Contains("/obj/", StringComparison.OrdinalIgnoreCase)))
                    continue;

                string spv = Path.Combine(Path.GetDirectoryName(src)!,
                    Path.GetFileNameWithoutExtension(src) + ext + ".spv");
                bool missing = !File.Exists(spv);
                bool stale = !missing && File.GetLastWriteTimeUtc(src) > File.GetLastWriteTimeUtc(spv);
                if (!missing && !stale)
                    continue;

                if (!Virtual3D.Draw.VulkanShaderCompiler.CompileShader(src, spv, out string errors))
                {
                    Console.WriteLine($"[ContentSystem] WARNING: Failed to compile {src}: {errors}");
                    continue;
                }

                Virtual3D.Draw.VulkanShaderCompiler.NoteShaderRecompiled(Path.GetFileName(src));
            }
        }

        private readonly struct PayloadReadResult
        {
            public required byte[] Payload { get; init; }
            public string? BuildStatus { get; init; }
        }

        private delegate PayloadReadResult PayloadFactory(string filePath, string relativePath);

        private static List<string> PackFileList(
            List<string> validFiles,
            string rootDir,
            string contentPath,
            string indexPath,
            Func<string, string, string> relativePathFactory,
            Func<string, long> lastWriteFactory,
            PayloadFactory payloadFactory,
            ContentPackOptions options,
            Action<int, int, string>? onProgress = null)
        {
            var items = new List<ProjectPackItem>(validFiles.Count);
            foreach (string file in validFiles)
            {
                items.Add(new ProjectPackItem
                {
                    SourcePath = file,
                    RelativePath = relativePathFactory(file, rootDir),
                    DataLess = false
                });
            }

            return PackItemList(
                items,
                contentPath,
                indexPath,
                lastWriteFactory: item => lastWriteFactory(item.SourcePath),
                payloadFactory: item => payloadFactory(item.SourcePath, item.RelativePath),
                options: options,
                onProgress: onProgress);
        }

        private delegate PayloadReadResult ProjectPackPayloadFactory(ProjectPackItem item);

        private static List<string> PackItemList(
            List<ProjectPackItem> items,
            string contentPath,
            string indexPath,
            Func<ProjectPackItem, long> lastWriteFactory,
            ProjectPackPayloadFactory payloadFactory,
            ContentPackOptions options,
            Action<int, int, string>? onProgress = null)
        {
            var buildLog = new List<string>();
            bool encrypt = options.Encrypt && options.EncryptionKey != null && options.EncryptionKey.Length == ContentEncryption.KeySize;
            int pakVersion = encrypt ? ContentEncryption.YpakVersionEncrypted : ContentEncryption.YpakVersionPlain;
            byte[]? encryptionKey = encrypt ? options.EncryptionKey : null;

            using (FileStream contentStream = new FileStream(contentPath, FileMode.Create, FileAccess.Write))
            using (BinaryWriter contentWriter = new BinaryWriter(contentStream))
            using (FileStream indexStream = new FileStream(indexPath, FileMode.Create, FileAccess.Write))
            using (BinaryWriter indexWriter = new BinaryWriter(indexStream, Encoding.UTF8))
            {
                YpakIndexIO.WriteHeader(indexWriter, pakVersion, items.Count);

                int currentCount = 0;
                int totalCount = items.Count;

                foreach (ProjectPackItem item in items)
                {
                    currentCount++;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    string relativePath = item.RelativePath.Replace('\\', '/');
                    onProgress?.Invoke(currentCount, totalCount, relativePath);
                    PayloadReadResult payloadResult = payloadFactory(item);
                    byte[] payload = payloadResult.Payload ?? Array.Empty<byte>();
                    int originalLength = payload.Length;
                    string ext = Path.GetExtension(relativePath).ToLowerInvariant();

                    byte[] storedPayload;
                    bool compressed = false;
                    if (item.DataLess || payload.Length == 0)
                    {
                        storedPayload = Array.Empty<byte>();
                    }
                    else if (options.Compress)
                    {
                        storedPayload = ContentEncryption.CompressIfBeneficial(payload, ext, out compressed);
                    }
                    else
                    {
                        storedPayload = payload;
                    }

                    byte flags = compressed ? ContentEncryption.FlagCompressed : (byte)0;
                    byte[] nonce = Array.Empty<byte>();
                    byte[] tag = Array.Empty<byte>();

                    if (encrypt && storedPayload.Length > 0)
                    {
                        var encrypted = ContentEncryption.Encrypt(storedPayload, relativePath, encryptionKey!);
                        storedPayload = encrypted.Ciphertext;
                        nonce = encrypted.Nonce;
                        tag = encrypted.Tag;
                        flags |= ContentEncryption.FlagEncrypted;
                    }

                    long currentOffset = contentWriter.BaseStream.Position;
                    sw.Stop();

                    buildLog.Add(FormatBuildLogLine(
                        relativePath,
                        originalLength,
                        storedPayload.Length,
                        sw.Elapsed.TotalMilliseconds,
                        encrypt && storedPayload.Length > 0,
                        payloadResult.BuildStatus));

                    var entry = new YpakEntry
                    {
                        RelativePath = relativePath,
                        Offset = currentOffset,
                        SizeOnDisk = storedPayload.Length,
                        OriginalSize = originalLength,
                        Flags = flags,
                        LastWriteTime = lastWriteFactory(item),
                        Nonce = nonce,
                        Tag = tag,
                    };

                    YpakIndexIO.WriteEntry(indexWriter, entry, pakVersion);
                    if (storedPayload.Length > 0)
                        contentWriter.Write(storedPayload);
                }
            }

            EngineDiagnostics.LogVerbose($"[ContentSystem] Packed {items.Count} files into {Path.GetDirectoryName(contentPath)} (encrypted={encrypt})");
            return buildLog;
        }

        private static PayloadReadResult ReadProjectPayload(string file, string relativePath)
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext == ".fbx" || ext == ".obj")
            {
                string cachePath = file + ".lfm";
                bool cacheExists = File.Exists(cachePath);
                bool cacheUsable = cacheExists && NativeModelCache.IsUsableCacheForSource(cachePath, file);
                bool recookNeeded = !cacheUsable;
                bool cacheCurrent = cacheExists && NativeModelCache.IsCurrentCache(cachePath);
                bool sourceNewerThanCache = cacheExists && NativeModelCache.SourceContentStampUtc(file) > File.GetLastWriteTimeUtc(cachePath);
                if (recookNeeded)
                {
                    string reason = !cacheExists
                        ? "missing-cache"
                        : (!cacheCurrent ? "stale-cache-version" : "source-newer-than-cache");
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ContentSystem] Auto-Cooking {relativePath} ({reason})...");
                    try
                    {
                        if (cacheExists)
                            File.Delete(cachePath);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[ContentSystem] Warning: Failed to delete stale cache for {relativePath}: {ex.Message}");
                    }

                    try
                    {
                        ModelImporter.Load(file);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[ContentSystem] Warning: Auto-cook failed for {relativePath}: {ex.Message}");
                    }
                }

                if (File.Exists(cachePath))
                {
                    string status = recookNeeded ? "recooked-then-packed" : "packed-cooked";
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ContentSystem] Packing Binary Induction Cache for {relativePath} ({status})");
                    return new PayloadReadResult
                    {
                        Payload = File.ReadAllBytes(cachePath),
                        BuildStatus = status
                    };
                }

                Console.WriteLine($"[ContentSystem] Warning: Failed to cook {relativePath}, packing raw file instead.");
                return new PayloadReadResult
                {
                    Payload = File.ReadAllBytes(file),
                    BuildStatus = "raw-fallback"
                };
            }

            if (ext == ".tex")
            {
                return new PayloadReadResult
                {
                    Payload = File.ReadAllBytes(file),
                    BuildStatus = "packed-tex"
                };
            }

            return new PayloadReadResult
            {
                Payload = File.ReadAllBytes(file),
                BuildStatus = null
            };
        }

        /// <summary>
        /// Decodes <paramref name="imagePath"/> and writes an Ultra VTEX under
        /// <paramref name="packTexRoot"/> at the exact source pixel size (no downscale).
        /// Returns the physical path, or null on failure.
        /// </summary>
        private static string? CookFullResolutionPackTex(string imagePath, string relativeImage, string packTexRoot)
        {
            string relativeTex = Path.ChangeExtension(relativeImage, ".tex")?.Replace('\\', '/') ?? "";
            if (string.IsNullOrEmpty(relativeTex))
                return null;

            string destPath = Path.Combine(
                packTexRoot,
                relativeTex.Replace('/', Path.DirectorySeparatorChar));

            try
            {
                using var fs = File.OpenRead(imagePath);
                var image = StbImageSharp.ImageResult.FromStream(fs, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
                if (image == null || image.Data == null || image.Width <= 0 || image.Height <= 0)
                    throw new InvalidOperationException("StbImageSharp returned no pixels.");

                // Reuse a prior pack cook only when it is Ultra and matches the PNG/JPG size.
                if (File.Exists(destPath)
                    && File.GetLastWriteTimeUtc(destPath) >= File.GetLastWriteTimeUtc(imagePath)
                    && IsFullResolutionUltraTex(destPath, image.Width, image.Height))
                {
                    return destPath;
                }

                global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                    $"[ContentSystem] Pack-cooking full-res Ultra .tex: {relativeImage} ({image.Width}x{image.Height})");

                // Ultra = same WxH as the PNG/JPG — never reuse editor Mid/Low project sidecars.
                if (!TexDiskCache.WriteToPath(destPath, image.Width, image.Height, image.Data, TextureQuality.Ultra))
                    return null;

                if (!IsFullResolutionUltraTex(destPath, image.Width, image.Height))
                {
                    Console.WriteLine(
                        $"[ContentSystem] Warning: pack .tex size mismatch for {relativeImage} " +
                        $"(expected {image.Width}x{image.Height}).");
                    return null;
                }

                return destPath;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ContentSystem] Warning: Pack texture cook failed for {relativeImage}: {ex.Message}");
                return null;
            }
        }

        private static bool IsFullResolutionUltraTex(string texPath, int sourceW, int sourceH)
        {
            if (!File.Exists(texPath))
                return false;
            try
            {
                byte[] bytes = File.ReadAllBytes(texPath);
                if (!TexDiskCache.TryLoadFromBytes(bytes, out int w, out int h, out _, out TextureQuality quality))
                    return false;
                return quality == TextureQuality.Ultra && w == sourceW && h == sourceH;
            }
            catch
            {
                return false;
            }
        }

        private static string FormatBuildLogLine(string relativePath, int originalLength, int storedLength, double buildTimeMs, bool encrypted, string? buildStatus)
        {
            string timeStr = buildTimeMs < 100 ? $"{buildTimeMs:F1}ms" : $"{(buildTimeMs / 1000.0):F2}s";
            string sizeInfo = originalLength < 1024 * 102
                ? $"original:{originalLength / 1024.0:F1}kb stored:{storedLength / 1024.0:F1}kb"
                : $"original:{originalLength / (1024.0 * 1024.0):F2}mb stored:{storedLength / (1024.0 * 1024.0):F2}mb";
            string enc = encrypted ? " encrypted" : "";
            string status = string.IsNullOrWhiteSpace(buildStatus) ? "" : $" status:{buildStatus}";
            return $"{relativePath} {sizeInfo}{enc}{status} build time:{timeStr}";
        }

        private static void WriteBuildLog(string logPath, List<string> buildLog, string outputDir, int fileCount)
        {
            try
            {
                File.WriteAllLines(logPath, buildLog);
                EngineDiagnostics.LogVerbose($"[ContentSystem] Build manifest written to {logPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ContentSystem] Failed to write build log: {ex.Message}");
            }
        }

        private static string? ResolvePackableShadersDir(string exeDir)
        {
            string local = Path.Combine(exeDir, "ShadersVK");
            if (Directory.Exists(local))
                return local;

            if (Directory.Exists(VulkanShaderCompiler.SHADER_DIR))
                return VulkanShaderCompiler.SHADER_DIR;

            return null;
        }

        private static string GetEnginePackRelativePath(string fullPath, string exeDir, string? shadersDir)
        {
            if (!string.IsNullOrEmpty(shadersDir)
                && fullPath.StartsWith(shadersDir, StringComparison.OrdinalIgnoreCase))
            {
                string shadersRoot = shadersDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                return "ShadersVK/" + fullPath.Substring(shadersRoot.Length).Replace('\\', '/');
            }

            return GetRelativePath(fullPath, exeDir);
        }

        private static bool IsPackArtifact(string filePath)
        {
            string name = Path.GetFileName(filePath);
            return name.Equals("data.content", StringComparison.OrdinalIgnoreCase)
                || name.Equals("data.index", StringComparison.OrdinalIgnoreCase)
                || name.Equals("engine.content", StringComparison.OrdinalIgnoreCase)
                || name.Equals("engine.index", StringComparison.OrdinalIgnoreCase)
                || name.Equals("buildlog.txt", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Project asset extensions included in content builds. Everything else
        /// (solutions, IDE indexes, nuget caches, etc.) is ignored.
        /// </summary>
        private static readonly HashSet<string> ProjectPackExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            // Scripts / materials
            ".cs", ".json", ".info",
            // Scenes / cinematics / UI / logic
            ".scene", ".cine", ".ui", ".node", ".lgraph", ".event", ".conv", ".navigation",
            // Models / meshes
            ".fbx", ".obj", ".v3d", ".v3dmesh", ".pk3",
            // Textures / images / HDR (.tex sidecars are packed instead of png/jpg when present)
            ".png", ".jpg", ".jpeg", ".tga", ".bmp", ".webp", ".dds", ".hdr", ".exr",
            // Project game cursor (static + engine-decoded animated)
            ".ani", ".cur",
            // Audio / video
            ".wav", ".mp3", ".ogg", ".flac",
            ".mp4", ".mov", ".webm", ".mkv", ".avi", ".m4v", ".wmv",
            // FX / fonts
            ".pfx", ".ttf", ".otf",
            // Project material / shader sources
            ".frag", ".vert", ".comp", ".glsl", ".hlsl",
            ".rchit", ".rmiss", ".rgen", ".rahit", ".rint", ".task", ".mesh", ".spv",
        };

        private static readonly HashSet<string> PackSkipDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ".vs", ".git", ".svn", ".hg",
            "bin", "obj",
            "temp",
            "data", // pack output (data.content / data.index / buildlog)
            "node_modules",
        };

        private static IEnumerable<string> EnumerateProjectPackCandidateFiles(string sourceDir)
        {
            var pending = new Stack<string>();
            pending.Push(sourceDir);

            while (pending.Count > 0)
            {
                string dir = pending.Pop();
                IEnumerable<string> files;
                IEnumerable<string> subdirs;
                try
                {
                    files = Directory.EnumerateFiles(dir);
                    subdirs = Directory.EnumerateDirectories(dir);
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }
                catch (DirectoryNotFoundException)
                {
                    continue;
                }
                catch (IOException)
                {
                    continue;
                }

                foreach (string file in files)
                    yield return file;

                foreach (string subdir in subdirs)
                {
                    string name = Path.GetFileName(subdir);
                    if (string.IsNullOrEmpty(name) || PackSkipDirectoryNames.Contains(name))
                        continue;
                    pending.Push(subdir);
                }
            }
        }

        private static bool IsProjectPackableFile(string filePath, string contentPath, string indexPath)
        {
            if (filePath.Equals(contentPath, StringComparison.OrdinalIgnoreCase) ||
                filePath.Equals(indexPath, StringComparison.OrdinalIgnoreCase) ||
                IsPackArtifact(filePath))
            {
                return false;
            }

            string ext = Path.GetExtension(filePath);
            // Cooked model caches are packed as the payload for .fbx/.obj.
            // .tex sidecars are added explicitly (with dataless png/jpg stubs) in BuildProjectPackItems.
            if (ext.Equals(".bin", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".lfm", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".tex", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // Ignore Visual Studio / IDE project files even if they somehow share an extension.
            string name = Path.GetFileName(filePath);
            if (name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".user", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".vsidx", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".suo", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return ProjectPackExtensions.Contains(ext);
        }

        private static string GetRelativePath(string fullPath, string basePath)
        {
            if (!basePath.EndsWith(Path.DirectorySeparatorChar.ToString()) && !basePath.EndsWith(Path.AltDirectorySeparatorChar.ToString()))
                basePath += Path.DirectorySeparatorChar;

            if (fullPath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
                return fullPath.Substring(basePath.Length);

            return fullPath;
        }
    }
}
