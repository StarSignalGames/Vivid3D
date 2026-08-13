using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Optional debug log for VirtualRust / Draw2D integration diagnostics.
    /// Output: rust_debug.txt next to the running executable.
    ///
    /// Disabled by default (zero runtime cost — calls are removed at compile time).
    /// To enable: add RUST_DEBUG to DefineConstants in VirtualEngine.csproj, then rebuild.
    /// </summary>
    public static class RustDebug
    {
#if RUST_DEBUG
        public const bool Enabled = true;
#else
        public const bool Enabled = false;
#endif

        private static readonly object Lock = new();
        private static string? _path;
        private static bool _sessionStarted;

        public static string LogPath =>
            _path ??= Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "rust_debug.txt");

        [Conditional("RUST_DEBUG")]
        public static void StartSession(string? reason = null)
        {
            lock (Lock)
            {
                var header = new StringBuilder();
                header.AppendLine("================================================================");
                header.AppendLine($"Rust Debug Session: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
                header.AppendLine($"ExeDir: {AppDomain.CurrentDomain.BaseDirectory}");
                if (!string.IsNullOrWhiteSpace(reason))
                    header.AppendLine($"Reason: {reason}");
                header.AppendLine($"VirtualRust available: {VirtualRustIO.IsAvailable}");
                header.AppendLine("================================================================");
                File.WriteAllText(LogPath, header.ToString());
                _sessionStarted = true;
            }
        }

        [Conditional("RUST_DEBUG")]
        public static void Log(string message)
        {
            lock (Lock)
            {
                if (!_sessionStarted)
                    StartSession("implicit");

                string line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
                File.AppendAllText(LogPath, line + Environment.NewLine);
            }
        }

        [Conditional("RUST_DEBUG")]
        public static void Log(string category, string message)
        {
            Log($"[{category}] {message}");
        }

        [Conditional("RUST_DEBUG")]
        public static void LogException(string category, Exception ex)
        {
            Log(category, $"{ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
        }

        [Conditional("RUST_DEBUG")]
        public static void LogDraw2D(string message) => Log("Draw2D", message);

        [Conditional("RUST_DEBUG")]
        public static void LogVirtualRustIO(string message) => Log("VirtualRustIO", message);
    }
}
