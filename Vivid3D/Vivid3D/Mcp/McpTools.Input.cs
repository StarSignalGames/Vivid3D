using System.Text.Json.Nodes;
using OpenTK.Mathematics;
using Keys = OpenTK.Windowing.GraphicsLibraryFramework.Keys;
using Vivid3D.Core;
using Vivid3D.UI;

namespace VirtualEditor.Mcp
{
    /// <summary>Synthetic mouse/keyboard tools: click, mouse_move, drag, scroll, key, type_text. Coordinates are editor-window client pixels (same as ui_tree/screenshot).</summary>
    public static partial class McpTools
    {
        private const string PointProps = """
            "x": { "type": "number", "description": "Client X pixel." },
            "y": { "type": "number", "description": "Client Y pixel." },
            "control": { "type": "string", "description": "Instead of x/y: a ui_tree id, name, type or window title; uses the control's center." },
            "screenshot": { "type": "boolean", "description": "Return a window screenshot after the input has been processed." }
            """;

        /// <summary>Center of a control (from ui_tree id/name/type/title) in client pixels, or explicit x/y. Runs on the main thread.</summary>
        private static bool ResolvePoint(JsonObject a, string xKey, string yKey, string controlKey, out Vector2 p, out string error)
        {
            p = default;
            error = "";
            string? ctl = a[controlKey]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(ctl))
            {
                var found = McpServer.RunOnMainAsync(() =>
                {
                    GameUI? ui = GameManager.CurrentUI;
                    if (ui == null) return (Vector2?)null;
                    (UIControl? c, _) = FindControl(ui, ctl);
                    if (c == null) return null;
                    Vector2 pos = c.GetAbsolutePosition();
                    return pos + c.Size * 0.5f;
                }).GetAwaiter().GetResult();
                if (found == null)
                {
                    error = $"Control not found: {ctl}";
                    return false;
                }

                p = found.Value;
                return true;
            }

            if (a[xKey] == null || a[yKey] == null)
            {
                error = $"Provide '{controlKey}' or both '{xKey}' and '{yKey}'.";
                return false;
            }

            p = new Vector2(a[xKey]!.GetValue<float>(), a[yKey]!.GetValue<float>());
            return true;
        }

        /// <summary>Runs the steps, waits for them to be consumed by the frame loop, and optionally appends a window screenshot.</summary>
        private static McpToolResult RunInput(List<McpInput.Step> steps, JsonObject a, JsonObject info)
        {
            bool shot = a["screenshot"]?.GetValue<bool>() ?? false;
            if (shot) steps.AddRange(McpInput.Settle(3));

            Task task = McpInput.Run(steps);
            int timeoutMs = 10_000 + steps.Count * 250;
            if (!task.Wait(timeoutMs))
                return McpToolResult.Error("Input was not processed in time (is the editor window minimized or blocked?).");

            info["frames"] = steps.Count;
            var result = McpToolResult.Json(info);
            if (shot && McpServer.Current?.GetTool("screenshot") is { } tool)
            {
                McpToolResult img = McpServer.RunOnMainAsync(() => tool.Handler(new JsonObject { ["target"] = "window", ["maxWidth"] = 1400 })).GetAwaiter().GetResult();
                foreach (JsonObject c in img.Content) result.Content.Add((JsonObject)c.DeepClone());
            }

            return result;
        }

        private static int ButtonIndex(JsonObject a) => (a["button"]?.GetValue<string>() ?? "left").ToLowerInvariant() switch
        {
            "right" => 1,
            "middle" => 2,
            _ => 0
        };

        private static void RegisterInput(McpServer server)
        {
            server.Register(new McpTool
            {
                Name = "click",
                Description = "Click (or double-click) at client pixel x,y or on a control (center). button: left (default), right, middle. Overrides the real mouse for a few frames. " +
                              "Find targets with ui_tree; verify with screenshot:true. Note: clicks act on the live UI exactly like a user's, including destructive buttons.",
                MainThread = false,
                InputSchema = Schema("{ \"type\": \"object\", \"properties\": { " + PointProps + """
                    , "button": { "type": "string", "enum": ["left", "right", "middle"] },
                    "doubleClick": { "type": "boolean" } } }
                    """),
                Handler = a =>
                {
                    if (!ResolvePoint(a, "x", "y", "control", out Vector2 p, out string err)) return McpToolResult.Error(err);
                    var steps = McpInput.Click(p.X, p.Y, ButtonIndex(a), a["doubleClick"]?.GetValue<bool>() ?? false);
                    return RunInput(steps, a, new JsonObject { ["clickedAt"] = ToJson(p) });
                }
            });

            server.Register(new McpTool
            {
                Name = "mouse_move",
                Description = "Move the (synthetic) mouse to x,y or a control's center, e.g. to trigger hover tooltips/menus.",
                MainThread = false,
                InputSchema = Schema("{ \"type\": \"object\", \"properties\": { " + PointProps + " } }"),
                Handler = a =>
                {
                    if (!ResolvePoint(a, "x", "y", "control", out Vector2 p, out string err)) return McpToolResult.Error(err);
                    return RunInput(McpInput.Move(p.X, p.Y), a, new JsonObject { ["movedTo"] = ToJson(p) });
                }
            });

            server.Register(new McpTool
            {
                Name = "drag",
                Description = "Press a mouse button at the start point, move to the end point in steps, then release. Start/end are x/y pairs or controls (fromControl/toControl). " +
                              "Use for sliders, window/dock dragging, drag-and-drop, and gizmo/viewport manipulation.",
                MainThread = false,
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "fromX": { "type": "number" }, "fromY": { "type": "number" }, "fromControl": { "type": "string" },
                    "toX": { "type": "number" }, "toY": { "type": "number" }, "toControl": { "type": "string" },
                    "button": { "type": "string", "enum": ["left", "right", "middle"] },
                    "steps": { "type": "integer", "description": "Intermediate mouse moves (default 12)." },
                    "screenshot": { "type": "boolean" }
                  }
                }
                """),
                Handler = a =>
                {
                    if (!ResolvePoint(a, "fromX", "fromY", "fromControl", out Vector2 from, out string e1)) return McpToolResult.Error(e1);
                    if (!ResolvePoint(a, "toX", "toY", "toControl", out Vector2 to, out string e2)) return McpToolResult.Error(e2);
                    var steps = McpInput.Drag(from.X, from.Y, to.X, to.Y, ButtonIndex(a), a["steps"]?.GetValue<int>() ?? 12);
                    return RunInput(steps, a, new JsonObject { ["from"] = ToJson(from), ["to"] = ToJson(to) });
                }
            });

            server.Register(new McpTool
            {
                Name = "scroll",
                Description = "Mouse wheel at x,y or over a control. delta in notches: positive scrolls up/away (zoom in on viewports), negative down.",
                MainThread = false,
                InputSchema = Schema("{ \"type\": \"object\", \"properties\": { " + PointProps + """
                    , "delta": { "type": "number" } }, "required": ["delta"] }
                    """),
                Handler = a =>
                {
                    if (!ResolvePoint(a, "x", "y", "control", out Vector2 p, out string err)) return McpToolResult.Error(err);
                    float delta = a["delta"]?.GetValue<float>() ?? 0f;
                    return RunInput(McpInput.Scroll(p.X, p.Y, delta), a, new JsonObject { ["scrolledAt"] = ToJson(p), ["delta"] = delta });
                }
            });

            server.Register(new McpTool
            {
                Name = "key",
                Description = "Press and release a key with optional modifiers, e.g. key='S' modifiers=['ctrl'] (save), key='Delete', key='Escape', key='F5'. " +
                              "Names follow OpenTK Keys (letters 'A'-'Z', digits '0'-'9', 'Enter', 'Tab', 'Space', 'Left', 'F1'...); aliases ctrl/shift/alt/esc/del. Goes to whatever has focus, like a real keypress.",
                MainThread = false,
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "key": { "type": "string" },
                    "modifiers": { "type": "array", "items": { "type": "string", "enum": ["ctrl", "shift", "alt"] } },
                    "holdFrames": { "type": "integer", "description": "Frames to hold (default 2)." },
                    "screenshot": { "type": "boolean" }
                  },
                  "required": ["key"]
                }
                """),
                Handler = a =>
                {
                    string name = a["key"]?.GetValue<string>() ?? "";
                    if (!McpInput.TryParseKey(name, out Keys key)) return McpToolResult.Error($"Unknown key '{name}'.");
                    var mods = new List<Keys>();
                    foreach (JsonNode? m in (a["modifiers"] as JsonArray) ?? new JsonArray())
                    {
                        string mn = m?.GetValue<string>() ?? "";
                        if (!McpInput.TryParseKey(mn, out Keys mk)) return McpToolResult.Error($"Unknown modifier '{mn}'.");
                        mods.Add(mk);
                    }

                    var steps = McpInput.Key(key, mods.ToArray(), a["holdFrames"]?.GetValue<int>() ?? 2);
                    return RunInput(steps, a, new JsonObject { ["key"] = key.ToString(), ["modifiers"] = new JsonArray(mods.Select(x => (JsonNode)x.ToString()).ToArray()) });
                }
            });

            server.Register(new McpTool
            {
                Name = "type_text",
                Description = "Type text into the focused text field (focus it first with click). Sends characters like keyboard text input; use 'key' for Enter/Backspace/Tab.",
                MainThread = false,
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "text": { "type": "string" },
                    "screenshot": { "type": "boolean" }
                  },
                  "required": ["text"]
                }
                """),
                Handler = a =>
                {
                    string text = a["text"]?.GetValue<string>() ?? "";
                    if (text.Length == 0) return McpToolResult.Error("Missing 'text'.");
                    return RunInput(McpInput.Type(text), a, new JsonObject { ["typed"] = text.Length });
                }
            });
        }
    }
}
