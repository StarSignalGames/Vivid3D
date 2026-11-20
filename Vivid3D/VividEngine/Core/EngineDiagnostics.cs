using System;
using System.Collections.Generic;
using System.IO;
using Vivid3D.Draw;

namespace Vivid3D.Core
{
    /// <summary>
    /// Central switches for optional engine file logs and verbose console output.
    /// Diagnostic code remains in place; these flags gate it at runtime.
    /// </summary>
    public static class EngineDiagnostics
    {
        private const int MaxPendingConsoleLines = 256;
        private static readonly object PendingLock = new();
        private static readonly List<(ConsoleMessageKind Kind, string Message)> PendingConsoleLines = new();
        private static IEditorConsole? _editorConsole;

        /// <summary>When false, mesh LOD / profiler file logs are skipped.</summary>
        public static bool EnableFileLogs { get; set; }

        /// <summary>When true, emits the 1 Hz baseline profiler report to the console (no file I/O).</summary>
        public static bool EnableConsoleProfiling { get; set; }

        /// <summary>When false, non-error debug traces are not written to the console.</summary>
        public static bool EnableVerboseConsole { get; set; }

        /// <summary>Full page-table scans for profiler context — file logs only (distorts FPS if run every frame).</summary>
        public static bool EnableRuntimeStats => EnableFileLogs;

        /// <summary>
        /// Editor console sink when the S3D editor console panel is active.
        /// Assigning a sink flushes any Print* lines buffered while it was null
        /// (e.g. project script compile during S3DEditor Init before the panel exists).
        /// </summary>
        public static IEditorConsole? EditorConsole
        {
            get => _editorConsole;
            set
            {
                _editorConsole = value;
                if (value != null)
                    FlushPendingConsole(value);
            }
        }

        /// <summary>
        /// Raised for every line routed through <see cref="Log"/> / <c>Print*</c> (any thread).
        /// Used by the MCP bridge to keep a tail of console output independent of the console panel.
        /// </summary>
        public static event Action<ConsoleMessageKind, string>? LineLogged;

        private static void RaiseLineLogged(ConsoleMessageKind kind, string message)
        {
            try { LineLogged?.Invoke(kind, message); }
            catch { /* observers must never break logging */ }
        }

        /// <summary>Reports a successfully resolved import texture to the S3D editor console.</summary>
        public static void LogTextureLoaded(string source, string mapType, string path)
        {
            string display = string.IsNullOrWhiteSpace(path) ? "(empty)" : Path.GetFileName(path);
            EditorConsole?.WriteLine($"[{source}] Loaded {mapType}: {display}", 0.45f, 0.95f, 0.55f);
        }

        /// <summary>Reports a failed import texture resolution to the S3D editor console.</summary>
        public static void LogTextureFailed(string source, string mapType, string path)
        {
            string display = string.IsNullOrWhiteSpace(path) ? "(empty)" : path;
            EditorConsole?.WriteLine($"[{source}] Failed to load {mapType}: {display}", 1f, 0.45f, 0.4f);
        }

        static EngineDiagnostics()
        {
            ApplyDefaults();
        }

        public static void ApplyDefaults()
        {
            EnableFileLogs = false;
            EnableVerboseConsole = false;
            EnableConsoleProfiling = false;
            ApplyProfilerFlags();
        }

        /// <summary>Sync profiler / mesh LOD flags after changing diagnostic switches.</summary>
        public static void ApplyProfilerFlags()
        {
            MeshLodDiagnostics.Enabled = EnableFileLogs;
            Profiler.EnableBaselineReporting = EnableFileLogs || EnableConsoleProfiling;
            Profiler.EnableBaselineLogFile = EnableFileLogs;
            Profiler.EnableBaselineConsole = EnableConsoleProfiling;
        }

        public static void SetFileLogs(bool enabled)
        {
            EnableFileLogs = enabled;
            ApplyProfilerFlags();
        }

        public static void SetConsoleProfiling(bool enabled)
        {
            EnableConsoleProfiling = enabled;
            ApplyProfilerFlags();
        }

        public static void SetVerboseConsole(bool enabled)
        {
            EnableVerboseConsole = enabled;
        }

        public static void LogVerbose(string message)
        {
            if (EnableVerboseConsole)
                System.Console.WriteLine(message);
        }

        /// <summary>
        /// Writes to System.Console and mirrors into the in-editor Console Output panel when present.
        /// Safe from bake/worker threads (editor console enqueue is locked).
        /// </summary>
        public static void Log(string message, float r = 0.7f, float g = 0.85f, float b = 1f)
        {
            System.Console.WriteLine(message);
            RaiseLineLogged(ConsoleMessageKind.Info, message);
            EditorConsole?.WriteLine(message, r, g, b);
        }

        /// <summary>Info line (white) to System.Console + editor console.</summary>
        public static void Print(string message)
            => Mirror(ConsoleMessageKind.Info, message, toSystemConsole: true);

        /// <summary>Error line (red) to System.Console + editor console.</summary>
        public static void PrintError(string message)
            => Mirror(ConsoleMessageKind.Error, message, toSystemConsole: true);

        /// <summary>Warning line (blue) to System.Console + editor console.</summary>
        public static void PrintWarning(string message)
            => Mirror(ConsoleMessageKind.Warning, message, toSystemConsole: true);

        /// <summary>
        /// Editor Console Output panel only (no Windows/System.Console).
        /// Buffers until <see cref="EditorConsole"/> is registered.
        /// </summary>
        public static void PrintEditor(string message)
            => Mirror(ConsoleMessageKind.Info, message, toSystemConsole: false);

        /// <summary>Editor console warning only (no System.Console).</summary>
        public static void PrintEditorWarning(string message)
            => Mirror(ConsoleMessageKind.Warning, message, toSystemConsole: false);

        /// <summary>Editor console error only (no System.Console).</summary>
        public static void PrintEditorError(string message)
            => Mirror(ConsoleMessageKind.Error, message, toSystemConsole: false);

        private static void Mirror(ConsoleMessageKind kind, string message, bool toSystemConsole)
        {
            message ??= "";
            if (toSystemConsole)
                System.Console.WriteLine(message);

            RaiseLineLogged(kind, message);

            var sink = _editorConsole;
            if (sink != null)
            {
                WriteToSink(sink, kind, message);
                return;
            }

            lock (PendingLock)
            {
                PendingConsoleLines.Add((kind, message));
                while (PendingConsoleLines.Count > MaxPendingConsoleLines)
                    PendingConsoleLines.RemoveAt(0);
            }
        }

        private static void FlushPendingConsole(IEditorConsole sink)
        {
            List<(ConsoleMessageKind Kind, string Message)> snapshot;
            lock (PendingLock)
            {
                if (PendingConsoleLines.Count == 0)
                    return;
                snapshot = new List<(ConsoleMessageKind, string)>(PendingConsoleLines);
                PendingConsoleLines.Clear();
            }

            foreach (var (kind, message) in snapshot)
                WriteToSink(sink, kind, message);
        }

        private static void WriteToSink(IEditorConsole sink, ConsoleMessageKind kind, string message)
        {
            switch (kind)
            {
                case ConsoleMessageKind.Error:
                    sink.PrintError(message);
                    break;
                case ConsoleMessageKind.Warning:
                    sink.PrintWarning(message);
                    break;
                default:
                    sink.Print(message);
                    break;
            }
        }
    }
}
