using System.Text.Json.Nodes;

namespace VirtualEditor.Mcp
{
    /// <summary>Recent MCP tool calls (running + finished) for the on-screen activity overlay.</summary>
    public static class McpActivity
    {
        public sealed class Entry
        {
            public long Id;
            public string Tool = "";
            public string Args = "";
            public long StartTick;
            public long EndTick;      // 0 while running
            public bool Ok;
            public bool Running => EndTick == 0;
        }

        private const int Keep = 12;
        private static readonly object Gate = new();
        private static readonly List<Entry> Entries = new();
        private static long _nextId = 1;
        private static long _lastActivityTick;

        public static long Begin(string tool, JsonObject args)
        {
            lock (Gate)
            {
                var e = new Entry { Id = _nextId++, Tool = tool, Args = Summarize(tool, args), StartTick = Environment.TickCount64 };
                Entries.Add(e);
                if (Entries.Count > Keep) Entries.RemoveAt(0);
                _lastActivityTick = e.StartTick;
                return e.Id;
            }
        }

        public static void End(long id, bool ok)
        {
            lock (Gate)
            {
                foreach (Entry e in Entries)
                {
                    if (e.Id != id) continue;
                    e.Ok = ok;
                    e.EndTick = Environment.TickCount64;
                    _lastActivityTick = e.EndTick;
                    break;
                }
            }
        }

        /// <summary>Snapshot (oldest first) plus ms since the last activity.</summary>
        public static List<(Entry Entry, long StartTick, long EndTick)> Snapshot(out long idleMs)
        {
            lock (Gate)
            {
                idleMs = _lastActivityTick == 0 ? long.MaxValue : Environment.TickCount64 - _lastActivityTick;
                var copy = new List<(Entry, long, long)>(Entries.Count);
                foreach (Entry e in Entries) copy.Add((e, e.StartTick, e.EndTick));
                return copy;
            }
        }

        public static bool AnyRunning
        {
            get { lock (Gate) { return Entries.Any(e => e.Running); } }
        }

        /// <summary>One short line of the most telling arguments ("kind=cube name=Door").</summary>
        private static string Summarize(string tool, JsonObject args)
        {
            if (args.Count == 0) return "";
            if (tool == "exec_csharp" && args["code"] is JsonNode code)
            {
                string first = (code.ToString().Split('\n').FirstOrDefault() ?? "").Trim();
                return "code: " + Clip(first, 44);
            }

            var parts = new List<string>();
            foreach (var kv in args)
            {
                if (parts.Count >= 3) break;
                if (kv.Value == null) continue;
                string v = kv.Value is JsonValue jv && jv.TryGetValue(out string? s) ? s! : kv.Value.ToJsonString();
                parts.Add($"{kv.Key}={Clip(v.Replace('\n', ' '), 22)}");
            }

            return string.Join(" ", parts);
        }

        private static string Clip(string s, int max) => s.Length <= max ? s : s.Substring(0, max - 1) + "~";
    }
}
