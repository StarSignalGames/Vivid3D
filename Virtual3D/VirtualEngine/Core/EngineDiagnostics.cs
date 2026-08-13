using System.IO;
using Virtual3D.Draw;

namespace Virtual3D.Core
{
    /// <summary>
    /// Central switches for optional engine file logs and verbose console output.
    /// Diagnostic code remains in place; these flags gate it at runtime.
    /// </summary>
    public static class EngineDiagnostics
    {
        /// <summary>When false, mesh LOD / profiler file logs are skipped.</summary>
        public static bool EnableFileLogs { get; set; }

        /// <summary>When true, emits the 1 Hz baseline profiler report to the console (no file I/O).</summary>
        public static bool EnableConsoleProfiling { get; set; }

        /// <summary>When false, non-error debug traces are not written to the console.</summary>
        public static bool EnableVerboseConsole { get; set; }

        /// <summary>Full page-table scans for profiler context — file logs only (distorts FPS if run every frame).</summary>
        public static bool EnableRuntimeStats => EnableFileLogs;

        /// <summary>Editor console sink when the S3D editor console panel is active.</summary>
        public static IEditorConsole? EditorConsole { get; set; }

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
            // TEMP DIAGNOSTIC: default console profiling on so the 1Hz frame-time breakdown
            // shows up in the Console Output panel without extra setup. GameManager.Initialize()
            // calls ApplyDefaults() during editor startup, which was clobbering Program.cs's
            // explicit SetConsoleProfiling(true) — revert to false once the ~60 FPS cap is found.
            EnableConsoleProfiling = true;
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
    }
}
