using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using OpenTK.Mathematics;
using Virtual3D.Graphs;
using Virtual3D.UI;

namespace VirtualEditor.Graphs
{
    public static class GraphSerializer
    {
        public static string Serialize(EditorGraph graph)
        {
            var data = new GraphGraphData();

            foreach (var node in graph.Nodes)
                data.Nodes.Add(BuildNodeData(node));

            foreach (var link in graph.Links)
            {
                data.Links.Add(new GraphLinkData
                {
                    StartNodeId = link.Start.Owner.Id,
                    StartNode = link.Start.Owner.Name,
                    StartPin = link.Start.Name,
                    EndNodeId = link.End.Owner.Id,
                    EndNode = link.End.Owner.Name,
                    EndPin = link.End.Name
                });
            }

            foreach (var variable in graph.Variables)
            {
                data.Variables.Add(new GraphVariableData
                {
                    Name = variable.Name,
                    Type = variable.Type,
                    DefaultValue = variable.DefaultValue != null ? FormatPropertyValue(variable.DefaultValue) : ""
                });
            }

            return JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
        }

        public static string SerializeSelection(IEnumerable<EditorNode> nodes, IEnumerable<EditorLink> allLinks)
        {
            var selected = nodes.ToList();
            var ids = selected.Select(n => n.Id).ToHashSet();
            var data = new GraphGraphData();

            foreach (var node in selected)
                data.Nodes.Add(BuildNodeData(node));

            foreach (var link in allLinks)
            {
                if (link.Start?.Owner == null || link.End?.Owner == null)
                    continue;
                if (!ids.Contains(link.Start.Owner.Id) || !ids.Contains(link.End.Owner.Id))
                    continue;
                data.Links.Add(new GraphLinkData
                {
                    StartNodeId = link.Start.Owner.Id,
                    StartNode = link.Start.Owner.Name,
                    StartPin = link.Start.Name,
                    EndNodeId = link.End.Owner.Id,
                    EndNode = link.End.Owner.Name,
                    EndPin = link.End.Name
                });
            }

            return JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
        }

        private static GraphNodeData BuildNodeData(EditorNode node)
        {
            var nodeData = new GraphNodeData
            {
                Id = node.Id,
                Name = node.Name,
                TypeName = node.GetType().FullName ?? node.GetType().Name,
                X = node.Position.X,
                Y = node.Position.Y
            };

            foreach (var input in node.Inputs)
                nodeData.Inputs.Add(new GraphPinData { Name = input.Name, Type = input.Type, Direction = input.Direction });

            foreach (var output in node.Outputs)
                nodeData.Outputs.Add(new GraphPinData { Name = output.Name, Type = output.Type, Direction = output.Direction });

            WriteProperties(node, nodeData.Properties);

            if (node is PPPassNode ppNode && ppNode.Material != null)
                WriteProperties(ppNode.Material, nodeData.Properties, skipEditorNodeFilter: true);

            return nodeData;
        }

        private static void WriteProperties(object target, Dictionary<string, string> dest, bool skipEditorNodeFilter = false)
        {
            var props = target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
            foreach (var p in props)
            {
                if (!p.CanRead || !p.CanWrite || p.GetIndexParameters().Length > 0)
                    continue;
                if (!skipEditorNodeFilter && (p.DeclaringType == typeof(EditorNode) || p.DeclaringType == typeof(object)))
                    continue;
                if (!IsSerializablePropertyType(p.PropertyType))
                    continue;

                try
                {
                    var val = p.GetValue(target);
                    if (val == null)
                        continue;
                    dest[p.Name] = FormatPropertyValue(val);
                }
                catch { }
            }
        }

        private static bool IsSerializablePropertyType(Type t) =>
            t == typeof(string)
            || t.IsPrimitive
            || t.IsEnum
            || t == typeof(Vector2)
            || t == typeof(Vector3)
            || t == typeof(Vector4)
            || t == typeof(Matrix3)
            || t == typeof(Matrix4);

        private static string FormatPropertyValue(object val)
        {
            var inv = CultureInfo.InvariantCulture;
            return val switch
            {
                Vector2 v2 => string.Format(inv, "{0},{1}", v2.X, v2.Y),
                Vector3 v3 => string.Format(inv, "{0},{1},{2}", v3.X, v3.Y, v3.Z),
                Vector4 v4 => string.Format(inv, "{0},{1},{2},{3}", v4.X, v4.Y, v4.Z, v4.W),
                Matrix3 m3 => FormatMatrix(m3, 3),
                Matrix4 m4 => FormatMatrix(m4, 4),
                IFormattable f => f.ToString(null, inv) ?? "",
                _ => val.ToString() ?? ""
            };
        }

        private static string FormatMatrix(Matrix3 m, int dim)
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            for (int r = 0; r < dim; r++)
            {
                for (int c = 0; c < dim; c++)
                {
                    if (sb.Length > 0) sb.Append(',');
                    sb.Append(m[r, c].ToString(inv));
                }
            }
            return sb.ToString();
        }

        private static string FormatMatrix(Matrix4 m, int dim)
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            for (int r = 0; r < dim; r++)
            {
                for (int c = 0; c < dim; c++)
                {
                    if (sb.Length > 0) sb.Append(',');
                    sb.Append(m[r, c].ToString(inv));
                }
            }
            return sb.ToString();
        }

        private static bool TryParsePropertyValue(string text, Type type, out object? value)
        {
            value = null;
            if (type == typeof(string))
            {
                value = text;
                return true;
            }

            if (type == typeof(Vector2))
            {
                value = ParseVector2(text);
                return true;
            }
            if (type == typeof(Vector3))
            {
                value = ParseVector3(text);
                return true;
            }
            if (type == typeof(Vector4))
            {
                value = ParseVector4(text);
                return true;
            }
            if (type == typeof(Matrix3))
            {
                value = ParseMatrix3(text);
                return true;
            }
            if (type == typeof(Matrix4))
            {
                value = ParseMatrix4(text);
                return true;
            }
            if (type.IsEnum)
            {
                value = Enum.Parse(type, text, ignoreCase: true);
                return true;
            }

            value = Convert.ChangeType(text, type, CultureInfo.InvariantCulture);
            return value != null;
        }

        public static EditorGraph Deserialize(string json)
        {
            var data = JsonSerializer.Deserialize<GraphGraphData>(json) ?? new GraphGraphData();
            var graph = new EditorGraph();
            var nodeLookup = new Dictionary<Guid, EditorNode>();
            var nameLookup = new Dictionary<string, EditorNode>(StringComparer.Ordinal);

            foreach (var varData in data.Variables)
            {
                object defVal = 0.0f;
                try {
                    switch (varData.Type) {
                        case GraphVarType.Float: defVal = float.Parse(varData.DefaultValue, CultureInfo.InvariantCulture); break;
                        case GraphVarType.Int: defVal = int.Parse(varData.DefaultValue, CultureInfo.InvariantCulture); break;
                        case GraphVarType.String: defVal = varData.DefaultValue; break;
                        case GraphVarType.Vec2: defVal = ParseVector2(varData.DefaultValue); break;
                        case GraphVarType.Vec3: defVal = ParseVector3(varData.DefaultValue); break;
                        case GraphVarType.Vec4: defVal = ParseVector4(varData.DefaultValue); break;
                    }
                } catch {}

                graph.Variables.Add(new GraphVariable { Name = varData.Name, Type = varData.Type, DefaultValue = defVal });
            }

            foreach (var nodeData in data.Nodes)
            {
                EditorNode? node = NodeRegistry.CreateNode(nodeData.TypeName);
                
                if (node == null)
                {
                    // Fallback for core engine types that might not be in the registry or discovery system
                    if (nodeData.TypeName.Contains("PPPassNode"))
                    {
                        node = new PPPassNode();
                    }
                    else
                    {
                        node = new EditorNode(nodeData.Name);
                        foreach (var input in nodeData.Inputs) node.AddInput(input.Name, input.Type);
                        foreach (var output in nodeData.Outputs) node.AddOutput(output.Name, output.Type);
                    }
                }

                if (nodeData.Id != Guid.Empty) node.Id = nodeData.Id;
                node.Name = nodeData.Name;
                node.Position = new Vector2(nodeData.X, nodeData.Y);

                foreach (var propEntry in nodeData.Properties)
                {
                    var p = node.GetType().GetProperty(propEntry.Key, BindingFlags.Public | BindingFlags.Instance);
                    if (p == null || !p.CanWrite)
                        continue;
                    try
                    {
                        if (TryParsePropertyValue(propEntry.Value, p.PropertyType, out object? val) && val != null)
                            p.SetValue(node, val);
                    }
                    catch { }
                }

                if (node is PPPassNode ppNode)
                {
                    ppNode.SyncMaterialProperties(nodeData.Properties);
                }

                if (node is MaterialGetVariableNode varNode)
                {
                    varNode.SyncType(graph);
                }

                graph.AddNode(node);
                nodeLookup[node.Id] = node;
                nameLookup[node.Name] = node;
            }

            foreach (var linkData in data.Links)
            {
                EditorNode? startNode = null;
                EditorNode? endNode = null;

                if (linkData.StartNodeId != Guid.Empty) nodeLookup.TryGetValue(linkData.StartNodeId, out startNode);
                if (linkData.EndNodeId != Guid.Empty) nodeLookup.TryGetValue(linkData.EndNodeId, out endNode);

                if (startNode == null && !string.IsNullOrEmpty(linkData.StartNode)) nameLookup.TryGetValue(linkData.StartNode, out startNode);
                if (endNode == null && !string.IsNullOrEmpty(linkData.EndNode)) nameLookup.TryGetValue(linkData.EndNode, out endNode);

                if (startNode == null || endNode == null) continue;

                var startPin = startNode.Outputs.FirstOrDefault(p => p.Name == linkData.StartPin)
                    ?? startNode.Inputs.FirstOrDefault(p => p.Name == linkData.StartPin);
                var endPin = endNode.Inputs.FirstOrDefault(p => p.Name == linkData.EndPin)
                    ?? endNode.Outputs.FirstOrDefault(p => p.Name == linkData.EndPin);

                if (startPin != null && endPin != null)
                {
                    graph.Connect(startPin, endPin);
                }
            }

            return graph;
        }

        private sealed class GraphGraphData
        {
            public List<GraphNodeData> Nodes { get; set; } = new();
            public List<GraphLinkData> Links { get; set; } = new();
            public List<GraphVariableData> Variables { get; set; } = new();
        }

        private sealed class GraphVariableData
        {
            public string Name { get; set; } = string.Empty;
            public GraphVarType Type { get; set; }
            public string DefaultValue { get; set; } = string.Empty;
        }

        private sealed class GraphNodeData
        {
            public Guid Id { get; set; }
            public string Name { get; set; } = string.Empty;
            public string TypeName { get; set; } = string.Empty;
            public float X { get; set; }
            public float Y { get; set; }
            public List<GraphPinData> Inputs { get; set; } = new();
            public List<GraphPinData> Outputs { get; set; } = new();
            public Dictionary<string, string> Properties { get; set; } = new();
        }

        private sealed class GraphPinData
        {
            public string Name { get; set; } = string.Empty;
            public PinType Type { get; set; }
            public PinDirection Direction { get; set; }
        }

        private sealed class GraphLinkData
        {
            public Guid StartNodeId { get; set; }
            public string StartNode { get; set; } = string.Empty;
            public string StartPin { get; set; } = string.Empty;
            public Guid EndNodeId { get; set; }
            public string EndNode { get; set; } = string.Empty;
            public string EndPin { get; set; } = string.Empty;
        }
        private static float[] SplitFloats(string s, int expected)
        {
            string cleaned = s.Trim().Trim('(', ')', '{', '}', '[', ']');
            var parts = cleaned.Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var values = new float[expected];
            for (int i = 0; i < expected; i++)
            {
                if (i < parts.Length)
                    float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]);
            }
            return values;
        }

        private static Vector2 ParseVector2(string s)
        {
            var p = SplitFloats(s, 2);
            return new Vector2(p[0], p[1]);
        }

        private static Vector3 ParseVector3(string s)
        {
            var p = SplitFloats(s, 3);
            return new Vector3(p[0], p[1], p[2]);
        }

        private static Vector4 ParseVector4(string s)
        {
            var p = SplitFloats(s, 4);
            return new Vector4(p[0], p[1], p[2], p[3]);
        }

        private static Matrix3 ParseMatrix3(string s)
        {
            var p = SplitFloats(s, 9);
            var m = new Matrix3();
            int i = 0;
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                    m[r, c] = p[i++];
            return m;
        }

        private static Matrix4 ParseMatrix4(string s)
        {
            var p = SplitFloats(s, 16);
            var m = new Matrix4();
            int i = 0;
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 4; c++)
                    m[r, c] = p[i++];
            return m;
        }
    }
}
