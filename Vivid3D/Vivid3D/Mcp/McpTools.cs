using System.Text.Json.Nodes;
using Vivid3D.Core;

namespace VirtualEditor.Mcp
{
    /// <summary>Tool registry for the editor MCP bridge. Add new tool groups as partial files or separate static classes.</summary>
    public static partial class McpTools
    {
        private const string InstructionsBody =
            "Vivid3D editor MCP bridge. The editor is a persistent live GUI app (one instance, always running the bridge); every tool runs on the editor main thread at the start of a frame, " +
            "so calls are serialized and the user can watch (and interrupt) what you do. " +
            "The user picks the project on the editor hub, and can change it at any time: call 'project_info' for the authoritative current project before acting on files. " +
            "Inspect before changing; never assume names or values. " +
            "Every tool result starts with a status line: [OK] or [FAILED]. After [FAILED] do not give up and do not just repeat the same call: read the reason, apply one of the listed alternatives (another tool, different arguments, exec_csharp, or editing the data file directly), verify the outcome, and only report failure to the user after two different approaches have failed (say what you tried). " +
            "For assets stored as JSON (cinematics .cine, events .event, conversations .conv, UI layouts .ui, blend spaces, particle FX) write/edit the FILES directly using asset_template/asset_schema and check them with asset_validate instead of operating the editor UI. " +
            "After you create or edit a cinematic, ASK the user whether they want it inspected; on yes run cinematic_frames (one screenshot per 0.5 s) and study every frame for colour clashes and invisible text (cinematic-checks skill). " +
            "Use 'console' to read engine/editor log output after actions, especially after compiling scripts.";

        /// <summary>Instructions sent on MCP initialize, including the project open at that moment.</summary>
        public static string BuildInstructions()
        {
            string project = ProjectInfo.CurrentProjectPath;
            string line = string.IsNullOrWhiteSpace(project)
                ? "Current project: none selected yet."
                : $"Current project (full path): {FullProjectPath(project)}";
            return InstructionsBody + "\n" + line + " (this may change later in the session; project_info is always current).";
        }

        private static string FullProjectPath(string project)
        {
            try { return Path.GetFullPath(project); }
            catch { return project; }
        }

        private static JsonObject Schema(string json) => JsonNode.Parse(json)!.AsObject();

        public static void RegisterAll(McpServer server)
        {
            RegisterScene(server);
            RegisterUi(server);
            RegisterEditors(server);
            RegisterEdit(server);
            RegisterCode(server);
            RegisterTransform(server);
            RegisterInput(server);
            RegisterSettings(server);
            RegisterScripts(server);
            RegisterContent(server);
            RegisterAssets(server);
            RegisterCine(server);

            server.Register(new McpTool
            {
                Name = "ping",
                Description = "Health check. Returns product/version, run mode, project path and scene root count. Round-trips through the editor main thread, so it also proves the frame loop is alive.",
                Handler = _ =>
                {
                    var o = new JsonObject
                    {
                        ["product"] = ProductInfo.Title,
                        ["runMode"] = ProjectInfo.CurrentRunMode.ToString(),
                        ["currentState"] = GameManager.StateHost?.GetCurrentState()?.GetType().Name,
                        ["processId"] = Environment.ProcessId,
                        ["uptimeSeconds"] = McpServer.Current == null ? null : (int)(DateTime.UtcNow - McpServer.Current.StartedUtc).TotalSeconds,
                        ["project"] = string.IsNullOrWhiteSpace(ProjectInfo.CurrentProjectPath) ? "" : FullProjectPath(ProjectInfo.CurrentProjectPath),
                        ["sceneRoots"] = EditorGlobals.CurrentGraph?.Roots.Count
                    };
                    return McpToolResult.Json(o);
                }
            });

            server.Register(new McpTool
            {
                Name = "project_info",
                Description = "The project currently selected in the editor (chosen on the hub; can change any time). Returns the full project path, name, whether it looks valid, " +
                              "the active editor state, the current scene path and the project's .scene files. Call this first, and again whenever the user may have switched projects.",
                MainThread = false,
                Handler = _ =>
                {
                    string raw = ProjectInfo.CurrentProjectPath;
                    string full = string.IsNullOrWhiteSpace(raw) ? "" : FullProjectPath(raw);
                    bool exists = full.Length > 0 && Directory.Exists(full);

                    var scenes = new JsonArray();
                    int total = 0;
                    if (exists)
                    {
                        try
                        {
                            foreach (string f in Directory.EnumerateFiles(full, "*.scene", SearchOption.AllDirectories))
                            {
                                string rel = Path.GetRelativePath(full, f).Replace('\\', '/');
                                if (rel.StartsWith("bin/", StringComparison.OrdinalIgnoreCase) || rel.StartsWith("obj/", StringComparison.OrdinalIgnoreCase)) continue;
                                total++;
                                if (scenes.Count < 200) scenes.Add(rel);
                            }
                        }
                        catch { /* unreadable folder: report what we have */ }
                    }

                    var o = new JsonObject
                    {
                        ["projectPath"] = full,
                        ["projectName"] = full.Length == 0 ? "" : Path.GetFileName(full.TrimEnd('\\', '/')),
                        ["exists"] = exists,
                        ["hasProjectInfo"] = ProjectInfo.HasProjectInfo(full),
                        ["currentState"] = GameManager.StateHost?.GetCurrentState()?.GetType().Name,
                        ["runMode"] = ProjectInfo.CurrentRunMode.ToString(),
                        ["currentScenePath"] = EditorGlobals.CurrentScenePath,
                        ["sceneFileCount"] = total,
                        ["sceneFiles"] = scenes
                    };
                    return McpToolResult.Json(o);
                }
            });

            server.Register(new McpTool
            {
                Name = "console",
                Description = "Tail recent engine/editor console lines. Use 'since' with a previous 'latestSeq' to fetch only new lines.",
                MainThread = false,
                InputSchema = JsonNode.Parse("""
                {
                  "type": "object",
                  "properties": {
                    "count": { "type": "integer", "description": "Max lines to return (default 50, max 2000)." },
                    "level": { "type": "string", "enum": ["all", "warning", "error"], "description": "Minimum severity (default all)." },
                    "since": { "type": "integer", "description": "Only lines with seq greater than this." }
                  }
                }
                """)!.AsObject(),
                Handler = a =>
                {
                    int count = a["count"]?.GetValue<int>() ?? 50;
                    string level = a["level"]?.GetValue<string>() ?? "all";
                    long since = a["since"]?.GetValue<long>() ?? 0;
                    return McpToolResult.Json(McpLogBuffer.Tail(count, level, since));
                }
            });
        }
    }
}
