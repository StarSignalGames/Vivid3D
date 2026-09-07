using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Virtual3D.Core
{
    /// <summary>
    /// Appends memory diagnostics to <c>memorylog.txt</c> next to the running exe.
    /// Used to identify real WorkingSet amplifiers (not guesses) before changing pool sizes.
    /// </summary>
    public static class MemDiag
    {
        private static readonly object _lock = new();
        private static string? _logPath;
        private static long _trackedBytes;
        private static readonly ConcurrentDictionary<string, long> _namedTotals = new(StringComparer.OrdinalIgnoreCase);
        private static int _enabled = -1; // -1 = unset, 0 = off, 1 = on

        /// <summary>When unset, enabled automatically in <see cref="EngineMode.Game"/>.</summary>
        public static bool Enabled
        {
            get
            {
                int v = Volatile.Read(ref _enabled);
                if (v >= 0)
                    return v != 0;
                return ProjectInfo.Mode == EngineMode.Game;
            }
            set => Volatile.Write(ref _enabled, value ? 1 : 0);
        }

        public static string LogPath
        {
            get
            {
                EnsurePath();
                return _logPath!;
            }
        }

        private static void EnsurePath()
        {
            if (_logPath != null)
                return;
            lock (_lock)
            {
                if (_logPath != null)
                    return;
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                _logPath = Path.Combine(dir, "memorylog.txt");
            }
        }

        public static void Checkpoint(string label)
        {
            if (!Enabled)
                return;

            try
            {
                using var proc = Process.GetCurrentProcess();
                proc.Refresh();
                long ws = proc.WorkingSet64;
                long priv = proc.PrivateMemorySize64;
                long virt = proc.VirtualMemorySize64;
                long gc = GC.GetTotalMemory(forceFullCollection: false);
                long tracked = Interlocked.Read(ref _trackedBytes);

                var sb = new StringBuilder(512);
                sb.Append(DateTime.Now.ToString("HH:mm:ss.fff"));
                sb.Append(" | ");
                sb.Append(label);
                sb.Append(" | WS=");
                sb.Append(FormatMb(ws));
                sb.Append(" Priv=");
                sb.Append(FormatMb(priv));
                sb.Append(" Virt=");
                sb.Append(FormatMb(virt));
                sb.Append(" GC=");
                sb.Append(FormatMb(gc));
                sb.Append(" TrackedAlloc=");
                sb.Append(FormatMb(tracked));
                AppendResourceManagerStats(sb);
                WriteLine(sb.ToString());
            }
            catch (Exception ex)
            {
                try { WriteLine($"[MemDiag] Checkpoint failed ({label}): {ex.Message}"); }
                catch { /* ignore */ }
            }
        }

        /// <summary>Record a named allocation (GPU buffer, texture upload, etc.).</summary>
        public static void Alloc(string name, long bytes, string? detail = null)
        {
            if (!Enabled || bytes <= 0)
                return;

            Interlocked.Add(ref _trackedBytes, bytes);
            _namedTotals.AddOrUpdate(name, bytes, (_, prev) => prev + bytes);

            var sb = new StringBuilder(256);
            sb.Append(DateTime.Now.ToString("HH:mm:ss.fff"));
            sb.Append(" | +ALLOC ");
            sb.Append(name);
            sb.Append(' ');
            sb.Append(FormatMb(bytes));
            if (!string.IsNullOrEmpty(detail))
            {
                sb.Append(" | ");
                sb.Append(detail);
            }
            sb.Append(" | totalTracked=");
            sb.Append(FormatMb(Interlocked.Read(ref _trackedBytes)));
            WriteLine(sb.ToString());
        }

        public static void Note(string message)
        {
            if (!Enabled)
                return;
            WriteLine($"{DateTime.Now:HH:mm:ss.fff} | {message}");
        }

        public static void DumpNamedTotals(string label)
        {
            if (!Enabled)
                return;

            var sb = new StringBuilder(1024);
            sb.Append(DateTime.Now.ToString("HH:mm:ss.fff"));
            sb.Append(" | TOTALS @ ");
            sb.Append(label);
            sb.AppendLine();

            foreach (var kv in _namedTotals)
            {
                sb.Append("  ");
                sb.Append(kv.Key);
                sb.Append(" = ");
                sb.AppendLine(FormatMb(kv.Value));
            }

            sb.Append("  (sum) = ");
            sb.Append(FormatMb(Interlocked.Read(ref _trackedBytes)));
            WriteLine(sb.ToString());
        }

        public static void ResetSession(string reason)
        {
            if (!Enabled)
                return;

            EnsurePath();
            lock (_lock)
            {
                try
                {
                    File.WriteAllText(_logPath!,
                        $"=== MemDiag session {DateTime.Now:yyyy-MM-dd HH:mm:ss} ({reason}) ==={Environment.NewLine}" +
                        $"exe={AppDomain.CurrentDomain.BaseDirectory}{Environment.NewLine}" +
                        $"mode={ProjectInfo.Mode}{Environment.NewLine}{Environment.NewLine}");
                }
                catch { /* ignore */ }
            }

            Interlocked.Exchange(ref _trackedBytes, 0);
            _namedTotals.Clear();
            Checkpoint("session-start");
        }

        private static void AppendResourceManagerStats(StringBuilder sb)
        {
            try
            {
                var (vfsBytes, vfsCount, texCount, modelCount, texCpuBytes) = ResourceManager.GetMemoryDiagStats();
                sb.Append(" VFS=");
                sb.Append(FormatMb(vfsBytes));
                sb.Append('(');
                sb.Append(vfsCount);
                sb.Append(") Tex=");
                sb.Append(texCount);
                sb.Append(" TexCPU=");
                sb.Append(FormatMb(texCpuBytes));
                sb.Append(" Models=");
                sb.Append(modelCount);
            }
            catch
            {
                // ResourceManager may not be ready
            }
        }

        private static void WriteLine(string line)
        {
            EnsurePath();
            lock (_lock)
            {
                try
                {
                    File.AppendAllText(_logPath!, line + Environment.NewLine);
                }
                catch
                {
                    // Disk full / locked — also echo so console still has evidence
                }
            }

            Console.WriteLine($"[MemDiag] {line}");
        }

        public static string FormatMb(long bytes)
        {
            if (bytes < 0)
                return "?";
            double mb = bytes / (1024.0 * 1024.0);
            if (mb >= 1024.0)
                return $"{mb / 1024.0:F2}GB";
            return $"{mb:F1}MB";
        }
    }
}
