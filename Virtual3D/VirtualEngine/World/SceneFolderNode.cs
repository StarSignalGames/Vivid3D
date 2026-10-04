using System.Collections.Generic;

namespace Virtual3D.World
{
    /// <summary>
    /// Editor-only Scene Graph row that groups nodes sharing a <see cref="GraphNode.FolderName"/>
    /// (shown in the UI as a Layer). May nest under another layer via
    /// <see cref="GameGraph.SceneFolderParents"/>. Never parented into the live scene; not serialized.
    /// </summary>
    public sealed class SceneFolderNode : GraphNode
    {
        public string FolderKey { get; private set; }

        /// <summary>Set while the Scene Graph rebuilds display rows.</summary>
        public GameGraph? BoundGraph { get; set; }

        /// <summary>
        /// When false (Vis Scan type folders), toggles only flip member node flags —
        /// no SceneFolderVisible / nest cascade.
        /// </summary>
        public bool UsesLayerCascade { get; set; } = true;

        /// <summary>Direct member nodes currently displayed under this layer (rebuilt each frame).</summary>
        public List<GraphNode> Members { get; } = new List<GraphNode>();

        /// <summary>Child layers nested under this layer (rebuilt each frame).</summary>
        public List<SceneFolderNode> ChildFolders { get; } = new List<SceneFolderNode>();

        /// <summary>
        /// ChildFolders then Members — used by the tree when Filter is empty to avoid per-walk List allocs.
        /// </summary>
        public List<GraphNode> CombinedChildren { get; } = new List<GraphNode>();

        public void RebuildCombinedChildren()
        {
            CombinedChildren.Clear();
            int n = ChildFolders.Count + Members.Count;
            if (CombinedChildren.Capacity < n)
                CombinedChildren.Capacity = n;
            for (int i = 0; i < ChildFolders.Count; i++)
                CombinedChildren.Add(ChildFolders[i]);
            for (int i = 0; i < Members.Count; i++)
                CombinedChildren.Add(Members[i]);
        }

        public SceneFolderNode(string folderKey)
        {
            FolderKey = (folderKey ?? "").Trim();
            Name = FolderKey;
            FolderName = FolderKey;
            IsEditorTransient = true;
        }

        public void SetFolderKey(string folderKey)
        {
            FolderKey = (folderKey ?? "").Trim();
            Name = FolderKey;
            FolderName = FolderKey;
        }

        private GameGraph? ResolveGraph()
        {
            if (BoundGraph != null)
                return BoundGraph;
            for (int i = 0; i < Members.Count; i++)
            {
                if (Members[i].Graph != null)
                    return Members[i].Graph;
            }
            for (int i = 0; i < ChildFolders.Count; i++)
            {
                var g = ChildFolders[i].ResolveGraph();
                if (g != null)
                    return g;
            }
            return null;
        }

        /// <summary>Eye lit when this layer and every ancestor layer are on.</summary>
        public bool EffectivelyVisible
        {
            get
            {
                if (!UsesLayerCascade)
                    return MembersAllVisible || Members.Count == 0;
                var g = ResolveGraph();
                return g == null || g.IsFolderEffectivelyVisible(FolderKey);
            }
        }

        public bool EffectivelyPhysicsEnabled
        {
            get
            {
                if (!UsesLayerCascade)
                    return MembersAllPhysicsEnabled || Members.Count == 0;
                var g = ResolveGraph();
                return g == null || g.IsFolderEffectivelyPhysicsEnabled(FolderKey);
            }
        }

        public bool EffectivelyUpdateEnabled
        {
            get
            {
                if (!UsesLayerCascade)
                    return MembersAllUpdateEnabled || Members.Count == 0;
                var g = ResolveGraph();
                return g == null || g.IsFolderEffectivelyUpdateEnabled(FolderKey);
            }
        }

        /// <summary>Legacy aggregate of direct members.</summary>
        public bool MembersAllVisible =>
            Members.Count > 0 && Members.TrueForAll(m => m.IsVisible);

        public bool MembersAllPhysicsEnabled =>
            Members.Count > 0 && Members.TrueForAll(m => m.PhysicsEnabled);

        public bool MembersAllUpdateEnabled =>
            Members.Count > 0 && Members.TrueForAll(m => m.UpdateEnabled);

        /// <summary>
        /// Toggle this layer's flag only. Off also clears nested layer flags.
        /// Member node flags are left alone — children display as off via effective/display checks.
        /// </summary>
        public void ToggleMembersVisible()
        {
            if (!UsesLayerCascade)
            {
                if (Members.Count == 0) return;
                bool next = !MembersAllVisible;
                for (int i = 0; i < Members.Count; i++)
                    Members[i].IsVisible = next;
                return;
            }

            var graph = ResolveGraph();
            bool nextOn = !EffectivelyVisible;
            ApplyVisible(graph, nextOn, mirrorOffToChildren: !nextOn);
            NotifyGraphDisplayChanged(graph);
        }

        public void ToggleMembersPhysics()
        {
            if (!UsesLayerCascade)
            {
                if (Members.Count == 0) return;
                bool next = !MembersAllPhysicsEnabled;
                for (int i = 0; i < Members.Count; i++)
                    Members[i].PhysicsEnabled = next;
                return;
            }

            var graph = ResolveGraph();
            bool nextOn = !EffectivelyPhysicsEnabled;
            ApplyPhysics(graph, nextOn, mirrorOffToChildren: !nextOn);
            NotifyGraphDisplayChanged(graph);
        }

        public void ToggleMembersUpdate()
        {
            if (!UsesLayerCascade)
            {
                if (Members.Count == 0) return;
                bool next = !MembersAllUpdateEnabled;
                for (int i = 0; i < Members.Count; i++)
                    Members[i].UpdateEnabled = next;
                return;
            }

            var graph = ResolveGraph();
            bool nextOn = !EffectivelyUpdateEnabled;
            ApplyUpdate(graph, nextOn, mirrorOffToChildren: !nextOn);
            NotifyGraphDisplayChanged(graph);
        }

        private static void NotifyGraphDisplayChanged(GameGraph? graph)
        {
            if (graph == null) return;
            graph.StructureDirty = true;
            graph.IsDirty = true;
            graph.InvalidateBVH();
            graph.BumpStructureVersion();
        }

        private void ApplyVisible(GameGraph? graph, bool enabled, bool mirrorOffToChildren)
        {
            graph?.SetFolderVisible(FolderKey, enabled);
            if (!mirrorOffToChildren)
                return;
            for (int i = 0; i < ChildFolders.Count; i++)
                ChildFolders[i].ApplyVisible(graph, enabled: false, mirrorOffToChildren: true);
        }

        private void ApplyPhysics(GameGraph? graph, bool enabled, bool mirrorOffToChildren)
        {
            graph?.SetFolderPhysicsEnabled(FolderKey, enabled);
            if (!mirrorOffToChildren)
                return;
            for (int i = 0; i < ChildFolders.Count; i++)
                ChildFolders[i].ApplyPhysics(graph, enabled: false, mirrorOffToChildren: true);
        }

        private void ApplyUpdate(GameGraph? graph, bool enabled, bool mirrorOffToChildren)
        {
            graph?.SetFolderUpdateEnabled(FolderKey, enabled);
            if (!mirrorOffToChildren)
                return;
            for (int i = 0; i < ChildFolders.Count; i++)
                ChildFolders[i].ApplyUpdate(graph, enabled: false, mirrorOffToChildren: true);
        }
    }
}
