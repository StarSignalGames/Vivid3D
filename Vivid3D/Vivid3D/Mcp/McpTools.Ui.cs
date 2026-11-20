using System.Text.Json.Nodes;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.UI;
using Vivid3D.Vulkan;

namespace VirtualEditor.Mcp
{
    /// <summary>UI inspection tools: ui_tree and screenshot.</summary>
    public static partial class McpTools
    {
        private const int UiTreeNodeBudget = 1500;

        private static void RegisterUi(McpServer server)
        {
            server.Register(new McpTool
            {
                Name = "ui_tree",
                Description = "Editor UI control tree as JSON: id, type, name, text, absolute bounds, visibility. Much cheaper than a screenshot for finding things. " +
                              "Ids (r0.2.1 = root 0 > child 2 > child 1; o1 = overlay 1) can be passed to 'screenshot' as target. Overlays hold menus, dialogs and floating windows.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "root": { "type": "string", "description": "Control id, name, type name or window title to start from. Omit for the whole UI." },
                    "depth": { "type": "integer", "description": "Levels to include (default 4, max 12)." },
                    "includeHidden": { "type": "boolean", "description": "Include invisible controls (default false)." }
                  }
                }
                """),
                Handler = a =>
                {
                    GameUI? ui = GameManager.CurrentUI;
                    if (ui == null) return McpToolResult.Error("No active UI.");

                    int depth = Math.Clamp(a["depth"]?.GetValue<int>() ?? 4, 0, 12);
                    bool hidden = a["includeHidden"]?.GetValue<bool>() ?? false;
                    string? rootSpec = a["root"]?.GetValue<string>();
                    int budget = UiTreeNodeBudget;

                    if (!string.IsNullOrWhiteSpace(rootSpec))
                    {
                        (UIControl? c, string id) = FindControl(ui, rootSpec);
                        if (c == null) return McpToolResult.Error($"Control not found: {rootSpec}");
                        return McpToolResult.Json(ControlJson(c, id, depth, hidden, ref budget));
                    }

                    var roots = new JsonArray();
                    for (int i = 0; i < ui.Roots.Count; i++)
                    {
                        if (!hidden && !ui.Roots[i].IsVisible) continue;
                        roots.Add(ControlJson(ui.Roots[i], $"r{i}", depth, hidden, ref budget));
                    }

                    var overlays = new JsonArray();
                    for (int i = 0; i < ui.Overlays.Count; i++)
                    {
                        if (!hidden && !ui.Overlays[i].IsVisible) continue;
                        overlays.Add(ControlJson(ui.Overlays[i], $"o{i}", depth, hidden, ref budget));
                    }

                    var o = new JsonObject
                    {
                        ["roots"] = roots,
                        ["overlays"] = overlays
                    };
                    foreach (var (prefix, label, ctl) in ExtraRoots(ui))
                    {
                        if (!hidden && !ctl.IsVisible) continue;
                        o[label] = ControlJson(ctl, prefix, depth, hidden, ref budget);
                    }
                    if (budget <= 0) o["truncated"] = true;
                    return McpToolResult.Json(o);
                }
            });

            server.Register(new McpTool
            {
                Name = "screenshot",
                Description = "Capture a PNG of the editor. target = 'window' (whole editor UI, default) or a control id/name/type/window title from ui_tree " +
                              "(e.g. 'Scene View', 'Properties'). Control captures render that control alone at its own size.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "target": { "type": "string", "description": "'window' (default) or a control id/name/type/title." },
                    "maxWidth": { "type": "integer", "description": "Downscale so the image is at most this wide (default 1600, min 64)." }
                  }
                }
                """),
                Handler = a =>
                {
                    GameUI? ui = GameManager.CurrentUI;
                    if (ui == null) return McpToolResult.Error("No active UI.");

                    if (!EnsureCaptureRt(ui))
                        return McpToolResult.Error("No GPU context available for capture (VulkanEngine.Context is null).");

                    string target = a["target"]?.GetValue<string>() ?? "window";
                    int maxWidth = Math.Clamp(a["maxWidth"]?.GetValue<int>() ?? 1600, 64, 8192);

                    byte[] bgra;
                    int w, h;
                    string label;

                    if (target.Equals("window", StringComparison.OrdinalIgnoreCase))
                    {
                        var host = ui.Host;
                        var size = host == null ? new Vector2(1600, 900) : new Vector2(host.ClientSize.X, host.ClientSize.Y);
                        if (size.X < 8 || size.Y < 8) size = new Vector2(1600, 900);
                        McpActivityOverlay.SuppressDraw = true; // keep Claude's own activity box out of its screenshots
                        try
                        {
                            if (!DocsUiCapture.TryCaptureGameUi(ui, size, out bgra, out w, out h))
                                return McpToolResult.Error("Window capture failed (see console).");
                        }
                        finally
                        {
                            McpActivityOverlay.SuppressDraw = false;
                        }

                        label = "window";
                    }
                    else
                    {
                        (UIControl? c, string id) = FindControl(ui, target);
                        if (c == null) return McpToolResult.Error($"Control not found: {target}");
                        if (!DocsUiCapture.TryCaptureControl(c, out bgra, out w, out h))
                            return McpToolResult.Error($"Capture of '{target}' failed (see console).");
                        label = $"{c.GetType().Name} {id}";
                    }

                    if (w > maxWidth)
                        (bgra, w, h) = Downscale(bgra, w, h, maxWidth);

                    byte[] png = PngWriter.Encode(bgra, w, h, bgra: true);
                    return McpToolResult.Image(png, $"{label} {w}x{h}");
                }
            });
        }

        // ------------------------------------------------------------------ helpers

        private static VulkanRTManager? _captureRt;

        /// <summary>
        /// DocsUiCapture needs <see cref="VulkanRTManager.Current"/> for readback. The hub has no SceneView
        /// (which normally provides one), so create a minimal RT on demand, same as the docs-capture path does.
        /// </summary>
        private static bool EnsureCaptureRt(GameUI ui)
        {
            if (VulkanRTManager.Current != null) return true;
            var ctx = VulkanEngine.Context;
            if (ctx == null) return false;

            if (_captureRt == null)
            {
                int w = Math.Max(8, ui.Host?.FramebufferSize.X ?? 1280);
                int h = Math.Max(8, ui.Host?.FramebufferSize.Y ?? 720);
                _captureRt = new VulkanRTManager(ctx, w, h);
            }

            VulkanRTManager.Current = _captureRt;
            return true;
        }

        private static JsonObject ControlJson(UIControl c, string id, int depth, bool includeHidden, ref int budget)
        {
            budget--;
            Vector2 pos = c.GetAbsolutePosition();
            Vector2 size = c.Size;
            string text = c.Text ?? "";
            if (text.Length > 80) text = text.Substring(0, 80) + "...";

            var o = new JsonObject
            {
                ["id"] = id,
                ["type"] = c.GetType().Name,
                ["name"] = c.Name,
                ["x"] = (int)pos.X,
                ["y"] = (int)pos.Y,
                ["w"] = (int)size.X,
                ["h"] = (int)size.Y,
                ["visible"] = c.IsVisible,
                ["enabled"] = c.IsEnabled
            };
            if (text.Length > 0) o["text"] = text;
            if (c is IWindow win && !string.IsNullOrEmpty(win.Title)) o["title"] = win.Title;

            int count = c.Children.Count;
            if (count == 0) return o;

            if (depth <= 0 || budget <= 0)
            {
                o["childCount"] = count;
                return o;
            }

            var kids = new JsonArray();
            for (int i = 0; i < count; i++)
            {
                if (budget <= 0) break;
                UIControl child = c.Children[i];
                if (!includeHidden && !child.IsVisible) continue;
                kids.Add(ControlJson(child, $"{id}.{i}", depth - 1, includeHidden, ref budget));
            }

            o["children"] = kids;
            return o;
        }

        /// <summary>Resolves an id (r0.2.1 / o1.0), or searches by name, type name, then window title.</summary>
        private static (UIControl? Control, string Id) FindControl(GameUI ui, string spec)
        {
            spec = spec.Trim();

            var extras = ExtraRoots(ui);
            foreach (var (prefix, _, root) in extras)
            {
                if (spec != prefix && !spec.StartsWith(prefix + ".", StringComparison.Ordinal)) continue;
                UIControl cur = root;
                if (spec.Length > prefix.Length + 1)
                {
                    foreach (string part in spec.Substring(prefix.Length + 1).Split('.'))
                    {
                        if (!int.TryParse(part, out int idx) || idx < 0 || idx >= cur.Children.Count)
                            return (null, spec);
                        cur = cur.Children[idx];
                    }
                }

                return (cur, spec);
            }

            if (spec.Length >= 2 && (spec[0] == 'r' || spec[0] == 'o') && char.IsDigit(spec[1]))
            {
                string[] parts = spec.Substring(1).Split('.');
                bool ok = int.TryParse(parts[0], out int top);
                List<UIControl> list = spec[0] == 'r' ? ui.Roots : ui.Overlays;
                if (ok && top >= 0 && top < list.Count)
                {
                    UIControl cur = list[top];
                    for (int i = 1; i < parts.Length; i++)
                    {
                        if (!int.TryParse(parts[i], out int idx) || idx < 0 || idx >= cur.Children.Count)
                            return (null, spec);
                        cur = cur.Children[idx];
                    }

                    return (cur, spec);
                }
            }

            for (int pass = 0; pass < 5; pass++)
            {
                for (int i = 0; i < ui.Overlays.Count; i++)
                {
                    var hit = Search(ui.Overlays[i], $"o{i}", spec, pass);
                    if (hit.Control != null) return hit;
                }

                for (int i = 0; i < ui.Roots.Count; i++)
                {
                    var hit = Search(ui.Roots[i], $"r{i}", spec, pass);
                    if (hit.Control != null) return hit;
                }

                foreach (var (prefix, _, root) in extras)
                {
                    var hit = Search(root, prefix, spec, pass);
                    if (hit.Control != null) return hit;
                }
            }

            return (null, spec);
        }

        /// <summary>
        /// Editor chrome that GameUI holds outside Roots/Overlays: dock (id prefix 'd'), main menu ('m'), toolbar ('t'),
        /// status bar ('b'), shell title bar ('s'). Only included when not already reachable through Roots/Overlays.
        /// </summary>
        private static List<(string Prefix, string Label, UIControl Control)> ExtraRoots(GameUI ui)
        {
            var list = new List<(string, string, UIControl)>();
            void Add(string prefix, string label, UIControl? c)
            {
                if (c != null && !ui.Roots.Contains(c) && !ui.Overlays.Contains(c))
                    list.Add((prefix, label, c));
            }

            Add("d", "dock", ui.Dock);
            Add("m", "mainMenu", ui.MainMenu);
            Add("t", "toolBar", ui.ToolBar);
            Add("b", "statusBar", ui.StatusBar);
            Add("s", "titleBar", ui.ShellTitleBar);
            return list;
        }

        private static (UIControl? Control, string Id) Search(UIControl c, string id, string spec, int pass)
        {
            // Passes 3-4 match visible label text (buttons, menu items); never descend into hidden subtrees there.
            if (pass >= 3 && !c.IsVisible) return (null, id);

            bool match = pass switch
            {
                0 => string.Equals(c.Name, spec, StringComparison.OrdinalIgnoreCase),
                1 => string.Equals(c.GetType().Name, spec, StringComparison.OrdinalIgnoreCase),
                2 => c is IWindow w && !string.IsNullOrEmpty(w.Title)
                     && w.Title.IndexOf(spec, StringComparison.OrdinalIgnoreCase) >= 0,
                3 => string.Equals((c.Text ?? "").Trim(), spec, StringComparison.OrdinalIgnoreCase),
                _ => !string.IsNullOrEmpty(c.Text) && c.Text.IndexOf(spec, StringComparison.OrdinalIgnoreCase) >= 0
            };
            if (match) return (c, id);

            for (int i = 0; i < c.Children.Count; i++)
            {
                var hit = Search(c.Children[i], $"{id}.{i}", spec, pass);
                if (hit.Control != null) return hit;
            }

            return (null, id);
        }

        /// <summary>Box-filter downscale of tightly packed BGRA8 to the given width (aspect preserved).</summary>
        private static (byte[] Pixels, int W, int H) Downscale(byte[] src, int w, int h, int newW)
        {
            int newH = Math.Max(1, (int)Math.Round(h * (newW / (double)w)));
            var dst = new byte[newW * newH * 4];
            for (int y = 0; y < newH; y++)
            {
                int y0 = (int)((long)y * h / newH);
                int y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * h / newH));
                for (int x = 0; x < newW; x++)
                {
                    int x0 = (int)((long)x * w / newW);
                    int x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * w / newW));
                    int b = 0, g = 0, r = 0, al = 0, n = 0;
                    for (int sy = y0; sy < y1 && sy < h; sy++)
                    {
                        int row = sy * w * 4;
                        for (int sx = x0; sx < x1 && sx < w; sx++)
                        {
                            int i = row + sx * 4;
                            b += src[i]; g += src[i + 1]; r += src[i + 2]; al += src[i + 3];
                            n++;
                        }
                    }

                    int o = (y * newW + x) * 4;
                    if (n == 0) n = 1;
                    dst[o] = (byte)(b / n);
                    dst[o + 1] = (byte)(g / n);
                    dst[o + 2] = (byte)(r / n);
                    dst[o + 3] = (byte)(al / n);
                }
            }

            return (dst, newW, newH);
        }
    }
}
