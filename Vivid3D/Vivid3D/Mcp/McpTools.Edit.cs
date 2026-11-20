using System.Reflection;
using System.Text.Json.Nodes;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.World;
using VirtualEditor.States;

namespace VirtualEditor.Mcp
{
    /// <summary>
    /// Scene mutation tools. All edits go through the editor's own helpers/commands so they land on the undo stack
    /// and the Scene Graph / Properties panels stay in sync.
    /// </summary>
    public static partial class McpTools
    {
        private static void RegisterEdit(McpServer server)
        {
            server.Register(new McpTool
            {
                Name = "create_node",
                Description = "Create a node like the Create menu does (undoable) and select it. kind: cube, sphere, plane, grid, torus, capsule, pyramid, transform, camera, sound, " +
                              "fps_controller, collision_box, water_plane, light. For 'light' also pass lightType (Point, Spot, Directional). Returns the new node.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "kind": { "type": "string" },
                    "lightType": { "type": "string", "description": "For kind=light: Point, Spot or Directional." },
                    "name": { "type": "string", "description": "Optional new name." },
                    "position": { "type": "array", "items": { "type": "number" }, "description": "Optional [x,y,z] local position." },
                    "rotation": { "type": "array", "items": { "type": "number" }, "description": "Optional Euler degrees [x,y,z]." },
                    "scale": { "type": "array", "items": { "type": "number" }, "description": "Optional [x,y,z] scale MULTIPLIER on top of size/radius/height (e.g. [10,0.2,4] for a wall from a cube)." },
                    "size": { "type": "number", "description": "cube/plane/grid: edge length (default 1; grid 6). pyramid: base width." },
                    "radius": { "type": "number", "description": "sphere (default 0.5), capsule (0.3) or torus major radius (0.8)." },
                    "height": { "type": "number", "description": "capsule cylinder length (total = height + 2*radius) or pyramid height (default 1)." },
                    "tubeRadius": { "type": "number", "description": "torus minor radius (default 0.2): changes only the vertical tube thickness; omit to keep the tube round." },
                    "segments": { "type": "integer", "description": "Ignored: primitive mesh detail is fixed (the engine rebuilds primitives at default detail on load)." },
                    "parent": { "type": "string", "description": "Optional parent node id/path/name." }
                  },
                  "required": ["kind"]
                }
                """),
                Handler = a =>
                {
                    var (graph, err) = EditableGraph();
                    if (graph == null) return err!;

                    string kind = (a["kind"]?.GetValue<string>() ?? "").Trim().ToLowerInvariant().Replace(" ", "_");
                    Vector3? pos = null;
                    if (a["position"] != null)
                    {
                        if (!TryConvert(a["position"], typeof(Vector3), out object? pv, out string perr))
                            return McpToolResult.Error($"position: {perr}");
                        pos = (Vector3)pv!;
                    }

                    GraphNode? parent = null;
                    string? parentSpec = a["parent"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(parentSpec))
                    {
                        parent = ResolveNode(graph, parentSpec);
                        if (parent == null) return McpToolResult.Error($"Parent not found: {parentSpec}");
                    }

                    int undoBefore = HistoryManager.UndoCount;
                    switch (kind)
                    {
                        case "cube": case "sphere": case "plane": case "grid": case "torus": case "capsule": case "pyramid":
                        {
                            (GraphNode prim, Vector3 baseScale) = BuildPrimitive(kind, a);
                            prim.LocalScale = baseScale;   // size lives in the scale (survives save/load/Stop); an explicit 'scale' multiplies it below
                            prim.LocalPosition = EditorSceneSpawn.ResolveSpawn(true, pos);
                            EditorNodeCommands.AddCreatedNode(prim);
                            break;
                        }
                        case "transform": EditorSceneSpawn.CreateTransform(pos); break;
                        case "camera": EditorSceneSpawn.CreateCamera(pos); break;
                        case "sound": EditorSceneSpawn.CreateSound(pos); break;
                        case "fps_controller": EditorSceneSpawn.CreateFpsController(pos); break;
                        case "collision_box": EditorSceneSpawn.CreateCollisionBox(pos); break;
                        case "water_plane": EditorSceneSpawn.CreateWaterPlane(pos); break;
                        case "light":
                        {
                            string lt = a["lightType"]?.GetValue<string>() ?? "Point";
                            if (!Enum.TryParse(lt, true, out Light3DType type))
                                return McpToolResult.Error($"Unknown lightType '{lt}'. Options: {string.Join(", ", Enum.GetNames<Light3DType>())}");
                            EditorSceneSpawn.CreateLight(type, pos);
                            break;
                        }
                        default:
                            return McpToolResult.Error($"Unknown kind '{kind}'.");
                    }

                    GraphNode? node = EditorGlobals.SelectedNode;
                    if (HistoryManager.UndoCount == undoBefore || node == null)
                        return McpToolResult.Error("Creation did not produce a node (see console).");

                    // Primitives are ground-projected by the spawn helper; honor an explicit position exactly.
                    if (pos.HasValue)
                    {
                        node.LocalPosition = pos.Value;
                        node.UpdateWorldTransform(Matrix4.Identity);
                    }

                    foreach (string key in new[] { "rotation", "scale" })
                    {
                        if (a[key] == null) continue;
                        if (!TryConvert(a[key], typeof(Vector3), out object? tv, out string terr))
                            return McpToolResult.Error($"{key}: {terr}");
                        if (key == "rotation") node.EulerRotation = (Vector3)tv!;
                        else node.LocalScale = node.LocalScale * (Vector3)tv!;   // multiplies the size baked in above
                    }

                    node.UpdateWorldTransform(Matrix4.Identity);

                    string? name = a["name"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(name)) EditorNodeCommands.RenameNode(node, name);
                    if (parent != null) EditorNodeCommands.ParentNodeUnder(node, parent);

                    EditorNodeCommands.RefreshScene(graph);
                    return McpToolResult.Json(NodeBrief(node, 0, 0));
                }
            });

            server.Register(new McpTool
            {
                Name = "delete_node",
                Description = "Delete a node (undoable). The editor camera and gizmos cannot be deleted.",
                InputSchema = Schema("""{ "type": "object", "properties": { "node": { "type": "string" } }, "required": ["node"] }"""),
                Handler = a =>
                {
                    var (graph, node, err) = EditTarget(a);
                    if (node == null) return err!;
                    string desc = $"{node.Name} ({node.StableId})";
                    return EditorNodeCommands.DeleteNode(node)
                        ? McpToolResult.Text($"Deleted {desc}.")
                        : McpToolResult.Error($"Cannot delete {desc}.");
                }
            });

            server.Register(new McpTool
            {
                Name = "rename_node",
                Description = "Rename a node.",
                InputSchema = Schema("""{ "type": "object", "properties": { "node": { "type": "string" }, "name": { "type": "string" } }, "required": ["node", "name"] }"""),
                Handler = a =>
                {
                    var (graph, node, err) = EditTarget(a);
                    if (node == null) return err!;
                    string? name = a["name"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(name)) return McpToolResult.Error("Missing 'name'.");
                    EditorNodeCommands.RenameNode(node, name);
                    return McpToolResult.Json(NodeBrief(node, 0, 0));
                }
            });

            server.Register(new McpTool
            {
                Name = "reparent_node",
                Description = "Move a node under a new parent, preserving its world transform. Omit 'parent' (or pass null) to make it a scene root.",
                InputSchema = Schema("""{ "type": "object", "properties": { "node": { "type": "string" }, "parent": { "type": "string" } }, "required": ["node"] }"""),
                Handler = a =>
                {
                    var (graph, node, err) = EditTarget(a);
                    if (node == null) return err!;
                    string? parentSpec = a["parent"]?.GetValue<string>();
                    bool ok;
                    if (string.IsNullOrWhiteSpace(parentSpec))
                    {
                        ok = EditorNodeCommands.MakeNodeRoot(node);
                    }
                    else
                    {
                        GraphNode? parent = ResolveNode(graph!, parentSpec);
                        if (parent == null) return McpToolResult.Error($"Parent not found: {parentSpec}");
                        ok = EditorNodeCommands.ParentNodeUnder(node, parent);
                    }

                    return ok ? McpToolResult.Json(NodeBrief(node, 0, 0)) : McpToolResult.Error("Reparent refused (invalid parent, cycle, or protected node).");
                }
            });

            server.Register(new McpTool
            {
                Name = "duplicate_node",
                Description = "Duplicate a node (undoable). The copy is offset slightly and selected. Returns the copy.",
                InputSchema = Schema("""{ "type": "object", "properties": { "node": { "type": "string" } }, "required": ["node"] }"""),
                Handler = a =>
                {
                    var (graph, node, err) = EditTarget(a);
                    if (node == null) return err!;
                    EditorGlobals.SetSelection(node, node, pinPropertyTarget: false);
                    if (!EditorNodeCommands.DuplicateSelectedNode()) return McpToolResult.Error("Duplicate failed.");
                    return McpToolResult.Json(NodeBrief(EditorGlobals.SelectedNode!, 0, 0));
                }
            });

            server.Register(new McpTool
            {
                Name = "select_nodes",
                Description = "Select nodes in the editor (first is primary). Pass an empty list to clear the selection.",
                InputSchema = Schema("""{ "type": "object", "properties": { "nodes": { "type": "array", "items": { "type": "string" } } }, "required": ["nodes"] }"""),
                Handler = a =>
                {
                    GameGraph? graph = EditorGlobals.CurrentGraph;
                    if (graph == null) return McpToolResult.Error("No scene is loaded (open a project first).");
                    var list = new List<GraphNode>();
                    if (a["nodes"] is JsonArray arr)
                    {
                        foreach (JsonNode? item in arr)
                        {
                            string? spec = item?.GetValue<string>();
                            GraphNode? n = spec == null ? null : ResolveNode(graph, spec);
                            if (n == null) return McpToolResult.Error($"Node not found: {spec}");
                            list.Add(n);
                        }
                    }

                    if (list.Count == 0) EditorGlobals.ClearSelection();
                    else EditorGlobals.SetNodeSelection(list, list[0]);
                    GlobalWindows.Properties?.ForceRefresh();
                    return McpToolResult.Text($"Selected {list.Count} node(s).");
                }
            });

            server.Register(new McpTool
            {
                Name = "set_transform",
                Description = "Set a node's local transform (undoable as one step). position and scale are [x,y,z]; rotation is Euler degrees [x,y,z]. Omit what you don't want to change.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "node": { "type": "string" },
                    "position": { "type": "array", "items": { "type": "number" } },
                    "rotation": { "type": "array", "items": { "type": "number" }, "description": "Euler degrees." },
                    "scale": { "type": "array", "items": { "type": "number" } }
                  },
                  "required": ["node"]
                }
                """),
                Handler = a =>
                {
                    var (graph, node, err) = EditTarget(a);
                    if (node == null) return err!;

                    Vector3 oldPos = node.LocalPosition;
                    Matrix4 oldRot = node.LocalRotation;
                    Vector3 oldScale = node.LocalScale;

                    foreach (string key in new[] { "position", "rotation", "scale" })
                    {
                        if (a[key] == null) continue;
                        if (!TryConvert(a[key], typeof(Vector3), out object? v, out string perr))
                            return McpToolResult.Error($"{key}: {perr}");
                        var vec = (Vector3)v!;
                        if (key == "position") node.LocalPosition = vec;
                        else if (key == "rotation") node.EulerRotation = vec;
                        else node.LocalScale = vec;
                    }

                    node.UpdateWorldTransform(Matrix4.Identity);
                    HistoryManager.PushExecuted(new NodeTransformCommand(
                        node, oldPos, oldRot, oldScale, node.LocalPosition, node.LocalRotation, node.LocalScale, "Set Transform (MCP)"));
                    EditorNodeCommands.RefreshScene(graph);
                    return McpToolResult.Json(new JsonObject
                    {
                        ["node"] = node.Name,
                        ["localPosition"] = ToJson(node.LocalPosition),
                        ["localEulerRotation"] = ToJson(node.EulerRotation),
                        ["localScale"] = ToJson(node.LocalScale)
                    });
                }
            });

            server.Register(new McpTool
            {
                Name = "set_property",
                Description = "Set one editor-visible simple property (see node_detail for names/values) on a node, or on one of its components via 'component' (type name, e.g. GameLight3D). " +
                              "value: number, bool, string, enum name, or [x,y,z]/[x,y,z,w]/[r,g,b,a] arrays for vectors/colors. Undoable.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "node": { "type": "string" },
                    "property": { "type": "string" },
                    "value": {},
                    "component": { "type": "string", "description": "Component type name; omit to set on the node itself." },
                    "interaction": { "type": "string", "description": "NodeInteraction script class name attached to the node (instead of component)." },
                    "logic": { "type": "string", "description": "NodeLogic script class name attached to the node (instead of component)." }
                  },
                  "required": ["node", "property", "value"]
                }
                """),
                Handler = a =>
                {
                    var (graph, node, err) = EditTarget(a);
                    if (node == null) return err!;

                    string? propName = a["property"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(propName)) return McpToolResult.Error("Missing 'property'.");

                    object target = node;
                    bool isComponent = false;
                    string? compName = a["component"]?.GetValue<string>();
                    string? ixName = a["interaction"]?.GetValue<string>();
                    string? logicName = a["logic"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(ixName))
                    {
                        NodeInteraction? ix = node.Interactions.FirstOrDefault(i => i.GetType().Name.Equals(ixName, StringComparison.OrdinalIgnoreCase));
                        if (ix == null)
                            return McpToolResult.Error($"Interaction '{ixName}' not found on {node.Name}. Has: {string.Join(", ", node.Interactions.Select(i => i.GetType().Name))}");
                        target = ix;
                        isComponent = true;
                    }
                    else if (!string.IsNullOrWhiteSpace(logicName))
                    {
                        NodeLogic? lg = node.Logics.FirstOrDefault(l => l.GetType().Name.Equals(logicName, StringComparison.OrdinalIgnoreCase));
                        if (lg == null)
                            return McpToolResult.Error($"Logic '{logicName}' not found on {node.Name}. Has: {string.Join(", ", node.Logics.Select(l => l.GetType().Name))}");
                        target = lg;
                        isComponent = true;
                    }
                    else if (!string.IsNullOrWhiteSpace(compName))
                    {
                        NodeComponent? comp = node.Components.FirstOrDefault(c => c.GetType().Name.Equals(compName, StringComparison.OrdinalIgnoreCase));
                        if (comp == null)
                        {
                            string have = string.Join(", ", node.Components.Select(c => c.GetType().Name));
                            return McpToolResult.Error($"Component '{compName}' not found on {node.Name}. Has: {(have.Length == 0 ? "(none)" : have)}");
                        }

                        target = comp;
                        isComponent = true;
                    }

                    PropertyInfo? prop = target.GetType()
                        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                        .Where(p => p.Name.Equals(propName, StringComparison.OrdinalIgnoreCase) && p.GetIndexParameters().Length == 0)
                        .FirstOrDefault(p => p.CanRead && p.CanWrite && IsEditorVisibleProp(p, target, isComponent));
                    if (prop == null)
                        return McpToolResult.Error($"No editable simple property '{propName}' on {target.GetType().Name}. Use node_detail to list properties.");

                    if (!TryConvert(a["value"], prop.PropertyType, out object? newVal, out string cerr))
                        return McpToolResult.Error($"value for {prop.Name} ({prop.PropertyType.Name}): {cerr}");

                    object? oldVal = prop.GetValue(target);
                    HistoryManager.Push(new PropertyChangeCommand(target, prop, oldVal, newVal, $"Set {prop.Name} (MCP)"));
                    EditorNodeCommands.RefreshScene(graph);
                    return McpToolResult.Json(new JsonObject
                    {
                        ["property"] = prop.Name,
                        ["old"] = ToJson(oldVal),
                        ["new"] = ToJson(prop.GetValue(target))
                    });
                }
            });

            server.Register(new McpTool
            {
                Name = "undo",
                Description = "Undo the last editor action (same stack as Ctrl+Z). Optional 'steps' (default 1).",
                InputSchema = Schema("""{ "type": "object", "properties": { "steps": { "type": "integer" } } }"""),
                Handler = a => HistoryStep(a, undo: true)
            });

            server.Register(new McpTool
            {
                Name = "redo",
                Description = "Redo the last undone action. Optional 'steps' (default 1).",
                InputSchema = Schema("""{ "type": "object", "properties": { "steps": { "type": "integer" } } }"""),
                Handler = a => HistoryStep(a, undo: false)
            });

            server.Register(new McpTool
            {
                Name = "scene_io",
                Description = "Scene file operations on the 3D Scene Editor (must be the active editor). action: 'save' (to 'path', or the current scene path), " +
                              "'load' (needs 'path'; asynchronous, check 'ping'/scene_summary afterwards), 'new' (blank scene). " +
                              "load/new discard unsaved changes, so they are refused when there are unsaved changes unless discardChanges=true.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "action": { "type": "string", "enum": ["save", "load", "new"] },
                    "path": { "type": "string", "description": "Scene path (project-relative or absolute)." },
                    "discardChanges": { "type": "boolean" }
                  },
                  "required": ["action"]
                }
                """),
                Handler = a =>
                {
                    S3DEditor? ed = GameManager.StateHost?.GetCurrentState() as S3DEditor;
                    if (ed == null) return McpToolResult.Error("The 3D Scene Editor is not the active editor (use open_editor).");
                    if (ProjectInfo.CurrentRunMode != RunMode.Stopped) return McpToolResult.Error("Stop play first.");
                    if (ed.McpSceneBusy) return McpToolResult.Error("A scene load is already in progress.");

                    string action = a["action"]?.GetValue<string>() ?? "";
                    string? path = a["path"]?.GetValue<string>();
                    bool discard = a["discardChanges"]?.GetValue<bool>() ?? false;

                    switch (action)
                    {
                        case "save":
                            return ed.McpSaveScene(path)
                                ? McpToolResult.Text($"Saved {EditorGlobals.CurrentScenePath}")
                                : McpToolResult.Error("Save failed or no scene path yet (pass 'path').");
                        case "load":
                            if (string.IsNullOrWhiteSpace(path)) return McpToolResult.Error("Missing 'path'.");
                            if (HistoryManager.IsModified && !discard)
                                return McpToolResult.Error("Unsaved changes would be lost. Save first, or pass discardChanges=true.");
                            return ed.McpLoadScene(path)
                                ? McpToolResult.Text($"Loading {path} (asynchronous).")
                                : McpToolResult.Error("Load could not start.");
                        case "new":
                            if (HistoryManager.IsModified && !discard)
                                return McpToolResult.Error("Unsaved changes would be lost. Save first, or pass discardChanges=true.");
                            ed.McpNewScene();
                            return McpToolResult.Text("New scene created.");
                        default:
                            return McpToolResult.Error("action must be save, load or new.");
                    }
                }
            });

            server.Register(new McpTool
            {
                Name = "play",
                Description = "Control play mode in the 3D Scene Editor. action: 'start', 'stop', 'pause' (when playing), 'resume' (when paused), 'status'. " +
                              "Stopping restores the pre-play scene. Starting/stopping takes a few frames; poll with action=status.",
                InputSchema = Schema("""{ "type": "object", "properties": { "action": { "type": "string", "enum": ["start", "stop", "pause", "resume", "status"] } }, "required": ["action"] }"""),
                Handler = a =>
                {
                    string action = a["action"]?.GetValue<string>() ?? "status";
                    if (action != "status")
                    {
                        S3DEditor? ed = GameManager.StateHost?.GetCurrentState() as S3DEditor;
                        if (ed == null) return McpToolResult.Error("The 3D Scene Editor is not the active editor (use open_editor).");
                        RunMode mode = ProjectInfo.CurrentRunMode;
                        switch (action)
                        {
                            case "start": ed.McpStartPlay(); break;
                            case "stop": ed.McpStopPlay(); break;
                            case "pause": if (mode == RunMode.Playing) ed.McpTogglePause(); break;
                            case "resume": if (mode == RunMode.Paused) ed.McpTogglePause(); break;
                            default: return McpToolResult.Error("action must be start, stop, pause, resume or status.");
                        }
                    }

                    return McpToolResult.Json(new JsonObject { ["runMode"] = ProjectInfo.CurrentRunMode.ToString() });
                }
            });
        }

        // ------------------------------------------------------------------ helpers

        private static float Num(JsonObject a, string key, float def) => a[key] == null ? def : a[key]!.GetValue<float>();

        /// <summary>
        /// Builds a DEFAULT-size primitive plus the scale that gives the requested size/radius/height.
        /// The scene file stores only the primitive type and the node scale: on load/Stop the engine regenerates every procedural mesh
        /// with its default parameters (PrefabGen.RestoreProceduralMesh), so sizes must live in LocalScale to survive a reload.
        /// Default meshes: cube edge 1, sphere radius 0.5, plane edge 1, torus 0.8/0.2, capsule radius 0.3 + cylinder 1.0 (total 1.6), pyramid 1x1, grid 6.
        /// </summary>
        private static (GraphNode Node, Vector3 Scale) BuildPrimitive(string kind, JsonObject a)
        {
            switch (kind)
            {
                case "cube":
                {
                    float s = Num(a, "size", 1f);
                    return (PrefabGen.CreateCube(), new Vector3(s));
                }
                case "sphere":
                    return (PrefabGen.CreateSphere(), new Vector3(Num(a, "radius", 0.5f) * 2f));
                case "plane":
                {
                    float s = Num(a, "size", 1f);
                    return (PrefabGen.CreatePlane(), new Vector3(s, 1f, s));
                }
                case "grid":
                {
                    float k = Num(a, "size", 6f) / 6f;
                    return (PrefabGen.CreateGrid(), new Vector3(k, 1f, k));
                }
                case "torus":
                {
                    float k = Num(a, "radius", 0.8f) / 0.8f;
                    // tubeRadius only changes the vertical thickness (the tube becomes slightly elliptical); omit it to keep the tube round.
                    float y = a["tubeRadius"] == null ? k : Num(a, "tubeRadius", 0.2f) / 0.2f;
                    return (PrefabGen.CreateTorus(), new Vector3(k, y, k));
                }
                case "capsule":
                {
                    float r = Num(a, "radius", 0.3f);
                    float total = Num(a, "height", 1f) + 2f * r;   // 'height' = cylinder length, as before
                    return (PrefabGen.CreateCapsule(), new Vector3(r / 0.3f, total / 1.6f, r / 0.3f));
                }
                case "pyramid":
                {
                    float w = Num(a, "size", 1f);
                    return (PrefabGen.CreatePyramid(), new Vector3(w, Num(a, "height", 1f), w));
                }
                default:
                    throw new ArgumentException($"Unknown primitive '{kind}'.");
            }
        }

        private static (GameGraph? Graph, McpToolResult? Error) EditableGraph()
        {
            GameGraph? g = EditorGlobals.CurrentGraph;
            if (g == null) return (null, McpToolResult.Error("No scene is loaded (open a project / the 3D Scene Editor first)."));
            if (ProjectInfo.CurrentRunMode != RunMode.Stopped)
                return (null, McpToolResult.Error("The scene is playing/paused. Stop play first: edits made during play are discarded."));
            return (g, null);
        }

        private static (GameGraph? Graph, GraphNode? Node, McpToolResult? Error) EditTarget(JsonObject a)
        {
            var (g, err) = EditableGraph();
            if (g == null) return (null, null, err);
            string? spec = a["node"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(spec)) return (g, null, McpToolResult.Error("Missing 'node'."));
            GraphNode? n = ResolveNode(g, spec);
            if (n == null) return (g, null, McpToolResult.Error($"Node not found: {spec}"));
            if (!EditorNodeCommands.CanDeleteNode(n)) return (g, null, McpToolResult.Error($"'{n.Name}' is an editor-internal node and cannot be edited."));
            return (g, n, null);
        }

        private static McpToolResult HistoryStep(JsonObject a, bool undo)
        {
            int steps = Math.Clamp(a["steps"]?.GetValue<int>() ?? 1, 1, 100);
            int done = 0;
            for (int i = 0; i < steps; i++)
            {
                if (undo ? HistoryManager.UndoCount == 0 : HistoryManager.RedoCount == 0) break;
                if (undo) HistoryManager.Undo(); else HistoryManager.Redo();
                done++;
            }

            EditorNodeCommands.RefreshScene();
            return McpToolResult.Json(new JsonObject
            {
                [undo ? "undone" : "redone"] = done,
                ["undoAvailable"] = HistoryManager.UndoCount,
                ["redoAvailable"] = HistoryManager.RedoCount
            });
        }

        /// <summary>Converts a JSON value to <paramref name="t"/> (primitives, enums, strings, vectors, colors).</summary>
        internal static bool TryConvert(JsonNode? n, Type t, out object? value, out string error)
        {
            value = null;
            error = "";
            Type under = Nullable.GetUnderlyingType(t) ?? t;

            if (n == null)
            {
                if (!under.IsValueType || under != t) return true; // null for reference/nullable
                error = "null is not valid for this property.";
                return false;
            }

            try
            {
                if (under == typeof(bool)) { value = n.GetValue<bool>(); return true; }
                if (under == typeof(string)) { value = n is JsonValue sv && sv.TryGetValue(out string? s) ? s : n.ToJsonString(); return true; }

                if (under.IsEnum)
                {
                    if (n is JsonValue ev && ev.TryGetValue(out string? es))
                    {
                        if (Enum.TryParse(under, es, true, out object? parsed) && Enum.IsDefined(under, parsed!)) { value = parsed; return true; }
                        error = $"unknown value '{es}'. Options: {string.Join(", ", Enum.GetNames(under))}";
                        return false;
                    }

                    value = Enum.ToObject(under, n.GetValue<long>());
                    return true;
                }

                if (under == typeof(Vector2) || under == typeof(Vector3) || under == typeof(Vector4)
                    || under == typeof(Quaternion) || under == typeof(Color4))
                {
                    if (n is not JsonArray arr) { error = "expected an array of numbers."; return false; }
                    var f = arr.Select(x => x!.GetValue<float>()).ToArray();
                    int need = under == typeof(Vector2) ? 2 : under == typeof(Vector3) ? 3 : 4;
                    if (f.Length != need) { error = $"expected {need} numbers, got {f.Length}."; return false; }
                    value = under == typeof(Vector2) ? new Vector2(f[0], f[1])
                          : under == typeof(Vector3) ? new Vector3(f[0], f[1], f[2])
                          : under == typeof(Vector4) ? new Vector4(f[0], f[1], f[2], f[3])
                          : under == typeof(Quaternion) ? new Quaternion(f[0], f[1], f[2], f[3])
                          : new Color4(f[0], f[1], f[2], f[3]);
                    return true;
                }

                if (under.IsPrimitive || under == typeof(decimal))
                {
                    double d = n.GetValue<double>();
                    value = Convert.ChangeType(d, under, System.Globalization.CultureInfo.InvariantCulture);
                    return true;
                }

                error = $"unsupported type {under.Name}.";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
