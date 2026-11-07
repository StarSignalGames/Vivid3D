using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;

namespace Virtual3D.Draw
{
    /// <summary>
    /// World-space BVH over shadow-caster entity AABBs. Internal nodes are unions of
    /// children so light-range and face-frustum queries can reject whole groups before
    /// per-entity hash / draw work (Olsson / Chalmers caster-batch culling spirit).
    /// </summary>
    public sealed class ShadowCasterBVH
    {
        private sealed class Node
        {
            public BoundingBox Bounds;
            public Node? Left;
            public Node? Right;
            public int[]? Entities;
            public BoundingBox[]? EntityBounds;
            public bool IsLeaf => Entities != null;
        }

        private const int MaxEntitiesPerLeaf = 4;

        private Node? _root;
        private readonly List<(int Entity, BoundingBox Bounds)> _buildScratch = new(256);

        public bool IsEmpty => _root == null;

        public void Clear()
        {
            _root = null;
            _buildScratch.Clear();
        }

        /// <summary>
        /// Build from parallel entity ids and world AABBs (same bounds draw/hash use).
        /// </summary>
        public void Build(IReadOnlyList<int> entities, IReadOnlyList<BoundingBox> bounds)
        {
            if (entities == null || bounds == null || entities.Count == 0 || entities.Count != bounds.Count)
            {
                _root = null;
                return;
            }

            _buildScratch.Clear();
            for (int i = 0; i < entities.Count; i++)
                _buildScratch.Add((entities[i], bounds[i]));

            var order = new int[_buildScratch.Count];
            for (int i = 0; i < order.Length; i++)
                order[i] = i;
            // Split keys (box centre on the split axis) for the order array, filled per node. One buffer serves the build.
            var keys = new float[order.Length];

            _root = BuildRecursive(_buildScratch, order, keys, 0, order.Length);
        }

        private static float Component(Vector3 v, int axis) => axis switch
        {
            0 => v.X,
            1 => v.Y,
            _ => v.Z,
        };

        private static Node BuildRecursive(List<(int Entity, BoundingBox Bounds)> items, int[] order, float[] keys, int start, int count)
        {
            var node = new Node();
            node.Bounds = items[order[start]].Bounds;
            for (int i = 1; i < count; i++)
                node.Bounds.Merge(items[order[start + i]].Bounds);

            if (count <= MaxEntitiesPerLeaf)
            {
                node.Entities = new int[count];
                node.EntityBounds = new BoundingBox[count];
                for (int i = 0; i < count; i++)
                {
                    var item = items[order[start + i]];
                    node.Entities[i] = item.Entity;
                    node.EntityBounds[i] = item.Bounds;
                }
                return node;
            }

            Vector3 size = node.Bounds.Max - node.Bounds.Min;
            int axis = 0;
            if (size.Y > size.X) axis = 1;
            if (size.Z > (axis == 0 ? size.X : size.Y)) axis = 2;

            // Centres computed once per item, then sorted together with the ids (no per-comparison work).
            for (int i = 0; i < count; i++)
            {
                var b = items[order[start + i]].Bounds;
                keys[start + i] = (Component(b.Min, axis) + Component(b.Max, axis)) * 0.5f;
            }
            Array.Sort(keys, order, start, count);

            int mid = Math.Max(1, count / 2);
            node.Left = BuildRecursive(items, order, keys, start, mid);
            node.Right = BuildRecursive(items, order, keys, start + mid, count - mid);
            return node;
        }

        public void GatherInSphere(Vector3 center, float radius, List<int> into)
        {
            if (_root == null || into == null || radius < 0f)
                return;
            float radiusSq = radius * radius;
            GatherSphereRecursive(_root, center, radiusSq, into);
        }

        public void GatherInFrustum(Frustum frustum, List<int> into)
        {
            if (_root == null || into == null || frustum == null)
                return;
            GatherFrustumRecursive(_root, frustum, into);
        }

        /// <summary>
        /// Casters whose AABB intersects the light sphere and the face frustum.
        /// </summary>
        public void GatherInSphereAndFrustum(Vector3 center, float radius, Frustum frustum, List<int> into)
        {
            if (_root == null || into == null || frustum == null || radius < 0f)
                return;
            float radiusSq = radius * radius;
            GatherSphereFrustumRecursive(_root, center, radiusSq, frustum, into);
        }

        private static void GatherSphereRecursive(Node node, Vector3 center, float radiusSq, List<int> into)
        {
            if (node.Bounds.DistanceSquared(center) > radiusSq)
                return;

            if (node.IsLeaf)
            {
                var entities = node.Entities!;
                var bounds = node.EntityBounds!;
                for (int i = 0; i < entities.Length; i++)
                {
                    if (bounds[i].DistanceSquared(center) <= radiusSq)
                        into.Add(entities[i]);
                }
                return;
            }

            if (node.Left != null) GatherSphereRecursive(node.Left, center, radiusSq, into);
            if (node.Right != null) GatherSphereRecursive(node.Right, center, radiusSq, into);
        }

        private static void GatherFrustumRecursive(Node node, Frustum frustum, List<int> into)
        {
            if (!frustum.Intersects(node.Bounds))
                return;

            if (node.IsLeaf)
            {
                var entities = node.Entities!;
                var bounds = node.EntityBounds!;
                for (int i = 0; i < entities.Length; i++)
                {
                    if (frustum.Intersects(bounds[i]))
                        into.Add(entities[i]);
                }
                return;
            }

            if (node.Left != null) GatherFrustumRecursive(node.Left, frustum, into);
            if (node.Right != null) GatherFrustumRecursive(node.Right, frustum, into);
        }

        private static void GatherSphereFrustumRecursive(
            Node node,
            Vector3 center,
            float radiusSq,
            Frustum frustum,
            List<int> into)
        {
            if (node.Bounds.DistanceSquared(center) > radiusSq)
                return;
            if (!frustum.Intersects(node.Bounds))
                return;

            if (node.IsLeaf)
            {
                var entities = node.Entities!;
                var bounds = node.EntityBounds!;
                for (int i = 0; i < entities.Length; i++)
                {
                    if (bounds[i].DistanceSquared(center) > radiusSq)
                        continue;
                    if (!frustum.Intersects(bounds[i]))
                        continue;
                    into.Add(entities[i]);
                }
                return;
            }

            if (node.Left != null) GatherSphereFrustumRecursive(node.Left, center, radiusSq, frustum, into);
            if (node.Right != null) GatherSphereFrustumRecursive(node.Right, center, radiusSq, frustum, into);
        }
    }
}
