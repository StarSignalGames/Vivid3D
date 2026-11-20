using System.Text.Json.Nodes;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.World;

namespace VirtualEditor.Mcp
{
    /// <summary>
    /// Transform tools for any node: move, rotate, scale, look_at, align/distribute, place on ground, copy another node's transform, reset, bounds.
    /// Every operation is one undo step (multi-node ops included).
    /// Conventions: Euler angles are degrees (node.EulerRotation convention). Forward is -Z. Y is up.
    /// </summary>
    public static partial class McpTools
    {
        private readonly record struct Tf(Vector3 Pos, Matrix4 Rot, Vector3 Scale);

        private static Tf Capture(GraphNode n) => new(n.LocalPosition, n.LocalRotation, n.LocalScale);

        private static JsonObject TransformJson(GraphNode n)
        {
            n.UpdateWorldTransform(Matrix4.Identity);
            return new JsonObject
            {
                ["node"] = n.Name,
                ["id"] = n.StableId,
                ["worldPosition"] = ToJson(n.WorldPosition),
                ["localPosition"] = ToJson(n.LocalPosition),
                ["localEulerRotation"] = ToJson(n.EulerRotation),
                ["localScale"] = ToJson(n.LocalScale),
                ["forward"] = ToJson(n.Forward)
            };
        }

        /// <summary>Records already-applied changes as a single undo step and refreshes the scene.</summary>
        private static void Commit(GameGraph graph, List<(GraphNode Node, Tf Old)> changes, string description)
        {
            var cmds = new List<NodeTransformCommand>();
            foreach (var (n, old) in changes)
            {
                n.UpdateWorldTransform(Matrix4.Identity);
                cmds.Add(new NodeTransformCommand(n, old.Pos, old.Rot, old.Scale, n.LocalPosition, n.LocalRotation, n.LocalScale, description));
            }

            if (cmds.Count == 1) HistoryManager.PushExecuted(cmds[0]);
            else if (cmds.Count > 1) HistoryManager.PushExecuted(new MultiNodeTransformCommand(cmds, description));
            EditorNodeCommands.RefreshScene(graph);
        }

        private static bool Vec(JsonNode? n, string name, out Vector3 v, out McpToolResult? err)
        {
            v = default;
            err = null;
            if (!TryConvert(n, typeof(Vector3), out object? o, out string e))
            {
                err = McpToolResult.Error($"{name}: {e}");
                return false;
            }

            v = (Vector3)o!;
            return true;
        }

        private static Matrix4 EulerMatrix(Vector3 degrees) =>
            Matrix4.CreateRotationX(MathHelper.DegreesToRadians(degrees.X))
            * Matrix4.CreateRotationY(MathHelper.DegreesToRadians(degrees.Y))
            * Matrix4.CreateRotationZ(MathHelper.DegreesToRadians(degrees.Z));

        /// <summary>World AABB of a node including descendants' static meshes; falls back to the node's world position when it has no mesh.</summary>
        private static bool TryWorldBounds(GraphNode root, out Vector3 min, out Vector3 max)
        {
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            bool any = false;

            void Walk(GraphNode x)
            {
                var sm = x.GetComponent<StaticMeshComponent>();
                if (sm != null)
                {
                    BoundingBox b = MeshPickUtility.ComputeStaticWorldBounds(sm);
                    if (b.Min.X <= b.Max.X && b.Min.Y <= b.Max.Y && b.Min.Z <= b.Max.Z)
                    {
                        lo = Vector3.ComponentMin(lo, b.Min);
                        hi = Vector3.ComponentMax(hi, b.Max);
                        any = true;
                    }
                }

                foreach (GraphNode c in x.GraphChildren) Walk(c);
            }

            Walk(root);
            if (!any)
            {
                lo = hi = root.WorldPosition;
            }

            min = lo;
            max = hi;
            return any;
        }

        private static void RegisterTransform(McpServer server)
        {
            server.Register(new McpTool
            {
                Name = "move_node",
                Description = "Move a node. Give 'delta' (relative) or 'to' (absolute) as [x,y,z]. space: 'world' (default), 'parent' (the node's local position axes) or 'self' (delta along the node's own rotated axes; delta only). Undoable.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "node": { "type": "string" },
                    "delta": { "type": "array", "items": { "type": "number" } },
                    "to": { "type": "array", "items": { "type": "number" } },
                    "space": { "type": "string", "enum": ["world", "parent", "self"] }
                  },
                  "required": ["node"]
                }
                """),
                Handler = a =>
                {
                    var (graph, node, err) = EditTarget(a);
                    if (node == null) return err!;
                    if (a["delta"] == null == (a["to"] == null)) return McpToolResult.Error("Provide exactly one of 'delta' or 'to'.");
                    string space = a["space"]?.GetValue<string>() ?? "world";
                    bool isDelta = a["delta"] != null;
                    if (!Vec(isDelta ? a["delta"] : a["to"], isDelta ? "delta" : "to", out Vector3 v, out McpToolResult? verr)) return verr!;

                    node.UpdateWorldTransform(Matrix4.Identity);
                    Tf old = Capture(node);
                    switch (space)
                    {
                        case "world":
                            EditorNodeCommands.ApplyWorldTransform(node, isDelta ? node.WorldPosition + v : v, node.WorldRotation);
                            break;
                        case "parent":
                            node.LocalPosition = isDelta ? node.LocalPosition + v : v;
                            break;
                        case "self":
                            if (!isDelta) return McpToolResult.Error("space 'self' only supports 'delta'.");
                            node.LocalPosition += Vector3.TransformVector(v, node.LocalRotation);
                            break;
                        default:
                            return McpToolResult.Error("space must be world, parent or self.");
                    }

                    Commit(graph!, new() { (node, old) }, "Move (MCP)");
                    return McpToolResult.Json(TransformJson(node));
                }
            });

            server.Register(new McpTool
            {
                Name = "rotate_node",
                Description = "Rotate a node. 'euler' = Euler degrees [x,y,z] applied as a relative rotation, or 'to' = absolute local Euler degrees. space (relative only): 'self' (default, about the node's own axes) or 'world' (about world axes). Undoable.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "node": { "type": "string" },
                    "euler": { "type": "array", "items": { "type": "number" }, "description": "Relative rotation, degrees [x,y,z]." },
                    "to": { "type": "array", "items": { "type": "number" }, "description": "Absolute local Euler degrees [x,y,z]." },
                    "space": { "type": "string", "enum": ["self", "world"] }
                  },
                  "required": ["node"]
                }
                """),
                Handler = a =>
                {
                    var (graph, node, err) = EditTarget(a);
                    if (node == null) return err!;
                    if (a["euler"] == null == (a["to"] == null)) return McpToolResult.Error("Provide exactly one of 'euler' or 'to'.");

                    node.UpdateWorldTransform(Matrix4.Identity);
                    Tf old = Capture(node);
                    if (a["to"] != null)
                    {
                        if (!Vec(a["to"], "to", out Vector3 abs, out McpToolResult? e1)) return e1!;
                        node.EulerRotation = abs;
                    }
                    else
                    {
                        if (!Vec(a["euler"], "euler", out Vector3 d, out McpToolResult? e2)) return e2!;
                        Matrix4 r = EulerMatrix(d);
                        string space = a["space"]?.GetValue<string>() ?? "self";
                        if (space == "self") node.LocalRotation = r * node.LocalRotation;
                        else if (space == "world") EditorNodeCommands.ApplyWorldTransform(node, node.WorldPosition, node.WorldRotation * r);
                        else return McpToolResult.Error("space must be self or world.");
                    }

                    Commit(graph!, new() { (node, old) }, "Rotate (MCP)");
                    return McpToolResult.Json(TransformJson(node));
                }
            });

            server.Register(new McpTool
            {
                Name = "scale_node",
                Description = "Scale a node. 'factor' multiplies the current scale (number = uniform, or [x,y,z]); 'to' sets the absolute local scale (number or [x,y,z]). Undoable.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "node": { "type": "string" },
                    "factor": { "description": "number or [x,y,z]" },
                    "to": { "description": "number or [x,y,z]" }
                  },
                  "required": ["node"]
                }
                """),
                Handler = a =>
                {
                    var (graph, node, err) = EditTarget(a);
                    if (node == null) return err!;
                    if (a["factor"] == null == (a["to"] == null)) return McpToolResult.Error("Provide exactly one of 'factor' or 'to'.");
                    bool isFactor = a["factor"] != null;
                    JsonNode src = (isFactor ? a["factor"] : a["to"])!;

                    Vector3 v;
                    if (src is JsonArray)
                    {
                        if (!Vec(src, isFactor ? "factor" : "to", out v, out McpToolResult? verr)) return verr!;
                    }
                    else
                    {
                        float f;
                        try { f = src.GetValue<float>(); }
                        catch { return McpToolResult.Error("Expected a number or [x,y,z]."); }
                        v = new Vector3(f);
                    }

                    Tf old = Capture(node);
                    node.LocalScale = isFactor ? node.LocalScale * v : v;
                    Commit(graph!, new() { (node, old) }, "Scale (MCP)");
                    return McpToolResult.Json(TransformJson(node));
                }
            });

            server.Register(new McpTool
            {
                Name = "look_at",
                Description = "Rotate a node so its forward (-Z) axis points at a target: another node (id/path/name) or a world point [x,y,z]. 'up' defaults to [0,1,0]. Position is unchanged. Undoable.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "node": { "type": "string" },
                    "target": { "description": "Node id/path/name, or [x,y,z] world point." },
                    "up": { "type": "array", "items": { "type": "number" } }
                  },
                  "required": ["node", "target"]
                }
                """),
                Handler = a =>
                {
                    var (graph, node, err) = EditTarget(a);
                    if (node == null) return err!;

                    Vector3 point;
                    if (a["target"] is JsonArray)
                    {
                        if (!Vec(a["target"], "target", out point, out McpToolResult? e1)) return e1!;
                    }
                    else
                    {
                        string? spec = a["target"]?.GetValue<string>();
                        GraphNode? t = string.IsNullOrWhiteSpace(spec) ? null : ResolveNode(graph!, spec);
                        if (t == null) return McpToolResult.Error($"Target not found: {spec}");
                        t.UpdateWorldTransform(Matrix4.Identity);
                        point = t.WorldPosition;
                    }

                    Vector3 up = Vector3.UnitY;
                    if (a["up"] != null && !Vec(a["up"], "up", out up, out McpToolResult? e2)) return e2!;

                    node.UpdateWorldTransform(Matrix4.Identity);
                    Vector3 dir = point - node.WorldPosition;
                    if (dir.LengthSquared < 1e-10f) return McpToolResult.Error("Target is at the node's position.");
                    dir.Normalize();

                    Vector3 z = -dir;
                    Vector3 x = Vector3.Cross(up, z);
                    if (x.LengthSquared < 1e-8f) x = Vector3.Cross(Vector3.UnitX, z); // up parallel to dir
                    x.Normalize();
                    Vector3 y = Vector3.Cross(z, x);
                    var rot = new Matrix4(new Vector4(x, 0), new Vector4(y, 0), new Vector4(z, 0), Vector4.UnitW);

                    Tf old = Capture(node);
                    EditorNodeCommands.ApplyWorldTransform(node, node.WorldPosition, rot);
                    Commit(graph!, new() { (node, old) }, "Look At (MCP)");
                    return McpToolResult.Json(TransformJson(node));
                }
            });

            server.Register(new McpTool
            {
                Name = "align_nodes",
                Description = "Align or distribute several nodes along a world axis using their world bounds (mesh AABBs incl. children; point nodes use their position). " +
                              "mode: 'min', 'center' or 'max' aligns all nodes to the group's min/center/max (or to 'value' if given); 'distribute' spaces centers evenly between the outermost two (needs 3+ nodes). One undo step.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "nodes": { "type": "array", "items": { "type": "string" } },
                    "axis": { "type": "string", "enum": ["x", "y", "z"] },
                    "mode": { "type": "string", "enum": ["min", "center", "max", "distribute"] },
                    "value": { "type": "number", "description": "Optional world coordinate to align to (min/center/max modes)." }
                  },
                  "required": ["nodes", "axis", "mode"]
                }
                """),
                Handler = a =>
                {
                    var (graph, err) = EditableGraph();
                    if (graph == null) return err!;

                    var nodes = new List<GraphNode>();
                    foreach (JsonNode? item in (a["nodes"] as JsonArray) ?? new JsonArray())
                    {
                        string? spec = item?.GetValue<string>();
                        GraphNode? n = spec == null ? null : ResolveNode(graph, spec);
                        if (n == null) return McpToolResult.Error($"Node not found: {spec}");
                        if (!EditorNodeCommands.CanDeleteNode(n)) return McpToolResult.Error($"'{n.Name}' is editor-internal.");
                        nodes.Add(n);
                    }

                    if (nodes.Count < 2) return McpToolResult.Error("Need at least 2 nodes.");

                    int axis = (a["axis"]?.GetValue<string>() ?? "").ToLowerInvariant() switch { "x" => 0, "y" => 1, "z" => 2, _ => -1 };
                    if (axis < 0) return McpToolResult.Error("axis must be x, y or z.");
                    string mode = a["mode"]?.GetValue<string>() ?? "";

                    foreach (GraphNode n in nodes) n.UpdateWorldTransform(Matrix4.Identity);
                    var info = nodes.Select(n =>
                    {
                        TryWorldBounds(n, out Vector3 lo, out Vector3 hi);
                        return (Node: n, Min: lo[axis], Max: hi[axis], Center: (lo[axis] + hi[axis]) * 0.5f);
                    }).ToList();

                    var targets = new Dictionary<GraphNode, float>(); // desired shift of each node along the axis
                    if (mode == "distribute")
                    {
                        if (nodes.Count < 3) return McpToolResult.Error("distribute needs at least 3 nodes.");
                        var sorted = info.OrderBy(i => i.Center).ToList();
                        float first = sorted[0].Center, last = sorted[^1].Center;
                        for (int i = 0; i < sorted.Count; i++)
                            targets[sorted[i].Node] = first + (last - first) * i / (sorted.Count - 1) - sorted[i].Center;
                    }
                    else if (mode is "min" or "center" or "max")
                    {
                        float groupMin = info.Min(i => i.Min), groupMax = info.Max(i => i.Max);
                        float goal = a["value"] != null ? a["value"]!.GetValue<float>()
                            : mode == "min" ? groupMin : mode == "max" ? groupMax : (groupMin + groupMax) * 0.5f;
                        foreach (var i in info)
                        {
                            float cur = mode == "min" ? i.Min : mode == "max" ? i.Max : i.Center;
                            targets[i.Node] = goal - cur;
                        }
                    }
                    else
                    {
                        return McpToolResult.Error("mode must be min, center, max or distribute.");
                    }

                    var changes = new List<(GraphNode, Tf)>();
                    foreach (var (n, shift) in targets)
                    {
                        if (MathF.Abs(shift) < 1e-6f) continue;
                        Tf old = Capture(n);
                        Vector3 p = n.WorldPosition;
                        p[axis] += shift;
                        EditorNodeCommands.ApplyWorldTransform(n, p, n.WorldRotation);
                        changes.Add((n, old));
                    }

                    if (changes.Count > 0) Commit(graph, changes, $"Align {mode} (MCP)");
                    var arr = new JsonArray();
                    foreach (GraphNode n in nodes) arr.Add(TransformJson(n));
                    return McpToolResult.Json(new JsonObject { ["moved"] = changes.Count, ["nodes"] = arr });
                }
            });

            server.Register(new McpTool
            {
                Name = "place_on_ground",
                Description = "Drop a node onto a ground height (world Y, default 0). mode 'bounds' (default) rests the bottom of its mesh bounds on the ground; 'pivot' puts its pivot at that height. Undoable.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "node": { "type": "string" },
                    "mode": { "type": "string", "enum": ["bounds", "pivot"] },
                    "groundY": { "type": "number" }
                  },
                  "required": ["node"]
                }
                """),
                Handler = a =>
                {
                    var (graph, node, err) = EditTarget(a);
                    if (node == null) return err!;
                    string mode = a["mode"]?.GetValue<string>() ?? "bounds";
                    float ground = a["groundY"]?.GetValue<float>() ?? 0f;

                    node.UpdateWorldTransform(Matrix4.Identity);
                    Tf old = Capture(node);
                    Vector3 p = node.WorldPosition;
                    if (mode == "pivot")
                    {
                        p.Y = ground;
                    }
                    else
                    {
                        TryWorldBounds(node, out Vector3 lo, out _);
                        p.Y += ground - lo.Y;
                    }

                    EditorNodeCommands.ApplyWorldTransform(node, p, node.WorldRotation);
                    Commit(graph!, new() { (node, old) }, "Place On Ground (MCP)");
                    return McpToolResult.Json(TransformJson(node));
                }
            });

            server.Register(new McpTool
            {
                Name = "align_to_node",
                Description = "Copy another node's world transform onto this node. Choose parts: position, rotation (both default true), scale (local scale, default false). Optional 'offset' [x,y,z] in world space added to the position. Undoable.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "node": { "type": "string" },
                    "target": { "type": "string" },
                    "position": { "type": "boolean" },
                    "rotation": { "type": "boolean" },
                    "scale": { "type": "boolean" },
                    "offset": { "type": "array", "items": { "type": "number" } }
                  },
                  "required": ["node", "target"]
                }
                """),
                Handler = a =>
                {
                    var (graph, node, err) = EditTarget(a);
                    if (node == null) return err!;
                    string? spec = a["target"]?.GetValue<string>();
                    GraphNode? t = string.IsNullOrWhiteSpace(spec) ? null : ResolveNode(graph!, spec);
                    if (t == null) return McpToolResult.Error($"Target not found: {spec}");
                    if (ReferenceEquals(t, node)) return McpToolResult.Error("Target is the same node.");

                    bool pos = a["position"]?.GetValue<bool>() ?? true;
                    bool rot = a["rotation"]?.GetValue<bool>() ?? true;
                    bool scl = a["scale"]?.GetValue<bool>() ?? false;
                    Vector3 offset = Vector3.Zero;
                    if (a["offset"] != null && !Vec(a["offset"], "offset", out offset, out McpToolResult? oerr)) return oerr!;

                    node.UpdateWorldTransform(Matrix4.Identity);
                    t.UpdateWorldTransform(Matrix4.Identity);
                    Tf old = Capture(node);
                    if (scl) node.LocalScale = t.LocalScale;
                    EditorNodeCommands.ApplyWorldTransform(
                        node,
                        pos ? t.WorldPosition + offset : node.WorldPosition,
                        rot ? t.WorldRotation : node.WorldRotation);
                    Commit(graph!, new() { (node, old) }, "Align To Node (MCP)");
                    return McpToolResult.Json(TransformJson(node));
                }
            });

            server.Register(new McpTool
            {
                Name = "reset_transform",
                Description = "Reset a node's transform parts to identity (position 0, rotation 0, scale 1). parts: any of 'position', 'rotation', 'scale'; default all. Undoable.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "node": { "type": "string" },
                    "parts": { "type": "array", "items": { "type": "string", "enum": ["position", "rotation", "scale"] } }
                  },
                  "required": ["node"]
                }
                """),
                Handler = a =>
                {
                    var (graph, node, err) = EditTarget(a);
                    if (node == null) return err!;
                    var parts = (a["parts"] as JsonArray)?.Select(p => p!.GetValue<string>()).ToHashSet() ?? new HashSet<string> { "position", "rotation", "scale" };

                    Tf old = Capture(node);
                    if (parts.Contains("position")) node.LocalPosition = Vector3.Zero;
                    if (parts.Contains("rotation")) node.EulerRotation = Vector3.Zero;
                    if (parts.Contains("scale")) node.LocalScale = Vector3.One;
                    Commit(graph!, new() { (node, old) }, "Reset Transform (MCP)");
                    return McpToolResult.Json(TransformJson(node));
                }
            });

            server.Register(new McpTool
            {
                Name = "get_bounds",
                Description = "World-space bounds of a node (its mesh and all descendants' meshes): min, max, center, size. 'fromMesh' is false for nodes without meshes (then bounds collapse to the position). Read-only; use it to place things next to each other.",
                InputSchema = Schema("""{ "type": "object", "properties": { "node": { "type": "string" } }, "required": ["node"] }"""),
                Handler = a =>
                {
                    GameGraph? graph = EditorGlobals.CurrentGraph;
                    if (graph == null) return McpToolResult.Error("No scene is loaded (open a project first).");
                    string? spec = a["node"]?.GetValue<string>();
                    GraphNode? n = string.IsNullOrWhiteSpace(spec) ? null : ResolveNode(graph, spec);
                    if (n == null) return McpToolResult.Error($"Node not found: {spec}");

                    n.UpdateWorldTransform(Matrix4.Identity);
                    bool mesh = TryWorldBounds(n, out Vector3 lo, out Vector3 hi);
                    return McpToolResult.Json(new JsonObject
                    {
                        ["node"] = n.Name,
                        ["fromMesh"] = mesh,
                        ["min"] = ToJson(lo),
                        ["max"] = ToJson(hi),
                        ["center"] = ToJson((lo + hi) * 0.5f),
                        ["size"] = ToJson(hi - lo)
                    });
                }
            });
        }
    }
}
