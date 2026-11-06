using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.World;
using Virtual3D.Draw;

namespace Virtual3D.Core
{
    public class SceneBVH
    {
        /// <summary>
        /// Flatten this tree into a GPU-linear node buffer plus one leaf entry per component.
        /// Multi-component CPU leaves are expanded for tighter hierarchical culling.
        /// </summary>
        public uint FlattenToGpu(List<GpuBvhNode> nodesOut, List<NodeComponent> leafComponentsOut)
            => GpuBvhBuilder.FlattenSceneBvh(this, nodesOut, leafComponentsOut);

        public class Node
        {
            public BoundingBox Bounds;
            public Node? Left;
            public Node? Right;
            public List<NodeComponent>? Components; // Leaf node if not null
            public Node? Parent;

            public bool IsLeaf => Components != null;
        }

        public Node? Root { get; private set; }
        private int _maxComponentsPerLeaf = 4;

        // Leaf lookup so a single moved component can be refit without rebuilding the tree.
        private readonly Dictionary<NodeComponent, Node> _leafOf = new(ReferenceEqualityComparer.Instance);

        public void Build(List<NodeComponent> components)
        {
            _leafOf.Clear();
            if (components == null || components.Count == 0)
            {
                Root = null;
                return;
            }

            // Snapshot + index ranges so we never sort/mutate the caller's list (AllRenderables)
            // and recursive splits stay valid even if the source list is rebuilt mid-frame.
            var work = new List<NodeComponent>(components);
            var order = new int[work.Count];
            for (int i = 0; i < order.Length; i++)
                order[i] = i;

            Root = BuildRecursive(work, order, 0, work.Count);
            IndexLeaves(Root, null);
        }

        private void IndexLeaves(Node? node, Node? parent)
        {
            if (node == null)
                return;
            node.Parent = parent;
            if (node.IsLeaf)
            {
                foreach (var comp in node.Components!)
                    _leafOf[comp] = node;
                return;
            }
            IndexLeaves(node.Left, node);
            IndexLeaves(node.Right, node);
        }

        /// <summary>
        /// Refit only the leaf holding <paramref name="comp"/> and its ancestors, after that
        /// component's <see cref="NodeComponent.WorldAABB"/> changed. Cost is O(depth), not O(N).
        /// Components not in the tree are ignored (they are not culled or picked through it).
        /// </summary>
        public void RefitComponent(NodeComponent comp)
        {
            if (!_leafOf.TryGetValue(comp, out Node? leaf))
                return;

            var comps = leaf.Components!;
            leaf.Bounds = comps[0].WorldAABB;
            for (int i = 1; i < comps.Count; i++)
                leaf.Bounds.Merge(comps[i].WorldAABB);

            for (Node? n = leaf.Parent; n != null; n = n.Parent)
            {
                n.Bounds = n.Left!.Bounds;
                n.Bounds.Merge(n.Right!.Bounds);
            }
        }

        private Node BuildRecursive(List<NodeComponent> components, int[] order, int start, int count)
        {
            if (count <= 0)
                throw new InvalidOperationException("[SceneBVH] BuildRecursive called with empty range.");

            Node node = new Node();

            node.Bounds = components[order[start]].WorldAABB;
            for (int i = 1; i < count; i++)
                node.Bounds.Merge(components[order[start + i]].WorldAABB);

            if (count <= _maxComponentsPerLeaf)
            {
                node.Components = new List<NodeComponent>(count);
                for (int i = 0; i < count; i++)
                    node.Components.Add(components[order[start + i]]);
                return node;
            }

            Vector3 size = node.Bounds.Max - node.Bounds.Min;
            int axis = 0;
            if (size.Y > size.X) axis = 1;
            if (size.Z > (axis == 0 ? size.X : size.Y)) axis = 2;

            Array.Sort(order, start, count, Comparer<int>.Create((ia, ib) =>
            {
                var a = components[ia].WorldAABB;
                var b = components[ib].WorldAABB;
                float ca = (a.Min[axis] + a.Max[axis]) * 0.5f;
                float cb = (b.Min[axis] + b.Max[axis]) * 0.5f;
                return ca.CompareTo(cb);
            }));

            int mid = Math.Max(1, count / 2);
            node.Left = BuildRecursive(components, order, start, mid);
            node.Right = BuildRecursive(components, order, start + mid, count - mid);

            return node;
        }

        public void TraverseFrustum(Frustum frustum, Action<NodeComponent> onVisible)
        {
            if (Root == null) return;
            TraverseFrustumRecursive(Root, frustum, onVisible);
        }

        private void TraverseFrustumRecursive(Node node, Frustum frustum, Action<NodeComponent> onVisible)
        {
            if (!frustum.Intersects(node.Bounds)) return;

            if (node.IsLeaf)
            {
                foreach (var comp in node.Components!)
                {
                    // Secondary check for the component itself (the node bounds might be looser)
                    if (frustum.Intersects(comp.WorldAABB))
                    {
                        onVisible(comp);
                    }
                }
            }
            else
            {
                if (node.Left != null) TraverseFrustumRecursive(node.Left, frustum, onVisible);
                if (node.Right != null) TraverseFrustumRecursive(node.Right, frustum, onVisible);
            }
        }

        public bool RayCast(Vector3 start, Vector3 dir, float maxDist, out float tMin, out NodeComponent? hitComp)
        {
            tMin = float.MaxValue;
            hitComp = null;

            if (Root == null) return false;
            return RayCastRecursive(Root, start, dir, maxDist, ref tMin, ref hitComp);
        }

        private bool RayCastRecursive(Node node, Vector3 start, Vector3 dir, float maxDist, ref float tMin, ref NodeComponent? hitComp)
        {
            if (!GameMaths.RayAABBIntersect(start, dir, node.Bounds, out float tNode)) return false;
            if (tNode >= tMin || tNode > maxDist) return false;

            bool hit = false;
            if (node.IsLeaf)
            {
                foreach (var comp in node.Components!)
                {
                    if (GameMaths.RayAABBIntersect(start, dir, comp.WorldAABB, out float tComp))
                    {
                        if (tComp < tMin)
                        {
                            tMin = tComp;
                            hitComp = comp;
                            hit = true;
                        }
                    }
                }
            }
            else
            {
                // Traverse children in order of distance if possible, but for simplicity:
                bool h1 = false, h2 = false;
                
                // Heuristic: check which child's bounds is closer
                float tLeft = float.MaxValue, tRight = float.MaxValue;
                bool hitLeft = node.Left != null && GameMaths.RayAABBIntersect(start, dir, node.Left.Bounds, out tLeft);
                bool hitRight = node.Right != null && GameMaths.RayAABBIntersect(start, dir, node.Right.Bounds, out tRight);

                if (hitLeft && hitRight)
                {
                    if (tLeft < tRight)
                    {
                        h1 = RayCastRecursive(node.Left!, start, dir, maxDist, ref tMin, ref hitComp);
                        h2 = RayCastRecursive(node.Right!, start, dir, maxDist, ref tMin, ref hitComp);
                    }
                    else
                    {
                        h1 = RayCastRecursive(node.Right!, start, dir, maxDist, ref tMin, ref hitComp);
                        h2 = RayCastRecursive(node.Left!, start, dir, maxDist, ref tMin, ref hitComp);
                    }
                }
                else if (hitLeft)
                {
                    h1 = RayCastRecursive(node.Left!, start, dir, maxDist, ref tMin, ref hitComp);
                }
                else if (hitRight)
                {
                    h1 = RayCastRecursive(node.Right!, start, dir, maxDist, ref tMin, ref hitComp);
                }
                hit = h1 || h2;
            }

            return hit;
        }

        public void GetRayCandidates(Vector3 start, Vector3 dir, float maxDist, List<NodeComponent> candidates)
        {
            if (Root == null) return;
            GetRayCandidatesRecursive(Root, start, dir, maxDist, candidates);
        }

        private void GetRayCandidatesRecursive(Node node, Vector3 start, Vector3 dir, float maxDist, List<NodeComponent> candidates)
        {
            if (!GameMaths.RayAABBIntersect(start, dir, node.Bounds, out float tNode)) return;
            if (tNode > maxDist) return;

            if (node.IsLeaf)
            {
                foreach (var comp in node.Components!)
                {
                    if (GameMaths.RayAABBIntersect(start, dir, comp.WorldAABB, out float tComp))
                    {
                        if (tComp <= maxDist)
                        {
                            candidates.Add(comp);
                        }
                    }
                }
            }
            else
            {
                if (node.Left != null) GetRayCandidatesRecursive(node.Left, start, dir, maxDist, candidates);
                if (node.Right != null) GetRayCandidatesRecursive(node.Right, start, dir, maxDist, candidates);
            }
        }

        public void RefitBounds()
        {
            if (Root != null)
                RefitRecursive(Root);
        }

        private static BoundingBox RefitRecursive(Node node)
        {
            if (node.IsLeaf)
            {
                var comps = node.Components!;
                node.Bounds = comps[0].WorldAABB;
                for (int i = 1; i < comps.Count; i++)
                    node.Bounds.Merge(comps[i].WorldAABB);
            }
            else
            {
                var left = RefitRecursive(node.Left!);
                var right = RefitRecursive(node.Right!);
                node.Bounds = left;
                node.Bounds.Merge(right);
            }

            return node.Bounds;
        }

        public int GetNodeCount()
        {
            return CountNodes(Root);
        }

        private int CountNodes(Node? node)
        {
            if (node == null) return 0;
            return 1 + CountNodes(node.Left) + CountNodes(node.Right);
        }
    }
}
