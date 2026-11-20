using System.Reflection;
using System.Text.Json.Nodes;
using OpenTK.Mathematics;
using Vivid3D.Core;
using Vivid3D.UI;
using Vivid3D.World;

namespace VirtualEditor.Mcp
{
    /// <summary>Read-only scene inspection tools: scene_summary, node_detail, get_selection.</summary>
    public static partial class McpTools
    {
        private static void RegisterScene(McpServer server)
        {
            server.Register(new McpTool
            {
                Name = "scene_summary",
                Description = "Scene hierarchy overview. Each node: name, id (StableId), path, type, visible/active, component type names, child count. " +
                              "Inspect progressively: start shallow (depth 1-2), then pass 'root' (id, path like scene/A/B, or name) to drill in.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "root": { "type": "string", "description": "Node id, path (scene/...) or name to start from. Omit for the scene roots." },
                    "depth": { "type": "integer", "description": "Levels of children to include (default 2, max 8)." },
                    "maxChildren": { "type": "integer", "description": "Max children listed per node (default 50)." }
                  }
                }
                """),
                Handler = a =>
                {
                    GameGraph? graph = EditorGlobals.CurrentGraph;
                    if (graph == null) return McpToolResult.Error("No scene is loaded (open a project first).");

                    int depth = Math.Clamp(a["depth"]?.GetValue<int>() ?? 2, 0, 8);
                    int max = Math.Clamp(a["maxChildren"]?.GetValue<int>() ?? 50, 1, 1000);
                    string? rootSpec = a["root"]?.GetValue<string>();

                    if (!string.IsNullOrWhiteSpace(rootSpec))
                    {
                        GraphNode? root = ResolveNode(graph, rootSpec);
                        if (root == null) return McpToolResult.Error($"Node not found: {rootSpec}");
                        return McpToolResult.Json(NodeBrief(root, depth, max));
                    }

                    var arr = new JsonArray();
                    int listed = 0, total = 0;
                    foreach (GraphNode r in graph.Roots)
                    {
                        if (IsEditorHidden(r)) continue;
                        total++;
                        if (listed++ < max) arr.Add(NodeBrief(r, depth - 1, max));
                    }

                    var o = new JsonObject
                    {
                        ["runMode"] = ProjectInfo.CurrentRunMode.ToString(),
                        ["rootCount"] = total,
                        ["roots"] = arr
                    };
                    if (total > listed || total > max) o["truncatedRoots"] = Math.Max(0, total - max);
                    return McpToolResult.Json(o);
                }
            });

            server.Register(new McpTool
            {
                Name = "node_detail",
                Description = "Full detail for one node: transform (local + world), editor-visible simple properties, and each component with its simple properties. " +
                              "Complex-typed properties are omitted; use exec_csharp (when available) for those.",
                InputSchema = Schema("""
                {
                  "type": "object",
                  "properties": {
                    "node": { "type": "string", "description": "Node id (StableId), path (scene/...) or name." },
                    "filter": { "type": "string", "description": "Only include properties whose name contains this text (case-insensitive)." }
                  },
                  "required": ["node"]
                }
                """),
                Handler = a =>
                {
                    GameGraph? graph = EditorGlobals.CurrentGraph;
                    if (graph == null) return McpToolResult.Error("No scene is loaded (open a project first).");

                    string? spec = a["node"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(spec)) return McpToolResult.Error("Missing 'node'.");
                    GraphNode? node = ResolveNode(graph, spec);
                    if (node == null) return McpToolResult.Error($"Node not found: {spec}");

                    string? filter = a["filter"]?.GetValue<string>();
                    var o = NodeBrief(node, 0, 0);
                    o["parent"] = (node.Parent as GraphNode)?.StableId;

                    var tf = new JsonObject
                    {
                        ["localPosition"] = ToJson(node.LocalPosition),
                        ["localEulerRotation"] = ToJson(node.EulerRotation),
                        ["localScale"] = ToJson(node.LocalScale)
                    };
                    try { tf["worldPosition"] = ToJson(node.WorldPosition); } catch { /* not computed yet */ }
                    o["transform"] = tf;

                    o["properties"] = ReadProps(node, isComponent: false, filter);

                    var comps = new JsonArray();
                    foreach (NodeComponent c in node.Components)
                    {
                        comps.Add(new JsonObject
                        {
                            ["type"] = c.GetType().Name,
                            ["name"] = c.Name,
                            ["properties"] = ReadProps(c, isComponent: true, filter)
                        });
                    }

                    o["components"] = comps;

                    // Script attachments that are not scene children: NodeInteraction (Clicked/Used/Entered/Left) and NodeLogic.
                    var ixs = new JsonArray();
                    foreach (NodeInteraction ix in node.Interactions)
                    {
                        ixs.Add(new JsonObject { ["type"] = ix.GetType().Name, ["name"] = ix.Name, ["active"] = ix.IsActive, ["properties"] = ReadProps(ix, isComponent: true, filter) });
                    }

                    var logics = new JsonArray();
                    foreach (NodeLogic lg in node.Logics)
                    {
                        logics.Add(new JsonObject { ["type"] = lg.GetType().Name, ["name"] = lg.Name, ["active"] = lg.IsActive, ["properties"] = ReadProps(lg, isComponent: true, filter) });
                    }

                    o["interactions"] = ixs;
                    o["logics"] = logics;
                    return McpToolResult.Json(o);
                }
            });

            server.Register(new McpTool
            {
                Name = "get_selection",
                Description = "Nodes currently selected in the editor.",
                Handler = _ =>
                {
                    var arr = new JsonArray();
                    foreach (GraphNode n in EditorGlobals.SelectedNodes)
                        arr.Add(NodeBrief(n, 0, 0));
                    return McpToolResult.Json(new JsonObject { ["count"] = arr.Count, ["selected"] = arr });
                }
            });
        }

        // ------------------------------------------------------------------ helpers

        private static bool IsEditorHidden(GraphNode n) => n.IsEditorTransient || n.Name == "Editor Camera";

        internal static GraphNode? ResolveNode(GameGraph graph, string spec)
        {
            GraphNode? n = SceneSerializer.FindNodeByStableId(graph, spec);
            if (n != null) return n;

            if (spec.StartsWith("scene/", StringComparison.Ordinal))
            {
                n = SceneSerializer.FindNodeByPath(graph, spec);
                if (n != null) return n;
            }

            foreach (GraphNode root in graph.Roots)
            {
                GraphNode? hit = FindByName(root, spec);
                if (hit != null) return hit;
            }

            return null;
        }

        private static GraphNode? FindByName(GraphNode node, string name)
        {
            if (IsEditorHidden(node)) return null;
            if (string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase)) return node;
            foreach (GraphNode c in node.GraphChildren)
            {
                GraphNode? hit = FindByName(c, name);
                if (hit != null) return hit;
            }

            return null;
        }

        private static JsonObject NodeBrief(GraphNode node, int depth, int maxChildren)
        {
            var comps = new JsonArray();
            foreach (NodeComponent c in node.Components)
                comps.Add(c.GetType().Name);

            var kids = new List<GraphNode>();
            foreach (GraphNode c in node.GraphChildren)
            {
                if (!IsEditorHidden(c)) kids.Add(c);
            }

            var o = new JsonObject
            {
                ["name"] = node.Name,
                ["id"] = node.StableId,
                ["path"] = SceneSerializer.GetNodePath(node),
                ["type"] = node.GetType().Name,
                ["visible"] = node.IsVisible,
                ["active"] = node.IsActive,
                ["components"] = comps,
                ["childCount"] = kids.Count
            };
            if (node.Interactions.Count > 0)
                o["interactions"] = new JsonArray(node.Interactions.Select(i => (JsonNode)i.GetType().Name).ToArray());
            if (node.Logics.Count > 0)
                o["logics"] = new JsonArray(node.Logics.Select(l => (JsonNode)l.GetType().Name).ToArray());

            if (depth > 0 && kids.Count > 0)
            {
                var arr = new JsonArray();
                for (int i = 0; i < kids.Count && i < maxChildren; i++)
                    arr.Add(NodeBrief(kids[i], depth - 1, maxChildren));
                o["children"] = arr;
                if (kids.Count > maxChildren) o["truncatedChildren"] = kids.Count - maxChildren;
            }

            return o;
        }

        private static JsonObject ReadProps(object target, bool isComponent, string? filter)
        {
            var o = new JsonObject();
            var props = target.GetType()
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .GroupBy(p => p.Name)
                .Select(g => g.First())
                .OrderBy(p => p.Name, StringComparer.Ordinal);

            foreach (PropertyInfo p in props)
            {
                if (!p.CanRead || p.GetIndexParameters().Length > 0) continue;
                if (!string.IsNullOrEmpty(filter) && p.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;

                if (!IsEditorVisibleProp(p, target, isComponent)) continue;

                try
                {
                    o[p.Name] = ToJson(p.GetValue(target));
                }
                catch
                {
                    // property getter threw; skip it
                }
            }

            return o;
        }

        /// <summary>Same visibility rules the Properties panel uses, restricted to simple (JSON-representable) types.</summary>
        internal static bool IsEditorVisibleProp(PropertyInfo p, object target, bool isComponent)
        {
            var browsable = p.GetCustomAttribute<System.ComponentModel.BrowsableAttribute>();
            if (browsable != null && !browsable.Browsable) return false;
            if (Attribute.IsDefined(p, typeof(HideInEditorAttribute))) return false;
            if (target is IDynamicProperties dp && !dp.IsPropertyVisible(p.Name)) return false;
            if (isComponent && p.DeclaringType == typeof(GameObject)) return false;
            return IsSimple(p.PropertyType);
        }

        private static bool IsSimple(Type t)
        {
            t = Nullable.GetUnderlyingType(t) ?? t;
            return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal)
                   || t == typeof(Vector2) || t == typeof(Vector3) || t == typeof(Vector4)
                   || t == typeof(Quaternion) || t == typeof(Color4);
        }

        private static JsonNode? FloatNode(float f) =>
            float.IsFinite(f) ? JsonValue.Create(f) : JsonValue.Create(f.ToString());

        internal static JsonNode? ToJson(object? v) => v switch
        {
            null => null,
            bool b => JsonValue.Create(b),
            string s => JsonValue.Create(s),
            Enum e => JsonValue.Create(e.ToString()),
            float f => FloatNode(f),
            double d => double.IsFinite(d) ? JsonValue.Create(d) : JsonValue.Create(d.ToString()),
            int i => JsonValue.Create(i),
            long l => JsonValue.Create(l),
            uint ui => JsonValue.Create(ui),
            ulong ul => JsonValue.Create(ul),
            short sh => JsonValue.Create(sh),
            ushort us => JsonValue.Create(us),
            byte by => JsonValue.Create(by),
            sbyte sb => JsonValue.Create(sb),
            decimal m => JsonValue.Create(m),
            Vector2 v2 => new JsonArray(FloatNode(v2.X), FloatNode(v2.Y)),
            Vector3 v3 => new JsonArray(FloatNode(v3.X), FloatNode(v3.Y), FloatNode(v3.Z)),
            Vector4 v4 => new JsonArray(FloatNode(v4.X), FloatNode(v4.Y), FloatNode(v4.Z), FloatNode(v4.W)),
            Quaternion q => new JsonArray(FloatNode(q.X), FloatNode(q.Y), FloatNode(q.Z), FloatNode(q.W)),
            Color4 c => new JsonArray(FloatNode(c.R), FloatNode(c.G), FloatNode(c.B), FloatNode(c.A)),
            _ => JsonValue.Create($"<{v.GetType().Name}>")
        };
    }
}
