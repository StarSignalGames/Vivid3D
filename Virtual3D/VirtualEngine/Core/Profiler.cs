using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Virtual3D.Core
{
    public static class Profiler
    {
        private static Dictionary<string, Stopwatch> _activeTimers = new Dictionary<string, Stopwatch>();
        private static Dictionary<string, List<double>> _samples = new Dictionary<string, List<double>>();
        private static Dictionary<string, int> _counts = new Dictionary<string, int>();
        /// <summary>Named call profiles: re-entrant stack of start timestamps (Stopwatch ticks).</summary>
        private static readonly Dictionary<string, Stack<long>> _callStarts = new();
        private static readonly Dictionary<string, CallProfileAccum> _callProfiles = new();
        private static Dictionary<string, string> _contextStrings = new Dictionary<string, string>();
        private static Dictionary<string, double> _contextNumbers = new Dictionary<string, double>();
        private static Dictionary<string, string> _stickyContextStrings = new Dictionary<string, string>();
        private static Dictionary<string, double> _stickyContextNumbers = new Dictionary<string, double>();
        private static double _lastRenderHeartbeatSec = -1.0;
        private static readonly object _lock = new object();

        private struct CallProfileAccum
        {
            public int Calls;
            public double TotalMs;
        }

        private struct PassWindow
        {
            public double TotalMs;
            public int Count;
            public bool SeenNative;
            public bool SeenManaged;
        }

        private static Stopwatch _systemTimer = new Stopwatch();
        private static double _lastPrintTime = 0;
        private static double _lastPassReportTime = -1;
        private static readonly Dictionary<string, PassWindow> _passWindow = new();
        private static readonly Dictionary<string, double> _gpuLastMs = new();
        private static readonly HashSet<string> _nativePassMarks = new();
        private static double _lastGameProfileWriteTime = -1.0;
        private static int _gameProfileSnapshotIndex;
        private static bool _printedPhase0Header;
        private static string? _resolvedLogDirectory;

        /// <summary>
        /// When true, hot-path <see cref="BeginSampleIfCapturing"/> hooks record timings.
        /// Used by the editor F9 5s capture (not left on permanently).
        /// </summary>
        public static bool CaptureActive { get; set; }

        /// <summary>
        /// When true, the 1 Hz <see cref="Update"/> path does not clear samples
        /// (so a multi-second capture can average the whole window).
        /// </summary>
        public static bool SuppressPeriodicClear { get; set; }

        /// <summary>
        /// When true, emits a structured 1 Hz baseline report.
        /// </summary>
        public static bool EnableBaselineReporting { get; set; } = false;

        /// <summary>
        /// When true, writes baseline reports to log files (see <see cref="LatestLogFilePath"/>).
        /// </summary>
        public static bool EnableBaselineLogFile { get; set; } = false;

        /// <summary>
        /// When true, also prints baseline reports to the console.
        /// </summary>
        public static bool EnableBaselineConsole { get; set; } = false;

        /// <summary>Optional override for the directory that receives profiler log files.</summary>
        public static string? LogDirectoryOverride { get; set; }

        /// <summary>Filename for the latest snapshot inside the log directory.</summary>
        public static string LatestLogFileName { get; set; } = "profiler_baseline_latest.log";

        /// <summary>Filename for the append-only history log inside the log directory.</summary>
        public static string HistoryLogFileName { get; set; } = "profiler_baseline.log";

        /// <summary>Full path to the most recent 1 Hz snapshot (overwritten each second).</summary>
        public static string? LatestLogFilePath { get; private set; }

        /// <summary>Full path to the append-only history log.</summary>
        public static string? HistoryLogFilePath { get; private set; }

        /// <summary>
        /// When true (game build: Left Shift+Tab), appends a single-frame snapshot to
        /// <see cref="GameProfileFilePath"/> every <see cref="GameProfileIntervalSeconds"/>.
        /// </summary>
        public static bool EnableGameProfileFile { get; private set; }

        /// <summary>Output path for standalone game profiling (defaults to bin/profile.txt).</summary>
        public static string GameProfileFilePath { get; set; } =
            Path.Combine(AppContext.BaseDirectory, "profile.txt");

        /// <summary>Seconds between single-frame snapshots written to <see cref="GameProfileFilePath"/>.</summary>
        public static double GameProfileIntervalSeconds { get; set; } = 5.0;

        /// <summary>Re-resolve log file paths (e.g. after changing <see cref="LatestLogFileName"/>).</summary>
        public static void ConfigureLogFiles(string? directoryOverride, string latestFileName, string historyFileName)
        {
            lock (_lock)
            {
                LogDirectoryOverride = directoryOverride;
                LatestLogFileName = latestFileName;
                HistoryLogFileName = historyFileName;
                bool wasActive = _resolvedLogDirectory != null;
                ResetLogPaths();
                if (wasActive && EnableBaselineLogFile)
                    EnsureLogPaths();
            }
        }

        private static void ResetLogPaths()
        {
            _resolvedLogDirectory = null;
            LatestLogFilePath = null;
            HistoryLogFilePath = null;
            _printedPhase0Header = false;
        }

        private static void WriteLogLocationMarker(string? previousLatest)
        {
            if (string.IsNullOrWhiteSpace(LatestLogFilePath))
                return;

            try
            {
                string marker =
                    $"Profiler active: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n" +
                    $"Project: {ProjectInfo.CurrentProjectPath}\r\n" +
                    $"Latest snapshot: {LatestLogFilePath}\r\n" +
                    $"History log: {HistoryLogFilePath}\r\n";
                if (!string.IsNullOrWhiteSpace(previousLatest) &&
                    !string.Equals(previousLatest, LatestLogFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    marker += $"Previous snapshot: {previousLatest}\r\n";
                }

                string readme = Path.Combine(_resolvedLogDirectory!, "README.txt");
                File.WriteAllText(readme, marker);
                Console.WriteLine($"[Profiler] Writing baseline snapshots to: {LatestLogFilePath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Profiler] Failed to write log location marker: {ex.Message}");
            }
        }

        static Profiler()
        {
            _systemTimer.Start();
        }

        public static void BeginSample(string name)
        {
            lock (_lock)
            {
                if (!_activeTimers.ContainsKey(name))
                {
                    _activeTimers[name] = new Stopwatch();
                }
                _activeTimers[name].Restart();
                _nativePassMarks.Remove(name);
            }
        }

        /// <summary>No-op unless <see cref="CaptureActive"/> — safe to leave on hot paths.</summary>
        public static void BeginSampleIfCapturing(string name)
        {
            if (!CaptureActive) return;
            BeginSample(name);
        }

        /// <summary>No-op unless <see cref="CaptureActive"/>.</summary>
        public static void EndSampleIfCapturing(string name)
        {
            if (!CaptureActive) return;
            EndSample(name);
        }

        /// <summary>Clear accumulated samples (e.g. at capture start).</summary>
        public static void ResetSamples()
        {
            lock (_lock)
                ClearData();
        }

        /// <summary>Build the standard baseline report from samples collected so far.</summary>
        public static string BuildCaptureReport()
        {
            lock (_lock)
                return BuildBaselineReport();
        }

        /// <summary>
        /// Marks the open sample as recorded in C++. The 5-second pass report prints (C#)
        /// unless this is called before <see cref="EndSample"/>.
        /// </summary>
        public static void MarkNative(string sampleName)
        {
            lock (_lock)
                _nativePassMarks.Add(sampleName);
        }

        /// <summary>Last completed GPU timestamp span, printed with the 5-second pass report.</summary>
        public static void SetGpuMs(string name, double ms)
        {
            if (string.IsNullOrEmpty(name))
                return;
            lock (_lock)
                _gpuLastMs[name] = ms;
        }

        public static void EndSample(string name)
        {
            lock (_lock)
            {
                if (_activeTimers.TryGetValue(name, out var sw))
                {
                    sw.Stop();
                    double ms = sw.Elapsed.TotalMilliseconds;
                    AddSample(name, ms);
                    if (name.StartsWith("VK:", StringComparison.Ordinal))
                        AccumulatePass(name, ms, _nativePassMarks.Remove(name));
                }
            }
        }

        /// <summary>
        /// Start a named call profile. Unlike <see cref="BeginSample"/>, each pair of
        /// <see cref="ProfileCall"/> / <see cref="EndCall"/> increments a call counter and
        /// accumulates wall time. Safe for nested / re-entrant use of the same name.
        /// Report line: <c>Call:Name Calls:N TotalMS:X AverageMs:Y</c>
        /// </summary>
        public static void ProfileCall(string name)
        {
            lock (_lock)
            {
                if (!_callStarts.TryGetValue(name, out var stack))
                {
                    stack = new Stack<long>();
                    _callStarts[name] = stack;
                }
                stack.Push(Stopwatch.GetTimestamp());
            }
        }

        /// <summary>Ends a matching <see cref="ProfileCall"/> and records duration + call count.</summary>
        public static void EndCall(string name)
        {
            long end = Stopwatch.GetTimestamp();
            lock (_lock)
            {
                if (!_callStarts.TryGetValue(name, out var stack) || stack.Count == 0)
                    return;

                long start = stack.Pop();
                double ms = (end - start) * 1000.0 / Stopwatch.Frequency;

                if (!_callProfiles.TryGetValue(name, out var accum))
                    accum = default;
                accum.Calls++;
                accum.TotalMs += ms;
                _callProfiles[name] = accum;
            }
        }

        public static void AddCount(string name, int count = 1)
        {
            lock (_lock)
            {
                if (!_counts.ContainsKey(name)) _counts[name] = 0;
                _counts[name] += count;
            }
        }

        public static void AddCustomSample(string name, double ms)
        {
            lock (_lock)
            {
                AddSample(name, ms);
            }
        }

        public static void SetContext(string key, string value)
        {
            lock (_lock)
            {
                _contextStrings[key] = value;
                _stickyContextStrings[key] = value;
                if (key is "Mode" or "SceneView" && value == "active")
                    _lastRenderHeartbeatSec = _systemTimer.Elapsed.TotalSeconds;
            }
        }

        public static void SetContext(string key, double value)
        {
            lock (_lock)
            {
                _contextNumbers[key] = value;
                _stickyContextNumbers[key] = value;
                if (key is "Entities" or "VsmDirtyTiles" or "VsmShadowLights" or "VsmDemandBits" or "VsmDemandBitsIn" or "VsmPageRequests" or "VsmValidPages" or "VsmAtlasRes" or "VsmPhysTiles")
                    _lastRenderHeartbeatSec = _systemTimer.Elapsed.TotalSeconds;
            }
        }

        private static void AddSample(string name, double ms)
        {
            if (!_samples.ContainsKey(name))
            {
                _samples[name] = new List<double>();
            }
            _samples[name].Add(ms);
        }

        public static void SetGameProfileFileEnabled(bool enabled)
        {
            lock (_lock)
            {
                if (EnableGameProfileFile == enabled)
                    return;

                EnableGameProfileFile = enabled;
                _lastGameProfileWriteTime = -1.0;

                if (!enabled)
                {
                    try
                    {
                        AppendGameProfileText(
                            $"Profiling stopped: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n" +
                            "====================================\r\n\r\n");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Profiler] Failed to finalize game profile log: {ex.Message}");
                    }
                    return;
                }

                _gameProfileSnapshotIndex = 0;
                try
                {
                    string header =
                        "========== GAME FRAME PROFILE ==========\r\n" +
                        $"Started: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n" +
                        $"Project: {ProjectInfo.CurrentProjectPath}\r\n" +
                        $"Output: {GameProfileFilePath}\r\n" +
                        $"Interval: {GameProfileIntervalSeconds:F0}s (single-frame snapshot)\r\n" +
                        "Toggle: Left Shift+Tab\r\n" +
                        "========================================\r\n\r\n";
                    File.WriteAllText(GameProfileFilePath, header);
                    Console.WriteLine($"[Profiler] Game profile logging enabled: {GameProfileFilePath}");
                }
                catch (Exception ex)
                {
                    EnableGameProfileFile = false;
                    Console.WriteLine($"[Profiler] Failed to create game profile log: {ex.Message}");
                }
            }
        }

        public static void Update()
        {
            lock (_lock)
            {
                double currentTime = _systemTimer.Elapsed.TotalSeconds;

                if (EnableGameProfileFile)
                {
                    if (_lastGameProfileWriteTime < 0.0)
                        _lastGameProfileWriteTime = currentTime;
                    else if (currentTime - _lastGameProfileWriteTime >= GameProfileIntervalSeconds)
                    {
                        WriteGameProfileSnapshot();
                        _lastGameProfileWriteTime = currentTime;
                    }
                }

                // Only touch sample maps on the 1 Hz tick when baseline/capture needs it.
                // Unconditional ClearData()+ToList() every second hitch the present thread ~1 Hz
                // even when nothing was capturing (felt like a one-frame pause while moving).
                if (currentTime - _lastPrintTime >= 1.0)
                {
                    _lastPrintTime = currentTime;
                    if (EnableBaselineReporting && !SuppressPeriodicClear)
                        EmitBaselineReport();
                    if ((EnableBaselineReporting || CaptureActive) && !SuppressPeriodicClear)
                        ClearData();
                }

                if (_lastPassReportTime < 0.0)
                    _lastPassReportTime = currentTime;
                else if (currentTime - _lastPassReportTime >= 5.0)
                {
                    PrintPassReport();
                    _passWindow.Clear();
                    _lastPassReportTime = currentTime;
                }
            }
        }

        private static void AccumulatePass(string name, double ms, bool native)
        {
            if (!_passWindow.TryGetValue(name, out var window))
                window = default;
            window.TotalMs += ms;
            window.Count++;
            if (native)
                window.SeenNative = true;
            else
                window.SeenManaged = true;
            _passWindow[name] = window;
        }

        private static void PrintPassReport()
        {
            if (_passWindow.Count == 0)
                return;

            var sb = new StringBuilder();
            sb.AppendLine("[VirtualRender] pass CPU avg, last 5s");
            foreach (var pair in _passWindow)
            {
                var window = pair.Value;
                if (window.Count <= 0)
                    continue;
                double avg = window.TotalMs / window.Count;
                string lang = window.SeenNative && window.SeenManaged
                    ? "C++/C#"
                    : window.SeenNative ? "C++" : "C#";
                sb.AppendLine($"  {pair.Key,-36} {avg,7:F3} ms  ({lang})");
            }

            if (_gpuLastMs.Count > 0)
            {
                sb.AppendLine("[VirtualRender] pass GPU, last completed frame");
                foreach (var pair in _gpuLastMs)
                    sb.AppendLine($"  {pair.Key,-36} {pair.Value,7:F3} ms");
            }

            string report = sb.ToString().TrimEnd();
            Console.WriteLine(report);

            var editorConsole = EngineDiagnostics.EditorConsole;
            if (editorConsole != null)
            {
                foreach (string rawLine in report.Split('\n'))
                {
                    string line = rawLine.TrimEnd('\r');
                    if (line.Length > 0)
                        editorConsole.WriteLine(line, 0.55f, 0.85f, 1f);
                }
            }
        }

        private static void EmitBaselineReport()
        {
            string report = BuildBaselineReport();

            if (EnableBaselineLogFile)
            {
                WriteBaselineToLogFile(report);
            }

            if (EnableBaselineConsole)
            {
                if (!_printedPhase0Header)
                {
                    _printedPhase0Header = true;
                    Console.WriteLine();
                    Console.WriteLine("[Profiler] Console baseline reporting enabled (file logs off).");
                    Console.WriteLine("[Profiler] GPU timings are from the previous submitted frame (1-frame latency).");
                    Console.WriteLine();
                }
                Console.WriteLine(report);

                // Editor process has no attached console (GUI subsystem) — mirror into the
                // in-editor Console Output panel so the breakdown is actually visible.
                var editorConsole = EngineDiagnostics.EditorConsole;
                if (editorConsole != null)
                {
                    foreach (string rawLine in report.Split('\n'))
                    {
                        string line = rawLine.TrimEnd('\r');
                        if (line.Length > 0)
                            editorConsole.WriteLine(line, 0.55f, 0.85f, 1f);
                    }
                }
            }
        }

        private enum ReportAggregation
        {
            Average,
            LastFrame
        }

        private static string BuildBaselineReport() => BuildReport(ReportAggregation.Average, "PHASE 0 BASELINE");

        private static string BuildSingleFrameReport() =>
            BuildReport(ReportAggregation.LastFrame, "GAME FRAME SNAPSHOT");

        private static string BuildReport(ReportAggregation aggregation, string title)
        {
            if (!_samples.TryGetValue("Frame Time", out var frameSamples) || frameSamples.Count == 0)
            {
                return $"========== {title} ==========\r\n" +
                       $"TIMESTAMP: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}\r\n" +
                       "No Frame Time data yet — wait for the game loop to run.\r\n" +
                       "====================================";
            }

            int frameCount = frameSamples.Count;
            double avgFrameTime = aggregation == ReportAggregation.LastFrame
                ? frameSamples[frameSamples.Count - 1]
                : frameSamples.Average();
            double fps = avgFrameTime > 0 ? 1000.0 / avgFrameTime : 0;

            var sb = new StringBuilder();
            sb.AppendLine($"========== {title} ==========");
            sb.AppendLine($"TIMESTAMP: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
            if (aggregation == ReportAggregation.LastFrame)
                sb.AppendLine("AGGREGATION: last completed frame");

            sb.Append("CONFIG:");
            if (!string.IsNullOrWhiteSpace(LatestLogFilePath))
                sb.Append($" LogFile={LatestLogFilePath}");
            sb.Append($" FileLogs={(EnableBaselineLogFile ? "on" : "off")}");
            sb.Append($" ConsoleProf={(EnableBaselineConsole ? "on" : "off")}");
            if (_lastRenderHeartbeatSec >= 0)
            {
                double age = Math.Max(0, _systemTimer.Elapsed.TotalSeconds - _lastRenderHeartbeatSec);
                sb.Append($" LastRenderSecAgo={age:F1}");
            }
            AppendContext(sb, "SceneView");
            AppendContext(sb, "Resolution");
            AppendContext(sb, "Mode");
            AppendContext(sb, "CommandCache");
            AppendContext(sb, "Bloom");
            AppendContext(sb, "VolumetricFog");
            AppendContext(sb, "Upscaling");
            AppendContext(sb, "VRS");
            AppendContext(sb, "ResolveBufferRebuild");
            AppendContext(sb, "ResolveCacheInvalidate");
            AppendContext(sb, "StructureRebuildFail");
            AppendContext(sb, "ResolvePatchFail");
            AppendContextNumber(sb, "DescriptorUpdatesSkipped");
            AppendContext(sb, "ClusterRebuild");
            AppendContextNumber(sb, "ShadowMapsSkipped");
            AppendContext(sb, "HalfResShading");
            AppendContext(sb, "HalfResResolve");
            AppendContext(sb, "ResolveTileSkip");
            AppendContext(sb, "GpuDrivenInstances");
            AppendContext(sb, "GpuCull");
            AppendContext(sb, "VSM");
            AppendContext(sb, "VsmDebug");
            AppendContextNumber(sb, "VsmShadowLights");
            AppendContextNumber(sb, "VsmDirtyTiles");
            AppendContextNumber(sb, "VsmDemandBitsIn");
            AppendContextNumber(sb, "VsmPageRequests");
            AppendContextNumber(sb, "VsmDemandBits");
            AppendContextNumber(sb, "VsmValidPages");
            AppendContextNumber(sb, "VsmAtlasRes");
            AppendContextNumber(sb, "VsmPhysTiles");
            AppendContextNumber(sb, "InstancePoolPatches");
            AppendContextNumber(sb, "Draw2DFlushes");
            AppendContextNumber(sb, "Draw2DTextures");
            sb.AppendLine();

            if (!_contextStrings.ContainsKey("Mode") && !_stickyContextStrings.ContainsKey("Mode"))
            {
                sb.AppendLine("NOTE: No 3D render this second — open Scene View with a scene loaded. Values marked * are from the last render.");
            }
            else if (!_contextStrings.ContainsKey("Mode") && _stickyContextStrings.ContainsKey("Mode"))
            {
                sb.AppendLine("NOTE: No 3D render this second — showing last render metrics (*). Keep Scene View visible for live VK/VSM samples.");
            }

            sb.Append("SCENE:");
            AppendContextNumber(sb, "Entities");
            AppendContextNumber(sb, "VisibleEntities");
            AppendContextNumber(sb, "Instances");
            AppendContextNumber(sb, "IndirectDrawGroups");
            AppendContextNumber(sb, "GpuVisibleInstances");
            AppendContextNumber(sb, "GpuCulledInstances");
            AppendContextNumber(sb, "ActiveLights");
            AppendContextNumber(sb, "UserMaterials");
            sb.AppendLine();

            sb.Append("ODO:");
            AppendContext(sb, "OdoGpuTimestamps");
            AppendContext(sb, "OdoEnabled");
            AppendContext(sb, "OdoCullPath");
            AppendContext(sb, "OdoRasterPath");
            AppendContextNumber(sb, "OdoCandidates");
            AppendContextNumber(sb, "OdoRegisteredClusters");
            AppendContextNumber(sb, "OdoVisibleClusters");
            AppendContextNumber(sb, "OdoFrontierTris");
            AppendContextNumber(sb, "OdoMorphingClusters");
            AppendContext(sb, "OdoSkipSummary");
            sb.AppendLine();

            if (aggregation == ReportAggregation.LastFrame)
                sb.AppendLine($"FRAME: {avgFrameTime:F3}ms ({fps:F1} FPS)");
            else
                sb.AppendLine($"FRAMES: {frameCount} sampled over 1s | Avg frame: {avgFrameTime:F3}ms ({fps:F1} FPS)");

            sb.AppendLine();
            sb.AppendLine("--- CPU MAIN THREAD (ms/frame) ---");
            PrintSampleGroup(sb, avgFrameTime, aggregation, name =>
                name.StartsWith("CPU:") || name.StartsWith("Window:"));

            sb.AppendLine();
            sb.AppendLine("--- CPU RENDER THREAD (ms/frame) ---");
            PrintSampleGroup(sb, avgFrameTime, aggregation, name =>
                name.StartsWith("VK:") && !name.Contains("Pass") && !name.Contains("Draw") && !name.Contains("Bloom") && !name.Contains("Skybox") && !name.Contains("Fog") && !name.Contains("VRS"));

            sb.AppendLine();
            sb.AppendLine("--- CPU CB RECORD (ms/frame, not GPU) ---");
            PrintSampleGroup(sb, avgFrameTime, aggregation, name =>
                name.StartsWith("VK:") && (name.Contains("Pass") || name.Contains("Draw") || name.Contains("Bloom") || name.Contains("Skybox") || name.Contains("Fog") || name.Contains("VRS")));

            sb.AppendLine();
            sb.AppendLine("--- GPU EXECUTION (ms/frame, prev frame) ---");
            PrintSampleGroup(sb, avgFrameTime, aggregation, name => name.StartsWith("GPU:") && !name.StartsWith("GPU: ODO"));

            sb.AppendLine();
            sb.AppendLine("--- ODO CPU / RECORD (ms/frame) ---");
            PrintSampleGroup(sb, avgFrameTime, aggregation, name => name.StartsWith("ODO:"));

            sb.AppendLine();
            sb.AppendLine("--- ODO GPU EXECUTION (ms/frame, prev frame) ---");
            PrintSampleGroup(sb, avgFrameTime, aggregation, name => name.StartsWith("GPU: ODO"));

            sb.AppendLine();
            sb.AppendLine("--- VK: VSM (per frame avg) ---");
            PrintSampleGroup(sb, avgFrameTime, aggregation, name => name.StartsWith("VK: VSM"));
            if (!_samples.Keys.Any(name => name.StartsWith("VK: VSM") && _samples[name].Count > 0))
            {
                sb.AppendLine("(no VSM samples this second — Scene View must be visible and rendering)");
            }

            sb.AppendLine();
            sb.AppendLine("--- CALL PROFILES (aggregated over window) ---");
            PrintCallProfiles(sb, aggregation, frameCount);

            sb.AppendLine();
            sb.AppendLine("--- OTHER (present, upscaling, misc) ---");
            PrintSampleGroup(sb, avgFrameTime, aggregation, name =>
                !name.StartsWith("CPU:") && !name.StartsWith("VK:") && !name.StartsWith("ODO:") &&
                !name.StartsWith("GPU:") && !name.StartsWith("Window:") &&
                name != "Frame Time");

            double accountedCpu = 0;
            foreach (var kvp in _samples)
            {
                string name = kvp.Key;
                if (name == "Frame Time" || name.StartsWith("GPU:")) continue;
                if (kvp.Value.Count == 0) continue;
                accountedCpu += aggregation == ReportAggregation.LastFrame
                    ? kvp.Value[kvp.Value.Count - 1]
                    : kvp.Value.Average();
            }

            double unprofiled = Math.Max(0, avgFrameTime - accountedCpu);
            sb.AppendLine();
            sb.AppendLine("--- SUMMARY ---");
            sb.AppendLine($"{"Accounted CPU+Window",-32}: {accountedCpu,8:F3}ms");
            sb.AppendLine($"{"Unprofiled / overlap",-32}: {unprofiled,8:F3}ms");
            sb.AppendLine($"{"TOTAL FRAME TIME",-32}: {avgFrameTime,8:F3}ms");

            bool hasCounters = false;
            foreach (var kvp in _counts)
            {
                if (kvp.Value == 0) continue;
                if (!hasCounters)
                {
                    sb.AppendLine();
                    sb.AppendLine("--- COUNTERS (per frame avg) ---");
                    hasCounters = true;
                }
                double countValue = aggregation == ReportAggregation.LastFrame
                    ? (double)kvp.Value / Math.Max(frameCount, 1)
                    : (double)kvp.Value / frameCount;
                sb.AppendLine($"{kvp.Key,-32}: {countValue,12:F0}");
            }

            sb.AppendLine("====================================");
            return sb.ToString();
        }

        private static void WriteGameProfileSnapshot()
        {
            try
            {
                _gameProfileSnapshotIndex++;
                string report = BuildSingleFrameReport();
                AppendGameProfileText($"--- SNAPSHOT #{_gameProfileSnapshotIndex} ---\r\n{report}\r\n\r\n");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Profiler] Failed to write game profile snapshot: {ex.Message}");
            }
        }

        private static void AppendGameProfileText(string text)
        {
            string? directory = Path.GetDirectoryName(GameProfileFilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.AppendAllText(GameProfileFilePath, text, Encoding.UTF8);
        }

        private static void WriteBaselineToLogFile(string report)
        {
            try
            {
                EnsureLogPaths();

                File.WriteAllText(LatestLogFilePath!, report);

                using var writer = new StreamWriter(HistoryLogFilePath!, append: true, Encoding.UTF8);
                writer.WriteLine(report);
                writer.WriteLine();
            }
            catch (Exception ex)
            {
                if (!_printedPhase0Header)
                {
                    _printedPhase0Header = true;
                    Console.WriteLine($"[Profiler] Failed to write baseline log: {ex.Message}");
                }
            }
        }

        private static void EnsureLogPaths()
        {
            if (_resolvedLogDirectory != null && LatestLogFilePath != null && HistoryLogFilePath != null)
            {
                return;
            }

            string baseDir = LogDirectoryOverride;
            if (string.IsNullOrWhiteSpace(baseDir))
            {
                baseDir = !string.IsNullOrWhiteSpace(ProjectInfo.CurrentProjectPath)
                    ? Path.Combine(ProjectInfo.CurrentProjectPath, "profiler")
                    : Path.Combine(AppContext.BaseDirectory, "profiler");
            }

            Directory.CreateDirectory(baseDir);
            _resolvedLogDirectory = baseDir;
            LatestLogFilePath = Path.Combine(baseDir, LatestLogFileName);
            HistoryLogFilePath = Path.Combine(baseDir, HistoryLogFileName);

            if (!_printedPhase0Header)
            {
                _printedPhase0Header = true;
                string header =
                    "========== PROFILER BASELINE LOG ==========\r\n" +
                    $"Started: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n" +
                    $"Project: {ProjectInfo.CurrentProjectPath}\r\n" +
                    $"Latest snapshot: {LatestLogFilePath}\r\n" +
                    $"History log: {HistoryLogFilePath}\r\n" +
                    "===========================================\r\n\r\n";
                File.WriteAllText(HistoryLogFilePath, header);
                WriteLogLocationMarker(previousLatest: null);
            }
        }

        private static void AppendContext(StringBuilder sb, string key)
        {
            if (_contextStrings.TryGetValue(key, out var value))
            {
                sb.Append($" {key}={value}");
                return;
            }

            if (_stickyContextStrings.TryGetValue(key, out value))
                sb.Append($" {key}={value}*");
        }

        private static void AppendContextNumber(StringBuilder sb, string key)
        {
            if (_contextNumbers.TryGetValue(key, out var value))
            {
                sb.Append($" {key}={value:F0}");
                return;
            }

            if (_stickyContextNumbers.TryGetValue(key, out value))
                sb.Append($" {key}={value:F0}*");
        }

        private static void PrintCallProfiles(StringBuilder sb, ReportAggregation aggregation, int frameCount)
        {
            if (_callProfiles.Count == 0)
            {
                sb.AppendLine("(no ProfileCall samples)");
                return;
            }

            // Sort by total time descending so the expensive callers float to the top.
            var ordered = _callProfiles
                .Where(kvp => kvp.Value.Calls > 0)
                .OrderByDescending(kvp => kvp.Value.TotalMs)
                .ToList();

            if (ordered.Count == 0)
            {
                sb.AppendLine("(no ProfileCall samples)");
                return;
            }

            foreach (var kvp in ordered)
            {
                int calls = kvp.Value.Calls;
                double totalMs = kvp.Value.TotalMs;
                double avgMs = calls > 0 ? totalMs / calls : 0.0;
                double callsPerFrame = aggregation == ReportAggregation.LastFrame
                    ? calls
                    : (double)calls / Math.Max(frameCount, 1);
                double totalPerFrame = aggregation == ReportAggregation.LastFrame
                    ? totalMs
                    : totalMs / Math.Max(frameCount, 1);

                sb.AppendLine(
                    $"Call:{kvp.Key} Calls:{calls} TotalMS:{totalMs:F3} AverageMs:{avgMs:F3}" +
                    $" | /frame Calls:{callsPerFrame:F1} TotalMS:{totalPerFrame:F3}");
            }
        }

        private static void PrintSampleGroup(StringBuilder sb, double avgFrameTime, ReportAggregation aggregation, Func<string, bool> filter)
        {
            var names = _samples.Keys.Where(filter).OrderBy(n => n).ToList();
            if (names.Count == 0)
            {
                sb.AppendLine("(no samples)");
                return;
            }

            foreach (string name in names)
            {
                var samples = _samples[name];
                if (samples.Count == 0) continue;

                double value = aggregation == ReportAggregation.LastFrame
                    ? samples[samples.Count - 1]
                    : samples.Average();
                double pct = avgFrameTime > 0 ? (value / avgFrameTime) * 100.0 : 0;
                sb.AppendLine($"{name,-32}: {value,8:F3}ms ({pct,5:F1}%)");
            }
        }

        private static void ClearData()
        {
            foreach (var list in _samples.Values) list.Clear();
            var keys = _counts.Keys.ToList();
            foreach (var key in keys) _counts[key] = 0;

            // Drop finished call accumulators; leave in-flight ProfileCall stacks alone.
            var callKeys = _callProfiles.Keys.ToList();
            foreach (var key in callKeys)
                _callProfiles[key] = default;
        }
    }
}
