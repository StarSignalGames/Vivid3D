using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VirtualEditor.AI
{
    /// <summary>
    /// Client for the out-of-process SdWorker (Vulkan Stable Diffusion).
    /// Image gen runs in a separate process so LLamaSharp Vulkan can stay loaded
    /// in the editor at the same time (in-process dual Vulkan heap-corrupts: 0xC0000374).
    /// </summary>
    public sealed class AIImageGenService : IDisposable
    {
        private static AIImageGenService? _instance;
        public static AIImageGenService Instance => _instance ??= new AIImageGenService();

        private readonly SemaphoreSlim _initLock = new(1, 1);
        private readonly SemaphoreSlim _generationLock = new(1, 1);
        private readonly object _writeLock = new();
        private readonly ConcurrentQueue<string> _outQueue = new();
        private readonly SemaphoreSlim _lineSignal = new(0, int.MaxValue);

        private Process? _worker;
        private StreamWriter? _stdin;
        private CancellationTokenSource? _readCts;
        private Task? _readTask;
        private bool _isInitialized;
        private bool _isLoading;
        private string _backendSummary = "unknown";
        private string _loadedNativePath = "unknown";

        public bool IsInitialized => _isInitialized;
        public bool IsLoading => _isLoading;

        public static string ResolveModelPath()
        {
            string[] candidates =
            {
                @"C:\GameProjects\Virtual3D\Models\LLM\DreamShaper_8_pruned.safetensors",
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Models", "LLM", "DreamShaper_8_pruned.safetensors"),
                Path.Combine(Directory.GetCurrentDirectory(), "Models", "LLM", "DreamShaper_8_pruned.safetensors"),
                @"C:\GameProjects\Virtual3D\Models\DreamShaper_8_pruned.safetensors"
            };

            foreach (var candidate in candidates)
            {
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }

            return candidates[0];
        }

        public static string OutputDirectory
        {
            get
            {
                string dir = @"C:\GameProjects\Virtual3D\GeneratedImages";
                if (!Directory.Exists(dir))
                {
                    try { Directory.CreateDirectory(dir); } catch { }
                }
                return dir;
            }
        }

        private static string ResolveWorkerExe()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(baseDir, "SdWorker", "SdWorker.exe"),
                Path.Combine(baseDir, "SdWorker.exe"),
                Path.Combine(baseDir, "..", "..", "..", "..", "SdWorker", "bin", "x64", "Debug", "net11.0-windows", "SdWorker.exe"),
                Path.Combine(baseDir, "..", "..", "..", "..", "SdWorker", "bin", "x64", "Release", "net11.0-windows", "SdWorker.exe"),
                Path.Combine(baseDir, "..", "..", "..", "..", "SdWorker", "bin", "Debug", "net11.0-windows", "SdWorker.exe"),
            };
            foreach (var c in candidates)
            {
                string full = Path.GetFullPath(c);
                if (File.Exists(full))
                    return full;
            }
            return Path.GetFullPath(candidates[0]);
        }

        public async Task EnsureModelLoadedAsync(Action<string>? statusReporter = null, CancellationToken cancellationToken = default)
        {
            if (_isInitialized && _worker is { HasExited: false })
                return;

            await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_isInitialized && _worker is { HasExited: false })
                    return;

                _isLoading = true;
                string modelPath = ResolveModelPath();
                if (!File.Exists(modelPath))
                    throw new FileNotFoundException($"Diffusion model not found at '{modelPath}'.", modelPath);

                string modelName = Path.GetFileName(modelPath);
                statusReporter?.Invoke($"[Loading Image model: {modelName}...]\n");

                await EnsureWorkerStartedAsync(null, cancellationToken).ConfigureAwait(false);

                var lines = await SendCommandAwaitAsync(
                    $"LOAD|{modelPath}",
                    l => l.StartsWith("READY|", StringComparison.OrdinalIgnoreCase)
                         || l.StartsWith("ERR|", StringComparison.OrdinalIgnoreCase),
                    statusReporter: null,
                    cancellationToken).ConfigureAwait(false);

                string? err = lines.Find(l => l.StartsWith("ERR|", StringComparison.OrdinalIgnoreCase));
                if (err != null)
                    throw new InvalidOperationException(err.Substring(4));

                string? ready = lines.Find(l => l.StartsWith("READY|", StringComparison.OrdinalIgnoreCase));
                if (ready != null)
                {
                    string[] parts = ready.Split('|');
                    if (parts.Length >= 2) _backendSummary = parts[1];
                    if (parts.Length >= 3) _loadedNativePath = parts[2];
                }

                _isInitialized = true;
                statusReporter?.Invoke("[Loaded image model]\n\n");
            }
            finally
            {
                _isLoading = false;
                _initLock.Release();
            }
        }

        public async Task<string> GenerateImageAsync(
            string prompt,
            Action<int, int, int>? onProgress = null,
            Action<string>? statusReporter = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(prompt))
                throw new ArgumentException("Prompt cannot be empty.", nameof(prompt));

            await EnsureModelLoadedAsync(statusReporter, cancellationToken).ConfigureAwait(false);

            await _generationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                string outPath = Path.Combine(
                    OutputDirectory,
                    $"img_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString().Substring(0, 8)}.png");
                string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(prompt));
                string cmd = $"GEN|512|512|20|7|{outPath}|{b64}";

                var lines = await SendCommandAwaitAsync(
                    cmd,
                    l => l.StartsWith("DONE|", StringComparison.OrdinalIgnoreCase)
                         || l.StartsWith("ERR|", StringComparison.OrdinalIgnoreCase),
                    statusReporter: null,
                    cancellationToken,
                    onProgress).ConfigureAwait(false);

                string? err = lines.Find(l => l.StartsWith("ERR|", StringComparison.OrdinalIgnoreCase));
                if (err != null)
                    throw new InvalidOperationException(err.Substring(4));

                string? done = lines.Find(l => l.StartsWith("DONE|", StringComparison.OrdinalIgnoreCase));
                if (done == null)
                    throw new InvalidOperationException("SdWorker did not return DONE.");

                string[] parts = done.Split('|');
                return parts.Length >= 2 ? parts[1] : outPath;
            }
            finally
            {
                _generationLock.Release();
            }
        }

        public async Task UnloadAsync(Action<string>? statusReporter = null, CancellationToken cancellationToken = default)
        {
            await _generationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (_worker == null)
                        return;

                    statusReporter?.Invoke("[Unloading image model worker...]\n");
                    try { WriteLine("QUIT"); } catch { }
                    try
                    {
                        if (_worker is { HasExited: false } && !_worker.WaitForExit(5000))
                            _worker.Kill(entireProcessTree: true);
                    }
                    catch { }

                    await StopReaderAsync().ConfigureAwait(false);
                    CleanupWorker();
                    _isInitialized = false;
                    _backendSummary = "unloaded";
                    _loadedNativePath = "unloaded";
                    statusReporter?.Invoke("[Image model unloaded.]\n");
                }
                finally
                {
                    _initLock.Release();
                }
            }
            finally
            {
                _generationLock.Release();
            }
        }

        private async Task EnsureWorkerStartedAsync(Action<string>? statusReporter, CancellationToken cancellationToken)
        {
            if (_worker is { HasExited: false } && _stdin != null && _readTask != null)
                return;

            await StopReaderAsync().ConfigureAwait(false);
            CleanupWorker();

            string exe = ResolveWorkerExe();
            if (!File.Exists(exe))
            {
                throw new FileNotFoundException(
                    $"SdWorker.exe not found at '{exe}'. Rebuild the editor so SdWorker is copied to output.",
                    exe);
            }

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? AppDomain.CurrentDomain.BaseDirectory,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            };

            _worker = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (!_worker.Start())
                throw new InvalidOperationException("Failed to start SdWorker process.");

            _stdin = new StreamWriter(_worker.StandardInput.BaseStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            };

            _worker.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data))
                    Console.WriteLine($"[SdWorker stderr] {e.Data}");
            };
            _worker.BeginErrorReadLine();

            _readCts = new CancellationTokenSource();
            var reader = _worker.StandardOutput;
            var cts = _readCts;
            _readTask = Task.Run(async () =>
            {
                try
                {
                    while (!cts.IsCancellationRequested)
                    {
                        string? line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
                        if (line == null) break;
                        _outQueue.Enqueue(line);
                        try { _lineSignal.Release(); } catch { }
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SdWorker reader] {ex.Message}");
                }
            }, cts.Token);

            // Wait for startup STATUS line (best-effort)
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(5000);
                while (!timeout.IsCancellationRequested)
                {
                    if (_outQueue.TryPeek(out _))
                        break;
                    await _lineSignal.WaitAsync(200, timeout.Token).ConfigureAwait(false);
                }
            }
            catch { }

            while (_outQueue.TryDequeue(out string? startup))
                RelayLine(startup, statusReporter, null);
        }

        private void WriteLine(string line)
        {
            lock (_writeLock)
            {
                if (_stdin == null || _worker == null || _worker.HasExited)
                    throw new InvalidOperationException("SdWorker is not running.");
                _stdin.WriteLine(line);
            }
        }

        private async Task<List<string>> SendCommandAwaitAsync(
            string command,
            Func<string, bool> terminal,
            Action<string>? statusReporter,
            CancellationToken cancellationToken,
            Action<int, int, int>? onProgress = null)
        {
            var collected = new List<string>();
            WriteLine(command);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));

            while (true)
            {
                timeout.Token.ThrowIfCancellationRequested();

                if (_outQueue.TryDequeue(out string? line))
                {
                    collected.Add(line);
                    RelayLine(line, statusReporter, onProgress);
                    if (terminal(line))
                        return collected;
                    continue;
                }

                if (_worker is { HasExited: true })
                    throw new InvalidOperationException($"SdWorker exited unexpectedly (code {_worker.ExitCode}).");

                await _lineSignal.WaitAsync(1000, timeout.Token).ConfigureAwait(false);
            }
        }

        private static void RelayLine(string line, Action<string>? statusReporter, Action<int, int, int>? onProgress)
        {
            // Chat UI only surfaces progress; other worker chatter stays silent.
            if (line.StartsWith("PROGRESS|", StringComparison.OrdinalIgnoreCase))
            {
                string[] p = line.Split('|');
                if (p.Length >= 4
                    && int.TryParse(p[1], out int step)
                    && int.TryParse(p[2], out int steps)
                    && int.TryParse(p[3], out int pct))
                {
                    onProgress?.Invoke(step, steps, pct);
                }
            }
        }

        private async Task StopReaderAsync()
        {
            try { _readCts?.Cancel(); } catch { }
            if (_readTask != null)
            {
                try { await Task.WhenAny(_readTask, Task.Delay(1000)).ConfigureAwait(false); } catch { }
            }
            _readTask = null;
            try { _readCts?.Dispose(); } catch { }
            _readCts = null;
            while (_outQueue.TryDequeue(out _)) { }
        }

        private void CleanupWorker()
        {
            try { _stdin?.Dispose(); } catch { }
            _stdin = null;
            try
            {
                if (_worker != null && !_worker.HasExited)
                    _worker.Kill(entireProcessTree: true);
            }
            catch { }
            try { _worker?.Dispose(); } catch { }
            _worker = null;
        }

        public void Dispose()
        {
            try { WriteLine("QUIT"); } catch { }
            try { _worker?.WaitForExit(2000); } catch { }
            try { _readCts?.Cancel(); } catch { }
            CleanupWorker();
            _isInitialized = false;
        }
    }
}
