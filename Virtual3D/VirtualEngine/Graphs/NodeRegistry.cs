using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Virtual3D.UI;

namespace Virtual3D.Graphs
{
    public class NodeInfo
    {
        public Type Type { get; set; }
        public string DisplayName { get; set; } = "";
        public string Category { get; set; } = "Uncategorized";
        public string Description { get; set; } = "";
        public string? DynamicData { get; set; }
    }

    public static class NodeRegistry
    {
        private static List<NodeInfo> _nodes = new List<NodeInfo>();
        private static List<NodeInfo> _dynamicNodes = new List<NodeInfo>();
        private static bool _initialized = false;

        public static void RegisterDynamicNode(string category, string displayName, string description, string dynamicData)
        {
            // Avoid duplicates
            if (_dynamicNodes.Any(n => n.Category == category && n.DisplayName == displayName)) return;

            _dynamicNodes.Add(new NodeInfo
            {
                Type = typeof(LogicCallFunctionNode),
                Category = category,
                DisplayName = displayName,
                Description = description,
                DynamicData = dynamicData
            });
        }

        public static void ClearDynamicNodes()
        {
            _dynamicNodes.Clear();
        }

        public static void Initialize()
        {
            if (_initialized) return;
            
            _nodes.Clear();
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            
            foreach (var assembly in assemblies)
            {
                try
                {
                    var types = assembly.GetTypes()
                        .Where(t => !t.IsAbstract && typeof(EditorNode).IsAssignableFrom(t));
                    
                    foreach (var type in types)
                    {
                        var nodeAttr = type.GetCustomAttribute<NodeAttribute>();
                        var categoryAttr = type.GetCustomAttribute<NodeCategoryAttribute>(true);
                        
                        // We include any class with the attribute, or any direct subtype of MaterialNode/PostProcessNode
                        if (nodeAttr != null || categoryAttr != null)
                        {
                            string description = "";
                            try
                            {
                                // Attempt to get description from instance if possible
                                if (Activator.CreateInstance(type) is EditorNode tempNode)
                                {
                                    description = tempNode.Description;
                                }
                            }
                            catch { }

                            _nodes.Add(new NodeInfo
                            {
                                Type = type,
                                DisplayName = nodeAttr?.DisplayName ?? type.Name,
                                Category = categoryAttr?.Category ?? "Uncategorized",
                                Description = description
                            });
                        }
                    }
                }
                catch { }
            }
            
            _initialized = true;
        }

        public static IEnumerable<string> GetCategories(Type? baseTypeFilter = null)
        {
            Initialize();
            var query = _nodes.Concat(_dynamicNodes);
            if (baseTypeFilter != null)
            {
                query = query.Where(n => baseTypeFilter.IsAssignableFrom(n.Type));
            }
            return query.Select(n => n.Category).Distinct().OrderBy(c => c);
        }

        public static IEnumerable<NodeInfo> GetNodesByCategory(string category, Type? baseTypeFilter = null)
        {
            Initialize();
            var query = _nodes.Concat(_dynamicNodes).Where(n => n.Category == category);
            if (baseTypeFilter != null)
            {
                query = query.Where(n => baseTypeFilter.IsAssignableFrom(n.Type));
            }
            return query.OrderBy(n => n.DisplayName);
        }

        public static IEnumerable<NodeInfo> FindNodes(string query, Type? baseTypeFilter = null)
        {
            Initialize();
            var results = _nodes.Concat(_dynamicNodes);
            if (!string.IsNullOrWhiteSpace(query))
            {
                results = results.Where(n => 
                    n.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) || 
                    n.Category.Contains(query, StringComparison.OrdinalIgnoreCase));
            }
            
            if (baseTypeFilter != null)
            {
                results = results.Where(n => baseTypeFilter.IsAssignableFrom(n.Type));
            }

            return results.OrderBy(n => n.DisplayName);
        }

        public static EditorNode? CreateNode(string typeKey)
        {
            Initialize();
            // Check dynamic nodes first by display name (which for library functions is the Lib.Func)
            var dynamic = _dynamicNodes.FirstOrDefault(n => n.DisplayName == typeKey);
            if (dynamic != null)
            {
                var node = Activator.CreateInstance(dynamic.Type) as EditorNode;
                if (node is LogicCallFunctionNode callNode && dynamic.DynamicData != null)
                {
                    callNode.SetFromDynamicData(dynamic.DynamicData);
                }
                return node;
            }

            var info = _nodes.FirstOrDefault(n => n.Type.FullName == typeKey || n.Type.Name == typeKey || n.DisplayName == typeKey);
            if (info != null)
            {
                return Activator.CreateInstance(info.Type) as EditorNode;
            }
            return null;
        }
    }
}
