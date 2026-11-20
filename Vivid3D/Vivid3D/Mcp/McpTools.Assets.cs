using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.Draw;
using Vivid3D.Draw.Particles;
using Vivid3D.UI;
using Vivid3D.World;

namespace VirtualEditor.Mcp
{
    /// <summary>
    /// Data-asset tools. Many editor assets are plain JSON files (cinematics, events, conversations, UI layouts, blend spaces, particle FX ...).
    /// Claude should author/edit those FILES directly (with templates and validation from the engine's own model classes), then load/run them,
    /// instead of driving the editor UI by hand: asset_types, asset_schema, asset_template, asset_validate, asset_preview, ui_controls, run_event.
    /// </summary>
    public static partial class McpTools
    {
        private static readonly (string Ext, string What, string Notes)[] OtherDataFormats =
        {
            (".scene", "Scene (nodes, components, scripts, render/scene settings)", "Large editor-owned JSON. Prefer the scene tools (create_node, set_property, scene_io); hand-edit only small targeted changes and reload with scene_io load."),
            (".node", "Saved node/prefab", "Editor-written; create via the editor or scene tools."),
            (".quest.json / .site.json / .aiorders.json / .mission.json", "Project-defined game data", "Defined by the PROJECT's own scripts: find the loading class with content_search text:'<extension>' type:script and follow its model. Validate JSON syntax with asset_validate."),
            (".stm", "State machine (AI)", "Edited in the State Editor."),
            (".settings.json / engineSettings.json", "Project / engine settings", "Prefer settings_get / settings_set.")
        };

        private static (string? Root, string? Error) ProjectRoot()
        {
            string root = ProjectInfo.CurrentProjectPath;
            return string.IsNullOrWhiteSpace(root) || !Directory.Exists(root) ? (null, "No project is selected (see project_info).") : (Path.GetFullPath(root), null);
        }

        private static string? ResolveProjectFile(string path, string root)
        {
            string p = path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            string full = Path.IsPathRooted(p) ? p : Path.Combine(root, p);
            try { return Path.GetFullPath(full); } catch { return null; }
        }

        private static Type? ResolveUiType(string typeKey)
        {
            if (string.IsNullOrWhiteSpace(typeKey)) return null;
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type? t = null;
                try { t = asm.GetType(typeKey); } catch { }
                if (t != null && typeof(UIControl).IsAssignableFrom(t)) return t;
                if (typeKey.Contains('.')) continue;
                try
                {
                    foreach (Type c in asm.GetTypes())
                        if (c.Name == typeKey && typeof(UIControl).IsAssignableFrom(c)) return c;
                }
                catch (ReflectionTypeLoadException) { }
            }

            return null;
        }

        private static void RegisterAssets(McpServer server)
        {
            server.Register(new McpTool
            {
                Name = "asset_types",
                Description = "JSON data-asset formats the editor reads/writes (cinematics .cine, events .event, conversations .conv, UI layouts .ui, blend spaces, particle FX), what each is for, how it gets used, and how many of each the current project has. " +
                              "RULE: for these assets create/edit the JSON FILES directly (Write/Edit the file in the project) using asset_template + asset_schema, check with asset_validate, then load/run them: do not drive the editor UI by hand.",
                MainThread = false,
                Handler = _ =>
                {
                    var (root, _) = ProjectRoot();
                    ProjectContentIndex? idx = root == null ? null : ProjectContentIndex.Get(root);
                    var arr = new JsonArray();
                    foreach (AssetFormat f in AssetModels.Formats)
                    {
                        int count = idx == null ? 0 : idx.Entries.Count(e => !e.IsDir && f.Extensions.Any(x => e.Path.EndsWith(x, StringComparison.OrdinalIgnoreCase)));
                        arr.Add(new JsonObject
                        {
                            ["id"] = f.Id,
                            ["extensions"] = new JsonArray(f.Extensions.Select(e => (JsonNode)e).ToArray()),
                            ["description"] = f.Description,
                            ["usedBy"] = f.UsedBy,
                            ["notes"] = f.Notes,
                            ["modelClass"] = f.Root.Name,
                            ["enums"] = f.EnumsAsStrings ? "strings" : "numbers",
                            ["propertyNames"] = f.CaseInsensitive ? "case-insensitive" : "case-sensitive",
                            ["filesInProject"] = count
                        });
                    }

                    var other = new JsonArray();
                    foreach (var (ext, what, notes) in OtherDataFormats)
                        other.Add(new JsonObject { ["extension"] = ext, ["what"] = what, ["notes"] = notes });
                    return McpToolResult.Json(new JsonObject
                    {
                        ["workflow"] = "1) content_search to find existing examples of this asset type and copy their conventions; 2) asset_template (+ asset_schema) for exact keys/enum numbers; " +
                                       "3) write the file with your file tools; 4) asset_validate (fix every error); 5) use it: scene_io load (.scene), set scene settings (SceneHud/ConversationUI/StartEvent via settings_set page scene), " +
                                       "reference it from another asset (e.g. an .event PlayCinematic action), run_event, asset_preview (.ui).",
                        ["formats"] = arr,
                        ["otherJsonFormats"] = other
                    });
                }
            });

            server.Register(new McpTool
            {
                Name = "asset_schema",
                Description = "The exact structure of an asset format, generated from the engine's own model classes (so it is always current): a flat table of types with property names, type references and defaults, the enum tables (name=number), and polymorphic variants (e.g. cine tracks by \"$type\"). " +
                              "By default expands the root and the first types it references; pass 'types' (class names such as GameAction, Cine3DNodeTrack) to expand specific ones, or all=true for everything (large).",
                MainThread = false,
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "type": { "type": "string", "description": "cine | event | conv | blendspace | particlefx | ui" },
                    "types": { "type": "array", "items": { "type": "string" }, "description": "Class names to expand fully." },
                    "all": { "type": "boolean" }
                  },
                  "required": ["type"]
                }
                """),
                Handler = a =>
                {
                    AssetFormat? f = AssetModels.ById(a["type"]?.GetValue<string>() ?? "");
                    if (f == null) return McpToolResult.Error($"Unknown asset type. Options: {string.Join(", ", AssetModels.Formats.Select(x => x.Id))}");
                    var only = (a["types"] as JsonArray)?.Select(x => x!.GetValue<string>()).ToHashSet();
                    return McpToolResult.Json(AssetModels.Describe(f, only, a["all"]?.GetValue<bool>() ?? false));
                }
            });

            server.Register(new McpTool
            {
                Name = "asset_template",
                Description = "A ready-to-edit JSON template produced by the engine's own serializer (correct key names, enum numbers/strings, vector arrays). " +
                              "cine: whole cinematic, or track='<discriminator>' for one track (camera, node3d, audio, text, event, gameevent, postprocess, script, narration, sound3d, skeletal, camerashot, video, screencolor, cinematic, particle, ...). " +
                              "event: skeleton, or action='<GameActionType name>' for one action with the right numeric Type. conv: whole conversation (node=true for one node). " +
                              "ui: empty layout, or control='<UIControl class>' for one control with its default Properties. blendspace / particlefx: whole document.",
                MainThread = false,
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "type": { "type": "string", "description": "cine | event | conv | blendspace | particlefx | ui" },
                    "track": { "type": "string", "description": "cine: one track by $type discriminator." },
                    "action": { "type": "string", "description": "event: GameActionType name, e.g. PlayCinematic." },
                    "node": { "type": "boolean", "description": "conv: a single dialogue node." },
                    "control": { "type": "string", "description": "ui: control class name, e.g. IButton (see ui_controls)." }
                  },
                  "required": ["type"]
                }
                """),
                Handler = a =>
                {
                    AssetFormat? f = AssetModels.ById(a["type"]?.GetValue<string>() ?? "");
                    if (f == null) return McpToolResult.Error($"Unknown asset type. Options: {string.Join(", ", AssetModels.Formats.Select(x => x.Id))}");
                    try
                    {
                        switch (f.Id)
                        {
                            case "cine":
                            {
                                string? track = a["track"]?.GetValue<string>();
                                if (track == null) return McpToolResult.Text(AssetModels.SerializeDefault(f, new GameCine { Name = "New Cinematic", AutoDuration = false, Duration = 10f }));
                                var variants = typeof(CineTrackBase).GetCustomAttributes<JsonDerivedTypeAttribute>().ToList();
                                var hit = variants.FirstOrDefault(v => string.Equals(v.TypeDiscriminator?.ToString(), track, StringComparison.OrdinalIgnoreCase));
                                if (hit == null) return McpToolResult.Error($"Unknown track '{track}'. Options: {string.Join(", ", variants.Select(v => v.TypeDiscriminator))}");
                                var inst = Activator.CreateInstance(hit.DerivedType)!;
                                return McpToolResult.Text(AssetModels.SerializeDefault(f, inst, typeof(CineTrackBase)));
                            }
                            case "event":
                            {
                                string? action = a["action"]?.GetValue<string>();
                                if (action == null) return McpToolResult.Text(AssetModels.SerializeDefault(f, new GameEvent { EventID = "new_event", Description = "" }));
                                if (!Enum.TryParse(action, true, out GameActionType at)) return McpToolResult.Error($"Unknown action. Options: {string.Join(", ", Enum.GetNames<GameActionType>())}");
                                return McpToolResult.Text(AssetModels.SerializeDefault(f, new GameAction(at)));
                            }
                            case "conv":
                                return McpToolResult.Text(AssetModels.SerializeDefault(f, (a["node"]?.GetValue<bool>() ?? false) ? new ConversationNode("Reply", "Text shown for this line.") : new Conversation()));
                            case "blendspace":
                                return McpToolResult.Text(AssetModels.SerializeDefault(f, new BlendSpaceSerializer.BlendSpaceData()));
                            case "particlefx":
                                return McpToolResult.Text(AssetModels.SerializeDefault(f, new ParticleFxDocumentSerializer.ParticleFxDocumentData()));
                            case "ui":
                            {
                                string? ctl = a["control"]?.GetValue<string>();
                                var opts = new JsonSerializerOptions { WriteIndented = true };
                                if (ctl == null)
                                    return McpToolResult.Text(JsonSerializer.Serialize(new UISerializer.UIData(), opts));
                                Type? t = ResolveUiType(ctl);
                                if (t == null || t.IsAbstract) return McpToolResult.Error($"No concrete UIControl class '{ctl}'. Use ui_controls to list them.");
                                var cd = new UISerializer.ControlData { Type = t.FullName ?? t.Name, Name = t.Name };
                                if (Activator.CreateInstance(t) is UIControl c)
                                {
                                    foreach (PropertyInfo p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                                    {
                                        if (!p.CanRead || !p.CanWrite || p.GetIndexParameters().Length > 0 || p.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>()?.Browsable == false) continue;
                                        if (p.Name is "Parent" or "Children" or "Name" or "OwnerUI" or "IsInternal") continue;
                                        object? v;
                                        try { v = p.GetValue(c); } catch { continue; }
                                        if (v == null) continue;
                                        Type pt = p.PropertyType;
                                        if (!(pt.IsPrimitive || pt == typeof(string) || pt.IsEnum || pt == typeof(Vector2) || pt == typeof(Vector3) || pt == typeof(Vector4))) continue;
                                        cd.Properties[p.Name] = v switch
                                        {
                                            Vector2 v2 => new float[] { v2.X, v2.Y },
                                            Vector3 v3 => new float[] { v3.X, v3.Y, v3.Z },
                                            Vector4 v4 => new float[] { v4.X, v4.Y, v4.Z, v4.W },
                                            Enum e => e.ToString(),
                                            _ => v
                                        };
                                    }
                                }

                                return McpToolResult.Text(JsonSerializer.Serialize(cd, opts));
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        return McpToolResult.Error($"Template failed: {ex.Message}");
                    }

                    return McpToolResult.Error("Unsupported type.");
                }
            });

            server.Register(new McpTool
            {
                Name = "ui_controls",
                Description = "UIControl classes you can use as \"Type\" in a .ui file (concrete classes only), optionally filtered by text. Use asset_template {type:'ui', control:'<name>'} for one control's default Properties.",
                MainThread = false,
                InputSchema = Schema("""{ "type": "object", "properties": { "filter": { "type": "string" } } }"""),
                Handler = a =>
                {
                    string? filter = a["filter"]?.GetValue<string>();
                    var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        Type[] types;
                        try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray()!; } catch { continue; }
                        foreach (Type t in types)
                        {
                            if (!t.IsPublic || t.IsAbstract || !typeof(UIControl).IsAssignableFrom(t) || t.GetConstructor(Type.EmptyTypes) == null) continue;
                            string n = t.FullName ?? t.Name;
                            if (!string.IsNullOrEmpty(filter) && n.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            names.Add(n);
                        }
                    }

                    return McpToolResult.Json(new JsonObject { ["count"] = names.Count, ["controls"] = new JsonArray(names.Take(400).Select(n => (JsonNode)n).ToArray()) });
                }
            });

            server.Register(new McpTool
            {
                Name = "asset_validate",
                Description = "Validate a JSON asset BEFORE using it: syntax errors with line/column, structure checked against the engine's own model (wrong types, unknown or wrongly-cased keys that the loader would silently ignore, bad enum values/numbers, missing $type, vector shapes), " +
                              "the engine's own loader result, referenced files that do not exist in the project (…Path, PreEvent/PostEvent), referenced scene nodes that do not exist, and event branch labels. For .ui it also loads the controls and reports unresolved control types / unknown control properties. " +
                              "Pass 'path' (project-relative or absolute) or raw 'json' + 'type'.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "path": { "type": "string" },
                    "json": { "type": "string" },
                    "type": { "type": "string", "description": "cine | event | conv | blendspace | particlefx | ui (inferred from the extension when omitted)." },
                    "fixBom": { "type": "boolean", "description": "Rewrite the file without a UTF-8 BOM if it has one." }
                  }
                }
                """),
                Handler = AssetValidate
            });

            server.Register(new McpTool
            {
                Name = "asset_preview",
                Description = "Render a .ui layout to a PNG without opening the GUI Designer. 'path' (project-relative or absolute), optional 'width' (pixels, default = the file's reference resolution width, max 3840; height follows its aspect).",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": { "path": { "type": "string" }, "width": { "type": "integer" } },
                  "required": ["path"]
                }
                """),
                Handler = AssetPreview
            });

            server.Register(new McpTool
            {
                Name = "run_event",
                Description = "Start an .event asset now (EventRunner.Start), exactly as a node interaction, scene StartEvent or another event would. Events can play cinematics, show/hide UI, start conversations, set registers, open scenes. " +
                              "Run them while the scene is playing for gameplay effects (play start first); check 'console' afterwards. stop=true stops running instances of that event instead.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": { "path": { "type": "string", "description": "Project-relative .event path." }, "stop": { "type": "boolean" } },
                  "required": ["path"]
                }
                """),
                Handler = a =>
                {
                    string? path = a["path"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(path)) return McpToolResult.Error("Missing 'path'.");
                    string norm = path.Replace('\\', '/').TrimStart('/');
                    if (a["stop"]?.GetValue<bool>() ?? false)
                        return McpToolResult.Text($"Stopped {EventRunner.StopByPath(norm)} running instance(s) of {norm}.");
                    var (root, err) = ProjectRoot();
                    if (root == null) return McpToolResult.Error(err!);
                    string? full = ResolveProjectFile(norm, root);
                    if (full == null || !File.Exists(full)) return McpToolResult.Error($"Event file not found: {norm}");
                    long seq = McpLogBuffer.LatestSeq;
                    EventRunner? runner = EventRunner.Start(norm);
                    if (runner == null)
                        return McpToolResult.Error($"The engine could not start '{norm}': {EngineLines(seq)}\nRun asset_validate on it (a UTF-8 BOM or invalid JSON makes the loader fail).");
                    return McpToolResult.Json(new JsonObject
                    {
                        ["started"] = runner != null,
                        ["path"] = norm,
                        ["runMode"] = ProjectInfo.CurrentRunMode.ToString(),
                        ["note"] = "Read 'console' for the event's output; some actions only have a visible effect while the scene is playing.",
                        ["newLogLines"] = McpLogBuffer.Tail(30, "all", seq)["lines"]?.DeepClone()
                    });
                }
            });
        }

        // ------------------------------------------------------------------ validate

        private static readonly Regex PathKey = new(@"(Path|PreEvent|PostEvent)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly HashSet<string> NodeKeys = new(StringComparer.OrdinalIgnoreCase) { "NodeName", "ActorNode", "TargetNodeName", "SpriteName" };

        private static McpToolResult AssetValidate(JsonObject a)
        {
            var issues = new List<AssetIssue>();
            string? path = a["path"]?.GetValue<string>();
            string? json = a["json"]?.GetValue<string>();
            string? typeArg = a["type"]?.GetValue<string>();
            var (root, rootErr) = ProjectRoot();

            string label = path ?? "(inline json)";
            if (json == null)
            {
                if (string.IsNullOrWhiteSpace(path)) return McpToolResult.Error("Provide 'path' or 'json'.");
                if (root == null && !Path.IsPathRooted(path)) return McpToolResult.Error(rootErr!);
                string? full = ResolveProjectFile(path, root ?? "");
                if (full == null || !File.Exists(full)) return McpToolResult.Error($"File not found: {path}");
                if (new FileInfo(full).Length > 30_000_000) return McpToolResult.Error("File is larger than 30 MB.");
                byte[] bytes = File.ReadAllBytes(full);
                label = full;
                bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
                if (bom)
                {
                    if (a["fixBom"]?.GetValue<bool>() ?? false)
                    {
                        File.WriteAllBytes(full, bytes[3..]);
                        issues.Add(new("warning", "$", "The file had a UTF-8 BOM; it was removed (rewritten without BOM)."));
                    }
                    else
                    {
                        issues.Add(new("error", "$", "The file starts with a UTF-8 BOM (EF BB BF). The engine's JSON loaders reject it ('0xEF is an invalid start of a value'), so the asset would fail to load. " +
                                                     "Save it as UTF-8 WITHOUT BOM (the Write tool does; PowerShell 5 Set-Content -Encoding utf8 adds a BOM), or call asset_validate with fixBom=true."));
                    }
                }

                json = new System.Text.UTF8Encoding(false).GetString(bom ? bytes[3..] : bytes);
            }

            AssetFormat? fmt = typeArg != null ? AssetModels.ById(typeArg) : path != null ? AssetModels.ForPath(path) : null;
            if (typeArg != null && fmt == null) return McpToolResult.Error($"Unknown type. Options: {string.Join(", ", AssetModels.Formats.Select(x => x.Id))}");

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            }
            catch (JsonException ex)
            {
                issues.Add(new("error", "$", $"JSON syntax error at line {(ex.LineNumber ?? 0) + 1}, column {(ex.BytePositionInLine ?? 0) + 1}: {ex.Message}"));
                return ValidationResult(label, fmt?.Id, issues, "not loaded", null);
            }

            using (doc)
            {
                var stats = new JsonObject();
                string engineLoad = "n/a (no engine format known for this file: JSON syntax only)";
                if (fmt != null)
                {
                    AssetModels.Validate(doc.RootElement, fmt.Root, fmt, "$", issues);
                    engineLoad = EngineLoad(fmt, json, issues, stats);
                    if (fmt.Id == "ui") ValidateUiControls(doc.RootElement, issues);
                    if (fmt.Id == "event") ValidateEventLabels(doc.RootElement, issues);
                }

                WalkReferences(doc.RootElement, "$", root, issues, 0);
                return ValidationResult(label, fmt?.Id, issues, engineLoad, stats);
            }
        }

        private static string EngineLoad(AssetFormat fmt, string json, List<AssetIssue> issues, JsonObject stats)
        {
            long seq = McpLogBuffer.LatestSeq;
            try
            {
                switch (fmt.Id)
                {
                    case "cine":
                    {
                        GameCine? c = GameCine.Load(json);
                        if (c == null) { issues.Add(new("error", "$", "GameCine.Load failed: " + EngineLines(seq))); return "failed"; }
                        stats["tracks"] = c.Tracks.Count;
                        stats["trackTypes"] = new JsonArray(c.Tracks.Select(t => (JsonNode)t.GetType().Name).Distinct().ToArray());
                        stats["duration"] = c.Duration;
                        return "ok";
                    }
                    case "event":
                    {
                        GameEvent? e = GameEvent.Load(json);
                        if (e == null) { issues.Add(new("error", "$", "GameEvent.Load failed: " + EngineLines(seq))); return "failed"; }
                        stats["eventId"] = e.EventID;
                        stats["actions"] = e.Actions.Count;
                        // Type is a bare number in the file: show what each number means so a wrong number is visible.
                        stats["actionList"] = new JsonArray(e.Actions.Select((x, i) => (JsonNode)$"[{i}] {x.Name} = {x.Type} ({(int)x.Type})").ToArray());
                        return "ok";
                    }
                    case "conv":
                    {
                        Conversation? c = Conversation.Load(json);
                        if (c == null) { issues.Add(new("error", "$", "Conversation.Load failed (invalid structure).")); return "failed"; }
                        stats["conversationId"] = c.ConversationID;
                        return "ok";
                    }
                    case "blendspace":
                    {
                        var d = BlendSpaceSerializer.Deserialize(json);
                        if (d == null) { issues.Add(new("error", "$", "BlendSpaceSerializer.Deserialize failed: " + EngineLines(seq))); return "failed"; }
                        stats["animations"] = d.Animations.Count;
                        stats["points"] = d.Points.Count;
                        return "ok";
                    }
                    case "particlefx":
                    {
                        var d = ParticleFxDocumentSerializer.Deserialize(json);
                        if (d == null) { issues.Add(new("error", "$", "ParticleFxDocumentSerializer.Deserialize failed: " + EngineLines(seq))); return "failed"; }
                        stats["effects"] = d.Effects.Count;
                        return "ok";
                    }
                    case "ui":
                    {
                        UICollection roots = UISerializer.LoadFromJson(json, null);
                        int n = roots.Cast<object>().Count();
                        stats["rootControls"] = n;
                        string lines = EngineLines(seq, "[UISerializer]");
                        if (lines.Length > 0) issues.Add(new("warning", "$", "Engine loader messages: " + lines));
                        return n > 0 ? "ok" : "loaded 0 controls";
                    }
                }
            }
            catch (Exception ex)
            {
                issues.Add(new("error", "$", $"Engine loader threw: {ex.Message}"));
                return "failed";
            }

            return "n/a";
        }

        private static string EngineLines(long sinceSeq, string? mustContain = null)
        {
            var lines = (McpLogBuffer.Tail(40, "all", sinceSeq)["lines"] as JsonArray) ?? new JsonArray();
            return string.Join(" | ", lines.Select(l => l?["message"]?.GetValue<string>() ?? "")
                .Where(m => m.Length > 0 && (mustContain == null || m.Contains(mustContain, StringComparison.Ordinal))));
        }

        private static void ValidateUiControls(JsonElement root, List<AssetIssue> issues)
        {
            if (!root.TryGetProperty("Roots", out JsonElement roots) || roots.ValueKind != JsonValueKind.Array) return;
            void Walk(JsonElement c, string path)
            {
                if (c.ValueKind != JsonValueKind.Object) return;
                string typeKey = c.TryGetProperty("Type", out JsonElement te) && te.ValueKind == JsonValueKind.String ? te.GetString() ?? "" : "";
                string name = c.TryGetProperty("Name", out JsonElement ne) && ne.ValueKind == JsonValueKind.String ? ne.GetString() ?? "" : "";
                Type? t = typeKey == "RlUIControl" ? typeof(RlUIControl) : ResolveUiType(typeKey);
                if (t == null && !(c.TryGetProperty("Properties", out JsonElement pp) && pp.ValueKind == JsonValueKind.Object && (pp.TryGetProperty("ScriptPath", out _) || pp.TryGetProperty("ClassName", out _))))
                    issues.Add(new("error", path, $"control Type '{typeKey}' does not resolve to a UIControl class: the engine skips this control and its children. See ui_controls."));
                else if (t != null && c.TryGetProperty("Properties", out JsonElement props) && props.ValueKind == JsonValueKind.Object)
                {
                    var known = t.GetProperties().Where(p => p.CanWrite).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
                    foreach (var p in props.EnumerateObject())
                    {
                        if (known.Contains(p.Name)) continue;
                        string? ci = known.FirstOrDefault(k => string.Equals(k, p.Name, StringComparison.OrdinalIgnoreCase));
                        issues.Add(new("warning", $"{path}.Properties.{p.Name}", ci != null
                            ? $"wrong case: the loader matches exactly; use '{ci}'."
                            : $"{t.Name} has no writable property '{p.Name}' (ignored)."));
                    }
                }

                if (c.TryGetProperty("Children", out JsonElement kids) && kids.ValueKind == JsonValueKind.Array)
                {
                    int i = 0;
                    foreach (JsonElement k in kids.EnumerateArray()) Walk(k, $"{path}.Children[{i++}]({(string.IsNullOrEmpty(name) ? "?" : name)})");
                }
            }

            int r = 0;
            foreach (JsonElement c in roots.EnumerateArray()) Walk(c, $"$.Roots[{r++}]");
        }

        private static void ValidateEventLabels(JsonElement root, List<AssetIssue> issues)
        {
            if (!root.TryGetProperty("Actions", out JsonElement actions) || actions.ValueKind != JsonValueKind.Array) return;
            var labels = new HashSet<string>(StringComparer.Ordinal);
            var jumps = new List<(string Path, string Target)>();
            void Walk(JsonElement list, string path)
            {
                int i = 0;
                foreach (JsonElement act in list.EnumerateArray())
                {
                    string p = $"{path}[{i++}]";
                    int type = act.TryGetProperty("Type", out JsonElement te) && te.ValueKind == JsonValueKind.Number ? te.GetInt32() : -1;
                    string? label = act.TryGetProperty("BranchLabel", out JsonElement le) && le.ValueKind == JsonValueKind.String ? le.GetString() : null;
                    if (type == (int)GameActionType.BranchLabel && label != null) labels.Add(label);
                    else if (label != null && type is (int)GameActionType.Branch or (int)GameActionType.BranchIf or (int)GameActionType.GotoLabel) jumps.Add((p, label));
                    if (act.TryGetProperty("Children", out JsonElement kids) && kids.ValueKind == JsonValueKind.Array) Walk(kids, p + ".Children");
                }
            }

            Walk(actions, "$.Actions");
            foreach (var (p, target) in jumps)
                if (!labels.Contains(target)) issues.Add(new("error", p, $"jumps to label '{target}' but no BranchLabel action with that label exists in this event."));
        }

        private static void WalkReferences(JsonElement el, string path, string? root, List<AssetIssue> issues, int depth)
        {
            if (depth > 40) return;
            if (el.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in el.EnumerateObject())
                {
                    string cp = $"{path}.{p.Name}";
                    if (p.Value.ValueKind == JsonValueKind.String)
                    {
                        string v = p.Value.GetString() ?? "";
                        if (v.Length == 0) continue;
                        if (PathKey.IsMatch(p.Name) && root != null && !v.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        {
                            string? full = ResolveProjectFile(v, root);
                            if (full != null && !File.Exists(full) && !Directory.Exists(full))
                                issues.Add(new("warning", cp, $"referenced file not found in the project: '{v}' (it may exist in the engine content; check the spelling/case and folder)."));
                        }
                        else if (NodeKeys.Contains(p.Name) && EditorGlobals.CurrentGraph is { } g && ResolveNode(g, v) == null)
                        {
                            issues.Add(new("warning", cp, $"scene node '{v}' not found in the CURRENT scene (fine if this asset is used with another scene)."));
                        }
                    }
                    else
                    {
                        WalkReferences(p.Value, cp, root, issues, depth + 1);
                    }
                }
            }
            else if (el.ValueKind == JsonValueKind.Array)
            {
                int i = 0;
                foreach (JsonElement item in el.EnumerateArray()) WalkReferences(item, $"{path}[{i++}]", root, issues, depth + 1);
            }
        }

        private static McpToolResult ValidationResult(string label, string? format, List<AssetIssue> issues, string engineLoad, JsonObject? stats)
        {
            var errors = new JsonArray();
            var warnings = new JsonArray();
            foreach (AssetIssue i in issues.DistinctBy(x => (x.Path, x.Message)).Take(200))
            {
                var o = new JsonObject { ["path"] = i.Path, ["message"] = i.Message };
                if (i.Severity == "error") errors.Add(o); else warnings.Add(o);
            }

            var result = new JsonObject
            {
                ["ok"] = errors.Count == 0,
                ["file"] = label,
                ["format"] = format,
                ["engineLoad"] = engineLoad,
                ["errorCount"] = errors.Count,
                ["warningCount"] = warnings.Count,
                ["errors"] = errors,
                ["warnings"] = warnings
            };
            if (stats != null && stats.Count > 0) result["stats"] = stats;
            return errors.Count == 0 ? McpToolResult.Json(result) : McpToolResult.Text(result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), isError: true);
        }

        // ------------------------------------------------------------------ preview

        private static McpToolResult AssetPreview(JsonObject a)
        {
            string? path = a["path"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(path)) return McpToolResult.Error("Missing 'path'.");
            var (root, err) = ProjectRoot();
            if (root == null && !Path.IsPathRooted(path)) return McpToolResult.Error(err!);
            string? full = ResolveProjectFile(path, root ?? "");
            if (full == null || !File.Exists(full)) return McpToolResult.Error($"File not found: {path}");
            if (!full.EndsWith(".ui", StringComparison.OrdinalIgnoreCase)) return McpToolResult.Error("asset_preview renders .ui layouts only.");
            GameUI? ui = GameManager.CurrentUI;
            if (ui == null) return McpToolResult.Error("No active UI.");
            if (!EnsureCaptureRt(ui)) return McpToolResult.Error("No GPU context available for capture.");

            string json = File.ReadAllText(full);
            Vector2 refRes = new(1920, 1080);
            try
            {
                var data = JsonSerializer.Deserialize<UISerializer.UIData>(json);
                if (data?.ReferenceResolution is { Length: >= 2 } rr && rr[0] > 0 && rr[1] > 0) refRes = new Vector2(rr[0], rr[1]);
            }
            catch (JsonException ex) { return McpToolResult.Error($"Invalid .ui JSON: {ex.Message}. Run asset_validate."); }

            int width = Math.Clamp(a["width"]?.GetValue<int>() ?? (int)refRes.X, 64, 3840);
            var size = new Vector2(width, MathF.Max(64f, width * refRes.Y / refRes.X));
            long seq = McpLogBuffer.LatestSeq;
            UICollection roots = UISerializer.LoadFromJson(json, size);
            var controls = roots.OfType<UIControl>().ToList();
            if (controls.Count == 0) return McpToolResult.Error("The layout loaded 0 controls. " + EngineLines(seq) + " Run asset_validate.");

            for (int i = 0; i < 3; i++)
                foreach (UIControl c in controls)
                    try { c.OnUpdate(new OpenTK.Windowing.Common.FrameEventArgs(0.016)); } catch { /* layout best effort */ }

            McpActivityOverlay.SuppressDraw = true;
            try
            {
                if (!DocsUiCapture.TryCapture(draw =>
                    {
                        foreach (UIControl c in controls) c.Render(draw, GameUI.CurrentFont);
                    }, size, out byte[] bgra, out int w, out int h, new Vector4(0.10f, 0.11f, 0.14f, 1f)))
                    return McpToolResult.Error("Capture failed (see console).");
                byte[] png = PngWriter.Encode(bgra, w, h, bgra: true);
                return McpToolResult.Image(png, $"{Path.GetFileName(full)} {w}x{h}, {controls.Count} root control(s)");
            }
            finally
            {
                McpActivityOverlay.SuppressDraw = false;
            }
        }
    }
}
