using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.World;
using Virtual3D.World.Modifiers;

namespace VirtualEditor
{
    /// <summary>
    /// Active Mesh Edit Mode: locks picking to one node subtree and tracks vertex/line/face selection.
    /// </summary>
    public static class MeshEditSession
    {
        public const float ScreenPickPixels = 10f;

        public static bool IsActive { get; private set; }
        public static GraphNode? TargetNode { get; private set; }
        public static MeshEditComponentMode ComponentMode { get; set; } = MeshEditComponentMode.Vertex;

        public static int Revision { get; private set; }
        public static int GeometryRevision { get; private set; }

        private static readonly HashSet<ulong> SelectedVertices = new();
        private static readonly HashSet<ulong> SelectedEdges = new();
        private static readonly HashSet<ulong> SelectedFaces = new();
        private static readonly List<NodeComponent> MeshScratch = new();

        public static IReadOnlyCollection<ulong> Vertices => SelectedVertices;
        public static IReadOnlyCollection<ulong> Edges => SelectedEdges;
        public static IReadOnlyCollection<ulong> Faces => SelectedFaces;

        public static int SelectionCount => ComponentMode switch
        {
            MeshEditComponentMode.Vertex => SelectedVertices.Count,
            MeshEditComponentMode.Lines => SelectedEdges.Count,
            _ => SelectedFaces.Count
        };

        /// <summary>
        /// When true, a pick also selects split copies that occupy the same world position
        /// (same point / same two endpoints / same three corners).
        /// </summary>
        public static bool SelectCoincident { get; set; } = true;

        public const float CoincidentDistSq = 1e-8f;

        public static bool Begin(GraphNode? node)
        {
            if (node == null || !HasPickableMeshes(node))
                return false;

            TargetNode = node;
            IsActive = true;
            ComponentMode = MeshEditComponentMode.Vertex;
            ClearSelection();
            GeometryRevision++;
            Bump();
            MeshEditPicker.Warmup();
            return true;
        }

        public static bool TryRetarget(GraphNode? node)
        {
            if (!IsActive)
                return false;
            if (node == null || ReferenceEquals(node, TargetNode))
                return true;
            if (!HasPickableMeshes(node))
                return false;

            TargetNode = node;
            ClearSelection();
            GeometryRevision++;
            Bump();
            MeshEditPicker.Warmup();
            return true;
        }

        public static void End()
        {
            IsActive = false;
            TargetNode = null;
            ComponentMode = MeshEditComponentMode.Vertex;
            ClearSelection();
            GeometryRevision++;
            Bump();
            MeshEditPicker.Reset();
        }

        /// <summary>True when the locked node is still in the current graph and still has pickable meshes.</summary>
        public static bool IsTargetValid()
        {
            if (!IsActive || TargetNode == null)
                return false;
            if (TargetNode.Graph == null || !ReferenceEquals(TargetNode.Graph, EditorGlobals.CurrentGraph))
                return false;
            return HasPickableMeshes(TargetNode);
        }

        /// <summary>Retarget to another pickable mesh, or snap selection back to the locked node.</summary>
        public static void Tick()
        {
            if (!IsActive)
                return;

            var selected = EditorGlobals.SelectedNode;
            if (selected != null && !ReferenceEquals(selected, TargetNode))
            {
                if (!TryRetarget(selected) && TargetNode != null)
                    EditorGlobals.SetSelection(TargetNode, MeshEditingProperties.Instance, pinPropertyTarget: true);
            }

            MeshEditingProperties.Pin();
        }

        public static void ClearSelection()
        {
            if (SelectedVertices.Count == 0 && SelectedEdges.Count == 0 && SelectedFaces.Count == 0)
                return;
            SelectedVertices.Clear();
            SelectedEdges.Clear();
            SelectedFaces.Clear();
            Bump();
        }

        public static bool HasPickableMeshes(GraphNode node)
        {
            CollectMeshes(node, MeshScratch);
            return MeshScratch.Count > 0;
        }

        public static void CollectTargetMeshes(List<NodeComponent> dst)
        {
            dst.Clear();
            if (TargetNode != null)
                CollectMeshes(TargetNode, dst);
        }

        public static void CollectMeshes(GraphNode root, List<NodeComponent> dst)
        {
            dst.Clear();
            Walk(root, dst);
        }

        private static void Walk(GraphNode node, List<NodeComponent> dst)
        {
            foreach (var comp in node.Components)
            {
                if (MeshPickUtility.IsPickable(comp)
                    && (comp is StaticMeshComponent || comp is SkeletalMeshComponent))
                    dst.Add(comp);
            }

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    Walk(gn, dst);
            }
        }

        public static bool IsDescendantOfTarget(GraphNode? node)
        {
            if (!IsActive || TargetNode == null || node == null)
                return false;
            for (GraphNode? n = node; n != null; n = n.Parent as GraphNode)
            {
                if (ReferenceEquals(n, TargetNode))
                    return true;
            }
            return false;
        }

        public static ulong VertexKey(NodeComponent comp, int index) =>
            Pack(comp, (uint)index);

        public static ulong EdgeKey(NodeComponent comp, int a, int b) =>
            Pack(comp, MixEdge((uint)a, (uint)b));

        public static ulong FaceKey(NodeComponent comp, int triIndex) =>
            Pack(comp, (uint)triIndex);

        public static bool IsVertexSelected(NodeComponent comp, int index) =>
            SelectedVertices.Contains(VertexKey(comp, index));

        public static bool IsEdgeSelected(NodeComponent comp, int a, int b) =>
            SelectedEdges.Contains(EdgeKey(comp, a, b));

        public static bool IsFaceSelected(NodeComponent comp, int triIndex) =>
            SelectedFaces.Contains(FaceKey(comp, triIndex));

        public static void SelectVertex(NodeComponent comp, int index, bool additive)
        {
            Apply(SelectedVertices, VertexKey(comp, index), additive);
        }

        public static void SelectVertices(IReadOnlyList<(NodeComponent Comp, int Index)> items, bool additive)
        {
            if (items.Count == 0)
                return;
            var keys = new ulong[items.Count];
            for (int i = 0; i < items.Count; i++)
                keys[i] = VertexKey(items[i].Comp, items[i].Index);
            ApplyMany(SelectedVertices, keys, additive);
        }

        public static void SelectEdge(NodeComponent comp, int a, int b, bool additive)
        {
            Apply(SelectedEdges, EdgeKey(comp, a, b), additive);
        }

        public static void SelectEdges(IReadOnlyList<(NodeComponent Comp, int A, int B)> items, bool additive)
        {
            if (items.Count == 0)
                return;
            var keys = new ulong[items.Count];
            for (int i = 0; i < items.Count; i++)
                keys[i] = EdgeKey(items[i].Comp, items[i].A, items[i].B);
            ApplyMany(SelectedEdges, keys, additive);
        }

        public static void SelectFace(NodeComponent comp, int triIndex, bool additive)
        {
            Apply(SelectedFaces, FaceKey(comp, triIndex), additive);
        }

        public static void SelectFaces(IReadOnlyList<(NodeComponent Comp, int Tri)> items, bool additive)
        {
            if (items.Count == 0)
                return;
            var keys = new ulong[items.Count];
            for (int i = 0; i < items.Count; i++)
                keys[i] = FaceKey(items[i].Comp, items[i].Tri);
            ApplyMany(SelectedFaces, keys, additive);
        }

        private static void ApplyMany(HashSet<ulong> set, ulong[] keys, bool additive)
        {
            if (!additive)
            {
                SelectedVertices.Clear();
                SelectedEdges.Clear();
                SelectedFaces.Clear();
                for (int i = 0; i < keys.Length; i++)
                    set.Add(keys[i]);
                Bump();
                return;
            }

            bool remove = set.Contains(keys[0]);
            for (int i = 0; i < keys.Length; i++)
            {
                if (remove)
                    set.Remove(keys[i]);
                else
                    set.Add(keys[i]);
            }
            Bump();
        }

        private static void Apply(HashSet<ulong> set, ulong key, bool additive)
        {
            if (!additive)
            {
                SelectedVertices.Clear();
                SelectedEdges.Clear();
                SelectedFaces.Clear();
                set.Add(key);
                Bump();
                return;
            }

            if (!set.Add(key))
                set.Remove(key);
            Bump();
        }

        public static Vector3[] GetWorldPositions(NodeComponent comp, Mesh mesh)
        {
            var worldPos = new Vector3[mesh.Vertices.Length];
            FillWorldPositions(comp, mesh, worldPos);
            return worldPos;
        }

        public static void FillWorldPositions(NodeComponent comp, Mesh mesh, Vector3[] dst)
        {
            if (comp is SkeletalMeshComponent sk)
            {
                Vector3[] posed = MeshPickUtility.BuildPosedVerticesWorld(sk, mesh);
                int n = Math.Min(dst.Length, posed.Length);
                Array.Copy(posed, dst, n);
                return;
            }

            Matrix4 world = MeshPickUtility.GetPickWorldMatrix(comp);
            int count = Math.Min(dst.Length, mesh.Vertices.Length);
            for (int i = 0; i < count; i++)
                dst[i] = Vector3.TransformPosition(mesh.Vertices[i].Position, world);
        }

        private static ulong Pack(NodeComponent comp, uint payload)
        {
            uint id = unchecked((uint)RuntimeHelpersHash(comp));
            return ((ulong)id << 32) | payload;
        }

        private static uint MixEdge(uint a, uint b)
        {
            uint lo = Math.Min(a, b);
            uint hi = Math.Max(a, b);
            // 16-bit each — enough for typical editor meshes; unique per component via Pack.
            return (lo & 0xFFFFu) | ((hi & 0xFFFFu) << 16);
        }

        /// <summary>Stable-enough identity for the current process (component instance).</summary>
        private static int RuntimeHelpersHash(object obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);

        public static bool TryMatchComponent(ulong key, NodeComponent comp)
            => unchecked((uint)RuntimeHelpersHash(comp)) == (uint)(key >> 32);

        public static int UnpackIndex(ulong key) => (int)(uint)key;

        public static void UnpackEdge(ulong key, out int a, out int b)
        {
            uint payload = (uint)key;
            a = (int)(payload & 0xFFFFu);
            b = (int)(payload >> 16);
        }

        /// <summary>Bevel-compatible undirected edge key for a single mesh (not packed with component).</summary>
        public static ulong MeshEdgeKey(int a, int b) => MeshBevel.EdgeKey(a, b);

        public static void NotifyGeometryChanged()
        {
            GeometryRevision++;
            Bump();
        }

        private static void Bump() => Revision++;
    }
}
