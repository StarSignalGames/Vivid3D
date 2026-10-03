using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Virtual3D.Core
{
    /// <summary>
    /// Short idle/editor capture: FPS + GC collection rates + heap/WS.
    /// Start from Tools → Capture Perf Sample (5s); result lands next to the exe.
    /// </summary>
    public static class EditorPerfSample
    {
        public const double DefaultDurationSeconds = 5.0;

        private static bool _running;
        private static double _durationSec;
        private static double _elapsedSec;
        private static int _frames;
        private static double _frameTimeSumMs;
        private static double _frameTimeMinMs = double.MaxValue;
        private static double _frameTimeMaxMs;
        private static int _fpsSampleCount;
        private static long _fpsSum;
        private static int _fpsMin = int.MaxValue;
        private static int _fpsMax;
        private static int _startGen0, _startGen1, _startGen2;
        private static long _startHeap;
        private static long _startWs;
        private static string? _lastReportPath;
        private static string? _lastSummary;
        private static Action<string, string>? _onCompleted;

        public static bool IsRunning => _running;
        public static string? LastReportPath => _lastReportPath;
        public static string? LastSummary => _lastSummary;

        /// <summary>Optional UI callback: (title, body) when the sample finishes.</summary>
        public static Action<string, string>? OnCompleted
        {
            get => _onCompleted;
            set => _onCompleted = value;
        }

        public static string LogPath
        {
            get
            {
                string dir = AppContext.BaseDirectory;
                return Path.Combine(dir, "editor_perf_sample.txt");
            }
        }

        /// <summary>Begin a timed sample. No-op if one is already running.</summary>
        public static bool Start(double durationSeconds = DefaultDurationSeconds)
        {
            if (_running)
                return false;

            _durationSec = Math.Clamp(durationSeconds, 1.0, 60.0);
            _elapsedSec = 0;
            _frames = 0;
            _frameTimeSumMs = 0;
            _frameTimeMinMs = double.MaxValue;
            _frameTimeMaxMs = 0;
            _fpsSampleCount = 0;
            _fpsSum = 0;
            _fpsMin = int.MaxValue;
            _fpsMax = 0;

            _startGen0 = GC.CollectionCount(0);
            _startGen1 = GC.CollectionCount(1);
            _startGen2 = GC.CollectionCount(2);
            _startHeap = GC.GetTotalMemory(forceFullCollection: false);
            try
            {
                using var proc = Process.GetCurrentProcess();
                proc.Refresh();
                _startWs = proc.WorkingSet64;
            }
            catch
            {
                _startWs = 0;
            }

            _running = true;
            Console.WriteLine($"[EditorPerfSample] Capturing for {_durationSec:0.#}s — keep the editor idle (orbit ok).");
            return true;
        }

        /// <summary>Call once per frame from the editor window update.</summary>
        public static void OnFrame(double deltaSeconds, int currentFps)
        {
            if (!_running)
                return;

            if (deltaSeconds < 0)
                deltaSeconds = 0;

            _elapsedSec += deltaSeconds;
            _frames++;

            double frameMs = deltaSeconds * 1000.0;
            _frameTimeSumMs += frameMs;
            if (frameMs < _frameTimeMinMs) _frameTimeMinMs = frameMs;
            if (frameMs > _frameTimeMaxMs) _frameTimeMaxMs = frameMs;

            if (currentFps > 0)
            {
                _fpsSampleCount++;
                _fpsSum += currentFps;
                if (currentFps < _fpsMin) _fpsMin = currentFps;
                if (currentFps > _fpsMax) _fpsMax = currentFps;
            }

            if (_elapsedSec >= _durationSec)
                Finish();
        }

        private static void Finish()
        {
            _running = false;

            int endGen0 = GC.CollectionCount(0);
            int endGen1 = GC.CollectionCount(1);
            int endGen2 = GC.CollectionCount(2);
            long endHeap = GC.GetTotalMemory(forceFullCollection: false);
            long endWs = 0;
            try
            {
                using var proc = Process.GetCurrentProcess();
                proc.Refresh();
                endWs = proc.WorkingSet64;
            }
            catch { /* ignore */ }

            double elapsed = Math.Max(_elapsedSec, 0.001);
            int d0 = endGen0 - _startGen0;
            int d1 = endGen1 - _startGen1;
            int d2 = endGen2 - _startGen2;
            double gen0PerSec = d0 / elapsed;
            double gen1PerSec = d1 / elapsed;
            double gen2PerSec = d2 / elapsed;

            double avgFrameMs = _frames > 0 ? _frameTimeSumMs / _frames : 0;
            double avgFpsFromDt = avgFrameMs > 0 ? 1000.0 / avgFrameMs : 0;
            double avgFpsReported = _fpsSampleCount > 0 ? (double)_fpsSum / _fpsSampleCount : avgFpsFromDt;

            double pausePct = 0;
            long heapSize = endHeap;
            long totalAvailable = 0;
            try
            {
                var info = GC.GetGCMemoryInfo();
                pausePct = info.PauseTimePercentage;
                heapSize = info.HeapSizeBytes;
                totalAvailable = info.TotalAvailableMemoryBytes;
            }
            catch { /* older runtime edge */ }

            string verdict = BuildVerdict(gen0PerSec, pausePct, avgFpsReported, avgFrameMs);

            var sb = new StringBuilder(2048);
            sb.AppendLine("=== Editor Perf Sample ===");
            sb.AppendLine($"Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"Project: {ProjectInfo.CurrentProjectPath ?? "(none)"}");
            sb.AppendLine($"Mode: {ProjectInfo.Mode}");
            sb.AppendLine($"Duration: {elapsed:F2}s | Frames: {_frames}");
            sb.AppendLine();
            sb.AppendLine("--- FPS / frame ---");
            sb.AppendLine($"Avg FPS (from dt): {avgFpsFromDt:F1}");
            if (_fpsSampleCount > 0)
                sb.AppendLine($"Avg FPS (overlay): {avgFpsReported:F1} (min {_fpsMin}, max {_fpsMax})");
            sb.AppendLine($"Frame ms: avg {avgFrameMs:F3} | min {_frameTimeMinMs:F3} | max {_frameTimeMaxMs:F3}");
            sb.AppendLine();
            sb.AppendLine("--- GC ---");
            sb.AppendLine($"Gen0 collections: {d0} ({gen0PerSec:F1}/s)");
            sb.AppendLine($"Gen1 collections: {d1} ({gen1PerSec:F2}/s)");
            sb.AppendLine($"Gen2 collections: {d2} ({gen2PerSec:F2}/s)");
            sb.AppendLine($"GC pause time % (process lifetime window): {pausePct:F2}%");
            sb.AppendLine($"Managed heap: {MemDiag.FormatMb(_startHeap)} → {MemDiag.FormatMb(endHeap)} (GC info heap {MemDiag.FormatMb(heapSize)})");
            if (totalAvailable > 0)
                sb.AppendLine($"Total available memory (GC): {MemDiag.FormatMb(totalAvailable)}");
            sb.AppendLine($"Working set: {MemDiag.FormatMb(_startWs)} → {MemDiag.FormatMb(endWs)}");
            sb.AppendLine();
            sb.AppendLine("--- Verdict ---");
            sb.AppendLine(verdict);
            sb.AppendLine();
            sb.AppendLine("How to read:");
            sb.AppendLine("  Gen0/s high + pause% climbing → keep cutting managed allocs (inspector/bake/UI).");
            sb.AppendLine("  Gen0/s low, frame ms stable, FPS high → CPU managed path is healthy; next wins are GPU or specific hotspots.");
            sb.AppendLine("  Max frame ms spikes with low Gen0 → hitch elsewhere (GPU wait, IO, sync).");

            string path = LogPath;
            try
            {
                File.WriteAllText(path, sb.ToString());
                _lastReportPath = path;
            }
            catch (Exception ex)
            {
                _lastReportPath = null;
                Console.WriteLine($"[EditorPerfSample] Failed to write {path}: {ex.Message}");
            }

            _lastSummary =
                $"FPS ~{avgFpsReported:F0} | Gen0 {gen0PerSec:F1}/s | pause {pausePct:F1}%\n{verdict}";

            Console.WriteLine($"[EditorPerfSample] Done. Report: {path}");
            Console.WriteLine($"[EditorPerfSample] {_lastSummary.Replace('\n', ' ')}");

            try
            {
                _onCompleted?.Invoke("Perf Sample Complete", $"{_lastSummary}\n\nSaved:\n{path}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EditorPerfSample] OnCompleted failed: {ex.Message}");
            }
        }

        private static string BuildVerdict(double gen0PerSec, double pausePct, double fps, double avgFrameMs)
        {
            // Rough guidance for an idle editor with panels open.
            if (gen0PerSec >= 200 || pausePct >= 8.0)
                return "GC pressure is still a limiter — prioritize more alloc cuts (inspector accessors, OfType walks).";
            if (gen0PerSec >= 40 || pausePct >= 3.0)
                return "Moderate GC activity — worth more managed cleanup, but not the only story.";
            if (fps >= 200 && avgFrameMs <= 5.0 && gen0PerSec < 40)
                return "Managed GC looks healthy at this FPS — next gains are likely GPU/present or a specific CPU hotspot (profile if needed).";
            if (avgFrameMs > 12.0 && gen0PerSec < 20)
                return "Frame time is high without heavy Gen0 — look at GPU/cull/draw or main-thread waits, not GC first.";
            return "Mixed result — compare Gen0/s vs frame spikes; capture again after orbit vs idle.";
        }

        /// <summary>Open the last report in the default text editor (if present).</summary>
        public static void OpenLastReport()
        {
            string path = _lastReportPath ?? LogPath;
            if (!File.Exists(path))
                return;
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EditorPerfSample] Could not open report: {ex.Message}");
            }
        }
    }
}
