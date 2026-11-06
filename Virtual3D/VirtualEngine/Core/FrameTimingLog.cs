using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Virtual3D.Core;

/// <summary>
/// Writes slow-frame timing to <c>frame_timing.txt</c> in the project folder.
/// Active when Engine settings → Diagnostics → GUI Profiler is on. Only frames slower than
/// <see cref="SlowFrameMs"/> are written, with a breakdown of each measured section, so one door
/// test leaves a short file to read instead of console spam. The file is rewritten each time the
/// editor starts a Play session.
/// </summary>
public static class FrameTimingLog
{
    private const double SlowFrameMs = 20.0;
    private const string FileName = "frame_timing.txt";

    private static readonly Dictionary<string, double> Sections = new();
    private static readonly StringBuilder Pending = new();
    private static bool _headerWritten;
    private static bool _wasPlaying;
    private static bool _writeErrorReported;
    private static bool _benchRan;
    public const bool RunVectorBenchmark = false;

    private static string LogPath
    {
        get
        {
            string? root = GameManager.ProjectPath;
            if (string.IsNullOrEmpty(root))
                root = AppContext.BaseDirectory;
            return Path.Combine(root, FileName);
        }
    }

    public static bool Enabled => ResonanceLang.Runtime.RlProfiling.Enabled && EngineSettings.GuiProfileEnabled;

    /// <summary>Start timing a section. Pass the returned value to <see cref="Add"/>.</summary>
    public static long Start() => Enabled ? Stopwatch.GetTimestamp() : 0;

    /// <summary>Add elapsed time since <paramref name="start"/> to the named section for this frame.</summary>
    public static void Add(string name, long start)
    {
        if (start == 0 || !Enabled)
            return;
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Sections.TryGetValue(name, out double total);
        Sections[name] = total + ms;
    }

    /// <summary>Call once per rendered frame. Writes the frame only if it was slow.</summary>
    public static void EndFrame(double frameMs)
    {
        if (!Enabled)
        {
            Sections.Clear();
            return;
        }

        bool playing = ProjectInfo.CurrentRunMode == RunMode.Playing;
        if (playing && !_wasPlaying)
        {
            // New play session: start a fresh file.
            _headerWritten = false;
        }
        _wasPlaying = playing;

        // One-time vector math benchmark on the first Play frame (writes vector_bench.txt).
        // Off by default: it blocks the main thread for several seconds. Set RunVectorBenchmark to true to use it.
        if (RunVectorBenchmark && playing && !_benchRan)
        {
            _benchRan = true;
            string? root = GameManager.ProjectPath;
            VirtualEngine.Resonance.RlVectorBenchmark.RunOnce(
                string.IsNullOrEmpty(root) ? AppContext.BaseDirectory : root);
        }

        // Only slow frames (>= SlowFrameMs) are written. Writing every play frame cost file I/O on the
        // main thread, which showed up as frame time itself.
        if (playing && frameMs >= SlowFrameMs)
        {
            try
            {
                if (!_headerWritten)
                {
                    File.WriteAllText(LogPath,
                        $"frame_timing: every play frame; slow = >= {SlowFrameMs} ms, {DateTime.Now:HH:mm:ss}{Environment.NewLine}");
                    _headerWritten = true;
                }

                var sb = new StringBuilder();
                sb.Append($"{DateTime.Now:HH:mm:ss.fff}  {(frameMs >= SlowFrameMs ? "SLOW" : "ok  ")}  frame {frameMs:0.0} ms");
                foreach (var kv in Sections)
                    sb.Append($"  {kv.Key} {kv.Value:0.0}");
                sb.AppendLine();
                File.AppendAllText(LogPath, sb.ToString());
            }
            catch (Exception ex)
            {
                // Report once so a failed write is visible instead of silently losing data.
                if (!_writeErrorReported)
                {
                    _writeErrorReported = true;
                    Console.WriteLine($"[FrameTimingLog] Could not write {LogPath}: {ex.Message}");
                }
            }
        }

        Sections.Clear();
    }
}
