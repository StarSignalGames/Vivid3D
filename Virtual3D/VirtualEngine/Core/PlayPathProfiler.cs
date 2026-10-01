using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Virtual3D.Core
{
    /// <summary>
    /// Play-mode-only subsection profiler. Samples and dumps only while
    /// <see cref="ProjectInfo.CurrentRunMode"/> is <see cref="RunMode.Playing"/>.
    /// Edit/paused/stopped: Begin/End are no-ops and nothing is printed.
    /// </summary>
    public static class PlayPathProfiler
    {
        private const double DumpIntervalSeconds = 1.0;

        private static readonly object Lock = new();
        private static readonly Dictionary<string, Stack<long>> Starts = new();
        private static readonly Dictionary<string, Accum> Accums = new();
        private static readonly Stopwatch Clock = Stopwatch.StartNew();

        private static bool _wasPlaying;
        private static double _windowStartSec = -1;
        private static int _framesInWindow;
        private static double _frameMsTotal;
        private static long _frameStart;
        private static string? _latestPath;
        private static int _dumpIndex;

        private struct Accum
        {
            public int Calls;
            public double TotalMs;
            public double MaxMs;
        }

        /// <summary>True only during live play (not paused/stopped/edit).</summary>
        public static bool IsCapturing => ProjectInfo.CurrentRunMode == RunMode.Playing;

        /// <summary>Latest overwritten snapshot path (under project profiler/).</summary>
        public static string? LatestLogFilePath => _latestPath;

        public static void Begin(string name)
        {
            if (!IsCapturing || string.IsNullOrEmpty(name))
                return;

            lock (Lock)
            {
                if (!Starts.TryGetValue(name, out var stack))
                {
                    stack = new Stack<long>();
                    Starts[name] = stack;
                }
                stack.Push(Stopwatch.GetTimestamp());
            }
        }

        public static void End(string name)
        {
            if (string.IsNullOrEmpty(name))
                return;

            long end = Stopwatch.GetTimestamp();
            lock (Lock)
            {
                if (!IsCapturing)
                    return;
                if (!Starts.TryGetValue(name, out var stack) || stack.Count == 0)
                    return;

                long start = stack.Pop();
                double ms = (end - start) * 1000.0 / Stopwatch.Frequency;
                AddUnlocked(name, ms);
            }
        }

        /// <summary>Record an external duration (e.g. mirrored from <see cref="Profiler.EndCall"/>).</summary>
        public static void AddSample(string name, double ms)
        {
            if (!IsCapturing || string.IsNullOrEmpty(name) || ms < 0)
                return;

            lock (Lock)
                AddUnlocked(name, ms);
        }

        public static void BeginFrame()
        {
            if (!IsCapturing)
                return;
            _frameStart = Stopwatch.GetTimestamp();
        }

        public static void EndFrame()
        {
            if (!IsCapturing)
                return;

            long end = Stopwatch.GetTimestamp();
            double ms = (end - _frameStart) * 1000.0 / Stopwatch.Frequency;
            if (_frameStart == 0)
                return;

            lock (Lock)
            {
                _framesInWindow++;
                _frameMsTotal += ms;
            }
        }

        /// <summary>Called once per main-loop tick. Dumps ~1 Hz while playing; idle otherwise.</summary>
        public static void Tick()
        {
            bool playing = IsCapturing;
            lock (Lock)
            {
                if (!playing)
                {
                    if (_wasPlaying)
                    {
                        EmitUnlocked(finalDump: true);
                        ResetWindowUnlocked();
                        ClearAllUnlocked();
                        Console.WriteLine("[PlayPath] Profiling stopped (left play mode).");
                        EngineDiagnostics.EditorConsole?.WriteLine(
                            "[PlayPath] Profiling stopped (left play mode).", 0.7f, 0.85f, 1f);
                    }
                    _wasPlaying = false;
                    return;
                }

                if (!_wasPlaying)
                {
                    _wasPlaying = true;
                    _dumpIndex = 0;
                    ResetWindowUnlocked();
                    ClearAllUnlocked();
                    EnsureLogPathUnlocked();
                    string msg = $"[PlayPath] Profiling play subsections → {_latestPath}";
                    Console.WriteLine(msg);
                    EngineDiagnostics.EditorConsole?.WriteLine(msg, 0.45f, 0.95f, 0.55f);
                }

                double now = Clock.Elapsed.TotalSeconds;
                if (_windowStartSec < 0)
                    _windowStartSec = now;
                else if (now - _windowStartSec >= DumpIntervalSeconds)
                {
                    EmitUnlocked(finalDump: false);
                    ResetWindowUnlocked();
                    _windowStartSec = now;
                }
            }
        }

        private static void AddUnlocked(string name, double ms)
        {
            if (!Accums.TryGetValue(name, out var a))
                a = default;
            a.Calls++;
            a.TotalMs += ms;
            if (ms > a.MaxMs)
                a.MaxMs = ms;
            Accums[name] = a;
        }

        private static void ResetWindowUnlocked()
        {
            _framesInWindow = 0;
            _frameMsTotal = 0;
            foreach (var key in Accums.Keys.ToList())
                Accums[key] = default;
        }

        private static void ClearAllUnlocked()
        {
            Accums.Clear();
            foreach (var stack in Starts.Values)
                stack.Clear();
        }

        private static void EnsureLogPathUnlocked()
        {
            string dir = !string.IsNullOrWhiteSpace(ProjectInfo.CurrentProjectPath)
                ? Path.Combine(ProjectInfo.CurrentProjectPath, "profiler")
                : Path.Combine(AppContext.BaseDirectory, "profiler");
            Directory.CreateDirectory(dir);
            _latestPath = Path.Combine(dir, "play_path_latest.log");
        }

        private static void EmitUnlocked(bool finalDump)
        {
            if (_framesInWindow <= 0 && Accums.Values.All(a => a.Calls == 0))
                return;

            _dumpIndex++;
            int frames = Math.Max(1, _framesInWindow);
            double avgFrame = _frameMsTotal > 0 ? _frameMsTotal / frames : 0;
            double fps = avgFrame > 0 ? 1000.0 / avgFrame : (_framesInWindow > 0 ? _framesInWindow / DumpIntervalSeconds : 0);

            var sb = new StringBuilder(2048);
            sb.AppendLine(finalDump
                ? "========== PLAY PATH (final) =========="
                : "========== PLAY PATH (1s window) ==========");
            sb.AppendLine($"TIMESTAMP: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
            sb.AppendLine($"SNAPSHOT: #{_dumpIndex}  Mode={ProjectInfo.CurrentRunMode}");
            sb.AppendLine($"FRAMES: {frames} | Avg frame: {avgFrame:F3}ms ({fps:F1} FPS)");
            sb.AppendLine();

            WriteGroup(sb, frames, avgFrame, "SIMULATION",
                n => n.StartsWith("Play:Sim", StringComparison.Ordinal)
                     || n.StartsWith("GameGraph.", StringComparison.Ordinal)
                     || n.Equals("Editor:Graph.Update", StringComparison.Ordinal));

            WriteGroup(sb, frames, avgFrame, "INTERACTION AIM",
                n => n.StartsWith("Play:Ix", StringComparison.Ordinal)
                     || n.StartsWith("RayCast", StringComparison.Ordinal));

            WriteGroup(sb, frames, avgFrame, "RENDER / BAKE",
                n => n.StartsWith("Play:Render", StringComparison.Ordinal)
                     || n.StartsWith("Play:Anim", StringComparison.Ordinal)
                     || n.StartsWith("Play:Bake", StringComparison.Ordinal)
                     || n.StartsWith("Play:ECS", StringComparison.Ordinal)
                     || n.StartsWith("Play:Bone", StringComparison.Ordinal)
                     || n.StartsWith("UpdateAnimationMatrices", StringComparison.Ordinal)
                     || n.StartsWith("BakeToECS", StringComparison.Ordinal)
                     || n.StartsWith("CPU:", StringComparison.Ordinal));

            WriteGroup(sb, frames, avgFrame, "OTHER PLAY SECTIONS",
                n => n.StartsWith("Play:", StringComparison.Ordinal)
                     && !n.StartsWith("Play:Sim", StringComparison.Ordinal)
                     && !n.StartsWith("Play:Ix", StringComparison.Ordinal)
                     && !n.StartsWith("Play:Render", StringComparison.Ordinal)
                     && !n.StartsWith("Play:Anim", StringComparison.Ordinal)
                     && !n.StartsWith("Play:Bake", StringComparison.Ordinal)
                     && !n.StartsWith("Play:ECS", StringComparison.Ordinal)
                     && !n.StartsWith("Play:Bone", StringComparison.Ordinal));

            sb.AppendLine("--- TOP COST (per-frame avg, all captured) ---");
            var top = Accums
                .Where(k => k.Value.Calls > 0)
                .Select(k =>
                {
                    double perFrame = k.Value.TotalMs / frames;
                    return (k.Key, perFrame, k.Value.Calls, k.Value.MaxMs, k.Value.TotalMs);
                })
                .OrderByDescending(t => t.perFrame)
                .Take(20)
                .ToList();

            if (top.Count == 0)
                sb.AppendLine("(no samples)");
            else
            {
                foreach (var t in top)
                {
                    double pct = avgFrame > 0 ? t.perFrame / avgFrame * 100.0 : 0;
                    sb.AppendLine(
                        $"{t.Key,-40} {t.perFrame,8:F3}ms/f ({pct,5:F1}%)  calls/f={(double)t.Calls / frames:F1}  max={t.MaxMs:F3}ms");
                }
            }

            sb.AppendLine("==========================================");
            string report = sb.ToString();

            Console.WriteLine(report);
            var editorConsole = EngineDiagnostics.EditorConsole;
            if (editorConsole != null)
            {
                foreach (string raw in report.Split('\n'))
                {
                    string line = raw.TrimEnd('\r');
                    if (line.Length > 0)
                        editorConsole.WriteLine(line, 0.55f, 0.9f, 0.7f);
                }
            }

            try
            {
                EnsureLogPathUnlocked();
                File.WriteAllText(_latestPath!, report);
                string history = Path.Combine(Path.GetDirectoryName(_latestPath!)!, "play_path.log");
                File.AppendAllText(history, report + "\r\n", Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PlayPath] Failed to write log: {ex.Message}");
            }
        }

        private static void WriteGroup(
            StringBuilder sb,
            int frames,
            double avgFrame,
            string title,
            Func<string, bool> filter)
        {
            sb.AppendLine($"--- {title} ---");
            var rows = Accums
                .Where(k => k.Value.Calls > 0 && filter(k.Key))
                .Select(k => (k.Key, PerFrame: k.Value.TotalMs / frames, k.Value.Calls, k.Value.MaxMs))
                .OrderByDescending(t => t.PerFrame)
                .ToList();

            if (rows.Count == 0)
            {
                sb.AppendLine("(no samples)");
                sb.AppendLine();
                return;
            }

            foreach (var r in rows)
            {
                double pct = avgFrame > 0 ? r.PerFrame / avgFrame * 100.0 : 0;
                sb.AppendLine(
                    $"{r.Key,-40} {r.PerFrame,8:F3}ms/f ({pct,5:F1}%)  calls/f={(double)r.Calls / frames:F1}  max={r.MaxMs:F3}ms");
            }
            sb.AppendLine();
        }
    }
}
