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

            string contentPath = Path.Combine(outputDir, "data.content");
            string indexPath = Path.Combine(outputDir, "data.index");
            string logPath = Path.Combine(outputDir, "buildlog.txt");

            string[] filesToPack = Directory.GetFiles(sourceDir, "*.*", SearchOption.AllDirectories);
            var validFiles = new List<string>();
            foreach (string file in filesToPack)
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (file.Equals(contentPath, StringComparison.OrdinalIgnoreCase) ||
                    file.Equals(indexPath, StringComparison.OrdinalIgnoreCase) ||
                    IsPackArtifact(file) ||
                    ext == ".bin" || ext == ".lfm")
                {
                    continue;
                }
                validFiles.Add(file);
            }

            var buildLog = PackFileList(
                validFiles,
                sourceDir,
                contentPath,
                indexPath,
                relativePathFactory: (file, root) => GetRelativePath(file, root).Replace('\\', '/'),
                lastWriteFactory: file => File.GetLastWriteTimeUtc(file).Ticks,
                payloadFactory: ReadProjectPayload,
                options: options ?? ContentPackOptions.Plaintext,
                onProgress: onProgress);

            WriteBuildLog(logPath, buildLog, outputDir, validFiles.Count);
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
            Console.WriteLine($"[ContentSystem] engine.content rebuilt at {contentPath}");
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
                            Console.WriteLine("[ContentSystem] engine.content is not encrypted (YPAK v2). Rebuilding with encryption...");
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
                        Console.WriteLine($"[ContentSystem] File count mismatch (local: {validLocalFiles.Count}, packed: {packedFiles.Count}). Rebuilding...");
                    }
                    else
                    {
                        foreach (var file in validLocalFiles)
                        {
                            string relative = GetEnginePackRelativePath(file, exeDir, shadersDir).Replace('\\', '/');
                            if (!packedFiles.TryGetValue(relative, out long packedTime))
                            {
                                rebuildNeeded = true;
                                Console.WriteLine($"[ContentSystem] New file detected: {relative}. Rebuilding...");
                                break;
                            }

                            long localTime = File.GetLastWriteTimeUtc(file).Ticks;
                            if (Math.Abs(localTime - packedTime) > TimeSpan.FromMilliseconds(10).Ticks && localTime > packedTime)
                            {
                                rebuildNeeded = true;
                                Console.WriteLine($"[ContentSystem] Updated file detected: {relative}. Rebuilding...");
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
                    Console.WriteLine("[ContentSystem] engine.content rebuild completed successfully.");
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
        /// Warn when GLSL sources were updated but SPIR-V beside them was not rebuilt before packing.
        /// </summary>
        private static void EnsurePackedSpvMatchesSources(string shadersDir)
        {
            foreach (string src in Directory.GetFiles(shadersDir, "*.*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(src);
                if (ext is not (".vert" or ".frag" or ".comp" or ".task" or ".mesh" or ".rgen" or ".rchit" or ".rmiss" or ".rahit" or ".rint"))
                    continue;

                string spv = Path.Combine(Path.GetDirectoryName(src)!,
                    Path.GetFileNameWithoutExtension(src) + ext + ".spv");
                if (!File.Exists(spv))
                {
                    Console.WriteLine($"[ContentSystem] WARNING: Missing SPIR-V for {src}; shader may be unused or compile failed.");
                    continue;
                }

                if (File.GetLastWriteTimeUtc(src) > File.GetLastWriteTimeUtc(spv))
                {
                    Console.WriteLine(
                        $"[ContentSystem] WARNING: Stale SPIR-V for {src}; packing existing .spv. Re-run shader compile to refresh.");
                }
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
            var buildLog = new List<string>();
            bool encrypt = options.Encrypt && options.EncryptionKey != null && options.EncryptionKey.Length == ContentEncryption.KeySize;
            int pakVersion = encrypt ? ContentEncryption.YpakVersionEncrypted : ContentEncryption.YpakVersionPlain;
            byte[]? encryptionKey = encrypt ? options.EncryptionKey : null;

            using (FileStream contentStream = new FileStream(contentPath, FileMode.Create, FileAccess.Write))
            using (BinaryWriter contentWriter = new BinaryWriter(contentStream))
            using (FileStream indexStream = new FileStream(indexPath, FileMode.Create, FileAccess.Write))
            using (BinaryWriter indexWriter = new BinaryWriter(indexStream, Encoding.UTF8))
            {
                YpakIndexIO.WriteHeader(indexWriter, pakVersion, validFiles.Count);

                int currentCount = 0;
                int totalCount = validFiles.Count;

                foreach (string file in validFiles)
                {
                    currentCount++;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    string relativePath = relativePathFactory(file, rootDir);
                    onProgress?.Invoke(currentCount, totalCount, relativePath);
                    PayloadReadResult payloadResult = payloadFactory(file, relativePath);
                    byte[] payload = payloadResult.Payload;
                    int originalLength = payload.Length;
                    string ext = Path.GetExtension(file).ToLowerInvariant();

                    byte[] storedPayload = ContentEncryption.CompressIfBeneficial(payload, ext, out bool compressed);
                    byte flags = compressed ? ContentEncryption.FlagCompressed : (byte)0;
                    byte[] nonce = Array.Empty<byte>();
                    byte[] tag = Array.Empty<byte>();

                    if (encrypt)
                    {
                        var encrypted = ContentEncryption.Encrypt(storedPayload, relativePath, encryptionKey!);
                        storedPayload = encrypted.Ciphertext;
                        nonce = encrypted.Nonce;
                        tag = encrypted.Tag;
                        flags |= ContentEncryption.FlagEncrypted;
                    }

                    long currentOffset = contentWriter.BaseStream.Position;
                    sw.Stop();

                    buildLog.Add(FormatBuildLogLine(relativePath, originalLength, storedPayload.Length, sw.Elapsed.TotalMilliseconds, encrypt, payloadResult.BuildStatus));

                    var entry = new YpakEntry
                    {
                        RelativePath = relativePath,
                        Offset = currentOffset,
                        SizeOnDisk = storedPayload.Length,
                        OriginalSize = originalLength,
                        Flags = flags,
                        LastWriteTime = lastWriteFactory(file),
                        Nonce = nonce,
                        Tag = tag,
                    };

                    YpakIndexIO.WriteEntry(indexWriter, entry, pakVersion);
                    contentWriter.Write(storedPayload);
                }
            }

            EngineDiagnostics.LogVerbose($"[ContentSystem] Packed {validFiles.Count} files into {Path.GetDirectoryName(contentPath)} (encrypted={encrypt})");
            return buildLog;
        }

        private static PayloadReadResult ReadProjectPayload(string file, string relativePath)
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext == ".fbx" || ext == ".obj")
            {
                string cachePath = file + ".lfm";
                bool cacheExists = File.Exists(cachePath);
                bool cacheCurrent = cacheExists && NativeModelCache.IsCurrentCache(cachePath);
                bool sourceNewerThanCache = cacheExists && File.GetLastWriteTimeUtc(file) > File.GetLastWriteTimeUtc(cachePath);
                bool recookNeeded = !cacheExists || !cacheCurrent || sourceNewerThanCache;
                if (recookNeeded)
                {
                    string reason = !cacheExists
                        ? "missing-cache"
                        : (!cacheCurrent ? "stale-cache-version" : "source-newer-than-cache");
                    Console.WriteLine($"[ContentSystem] Auto-Cooking {relativePath} ({reason})...");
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
                    Console.WriteLine($"[ContentSystem] Packing Binary Induction Cache for {relativePath} ({status})");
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

            return new PayloadReadResult
            {
                Payload = File.ReadAllBytes(file),
                BuildStatus = null
            };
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
