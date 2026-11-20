using System.ComponentModel;
using System.Reflection;
using System.Text.Json.Nodes;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.UI;
using Vivid3D.World;
using VirtualEditor.UI;

namespace VirtualEditor.Mcp
{
    /// <summary>
    /// Full access to Tools → Settings. The settings window is a Properties editor bound to a handful of objects (Render, Flux LOD, Global, Engine, Editor,
    /// Project, Scene, GUI sheets and each post-process effect); these tools reflect over exactly the same objects with the same visibility rules.
    /// </summary>
    public static partial class McpTools
    {
        private static RenderSettingsSheet? _renderSheet;
        private static MeshletsSettingsSheet? _meshletSheet;
        private static GlobalSettingsSheet? _globalSheet;

        private static readonly (string Id, string Title)[] SettingsPages =
        {
            ("render", "Render (incl. Viewport: Show Floor Grid)"), ("flux_lod", "Flux LOD"), ("global", "Global (Display HDR)"),
            ("engine", "Engine"), ("editor", "Editor"), ("project", "Project"), ("scene", "Scene"), ("gui", "GUI")
        };

        private static string NormPage(string page) => page.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');

        /// <summary>Resolves a settings page id (or 'postprocess/&lt;effect name&gt;') to the object the Settings window would bind.</summary>
        private static (object? Target, string? Error) SettingsTarget(string page)
        {
            string p = NormPage(page);
            if (p.StartsWith("postprocess/", StringComparison.Ordinal) || p.StartsWith("post_process/", StringComparison.Ordinal))
            {
                string name = page.Substring(page.IndexOf('/') + 1).Trim();
                PostProcess? fx = ISettingsWindow.EnumerateEffects().FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
                if (fx == null)
                {
                    string have = string.Join(", ", ISettingsWindow.EnumerateEffects().Select(e => e.Name));
                    return (null, $"Post process '{name}' not found. Available: {(have.Length == 0 ? "(none on this view)" : have)}");
                }

                return (fx, null);
            }

            switch (p)
            {
                case "render": return (_renderSheet ??= new RenderSettingsSheet(), null);
                case "flux_lod": case "fluxlod": case "meshlets": return (_meshletSheet ??= new MeshletsSettingsSheet(), null);
                case "global": return (_globalSheet ??= new GlobalSettingsSheet(), null);
                case "engine": return (ISettingsWindow.PrepareEngine(), null);
                case "editor": return (ISettingsWindow.PrepareEditor(), null);
                case "project": return (ISettingsWindow.PrepareProject(), null);
                case "scene":
                    return EditorGlobals.CurrentGraph is { } g ? (g, null) : (null, "No scene is loaded (open the 3D Scene Editor first).");
                case "gui":
                {
                    if (EditorGlobals.CurrentGraph is not { } graph) return (null, "No scene is loaded (open the 3D Scene Editor first).");
                    var sheet = new GuiSettingsSheet();
                    sheet.Bind(graph);
                    return (sheet, null);
                }
                default:
                    return (null, $"Unknown settings page '{page}'. Pages: {string.Join(", ", SettingsPages.Select(s => s.Id))}, postprocess/<effect name>.");
            }
        }

        /// <summary>Properties the Properties editor would show for a settings object (JSON-representable ones listed separately from unsupported types).</summary>
        private static (List<PropertyInfo> Simple, List<PropertyInfo> Unsupported) SettingsProps(object target)
        {
            var all = target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .GroupBy(p => p.Name).Select(g => g.First())
                .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
                .ToList();

            bool anyShow = all.Any(p => Attribute.IsDefined(p, typeof(ShowInEditorAttribute)));
            var simple = new List<PropertyInfo>();
            var unsupported = new List<PropertyInfo>();
            foreach (PropertyInfo p in all)
            {
                var browsable = p.GetCustomAttribute<BrowsableAttribute>();
                if (browsable != null && !browsable.Browsable) continue;
                if (Attribute.IsDefined(p, typeof(HideInEditorAttribute))) continue;
                if (target is IDynamicProperties dp && !dp.IsPropertyVisible(p.Name)) continue;
                // The Settings window toggles post-process effects with a checkbox next to the name (PostProcess.Enabled), so it is a setting too.
                bool effectToggle = target is PostProcess && p.Name == "Enabled";
                if (anyShow && !effectToggle && !Attribute.IsDefined(p, typeof(ShowInEditorAttribute)) && !Attribute.IsDefined(p, typeof(UserPropertyAttribute))) continue;
                if (p.SetMethod?.IsPublic != true) continue; // read-only (e.g. Revision) is not a setting

                if (IsSimple(p.PropertyType)) simple.Add(p);
                else unsupported.Add(p);
            }

            return (simple, unsupported);
        }

        private static string CategoryOf(PropertyInfo p) =>
            p.GetCustomAttribute<CategoryAttribute>()?.Category is { Length: > 0 } c ? c : "General";

        private static string DisplayOf(PropertyInfo p) =>
            p.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName is { Length: > 0 } d ? d : p.Name;

        private static JsonObject SettingJson(object target, PropertyInfo p)
        {
            Type t = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            var o = new JsonObject
            {
                ["name"] = p.Name,
                ["displayName"] = DisplayOf(p),
                ["category"] = CategoryOf(p),
                ["type"] = t.IsEnum ? "enum" : t.Name
            };
            string? desc = p.GetCustomAttribute<DescriptionAttribute>()?.Description;
            if (!string.IsNullOrEmpty(desc)) o["description"] = desc;
            try { o["value"] = ToJson(p.GetValue(target)); } catch (Exception ex) { o["value"] = $"<error: {ex.GetType().Name}>"; }
            if (t.IsEnum) o["options"] = new JsonArray(Enum.GetNames(t).Select(n => (JsonNode)n).ToArray());
            var range = p.GetCustomAttribute<RangeAttribute>();
            if (range != null) { o["min"] = range.Min; o["max"] = range.Max; }
            return o;
        }

        private static void PersistSettings(string page, object target)
        {
            switch (NormPage(page))
            {
                case "engine": EngineSettings.Save(); break;
                case "editor": EditorSettings.Save(); break;
                case "project": ProjectSettings.Save(); break;
                case "scene": case "gui":
                    if (EditorGlobals.CurrentGraph != null) EditorGlobals.CurrentGraph.IsDirty = true;
                    GameRenderer.InvalidateAllCaches();
                    break;
                case "global": case "flux_lod": case "fluxlod": case "meshlets":
                    EditorGlobals.SaveEditorConfig();
                    break;
                default:
                    if (target is PostProcess) GameRenderer.InvalidateAllCaches();
                    break;
            }
        }

        private static void RegisterSettings(McpServer server)
        {
            server.Register(new McpTool
            {
                Name = "settings_pages",
                Description = "List every page of Tools → Settings with its categories and property counts: render (incl. the Viewport category: Show Floor Grid), flux_lod, global (Display HDR), engine, editor, project, scene, gui, " +
                              "and one 'postprocess/<name>' page per post-process effect (with enabled state and presets). Start here, then use settings_get/settings_set.",
                Handler = _ =>
                {
                    var pages = new JsonArray();
                    foreach (var (id, title) in SettingsPages)
                    {
                        var (target, err) = SettingsTarget(id);
                        var o = new JsonObject { ["page"] = id, ["title"] = title };
                        if (target == null) { o["available"] = false; o["reason"] = err; pages.Add(o); continue; }

                        var (simple, unsupported) = SettingsProps(target);
                        var cats = new JsonObject();
                        foreach (var grp in simple.GroupBy(CategoryOf)) cats[grp.Key] = grp.Count();
                        o["available"] = true;
                        o["propertyCount"] = simple.Count;
                        o["categories"] = cats;
                        if (unsupported.Count > 0) o["unsupportedCount"] = unsupported.Count;
                        pages.Add(o);
                    }

                    var effects = new JsonArray();
                    foreach (PostProcess fx in ISettingsWindow.EnumerateEffects())
                    {
                        var (simple, _) = SettingsProps(fx);
                        effects.Add(new JsonObject
                        {
                            ["page"] = $"postprocess/{fx.Name}",
                            ["enabled"] = fx.Enabled,
                            ["propertyCount"] = simple.Count,
                            ["presets"] = new JsonArray(fx.Presets.Select(pr => (JsonNode)pr.Name).ToArray())
                        });
                    }

                    return McpToolResult.Json(new JsonObject { ["pages"] = pages, ["postProcesses"] = effects });
                }
            });

            server.Register(new McpTool
            {
                Name = "settings_get",
                Description = "Read settings from a Tools → Settings page, with category, description, type, enum options, min/max and current value for each. " +
                              "Filter by category and/or name text (matches property name or display name). Types the JSON API cannot represent are listed under 'unsupported'.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "page": { "type": "string", "description": "render | flux_lod | global | engine | editor | project | scene | gui | postprocess/<effect name>" },
                    "category": { "type": "string", "description": "Only this category (case-insensitive)." },
                    "filter": { "type": "string", "description": "Only properties whose name/displayName contains this text." },
                    "limit": { "type": "integer", "description": "Max properties (default 120, max 500)." }
                  },
                  "required": ["page"]
                }
                """),
                Handler = a =>
                {
                    string page = a["page"]?.GetValue<string>() ?? "";
                    var (target, err) = SettingsTarget(page);
                    if (target == null) return McpToolResult.Error(err!);

                    string? cat = a["category"]?.GetValue<string>();
                    string? filter = a["filter"]?.GetValue<string>();
                    int limit = Math.Clamp(a["limit"]?.GetValue<int>() ?? 120, 1, 500);

                    var (simple, unsupported) = SettingsProps(target);
                    IEnumerable<PropertyInfo> q = simple;
                    if (!string.IsNullOrWhiteSpace(cat)) q = q.Where(p => string.Equals(CategoryOf(p), cat, StringComparison.OrdinalIgnoreCase));
                    if (!string.IsNullOrWhiteSpace(filter))
                        q = q.Where(p => p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || DisplayOf(p).Contains(filter, StringComparison.OrdinalIgnoreCase));
                    var matched = q.ToList();

                    var arr = new JsonArray();
                    foreach (PropertyInfo p in matched.Take(limit)) arr.Add(SettingJson(target, p));

                    var o = new JsonObject { ["page"] = page, ["settingsType"] = target.GetType().Name, ["matched"] = matched.Count, ["settings"] = arr };
                    if (target is PostProcess fx) o["presets"] = new JsonArray(fx.Presets.Select(pr => (JsonNode)pr.Name).ToArray());
                    if (matched.Count > limit) o["truncated"] = matched.Count - limit;
                    if (unsupported.Count > 0)
                        o["unsupported"] = new JsonArray(unsupported.Select(u => (JsonNode)$"{u.Name} ({u.PropertyType.Name})").ToArray());
                    return McpToolResult.Json(o);
                }
            });

            server.Register(new McpTool
            {
                Name = "settings_set",
                Description = "Change one or more settings on a Tools → Settings page. Pass 'values' as an object {propertyNameOrDisplayName: value}. " +
                              "Values: number, bool, string, enum name, or arrays for vectors/colors (see settings_get for types/options/ranges). Works like editing in the Settings window: effects apply immediately; engine/editor/project/global settings are saved. " +
                              "Settings are not on the undo stack: the response lists old and new values so you can revert. Per-item errors do not stop the other changes.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "page": { "type": "string", "description": "render | flux_lod | global | engine | editor | project | scene | gui | postprocess/<effect name>" },
                    "values": { "type": "object", "description": "Map of setting name -> new value." }
                  },
                  "required": ["page", "values"]
                }
                """),
                Handler = a =>
                {
                    string page = a["page"]?.GetValue<string>() ?? "";
                    var (target, err) = SettingsTarget(page);
                    if (target == null) return McpToolResult.Error(err!);
                    if (a["values"] is not JsonObject values || values.Count == 0) return McpToolResult.Error("'values' must be a non-empty object.");

                    var (simple, _) = SettingsProps(target);
                    var changed = new JsonArray();
                    var errors = new JsonArray();
                    foreach (var kv in values)
                    {
                        PropertyInfo? p = simple.FirstOrDefault(x => string.Equals(x.Name, kv.Key, StringComparison.OrdinalIgnoreCase))
                                          ?? simple.FirstOrDefault(x => string.Equals(DisplayOf(x), kv.Key, StringComparison.OrdinalIgnoreCase));
                        if (p == null) { errors.Add($"{kv.Key}: no such setting on this page (use settings_get)."); continue; }
                        if (!TryConvert(kv.Value, p.PropertyType, out object? nv, out string cerr)) { errors.Add($"{p.Name} ({p.PropertyType.Name}): {cerr}"); continue; }

                        try
                        {
                            object? old = p.GetValue(target);
                            p.SetValue(target, nv);
                            changed.Add(new JsonObject { ["name"] = p.Name, ["old"] = ToJson(old), ["new"] = ToJson(p.GetValue(target)) });
                        }
                        catch (Exception ex)
                        {
                            Exception inner = ex is TargetInvocationException { InnerException: { } ie } ? ie : ex;
                            errors.Add($"{p.Name}: {inner.GetType().Name}: {inner.Message}");
                        }
                    }

                    if (changed.Count > 0)
                    {
                        try { PersistSettings(page, target); }
                        catch (Exception ex) { errors.Add($"persist: {ex.Message}"); }
                    }

                    var o = new JsonObject { ["changed"] = changed };
                    if (errors.Count > 0) o["errors"] = errors;
                    return errors.Count > 0 && changed.Count == 0
                        ? McpToolResult.Text(o.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), isError: true)
                        : McpToolResult.Json(o);
                }
            });

            server.Register(new McpTool
            {
                Name = "settings_apply_preset",
                Description = "Apply a named preset to a post-process effect (see settings_pages.postProcesses for names and presets), as the Preset dropdown in Tools → Settings does.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": { "effect": { "type": "string" }, "preset": { "type": "string" } },
                  "required": ["effect", "preset"]
                }
                """),
                Handler = a =>
                {
                    string effect = a["effect"]?.GetValue<string>() ?? "";
                    var (target, err) = SettingsTarget($"postprocess/{effect}");
                    if (target is not PostProcess fx) return McpToolResult.Error(err ?? "Not a post process.");
                    string presetName = a["preset"]?.GetValue<string>() ?? "";
                    PostProcessPreset? preset = fx.Presets.FirstOrDefault(pr => string.Equals(pr.Name, presetName, StringComparison.OrdinalIgnoreCase));
                    if (preset == null)
                        return McpToolResult.Error($"Preset '{presetName}' not found. Available: {string.Join(", ", fx.Presets.Select(pr => pr.Name))}");

                    preset.Apply(fx);
                    GameRenderer.InvalidateAllCaches();
                    return McpToolResult.Text($"Applied preset '{preset.Name}' to {fx.Name}.");
                }
            });
        }
    }
}
