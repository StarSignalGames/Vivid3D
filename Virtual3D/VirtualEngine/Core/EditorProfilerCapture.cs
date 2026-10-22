using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Virtual3D.Core
{
    /// <summary>
    /// Timed 5s profiler baseline capture (editor F9). Enables hot-path sample hooks,
    /// averages the window, writes <c>editor_profiler_sample.txt</c>, then opens it.
    /// </summary>
    public static class EditorProfilerCapture
    {
        public const double DefaultDurationSeconds = 5.0;

        private static bool _running;
        private static double _durationSec;
        private static double _elapsedSec;
        private static int _frames;
        private static bool _prevCaptureActive;
        private static bool _prevSuppressClear;
        private static bool _prevBaselineReporting;
        private static string? _lastReportPath;
        private static Action<string, string>? _onCompleted;

        public static bool IsRunning => _running;
        public static string? LastReportPath => _lastReportPath;

        public static Action<string, string>? OnCompleted
        {
            get => _onCompleted;
            set => _onCompleted = value;
        }

        public static string LogPath =>
            Path.Combine(AppContext.BaseDirectory, "editor_profiler_sample.txt");

        public static bool Start(double durationSeconds = DefaultDurationSeconds)
        {
            if (_running)
                return false;

            _durationSec = Math.Clamp(durationSeconds, 1.0, 60.0);
            _elapsedSec = 0;
            _frames = 0;

            _prevCaptureActive = Profiler.CaptureActive;
            _prevSuppressClear = Profiler.SuppressPeriodicClear;
            _prevBaselineReporting = Profiler.EnableBaselineReporting;

            Profiler.CaptureActive = true;
            Profiler.SuppressPeriodicClear = true;
            Profiler.EnableBaselineReporting = true;
            Profiler.ResetSamples();

            _running = true;
            Console.WriteLine($"[EditorProfilerCapture] Capturing baseline for {_durationSec:0.#}s (F9)…");
            return true;
        }

        public static void OnFrame(double deltaSeconds, int currentFps)
        {
            if (!_running)
                return;

            if (deltaSeconds < 0)
                deltaSeconds = 0;

            _elapsedSec += deltaSeconds;
            _frames++;

            // Always have a frame clock even if other hooks miss a frame.
            Profiler.AddCustomSample("Frame Time", deltaSeconds * 1000.0);
            Profiler.Update();

            if (_elapsedSec >= _durationSec)
                Finish();
        }

        private static void Finish()
        {
            _running = false;

            string report;
            try
            {
                report = Profiler.BuildCaptureReport();
            }
            catch (Exception ex)
            {
                report = $"[EditorProfilerCapture] Failed to build report: {ex.Message}";
            }

            var sb = new StringBuilder(report.Length + 256);
            sb.AppendLine("=== Editor Profiler Capture (5s average) ===");
            sb.AppendLine($"Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"Project: {ProjectInfo.CurrentProjectPath ?? "(none)"}");
            sb.AppendLine($"Mode: {ProjectInfo.Mode} | PlaySession={ProjectInfo.IsPlaySession} | RunMode={ProjectInfo.CurrentRunMode}");
            sb.AppendLine($"Duration: {_elapsedSec:F2}s | Frames: {_frames}");
            sb.AppendLine();
            sb.AppendLine(report);
            sb.AppendLine();
            sb.AppendLine("How to read:");
            sb.AppendLine("  Frame Time ≈ total frame. Large CPU:* / VK:* lines are the bottleneck.");
            sb.AppendLine("  High unprofiled remainder → GPU wait / present / code without sample hooks.");
            sb.AppendLine("  Compare Play (F9 in fullscreen) vs idle edit to see sim vs render cost.");

            string path = LogPath;
            try
            {
                File.WriteAllText(path, sb.ToString());
                _lastReportPath = path;
            }
            catch (Exception ex)
            {
                _lastReportPath = null;
                Console.WriteLine($"[EditorProfilerCapture] Write failed: {ex.Message}");
            }

            Profiler.CaptureActive = _prevCaptureActive;
            Profiler.SuppressPeriodicClear = _prevSuppressClear;
            Profiler.EnableBaselineReporting = _prevBaselineReporting;
            Profiler.ResetSamples();

            try { BenchGpuTiming.FlushNow(); } catch { }

            Console.WriteLine($"[EditorProfilerCapture] Done. Report: {path}");

            try
            {
                _onCompleted?.Invoke("Profiler Capture Complete",
                    $"Frames {_frames} over {_elapsedSec:F1}s\n\nSaved:\n{path}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[EditorProfilerCapture] OnCompleted failed: {ex.Message}");
            }
        }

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
                Console.WriteLine($"[EditorProfilerCapture] Could not open report: {ex.Message}");
            }
        }
    }
}
