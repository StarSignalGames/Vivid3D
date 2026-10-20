using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Flattens a CPU <see cref="SceneBVH"/> or builds a binary BVH over instance AABBs
    /// into GPU-friendly linear arrays for hierarchical frustum culling.
    /// </summary>
    public static class GpuBvhBuilder
    {
        private const int MaxLeafItems = 1;

        /// <summary>
        /// Depth-first flatten of <paramref name="bvh"/>. Multi-component CPU leaves are expanded
        /// into one GPU leaf node per component (tighter AABBs). Returns root index (0 when empty).
        /// </summary>
        public static uint FlattenSceneBvh(
            SceneBVH bvh,
            List<GpuBvhNode> nodesOut,
            List<NodeComponent> leafComponentsOut)
        {
            nodesOut.Clear();
            leafComponentsOut.Clear();
            if (bvh?.Root == null)
                return 0;

            return FlattenExpanded(bvh.Root, nodesOut, leafComponentsOut);
        }

        public const uint NoParent = 0xFFFFFFFFu;

        /// <summary>
        /// Build a GPU BVH over arbitrary world-space AABBs (one leaf per entry).
        /// Returns the root index (always 0 when non-empty).
        /// When <paramref name="parentsOut"/> is non-null, fills parallel parent indices
        /// (<see cref="NoParent"/> for the root) for bottom-up refit without rebuild.
        /// </summary>
        public static uint BuildFromBounds(
            IReadOnlyList<BoundingBox> bounds,
            List<GpuBvhNode> nodesOut,
            List<uint> leafIndicesOut,
            List<uint>? parentsOut = null)
        {
            nodesOut.Clear();
            leafIndicesOut.Clear();
            parentsOut?.Clear();
            if (bounds == null || bounds.Count == 0)
                return 0;

            var order = new int[bounds.Count];
            for (int i = 0; i < order.Length; i++)
                order[i] = i;

            return BuildRecursive(bounds, order, 0, order.Length, nodesOut, leafIndicesOut, parentsOut);
        }

        /// <summary>
        /// Update leaf AABBs from <paramref name="bounds"/> (indexed by original instance)
        /// and bubble unions up existing topology. No re-sort / no topology change.
        /// </summary>
        public static void RefitFromBounds(
            IReadOnlyList<BoundingBox> bounds,
            List<GpuBvhNode> nodes,
            IReadOnlyList<uint> parents,
            IReadOnlyList<int> leafNodeByInstance,
            int[] visitStamp,
            ref int stampCounter)
        {
            if (bounds == null || nodes == null || parents == null || leafNodeByInstance == null)
                return;
            int instanceCount = bounds.Count;
            if (instanceCount == 0 || nodes.Count == 0)
                return;
            if (visitStamp == null || visitStamp.Length < nodes.Count)
                throw new ArgumentException("visitStamp must cover all nodes.", nameof(visitStamp));

            int stamp = ++stampCounter;
            if (stamp == int.MaxValue)
            {
                Array.Clear(visitStamp, 0, visitStamp.Length);
                stamp = stampCounter = 1;
            }

            for (int i = 0; i < instanceCount; i++)
            {
                int nodeIdx = leafNodeByInstance[i];
                if ((uint)nodeIdx >= (uint)nodes.Count)
                    continue;
                var node = nodes[nodeIdx];
                if (!node.IsLeaf)
                    continue;
                var b = bounds[i];
                node.BoundsMin = b.Min;
                node.BoundsMax = b.Max;
                nodes[nodeIdx] = node;

                uint p = parents[nodeIdx];
                while (p != NoParent && p < (uint)nodes.Count)
                {
                    int pi = (int)p;
                    if (visitStamp[pi] == stamp)
                        break;
                    visitStamp[pi] = stamp;

                    var parent = nodes[pi];
                    if (parent.IsLeaf)
                        break;

                    var left = nodes[(int)parent.Left];
                    var right = nodes[(int)parent.RightOrLeaf];
                    parent.BoundsMin = Vector3.ComponentMin(left.BoundsMin, right.BoundsMin);
                    parent.BoundsMax = Vector3.ComponentMax(left.BoundsMax, right.BoundsMax);
                    nodes[pi] = parent;
                    p = parents[pi];
                }
            }
        }

        private static uint FlattenExpanded(
            SceneBVH.Node node,
            List<GpuBvhNode> nodes,
            List<NodeComponent> leaves)
        {
            if (node.IsLeaf)
            {
                var comps = node.Components!;
                if (comps.Count == 1)
                {
                    uint idx = (uint)nodes.Count;
                    uint leafIdx = (uint)leaves.Count;
                    leaves.Add(comps[0]);
                    nodes.Add(new GpuBvhNode
                    {
                        BoundsMin = comps[0].WorldAABB.Min,
                        Left = GpuBvhNode.LeafMarker,
                        BoundsMax = comps[0].WorldAABB.Max,
                        RightOrLeaf = leafIdx
                    });
                    return idx;
                }

                return BuildFromComponents(comps, 0, comps.Count, nodes, leaves);
            }

            uint index = (uint)nodes.Count;
            nodes.Add(default);
            uint left = FlattenExpanded(node.Left!, nodes, leaves);
            uint right = FlattenExpanded(node.Right!, nodes, leaves);
            nodes[(int)index] = new GpuBvhNode
            {
                BoundsMin = node.Bounds.Min,
                Left = left,
                BoundsMax = node.Bounds.Max,
                RightOrLeaf = right
            };
            return index;
        }

        private static uint BuildFromComponents(
            IReadOnlyList<NodeComponent> comps,
            int start,
            int count,
            List<GpuBvhNode> nodes,
            List<NodeComponent> leaves)
        {
            if (count <= 0)
                throw new ArgumentOutOfRangeException(nameof(count));

            if (count <= MaxLeafItems)
            {
                uint idx = (uint)nodes.Count;
                uint leafIdx = (uint)leaves.Count;
                var c = comps[start];
                leaves.Add(c);
                nodes.Add(new GpuBvhNode
                {
                    BoundsMin = c.WorldAABB.Min,
                    Left = GpuBvhNode.LeafMarker,
                    BoundsMax = c.WorldAABB.Max,
                    RightOrLeaf = leafIdx
                });
                return idx;
            }

            var order = new int[count];
            for (int i = 0; i < count; i++)
                order[i] = start + i;

            BoundingBox bounds = comps[order[0]].WorldAABB;
            for (int i = 1; i < count; i++)
                bounds.Merge(comps[order[i]].WorldAABB);

            int axis = LongestAxis(bounds);
            Array.Sort(order, Comparer<int>.Create((ia, ib) =>
            {
                var a = comps[ia].WorldAABB;
                var b = comps[ib].WorldAABB;
                float ca = (a.Min[axis] + a.Max[axis]) * 0.5f;
                float cb = (b.Min[axis] + b.Max[axis]) * 0.5f;
                return ca.CompareTo(cb);
            }));

            int mid = Math.Max(1, count / 2);
            uint index = (uint)nodes.Count;
            nodes.Add(default);

            var leftComps = new List<NodeComponent>(mid);
            var rightComps = new List<NodeComponent>(count - mid);
            for (int i = 0; i < mid; i++)
                leftComps.Add(comps[order[i]]);
            for (int i = mid; i < count; i++)
                rightComps.Add(comps[order[i]]);

            uint left = BuildFromComponents(leftComps, 0, leftComps.Count, nodes, leaves);
            uint right = BuildFromComponents(rightComps, 0, rightComps.Count, nodes, leaves);
            nodes[(int)index] = new GpuBvhNode
            {
                BoundsMin = bounds.Min,
                Left = left,
                BoundsMax = bounds.Max,
                RightOrLeaf = right
            };
            return index;
        }

        private static uint BuildRecursive(
            IReadOnlyList<BoundingBox> bounds,
            int[] order,
            int start,
            int count,
            List<GpuBvhNode> nodes,
            List<uint> leafIndices,
            List<uint>? parents)
        {
            BoundingBox nodeBounds = bounds[order[start]];
            for (int i = 1; i < count; i++)
                nodeBounds.Merge(bounds[order[start + i]]);

            if (count <= MaxLeafItems)
            {
                uint idx = (uint)nodes.Count;
                uint leafIdx = (uint)leafIndices.Count;
                leafIndices.Add((uint)order[start]);
                nodes.Add(new GpuBvhNode
                {
                    BoundsMin = nodeBounds.Min,
                    Left = GpuBvhNode.LeafMarker,
                    BoundsMax = nodeBounds.Max,
                    RightOrLeaf = leafIdx
                });
                parents?.Add(NoParent);
                return idx;
            }

            int axis = LongestAxis(nodeBounds);
            Array.Sort(order, start, count, Comparer<int>.Create((ia, ib) =>
            {
                var a = bounds[ia];
                var b = bounds[ib];
                float ca = (a.Min[axis] + a.Max[axis]) * 0.5f;
                float cb = (b.Min[axis] + b.Max[axis]) * 0.5f;
                return ca.CompareTo(cb);
            }));

            int mid = Math.Max(1, count / 2);
            uint index = (uint)nodes.Count;
            nodes.Add(default);
            parents?.Add(NoParent);
            uint left = BuildRecursive(bounds, order, start, mid, nodes, leafIndices, parents);
            uint right = BuildRecursive(bounds, order, start + mid, count - mid, nodes, leafIndices, parents);
            if (parents != null)
            {
                parents[(int)left] = index;
                parents[(int)right] = index;
            }
            nodes[(int)index] = new GpuBvhNode
            {
                BoundsMin = nodeBounds.Min,
                Left = left,
                BoundsMax = nodeBounds.Max,
                RightOrLeaf = right
            };
            return index;
        }

        private static int LongestAxis(BoundingBox bounds)
        {
            Vector3 size = bounds.Max - bounds.Min;
            int axis = 0;
            if (size.Y > size.X) axis = 1;
            if (size.Z > (axis == 0 ? size.X : size.Y)) axis = 2;
            return axis;
        }

        /// <summary>
        /// BFS-expand from <paramref name="root"/> into up to <paramref name="maxSeeds"/>
        /// independent subtree roots for Wave32 multi-lane traversal.
        /// </summary>
        public static void CollectWaveSeeds(
            IReadOnlyList<GpuBvhNode> nodes,
            uint root,
            int maxSeeds,
            List<uint> seedsOut)
        {
            if (seedsOut == null)
                throw new ArgumentNullException(nameof(seedsOut));
            if (nodes == null || nodes.Count == 0 || maxSeeds <= 0)
                return;
            if (root >= (uint)nodes.Count)
                return;

            var queue = new Queue<uint>(Math.Min(maxSeeds * 2, nodes.Count));
            queue.Enqueue(root);

            while (queue.Count > 0)
            {
                // Stop expanding once further splits can't fit in the seed budget.
                if (queue.Count >= maxSeeds)
                    break;

                uint idx = queue.Dequeue();
                var node = nodes[(int)idx];
                if (node.IsLeaf)
                {
                    seedsOut.Add(idx);
                    continue;
                }

                if (node.Left < (uint)nodes.Count)
                    queue.Enqueue(node.Left);
                if (node.RightOrLeaf < (uint)nodes.Count)
                    queue.Enqueue(node.RightOrLeaf);
            }

            while (queue.Count > 0 && seedsOut.Count < maxSeeds)
                seedsOut.Add(queue.Dequeue());
        }

        /// <summary>
        /// Remap child / leaf-table indices after appending a forest at <paramref name="nodeOffset"/> /
        /// <paramref name="leafOffset"/>.
        /// </summary>
        public static void OffsetForestInPlace(
            List<GpuBvhNode> nodes,
            int nodeStart,
            int nodeCount,
            uint nodeOffset,
            uint leafOffset)
        {
            if (nodes == null || nodeCount <= 0)
                return;
            for (int i = 0; i < nodeCount; i++)
            {
                int idx = nodeStart + i;
                var n = nodes[idx];
                if (n.IsLeaf)
                {
                    n.RightOrLeaf += leafOffset;
                }
                else
                {
                    n.Left += nodeOffset;
                    n.RightOrLeaf += nodeOffset;
                }
                nodes[idx] = n;
            }
        }

        // Local cones are pose-invariant — never re-scan mesh vertices on transform refit.
        private static readonly Dictionary<int, GpuBvhNormalCone> LocalConeCache = new();

        public static void InvalidateLocalConeCache(int meshId) => LocalConeCache.Remove(meshId);

        public static void ClearLocalConeCache() => LocalConeCache.Clear();

        /// <summary>
        /// Cached local-space normal cone (average normal + max angular spread).
        /// </summary>
        public static GpuBvhNormalCone GetCachedMeshNormalCone(Mesh? mesh)
        {
            if (mesh?.Vertices == null || mesh.Vertices.Length == 0)
                return GpuBvhNormalCone.Disabled;

            if (LocalConeCache.TryGetValue(mesh.MeshId, out var cached))
                return cached;

            var cone = ComputeMeshNormalConeUncached(mesh);
            LocalConeCache[mesh.MeshId] = cone;
            return cone;
        }

        /// <summary>
        /// Local-space normal cone for a mesh (average normal + max angular spread).
        /// Prefer <see cref="GetCachedMeshNormalCone"/> on hot paths.
        /// </summary>
        public static GpuBvhNormalCone ComputeMeshNormalCone(Mesh? mesh)
            => GetCachedMeshNormalCone(mesh);

        private static GpuBvhNormalCone ComputeMeshNormalConeUncached(Mesh mesh)
        {
            Vector3 sum = Vector3.Zero;
            int n = mesh.Vertices.Length;
            for (int i = 0; i < n; i++)
                sum += Vertex.UnpackNormal(mesh.Vertices[i].PackedNormal);

            if (sum.LengthSquared < 1e-10f)
                return GpuBvhNormalCone.Disabled;

            Vector3 axis = sum.Normalized();
            float minDot = 1f;
            for (int i = 0; i < n; i++)
            {
                Vector3 ni = Vertex.UnpackNormal(mesh.Vertices[i].PackedNormal);
                minDot = MathF.Min(minDot, Vector3.Dot(axis, ni));
            }

            // Hemisphere+ of normals → cannot backface-cull. Pad slightly for grazing edges.
            if (minDot <= 0.02f)
                return GpuBvhNormalCone.Disabled;
            float cosAngle = MathHelper.Clamp(minDot - 0.02f, 0f, 1f);
            return new GpuBvhNormalCone { Axis = axis, CosAngle = cosAngle };
        }

        public static GpuBvhNormalCone TransformCone(in GpuBvhNormalCone local, in Matrix4 model)
        {
            if (local.CosAngle <= 0f)
                return GpuBvhNormalCone.Disabled;

            // Angle is rotation-invariant only under uniform scale; non-uniform → disable.
            // OpenTK Matrix4 columns = basis axes (column-vector multiply).
            float sx = new Vector3(model.M11, model.M21, model.M31).Length;
            float sy = new Vector3(model.M12, model.M22, model.M32).Length;
            float sz = new Vector3(model.M13, model.M23, model.M33).Length;
            float sMin = MathF.Min(sx, MathF.Min(sy, sz));
            float sMax = MathF.Max(sx, MathF.Max(sy, sz));
            if (sMin < 1e-8f || sMax > sMin * 1.08f)
                return GpuBvhNormalCone.Disabled;

            var axis = Vector3.TransformNormal(local.Axis, model);
            if (axis.LengthSquared < 1e-10f)
                return GpuBvhNormalCone.Disabled;
            axis.Normalize();
            return new GpuBvhNormalCone { Axis = axis, CosAngle = local.CosAngle };
        }

        public static GpuBvhNormalCone MergeCones(in GpuBvhNormalCone a, in GpuBvhNormalCone b)
        {
            if (a.CosAngle <= 0f || b.CosAngle <= 0f)
                return GpuBvhNormalCone.Disabled;

            Vector3 axis = a.Axis + b.Axis;
            if (axis.LengthSquared < 1e-10f)
                return GpuBvhNormalCone.Disabled;
            axis.Normalize();

            float angA = MathF.Acos(MathHelper.Clamp(a.CosAngle, -1f, 1f));
            float angB = MathF.Acos(MathHelper.Clamp(b.CosAngle, -1f, 1f));
            float sep = MathF.Acos(MathHelper.Clamp(Vector3.Dot(a.Axis, b.Axis), -1f, 1f));
            float half = 0.5f * sep + MathF.Max(angA, angB);
            // ≥ hemisphere → disable (shader also rejects cosAngle <= 0).
            if (half >= MathF.PI * 0.5f)
                return GpuBvhNormalCone.Disabled;

            return new GpuBvhNormalCone
            {
                Axis = axis,
                CosAngle = MathF.Cos(half)
            };
        }

        /// <summary>
        /// Fill per-node cones: leaves from mesh+model, internals by merging children (needs parents).
        /// </summary>
        public static void BuildNormalCones(
            IReadOnlyList<GpuBvhNode> nodes,
            IReadOnlyList<uint> parents,
            IReadOnlyList<GpuBvhLeafDraw> leaves,
            Func<uint, GpuBvhNormalCone> leafConeForSourceInstance,
            List<GpuBvhNormalCone> conesOut)
        {
            conesOut.Clear();
            int count = nodes.Count;
            for (int i = 0; i < count; i++)
                conesOut.Add(GpuBvhNormalCone.Disabled);

            for (int i = 0; i < count; i++)
            {
                if (!nodes[i].IsLeaf)
                    continue;
                uint leafTable = nodes[i].RightOrLeaf;
                if (leafTable >= (uint)leaves.Count)
                    continue;
                conesOut[i] = leafConeForSourceInstance(leaves[(int)leafTable].SourceInstance);
            }

            // Children are allocated after their parent placeholder → higher indices.
            // Walk high→low so children are merged before parents.
            _ = parents; // topology already encoded in Left/RightOrLeaf
            for (int i = count - 1; i >= 0; i--)
            {
                if (nodes[i].IsLeaf)
                    continue;
                uint L = nodes[i].Left;
                uint R = nodes[i].RightOrLeaf;
                if (L >= (uint)count || R >= (uint)count)
                    continue;
                conesOut[i] = MergeCones(conesOut[(int)L], conesOut[(int)R]);
            }
        }
    }
}
