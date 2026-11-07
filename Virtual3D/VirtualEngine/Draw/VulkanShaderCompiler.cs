using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    public static class VulkanShaderCompiler
    {
        private static readonly Lazy<string> RepoRoot = new(FindRepoRoot);
        public static string SHADER_DIR => Path.Combine(RepoRoot.Value, "VirtualEngine", "ShadersVK");
        public static string EDITOR_SHADER_DIR => Path.Combine(RepoRoot.Value, "Virtual3D", "ShadersVK");
        private static bool _alreadyCompiled = false;
        private static readonly Lazy<string?> CompilerPathLazy = new(ResolveGlslangCompilerPath);
        private static readonly Dictionary<string, string> _shaderPathCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Resolved path to glslangValidator.exe from VULKAN_SDK or the newest C:\VulkanSDK install.</summary>
        public static string? CompilerPath => CompilerPathLazy.Value;

        private static string? ResolveGlslangCompilerPath()
        {
            foreach (string candidate in EnumerateGlslangCompilerCandidates())
            {
                if (File.Exists(candidate))
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ShaderCompiler] Using glslangValidator: {candidate}");
                    return candidate;
                }
            }

            Console.WriteLine("[ShaderCompiler] WARNING: glslangValidator not found. Set VULKAN_SDK or install the Vulkan SDK.");
            return null;
        }

        private static IEnumerable<string> EnumerateGlslangCompilerCandidates()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Prefer explicit override for local dev machines.
            string? overridePath = Environment.GetEnvironmentVariable("VIRTUAL3D_VULKAN_SDK");
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                foreach (var c in AddFromRoot(overridePath, seen)) yield return c;
            }

            if (OperatingSystem.IsWindows())
            {
                const string windowsRoot = @"C:\VulkanSDK";
                if (Directory.Exists(windowsRoot))
                {
                    foreach (string versionDir in Directory.GetDirectories(windowsRoot)
                                 .OrderByDescending(static d => d, StringComparer.OrdinalIgnoreCase))
                    {
                        foreach (var c in AddFromRoot(versionDir, seen)) yield return c;
                    }
                }
            }

            string? vulkanSdk = Environment.GetEnvironmentVariable("VULKAN_SDK");
            if (!string.IsNullOrWhiteSpace(vulkanSdk))
            {
                foreach (var c in AddFromRoot(vulkanSdk, seen)) yield return c;
            }

            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string[] roots =
                [
                    Path.Combine(home, "VulkanSDK"),
                    "/usr/local",
                    "/opt/homebrew",
                ];
                foreach (string root in roots)
                {
                    if (!Directory.Exists(root))
                        continue;

                    if (File.Exists(Path.Combine(root, "bin", "glslangValidator")))
                    {
                        string full = Path.Combine(root, "bin", "glslangValidator");
                        if (seen.Add(full))
                            yield return full;
                    }

                    foreach (string versionDir in Directory.GetDirectories(root)
                                 .OrderByDescending(static d => d, StringComparer.OrdinalIgnoreCase))
                    {
                        // LunarG Linux tarball: VulkanSDK/<ver>/x86_64/bin/glslangValidator
                        // (also accept flat <ver>/bin for custom layouts).
                        foreach (string unixBin in new[]
                                 {
                                     Path.Combine(versionDir, "x86_64", "bin", "glslangValidator"),
                                     Path.Combine(versionDir, "aarch64", "bin", "glslangValidator"),
                                     Path.Combine(versionDir, "bin", "glslangValidator"),
                                 })
                        {
                            if (seen.Add(unixBin))
                                yield return unixBin;
                        }
                    }
                }

                // Distro packages (openSUSE / Fedora / Debian): tools on PATH or /usr/bin.
                foreach (string pathDir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
                {
                    if (string.IsNullOrWhiteSpace(pathDir)) continue;
                    string candidate = Path.Combine(pathDir.Trim(), "glslangValidator");
                    if (seen.Add(candidate))
                        yield return candidate;
                }
                foreach (string fixedPath in new[]
                         {
                             "/usr/bin/glslangValidator",
                             "/usr/local/bin/glslangValidator",
                         })
                {
                    if (seen.Add(fixedPath))
                        yield return fixedPath;
                }
            }
        }

        private static IEnumerable<string> AddFromRoot(string root, HashSet<string> seen)
        {
            root = root.Trim().TrimEnd('\\', '/');
            string windows = Path.Combine(root, "Bin", "glslangValidator.exe");
            if (seen.Add(windows))
                yield return windows;

            // VULKAN_SDK on Linux is usually …/1.4.x.x/x86_64 (bin next to include/lib).
            foreach (string unix in new[]
                     {
                         Path.Combine(root, "bin", "glslangValidator"),
                         Path.Combine(root, "x86_64", "bin", "glslangValidator"),
                         Path.Combine(root, "aarch64", "bin", "glslangValidator"),
                     })
            {
                if (seen.Add(unix))
                    yield return unix;
            }
        }

        public static string GetShaderPath(string filename)
        {
            return ResolveShaderPath(SHADER_DIR, filename);
        }

        public static string GetEditorShaderPath(string filename)
        {
            return ResolveShaderPath(EDITOR_SHADER_DIR, filename);
        }

        /// <summary>Best shader source tree for this process (dev tree, then output ShadersVK).</summary>
        public static string? ResolveActiveShaderDir()
        {
            if (VirtualInstall.IsInstallerRuntime)
                return null;

            string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ShadersVK");

            // Editor / Test Project: live VirtualEngine/ShadersVK first.
            if (!ProjectInfo.UseShippedEnginePack && Directory.Exists(SHADER_DIR))
                return SHADER_DIR;

            // Create Build GamePlayer: loose ShadersVK beside the exe (copied at build time).
            if (Directory.Exists(local))
                return local;

            if (Directory.Exists(SHADER_DIR))
                return SHADER_DIR;

            return null;
        }

        /// <summary>
        /// Resolves a shader source file for material export / upgrade.
        /// Dev builds prefer <see cref="SHADER_DIR"/> (VirtualEngine/ShadersVK) over stale output copies.
        /// </summary>
        public static string ResolveShaderSourcePath(string fileName)
        {
            fileName = fileName.Replace('\\', '/');

            if (!ProjectInfo.UseShippedEnginePack)
            {
                string enginePath = Path.Combine(SHADER_DIR, fileName);
                if (File.Exists(enginePath))
                    return enginePath;

                string editorPath = Path.Combine(EDITOR_SHADER_DIR, fileName);
                if (File.Exists(editorPath))
                    return editorPath;
            }

            string outputPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ShadersVK", fileName);
            if (File.Exists(outputPath))
                return outputPath;

            if (ProjectInfo.UseShippedEnginePack)
            {
                string enginePath = Path.Combine(SHADER_DIR, fileName);
                if (File.Exists(enginePath))
                    return enginePath;
            }

            throw new FileNotFoundException(
                $"Shader source not found: {fileName} (checked VirtualEngine/ShadersVK, editor ShadersVK, and output ShadersVK).",
                fileName);
        }

        /// <summary>
        /// Loads compiled shader SPIR-V bytes. Prefers local dev/output folders, then engine.content VFS.
        /// </summary>
        public static byte[] LoadShaderBytes(string filename)
        {
            string normalized = filename.Replace('\\', '/');

            if (TryLoadShaderFromOrderedSources(normalized, out byte[]? data, out string? source))
            {
                if (ProjectInfo.UseShippedEnginePack)
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ShaderLoader] {normalized} <- {source} ({data!.Length} bytes)");
                return data;
            }

            if (TryCompileMissingSpv(normalized, out data))
            {
                if (ProjectInfo.UseShippedEnginePack)
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ShaderLoader] {normalized} <- runtime compile fallback ({data!.Length} bytes)");
                return data;
            }

            throw new FileNotFoundException(
                $"Shader SPIR-V not found: {filename} (checked engine.content, output ShadersVK{(ProjectInfo.UseShippedEnginePack ? "" : ", dev tree")})");
        }

        private static bool TryLoadShaderFromOrderedSources(string normalized, out byte[]? data, out string? source)
        {
            // Installer-only: trust engine.content exclusively (no loose tree beside the exe).
            // Create Build / local GamePlayer must match Test Project: prefer output/dev SPIR-V
            // (with source recompile) over a possibly stale packed copy.
            bool installerPackOnly =
                ProjectInfo.UseShippedEnginePack && VirtualInstall.IsInstallerRuntime;

            if (installerPackOnly)
            {
                if (TryLoadShaderFromEngineVfs(normalized, out data))
                {
                    source = "engine.content";
                    return true;
                }
                if (TryLoadShaderFromOutputBin(normalized, out data))
                {
                    source = "output/ShadersVK";
                    return true;
                }
            }
            else
            {
                // Same order as Test Project / S3DEditor (UseShippedEnginePack false).
                if (TryLoadShaderFromDevTree(normalized, out data))
                {
                    source = "dev tree";
                    return true;
                }
                if (TryLoadShaderFromOutputBin(normalized, out data))
                {
                    source = "output/ShadersVK";
                    return true;
                }
                if (TryLoadShaderFromEngineVfs(normalized, out data))
                {
                    source = "engine.content";
                    return true;
                }
            }

            data = null;
            source = null;
            return false;
        }

        private static bool TryLoadShaderFromDevTree(string normalized, out byte[]? data)
        {
            data = null;
            string? shaderDir = ResolveActiveShaderDir();
            if (shaderDir == null)
                return false;

            string spvPath = Path.Combine(shaderDir, normalized);
            if (!TryEnsureSpvUpToDate(shaderDir, normalized, spvPath))
                return false;

            data = File.ReadAllBytes(spvPath);
            return true;
        }

        private static bool TryLoadShaderFromOutputBin(string normalized, out byte[]? data)
        {
            data = null;
            string outputDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ShadersVK");
            string spvPath = Path.Combine(outputDir, normalized);
            if (!TryEnsureSpvUpToDate(outputDir, normalized, spvPath))
                return false;

            data = File.ReadAllBytes(spvPath);
            return true;
        }

        private static bool TryEnsureSpvUpToDate(string shaderDir, string normalized, string spvPath)
        {
            if (!normalized.EndsWith(".spv", StringComparison.OrdinalIgnoreCase))
                return File.Exists(spvPath);

            string sourceName = normalized.Substring(0, normalized.Length - 4);
            string srcPath = Path.Combine(shaderDir, sourceName);
            if (File.Exists(srcPath))
            {
                EnsureCompiled(srcPath, spvPath);
                return File.Exists(spvPath);
            }

            return File.Exists(spvPath);
        }

        private static bool TryLoadShaderFromEngineVfs(string normalized, out byte[]? data)
        {
            data = null;
            string vfsPath = "ShadersVK/" + normalized;

            // Prefer precompiled SPIR-V shipped in engine.content. Runtime recompile from packed
            // GLSL can drift (different include staging / glslang flags) and has produced shaders
            // that pass vkCreateShaderModule but crash inside vkCreateGraphicsPipelines in Release builds.
            byte[]? packed = ResourceManager.LoadEngineFileData(vfsPath);
            if (IsValidSpirv(packed))
            {
                // Prefer a disk SPIR-V beside the exe when it differs from the packed blob — Create Build
                // used to ship stale engine.content that passed magic checks but AV'd in Create*Pipelines.
                if (TryLoadShaderFromOutputBin(normalized, out byte[]? diskSpv)
                    && diskSpv != null
                    && IsValidSpirv(diskSpv)
                    && diskSpv.Length != packed!.Length)
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose(
                        $"[ShaderLoader] {normalized}: packed engine.content ({packed.Length} bytes) differs from output/ShadersVK ({diskSpv.Length} bytes) — using disk SPIR-V.");
                    data = diskSpv;
                    return true;
                }

                EngineDiagnostics.LogVerbose($"[ShaderLoader] Loaded from engine.content: {vfsPath} ({packed!.Length} bytes)");
                data = packed;
                return true;
            }

            if (packed != null && packed.Length > 0)
                Console.WriteLine($"[ShaderLoader] WARNING: Packed shader invalid SPIR-V, skipping: {vfsPath} ({packed.Length} bytes)");

            if (TryCompileSpvFromEngineVfsSource(normalized, out data))
            {
                EngineDiagnostics.LogVerbose($"[ShaderLoader] Recompiled from engine.content source: {normalized}");
                return true;
            }

            if (packed != null && packed.Length > 0)
            {
                EngineDiagnostics.LogVerbose($"[ShaderLoader] Loaded non-standard SPIR-V from engine.content: {vfsPath}");
                data = packed;
                return true;
            }

            return false;
        }

        private static bool IsValidSpirv(byte[]? data) =>
            data is { Length: >= 4 } && BitConverter.ToUInt32(data, 0) == 0x07230203u;

        private static bool TryCompileSpvFromEngineVfsSource(string spvName, out byte[]? data)
        {
            data = null;
            if (!spvName.EndsWith(".spv", StringComparison.OrdinalIgnoreCase))
                return false;
            if (CompilerPath == null)
                return false;

            string sourceName = spvName.Substring(0, spvName.Length - 4);
            string vfsSrcPath = "ShadersVK/" + sourceName;
            byte[]? srcData = ResourceManager.LoadEngineFileData(vfsSrcPath);
            if (srcData == null || srcData.Length == 0)
                return false;

            string cacheDir = VirtualInstall.ResolveWritableCacheDirectory("shader_cache");
            StageEngineGlslIncludes(cacheDir);

            string hash = ComputeEngineShaderHash(sourceName, srcData, cacheDir);
            string cacheSpv = Path.Combine(cacheDir, hash + "_" + Path.GetFileName(spvName));
            if (File.Exists(cacheSpv))
            {
                data = File.ReadAllBytes(cacheSpv);
                return data.Length > 0;
            }

            string cacheSrc = Path.Combine(cacheDir, Path.GetFileName(sourceName));
            File.WriteAllBytes(cacheSrc, srcData);
            if (!CompileShader(cacheSrc, cacheSpv, out string errors))
            {
                Console.WriteLine($"[ShaderLoader] Failed to compile engine VFS shader {sourceName}: {errors}");
                return false;
            }

            data = File.ReadAllBytes(cacheSpv);
            return data.Length > 0;
        }

        private static void StageEngineGlslIncludes(string includeDir)
        {
            Directory.CreateDirectory(includeDir);
            foreach (string path in ResourceManager.EnumerateEngineFilePaths())
            {
                if (!path.StartsWith("ShadersVK/", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!path.EndsWith(".glsl", StringComparison.OrdinalIgnoreCase))
                    continue;

                byte[]? glsl = ResourceManager.LoadEngineFileData(path);
                if (glsl == null || glsl.Length == 0)
                    continue;

                string dest = Path.Combine(includeDir, Path.GetFileName(path));
                File.WriteAllBytes(dest, glsl);
            }
        }

        private static string ComputeEngineShaderHash(string sourceName, byte[] srcData, string includeDir)
        {
            using var sha = SHA256.Create();
            sha.TransformBlock(srcData, 0, srcData.Length, null, 0);

            if (Directory.Exists(includeDir))
            {
                foreach (string includePath in Directory.GetFiles(includeDir, "*.glsl").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    byte[] inc = File.ReadAllBytes(includePath);
                    string name = Path.GetFileName(includePath);
                    byte[] nameBytes = Encoding.UTF8.GetBytes(name);
                    sha.TransformBlock(nameBytes, 0, nameBytes.Length, null, 0);
                    sha.TransformBlock(inc, 0, inc.Length, null, 0);
                }
            }

            byte[] sourceLabel = Encoding.UTF8.GetBytes(sourceName);
            sha.TransformFinalBlock(sourceLabel, 0, sourceLabel.Length);
            return Convert.ToHexString(sha.Hash!);
        }

        private static bool TryCompileMissingSpv(string spvName, out byte[]? data)
        {
            data = null;
            if (!spvName.EndsWith(".spv", StringComparison.OrdinalIgnoreCase))
                return false;

            string sourceName = spvName.Substring(0, spvName.Length - 4);

            foreach (string? dir in EnumerateWritableShaderDirs())
            {
                string srcPath = Path.Combine(dir, sourceName);
                if (!File.Exists(srcPath))
                    continue;

                string spvPath = Path.Combine(dir, spvName);
                EnsureCompiled(srcPath, spvPath);
                if (!File.Exists(spvPath))
                    continue;

                data = File.ReadAllBytes(spvPath);
                return true;
            }

            return TryCompileSpvFromEngineVfsSource(spvName, out data);
        }

        private static IEnumerable<string> EnumerateWritableShaderDirs()
        {
            if (Directory.Exists(SHADER_DIR))
                yield return SHADER_DIR;

            string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ShadersVK");
            if (Directory.Exists(local))
                yield return local;
        }

        private static void EnsureCompiled(string srcPath, string spvPath)
        {
            if (CompilerPath == null)
                return;

            if (!File.Exists(spvPath)
                || File.GetLastWriteTimeUtc(srcPath) > File.GetLastWriteTimeUtc(spvPath)
                || GlslIncludesNewerThan(srcPath, spvPath))
            {
                Compile(srcPath, spvPath);
                NoteShaderRecompiled(Path.GetFileName(srcPath));
                ClearShaderPathCache();
            }
        }

        static int _shadersRecompiled;

        /// <summary>Counts a recompiled shader; prints one summary line every 20 (no per-shader spam).</summary>
        public static void NoteShaderRecompiled(string name)
        {
            if (++_shadersRecompiled % 20 == 0)
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ShaderCompiler] {_shadersRecompiled} shaders recompiled so far (latest: {name})");
        }

        private static bool GlslIncludesNewerThan(string srcPath, string spvPath)
        {
            DateTime spvTime = File.GetLastWriteTimeUtc(spvPath);
            string? dir = Path.GetDirectoryName(srcPath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                return false;
            foreach (string inc in Directory.GetFiles(dir, "*.glsl"))
            {
                if (File.GetLastWriteTimeUtc(inc) > spvTime)
                    return true;
            }
            return false;
        }

        public static bool TryLoadShaderBytes(string filename, out byte[]? data)
        {
            try
            {
                data = LoadShaderBytes(filename);
                return true;
            }
            catch (FileNotFoundException)
            {
                data = null;
                return false;
            }
        }

        /// <summary>Compiles and caches a project-local GLSL stage with engine contract includes.</summary>
        public static byte[] LoadOrCompileProjectShader(string projectRelativePath)
        {
            string relative = projectRelativePath.Replace('/', Path.DirectorySeparatorChar);
            string source = Path.GetFullPath(Path.Combine(ProjectInfo.CurrentProjectPath, relative));
            string projectRoot = Path.GetFullPath(ProjectInfo.CurrentProjectPath)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!source.StartsWith(projectRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
                throw new FileNotFoundException($"Project GLSL shader not found: {projectRelativePath}", source);

            using var sha = SHA256.Create();
            byte[] src = File.ReadAllBytes(source);
            sha.TransformBlock(src, 0, src.Length, null, 0);
            foreach (string inc in Directory.GetFiles(SHADER_DIR, "*.glsl").OrderBy(static p => p, StringComparer.OrdinalIgnoreCase))
            {
                byte[] bytes = File.ReadAllBytes(inc);
                sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);

            string cacheDir = Path.Combine(VirtualInstall.ResolveWritableCacheDirectory("shader_cache"), "project");
            Directory.CreateDirectory(cacheDir);
            string target = Path.Combine(cacheDir, Convert.ToHexString(sha.Hash!) + "_" + Path.GetFileName(source) + ".spv");
            if (!File.Exists(target) && !CompileShader(source, target, out string errors, SHADER_DIR))
                throw new InvalidOperationException($"Failed to compile project shader '{projectRelativePath}':{Environment.NewLine}{errors}");
            return File.ReadAllBytes(target);
        }

        private static string ResolveShaderPath(string shaderDir, string filename)
        {
            if (_shaderPathCache.TryGetValue(filename, out var cached))
                return cached;

            // 1. Try absolute development path
            string absPath = Path.Combine(shaderDir, filename);
            if (File.Exists(absPath))
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ShaderLoader] Resolved: {absPath}");
                _shaderPathCache[filename] = absPath;
                return absPath;
            }

            // 2. Try relative output path
            string relPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ShadersVK", filename);
            if (File.Exists(relPath))
            {
                EngineDiagnostics.LogVerbose($"[ShaderLoader] Resolved: {relPath}");
                _shaderPathCache[filename] = relPath;
                return relPath;
            }

            // 3. Packed engine VFS (path returned for callers that still need a string key)
            string vfsPath = "ShadersVK/" + filename.Replace('\\', '/');
            if (ResourceManager.EngineFileExists(vfsPath))
            {
                EngineDiagnostics.LogVerbose($"[ShaderLoader] Resolved (engine.content): {vfsPath}");
                _shaderPathCache[filename] = vfsPath;
                return vfsPath;
            }

            _shaderPathCache[filename] = absPath;
            return absPath;
        }

        public static void ClearShaderPathCache() => _shaderPathCache.Clear();

        private static bool _splashCompiled = false;

        public static void CompileSplashShaders(string shaderDir)
        {
            if (CompilerPath == null)
            {
                Console.WriteLine($"[ShaderCompiler] ERROR: Compiler not found. Set VULKAN_SDK (current: {Environment.GetEnvironmentVariable("VULKAN_SDK") ?? "<unset>"}).");
                return;
            }

            if (!Directory.Exists(shaderDir))
            {
                Console.WriteLine($"[ShaderCompiler] Skipping splash/UI shaders — directory not found: {shaderDir}");
                return;
            }

            if (!_splashCompiled)
            {
                _splashCompiled = true;
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[ShaderCompiler] Compiling splash/UI shaders synchronously...");
            }

            string[] splashShaders =
            {
                "default.vert",
                "default.frag",
                "blur_chromatic.frag",
                "rounded_rect.frag",
                "glitch.frag",
                "video_yuv.frag"
            };
            foreach (var name in splashShaders)
            {
                string src = Path.Combine(shaderDir, name);
                if (File.Exists(src))
                {
                    string ext = Path.GetExtension(src);
                    string targetExt = ext == ".vert" || ext == ".frag" ? ext + ".spv" : ".spv";
                    string target = Path.Combine(shaderDir, Path.GetFileNameWithoutExtension(src) + targetExt);

                    if (!File.Exists(target) || File.GetLastWriteTime(src) > File.GetLastWriteTime(target))
                    {
                        Compile(src, target);
                    }
                }
            }
        }

        public static void CompileAllShaders(string shaderDir)
        {
            CompileShaderDirectory(shaderDir, ref _alreadyCompiled, "engine");
        }

        private static bool _editorShadersCompiled;

        public static void CompileEditorShaders()
        {
            CompileShaderDirectory(EDITOR_SHADER_DIR, ref _editorShadersCompiled, "editor");
        }

        private static void CompileShaderDirectory(string shaderDir, ref bool compiledFlag, string label)
        {
            if (CompilerPath == null)
            {
                Console.WriteLine($"[ShaderCompiler] ERROR: Compiler not found. Set VULKAN_SDK (current: {Environment.GetEnvironmentVariable("VULKAN_SDK") ?? "<unset>"}).");
                return;
            }

            if (!Directory.Exists(shaderDir))
            {
                Console.WriteLine($"[ShaderCompiler] Skipping {label} shaders — directory not found: {shaderDir}");
                return;
            }

            if (!compiledFlag)
            {
                compiledFlag = true;
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ShaderCompiler] Checking for {label} shader updates in {shaderDir}...");
            }

            var sourceFiles = Directory.GetFiles(shaderDir, "*.*")
                .Where(f => f.EndsWith(".rgen") || f.EndsWith(".rchit") || f.EndsWith(".rmiss") || f.EndsWith(".rahit") || f.EndsWith(".rint") || f.EndsWith(".comp") || f.EndsWith(".vert") || f.EndsWith(".frag") || f.EndsWith(".task") || f.EndsWith(".mesh"))
                .ToList();

            // Any .glsl is an #include-only helper (no entry point), so it never
            // gets its own .spv. A stale top-level .spv must therefore also be
            // rebuilt when ANY include changes. Track the newest .glsl mtime
            // across the shader dir and the engine shader dir.
            DateTime latestIncludeWriteTime = DateTime.MinValue;
            foreach (var dir in new[] { shaderDir, SHADER_DIR }.Distinct())
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var inc in Directory.GetFiles(dir, "*.glsl"))
                {
                    var t = File.GetLastWriteTime(inc);
                    if (t > latestIncludeWriteTime) latestIncludeWriteTime = t;
                }
            }

            int compileCount = 0;
            foreach (var src in sourceFiles)
            {
                // Skip shaders already handled by the splash screen compiler
                string name = Path.GetFileName(src);
                if (name is "default.vert" or "default.frag" or "blur_chromatic.frag" or "rounded_rect.frag" or "video_yuv.frag")
                    continue;
                if (IsLegacyUnusedDeferredShader(src))
                    continue;

                string ext = Path.GetExtension(src);
                string targetExt = ext + ".spv";
                string target = Path.Combine(shaderDir, Path.GetFileNameWithoutExtension(src) + targetExt);

                bool sourceNewer = !File.Exists(target) || File.GetLastWriteTime(src) > File.GetLastWriteTime(target);
                bool includeNewer = File.Exists(target) && latestIncludeWriteTime > File.GetLastWriteTime(target);
                if (sourceNewer || includeNewer)
                {
                    Compile(src, target);
                    compileCount++;
                }
            }

            // SER raygen: same source as rt_gen.rgen with -DUSE_SER=1 (hitObject + reorderThread).
            if (CompileSerRaygenVariant(shaderDir, latestIncludeWriteTime))
                compileCount++;

            if (compileCount == 0)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ShaderCompiler] All {label} shaders are up to date.");
            }
            else
            {
                ClearShaderPathCache();
            }
        }

        /// <summary>
        /// Builds rt_gen_ser.rgen.spv from rt_gen.rgen with USE_SER enabled.
        /// Returns true when a compile ran.
        /// </summary>
        private static bool CompileSerRaygenVariant(string shaderDir, DateTime latestIncludeWriteTime)
        {
            string src = Path.Combine(shaderDir, "rt_gen.rgen");
            if (!File.Exists(src))
                return false;

            string target = Path.Combine(shaderDir, "rt_gen_ser.rgen.spv");
            bool sourceNewer = !File.Exists(target) || File.GetLastWriteTime(src) > File.GetLastWriteTime(target);
            bool includeNewer = File.Exists(target) && latestIncludeWriteTime > File.GetLastWriteTime(target);
            if (!sourceNewer && !includeNewer)
                return false;

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[ShaderCompiler] Compiling rt_gen.rgen -> rt_gen_ser.rgen.spv (USE_SER)...");
            CompileShader(src, target, out _, null, "USE_SER=1");
            return true;
        }

        private static void Compile(string src, string target)
        {
            if (IsLegacyUnusedDeferredShader(src))
                return;

            global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[ShaderCompiler] Compiling {Path.GetFileName(src)} -> {Path.GetFileName(target)}...");

            // Use --target-env spirv1.6 for glslang; -I enables #include for shared headers
            string includeDir = Path.GetDirectoryName(src) ?? SHADER_DIR;
            string args = $"--target-env spirv1.6 -R -I\"{includeDir}\" -V \"{src}\" -o \"{target}\"";

            var startInfo = new ProcessStartInfo
            {
                FileName = CompilerPath!,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);
            process!.WaitForExit();
            string output = process.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"Shader failed to compile: {Path.GetFileName(src)}\n{output}\n{error}");
            }

            // Progress readout: one line every 50 shaders compiled this session.
            _compiledShaderCount++;
            if (_compiledShaderCount % 50 == 0)
                Console.WriteLine($"[ShaderCompiler] {_compiledShaderCount} shaders compiled so far (latest: {Path.GetFileName(src)})");
        }

        private static int _compiledShaderCount;

        /// <summary>
        /// OpenGL-only sources that must not be compiled to SPIR-V (Vulkan uses other paths:
        /// deferred_light_clustered, hiz_downsample.comp, ssr_depth_pyramid.comp, etc.).
        /// </summary>
        private static bool IsLegacyUnusedDeferredShader(string src)
        {
            string name = Path.GetFileName(src);
            return name is "deferred_geom.vert" or "deferred_geom.frag"
                or "deferred_light.vert" or "deferred_light.frag"
                or "depth_pyramid.frag";
        }

        public static bool CompileShader(string src, string target, out string errors, string? additionalIncludeDir = null, params string[] macros)
        {
            errors = "";
            if (IsLegacyUnusedDeferredShader(src))
                return true;
            if (CompilerPath == null)
            {
                errors = $"Compiler not found. Set VULKAN_SDK (current: {Environment.GetEnvironmentVariable("VULKAN_SDK") ?? "<unset>"}).";
                return false;
            }

            // Use --target-env spirv1.6 for glslang; -I enables #include for shared headers.
            // Always search VirtualEngine/ShadersVK so generated project/material shaders can
            // #include engine headers such as specular_aa.glsl.
            string includeDir = Path.GetDirectoryName(src) ?? SHADER_DIR;
            var includePaths = new List<string>();
            if (!string.IsNullOrEmpty(includeDir))
                includePaths.Add(includeDir);
            if (!string.IsNullOrEmpty(additionalIncludeDir) &&
                !includePaths.Any(p => string.Equals(p, additionalIncludeDir, StringComparison.OrdinalIgnoreCase)))
                includePaths.Add(additionalIncludeDir);
            if (Directory.Exists(SHADER_DIR) &&
                !includePaths.Any(p => string.Equals(p, SHADER_DIR, StringComparison.OrdinalIgnoreCase)))
                includePaths.Add(SHADER_DIR);

            string includeArgs = string.Concat(includePaths.Select(p => $" -I\"{p}\""));
            string defineArgs = "";
            if (macros != null)
            {
                foreach (string macro in macros)
                {
                    if (!string.IsNullOrWhiteSpace(macro))
                        defineArgs += $" -D{macro.Trim()}";
                }
            }
            string args = $"--target-env spirv1.6 -R{includeArgs}{defineArgs} -V \"{src}\" -o \"{target}\"";
            
            var startInfo = new ProcessStartInfo
            {
                FileName = CompilerPath!,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            try {
                using (var process = Process.Start(startInfo))
                {
                    process!.WaitForExit();
                    string output = process.StandardOutput.ReadToEnd();
                    string error = process.StandardError.ReadToEnd();

                    if (process.ExitCode != 0)
                    {
                        errors = output + "\n" + error;
                        throw new InvalidOperationException(
                            $"Shader failed to compile: {Path.GetFileName(src)}\n{errors}");
                    }
                    return true;
                }
            } catch (InvalidOperationException) {
                throw;
            } catch (Exception ex) {
                errors = ex.Message;
                throw new InvalidOperationException(
                    $"Shader failed to compile: {Path.GetFileName(src)}\n{ex.Message}", ex);
            }
        }

        private static string FindRepoRoot()
        {
            if (VirtualInstall.IsInstallerRuntime)
                return AppDomain.CurrentDomain.BaseDirectory;

            string? dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 12 && !string.IsNullOrEmpty(dir); i++)
            {
                if (Directory.Exists(Path.Combine(dir, "VirtualEngine", "ShadersVK")))
                    return dir;
                dir = Directory.GetParent(dir)?.FullName;
            }

            return @"C:\GameProjects\Virtual3D";
        }
    }
}
