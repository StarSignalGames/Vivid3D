using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Reflection;
using Virtual3D.UI;
using OpenTK.Mathematics;

namespace Virtual3D.Graphs
{
    public static class LogicGraphSerializer
    {
        public const string FileExtension = ".lgraph";
        public const string LegacyFileExtension = ".json";

        public static bool IsLogicGraphPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;
            return path.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Forces <paramref name="path"/> to end with <c>.lgraph</c> (legacy <c>.json</c> is rewritten).</summary>
        public static string EnsureExtension(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return "graph" + FileExtension;
            if (path.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase))
                return path;
            if (path.EndsWith(LegacyFileExtension, StringComparison.OrdinalIgnoreCase))
                return Path.ChangeExtension(path, FileExtension);
            return path + FileExtension;
        }

        public class GraphData
        {
            public List<NodeData> Nodes { get; set; } = new List<NodeData>();
            public List<LinkData> Links { get; set; } = new List<LinkData>();
            public List<VariableData> Variables { get; set; } = new List<VariableData>();
        }

        public class NodeData
        {
            public string Type { get; set; } = "";
            public string Id { get; set; } = "";
            public string Name { get; set; } = "";
            public float[] Position { get; set; } = new float[2];
            public Dictionary<string, string> Properties { get; set; } = new Dictionary<string, string>();
            public List<PinData> Inputs { get; set; } = new List<PinData>();
        }

        public class PinData
        {
            public string Name { get; set; } = "";
            public string? LiteralValue { get; set; }
        }

        public class LinkData
        {
            public string StartNodeId { get; set; } = "";
            public string StartPinName { get; set; } = "";
            public string EndNodeId { get; set; } = "";
            public string EndPinName { get; set; } = "";
        }

        public class VariableData
        {
            public string Name { get; set; } = "";
            public string Type { get; set; } = "";
            public object? DefaultValue { get; set; }
        }

        public static void Save(string path, EditorGraph graph)
        {
            path = EnsureExtension(path);
            try
            {
                var data = new GraphData();

                // 1. Nodes
                foreach (var node in graph.Nodes)
                {
                    var nData = new NodeData
                    {
                        Type = node.GetType().FullName ?? node.GetType().Name,
                        Id = node.Id.ToString(),
                        Name = node.Name,
                        Position = new float[] { node.Position.X, node.Position.Y },
                        Properties = new Dictionary<string, string>()
                    };

                    // Serialize public properties (Material-style filtering)
                    var props = node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
                    foreach (var prop in props)
                    {
                        // Skip system properties that are handled elsewhere or causes cycles
                        if (prop.DeclaringType == typeof(EditorNode) || prop.DeclaringType == typeof(LogicNode)) continue;
                        if (!prop.CanRead || !prop.CanWrite) continue;

                        try
                        {
                            var val = prop.GetValue(node);
                            if (val != null)
                            {
                                // Convert to string for safe JSON storage, matching Material Graph pattern
                                if (val is Vector2 v2) nData.Properties[prop.Name] = $"{v2.X},{v2.Y}";
                                else if (val is Vector3 v3) nData.Properties[prop.Name] = $"{v3.X},{v3.Y},{v3.Z}";
                                else if (val is Vector4 v4) nData.Properties[prop.Name] = $"{v4.X},{v4.Y},{v4.Z},{v4.W}";
                                else nData.Properties[prop.Name] = val.ToString() ?? "";
                            }
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[LogicGraphSerializer] Error saving property {prop.Name} on {node.Name}: {ex.Message}");
                        }
                    }

                    // Serialize pin literal values
                    foreach (var pin in node.Inputs)
                    {
                        if (!string.IsNullOrEmpty(pin.LiteralDefaultValue))
                        {
                            nData.Inputs.Add(new PinData { Name = pin.Name, LiteralValue = pin.LiteralDefaultValue });
                        }
                    }

                    data.Nodes.Add(nData);
                }

                // 2. Links
                foreach (var link in graph.Links)
                {
                    data.Links.Add(new LinkData
                    {
                        StartNodeId = link.Start.Owner.Id.ToString(),
                        StartPinName = link.Start.Name,
                        EndNodeId = link.End.Owner.Id.ToString(),
                        EndPinName = link.End.Name
                    });
                }

                // 3. Variables
                foreach (var v in graph.Variables)
                {
                    string defValStr = "";
                    if (v.DefaultValue is Vector2 v2) defValStr = $"{v2.X},{v2.Y}";
                    else if (v.DefaultValue is Vector3 v3) defValStr = $"{v3.X},{v3.Y},{v3.Z}";
                    else if (v.DefaultValue is Vector4 v4) defValStr = $"{v4.X},{v4.Y},{v4.Z},{v4.W}";
                    else defValStr = v.DefaultValue?.ToString() ?? "";

                    data.Variables.Add(new VariableData
                    {
                        Name = v.Name,
                        Type = v.Type.ToString(),
                        DefaultValue = defValStr
                    });
                }

                var options = new JsonSerializerOptions { WriteIndented = true };
                string json = JsonSerializer.Serialize(data, options);
                File.WriteAllText(path, json);
                Console.WriteLine($"[LogicGraphSerializer] Successfully saved graph to {path}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[LogicGraphSerializer] CRITICAL ERROR saving graph: {ex.Message}\n{ex.StackTrace}");
                throw; // Re-throw so the UI can report it too
            }
        }

        public static EditorGraph Load(string path)
        {
            if (!File.Exists(path)) return new EditorGraph();
            try
            {
                string json = File.ReadAllText(path);
                return LoadFromJson(json);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[LogicGraphSerializer] Error loading graph from {path}: {ex.Message}");
                return new EditorGraph();
            }
        }

        public static EditorGraph LoadFromJson(string json)
        {
            try
            {
                var data = JsonSerializer.Deserialize<GraphData>(json);
                if (data == null) return new EditorGraph();

                var graph = new EditorGraph();
                var nodeMap = new Dictionary<string, EditorNode>();

                // 1. Restore Variables
                foreach (var vData in data.Variables)
                {
                    graph.Variables.Add(new GraphVariable
                    {
                        Name = vData.Name,
                        Type = Enum.Parse<GraphVarType>(vData.Type),
                        DefaultValue = ParseVariableValue(vData.DefaultValue, Enum.Parse<GraphVarType>(vData.Type))
                    });
                }

                // 2. Create Nodes
                foreach (var nData in data.Nodes)
                {
                    var node = NodeRegistry.CreateNode(nData.Type);
                    if (node == null) continue;

                    node.Id = Guid.Parse(nData.Id);
                    node.Name = nData.Name;
                    node.Position = new Vector2(nData.Position[0], nData.Position[1]);

                    // Restore properties
                    foreach (var kv in nData.Properties)
                    {
                        var prop = node.GetType().GetProperty(kv.Key, BindingFlags.Public | BindingFlags.Instance);
                        if (prop != null && prop.CanWrite)
                        {
                            try
                            {
                                object? val = ParseProperty(kv.Value, prop.PropertyType);
                                if (val != null) prop.SetValue(node, val);
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"[LogicGraphSerializer] Failed to restore property {kv.Key} on {node.Name}: {ex.Message}");
                            }
                        }
                    }

                    // Restore pin literals
                    foreach (var pData in nData.Inputs)
                    {
                        var pin = node.Inputs.Find(p => p.Name == pData.Name);
                        if (pin != null) pin.LiteralDefaultValue = pData.LiteralValue;
                    }

                    graph.AddNode(node);
                    nodeMap[nData.Id] = node;
                }

                // 3. Restore Connections
                foreach (var lData in data.Links)
                {
                    if (nodeMap.TryGetValue(lData.StartNodeId, out var startNode) && 
                        nodeMap.TryGetValue(lData.EndNodeId, out var endNode))
                    {
                        var startPin = startNode.Outputs.Find(p => p.Name == lData.StartPinName);
                        var endPin = endNode.Inputs.Find(p => p.Name == lData.EndPinName);

                        if (startPin != null && endPin != null)
                        {
                            graph.Connect(startPin, endPin);
                        }
                    }
                }

                return graph;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[LogicGraphSerializer] Error loading graph: {ex.Message}");
                return new EditorGraph();
            }
        }

        private static object? ParseProperty(string value, Type targetType)
        {
            if (targetType == typeof(string)) return value;
            if (targetType == typeof(Guid)) return Guid.Parse(value);
            if (targetType.IsEnum) return Enum.Parse(targetType, value);
            
            if (targetType == typeof(Vector2)) { var p = value.Split(','); return new Vector2(float.Parse(p[0]), float.Parse(p[1])); }
            if (targetType == typeof(Vector3)) { var p = value.Split(','); return new Vector3(float.Parse(p[0]), float.Parse(p[1]), float.Parse(p[2])); }
            if (targetType == typeof(Vector4)) { var p = value.Split(','); return new Vector4(float.Parse(p[0]), float.Parse(p[1]), float.Parse(p[2]), float.Parse(p[3])); }
            
            return Convert.ChangeType(value, targetType);
        }

        private static object? ParseVariableValue(object? value, GraphVarType type)
        {
            if (value == null) return null;
            string s = (value.ToString() ?? "").Trim();
            if (string.IsNullOrEmpty(s)) return null;

            // Remove parentheses if they exist (e.g., "(1, 2, 3)")
            if (s.StartsWith("(") && s.EndsWith(")"))
            {
                s = s.Substring(1, s.Length - 2);
            }

            return type switch
            {
                GraphVarType.Float => float.Parse(s),
                GraphVarType.Int => int.Parse(s),
                GraphVarType.String => s,
                GraphVarType.Vec2 => ParseVector2(s),
                GraphVarType.Vec3 => ParseVector3(s),
                GraphVarType.Vec4 => ParseVector4(s),
                _ => s
            };
        }

        private static Vector2 ParseVector2(string s) { var p = s.Split(','); return new Vector2(float.Parse(p[0]), float.Parse(p[1])); }
        private static Vector3 ParseVector3(string s) { var p = s.Split(','); return new Vector3(float.Parse(p[0]), float.Parse(p[1]), float.Parse(p[2])); }
        private static Vector4 ParseVector4(string s) { var p = s.Split(','); return new Vector4(float.Parse(p[0]), float.Parse(p[1]), float.Parse(p[2]), float.Parse(p[3])); }
    }
}
