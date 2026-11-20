using System.Text.Json.Nodes;
using Vivid3D.Core;

namespace VirtualEditor.Mcp
{
    /// <summary>Thread-safe ring buffer of recent engine/editor log lines for the <c>console</c> MCP tool.</summary>
    public static class McpLogBuffer
    {
        private const int Capacity = 2000;

        private readonly record struct Entry(long Seq, DateTime Time, ConsoleMessageKind Kind, string Message);

        private static readonly object Gate = new();
        private static readonly List<Entry> Entries = new(Capacity);
        private static long _seq;
        private static bool _installed;

        private static McpConsoleTee? _tee;
        private static readonly Queue<(string Message, long Tick)> RecentEventLines = new();

        /// <summary>Sequence number of the newest recorded line (0 when none).</summary>
        public static long LatestSeq
        {
            get { lock (Gate) { return _seq; } }
        }

        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            EngineDiagnostics.LineLogged += OnLine;

            // Also capture plain Console.WriteLine (project scripts, NodeLogic.Log, engine traces). The code/RL editors temporarily
            // redirect Console and restore whatever was current, so a tee installed here stays consistent.
            _tee = new McpConsoleTee(Console.Out, AddConsoleLine);
            Console.SetOut(_tee);
        }

        public static void Uninstall()
        {
            if (!_installed) return;
            _installed = false;
            EngineDiagnostics.LineLogged -= OnLine;
        }

        private static void OnLine(ConsoleMessageKind kind, string message)
        {
            lock (Gate)
            {
                // Print/Log write to Console first (the tee already recorded the line as Info) and then raise this event with the real
                // severity: upgrade that entry instead of adding a duplicate.
                long now = Environment.TickCount64;
                for (int i = Entries.Count - 1; i >= 0 && i >= Entries.Count - 6; i--)
                {
                    Entry e = Entries[i];
                    if (string.Equals(e.Message, message, StringComparison.Ordinal) && (DateTime.Now - e.Time).TotalMilliseconds < 500)
                    {
                        Entries[i] = e with { Kind = kind };
                        return;
                    }
                }

                // Event first (PrintEditor* never reach Console): remember briefly so a later Console echo is not recorded twice.
                RecentEventLines.Enqueue((message, now));
                while (RecentEventLines.Count > 64) RecentEventLines.Dequeue();
                Add(kind, message);
            }
        }

        private static void AddConsoleLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            if (line.Length > 2000) line = line.Substring(0, 2000) + "...";
            lock (Gate)
            {
                long now = Environment.TickCount64;
                foreach (var (m, t) in RecentEventLines)
                {
                    if (now - t < 500 && string.Equals(m, line, StringComparison.Ordinal)) return;
                }

                ConsoleMessageKind kind = ConsoleMessageKind.Info;
                if (line.Contains("threw", StringComparison.Ordinal) || line.Contains("Exception", StringComparison.Ordinal)
                    || line.Contains("error", StringComparison.OrdinalIgnoreCase) || line.Contains("failed", StringComparison.OrdinalIgnoreCase))
                    kind = ConsoleMessageKind.Error;
                else if (line.Contains("warning", StringComparison.OrdinalIgnoreCase))
                    kind = ConsoleMessageKind.Warning;
                Add(kind, line);
            }
        }

        private static void Add(ConsoleMessageKind kind, string message)
        {
            Entries.Add(new Entry(++_seq, DateTime.Now, kind, message));
            if (Entries.Count > Capacity)
                Entries.RemoveRange(0, Entries.Count - Capacity);
        }

        /// <summary>Last <paramref name="count"/> lines at or above <paramref name="level"/> (all|warning|error) with Seq &gt; <paramref name="since"/>.</summary>
        public static JsonObject Tail(int count, string level, long since)
        {
            count = Math.Clamp(count, 1, Capacity);
            var lines = new List<Entry>();
            long latest;
            lock (Gate)
            {
                latest = _seq;
                for (int i = Entries.Count - 1; i >= 0 && lines.Count < count; i--)
                {
                    Entry e = Entries[i];
                    if (e.Seq <= since) break;
                    if (Passes(e.Kind, level))
                        lines.Add(e);
                }
            }

            lines.Reverse();
            var arr = new JsonArray();
            foreach (Entry e in lines)
            {
                arr.Add(new JsonObject
                {
                    ["seq"] = e.Seq,
                    ["time"] = e.Time.ToString("HH:mm:ss.fff"),
                    ["level"] = e.Kind.ToString().ToLowerInvariant(),
                    ["message"] = e.Message
                });
            }

            return new JsonObject { ["latestSeq"] = latest, ["lines"] = arr };
        }

        private static bool Passes(ConsoleMessageKind kind, string level) => level switch
        {
            "error" => kind == ConsoleMessageKind.Error,
            "warning" => kind == ConsoleMessageKind.Error || kind == ConsoleMessageKind.Warning,
            _ => true
        };
    }
}
