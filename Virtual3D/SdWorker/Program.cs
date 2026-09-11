using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SdWorker;

/// <summary>
/// Out-of-process image worker using official stable-diffusion.cpp Windows Vulkan binaries
/// (sd-server / sd-cli). StableDiffusion.NET's older Vulkan DLL heap-crashes on RX 7700 XT;
/// the leejet win-vulkan build enumerates the AMD GPU correctly.
///
/// Line protocol (UTF-8), one command per line:
///   LOAD|&lt;modelPath&gt;
///   GEN|&lt;w&gt;|&lt;h&gt;|&lt;steps&gt;|&lt;cfg&gt;|&lt;outPath&gt;|&lt;base64Prompt&gt;
///   PING
///   QUIT
/// </summary>
internal static class Program
{
    private static Process? _server;
    private static int _port = 17861;
    private static string _modelPath = "";
    private static string _backend = "unknown";
    private static string _nativeDir = "";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };

    private static int Main(string[] args)
    {
        Console.InputEncoding = Encoding.UTF8;
        Console.OutputEncoding = Encoding.UTF8;

        _nativeDir = ResolveNativeDir();
        Write($"STATUS|SdWorker started (sd.cpp Vulkan) native={_nativeDir}");

        string? line;
        while ((line = Console.ReadLine()) != null)
        {
            line = line.Trim().TrimStart('\uFEFF');
            if (line.Length == 0) continue;

            try
            {
                if (line.Equals("PING", StringComparison.OrdinalIgnoreCase))
                {
                    Write($"PONG|{_backend}|{(_server is { HasExited: false } ? "loaded" : "idle")}");
                    continue;
                }

                if (line.Equals("QUIT", StringComparison.OrdinalIgnoreCase))
                {
                    StopServer();
                    Write("BYE");
                    return 0;
                }

                if (line.StartsWith("LOAD|", StringComparison.OrdinalIgnoreCase))
                {
                    LoadModel(line.Substring(5));
                    continue;
                }

                if (line.StartsWith("GEN|", StringComparison.OrdinalIgnoreCase))
                {
                    string[] parts = line.Split('|', 7);
                    if (parts.Length < 7)
                    {
                        Write("ERR|GEN requires GEN|w|h|steps|cfg|outPath|base64Prompt");
                        continue;
                    }

                    int w = int.Parse(parts[1]);
                    int h = int.Parse(parts[2]);
                    int steps = int.Parse(parts[3]);
                    float cfg = float.Parse(parts[4], System.Globalization.CultureInfo.InvariantCulture);
                    string outPath = parts[5];
                    string prompt = Encoding.UTF8.GetString(Convert.FromBase64String(parts[6]));
                    Generate(prompt, w, h, steps, cfg, outPath);
                    continue;
                }

                Write($"ERR|Unknown command: {line.Split('|')[0]}");
            }
            catch (Exception ex)
            {
                Write($"ERR|{Sanitize(ex.Message)}");
            }
        }

        StopServer();
        return 0;
    }

    private static string ResolveNativeDir()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(baseDir, "native-sd"),
            Path.Combine(baseDir, "..", "native-sd", "extract"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "native-sd", "extract")),
            @"C:\GameProjects\Virtual3D\SdWorker\native-sd\extract",
        };
        foreach (var c in candidates)
        {
            string full = Path.GetFullPath(c);
            if (File.Exists(Path.Combine(full, "sd-server.exe")))
                return full;
        }
        return Path.GetFullPath(candidates[0]);
    }

    private static void LoadModel(string modelPath)
    {
        if (!File.Exists(modelPath))
            throw new FileNotFoundException($"Model not found: {modelPath}");

        string serverExe = Path.Combine(_nativeDir, "sd-server.exe");
        string cliExe = Path.Combine(_nativeDir, "sd-cli.exe");
        if (!File.Exists(serverExe))
            throw new FileNotFoundException($"sd-server.exe not found in '{_nativeDir}'");

        Write($"STATUS|Loading Image model: {Path.GetFileName(modelPath)}...");
        Write($"DEBUG|Using official sd.cpp Vulkan binaries from {_nativeDir}");

        // Prove GPU device before loading weights.
        if (File.Exists(cliExe))
        {
            Write("STATUS|Enumerating Vulkan devices...");
            var devices = RunCapture(cliExe, "--list-devices", _nativeDir, TimeSpan.FromSeconds(30));
            foreach (var d in devices)
            {
                if (!string.IsNullOrWhiteSpace(d))
                    Write($"DEBUG|device: {d.Trim()}");
            }
            bool hasVulkan = devices.Any(d => d.Contains("Vulkan", StringComparison.OrdinalIgnoreCase)
                                              || d.Contains("AMD", StringComparison.OrdinalIgnoreCase)
                                              || d.Contains("Radeon", StringComparison.OrdinalIgnoreCase));
            if (!hasVulkan)
                Write("DEBUG|WARNING: no AMD/Vulkan device line seen in --list-devices");
            else
                Write("DEBUG|AMD/Vulkan device detected");
        }

        StopServer();
        _modelPath = modelPath;
        _port = FindFreePort(17861);
        _backend = "VULKAN (GPU)";

        Write($"STATUS|Starting sd-server on 127.0.0.1:{_port} (Vulkan0)...");
        var psi = new ProcessStartInfo
        {
            FileName = serverExe,
            WorkingDirectory = _nativeDir,
            Arguments =
                $"-m \"{modelPath}\" --backend vulkan0 --listen-ip 127.0.0.1 --listen-port {_port} --vae-tiling --log-level info",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        _server = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _server.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                Write($"LOG|{Sanitize(e.Data)}");
        };
        _server.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                Write($"LOG|{Sanitize(e.Data)}");
        };

        if (!_server.Start())
            throw new InvalidOperationException("Failed to start sd-server.exe");

        _server.BeginOutputReadLine();
        _server.BeginErrorReadLine();

        Write("STATUS|Waiting for sd-server (model load on GPU)...");
        var sw = Stopwatch.StartNew();
        Exception? last = null;
        int lastHbSec = -1;
        while (sw.Elapsed < TimeSpan.FromMinutes(5))
        {
            if (_server.HasExited)
                throw new InvalidOperationException($"sd-server exited early (code {_server.ExitCode}).");

            try
            {
                using var resp = Http.GetAsync($"http://127.0.0.1:{_port}/sdapi/v1/sd-models").GetAwaiter().GetResult();
                if (resp.IsSuccessStatusCode)
                {
                    Write($"DEBUG|sd-server ready in {sw.Elapsed.TotalSeconds:0.0}s");
                    Write($"STATUS|Loaded image model");
                    Write($"READY|{_backend}|sd-server:{_port}");
                    return;
                }
            }
            catch (Exception ex)
            {
                last = ex;
            }

            int sec = (int)sw.Elapsed.TotalSeconds;
            if (sec >= 5 && sec != lastHbSec && sec % 5 == 0)
            {
                lastHbSec = sec;
                Write($"DEBUG|Still waiting for sd-server... {sec}s");
            }

            Thread.Sleep(500);
        }

        throw new TimeoutException($"sd-server did not become ready. Last error: {last?.Message}");
    }

    private static void Generate(string prompt, int w, int h, int steps, float cfg, string outPath)
    {
        if (_server is null || _server.HasExited)
            throw new InvalidOperationException("Model not loaded. Send LOAD first.");

        Write($"DEBUG|Generate backend={_backend} via http://127.0.0.1:{_port}/sdapi/v1/txt2img");
        Write($"STATUS|Generating image...");

        var body = new Dictionary<string, object?>
        {
            ["prompt"] = prompt,
            ["negative_prompt"] = "",
            ["width"] = w,
            ["height"] = h,
            ["steps"] = steps,
            ["cfg_scale"] = cfg,
            ["seed"] = -1,
            ["batch_size"] = 1,
        };

        var sw = Stopwatch.StartNew();
        using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_port}/sdapi/v1/txt2img")
        {
            Content = JsonContent.Create(body)
        };

        // Heartbeat task while HTTP blocks
        using var hbCts = new CancellationTokenSource();
        var hb = Task.Run(async () =>
        {
            int tick = 0;
            while (!hbCts.IsCancellationRequested)
            {
                try { await Task.Delay(3000, hbCts.Token); } catch { return; }
                tick++;
                int pct = Math.Min(95, tick * 5);
                Write($"PROGRESS|{tick}|{Math.Max(steps, tick)}|{pct}");
                Write($"DEBUG|Generation in progress... {sw.Elapsed.TotalSeconds:0}s");
            }
        });

        HttpResponseMessage resp;
        try
        {
            resp = Http.Send(req);
        }
        finally
        {
            hbCts.Cancel();
            try { hb.Wait(1000); } catch { }
        }

        string json = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"txt2img failed ({(int)resp.StatusCode}): {Sanitize(json)}");

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("images", out var images) || images.GetArrayLength() < 1)
            throw new InvalidOperationException("txt2img response missing images[]");

        string b64 = images[0].GetString() ?? throw new InvalidOperationException("empty image");
        // Some servers prefix data:image/png;base64,
        int comma = b64.IndexOf(',');
        if (comma >= 0) b64 = b64[(comma + 1)..];

        byte[] png = Convert.FromBase64String(b64);
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllBytes(outPath, png);

        sw.Stop();
        Write($"PROGRESS|{steps}|{steps}|100");
        Write($"DEBUG|Generation finished in {sw.Elapsed.TotalSeconds:0.0}s (backend={_backend})");
        Write($"DONE|{outPath}|{sw.Elapsed.TotalSeconds.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)}");
    }

    private static List<string> RunCapture(string exe, string args, string cwd, TimeSpan timeout)
    {
        var lines = new List<string>();
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {exe}");
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lines.Add(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lines.Add(e.Data); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        if (!p.WaitForExit((int)timeout.TotalMilliseconds))
        {
            try { p.Kill(true); } catch { }
            throw new TimeoutException($"{Path.GetFileName(exe)} timed out");
        }
        return lines;
    }

    private static int FindFreePort(int start)
    {
        for (int p = start; p < start + 50; p++)
        {
            try
            {
                var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, p);
                l.Start();
                l.Stop();
                return p;
            }
            catch { }
        }
        return start;
    }

    private static void StopServer()
    {
        try
        {
            if (_server is { HasExited: false })
            {
                _server.Kill(entireProcessTree: true);
                _server.WaitForExit(3000);
            }
        }
        catch { }
        try { _server?.Dispose(); } catch { }
        _server = null;
    }

    private static string Sanitize(string s) =>
        s.Replace('\r', ' ').Replace('\n', ' ').Replace('|', '/');

    private static void Write(string line)
    {
        Console.WriteLine(line);
        Console.Out.Flush();
    }
}
