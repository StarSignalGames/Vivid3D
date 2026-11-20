using System.Reflection;
using System.Text.Json.Nodes;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.Scripting;
using Vivid3D.States;
using Vivid3D.World;
using VirtualEditor.UI;

namespace VirtualEditor.Mcp
{
    /// <summary>Undoable attach/detach of a NodeLogic / NodeInteraction / NodeComponent on a node.</summary>
    internal sealed class ScriptAttachCommand : ICommand
    {
        private readonly GraphNode _node;
        private readonly object _script;
        private readonly bool _attach;
        private readonly bool _enableInteractionFlag;
        private bool? _prevInteractionFlag;

        public string Description { get; }

        public ScriptAttachCommand(GraphNode node, object script, bool attach, bool enableInteractionFlag)
        {
            _node = node;
            _script = script;
            _attach = attach;
            _enableInteractionFlag = enableInteractionFlag;
            Description = $"{(attach ? "Attach" : "Detach")} {script.GetType().Name} (MCP)";
        }

        public void Execute() => Apply(_attach);

        public void Undo() => Apply(!_attach);

        private void Apply(bool attach)
        {
            switch (_script)
            {
                case NodeLogic l:
                    if (attach) _node.AddLogic(l); else _node.RemoveLogic(l);
                    break;
                case NodeInteraction ix:
                    if (attach)
                    {
                        if (_enableInteractionFlag && !_node.Interaction)
                        {
                            _prevInteractionFlag = _node.Interaction;
                            _node.Interaction = true;
                        }

                        _node.AddInteraction(ix);
                    }
                    else
                    {
                        _node.RemoveInteraction(ix);
                        if (_prevInteractionFlag.HasValue)
                        {
                            _node.Interaction = _prevInteractionFlag.Value;
                            _prevInteractionFlag = null;
                        }
                    }

                    break;
                case NodeComponent c:
                    if (attach) _node.AddComponent(c); else _node.RemoveComponent(c);
                    break;
            }

            EditorNodeCommands.RefreshScene(_node.Graph);
        }
    }

    /// <summary>Script tools: list_scripts, attach_script, detach_script, invoke_interaction.</summary>
    public static partial class McpTools
    {
        private static string ScriptKind(Type t)
        {
            if (typeof(GameNode).IsAssignableFrom(t)) return "GameNode";
            if (typeof(GraphNode).IsAssignableFrom(t)) return "GraphNode";
            if (typeof(NodeInteraction).IsAssignableFrom(t)) return "NodeInteraction";
            if (typeof(NodeLogic).IsAssignableFrom(t)) return "NodeLogic";
            if (typeof(GameComponent).IsAssignableFrom(t)) return "GameComponent";
            if (typeof(NodeComponent).IsAssignableFrom(t)) return "NodeComponent";
            if (typeof(State).IsAssignableFrom(t)) return "State";
            return "";
        }

        private static IEnumerable<Type> ProjectScriptTypes()
        {
            Type?[] types;
            try { types = ScriptManager.Instance.CurrentAssembly?.GetTypes() ?? Array.Empty<Type>(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types; }

            foreach (Type? t in types)
            {
                if (t == null || !t.IsPublic || t.IsAbstract || t.IsGenericTypeDefinition) continue;
                if (ScriptKind(t).Length == 0) continue;
                if (t.GetConstructor(Type.EmptyTypes) == null) continue;
                yield return t;
            }
        }

        private static string? ScriptFileFor(string typeName)
        {
            ScriptManager sm = ScriptManager.Instance;
            string? f = sm.LastCompiledFiles.FirstOrDefault(p => string.Equals(Path.GetFileNameWithoutExtension(p), typeName, StringComparison.OrdinalIgnoreCase));
            if (f == null) return null;
            string root = sm.ScriptsDirectory ?? "";
            return (root.Length > 0 ? Path.GetRelativePath(root, f) : f).Replace('\\', '/');
        }

        /// <summary>Sets simple properties on a freshly created script object from a JSON map. Returns error strings.</summary>
        private static List<string> ApplyValues(object target, JsonObject? values)
        {
            var errors = new List<string>();
            if (values == null) return errors;
            var props = target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanWrite && p.SetMethod!.IsPublic && p.GetIndexParameters().Length == 0 && IsSimple(p.PropertyType)).ToList();
            foreach (var kv in values)
            {
                PropertyInfo? p = props.FirstOrDefault(x => string.Equals(x.Name, kv.Key, StringComparison.OrdinalIgnoreCase));
                if (p == null) { errors.Add($"{kv.Key}: no such simple writable property on {target.GetType().Name}."); continue; }
                if (!TryConvert(kv.Value, p.PropertyType, out object? v, out string e)) { errors.Add($"{p.Name}: {e}"); continue; }
                try { p.SetValue(target, v); } catch (Exception ex) { errors.Add($"{p.Name}: {(ex.InnerException ?? ex).Message}"); }
            }

            return errors;
        }

        private static void RegisterScripts(McpServer server)
        {
            server.Register(new McpTool
            {
                Name = "list_scripts",
                Description = "Script classes in the project's compiled scripts that can be placed in a scene, by kind: GameNode/GraphNode (become scene nodes), NodeInteraction (attach to a node: Clicked/Used/Entered/Left), " +
                              "NodeLogic (attach to a node: OnInit/OnPlay/OnUpdate), GameComponent/NodeComponent (attach to a node as a component), State (game states; not attachable). " +
                              "Each entry lists its source file and public simple properties. Scripts are compiled when the 3D Scene Editor opens (the list is empty on the hub: open_editor first); call recompile_scripts if it is stale.",
                Handler = _ =>
                {
                    var arr = new JsonArray();
                    foreach (Type t in ProjectScriptTypes().OrderBy(x => ScriptKind(x)).ThenBy(x => x.Name, StringComparer.Ordinal))
                    {
                        string kind = ScriptKind(t);
                        var props = new JsonArray();
                        foreach (PropertyInfo p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                        {
                            if (!p.CanRead || p.GetIndexParameters().Length > 0 || !IsSimple(p.PropertyType)) continue;
                            props.Add($"{p.Name}:{(Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType).Name}");
                        }

                        arr.Add(new JsonObject
                        {
                            ["name"] = t.Name,
                            ["kind"] = kind,
                            ["base"] = t.BaseType?.Name,
                            ["usage"] = kind is "GameNode" or "GraphNode" ? "attach_script creates a scene node"
                                : kind == "State" ? "game state (not attachable here)"
                                : "attach_script attaches it to an existing node (pass 'node')",
                            ["file"] = ScriptFileFor(t.Name),
                            ["properties"] = props
                        });
                    }

                    ScriptManager sm = ScriptManager.Instance;
                    return McpToolResult.Json(new JsonObject
                    {
                        ["compileOk"] = string.IsNullOrEmpty(sm.LastCompilationError),
                        ["error"] = string.IsNullOrEmpty(sm.LastCompilationError) ? null : sm.LastCompilationError,
                        ["count"] = arr.Count,
                        ["scripts"] = arr
                    });
                }
            });

            server.Register(new McpTool
            {
                Name = "attach_script",
                Description =
                    "Put a project script into the scene according to its type, like dropping it in the editor. 'script' = class name (= file name without .cs) or a .cs/.rl path. " +
                    "GameNode/GraphNode scripts become a new scene node (position/rotation/scale/name/parent optional; default spawn is in front of the editor camera). " +
                    "NodeInteraction / NodeLogic / GameComponent / NodeComponent scripts attach to the existing 'node' you name (NodeInteraction also switches the node's Interaction flag on so it is aimable). " +
                    "'values' sets the script's public properties ({Amount:2, Axis:'Y'}). Recompiles the project scripts first (recompile=false to skip) and fails with the compiler errors if they do not compile. Undoable (GameComponent on a plain node can need upgrade:true, which is not undoable).",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "script": { "type": "string", "description": "Class name or script path." },
                    "node": { "type": "string", "description": "Target node (id/path/name) for NodeInteraction/NodeLogic/components." },
                    "name": { "type": "string", "description": "Name for a created scene node." },
                    "position": { "type": "array", "items": { "type": "number" } },
                    "rotation": { "type": "array", "items": { "type": "number" } },
                    "scale": { "type": "array", "items": { "type": "number" } },
                    "parent": { "type": "string" },
                    "values": { "type": "object", "description": "Public simple properties to set on the script instance." },
                    "recompile": { "type": "boolean", "description": "Recompile project scripts first (default true)." },
                    "upgrade": { "type": "boolean", "description": "GameComponent on a non-GameNode target: replace the node with a GameNode copy (editor behaviour; not undoable)." }
                  },
                  "required": ["script"]
                }
                """),
                Handler = AttachScript
            });

            server.Register(new McpTool
            {
                Name = "detach_script",
                Description = "Remove an attached NodeInteraction / NodeLogic / component script (by class name) from a node. all=true removes every match. To remove a scene node use delete_node. Undoable.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "node": { "type": "string" },
                    "script": { "type": "string", "description": "Class name of the attached script." },
                    "all": { "type": "boolean" }
                  },
                  "required": ["node", "script"]
                }
                """),
                Handler = a =>
                {
                    var (graph, node, err) = EditTarget(a);
                    if (node == null) return err!;
                    string cls = a["script"]?.GetValue<string>() ?? "";
                    bool all = a["all"]?.GetValue<bool>() ?? false;
                    bool Is(object o) => string.Equals(o.GetType().Name, cls, StringComparison.OrdinalIgnoreCase);

                    var found = new List<object>();
                    found.AddRange(node.Interactions.Where(Is));
                    found.AddRange(node.Logics.Where(Is));
                    found.AddRange(node.Components.Where(Is));
                    if (found.Count == 0)
                    {
                        string have = string.Join(", ", node.Interactions.Select(i => i.GetType().Name)
                            .Concat(node.Logics.Select(l => l.GetType().Name)).Concat(node.Components.Select(c => c.GetType().Name)));
                        return McpToolResult.Error($"'{cls}' is not attached to {node.Name}. Attached: {(have.Length == 0 ? "(none)" : have)}");
                    }

                    foreach (object o in all ? found : found.Take(1))
                        HistoryManager.Push(new ScriptAttachCommand(node, o, attach: false, enableInteractionFlag: false));
                    return McpToolResult.Json(NodeBrief(node, 0, 0));
                }
            });

            server.Register(new McpTool
            {
                Name = "invoke_interaction",
                Description = "Fire interaction callbacks on a node's NodeInteraction scripts to test them without aiming/walking: mode click (Clicked on all), use (Used on the first), doubleclick, entered, left. " +
                              "Callbacks run immediately; per-frame UpdateInteraction only runs while the scene is playing (use play start first when the script animates over time).",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "node": { "type": "string" },
                    "mode": { "type": "string", "enum": ["click", "use", "doubleclick", "entered", "left"] }
                  },
                  "required": ["node", "mode"]
                }
                """),
                Handler = a =>
                {
                    GameGraph? graph = EditorGlobals.CurrentGraph;
                    if (graph == null) return McpToolResult.Error("No scene is loaded (open the 3D Scene Editor first).");
                    string? spec = a["node"]?.GetValue<string>();
                    GraphNode? n = string.IsNullOrWhiteSpace(spec) ? null : ResolveNode(graph, spec);
                    if (n == null) return McpToolResult.Error($"Node not found: {spec}");
                    if (n.Interactions.Count == 0) return McpToolResult.Error($"{n.Name} has no NodeInteraction scripts (it, or an ancestor, must have one).");

                    string mode = a["mode"]?.GetValue<string>() ?? "click";
                    switch (mode)
                    {
                        case "click": NodeInteractionSystem.InvokeClicked(n); break;
                        case "use": NodeInteractionSystem.InvokeFirstUsed(n); break;
                        case "doubleclick": NodeInteractionSystem.InvokeFirstDoubleClicked(n); break;
                        case "entered": NodeInteractionSystem.InvokeEntered(n); break;
                        case "left": NodeInteractionSystem.InvokeLeft(n); break;
                        default: return McpToolResult.Error("mode must be click, use, doubleclick, entered or left.");
                    }

                    return McpToolResult.Json(new JsonObject
                    {
                        ["invoked"] = mode,
                        ["node"] = n.Name,
                        ["interactions"] = new JsonArray(n.Interactions.Select(i => (JsonNode)i.GetType().Name).ToArray()),
                        ["note"] = "Check 'console' for script output and node_detail/screenshot for the effect."
                    });
                }
            });
        }

        private static McpToolResult AttachScript(JsonObject a)
        {
            var (graph, err) = EditableGraph();
            if (graph == null) return err!;

            string spec = (a["script"]?.GetValue<string>() ?? "").Trim();
            if (spec.Length == 0) return McpToolResult.Error("Missing 'script'.");
            bool isPath = spec.Contains('/') || spec.Contains('\\') || Path.HasExtension(spec);
            string cls = isPath ? Path.GetFileNameWithoutExtension(spec) : spec;
            bool isRl = isPath && string.Equals(Path.GetExtension(spec), ".rl", StringComparison.OrdinalIgnoreCase);

            // Resolve the script instance.
            object? script = null;
            GameNodeDropHelper.DropResult? rl = null;
            if (isRl)
            {
                string full = Path.IsPathRooted(spec) ? spec : Path.Combine(ProjectInfo.CurrentProjectPath, spec);
                rl = GameNodeDropHelper.TryCreateGraphNodeFromScript(full);
                if (!rl.Value.Success) rl = GameNodeDropHelper.TryCreateInteractionFromScript(full);
                if (!rl.Value.Success) rl = GameNodeDropHelper.TryCreateComponentFromScript(full);
                if (!rl.Value.Success) return McpToolResult.Error($"Resonance script could not be attached: {rl.Value.Error}");
                script = (object?)rl.Value.Node ?? rl.Value.Interaction ?? (object?)rl.Value.Component;
            }
            else
            {
                if (a["recompile"]?.GetValue<bool>() ?? true)
                {
                    ScriptManager.Instance.Recompile();
                    if (!string.IsNullOrWhiteSpace(ScriptManager.Instance.LastCompilationError))
                        return McpToolResult.Error("Script compilation failed. Fix these errors first:\n" + ScriptManager.Instance.LastCompilationError);
                }

                Type? t = ScriptManager.Instance.GetScriptType(cls);
                if (t == null || ScriptKind(t).Length == 0)
                {
                    string have = string.Join(", ", ProjectScriptTypes().Select(x => x.Name).Take(60));
                    return McpToolResult.Error($"No attachable script class '{cls}' in the compiled project scripts. The class name must match what you pass (and the file name). Available: {(have.Length == 0 ? "(none)" : have)}");
                }

                try { script = Activator.CreateInstance(t); }
                catch (Exception ex) { return McpToolResult.Error($"Could not create '{cls}': {(ex.InnerException ?? ex).Message}"); }
            }

            if (script == null) return McpToolResult.Error("Could not create the script instance.");
            var notes = new JsonArray();
            List<string> valueErrors = ApplyValues(script, a["values"] as JsonObject);
            // Do not half-apply: a bad value name/type means nothing is attached (the instance is simply discarded).
            if (valueErrors.Count > 0)
                return McpToolResult.Error("Nothing was attached. Invalid 'values':\n" + string.Join("\n", valueErrors));

            // Scene node scripts.
            if (script is GraphNode newNode)
            {
                newNode.Name = a["name"]?.GetValue<string>() is { Length: > 0 } nm ? nm : cls;
                Vector3 pos = EditorSceneSpawn.GetDefaultSpawnPosition(false);
                foreach (string key in new[] { "position", "rotation", "scale" })
                {
                    if (a[key] == null) continue;
                    if (!TryConvert(a[key], typeof(Vector3), out object? tv, out string terr)) return McpToolResult.Error($"{key}: {terr}");
                    if (key == "position") pos = (Vector3)tv!;
                    else if (key == "rotation") newNode.EulerRotation = (Vector3)tv!;
                    else newNode.LocalScale = (Vector3)tv!;
                }

                GraphNode? parent = null;
                string? parentSpec = a["parent"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(parentSpec))
                {
                    parent = ResolveNode(graph, parentSpec);
                    if (parent == null) return McpToolResult.Error($"Parent not found: {parentSpec}");
                }

                if (newNode is GameNode gn && !isRl)
                {
                    try { gn.OnInit(); gn.OnPlacedInEditor(); }
                    catch (Exception ex) { return McpToolResult.Error($"OnInit()/OnPlacedInEditor() threw for '{cls}': {ex.Message}"); }
                }

                newNode.LocalPosition = pos;
                if (newNode is GameNode placed) placed.OnPositionedInEditor();
                EditorNodeCommands.AddCreatedNode(newNode, parent);
                notes.Add("Created a scene node from the script (undoable).");
                return McpToolResult.Json(new JsonObject { ["kind"] = ScriptKind(newNode.GetType()), ["script"] = cls, ["node"] = NodeBrief(newNode, 0, 0), ["notes"] = notes });
            }

            // Attachable scripts need a target node.
            string? nodeSpec = a["node"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(nodeSpec))
                return McpToolResult.Error($"'{cls}' is a {ScriptKind(script.GetType())}: it attaches to a node. Pass 'node' (id/path/name).");
            GraphNode? target = ResolveNode(graph, nodeSpec);
            if (target == null) return McpToolResult.Error($"Node not found: {nodeSpec}");
            if (!EditorNodeCommands.CanDeleteNode(target)) return McpToolResult.Error($"'{target.Name}' is an editor-internal node.");

            string kind = ScriptKind(script.GetType());
            switch (script)
            {
                case NodeInteraction ix:
                    ix.Name = cls;
                    HistoryManager.Push(new ScriptAttachCommand(target, ix, attach: true, enableInteractionFlag: true));
                    notes.Add("Node.Interaction is on, so the node is aimable. Clicked()/Used() fire while PLAYING when the player aims at it (screen center) within InteractionRange (default 3) and presses Interact (E); Entered()/Left() need a CollisionBoxNode with Interaction on (see the skill's node-interactions reference). Use invoke_interaction to test.");
                    break;
                case NodeLogic logic:
                    logic.Name = cls;
                    HistoryManager.Push(new ScriptAttachCommand(target, logic, attach: true, enableInteractionFlag: false));
                    break;
                case NodeComponent comp:
                    comp.Name = cls;
                    if (comp is GameComponent && target is not GameNode)
                    {
                        if (!(a["upgrade"]?.GetValue<bool>() ?? false))
                            return McpToolResult.Error($"'{cls}' is a GameComponent and '{target.Name}' is a plain {target.GetType().Name}: GameComponent.Node needs a GameNode owner. Pass upgrade:true to convert the node to a GameNode (the editor does the same on drop; not undoable, the node object is replaced), or use a GameNode target.");
                        target = ISceneGraph.UpgradeToGameNode(target);
                        notes.Add($"Node upgraded to GameNode (new id {target.StableId}); that step is not undoable.");
                    }

                    HistoryManager.Push(new ScriptAttachCommand(target, comp, attach: true, enableInteractionFlag: false));
                    break;
                default:
                    return McpToolResult.Error($"'{cls}' ({kind}) cannot be attached to a node.");
            }

            EditorGlobals.SetSelection(target, target, pinPropertyTarget: false);
            GlobalWindows.Properties?.ForceRefresh();
            return McpToolResult.Json(new JsonObject { ["kind"] = kind, ["script"] = cls, ["node"] = NodeBrief(target, 0, 0), ["notes"] = notes });
        }
    }
}
