using System.Text.Json.Nodes;
using Vivid3D.Core;

namespace VirtualEditor.Mcp
{
    /// <summary>Project content tools (Content Browser data straight from disk): content_tree, content_search.</summary>
    public static partial class McpTools
    {
        private static (ProjectContentIndex? Index, McpToolResult? Error) ContentIndex(JsonObject a)
        {
            string root = ProjectInfo.CurrentProjectPath;
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                return (null, McpToolResult.Error("No project is selected (pick one on the hub; see project_info)."));
            bool hidden = a["includeHidden"]?.GetValue<bool>() ?? false;
            bool refresh = a["refresh"]?.GetValue<bool>() ?? false;
            return (ProjectContentIndex.Get(root, hidden, refresh), null);
        }

        private static JsonObject EntryJson(ProjectContentIndex.Entry e)
        {
            var o = new JsonObject { ["path"] = e.Path, ["type"] = e.Type };
            if (!e.IsDir)
            {
                o["size"] = e.Size;
                o["modified"] = e.ModifiedUtc.ToString("yyyy-MM-dd HH:mm:ss") + "Z";
            }

            return o;
        }

        private static void RegisterContent(McpServer server)
        {
            server.Register(new McpTool
            {
                Name = "content_tree",
                Description = "Browse the project's content like the Content Browser, from disk (not the engine VFS): folders with file counts and type breakdown, listing one level at a time or several levels deep. " +
                              "Start with no arguments (project root), then drill into a folder with 'path'. 'depth' > 1 nests sub-folders. Types: script, scene, model, texture, audio, video, font, event, ui, node, shader, doc, config, blendspace, particlefx, state-machine, other. " +
                              "Dot-folders (.editor etc.), bin, obj, .git are skipped unless includeHidden. Use content_search to find things by wildcard.",
                MainThread = false,
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "path": { "type": "string", "description": "Project-relative folder (default: project root)." },
                    "depth": { "type": "integer", "description": "Folder levels to expand (default 1, max 6)." },
                    "files": { "type": "boolean", "description": "List files in each expanded folder (default true; capped per folder)." },
                    "maxFilesPerFolder": { "type": "integer", "description": "Default 40." },
                    "includeHidden": { "type": "boolean" },
                    "refresh": { "type": "boolean", "description": "Rescan the disk now instead of using the few-second cache." }
                  }
                }
                """),
                Handler = a =>
                {
                    var (idx, err) = ContentIndex(a);
                    if (idx == null) return err!;

                    string? path = ProjectContentIndex.NormalizeDir(a["path"]?.GetValue<string>());
                    int depth = Math.Clamp(a["depth"]?.GetValue<int>() ?? 1, 1, 6);
                    bool files = a["files"]?.GetValue<bool>() ?? true;
                    int maxFiles = Math.Clamp(a["maxFilesPerFolder"]?.GetValue<int>() ?? 40, 0, 500);

                    if (path != null && !idx.Entries.Any(e => e.IsDir && string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)))
                        return McpToolResult.Error($"Folder not found in the project: '{path}'. Browse from the root with no 'path'.");

                    JsonObject Node(string? dir, int d)
                    {
                        var kids = idx.Children(dir).ToList();
                        var folders = kids.Where(k => k.IsDir).ToList();
                        var fs = kids.Where(k => !k.IsDir).ToList();
                        string prefix = dir == null ? "" : dir + "/";
                        var all = idx.Entries.Where(e => !e.IsDir && (dir == null || e.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))).ToList();

                        var types = new JsonObject();
                        foreach (var g in all.GroupBy(e => e.Type).OrderByDescending(g => g.Count())) types[g.Key] = g.Count();

                        var o = new JsonObject
                        {
                            ["path"] = dir ?? "",
                            ["folderCount"] = folders.Count,
                            ["fileCount"] = fs.Count,
                            ["totalFilesBelow"] = all.Count,
                            ["typesBelow"] = types
                        };

                        var folderArr = new JsonArray();
                        foreach (var f in folders)
                        {
                            folderArr.Add(d > 1
                                ? Node(f.Path, d - 1)
                                : new JsonObject
                                {
                                    ["path"] = f.Path,
                                    ["totalFilesBelow"] = idx.Entries.Count(e => !e.IsDir && e.Path.StartsWith(f.Path + "/", StringComparison.OrdinalIgnoreCase))
                                });
                        }

                        o["folders"] = folderArr;
                        if (files)
                        {
                            var fileArr = new JsonArray();
                            foreach (var f in fs.Take(maxFiles)) fileArr.Add(EntryJson(f));
                            o["files"] = fileArr;
                            if (fs.Count > maxFiles) o["filesTruncated"] = fs.Count - maxFiles;
                        }

                        return o;
                    }

                    JsonObject result = Node(path, depth);
                    result["projectRoot"] = idx.Root;
                    result["indexed"] = idx.Entries.Count;
                    if (idx.Truncated) result["indexTruncated"] = true;
                    return McpToolResult.Json(result);
                }
            });

            server.Register(new McpTool
            {
                Name = "content_search",
                Description = "Search the whole project's files (and optionally folders) with wildcards. 'pattern': * = any chars within one path segment, ** = any chars across folders, ? = one char; case-insensitive; " +
                              "several patterns separated by '|'. A pattern with no '/' matches the file NAME (e.g. '*.scene', 'door*', '*Interaction.cs'); a pattern containing '/' matches the project-relative PATH (e.g. 'Code/**/*.cs', 'content/**/guard*'). " +
                              "A pattern with no wildcard is a contains-match. Filter with 'type' (script, scene, model, texture, audio, video, font, event, ui, node, shader, doc, config, blendspace, particlefx, ...) and 'path' (folder prefix). " +
                              "'text' additionally greps inside text files (scripts, json, events, ...) and returns matching lines with line numbers.",
                MainThread = false,
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "pattern": { "type": "string", "description": "Wildcard pattern(s), '|' separated. Omit to list everything matching the other filters." },
                    "type": { "type": "string", "description": "Asset type(s), comma separated: script, scene, model, texture, ..." },
                    "path": { "type": "string", "description": "Only below this project-relative folder." },
                    "text": { "type": "string", "description": "Grep text (case-insensitive substring) inside matching text files." },
                    "folders": { "type": "boolean", "description": "Also match folders (default false)." },
                    "sort": { "type": "string", "enum": ["path", "modified", "size"], "description": "Default path." },
                    "limit": { "type": "integer", "description": "Max results (default 100, max 1000)." },
                    "includeHidden": { "type": "boolean" },
                    "refresh": { "type": "boolean" }
                  }
                }
                """),
                Handler = a =>
                {
                    var (idx, err) = ContentIndex(a);
                    if (idx == null) return err!;

                    string? pattern = a["pattern"]?.GetValue<string>();
                    string? type = a["type"]?.GetValue<string>();
                    string? under = a["path"]?.GetValue<string>();
                    string? text = a["text"]?.GetValue<string>();
                    bool folders = a["folders"]?.GetValue<bool>() ?? false;
                    string sort = a["sort"]?.GetValue<string>() ?? "path";
                    int limit = Math.Clamp(a["limit"]?.GetValue<int>() ?? 100, 1, 1000);

                    IEnumerable<ProjectContentIndex.Entry> q;
                    try { q = idx.Search(pattern, type, under, includeDirs: folders, filesOnly: !folders); }
                    catch (ArgumentException ex) { return McpToolResult.Error($"Invalid pattern: {ex.Message}"); }

                    var matches = q.ToList();
                    if (!string.IsNullOrEmpty(text))
                    {
                        // Grep inside text files only; cap the work so a broad query cannot stall.
                        var textHits = new JsonArray();
                        int filesScanned = 0, found = 0;
                        foreach (var e in matches.Where(ProjectContentIndex.IsTextFile))
                        {
                            if (filesScanned++ >= 3000 || found >= limit) break;
                            if (e.Size > 2_000_000) continue;
                            string full = Path.Combine(idx.Root, e.Path.Replace('/', Path.DirectorySeparatorChar));
                            string[] lines;
                            try { lines = File.ReadAllLines(full); } catch { continue; }
                            var hits = new JsonArray();
                            for (int i = 0; i < lines.Length && hits.Count < 8; i++)
                            {
                                if (lines[i].Contains(text, StringComparison.OrdinalIgnoreCase))
                                    hits.Add(new JsonObject { ["line"] = i + 1, ["text"] = lines[i].Trim().Length > 200 ? lines[i].Trim().Substring(0, 200) + "..." : lines[i].Trim() });
                            }

                            if (hits.Count > 0)
                            {
                                found++;
                                textHits.Add(new JsonObject { ["path"] = e.Path, ["type"] = e.Type, ["matches"] = hits });
                            }
                        }

                        return McpToolResult.Json(new JsonObject
                        {
                            ["query"] = text,
                            ["scopeFiles"] = matches.Count(ProjectContentIndex.IsTextFile),
                            ["filesWithMatches"] = found,
                            ["results"] = textHits
                        });
                    }

                    matches = sort switch
                    {
                        "modified" => matches.OrderByDescending(e => e.ModifiedUtc).ToList(),
                        "size" => matches.OrderByDescending(e => e.Size).ToList(),
                        _ => matches
                    };

                    var arr = new JsonArray();
                    foreach (var e in matches.Take(limit)) arr.Add(EntryJson(e));
                    var o = new JsonObject
                    {
                        ["projectRoot"] = idx.Root,
                        ["matched"] = matches.Count,
                        ["results"] = arr
                    };
                    if (matches.Count > limit) o["truncated"] = matches.Count - limit;
                    if (idx.Truncated) o["indexTruncated"] = true;
                    return McpToolResult.Json(o);
                }
            });
        }
    }
}
