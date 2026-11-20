using System.Text.Json.Nodes;
using Vivid3D.Core;
using Vivid3D.States;
using VirtualEditor.UI;

namespace VirtualEditor.Mcp
{
    /// <summary>Workspace navigation: list_editors, open_editor (hub card), close_editor.</summary>
    public static partial class McpTools
    {
        private static JsonObject CurrentStateInfo()
        {
            var host = GameManager.StateHost;
            return new JsonObject
            {
                ["currentState"] = host?.GetCurrentState()?.GetType().Name,
                ["project"] = ProjectInfo.CurrentProjectPath
            };
        }

        private static void RegisterEditors(McpServer server)
        {
            server.Register(new McpTool
            {
                Name = "list_editors",
                Description = "Workspace cards available on the editor hub (e.g. 3d-scene-editor, material-editor) and the editor state that is currently active.",
                Handler = _ =>
                {
                    var arr = new JsonArray();
                    foreach (var w in EditorHubView.ListWorkspaces())
                    {
                        arr.Add(new JsonObject
                        {
                            ["id"] = w.Id,
                            ["title"] = w.Title,
                            ["description"] = w.Description,
                            ["hiddenOnHub"] = w.Hidden
                        });
                    }

                    var o = CurrentStateInfo();
                    o["editors"] = arr;
                    return McpToolResult.Json(o);
                }
            });

            server.Register(new McpTool
            {
                Name = "open_editor",
                Description = "Open an editor workspace directly, exactly like clicking its card on the hub (e.g. '3d-scene-editor', 's3deditor', 'material-editor'). " +
                              "Pushes the editor on top of the current state; the new editor finishes initializing over the next frames, so wait briefly (e.g. poll 'ping') before inspecting it. " +
                              "3D Scene Editor: it starts with a NEW blank scene by default and does NOT restore the project's previous scene unless you ask. " +
                              "Pass scene='<path to .scene>' (absolute, or relative to the project; see project_info.sceneFiles) to open a specific scene, or scene='last' to restore the previously open scene.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "editor": { "type": "string", "description": "Card id or title, see list_editors." },
                    "scene": { "type": "string", "description": "3D Scene Editor only: 'new' (default), 'last' (restore previous scene), or a .scene path." }
                  },
                  "required": ["editor"]
                }
                """),
                Handler = a =>
                {
                    string? name = a["editor"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(name)) return McpToolResult.Error("Missing 'editor'.");

                    var host = GameManager.StateHost;
                    if (host == null) return McpToolResult.Error("No state host available.");

                    // Scene choice for the 3D Scene Editor: blank unless explicitly asked otherwise.
                    string sceneArg = (a["scene"]?.GetValue<string>() ?? "new").Trim();
                    bool wantLast = sceneArg.Equals("last", StringComparison.OrdinalIgnoreCase);
                    bool wantNew = sceneArg.Length == 0 || sceneArg.Equals("new", StringComparison.OrdinalIgnoreCase);
                    string? scenePath = null;
                    if (!wantLast && !wantNew)
                    {
                        scenePath = sceneArg;
                        try
                        {
                            if (!Path.IsPathRooted(scenePath) && !string.IsNullOrWhiteSpace(ProjectInfo.CurrentProjectPath))
                                scenePath = Path.Combine(ProjectInfo.CurrentProjectPath, scenePath);
                            scenePath = Path.GetFullPath(scenePath);
                        }
                        catch (Exception ex)
                        {
                            return McpToolResult.Error($"Invalid scene path '{sceneArg}': {ex.Message}");
                        }

                        if (!File.Exists(scenePath))
                            return McpToolResult.Error($"Scene file not found: {scenePath} (see project_info.sceneFiles).");
                    }

                    bool priorSkip = EditorGlobals.SkipNextSceneRestore;
                    string? priorOpen = EditorGlobals.OpenSceneOnStart;

                    // blankScene=true sets EditorGlobals.SkipNextSceneRestore (the hub's "Run With New Scene").
                    State? state = EditorHubView.CreateWorkspace(name, blankScene: !wantLast, out string id);
                    if (state == null)
                    {
                        EditorGlobals.SkipNextSceneRestore = priorSkip;
                        string ids = string.Join(", ", EditorHubView.ListWorkspaces().Select(w => w.Id));
                        return McpToolResult.Error($"Unknown editor '{name}'. Available: {ids}");
                    }

                    if (host.GetCurrentState()?.GetType() == state.GetType())
                    {
                        EditorGlobals.SkipNextSceneRestore = priorSkip;
                        EditorGlobals.OpenSceneOnStart = priorOpen;
                        return McpToolResult.Json(new JsonObject
                        {
                            ["requested"] = id,
                            ["state"] = state.GetType().Name,
                            ["note"] = "That editor is already active, nothing was changed. Use scene_io to load/new scenes."
                        });
                    }

                    if (id == "3d-scene-editor" && scenePath != null)
                        EditorGlobals.OpenSceneOnStart = scenePath;
                    if (id == "3d-scene-editor" && wantNew)
                        EditorGlobals.GridOnNextStart = true;

                    host.PushState(state);
                    var o = new JsonObject
                    {
                        ["requested"] = id,
                        ["state"] = state.GetType().Name,
                        ["scene"] = id != "3d-scene-editor" ? null : wantLast ? "last (restored)" : scenePath ?? "new (blank)",
                        ["note"] = "Push queued; state initializes this frame or the next."
                    };
                    return McpToolResult.Json(o);
                }
            });

            server.Register(new McpTool
            {
                Name = "close_editor",
                Description = "Pop the current editor state (back toward the hub). Does NOT save: unsaved changes may trigger the editor's own prompt or be lost.",
                Handler = _ =>
                {
                    var host = GameManager.StateHost;
                    if (host == null) return McpToolResult.Error("No state host available.");
                    string? before = host.GetCurrentState()?.GetType().Name;
                    host.PopState();
                    return McpToolResult.Json(new JsonObject { ["popped"] = before });
                }
            });
        }
    }
}
