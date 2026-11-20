using System.Text;

namespace VirtualEditor.Mcp
{
    /// <summary>
    /// Wraps every tool result with an explicit status line so Claude always knows whether a command worked:
    /// "[OK] tool completed in N ms." or "[FAILED] tool ..." followed by concrete alternatives to try next.
    /// The original content follows unchanged.
    /// </summary>
    internal static class McpStatus
    {
        public static McpToolResult Annotate(string tool, McpToolResult result, long ms)
        {
            var wrapped = new McpToolResult { IsError = result.IsError };
            string firstText = result.Content
                .Where(c => c["type"]?.GetValue<string>() == "text")
                .Select(c => c["text"]?.GetValue<string>() ?? "")
                .FirstOrDefault() ?? "";

            string status;
            if (!result.IsError)
            {
                status = $"[OK] {tool} succeeded in {ms} ms.";
            }
            else
            {
                string reason = firstText.Replace("\r", "").Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "no error text";
                // Structured error payloads (asset_validate, settings_set, exec_csharp ...): summarize instead of printing "{".
                if (firstText.TrimStart().StartsWith("{"))
                {
                    try
                    {
                        var o = System.Text.Json.Nodes.JsonNode.Parse(firstText) as System.Text.Json.Nodes.JsonObject;
                        string? msg = (o?["errors"] as System.Text.Json.Nodes.JsonArray)?.FirstOrDefault()?["message"]?.GetValue<string>()
                                      ?? (o?["errors"] as System.Text.Json.Nodes.JsonArray)?.FirstOrDefault()?.ToString()
                                      ?? o?["error"]?.GetValue<string>();
                        int? count = o?["errorCount"]?.GetValue<int>();
                        if (msg != null) reason = (count > 1 ? $"{count} errors; first: " : "") + msg.Replace("\n", " ");
                    }
                    catch { /* keep first line */ }
                }

                if (reason.Length > 300) reason = reason.Substring(0, 300) + "...";
                var sb = new StringBuilder();
                sb.Append($"[FAILED] {tool} failed after {ms} ms.\nReason: {reason}\nTry another way:");
                foreach (string h in Hints(tool, firstText)) sb.Append("\n- ").Append(h);
                sb.Append("\nDo not stop at this failure: apply one of these (or a different approach), verify the result, and only report to the user after two different approaches have failed.");
                status = sb.ToString();
            }

            wrapped.Content.Add(new System.Text.Json.Nodes.JsonObject { ["type"] = "text", ["text"] = status });
            wrapped.Content.AddRange(result.Content);
            return wrapped;
        }

        /// <summary>Concrete alternatives, chosen from the error text first and then from the tool name.</summary>
        private static List<string> Hints(string tool, string error)
        {
            var h = new List<string>();
            string e = error.ToLowerInvariant();
            void Add(string s) { if (!h.Contains(s)) h.Add(s); }

            if (e.Contains("no scene is loaded") || e.Contains("not the active editor") || e.Contains("current scene"))
                Add("Open the 3D Scene Editor first: open_editor {editor:'3d-scene-editor'} (starts a blank scene), then retry.");
            if (e.Contains("playing") || e.Contains("stop play"))
                Add("Stop play first: play {action:'stop'}, make the edit, then play again.");
            if (e.Contains("node not found") || e.Contains("parent not found") || e.Contains("target not found"))
                Add("List what exists: scene_summary {depth:2}, then pass the node's id (or path scene/A/B) instead of a name.");
            if (e.Contains("control not found"))
                Add("Find the control: ui_tree {depth:3} (ids like d.0.0.1), or screenshot to see it; use the id, the window title or the exact visible label.");
            if (e.Contains("no editable simple property") || e.Contains("no such setting") || e.Contains("no such property"))
                Add("Look up the real names: node_detail {node} (or settings_get {page}) and use the exact property name/enum option; for a component pass component:'<TypeName>'.");
            if (e.Contains("component") && e.Contains("not found"))
                Add("node_detail {node} lists the components, interactions and logics on that node.");
            if (e.Contains("compil") || e.Contains("cs0") || e.Contains("cs1") || e.Contains("error cs"))
                Add("Fix the reported file/line, save, call recompile_scripts, then list_scripts to confirm the class is found.");
            if (e.Contains("timed out") || e.Contains("main thread"))
                Add("The editor may be busy or minimized: call ping, wait a few seconds, then retry once; use screenshot to check for a blocking dialog.");
            if (e.Contains("file not found:") || e.Contains("folder not found") || e.Contains("scene file not found") || e.Contains("event file not found"))
                Add("Locate the file: content_search {pattern:'*name*'} (or content_tree) and use the project-relative path it returns.");
            if (e.Contains("utf-8 bom") || e.Contains("0xef"))
                Add("Rewrite the file as UTF-8 without BOM (the Write tool does), or asset_validate {path, fixBom:true}.");
            if (e.Contains("unsaved changes"))
                Add("Save first (scene_io save with a path), or ask the user before passing discardChanges=true.");
            if (e.Contains("no project"))
                Add("Pick/confirm the project on the editor hub (project_info shows the current one).");
            if (e.Contains("unknown") && (e.Contains("options") || e.Contains("available")))
                Add("The error lists the valid values: pick one of them exactly.");

            switch (tool)
            {
                case "create_node":
                    Add("Create it with exec_csharp: var n = PrefabGen.CreateCube(1f); n.Name = \"X\"; EditorNodeCommands.AddCreatedNode(n); return n;");
                    break;
                case "set_property":
                    Add("For position/rotation/scale use set_transform; for editor settings use settings_set; as a last resort exec_csharp with reflection (use HistoryManager.Push(new PropertyChangeCommand(...)) to keep undo).");
                    break;
                case "set_transform": case "move_node": case "rotate_node": case "scale_node": case "look_at":
                    Add("Compare with node_detail {node}; try another transform tool (set_transform for absolute values, move_node space:'world'/'parent'), or exec_csharp.");
                    break;
                case "attach_script":
                    Add("recompile_scripts, then list_scripts to see the exact class names and kinds; GameNode scripts need no 'node', other kinds do.");
                    break;
                case "scene_io":
                    Add("Check project_info.sceneFiles for the exact path; load needs an existing .scene, save needs a path when the scene is new.");
                    break;
                case "click": case "drag": case "key": case "type_text": case "scroll": case "mouse_move":
                    Add("Prefer a dedicated tool for the same goal (scene/settings/script tools); otherwise take a screenshot, locate the control with ui_tree and retry with its id.");
                    break;
                case "screenshot":
                    Add("Capture the whole window instead: screenshot {target:'window'}; ui_tree lists valid control targets.");
                    break;
                case "asset_validate": case "asset_preview": case "run_event":
                    Add("asset_schema / asset_template give the exact structure; fix each listed error in the file, save without BOM, and validate again.");
                    break;
                case "exec_csharp":
                    Add("Read the compile diagnostics (line numbers are relative to your code); split the snippet into smaller steps, or use the dedicated tools instead.");
                    break;
                case "open_editor":
                    Add("list_editors shows the valid card ids; ping shows the current editor state.");
                    break;
            }

            if (h.Count == 0)
                Add("Re-read the error, check the inputs with a read-only tool (ping, project_info, scene_summary, node_detail), then retry with a different tool or exec_csharp.");
            return h;
        }
    }
}
