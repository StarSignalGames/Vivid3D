using Virtual3D.UI;
using Virtual3D.World;
using Virtual3D.Draw;
using Virtual3D.Draw.Particles;
using Virtual3D.Core;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VirtualEditor.States;
using Virtual3D.Graphs;
using VirtualEditor.Localization;

namespace VirtualEditor.UI
{
    public class SceneGraphProvider : ITreeProvider<GraphNode>
    {
        private readonly HashSet<GraphNode> _expanded = new HashSet<GraphNode>();
        private readonly Dictionary<string, SceneFolderNode> _folderProxies =
            new Dictionary<string, SceneFolderNode>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<GraphNode, ModifiersFolderNode> _modifiersFolders =
            new Dictionary<GraphNode, ModifiersFolderNode>();
        private readonly Dictionary<Virtual3D.World.Modifiers.NodeModifier, ModifierProxyNode> _modifierProxies =
            new Dictionary<Virtual3D.World.Modifiers.NodeModifier, ModifierProxyNode>();
        private readonly HashSet<string> _collapsedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private GameGraph? _boundGraph;

        public string Filter { get; set; } = "";

        /// <summary>
        /// When set, the tree lists only these nodes (folders that contain them still group rows).
        /// Null shows the full graph.
        /// </summary>
        private HashSet<GraphNode>? _visibilityAllow;
        private int _visibilityStamp;

        public int VisibilityStamp => _visibilityStamp;

        public void SetVisibilityAllow(HashSet<GraphNode>? nodes)
        {
            _visibilityAllow = nodes;
            _visibilityStamp++;
        }

        public static string NormalizeFolderName(string? folder)
            => string.IsNullOrWhiteSpace(folder) ? "" : folder.Trim();

        private static void RenameFolderFlagKey(Dictionary<string, bool>? map, string oldKey, string newKey)
        {
            if (map == null || string.IsNullOrEmpty(oldKey) || string.IsNullOrEmpty(newKey))
                return;
            if (!map.Remove(oldKey, out bool value))
                return;
            map[newKey] = value;
        }

        private List<string>? _syncedCollapsedList;

        public void BindGraph(GameGraph? graph)
        {
            bool graphChanged = !ReferenceEquals(_boundGraph, graph);
            _boundGraph = graph;
            if (graphChanged)
                _expanded.Clear();

            // Scene load replaces CollapsedFolders with a new list instance on the same graph.
            // Skip the clear/re-add every frame when the list reference is unchanged.
            var list = graph?.CollapsedFolders;
            if (!graphChanged && ReferenceEquals(list, _syncedCollapsedList))
                return;

            _syncedCollapsedList = list;
            _collapsedFolders.Clear();
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    string key = NormalizeFolderName(list[i]);
                    if (!string.IsNullOrEmpty(key))
                        _collapsedFolders.Add(key);
                }
            }
        }

        private void PersistCollapsedFolders()
        {
            if (_boundGraph == null) return;
            _boundGraph.CollapsedFolders = _collapsedFolders.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
            _boundGraph.IsDirty = true;
        }

        private void PersistSceneFolders()
        {
            if (_boundGraph == null) return;
            var set = new HashSet<string>(_boundGraph.SceneFolders ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            foreach (var key in _folderProxies.Keys)
            {
                string n = NormalizeFolderName(key);
                if (!string.IsNullOrEmpty(n))
                    set.Add(n);
            }
            // Also keep any empty folders that have no proxy yet but are registered.
            _boundGraph.SceneFolders = set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
            SanitizeFolderParents();
            _boundGraph.IsDirty = true;
        }

        private void SanitizeFolderParents()
        {
            if (_boundGraph == null) return;
            if (_boundGraph.SceneFolderParents == null)
            {
                _boundGraph.SceneFolderParents =
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                return;
            }

            var folders = new HashSet<string>(
                (_boundGraph.SceneFolders ?? new List<string>())
                    .Select(NormalizeFolderName)
                    .Where(s => !string.IsNullOrEmpty(s)),
                StringComparer.OrdinalIgnoreCase);

            var cleaned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _boundGraph.SceneFolderParents)
            {
                string child = NormalizeFolderName(kv.Key);
                string parent = NormalizeFolderName(kv.Value);
                if (string.IsNullOrEmpty(child) || string.IsNullOrEmpty(parent))
                    continue;
                if (string.Equals(child, parent, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!folders.Contains(child) || !folders.Contains(parent))
                    continue;
                if (IsFolderAncestor(child, parent))
                    continue;
                cleaned[child] = parent;
            }
            _boundGraph.SceneFolderParents = cleaned;
        }

        /// <summary>
        /// True when <paramref name="ancestorKey"/> is an ancestor of <paramref name="nodeKey"/>
        /// in the layer nesting map.
        /// </summary>
        public bool IsFolderAncestor(string? ancestorKey, string? nodeKey)
        {
            string ancestor = NormalizeFolderName(ancestorKey);
            string cur = NormalizeFolderName(nodeKey);
            if (string.IsNullOrEmpty(ancestor) || string.IsNullOrEmpty(cur) || _boundGraph?.SceneFolderParents == null)
                return false;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { cur };
            while (_boundGraph.SceneFolderParents.TryGetValue(cur, out var parentRaw))
            {
                string parent = NormalizeFolderName(parentRaw);
                if (string.IsNullOrEmpty(parent))
                    break;
                if (string.Equals(parent, ancestor, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (!seen.Add(parent))
                    break;
                cur = parent;
            }
            return false;
        }

        /// <summary>
        /// Nests <paramref name="childName"/> under <paramref name="parentName"/> (null/empty = top-level).
        /// Rejects self-parent and cycles.
        /// </summary>
        public bool SetFolderParent(string? childName, string? parentName)
        {
            string child = NormalizeFolderName(childName);
            string parent = NormalizeFolderName(parentName);
            if (_boundGraph == null || string.IsNullOrEmpty(child))
                return false;

            if (_boundGraph.SceneFolderParents == null)
            {
                _boundGraph.SceneFolderParents =
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            if (string.IsNullOrEmpty(parent))
            {
                if (!_boundGraph.SceneFolderParents.Remove(child))
                    return true;
                _boundGraph.InvalidateLayerEffectiveCache();
                _boundGraph.IsDirty = true;
                _boundGraph.BumpStructureVersion();
                return true;
            }

            if (string.Equals(child, parent, StringComparison.OrdinalIgnoreCase))
                return false;
            // Nesting parent under child would cycle.
            if (IsFolderAncestor(child, parent))
                return false;

            if (_boundGraph.SceneFolderParents.TryGetValue(child, out var existing)
                && string.Equals(NormalizeFolderName(existing), parent, StringComparison.OrdinalIgnoreCase))
                return true;

            _boundGraph.SceneFolderParents[child] = parent;
            _boundGraph.InvalidateLayerEffectiveCache();
            _boundGraph.IsDirty = true;
            _boundGraph.BumpStructureVersion();
            return true;
        }

        /// <summary>Registers an empty (or existing) folder name so it survives save/load.</summary>
        public bool EnsureFolder(string? folderName, string? parentFolderName = null)
        {
            string key = NormalizeFolderName(folderName);
            if (string.IsNullOrEmpty(key) || _boundGraph == null)
                return false;
            if (_boundGraph.SceneFolders == null)
                _boundGraph.SceneFolders = new List<string>();
            bool exists = _boundGraph.SceneFolders.Any(f =>
                string.Equals(NormalizeFolderName(f), key, StringComparison.OrdinalIgnoreCase));
            if (!exists)
            {
                _boundGraph.SceneFolders.Add(key);
                _boundGraph.IsDirty = true;
                _boundGraph.BumpStructureVersion();
            }
            if (!_folderProxies.ContainsKey(key))
                _folderProxies[key] = new SceneFolderNode(key);

            string parent = NormalizeFolderName(parentFolderName);
            if (!string.IsNullOrEmpty(parent))
            {
                if (!string.Equals(parent, key, StringComparison.OrdinalIgnoreCase))
                {
                    // Ensure parent exists as its own registered folder first.
                    if (!_boundGraph.SceneFolders.Any(f =>
                            string.Equals(NormalizeFolderName(f), parent, StringComparison.OrdinalIgnoreCase)))
                    {
                        _boundGraph.SceneFolders.Add(parent);
                        _boundGraph.IsDirty = true;
                    }
                    if (!_folderProxies.ContainsKey(parent))
                        _folderProxies[parent] = new SceneFolderNode(parent);
                    SetFolderParent(key, parent);
                }
            }

            return true;
        }

        /// <summary>Removes an empty layer and promotes nested child layers to its former parent.</summary>
        public bool DeleteFolder(string? folderName)
        {
            string key = NormalizeFolderName(folderName);
            if (_boundGraph == null || string.IsNullOrEmpty(key))
                return false;

            // Refuse if any node still belongs to this layer.
            bool hasMembers = false;
            void Walk(GraphNode n)
            {
                if (hasMembers || n is SceneFolderNode) return;
                if (string.Equals(NormalizeFolderName(n.FolderName), key, StringComparison.OrdinalIgnoreCase))
                    hasMembers = true;
                else
                {
                    foreach (var c in n.Children.OfType<GraphNode>())
                        Walk(c);
                }
            }
            foreach (var r in _boundGraph.Roots)
                Walk(r);
            if (hasMembers)
                return false;

            string promoteTo = "";
            if (_boundGraph.SceneFolderParents != null
                && _boundGraph.SceneFolderParents.TryGetValue(key, out var parentRaw))
            {
                promoteTo = NormalizeFolderName(parentRaw);
            }

            if (_boundGraph.SceneFolders != null)
            {
                _boundGraph.SceneFolders.RemoveAll(f =>
                    string.Equals(NormalizeFolderName(f), key, StringComparison.OrdinalIgnoreCase));
            }

            if (_boundGraph.SceneFolderParents != null)
            {
                _boundGraph.SceneFolderParents.Remove(key);
                var children = _boundGraph.SceneFolderParents
                    .Where(kv => string.Equals(NormalizeFolderName(kv.Value), key, StringComparison.OrdinalIgnoreCase))
                    .Select(kv => kv.Key)
                    .ToList();
                foreach (var child in children)
                {
                    if (string.IsNullOrEmpty(promoteTo))
                        _boundGraph.SceneFolderParents.Remove(child);
                    else
                        _boundGraph.SceneFolderParents[child] = promoteTo;
                }
            }

            _boundGraph.SceneFolderVisible?.Remove(key);
            _boundGraph.SceneFolderPhysicsEnabled?.Remove(key);
            _boundGraph.SceneFolderUpdateEnabled?.Remove(key);
            _boundGraph.InvalidateLayerEffectiveCache();

            _collapsedFolders.Remove(key);
            PersistCollapsedFolders();
            _folderProxies.Remove(key);

            _boundGraph.IsDirty = true;
            _boundGraph.BumpStructureVersion();
            return true;
        }

        /// <summary>Renames a folder group and updates all member <see cref="GraphNode.FolderName"/> values.</summary>
        public bool RenameFolder(string? oldName, string? newName)
        {
            string oldKey = NormalizeFolderName(oldName);
            string newKey = NormalizeFolderName(newName);
            if (_boundGraph == null || string.IsNullOrEmpty(oldKey) || string.IsNullOrEmpty(newKey))
                return false;
            if (string.Equals(oldKey, newKey, StringComparison.OrdinalIgnoreCase))
                return false;

            void Walk(GraphNode n)
            {
                if (n is SceneFolderNode) return;
                if (string.Equals(NormalizeFolderName(n.FolderName), oldKey, StringComparison.OrdinalIgnoreCase))
                    n.FolderName = newKey;
                foreach (var c in n.Children.OfType<GraphNode>())
                    Walk(c);
            }
            foreach (var r in _boundGraph.Roots)
                Walk(r);

            if (_boundGraph.SceneFolders == null)
                _boundGraph.SceneFolders = new List<string>();
            _boundGraph.SceneFolders.RemoveAll(f =>
                string.Equals(NormalizeFolderName(f), oldKey, StringComparison.OrdinalIgnoreCase));
            if (!_boundGraph.SceneFolders.Any(f =>
                    string.Equals(NormalizeFolderName(f), newKey, StringComparison.OrdinalIgnoreCase)))
                _boundGraph.SceneFolders.Add(newKey);

            if (_boundGraph.SceneFolderParents != null && _boundGraph.SceneFolderParents.Count > 0)
            {
                var next = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in _boundGraph.SceneFolderParents)
                {
                    string child = string.Equals(NormalizeFolderName(kv.Key), oldKey, StringComparison.OrdinalIgnoreCase)
                        ? newKey
                        : NormalizeFolderName(kv.Key);
                    string parent = string.Equals(NormalizeFolderName(kv.Value), oldKey, StringComparison.OrdinalIgnoreCase)
                        ? newKey
                        : NormalizeFolderName(kv.Value);
                    if (string.IsNullOrEmpty(child) || string.IsNullOrEmpty(parent))
                        continue;
                    if (string.Equals(child, parent, StringComparison.OrdinalIgnoreCase))
                        continue;
                    next[child] = parent;
                }
                _boundGraph.SceneFolderParents = next;
            }

            RenameFolderFlagKey(_boundGraph.SceneFolderVisible, oldKey, newKey);
            RenameFolderFlagKey(_boundGraph.SceneFolderPhysicsEnabled, oldKey, newKey);
            RenameFolderFlagKey(_boundGraph.SceneFolderUpdateEnabled, oldKey, newKey);
            _boundGraph.InvalidateLayerEffectiveCache();

            if (_collapsedFolders.Remove(oldKey))
                _collapsedFolders.Add(newKey);
            PersistCollapsedFolders();

            if (_folderProxies.TryGetValue(oldKey, out var proxy))
            {
                _folderProxies.Remove(oldKey);
                proxy.SetFolderKey(newKey);
                _folderProxies[newKey] = proxy;
            }

            _boundGraph.IsDirty = true;
            _boundGraph.BumpStructureVersion();
            return true;
        }

        /// <summary>
        /// Builds Scene Graph top-level rows: ungrouped roots, plus folder proxies.
        /// Nodes with a <see cref="GraphNode.FolderName"/> appear under that folder
        /// (with their children nested as usual). Transform parent links are unchanged —
        /// this is display-only grouping.
        /// During Vis Scan, results are flat lists under type folders (Lights, Nodes, …).
        /// </summary>
        public List<GraphNode> BuildDisplayRoots(IEnumerable<GraphNode> graphRoots)
        {
            if (_visibilityAllow != null)
                return BuildVisScanDisplayRoots();

            var allNodes = new List<GraphNode>();
            foreach (var r in graphRoots)
            {
                if (r is SceneFolderNode) continue;
                if (ShouldHideRoot(r)) continue;
                CollectNodesRecursive(r, allNodes);
            }

            // Preserve first-seen order for stable folder membership.
            var indexed = new List<(GraphNode node, int index)>();
            for (int i = 0; i < allNodes.Count; i++)
            {
                var n = allNodes[i];
                if (!string.IsNullOrEmpty(Filter) && !NodeMatchesFilter(n, Filter))
                    continue;
                indexed.Add((n, i));
            }

            var unfolderedRoots = new List<(GraphNode node, int index)>();
            var folderMembers = new Dictionary<string, List<(GraphNode node, int index)>>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in indexed)
            {
                string folder = NormalizeFolderName(item.node.FolderName);
                if (string.IsNullOrEmpty(folder))
                {
                    // Only true scene roots with no folder stay at the top level.
                    if (item.node.Parent == null)
                        unfolderedRoots.Add(item);
                    continue;
                }

                // Top-of-folder entry: root, or parent is outside this folder.
                if (!IsTopLevelFolderMember(item.node, folder))
                    continue;

                if (!folderMembers.TryGetValue(folder, out var list))
                {
                    list = new List<(GraphNode node, int index)>();
                    folderMembers[folder] = list;
                }
                list.Add(item);
            }

            // Empty folders registered on the graph still appear.
            if (_boundGraph?.SceneFolders != null)
            {
                foreach (var registered in _boundGraph.SceneFolders)
                {
                    string key = NormalizeFolderName(registered);
                    if (string.IsNullOrEmpty(key)) continue;
                    if (!folderMembers.ContainsKey(key))
                        folderMembers[key] = new List<(GraphNode node, int index)>();
                }
            }

            var display = new List<GraphNode>();
            var usedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Build every layer proxy + direct members first.
            foreach (var folder in folderMembers.Keys)
            {
                usedFolders.Add(folder);
                if (!_folderProxies.TryGetValue(folder, out var proxy))
                {
                    proxy = new SceneFolderNode(folder);
                    _folderProxies[folder] = proxy;
                }

                proxy.BoundGraph = _boundGraph;
                proxy.UsesLayerCascade = true;
                proxy.Members.Clear();
                proxy.ChildFolders.Clear();
                var members = folderMembers[folder];
                if (members.Count > 1)
                    members.Sort((a, b) => a.index.CompareTo(b.index));
                for (int mi = 0; mi < members.Count; mi++)
                    proxy.Members.Add(members[mi].node);
            }

            // Nest layers from SceneFolderParents (orphan / cyclic parents stay top-level).
            var nestedChildren = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var parents = _boundGraph?.SceneFolderParents;
            if (parents != null)
            {
                foreach (var folder in usedFolders)
                {
                    if (!parents.TryGetValue(folder, out var parentRaw))
                        continue;
                    string parentKey = NormalizeFolderName(parentRaw);
                    if (string.IsNullOrEmpty(parentKey) || !usedFolders.Contains(parentKey))
                        continue;
                    if (string.Equals(folder, parentKey, StringComparison.OrdinalIgnoreCase))
                        continue;
                    // Cycle guard: parent must not already live under this folder.
                    if (IsFolderAncestor(folder, parentKey))
                        continue;

                    _folderProxies[parentKey].ChildFolders.Add(_folderProxies[folder]);
                    nestedChildren.Add(folder);
                }

                foreach (var folder in usedFolders)
                {
                    var kids = _folderProxies[folder].ChildFolders;
                    if (kids.Count > 1)
                    {
                        kids.Sort((a, b) =>
                            string.Compare(a.FolderKey, b.FolderKey, StringComparison.OrdinalIgnoreCase));
                    }
                }
            }

            // Stable CombinedChildren for tree walks (avoids List alloc in GetChildren).
            foreach (var folder in usedFolders)
                _folderProxies[folder].RebuildCombinedChildren();

            // Ungrouped roots first (stable order), then top-level layers A–Z.
            if (unfolderedRoots.Count > 1)
                unfolderedRoots.Sort((a, b) => a.index.CompareTo(b.index));
            for (int i = 0; i < unfolderedRoots.Count; i++)
                display.Add(unfolderedRoots[i].node);

            if (usedFolders.Count > 0)
            {
                var topFolders = new List<string>(usedFolders.Count);
                foreach (var folder in usedFolders)
                {
                    if (!nestedChildren.Contains(folder))
                        topFolders.Add(folder);
                }
                topFolders.Sort(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < topFolders.Count; i++)
                    display.Add(_folderProxies[topFolders[i]]);
            }

            foreach (var key in _folderProxies.Keys.ToList())
            {
                if (!usedFolders.Contains(key))
                    _folderProxies.Remove(key);
            }

            return display;
        }

        /// <summary>
        /// Vis Scan view: one folder per entity kind, members listed flat (no hierarchy).
        /// </summary>
        private List<GraphNode> BuildVisScanDisplayRoots()
        {
            // Stable display order (not A–Z — matches Create menu-ish groupings).
            string[] categoryOrder =
            {
                "Lights",
                "Cameras",
                "Nodes",
                "Transforms",
                "Sounds",
                "Particles",
                "Collisions",
                "Other"
            };

            var buckets = new Dictionary<string, List<GraphNode>>(StringComparer.OrdinalIgnoreCase);
            foreach (var cat in categoryOrder)
                buckets[cat] = new List<GraphNode>();

            foreach (var node in _visibilityAllow!)
            {
                if (node == null || node is SceneFolderNode)
                    continue;
                if (ShouldHideRoot(node))
                    continue;
                if (!string.IsNullOrEmpty(Filter) && !NodeMatchesFilter(node, Filter))
                    continue;

                string cat = ClassifyVisScanCategory(node);
                if (!buckets.TryGetValue(cat, out var list))
                {
                    list = new List<GraphNode>();
                    buckets[cat] = list;
                }
                list.Add(node);
            }

            var display = new List<GraphNode>();
            var usedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddCategory(string cat)
            {
                if (!buckets.TryGetValue(cat, out var members) || members.Count == 0)
                    return;

                members.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

                usedFolders.Add(cat);
                if (!_folderProxies.TryGetValue(cat, out var proxy))
                {
                    proxy = new SceneFolderNode(cat);
                    _folderProxies[cat] = proxy;
                }

                proxy.BoundGraph = null;
                proxy.UsesLayerCascade = false;
                proxy.ChildFolders.Clear();
                proxy.Members.Clear();
                proxy.Members.AddRange(members);
                display.Add(proxy);
            }

            foreach (var cat in categoryOrder)
                AddCategory(cat);

            foreach (var cat in buckets.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                if (!usedFolders.Contains(cat))
                    AddCategory(cat);
            }

            foreach (var key in _folderProxies.Keys.ToList())
            {
                if (!usedFolders.Contains(key))
                    _folderProxies.Remove(key);
            }

            return display;
        }

        internal static string ClassifyVisScanCategory(GraphNode node)
        {
            if (node.GetComponent<GameLight3D>() != null)
                return "Lights";
            if (node.GetComponent<CameraComponent>() != null)
                return "Cameras";
            if (node is SoundNode)
                return "Sounds";
            if (node is ParticleFXNode)
                return "Particles";
            if (node is CollisionBoxNode)
                return "Collisions";
            if (node is Virtual3D.World.TransformNode)
                return "Transforms";
            if (node.GetComponent<StaticMeshComponent>() != null
                || node.GetComponent<SkeletalMeshComponent>() != null
                || node.GetComponent<WaterComponent>() != null)
                return "Nodes";
            return "Other";
        }

        private static void CollectNodesRecursive(GraphNode node, List<GraphNode> into)
        {
            into.Add(node);
            foreach (var child in node.Children.OfType<GraphNode>())
                CollectNodesRecursive(child, into);
        }

        private static bool IsTopLevelFolderMember(GraphNode node, string folderKey)
        {
            if (node.Parent is not GraphNode parent)
                return true;
            return !string.Equals(NormalizeFolderName(parent.FolderName), folderKey, StringComparison.OrdinalIgnoreCase);
        }

        public string GetLabel(GraphNode item)
        {
            if (item is ModifiersFolderNode)
                return Loc.T("Modifiers");
            if (item is ModifierProxyNode proxy)
                return Loc.T(proxy.Modifier?.DisplayName ?? proxy.Name ?? "Modifier");
            return item.Name ?? "Node";
        }

        public IEnumerable<GraphNode> GetChildren(GraphNode item)
        {
            if (item is SceneFolderNode folder)
            {
                if (string.IsNullOrEmpty(Filter))
                    return folder.CombinedChildren;

                var folderChildren = new List<GraphNode>(folder.ChildFolders.Count + folder.Members.Count);
                for (int i = 0; i < folder.ChildFolders.Count; i++)
                {
                    var childFolder = folder.ChildFolders[i];
                    if (NodeMatchesFilter(childFolder, Filter))
                        folderChildren.Add(childFolder);
                }
                for (int i = 0; i < folder.Members.Count; i++)
                {
                    var member = folder.Members[i];
                    if (NodeMatchesFilter(member, Filter))
                        folderChildren.Add(member);
                }
                return folderChildren;
            }

            if (item is ModifiersFolderNode modsFolder)
                return GetModifierProxies(modsFolder.OwnerNode);

            if (item is ModifierProxyNode)
                return Array.Empty<GraphNode>();

            // Vis Scan lists entities flat under type folders — no nested children.
            if (_visibilityAllow != null)
                return Array.Empty<GraphNode>();

            // Children with a different FolderName are shown under that folder instead
            // (display-only — Parent is unchanged).
            string parentFolder = NormalizeFolderName(item.FolderName);
            var list = new List<GraphNode>();
            var children = item.Children;
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is GraphNode c && ShowsChildInTree(c, parentFolder))
                    list.Add(c);
            }
            if (item.Modifiers.Count > 0)
                list.Insert(0, GetOrCreateModifiersFolder(item));

            if (string.IsNullOrEmpty(Filter)) return list;

            var filtered = new List<GraphNode>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                var c = list[i];
                if (c is ModifiersFolderNode || c is ModifierProxyNode || NodeMatchesFilter(c, Filter))
                    filtered.Add(c);
            }
            return filtered;
        }

        private ModifiersFolderNode GetOrCreateModifiersFolder(GraphNode owner)
        {
            if (!_modifiersFolders.TryGetValue(owner, out var folder) || folder == null)
            {
                folder = new ModifiersFolderNode(owner);
                _modifiersFolders[owner] = folder;
            }
            return folder;
        }

        private IEnumerable<GraphNode> GetModifierProxies(GraphNode owner)
        {
            var result = new List<GraphNode>();
            foreach (var mod in owner.Modifiers)
            {
                if (!_modifierProxies.TryGetValue(mod, out var proxy) || proxy == null)
                {
                    proxy = new ModifierProxyNode(owner, mod);
                    _modifierProxies[mod] = proxy;
                }
                else
                {
                    proxy.RefreshLabel();
                }
                result.Add(proxy);
            }
            return result;
        }

        public ModifierProxyNode? FindModifierProxy(Virtual3D.World.Modifiers.NodeModifier? modifier)
        {
            if (modifier == null) return null;
            if (_modifierProxies.TryGetValue(modifier, out var proxy) && proxy != null)
                return proxy;
            if (modifier.Source == null) return null;
            foreach (var p in GetModifierProxies(modifier.Source))
            {
                if (p is ModifierProxyNode mp && ReferenceEquals(mp.Modifier, modifier))
                    return mp;
            }
            return null;
        }

        public ModifiersFolderNode? FindModifiersFolder(GraphNode? owner)
        {
            if (owner == null || owner.Modifiers.Count == 0) return null;
            return GetOrCreateModifiersFolder(owner);
        }

        private static bool ShouldHideRoot(GraphNode r)
            => string.Equals(r.Name, "Translation Gizmo", StringComparison.Ordinal);

        public bool IsExpanded(GraphNode item)
        {
            // Visibility scan keeps entity and folder rows open so the result is a list.
            // Do not write the scene's saved collapsed-folder set. Modifier rows stay as the user left them.
            if (_visibilityAllow != null && item is not ModifiersFolderNode && item is not ModifierProxyNode)
                return true;
            if (item is SceneFolderNode folder)
                return !_collapsedFolders.Contains(folder.FolderKey);
            return _expanded.Contains(item);
        }

        public void SetExpanded(GraphNode item, bool expanded)
        {
            if (_visibilityAllow != null)
            {
                if (item is ModifiersFolderNode || item is ModifierProxyNode)
                {
                    if (expanded) _expanded.Add(item);
                    else _expanded.Remove(item);
                }
                return;
            }

            if (item is SceneFolderNode folder)
            {
                bool wasCollapsed = _collapsedFolders.Contains(folder.FolderKey);
                if (expanded)
                    _collapsedFolders.Remove(folder.FolderKey);
                else
                    _collapsedFolders.Add(folder.FolderKey);
                if (wasCollapsed == expanded)
                    PersistCollapsedFolders();
                return;
            }

            if (expanded) _expanded.Add(item);
            else _expanded.Remove(item);
        }

        public bool HasChildren(GraphNode item)
        {
            if (item is SceneFolderNode folder)
            {
                if (string.IsNullOrEmpty(Filter))
                    return folder.ChildFolders.Count > 0 || folder.Members.Count > 0;
                for (int i = 0; i < folder.ChildFolders.Count; i++)
                {
                    if (NodeMatchesFilter(folder.ChildFolders[i], Filter))
                        return true;
                }
                for (int i = 0; i < folder.Members.Count; i++)
                {
                    if (NodeMatchesFilter(folder.Members[i], Filter))
                        return true;
                }
                return false;
            }

            if (item is ModifiersFolderNode modsFolder)
                return modsFolder.OwnerNode.Modifiers.Count > 0;

            if (item is ModifierProxyNode)
                return false;

            // Vis Scan: flat members under type folders.
            if (_visibilityAllow != null)
                return false;

            if (item.Modifiers.Count > 0)
                return true;

            string parentFolder = NormalizeFolderName(item.FolderName);
            foreach (var child in item.Children)
            {
                if (child is not GraphNode graphChild)
                    continue;
                if (!ShowsChildInTree(graphChild, parentFolder))
                    continue;
                if (string.IsNullOrEmpty(Filter) || NodeMatchesFilter(graphChild, Filter))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Display-only: a child with a different folder is listed under that folder, not under this row.
        /// </summary>
        private static bool ShowsChildInTree(GraphNode child, string parentFolder)
        {
            if (child.IsEditorTransient && child is not ModifiersFolderNode and not ModifierProxyNode)
                return false;
            string childFolder = NormalizeFolderName(child.FolderName);
            if (string.IsNullOrEmpty(childFolder))
                return true;
            return string.Equals(childFolder, parentFolder, StringComparison.OrdinalIgnoreCase);
        }

        public Tex2D? GetIcon(GraphNode item)
        {
            if (item is SceneFolderNode) return ProceduralIcons.Layers;
            if (item is ModifiersFolderNode) return ProceduralIcons.Folder;
            if (item is ModifierProxyNode) return ProceduralIcons.Settings;
            if (item is SoundNode) return ProceduralIcons.Audio;
            if (item is ParticleFXNode) return ProceduralIcons.PFX32;
            if (item is Virtual3D.World.TransformNode) return ProceduralIcons.Node;
            if (item.GetComponent<GameLight3D>() != null) return ProceduralIcons.Light;
            if (item.GetComponent<CameraComponent>() != null) return ProceduralIcons.SceneView;
            if (!string.IsNullOrWhiteSpace(item.LogicGraphPath) || item.LogicGraph != null)
                return ProceduralIcons.LogicGraph32;
            return ProceduralIcons.Node;
        }

        public void ExpandNode(GraphNode item, bool expanded = true) => SetExpanded(item, expanded);

        public SceneFolderNode? FindFolderProxy(string? folderName)
        {
            string key = NormalizeFolderName(folderName);
            if (string.IsNullOrEmpty(key)) return null;
            return _folderProxies.TryGetValue(key, out var proxy) ? proxy : null;
        }

        public bool NodeMatchesFilter(GraphNode node, string query)
        {
            if (string.IsNullOrEmpty(query)) return true;
            if (node is SceneFolderNode folder)
            {
                if (folder.FolderKey.Contains(query, StringComparison.OrdinalIgnoreCase))
                    return true;
                for (int i = 0; i < folder.ChildFolders.Count; i++)
                {
                    if (NodeMatchesFilter(folder.ChildFolders[i], query))
                        return true;
                }
                return folder.Members.Any(m => NodeMatchesFilter(m, query));
            }

            if ((node.Name ?? "Node").Contains(query, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(node.FolderName)
                && node.FolderName.Contains(query, StringComparison.OrdinalIgnoreCase))
                return true;
            foreach (var child in node.Children.OfType<GraphNode>())
            {
                if (NodeMatchesFilter(child, query))
                    return true;
            }
            return false;
        }

        public void AutoExpandMatching(IEnumerable<GraphNode> nodes, string query)
        {
            if (string.IsNullOrEmpty(query)) return;
            foreach (var node in nodes)
            {
                if (node is SceneFolderNode folder)
                {
                    if (NodeMatchesFilter(folder, query))
                    {
                        SetExpanded(folder, true);
                        AutoExpandMatching(folder.ChildFolders, query);
                        AutoExpandMatching(folder.Members, query);
                    }
                    continue;
                }

                if (NodeMatchesFilter(node, query))
                {
                    _expanded.Add(node);
                    string folderKey = NormalizeFolderName(node.FolderName);
                    if (!string.IsNullOrEmpty(folderKey) && node.Parent == null)
                    {
                        var proxy = FindFolderProxy(folderKey);
                        if (proxy != null)
                            SetExpanded(proxy, true);
                    }
                    AutoExpandMatching(node.Children.OfType<GraphNode>(), query);
                }
            }
        }
    }

    public class ISceneGraph : IWindow
    {
        private IGenericTreeView<GraphNode> _treeView;
        private SceneGraphProvider _provider;
        private TextInput? _searchBar;
        private TextButton? _visScanBtn;
        private TextButton? _newFolderBtn;
        private IVerticalMenu? _contextMenu;
        private GraphNode? _lastRevealedSelection;
        private int _appliedStructureVersion = -1;
        private bool _haveGraphVersion;
        private string _appliedFilter = "";
        private int _appliedVisStamp;
        private bool _visScanActive;
        private GameGraph? _visScanGraph;

        public ISceneGraph()
        {
            Title = Loc.T("Scene Graph");
            BackgroundColor = new Vector4(0.12f, 0.12f, 0.15f, 1.0f);
            EnableScrollbar = true;

            _provider = new SceneGraphProvider();
            _treeView = new IGenericTreeView<GraphNode>
            {
                Provider = _provider,
                Position = Vector2.Zero,
                IsItemSelectedExtra = n => EditorGlobals.IsNodeSelected(n)
            };

            _treeView.OnItemSelected = (node) =>
            {
                if (node is SceneFolderNode folder)
                {
                    _provider.SetExpanded(folder, !_provider.IsExpanded(folder));
                    _treeView.RequestRebuild();
                    return;
                }

                if (node is ModifiersFolderNode modsFolder)
                {
                    _provider.SetExpanded(modsFolder, !_provider.IsExpanded(modsFolder));
                    _treeView.RequestRebuild();
                    return;
                }

                if (node is ModifierProxyNode proxy)
                {
                    VirtualEditor.Modifiers.ModifierSession.Edit(proxy.Modifier);
                    return;
                }

                bool shift = Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.LeftShift)
                    || Virtual3D.Input.GameInput.IsKeyDown(OpenTK.Windowing.GraphicsLibraryFramework.Keys.RightShift);
                if (shift)
                    EditorGlobals.ToggleNodeInSelection(node);
                else
                    EditorGlobals.SetSelection(node, node, pinPropertyTarget: false);
                GlobalWindows.Properties?.ForceRefresh();
            };

            _treeView.OnItemDoubleClicked = (node) =>
            {
                if (node is SceneFolderNode folder)
                {
                    _provider.SetExpanded(folder, true);
                    _treeView.RequestRebuild();
                    return;
                }

                if (node is ModifiersFolderNode modsFolder)
                {
                    _provider.SetExpanded(modsFolder, true);
                    _treeView.RequestRebuild();
                    return;
                }

                if (node is ModifierProxyNode proxy)
                {
                    VirtualEditor.Modifiers.ModifierSession.Edit(proxy.Modifier);
                    return;
                }

                EditorGlobals.SetSelection(node, node, pinPropertyTarget: false);
                GlobalWindows.Properties?.ForceRefresh();
                GlobalWindows.SceneView?.FrameOnNode(node);
            };

            _treeView.OnRightClick = (node, screenPos) =>
            {
                if (node is SceneFolderNode folder)
                {
                    ShowFolderContextMenu(folder, screenPos);
                    return;
                }

                if (node is ModifiersFolderNode || node is ModifierProxyNode)
                    return;

                EditorGlobals.SetSelection(node, node, pinPropertyTarget: false);
                GlobalWindows.Properties?.ForceRefresh();
                ShowNodeContextMenu(node, screenPos);
            };

            AddChild(_treeView);

            // Setup ToolBar
            var toolBar = new IToolBar();
            toolBar.Size = new Vector2(toolBar.Size.X, 32);
            toolBar.PaddingLeft = 4f;
            toolBar.PaddingRight = 4f;
            toolBar.AutoSizeTools = false;

            _searchBar = new TextInput
            {
                Placeholder = Loc.T("Search scene nodes..."),
                Size = new Vector2(220, 28),
                TextScale = 0.72f,
                Tooltip = Loc.T("Search scene nodes by name")
            };
            _searchBar.OnTextChanged = (text) =>
            {
                _provider.Filter = text;
                _treeView.RequestRebuild();
                if (!string.IsNullOrEmpty(text) && EditorGlobals.CurrentGraph != null)
                {
                    var display = _provider.BuildDisplayRoots(EditorGlobals.CurrentGraph.Roots);
                    _provider.AutoExpandMatching(display, text);
                }
            };
            toolBar.AddTool(_searchBar);

            _visScanBtn = new TextButton
            {
                Text = Loc.T("Vis Scan"),
                Size = new Vector2(84, 24),
                TextScale = 0.7f,
                ShowBody = true,
                Tooltip = Loc.T("List entities visible to the editor camera (V)")
            };
            _visScanBtn.OnClick = ToggleVisScan;
            toolBar.AddTool(_visScanBtn);

            _newFolderBtn = new TextButton
            {
                Text = Loc.T("New Layer"),
                Size = new Vector2(88, 24),
                TextScale = 0.7f,
                ShowBody = true,
                Tooltip = Loc.T("Create an empty Scene Graph layer")
            };
            _newFolderBtn.OnClick = () =>
            {
                OpenFolderNamePopup(Loc.T("Create Layer"), "Layer", name =>
                {
                    if (_provider.EnsureFolder(name))
                        _treeView.RequestRebuild();
                });
            };
            toolBar.AddTool(_newFolderBtn);

            ToolBar = toolBar;
        }

        public void ToggleVisScan()
        {
            if (_visScanActive)
                EndVisScan();
            else
                BeginVisScan();
        }

        private void BeginVisScan()
        {
            GameGraph? graph = EditorGlobals.CurrentGraph;
            CameraComponent? cam = EditorGlobals.EditorCamera;
            GraphNode? camNode = cam?.Owner;
            if (graph == null || cam == null || camNode == null)
                return;

            Matrix4 parentWorld = camNode.Parent is GraphNode parent ? parent.WorldMatrix : Matrix4.Identity;
            camNode.UpdateWorldTransform(parentWorld);

            var frustum = new Frustum();
            frustum.Extract(cam.GetViewMatrix() * cam.GetProjectionMatrix());

            var visible = new HashSet<GraphNode>();
            graph.CollectFrustumVisibleNodes(frustum, visible);

            _visScanActive = true;
            _visScanGraph = graph;
            _provider.SetVisibilityAllow(visible);
            if (_visScanBtn != null)
            {
                _visScanBtn.Text = Loc.T("Cancel");
                _visScanBtn.Tooltip = Loc.T("Restore the full scene graph (V)");
            }
            _haveGraphVersion = false;
            SyncTreeContents();
        }

        private void EndVisScan(bool syncTree = true)
        {
            _visScanActive = false;
            _visScanGraph = null;
            _provider.SetVisibilityAllow(null);
            if (_visScanBtn != null)
            {
                _visScanBtn.Text = Loc.T("Vis Scan");
                _visScanBtn.Tooltip = Loc.T("List entities visible to the editor camera (V)");
            }
            _haveGraphVersion = false;
            if (syncTree)
                SyncTreeContents();
        }

        private void ShowFolderContextMenu(SceneFolderNode folder, Vector2 screenPos)
        {
            if (_contextMenu == null)
                _contextMenu = new IVerticalMenu();

            _contextMenu.ClearChildren();
            _contextMenu.AddItem(new IMenuItem(Loc.T("Select All in Layer"), () =>
            {
                if (folder.Members.Count == 0)
                {
                    GameUI.ActiveContextMenu = null;
                    return;
                }

                GraphNode primary = folder.Members[0];
                EditorGlobals.SetNodeSelection(folder.Members, primary);
                GlobalWindows.Properties?.ForceRefresh();
                GameUI.ActiveContextMenu = null;
            }));
            _contextMenu.AddItem(new IMenuItem(
                _provider.IsExpanded(folder) ? Loc.T("Collapse Layer") : Loc.T("Expand Layer"),
                () =>
                {
                    _provider.SetExpanded(folder, !_provider.IsExpanded(folder));
                    _treeView.RequestRebuild();
                    GameUI.ActiveContextMenu = null;
                }));
            _contextMenu.AddItem(new IMenuItem(Loc.T("New Nested Layer"), () =>
            {
                GameUI.ActiveContextMenu = null;
                OpenFolderNamePopup(Loc.T("Create Layer"), "Layer", name =>
                {
                    if (_provider.EnsureFolder(name, folder.FolderKey))
                    {
                        _provider.SetExpanded(folder, true);
                        _treeView.RequestRebuild();
                    }
                });
            }));
            _contextMenu.AddItem(new IMenuItem(Loc.T("Rename Layer"), () =>
            {
                GameUI.ActiveContextMenu = null;
                OpenFolderNamePopup(Loc.T("Rename Layer"), folder.FolderKey, name =>
                {
                    if (_provider.RenameFolder(folder.FolderKey, name))
                        _treeView.RequestRebuild();
                });
            }));
            if (folder.Members.Count == 0)
            {
                _contextMenu.AddItem(new IMenuItem(Loc.T("Delete Layer"), () =>
                {
                    _provider.DeleteFolder(folder.FolderKey);
                    GameUI.ActiveContextMenu = null;
                    _haveGraphVersion = false;
                    _treeView.RequestRebuild();
                }));
            }

            if (OwnerUI != null && !OwnerUI.Roots.Contains(_contextMenu))
                OwnerUI.AddControl(_contextMenu);

            _contextMenu.Open(screenPos);
            _contextMenu.Focus();
        }

        private void ShowNodeContextMenu(GraphNode node, Vector2 screenPos)
        {
            if (_contextMenu == null)
                _contextMenu = new IVerticalMenu();

            _contextMenu.ClearChildren();
            if (EditorNodeCommands.CanDeleteNode(node))
            {
                _contextMenu.AddItem(new IMenuItem(Loc.T("Delete Node"), () =>
                {
                    EditorNodeCommands.DeleteNode(node);
                    GameUI.ActiveContextMenu = null;
                }));
            }
            _contextMenu.AddItem(new IMenuItem(Loc.T("Add to Layer…"), () =>
            {
                GameUI.ActiveContextMenu = null;
                OpenFolderNamePopup(Loc.T("Add to Layer"), "Layer", name =>
                {
                    if (string.IsNullOrWhiteSpace(name) || EditorGlobals.CurrentGraph == null)
                        return;
                    string key = SceneGraphProvider.NormalizeFolderName(name);
                    node.FolderName = key;
                    _provider.EnsureFolder(key);
                    _treeView.RequestRebuild();
                });
            }));

            if (_contextMenu.Children.Count == 0)
                return;

            if (OwnerUI != null && !OwnerUI.Roots.Contains(_contextMenu))
                OwnerUI.AddControl(_contextMenu);

            _contextMenu.Open(screenPos);
            _contextMenu.Focus();
        }

        private IFolderNamePopup? _folderNamePopup;

        private void OpenFolderNamePopup(string title, string initialName, Action<string> onApply)
        {
            if (OwnerUI == null) return;
            if (_folderNamePopup != null)
            {
                OwnerUI.RemoveControl(_folderNamePopup);
                _folderNamePopup = null;
            }

            _folderNamePopup = new IFolderNamePopup(title, initialName);
            _folderNamePopup.OnApply = name =>
            {
                onApply(name);
                if (_folderNamePopup != null)
                {
                    OwnerUI.RemoveControl(_folderNamePopup);
                    _folderNamePopup = null;
                }
            };
            _folderNamePopup.OnClosed = () =>
            {
                if (_folderNamePopup != null)
                {
                    OwnerUI.RemoveControl(_folderNamePopup);
                    _folderNamePopup = null;
                }
            };
            _folderNamePopup.Position = new Vector2(
                Math.Max(40f, Size.X * 0.5f - 100f),
                Math.Max(80f, Size.Y * 0.35f));
            OwnerUI.AddControl(_folderNamePopup);
            _folderNamePopup.FocusInput();
        }

        /// <summary>Expand a node row in the tree (used by tutorial docs capture).</summary>
        public void ExpandNode(GraphNode node, bool expanded = true)
        {
            _provider.ExpandNode(node, expanded);
            _treeView.RequestRebuild();
        }

        public override void OnUpdate(FrameEventArgs args)
        {
            if (IsVisibleInHierarchy)
            {
                SyncTreeContents();
                SyncSelection();
            }

            base.OnUpdate(args);
            if (!IsVisibleInHierarchy)
                return;

            // Search fills the toolbar, leaving room for Vis Scan and New Folder on its right.
            if (_searchBar != null && ToolBar != null)
            {
                float reserved = 0f;
                int gaps = 0;
                if (_visScanBtn != null)
                {
                    reserved += _visScanBtn.Size.X;
                    gaps++;
                }
                if (_newFolderBtn != null)
                {
                    reserved += _newFolderBtn.Size.X;
                    gaps++;
                }
                if (gaps > 0)
                    reserved += gaps * ToolBar.Interval;
                float targetWidth = (Size.X - 2) - ToolBar.PaddingLeft - ToolBar.PaddingRight - reserved;
                if (targetWidth < 48f)
                    targetWidth = 48f;
                if (_searchBar.Size.X != targetWidth)
                {
                    _searchBar.Size = new Vector2(targetWidth, _searchBar.Size.Y);
                    ToolBar.SetToolVerticalOffset(_searchBar, 0); // Force layout tools update
                }
            }

            // Keep toolbar width in sync
            if (ToolBar != null && ToolBar.Size.X != Size.X - 2)
            {
                ToolBar.Size = new Vector2(Size.X - 2, ToolBar.Size.Y);
            }

            // Size tree to full content height so scrolled rows stay inside hit-test bounds.
            // Clamping to the window viewport broke selection below the initial view.
            float contentOffset = GetContentOffset();
            float viewportH = Math.Max(100f, Size.Y - contentOffset);
            float treeH = Math.Max(_treeView.GetContentHeight(), viewportH);
            float treeW = GetVisualContentWidth();
            if (Math.Abs(_treeView.Size.X - treeW) > 0.5f || Math.Abs(_treeView.Size.Y - treeH) > 0.5f)
                _treeView.Size = new Vector2(treeW, treeH);
        }

        /// <summary>Highlight the properties selection and open ancestor rows before layout measures height.</summary>
        private void SyncSelection()
        {
            GraphNode? selected = null;
            if (EditorGlobals.PropertyTarget is Virtual3D.World.Modifiers.NodeModifier activeMod)
            {
                selected = _provider.FindModifierProxy(activeMod);
                if (selected != null && activeMod.Source != null)
                {
                    var modsFolder = _provider.FindModifiersFolder(activeMod.Source);
                    if (modsFolder != null)
                        ExpandNode(modsFolder, expanded: true);
                }
            }
            selected ??= EditorGlobals.SelectedNode
                ?? (EditorGlobals.SelectedObject as GraphNode);

            if (selected != null)
            {
                if (!ReferenceEquals(selected, _lastRevealedSelection))
                {
                    if (selected is ModifierProxyNode proxy)
                        RevealModifierProxyInTree(proxy);
                    else
                        RevealNodeInTree(selected);
                    _lastRevealedSelection = selected;
                }
                _treeView.SetSelected(selected);
            }
            else
            {
                _lastRevealedSelection = null;
                _treeView.SetSelected(null);
            }
        }

        /// <summary>
        /// Rebuild display roots only when the graph shape or the search filter changes.
        /// A per-frame string of every node was stalling the tree and left row height stale,
        /// so rows past the old height were not drawn until a node was opened or closed.
        /// </summary>
        private void SyncTreeContents()
        {
            GameGraph? graph = EditorGlobals.CurrentGraph;
            if (graph == null)
            {
                if (_visScanActive)
                    EndVisScan(syncTree: false);
                _provider.BindGraph(null);
                _haveGraphVersion = false;
                _appliedStructureVersion = -1;
                _appliedFilter = _provider.Filter ?? "";
                _appliedVisStamp = _provider.VisibilityStamp;
                _treeView.SetRoots(Array.Empty<GraphNode>(), force: true);
                return;
            }

            if (_visScanActive && !ReferenceEquals(graph, _visScanGraph))
                EndVisScan(syncTree: false);

            _provider.BindGraph(graph);
            // Prefer StructureVersion (bumped on add/remove/reparent) over a per-frame full-tree hash.
            int version = graph.StructureVersion;
            string filter = _provider.Filter ?? "";
            int visStamp = _provider.VisibilityStamp;
            bool changed = !_haveGraphVersion
                || version != _appliedStructureVersion
                || !string.Equals(filter, _appliedFilter, StringComparison.Ordinal)
                || visStamp != _appliedVisStamp;
            _appliedStructureVersion = version;
            _haveGraphVersion = true;
            _appliedFilter = filter;
            _appliedVisStamp = visStamp;
            if (!changed)
                return;

            var displayRoots = _provider.BuildDisplayRoots(graph.Roots);
            _treeView.SetRoots(displayRoots, force: true);
        }

        /// <summary>Force the next SyncTreeContents to rebuild rows (create/delete/reparent).</summary>
        public void NotifyGraphStructureChanged()
        {
            _haveGraphVersion = false;
            _treeView.RequestRebuild();
            SyncTreeContents();
        }

        /// <summary>Expand all ancestors of <paramref name="node"/> and scroll it into view.</summary>
        public void RevealNodeInTree(GraphNode node)
        {
            if (node == null || node is SceneFolderNode || node is ModifiersFolderNode || node is ModifierProxyNode)
                return;

            if (_visScanActive)
            {
                // Vis Scan groups by type folder, not scene FolderName / parent chain.
                var typeFolder = _provider.FindFolderProxy(SceneGraphProvider.ClassifyVisScanCategory(node));
                if (typeFolder != null)
                    _provider.ExpandNode(typeFolder, expanded: true);
            }
            else
            {
                // Expand folder group when the node (or an ancestor) has a FolderName.
                for (GraphNode? n = node; n != null; n = n.Parent as GraphNode)
                {
                    var folder = _provider.FindFolderProxy(n.FolderName);
                    if (folder != null)
                    {
                        _provider.ExpandNode(folder, expanded: true);
                        break;
                    }
                }

                // Expand from root down so parent rows are open before we measure Y.
                var chain = new List<GraphNode>();
                for (GraphNode? n = node.Parent as GraphNode; n != null; n = n.Parent as GraphNode)
                    chain.Add(n);
                for (int i = chain.Count - 1; i >= 0; i--)
                    _provider.ExpandNode(chain[i], expanded: true);
            }

            _treeView.RequestRebuild();
            _treeView.SetSelected(node);

            float y = _treeView.GetItemContentY(node);
            if (y >= 0f && _scrollContainer != null)
                _scrollContainer.ScrollToContentY(y, _treeView.RowHeight);
        }

        private void RevealModifierProxyInTree(ModifierProxyNode proxy)
        {
            if (proxy?.OwnerNode == null) return;

            RevealNodeInTree(proxy.OwnerNode);
            var modsFolder = _provider.FindModifiersFolder(proxy.OwnerNode);
            if (modsFolder != null)
                _provider.ExpandNode(modsFolder, expanded: true);
            _provider.ExpandNode(proxy.OwnerNode, expanded: true);
            _treeView.RequestRebuild();
            _treeView.SetSelected(proxy);

            float y = _treeView.GetItemContentY(proxy);
            if (y >= 0f && _scrollContainer != null)
                _scrollContainer.ScrollToContentY(y, _treeView.RowHeight);
        }

        private bool _isDropTarget;

        public override void OnDragEnter(object data)
        {
            base.OnDragEnter(data);
            if (data is Virtual3D.UI.DragContent dragContent)
            {
                if (dragContent.Extension == ".fbx" || dragContent.Extension == ".v3d" || dragContent.Extension == ".cs" || dragContent.Extension == ".pk3"
                    || dragContent.Extension == ".node"
                    || ParticleFXNode.IsParticleFxPath(dragContent.FilePath)
                    || string.Equals(dragContent.Extension, ".particlefx.json", StringComparison.OrdinalIgnoreCase)
                    || SoundNode.IsAudioPath(dragContent.FilePath)
                    || dragContent.Extension == ".wav" || dragContent.Extension == ".mp3"
                    || LogicGraphSerializer.IsLogicGraphPath(dragContent.FilePath)
                    || string.Equals(dragContent.Extension, ".lgraph", StringComparison.OrdinalIgnoreCase))
                {
                    _isDropTarget = true;
                }
            }
            else if (data is GraphNode)
            {
                _isDropTarget = true;
            }
        }

        public override void OnDragLeave(object data)
        {
            base.OnDragLeave(data);
            _isDropTarget = false;
        }

        private GameNode UpgradeToGameNode(GraphNode oldNode)
        {
            if (oldNode is GameNode gameNode) return gameNode;

            var newNode = new GameNode();
            newNode.Name = oldNode.Name;
            newNode.LocalPosition = oldNode.LocalPosition;
            newNode.LocalRotation = oldNode.LocalRotation;
            newNode.LocalScale = oldNode.LocalScale;
            newNode.RenderKind = oldNode.RenderKind;
            newNode.UseODO = oldNode.UseODO;
            newNode.EnvironmentMapping = oldNode.EnvironmentMapping;
            newNode.CastShadows = oldNode.CastShadows;
            newNode.Interaction = oldNode.Interaction;
            newNode.InteractionRange = oldNode.InteractionRange;
            newNode.InteractionCollision = oldNode.InteractionCollision;
            newNode.UseOnce = oldNode.UseOnce;
            newNode.DisplayInteraction = oldNode.DisplayInteraction;
            newNode.PhysicsType = oldNode.PhysicsType;
            newNode.IsStatic = oldNode.IsStatic;
            newNode.Friction = oldNode.Friction;
            newNode.Restitution = oldNode.Restitution;
            newNode.CollisionLayer = oldNode.CollisionLayer;
            newNode.FolderName = oldNode.FolderName;
            newNode.LogicGraphPath = oldNode.LogicGraphPath;
            newNode.LogicGraph = oldNode.LogicGraph;

            // Move children
            foreach (var child in oldNode.Children.ToList())
            {
                oldNode.RemoveChild(child);
                newNode.AddChild(child);
            }

            // Move interactions (GraphNode-owned; keep them across GameNode upgrade)
            foreach (var ix in oldNode.Interactions.ToList())
            {
                oldNode.RemoveInteraction(ix);
                newNode.AddInteraction(ix);
            }

            // Replace in parent or roots
            var parent = oldNode.Parent as GraphNode;
            if (parent != null)
            {
                parent.RemoveChild(oldNode);
                parent.AddChild(newNode);
            }
            else if (EditorGlobals.CurrentGraph != null)
            {
                int index = EditorGlobals.CurrentGraph.Roots.ToList().IndexOf(oldNode);
                if (index != -1)
                {
                    EditorGlobals.CurrentGraph.Roots.Remove(oldNode);
                    EditorGlobals.CurrentGraph.Roots.Insert(index, newNode);
                }
            }

            // Sync selection if needed
            if (EditorGlobals.SelectedNode == oldNode)
            {
                EditorGlobals.SelectedNode = newNode;
                EditorGlobals.SelectedObject = newNode;
            }

            return newNode;
        }

        public override void OnDrop(object data)
        {
            base.OnDrop(data);
            _isDropTarget = false;

            if (data is GraphNode draggedNode)
            {
                if (_treeView.TryReparentDroppedNode(draggedNode, _treeView.LocalMouseHit))
                {
                    GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                    GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                }
                return;
            }

            if (data is Virtual3D.UI.DragContent dragContent && EditorGlobals.CurrentGraph != null)
            {
                if (LogicGraphSerializer.IsLogicGraphPath(dragContent.FilePath)
                    || string.Equals(dragContent.Extension, ".lgraph", StringComparison.OrdinalIgnoreCase))
                {
                    GraphNode? targetNode = _treeView.GetNodeAtPosition(_treeView.LocalMouseHit);
                    if (targetNode == null)
                    {
                        GameNodeDropHelper.ShowError(OwnerUI,
                            "No scene node found under the drop location.\n\n" +
                            "Drop logic graphs directly onto a node in the scene tree.");
                        return;
                    }

                    targetNode.LogicGraphPath = ResourceManager.NormalizePath(dragContent.FilePath);
                    Console.WriteLine($"[SceneGraph] Assigned logic graph '{targetNode.LogicGraphPath}' to '{targetNode.Name}'");

                    EditorGlobals.PropertyTargetPinned = false;
                    EditorGlobals.SetSelection(targetNode, targetNode, pinPropertyTarget: false);
                    GlobalWindows.Properties?.ForceRefresh();
                    return;
                }

                if (dragContent.Extension == ".fbx")
                {
                    Console.WriteLine($"[SceneGraph] Loading model: {dragContent.FilePath}");
                    var model = ResourceManager.LoadModel(dragContent.FilePath);
                    if (model != null && model.RootNode != null)
                    {
                        Console.WriteLine($"[SceneGraph] Loaded model successfully: {dragContent.FilePath}");
                        string nameNoExt = System.IO.Path.GetFileNameWithoutExtension(dragContent.FilePath);
                        model.RootNode.Name = nameNoExt;

                        Vector3 spawnPos = Vector3.Zero;
                        if (GlobalWindows.SceneView?.EditorCameraNode != null)
                        {
                            spawnPos = GlobalWindows.SceneView.EditorCameraNode.WorldPosition + GlobalWindows.SceneView.EditorCameraNode.Forward * 5f;
                        }
                        model.RootNode.LocalPosition = spawnPos;
                        model.RootNode.EnvironmentMapping = true;

                        EditorGlobals.CurrentGraph.AddRoot(model.RootNode);
                        EditorGlobals.SelectedNode = model.RootNode;
                        EditorGlobals.SelectedObject = model.RootNode;

                        GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                    }
                    else
                    {
                        Console.WriteLine($"[SceneGraph] Failed to load model: {dragContent.FilePath}");
                    }
                }
                else if (dragContent.Extension == ".v3d")
                {
                    Console.WriteLine($"[SceneGraph] Loading V3D scene: {dragContent.FilePath}");
                    var scene = ResourceManager.LoadV3d(dragContent.FilePath);
                    if (scene != null && scene.Roots.Count > 0)
                    {
                        Vector3 spawnPos = Vector3.Zero;
                        if (GlobalWindows.SceneView?.EditorCameraNode != null)
                        {
                            spawnPos = GlobalWindows.SceneView.EditorCameraNode.WorldPosition + GlobalWindows.SceneView.EditorCameraNode.Forward * 5f;
                        }

                        GraphNode? firstRoot = null;
                        foreach (var root in scene.Roots)
                        {
                            root.LocalPosition += spawnPos;
                            root.EnvironmentMapping = true;
                            EditorGlobals.CurrentGraph.AddRoot(root);
                            firstRoot ??= root;
                        }

                        EditorGlobals.SelectedNode = firstRoot;
                        EditorGlobals.SelectedObject = firstRoot;

                        GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                        GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                    }
                    else
                    {
                        Console.WriteLine($"[SceneGraph] Failed to load V3D scene: {dragContent.FilePath}");
                    }
                }
                else if (dragContent.Extension == ".cs")
                {
                    GraphNode? targetNodeOld = _treeView.GetNodeAtPosition(_treeView.LocalMouseHit);
                    string? targetNodePath = targetNodeOld != null
                        ? SceneSerializer.GetNodePath(targetNodeOld)
                        : null;

                    string scriptName = Path.GetFileNameWithoutExtension(dragContent.FilePath);
                    var graphResult = GameNodeDropHelper.TryCreateGraphNodeFromScript(dragContent.FilePath);

                    if (graphResult.Success && graphResult.Node != null)
                    {
                        var nodeInstance = graphResult.Node;
                        Vector3 spawnPos = Vector3.Zero;
                        if (GlobalWindows.SceneView?.EditorCameraNode != null)
                        {
                            spawnPos = GlobalWindows.SceneView.EditorCameraNode.WorldPosition +
                                       GlobalWindows.SceneView.EditorCameraNode.Forward * 5f;
                        }

                        nodeInstance.LocalPosition = spawnPos;
                        EditorGlobals.CurrentGraph.AddRoot(nodeInstance);
                        EditorGlobals.SelectedNode = nodeInstance;
                        EditorGlobals.SelectedObject = nodeInstance;

                        GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                        GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                        Console.WriteLine($"[SceneGraph] Successfully dropped GameNode script: {scriptName} at {spawnPos}");
                    }
                    else
                    {
                        var logicResult = GameNodeDropHelper.TryCreateLogicFromScript(dragContent.FilePath);
                        if (logicResult.Success && logicResult.Logic != null)
                        {
                            GraphNode? targetNode = null;
                            if (targetNodePath != null && EditorGlobals.CurrentGraph != null)
                                targetNode = SceneSerializer.FindNodeByPath(EditorGlobals.CurrentGraph, targetNodePath);

                            if (targetNode == null)
                            {
                                GameNodeDropHelper.ShowError(OwnerUI,
                                    "No scene node found under the drop location.\n\n" +
                                    "Drop NodeLogic scripts directly onto a node in the scene tree.");
                                return;
                            }

                            targetNode.AddLogic(logicResult.Logic);
                            Console.WriteLine($"[SceneGraph] Added NodeLogic {scriptName} to node {targetNode.Name} (logics={targetNode.Logics.Count})");

                            GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                            GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);

                            EditorGlobals.PropertyTargetPinned = false;
                            EditorGlobals.SetSelection((GraphNode)targetNode, targetNode, pinPropertyTarget: false);
                            GlobalWindows.Properties?.ForceRefresh();
                        }
                        else
                        {
                            var interactionResult = GameNodeDropHelper.TryCreateInteractionFromScript(dragContent.FilePath);
                            if (interactionResult.Success && interactionResult.Interaction != null)
                            {
                                GraphNode? targetNode = null;
                                if (targetNodePath != null && EditorGlobals.CurrentGraph != null)
                                    targetNode = SceneSerializer.FindNodeByPath(EditorGlobals.CurrentGraph, targetNodePath);

                                if (targetNode == null)
                                {
                                    GameNodeDropHelper.ShowError(OwnerUI,
                                        "No scene node found under the drop location.\n\n" +
                                        "Drop interaction scripts directly onto a node in the scene tree.");
                                    return;
                                }

                                targetNode.AddInteraction(interactionResult.Interaction);
                                Console.WriteLine($"[SceneGraph] Added interaction {scriptName} to node {targetNode.Name} (interactions={targetNode.Interactions.Count})");

                                GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                                GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);

                                EditorGlobals.PropertyTargetPinned = false;
                                EditorGlobals.SetSelection((GraphNode)targetNode, targetNode, pinPropertyTarget: false);
                                GlobalWindows.Properties?.ForceRefresh();
                            }
                            else
                            {
                                var componentResult = GameNodeDropHelper.TryCreateComponentFromScript(dragContent.FilePath);
                                if (componentResult.Success && componentResult.Component != null)
                                {
                                    GraphNode? targetNode = null;
                                    if (targetNodePath != null && EditorGlobals.CurrentGraph != null)
                                        targetNode = SceneSerializer.FindNodeByPath(EditorGlobals.CurrentGraph, targetNodePath);

                                    if (targetNode == null)
                                    {
                                        GameNodeDropHelper.ShowError(OwnerUI,
                                            "No scene node found under the drop location.\n\n" +
                                            "Drop component scripts directly onto a node in the scene tree.");
                                        return;
                                    }

                                    if (targetNode is not GameNode)
                                        targetNode = UpgradeToGameNode(targetNode);

                                    targetNode.AddComponent(componentResult.Component);
                                    Console.WriteLine($"[SceneGraph] Added component {scriptName} to node {targetNode.Name}");

                                    GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                                    GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);

                                    EditorGlobals.PropertyTargetPinned = false;
                                    EditorGlobals.SetSelection(targetNode, targetNode, pinPropertyTarget: false);
                                    GlobalWindows.Properties?.ForceRefresh();
                                }
                                else if (!graphResult.Success)
                                {
                                    string msg =
                                        $"'{scriptName}' is not a GameNode, NodeLogic, NodeComponent, or NodeInteraction.\n\n" +
                                        "Inherit GameNode to spawn a scene node, NodeLogic / NodeInteraction / NodeComponent " +
                                        "to attach (drop onto any scene-tree GraphNode).";
                                    if (!string.IsNullOrEmpty(graphResult.Error)
                                        && graphResult.Error.Contains("compilation failed", StringComparison.OrdinalIgnoreCase))
                                        msg = graphResult.Error;
                                    else if (!string.IsNullOrEmpty(logicResult.Error)
                                        && logicResult.Error.Contains("compilation failed", StringComparison.OrdinalIgnoreCase))
                                        msg = logicResult.Error;
                                    else if (!string.IsNullOrEmpty(interactionResult.Error)
                                        && interactionResult.Error.Contains("compilation failed", StringComparison.OrdinalIgnoreCase))
                                        msg = interactionResult.Error;
                                    else if (!string.IsNullOrEmpty(componentResult.Error)
                                        && componentResult.Error.Contains("compilation failed", StringComparison.OrdinalIgnoreCase))
                                        msg = componentResult.Error;
                                    else if (!string.IsNullOrEmpty(graphResult.Error)
                                        && graphResult.Error.Contains("Could not find class", StringComparison.Ordinal))
                                        msg = graphResult.Error;
                                    GameNodeDropHelper.ShowError(OwnerUI, msg);
                                }
                                else if (!componentResult.Success)
                                {
                                    GameNodeDropHelper.ShowError(OwnerUI, componentResult.Error);
                                }
                            }
                        }
                    }
                }
                else if (dragContent.Extension == ".node")
                {
                    Console.WriteLine($"[SceneGraph] Loading .node: {dragContent.FilePath}");
                    var node = SceneSerializer.LoadNodeFromFile(dragContent.FilePath);
                    if (node != null)
                    {
                        Vector3 spawnPos = Vector3.Zero;
                        if (GlobalWindows.SceneView?.EditorCameraNode != null)
                        {
                            spawnPos = GlobalWindows.SceneView.EditorCameraNode.WorldPosition +
                                       GlobalWindows.SceneView.EditorCameraNode.Forward * 5f;
                        }

                        node.LocalPosition = spawnPos;
                        EditorGlobals.CurrentGraph.AddRoot(node);
                        EditorGlobals.SelectedNode = node;
                        EditorGlobals.SelectedObject = node;

                        GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                        GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);

                        var legacy = GameRendererRust.ResolveLegacy(GlobalWindows.SceneView?.GameRenderer);
                        ParticleFXNode.BindAllInGraph(EditorGlobals.CurrentGraph, legacy?.RasterManager?.ParticleSystem);
                        Console.WriteLine($"[SceneGraph] Instantiated node '{node.Name}' from {dragContent.FilePath}");
                    }
                    else
                    {
                        Console.WriteLine($"[SceneGraph] Failed to load .node: {dragContent.FilePath}");
                    }
                }
                else if (ParticleFXNode.IsParticleFxPath(dragContent.FilePath)
                    || string.Equals(dragContent.Extension, ".particlefx.json", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"[SceneGraph] Spawning ParticleFXNode from: {dragContent.FilePath}");
                    Vector3 spawnPos = Vector3.Zero;
                    if (GlobalWindows.SceneView?.EditorCameraNode != null)
                    {
                        spawnPos = GlobalWindows.SceneView.EditorCameraNode.WorldPosition +
                                   GlobalWindows.SceneView.EditorCameraNode.Forward * 5f;
                    }

                    var node = new ParticleFXNode
                    {
                        Name = ParticleFXNode.SuggestNodeName(dragContent.FilePath),
                        LocalPosition = spawnPos,
                        FxAssetPath = ResourceManager.NormalizePath(dragContent.FilePath)
                    };

                    var legacy = GameRendererRust.ResolveLegacy(GlobalWindows.SceneView?.GameRenderer);
                    node.BindParticleSystem(legacy?.RasterManager?.ParticleSystem);

                    EditorGlobals.CurrentGraph.AddRoot(node);
                    EditorGlobals.SelectedNode = node;
                    EditorGlobals.SelectedObject = node;
                    GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                    GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                    Console.WriteLine($"[SceneGraph] ParticleFXNode '{node.Name}' at {spawnPos}");
                }
                else if (SoundNode.IsAudioPath(dragContent.FilePath)
                    || dragContent.Extension == ".wav" || dragContent.Extension == ".mp3")
                {
                    Console.WriteLine($"[SceneGraph] Spawning SoundNode from: {dragContent.FilePath}");
                    Vector3 spawnPos = Vector3.Zero;
                    if (GlobalWindows.SceneView?.EditorCameraNode != null)
                    {
                        spawnPos = GlobalWindows.SceneView.EditorCameraNode.WorldPosition +
                                   GlobalWindows.SceneView.EditorCameraNode.Forward * 5f;
                    }

                    var node = new SoundNode
                    {
                        Name = SoundNode.SuggestNodeName(dragContent.FilePath),
                        LocalPosition = spawnPos,
                        AudioPath = ResourceManager.NormalizePath(dragContent.FilePath)
                    };

                    EditorGlobals.CurrentGraph.AddRoot(node);
                    EditorGlobals.SelectedNode = node;
                    EditorGlobals.SelectedObject = node;
                    GlobalWindows.SceneView?.GameRenderer?.InvalidateCache();
                    GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                    Console.WriteLine($"[SceneGraph] SoundNode '{node.Name}' at {spawnPos}");
                }
                else if (dragContent.Extension == ".pk3")
                {
                    Console.WriteLine($"[SceneGraph] Loading map archive: {dragContent.FilePath}");
                    try
                    {
                        using (var zipFile = new ICSharpCode.SharpZipLib.Zip.ZipFile(dragContent.FilePath))
                        {
                            ICSharpCode.SharpZipLib.Zip.ZipEntry? bspEntry = null;
                            foreach (ICSharpCode.SharpZipLib.Zip.ZipEntry entry in zipFile)
                            {
                                if (entry.IsFile && entry.Name.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase))
                                {
                                    bspEntry = entry;
                                    break;
                                }
                            }

                            if (bspEntry != null)
                            {
                                Console.WriteLine($"[SceneGraph] Found BSP map: {bspEntry.Name}");
                                byte[] bspData;
                                using (var bspStream = zipFile.GetInputStream(bspEntry))
                                using (var ms = new MemoryStream())
                                {
                                    bspStream.CopyTo(ms);
                                    bspData = ms.ToArray();
                                }

                                Func<string, byte[]?> getFileBytes = (path) =>
                                {
                                    foreach (ICSharpCode.SharpZipLib.Zip.ZipEntry entry in zipFile)
                                    {
                                        if (entry.IsFile && string.Equals(entry.Name, path, StringComparison.OrdinalIgnoreCase))
                                        {
                                            using (var s = zipFile.GetInputStream(entry))
                                            using (var ms = new MemoryStream())
                                            {
                                                s.CopyTo(ms);
                                                return ms.ToArray();
                                            }
                                        }
                                    }
                                    return null;
                                };

                                var mapNode = Virtual3D.IO.BSPLoader.LoadMap(bspData, getFileBytes, out var failedTextures, out var entityString);
                                mapNode.Name = System.IO.Path.GetFileNameWithoutExtension(dragContent.FilePath);

                                // Generate a file in the project root, <mapname>.txt containing every entity and its parameters/values
                                try
                                {
                                    string projectRoot = Directory.GetCurrentDirectory();
                                    while (projectRoot != null && !File.Exists(Path.Combine(projectRoot, "YGame.slnx")) && Directory.GetParent(projectRoot) != null)
                                    {
                                        projectRoot = Directory.GetParent(projectRoot).FullName;
                                    }
                                    if (string.IsNullOrEmpty(projectRoot) || !File.Exists(Path.Combine(projectRoot, "YGame.slnx")))
                                    {
                                        projectRoot = Directory.GetCurrentDirectory();
                                    }
                                    string outputFilePath = Path.Combine(projectRoot, $"{mapNode.Name}.txt");
                                    File.WriteAllText(outputFilePath, entityString);
                                    Console.WriteLine($"[SceneGraph] Generated entity export file: {outputFilePath}");
                                }
                                catch (Exception fileEx)
                                {
                                    Console.WriteLine($"[SceneGraph] Failed to write entity log: {fileEx.Message}");
                                }

                                EditorGlobals.CurrentGraph.AddRoot(mapNode);
                                EditorGlobals.SelectedNode = mapNode;
                                EditorGlobals.SelectedObject = mapNode;

                                GlobalWindows.SceneView?.GameRenderer?.Bake(EditorGlobals.CurrentGraph);
                                Console.WriteLine($"[SceneGraph] Successfully loaded BSP Map: {mapNode.Name}");

                                if (failedTextures.Count > 0)
                                {
                                    string errMsg = "Failed to load the following textures from PK3:\n\n" + string.Join("\n", failedTextures.Take(25));
                                    if (failedTextures.Count > 25) errMsg += $"\n... and {failedTextures.Count - 25} more.";
                                    Virtual3D.UI.IMessageBox.Show(OwnerUI, "Texture Load Failures", errMsg);
                                }
                            }
                            else
                            {
                                Console.WriteLine("[SceneGraph] No .bsp file found in the archive.");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[SceneGraph] Error loading pk3 file: {ex.Message}");
                    }
                }
            }
        }

        public override void OnRender(Draw2D renderer, Virtual3D.Draw.Font? font)
        {
            base.OnRender(renderer, font);
            if (_isDropTarget)
            {
                renderer.DrawRectOutline(Vector2.Zero, Size, new Vector4(1, 1, 0, 1), 3.0f);
            }
        }
    }

    /// <summary>Small overlay to create/rename a Scene Graph folder.</summary>
    public class IFolderNamePopup : UIControl
    {
        private readonly TextInput _input;
        private readonly TextLabel _hintLabel;
        public bool SuppressOutsideClickOnce { get; set; } = true;

        public Action<string>? OnApply { get; set; }
        public Action? OnClosed { get; set; }

        public IFolderNamePopup(string title, string initialName)
        {
            Size = new Vector2(220, 78);
            BackgroundColor = new Vector4(0.14f, 0.14f, 0.17f, 0.98f);
            ClipsContent = false;

            var root = new IVBox
            {
                Position = new Vector2(8, 6),
                Size = new Vector2(204, 66),
                Interval = 6,
                AutoSizeChildren = false
            };
            AddChild(root);

            root.AddChild(new TextLabel
            {
                Text = title,
                Size = new Vector2(204, 18),
                TextScale = 0.62f,
                TextColor = new Vector4(0.85f, 0.88f, 0.95f, 1.0f)
            });

            var row = new IHBox { Size = new Vector2(204, 26), Interval = 6, AutoSizeChildren = false };
            _input = new TextInput
            {
                Text = initialName ?? "",
                Size = new Vector2(128, 26),
                TextScale = 0.68f
            };
            _input.OnEnter = _ => TryApply();
            var applyBtn = new TextButton
            {
                Text = Loc.T("Apply"),
                Size = new Vector2(70, 26),
                TextScale = 0.62f,
                ShowBody = true,
                NormalColor = new Vector4(0.2f, 0.42f, 0.78f, 1.0f)
            };
            applyBtn.OnClick = TryApply;
            row.AddChild(_input);
            row.AddChild(applyBtn);
            root.AddChild(row);

            _hintLabel = new TextLabel
            {
                Text = Loc.T("Folder name for Scene Graph grouping"),
                Size = new Vector2(204, 14),
                TextScale = 0.52f,
                TextColor = new Vector4(0.62f, 0.65f, 0.72f, 1.0f)
            };
            root.AddChild(_hintLabel);
        }

        public void SetHint(string hint)
        {
            _hintLabel.Text = hint ?? "";
        }

        public void FocusInput()
        {
            _input.Focus();
            string t = _input.Text ?? "";
            _input.SelectionStart = 0;
            _input.CursorPos = t.Length;
        }

        public void Close()
        {
            if (!IsVisible) return;
            IsVisible = false;
            IsEnabled = false;
            OnClosed?.Invoke();
            if (OwnerUI != null)
            {
                if (OwnerUI.Overlays.Contains(this)) OwnerUI.RemoveOverlay(this);
                else OwnerUI.RemoveControl(this);
            }
            if (Parent != null) Parent.RemoveChild(this);
            Parent = null;
        }

        public override void OnUpdate(OpenTK.Windowing.Common.FrameEventArgs args)
        {
            base.OnUpdate(args);
            if (SuppressOutsideClickOnce)
            {
                SuppressOutsideClickOnce = false;
                return;
            }
            if (Virtual3D.Input.GameInput.IsButtonPressed(0) && !IsMouseWithinBounds())
                Close();
        }

        private void TryApply()
        {
            string name = (_input.Text ?? "").Trim();
            if (string.IsNullOrEmpty(name))
            {
                _hintLabel.Text = Loc.T("Folder name cannot be empty.");
                _hintLabel.TextColor = new Vector4(1.0f, 0.45f, 0.45f, 1.0f);
                return;
            }
            OnApply?.Invoke(name);
            Close();
        }
    }
}
