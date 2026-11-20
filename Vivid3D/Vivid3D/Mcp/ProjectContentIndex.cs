using System.Text;
using System.Text.RegularExpressions;

namespace VirtualEditor.Mcp
{
    /// <summary>
    /// In-memory index of everything under a project folder (what the Content Browser shows, straight from disk), with wildcard search.
    /// Paths are project-relative with '/' separators. Cached briefly and rebuilt when the project changes or on request.
    /// Pattern syntax (case-insensitive): <c>*</c> any chars except '/', <c>**</c> any chars including '/', <c>?</c> one char; several patterns separated by '|'.
    /// A pattern containing '/' is matched against the whole relative path, otherwise against the file/folder name. A pattern with no wildcard is a "contains" match.
    /// </summary>
    public sealed class ProjectContentIndex
    {
        public sealed record Entry(string Path, string Name, bool IsDir, string Ext, long Size, DateTime ModifiedUtc, string Type);

        private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".git", ".vs", "node_modules", "__pycache__" };
        private const int MaxEntries = 300_000;
        private const double CacheSeconds = 3.0;

        private static readonly Dictionary<string, string> ExtTypes = BuildExtTypes();

        private static readonly HashSet<string> TextExts = new(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".rl", ".json", ".txt", ".md", ".event", ".ui", ".xml", ".ini", ".info", ".scene", ".node", ".glsl", ".vert", ".frag",
            ".comp", ".hlsl", ".csv", ".yaml", ".yml", ".stm", ".logic", ".graph", ".blendspace", ".mat", ".cfg"
        };

        private static Dictionary<string, string> BuildExtTypes()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void Add(string type, params string[] exts) { foreach (string e in exts) d[e] = type; }
            Add("script", ".cs", ".rl");
            Add("scene", ".scene");
            Add("model", ".fbx", ".obj", ".gltf", ".glb", ".dae", ".3ds", ".blend", ".stl", ".ply", ".pk3", ".bsp");
            Add("texture", ".png", ".jpg", ".jpeg", ".tga", ".bmp", ".dds", ".hdr", ".exr", ".tif", ".tiff", ".gif", ".webp", ".ktx", ".ktx2");
            Add("audio", ".wav", ".mp3", ".ogg", ".flac");
            Add("video", ".mp4", ".avi", ".mov", ".webm", ".mkv");
            Add("font", ".ttf", ".otf");
            Add("event", ".event");
            Add("ui", ".ui");
            Add("node", ".node");
            Add("shader", ".glsl", ".vert", ".frag", ".comp", ".hlsl", ".spv");
            Add("doc", ".md", ".txt");
            Add("config", ".json", ".xml", ".ini", ".info", ".cfg", ".yaml", ".yml");
            Add("state-machine", ".stm");
            return d;
        }

        public static string TypeOf(string fileName)
        {
            string lower = fileName.ToLowerInvariant();
            if (lower.EndsWith(".blendspace.json")) return "blendspace";
            if (lower.EndsWith(".particlefx.json")) return "particlefx";
            if (lower.EndsWith(".fx.json")) return "fx";
            string ext = System.IO.Path.GetExtension(lower);
            return ext.Length > 0 && ExtTypes.TryGetValue(ext, out string? t) ? t : "other";
        }

        // ------------------------------------------------------------------ cache

        private static readonly object CacheGate = new();
        private static ProjectContentIndex? _cached;

        public string Root { get; }
        public DateTime BuiltUtc { get; }
        public IReadOnlyList<Entry> Entries { get; }
        public bool Truncated { get; }
        public bool IncludesHidden { get; }

        private ProjectContentIndex(string root, List<Entry> entries, bool truncated, bool includeHidden)
        {
            Root = root;
            Entries = entries;
            Truncated = truncated;
            IncludesHidden = includeHidden;
            BuiltUtc = DateTime.UtcNow;
        }

        /// <summary>Returns the cached index for <paramref name="root"/> or rebuilds it (also when older than a few seconds or <paramref name="refresh"/>).</summary>
        public static ProjectContentIndex Get(string root, bool includeHidden = false, bool refresh = false)
        {
            root = System.IO.Path.GetFullPath(root);
            lock (CacheGate)
            {
                var c = _cached;
                if (!refresh && c != null && string.Equals(c.Root, root, StringComparison.OrdinalIgnoreCase)
                    && c.IncludesHidden == includeHidden && (DateTime.UtcNow - c.BuiltUtc).TotalSeconds < CacheSeconds)
                    return c;
                _cached = Build(root, includeHidden);
                return _cached;
            }
        }

        private static ProjectContentIndex Build(string root, bool includeHidden)
        {
            var list = new List<Entry>(4096);
            bool truncated = false;

            void Walk(string dir)
            {
                if (truncated) return;
                IEnumerable<string> dirs, files;
                try
                {
                    dirs = Directory.EnumerateDirectories(dir);
                    files = Directory.EnumerateFiles(dir);
                }
                catch
                {
                    return; // unreadable folder
                }

                foreach (string d in dirs)
                {
                    string name = System.IO.Path.GetFileName(d);
                    if (SkipDirs.Contains(name)) continue;
                    if (!includeHidden && name.StartsWith('.')) continue;
                    if (list.Count >= MaxEntries) { truncated = true; return; }
                    DateTime mod = DateTime.MinValue;
                    try { mod = Directory.GetLastWriteTimeUtc(d); } catch { }
                    list.Add(new Entry(Rel(d), name, true, "", 0, mod, "folder"));
                    Walk(d);
                }

                foreach (string f in files)
                {
                    if (list.Count >= MaxEntries) { truncated = true; return; }
                    string name = System.IO.Path.GetFileName(f);
                    if (!includeHidden && name.StartsWith('.')) continue;
                    long size = 0;
                    DateTime mod = DateTime.MinValue;
                    try { var fi = new FileInfo(f); size = fi.Length; mod = fi.LastWriteTimeUtc; } catch { }
                    list.Add(new Entry(Rel(f), name, false, System.IO.Path.GetExtension(name).ToLowerInvariant(), size, mod, TypeOf(name)));
                }
            }

            string Rel(string full) => System.IO.Path.GetRelativePath(root, full).Replace('\\', '/');

            if (Directory.Exists(root)) Walk(root);
            list.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
            return new ProjectContentIndex(root, list, truncated, includeHidden);
        }

        // ------------------------------------------------------------------ search

        /// <summary>Compiles '|'-separated wildcard patterns. Returns matchers (pattern text, matches path?, regex).</summary>
        public static List<(bool OnPath, Regex Rx)> CompilePatterns(string patterns)
        {
            var result = new List<(bool, Regex)>();
            foreach (string raw in patterns.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string p = raw.Replace('\\', '/');
                bool onPath = p.Contains('/');
                bool hasWild = p.Contains('*') || p.Contains('?');
                var sb = new StringBuilder("^");
                if (!hasWild) sb.Append(".*");
                for (int i = 0; i < p.Length; i++)
                {
                    char c = p[i];
                    if (c == '*')
                    {
                        if (i + 1 < p.Length && p[i + 1] == '*')
                        {
                            sb.Append(".*");
                            i++;
                            if (i + 1 < p.Length && p[i + 1] == '/') { sb.Append("(?:/)?"); i++; }
                        }
                        else sb.Append("[^/]*");
                    }
                    else if (c == '?') sb.Append("[^/]");
                    else sb.Append(Regex.Escape(c.ToString()));
                }

                if (!hasWild) sb.Append(".*");
                sb.Append('$');
                result.Add((onPath, new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled)));
            }

            return result;
        }

        public IEnumerable<Entry> Search(string? patterns, string? type = null, string? underPath = null, bool includeDirs = false, bool filesOnly = true)
        {
            var matchers = string.IsNullOrWhiteSpace(patterns) ? null : CompilePatterns(patterns);
            string? prefix = NormalizeDir(underPath);
            HashSet<string>? types = string.IsNullOrWhiteSpace(type)
                ? null
                : new HashSet<string>(type.Split(new[] { ',', '|', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim().ToLowerInvariant()));

            foreach (Entry e in Entries)
            {
                if (e.IsDir && !(includeDirs || !filesOnly)) continue;
                if (prefix != null && !(e.Path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase) || string.Equals(e.Path, prefix, StringComparison.OrdinalIgnoreCase))) continue;
                if (types != null && !types.Contains(e.Type)) continue;
                if (matchers != null)
                {
                    bool ok = false;
                    foreach (var (onPath, rx) in matchers)
                    {
                        if (rx.IsMatch(onPath ? e.Path : e.Name)) { ok = true; break; }
                    }

                    if (!ok) continue;
                }

                yield return e;
            }
        }

        public static string? NormalizeDir(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return null;
            string n = p.Replace('\\', '/').Trim().Trim('/');
            return n.Length == 0 || n == "." ? null : n;
        }

        public static bool IsTextFile(Entry e) => !e.IsDir && TextExts.Contains(e.Ext);

        /// <summary>Entries directly inside <paramref name="dir"/> (null = project root).</summary>
        public IEnumerable<Entry> Children(string? dir)
        {
            string? d = NormalizeDir(dir);
            foreach (Entry e in Entries)
            {
                int slash = e.Path.LastIndexOf('/');
                string parent = slash < 0 ? "" : e.Path.Substring(0, slash);
                if (string.Equals(parent, d ?? "", StringComparison.OrdinalIgnoreCase)) yield return e;
            }
        }
    }
}
