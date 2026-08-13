using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Virtual3D.Core;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>
    /// Resolves and compiles VirtualEngine/ShadersDX HLSL sources to DXIL bytecode using dxc.exe.
    /// Mirrors the discovery / caching pattern of Virtual3D.Draw.VulkanShaderCompiler, scoped to DX12.
    /// </summary>
    internal static class DX12ShaderCompiler
    {
        internal enum ShaderKind { Vertex, Fragment, Compute }

        private static readonly Lazy<string> RepoRoot = new(FindRepoRoot);
        public static string SHADER_DIR => Path.Combine(RepoRoot.Value, "VirtualEngine", "ShadersDX");
        public static string COMMON_DIR => Path.Combine(SHADER_DIR, "Common");

        private static readonly Lazy<string?> CompilerPathLazy = new(ResolveDxcPath);
        public static string? CompilerPath => CompilerPathLazy.Value;

        private static readonly Dictionary<string, byte[]> _bytecodeCache = new(StringComparer.OrdinalIgnoreCase);

        public static byte[] LoadOrCompile(string filename, ShaderKind kind, bool bindless = false)
        {
            string normalized = filename.Replace('\\', '/');
            // Do NOT return a filename-only memory hit before hashing sources — that pinned stale
            // DXIL for the whole editor process (play-mode restart looked like "shader edits do nothing").
            string? hlslPath = null;
            foreach (string dir in EnumerateShaderDirs())
            {
                string candidate = Path.Combine(dir, normalized.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase)
                    ? normalized
                    : normalized.EndsWith(".dxil", StringComparison.OrdinalIgnoreCase)
                        ? normalized[..^5] + ".hlsl"
                        : normalized + ".hlsl");
                if (File.Exists(candidate))
                {
                    hlslPath = candidate;
                    break;
                }
            }

            string contentKey;
            if (hlslPath != null)
            {
                string hash = ComputeShaderHash(hlslPath, kind, bindless);
                contentKey = hash + "|" + normalized + (bindless ? "#bindless" : "");
                if (_bytecodeCache.TryGetValue(contentKey, out byte[]? cachedByHash))
                    return cachedByHash;
            }
            else
            {
                contentKey = normalized + (bindless ? "#bindless" : "");
                if (_bytecodeCache.TryGetValue(contentKey, out byte[]? cached))
                    return cached;
            }

            string baseName = normalized.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase)
                ? normalized[..^5]
                : normalized.EndsWith(".dxil", StringComparison.OrdinalIgnoreCase)
                    ? normalized[..^5]
                    : normalized;
            string hlslName = baseName + ".hlsl";
            string dxilName = baseName + ".dxil";

            foreach (string dir in EnumerateShaderDirs())
            {
                string path = Path.Combine(dir, hlslName);
                string dxilPath = Path.Combine(dir, dxilName);

                if (File.Exists(path))
                {
                    string? cachedDxil = EnsureCompiledToCache(path, kind, bindless);
                    if (cachedDxil != null && File.Exists(cachedDxil))
                    {
                        byte[] data = File.ReadAllBytes(cachedDxil);
                        string hash = ComputeShaderHash(path, kind, bindless);
                        _bytecodeCache[hash + "|" + normalized + (bindless ? "#bindless" : "")] = data;
                        Console.WriteLine($"[DX12ShaderCompiler] load {hlslName} hash={hash[..16]}… ({data.Length} bytes)");
                        return data;
                    }
                }

                if (File.Exists(dxilPath))
                {
                    byte[] data = File.ReadAllBytes(dxilPath);
                    _bytecodeCache[contentKey] = data;
                    Console.WriteLine($"[DX12ShaderCompiler] WARNING: using prebuilt {dxilName} (HLSL compile unavailable) — edits to .hlsl will be ignored!");
                    return data;
                }
            }

            throw new FileNotFoundException(
                $"DX12 shader not found (checked {string.Join(", ", EnumerateShaderDirs())}) and dxc.exe was unable to compile it. " +
                $"Set VIRTUAL3D_DXC or VULKAN_SDK to a Windows/Vulkan SDK containing dxc.exe.",
                filename);
        }

        /// <summary>Compiles and caches a project-local HLSL stage with engine Common includes.</summary>
        public static byte[] LoadOrCompileProjectShader(string projectRelativePath, ShaderKind kind)
        {
            string relative = projectRelativePath.Replace('/', Path.DirectorySeparatorChar);
            string source = Path.GetFullPath(Path.Combine(ProjectInfo.CurrentProjectPath, relative));
            string projectRoot = Path.GetFullPath(ProjectInfo.CurrentProjectPath)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!source.StartsWith(projectRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
                throw new FileNotFoundException($"Project HLSL shader not found: {projectRelativePath}", source);

            string? cached = EnsureCompiledToCache(source, kind, bindless: false);
            if (cached == null || !File.Exists(cached))
                throw new InvalidOperationException($"Unable to compile project shader '{projectRelativePath}'.");
            return File.ReadAllBytes(cached);
        }

        public static bool TryLoadOrCompile(string filename, ShaderKind kind, out byte[]? data, bool bindless = false)
        {
            try
            {
                data = LoadOrCompile(filename, kind, bindless);
                return true;
            }
            catch (FileNotFoundException)
            {
                data = null;
                return false;
            }
        }

        /// <summary>Content hash of an HLSL source (+ Common includes). Used to detect hot-reload.</summary>
        public static string? TryGetSourceHash(string filename, ShaderKind kind, bool bindless = false)
        {
            string normalized = filename.Replace('\\', '/');
            string hlslName = normalized.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase)
                ? normalized
                : normalized + ".hlsl";
            foreach (string dir in EnumerateShaderDirs())
            {
                string path = Path.Combine(dir, hlslName);
                if (File.Exists(path))
                    return ComputeShaderHash(path, kind, bindless);
            }
            return null;
        }

        private static IEnumerable<string> EnumerateShaderDirs()
        {
            // Repo sources first (edit VirtualEngine/ShadersDX → soft reload / restart picks it up).
            if (Directory.Exists(SHADER_DIR))
                yield return SHADER_DIR;

            string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ShadersDX");
            if (Directory.Exists(local)
                && !string.Equals(Path.GetFullPath(local), Path.GetFullPath(SHADER_DIR), StringComparison.OrdinalIgnoreCase))
                yield return local;
        }

        /// <summary>Compiles (if stale) into a content-hashed cache dir and returns the cached .dxil path, or null if dxc.exe is unavailable.</summary>
        private static string? EnsureCompiledToCache(string hlslPath, ShaderKind kind, bool bindless)
        {
            if (CompilerPath == null)
                return null;

            string cacheDir = Path.Combine(AppContext.BaseDirectory, "shader_cache_dx12");
            Directory.CreateDirectory(cacheDir);

            // Nuke stale entries for this shader name so a bad/partial compile can't stick forever.
            // (Hash folders can accumulate; we only delete matches for this HLSL basename.)
            string baseName = Path.GetFileNameWithoutExtension(hlslPath);
            foreach (string stale in Directory.GetFiles(cacheDir, "*_" + baseName + ".dxil"))
            {
                // Keep the entry for the current hash; delete older hashes of the same shader.
                // Actual keep decision happens after hash is computed below.
                _ = stale;
            }

            string hash = ComputeShaderHash(hlslPath, kind, bindless);
            string cachedDxil = Path.Combine(cacheDir, hash + "_" + baseName + ".dxil");

            foreach (string stale in Directory.GetFiles(cacheDir, "*_" + baseName + ".dxil"))
            {
                if (!string.Equals(stale, cachedDxil, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(stale); } catch { /* best effort */ }
                }
            }

            if (File.Exists(cachedDxil))
            {
                Console.WriteLine($"[DX12ShaderCompiler] cache hit {Path.GetFileName(hlslPath)} -> {Path.GetFileName(cachedDxil)}");
                Console.WriteLine($"[DX12ShaderCompiler]   src={hlslPath} WriteTime={File.GetLastWriteTimeUtc(hlslPath):o}");
                return cachedDxil;
            }

            string profile = TargetProfile(kind, bindless);
            Console.WriteLine($"[DX12ShaderCompiler] compiling {hlslPath} ({profile}) -> {Path.GetFileName(cachedDxil)}");
            Console.WriteLine($"[DX12ShaderCompiler]   SHADER_DIR={SHADER_DIR}");
            Console.WriteLine($"[DX12ShaderCompiler]   src WriteTime={File.GetLastWriteTimeUtc(hlslPath):o}  cacheDir={cacheDir}");
            if (!Compile(hlslPath, cachedDxil, profile, out string errors))
            {
                Console.WriteLine($"[DX12ShaderCompiler] Failed to compile {Path.GetFileName(hlslPath)} ({profile}): {errors}");
                return null;
            }

            Console.WriteLine($"[DX12ShaderCompiler] compiled OK {Path.GetFileName(hlslPath)} hash={hash[..16]}…");
            return cachedDxil;
        }

        private static string ComputeShaderHash(string hlslPath, ShaderKind kind, bool bindless)
        {
            using var sha = SHA256.Create();
            byte[] src = File.ReadAllBytes(hlslPath);
            sha.TransformBlock(src, 0, src.Length, null, 0);

            if (Directory.Exists(COMMON_DIR))
            {
                foreach (string inc in Directory.GetFiles(COMMON_DIR, "*.hlsli").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    byte[] incBytes = File.ReadAllBytes(inc);
                    byte[] nameBytes = Encoding.UTF8.GetBytes(Path.GetFileName(inc));
                    sha.TransformBlock(nameBytes, 0, nameBytes.Length, null, 0);
                    sha.TransformBlock(incBytes, 0, incBytes.Length, null, 0);
                }
            }

            byte[] tail = Encoding.UTF8.GetBytes($"{kind}|{bindless}|{TargetProfile(kind, bindless)}|{Path.GetFileName(hlslPath)}");
            sha.TransformFinalBlock(tail, 0, tail.Length);
            return Convert.ToHexString(sha.Hash!);
        }

        private static string TargetProfile(ShaderKind kind, bool bindless)
        {
            _ = bindless; // all entry points target SM 6.6
            return kind switch
            {
                // Always SM 6.6: compute Sample() needs derivatives; bindless heap indexing needs 6.6+.
                ShaderKind.Vertex => "vs_6_6",
                ShaderKind.Fragment => "ps_6_6",
                ShaderKind.Compute => "cs_6_6",
                _ => "vs_6_6"
            };
        }

        private static bool Compile(string src, string target, string profile, out string errors)
        {
            errors = "";
            if (CompilerPath == null)
            {
                errors = "dxc.exe not found. Set VIRTUAL3D_DXC or VULKAN_SDK.";
                return false;
            }

            string includeDir = Path.GetDirectoryName(src) ?? SHADER_DIR;
            string args = $"-T {profile} -E main -I \"{includeDir}\" -I \"{COMMON_DIR}\" -Fo \"{target}\" \"{src}\"";

            var startInfo = new ProcessStartInfo
            {
                FileName = CompilerPath,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            try
            {
                using var process = Process.Start(startInfo);
                process!.WaitForExit();
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();

                if (process.ExitCode != 0)
                {
                    errors = output + "\n" + error;
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                errors = ex.Message;
                return false;
            }
        }

        private static string? ResolveDxcPath()
        {
            foreach (string candidate in EnumerateDxcCandidates())
            {
                if (File.Exists(candidate))
                {
                    Console.WriteLine($"[DX12ShaderCompiler] Using dxc: {candidate}");
                    return candidate;
                }
            }

            // Let ProcessStartInfo's own PATH search resolve a bare "dxc.exe" (works when dxc is
            // installed via Windows SDK's dxc and registered on PATH, or via `winget`/`vcpkg`).
            Console.WriteLine("[DX12ShaderCompiler] dxc.exe not found in known SDK locations; falling back to PATH lookup ('dxc.exe'). Set VIRTUAL3D_DXC to override.");
            return "dxc.exe";
        }

        private static IEnumerable<string> EnumerateDxcCandidates()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string? overridePath = Environment.GetEnvironmentVariable("VIRTUAL3D_DXC");
            if (!string.IsNullOrWhiteSpace(overridePath) && seen.Add(overridePath))
                yield return overridePath;

            if (OperatingSystem.IsWindows())
            {
                const string vulkanRoot = @"C:\VulkanSDK";
                if (Directory.Exists(vulkanRoot))
                {
                    foreach (string versionDir in Directory.GetDirectories(vulkanRoot)
                                 .OrderByDescending(static d => d, StringComparer.OrdinalIgnoreCase))
                    {
                        string p = Path.Combine(versionDir, "Bin", "dxc.exe");
                        if (seen.Add(p))
                            yield return p;
                    }
                }

                string? vulkanSdk = Environment.GetEnvironmentVariable("VULKAN_SDK");
                if (!string.IsNullOrWhiteSpace(vulkanSdk))
                {
                    string p = Path.Combine(vulkanSdk.TrimEnd('\\', '/'), "Bin", "dxc.exe");
                    if (seen.Add(p))
                        yield return p;
                }

                const string windowsKitsRoot = @"C:\Program Files (x86)\Windows Kits\10\bin";
                if (Directory.Exists(windowsKitsRoot))
                {
                    foreach (string versionDir in Directory.GetDirectories(windowsKitsRoot)
                                 .OrderByDescending(static d => d, StringComparer.OrdinalIgnoreCase))
                    {
                        string p = Path.Combine(versionDir, "x64", "dxc.exe");
                        if (seen.Add(p))
                            yield return p;
                    }
                }
            }
            else
            {
                string? vulkanSdk = Environment.GetEnvironmentVariable("VULKAN_SDK");
                if (!string.IsNullOrWhiteSpace(vulkanSdk))
                {
                    string p = Path.Combine(vulkanSdk.TrimEnd('/'), "bin", "dxc");
                    if (seen.Add(p))
                        yield return p;
                }
            }
        }

        private static string FindRepoRoot()
        {
            string? dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 12 && !string.IsNullOrEmpty(dir); i++)
            {
                if (Directory.Exists(Path.Combine(dir, "VirtualEngine", "ShadersDX")))
                    return dir;
                dir = Directory.GetParent(dir)?.FullName;
            }

            return @"C:\GameProjects\Virtual3D";
        }
    }
}
