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

            // Ensure project engine settings are loaded and present so TextureQuality cooks match the pack.
            EngineSettings.Load(sourceDir);
            string settingsPath = Path.Combine(sourceDir, EngineSettings.FileName);
            if (!File.Exists(settingsPath))
                EngineSettings.Save(sourceDir);

            string contentPath = Path.Combine(outputDir, "data.content");
            string indexPath = Path.Combine(outputDir, "data.index");
            string logPath = Path.Combine(outputDir, "buildlog.txt");

            var packItems = BuildProjectPackItems(sourceDir, contentPath, indexPath);

            var buildLog = PackItemList(
                packItems,
                contentPath,
                indexPath,
                lastWriteFactory: item =>
                {
                    if (item.DataLess || string.IsNullOrEmpty(item.SourcePath) || !File.Exists(item.SourcePath))
                        return DateTime.UtcNow.Ticks;
                    return File.GetLastWriteTimeUtc(item.SourcePath).Ticks;
                },
                payloadFactory: ReadProjectPackItemPayload,
                options: options ?? ContentPackOptions.Plaintext,
                onProgress: onProgress);

            WriteBuildLog(logPath, buildLog, outputDir, packItems.Count);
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
        /// Builds pack entries. Cookable images with a valid <c>.tex</c> contribute:
        /// the cooked <c>.tex</c> (full payload) plus a dataless stub for the original png/jpg key.
        /// </summary>
        private static List<ProjectPackItem> BuildProjectPackItems(string sourceDir, string contentPath, string indexPath)
        {
            var items = new List<ProjectPackItem>();
            var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string file in EnumerateProjectPackCandidateFiles(sourceDir))
            {
                if (!IsProjectPackableFile(file, contentPath, indexPath))
                    continue;

                string ext = Path.GetExtension(file);
                if (TexDiskCache.IsCookableImageExtension(ext))
                {
                    string relativeImage = GetRelativePath(file, sourceDir).Replace('\\', '/');
                    EnsureTextureSidecar(file, relativeImage);

                    string relativeTex = Path.ChangeExtension(relativeImage, ".tex")?.Replace('\\', '/') ?? string.Empty;
                    string texPhysical = TexDiskCache.GetCachePath(file);
                    // Prefer any existing cache location (overlay or beside source).
                    foreach (string candidate in TexDiskCache.EnumerateCachePaths(file))
                    {
                        if (File.Exists(candidate))
                        {
                            texPhysical = candidate;
                            break;
                        }
                    }

                    if (!string.IsNullOrEmpty(relativeTex)
                        && TexDiskCache.TryLoad(file, out _, out _, out _, EngineSettings.Current.TextureQuality)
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
                            Console.WriteLine($"[ContentSystem] Packing {relativeTex} (tex cache)");
                        }

                        if (included.Add(relativeImage))
                        {
                            items.Add(new ProjectPackItem
                            {
                                SourcePath = file,
                                RelativePath = relativeImage,
                                DataLess = true
                            });
                            Console.WriteLine($"[ContentSystem] Packing {relativeImage} (dataless stub → {relativeTex})");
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
        /// Recompile stale/missing SPIR-V beside GLSL sources before packing engine.content.
        /// Create Build / GamePlayer only load packed .spv — live editor compile does not help them.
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
                bool missing = !File.Exists(spv);
                bool stale = !missing && File.GetLastWriteTimeUtc(src) > File.GetLastWriteTimeUtc(spv);
                if (!missing && !stale)
                    continue;

                string reason = missing ? "missing" : "stale";
                Console.WriteLine($"[ContentSystem] Recompiling {reason} SPIR-V for {Path.GetFileName(src)}...");
                if (!Virtual3D.Draw.VulkanShaderCompiler.CompileShader(src, spv, out string errors))
                {
                    Console.WriteLine($"[ContentSystem] WARNING: Failed to compile {src}: {errors}");
                    continue;
                }

                Console.WriteLine($"[ContentSystem] Wrote {spv}");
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
                    else
                    {
                        storedPayload = ContentEncryption.CompressIfBeneficial(payload, ext, out compressed);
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
        /// Ensures a current VTEX sidecar exists beside <paramref name="file"/> (cooks if missing/stale/wrong quality).
        /// </summary>
        private static void EnsureTextureSidecar(string file, string relativePath)
        {
            TextureQuality quality = EngineSettings.Current.TextureQuality;
            if (TexDiskCache.TryLoad(file, out _, out _, out _, quality))
                return;

            string cachePath = TexDiskCache.GetCachePath(file);
            string reason = !File.Exists(cachePath) ? "missing-tex" : "stale-or-wrong-quality-tex";
            Console.WriteLine($"[ContentSystem] Auto-Cooking texture {relativePath} ({reason}, quality={quality})...");
            try
            {
                using var fs = File.OpenRead(file);
                var image = StbImageSharp.ImageResult.FromStream(fs, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
                if (image == null || image.Data == null)
                    throw new InvalidOperationException("StbImageSharp returned no pixels.");
                TexDiskCache.Save(file, image.Width, image.Height, image.Data, quality);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ContentSystem] Warning: Texture cook failed for {relativePath}: {ex.Message}");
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
