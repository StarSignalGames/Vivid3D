using System;
using System.Collections.Generic;

namespace Virtual3D.Draw
{
    /// <summary>
    /// One rigid mesh's cluster DAG. Leaves are the original meshlets. Later clusters are
    /// coarser parents built with meshoptimizer's cluster LOD (partition, lock borders, simplify, re-cluster).
    /// Object space: rigid movers reuse this and only change the instance matrix.
    /// </summary>
    public sealed class ClusterLodAsset
    {
        public int Offset;
        public int Count;
        public int LeafCount;
        /// <summary>Triangles in the leaf clusters. A coarser cut is below this.</summary>
        public int LeafTris;
        public int CookStamp;
        public ClusterGpu[] Clusters = Array.Empty<ClusterGpu>();
        public uint[] VertexIds = Array.Empty<uint>();
        public uint[] PackedTris = Array.Empty<uint>();
    }

    /// <summary>80-byte GPU record. Matches <c>ClusterGpu</c> in the cluster LOD shaders.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    public struct ClusterGpu
    {
        public OpenTK.Mathematics.Vector4 Sphere;
        public OpenTK.Mathematics.Vector4 Cone;
        /// <summary>Object-space cone apex (xyz). w is unused. Perspective backface test uses this, not the sphere center.</summary>
        public OpenTK.Mathematics.Vector4 Apex;
        public float SelfError;
        public float ParentError;
        public uint VertexOffset;
        public uint VertexCount;
        public uint TriOffset;
        public uint TriCount;
        public uint Pad0;
        public uint Pad1;
    }

    /// <summary>
    /// Raster cluster hierarchy. Leaves are the original meshlets. Each coarser level simplifies a
    /// group with the border it shares with other groups locked, and the result is kept only when
    /// that border is unchanged. Lighting uses the original vertex normals. Collapses stop at
    /// <see cref="GameRenderer.MeshletCollapsePercent"/> of the mesh size. Shown error is half the
    /// geometric error so a small sphere uses the coarse clusters. UV error is part of the
    /// simplify metric, so a coarse patch cannot smear one chart across the surface.
    /// </summary>
    public static class ClusterLodBuilder
    {
        public const int MaxVertices = 64;
        public const int MaxTriangles = 126;
        public const int MinTriangles = 42;
        public const int PartitionSize = 16;
        public const float SimplifyRatio = 0.5f;
        public const float SimplifyStuck = 0.85f;
        public const float TerminalError = 1.0e16f;
        /// <summary>Shown error is half the geometric error, so a small sphere on screen drops to the coarse clusters instead of sitting on a dense level.</summary>
        public const float LodErrorScale = 0.5f;
        /// <summary>
        /// UV error is measured in the same 0–1 space as the normalized mesh.
        /// A collapse that slides the mapping by more than the geometric budget is rejected,
        /// so a coarse patch cannot smear one chart across the surface.
        /// </summary>
        static readonly float[] UvAttributeWeights = { 1f, 1f };
        static bool _optimizeMeshlets = true;

        sealed class Node
        {
            public uint[] Indices = Array.Empty<uint>();
            public float SelfError;
            public float ParentError = TerminalError;
            public bool IsLeaf;
            public MeshOptNative.Bounds Bounds;
            /// <summary>Sphere the parent error is projected with. Shared with the coarser clusters that replace this one.</summary>
            public float ParentX, ParentY, ParentZ, ParentR;
            public bool HasParentSphere;
        }

        public static ClusterLodAsset? Build(Mesh mesh, Action<float, string>? progress = null)
        {
            if (mesh == null || mesh.Vertices == null || mesh.Indices == null)
                return null;
            if (mesh.IsSkeletal || mesh.TriangleCount < 1 || !MeshOptNative.IsAvailable)
                return null;
            progress?.Invoke(0.02f, "Clustering");

            int vertexCount = mesh.VertexCount;
            var positions = new float[vertexCount * 3];
            for (int i = 0; i < vertexCount; i++)
            {
                var p = mesh.Vertices[i].Position;
                positions[i * 3] = p.X;
                positions[i * 3 + 1] = p.Y;
                positions[i * 3 + 2] = p.Z;
            }

            var remap = new uint[vertexCount];
            MeshOptNative.LF_MeshOpt_GeneratePositionRemap(remap, positions, (uint)vertexCount, 12);

            var source = new uint[mesh.Indices.Length];
            Array.Copy(mesh.Indices, source, source.Length);
            // How far the surface may move, as a fraction of the mesh. Past this the level is not built.
            SphereOf(source, positions, vertexCount, out _, out _, out _, out float extent);
            float collapse = Math.Clamp(GameRenderer.MeshletCollapsePercent, 1f, 40f) * 0.01f;
            float maxError = MathF.Max(extent * collapse, 1e-3f);

            var nodes = Clusterize(source, positions, vertexCount, isLeaf: true);
            if (nodes.Count == 0)
                return null;
            progress?.Invoke(0.12f, nodes.Count.ToString() + " clusters");

            var pending = new List<int>(nodes.Count);
            for (int i = 0; i < nodes.Count; i++)
                pending.Add(i);

            var uvs = new float[vertexCount * 2];
            var sourceVerts = mesh.Vertices;
            for (int i = 0; i < vertexCount; i++)
            {
                var uv = sourceVerts[i].UV;
                uvs[i * 2] = uv.X;
                uvs[i * 2 + 1] = uv.Y;
            }

            var locks = new byte[vertexCount];
            // A UV seam is not locked. Locking it lets each side collapse apart and opens a crack.
            // The seam's UVs are an error term instead, so permissive welding cannot smear the chart.
            // A real crease, where the normals differ, stays protected.
            ProtectHardEdges(locks, mesh, remap);
            int depth = 0;
            while (pending.Count > 1 && depth < 32 && nodes.Count < 65536)
            {
                var groups = Partition(pending, nodes, positions, remap, vertexCount);
                pending.Clear();
                LockBoundaries(locks, groups, nodes, remap);

                bool any = false;
                int groupCount = groups.Count;
                for (int g = 0; g < groupCount; g++)
                {
                    var group = groups[g];
                    if (group.Count == 0)
                        continue;
                    if ((g & 3) == 0)
                    {
                        float span = groupCount <= 1 ? 1f : g / (float)(groupCount - 1);
                        float level = Math.Clamp((depth + span) / 8f, 0f, 1f);
                        progress?.Invoke(0.12f + 0.8f * level, "Level " + (depth + 1).ToString());
                    }
                    // A group that cannot keep its border stays as it is. Unlocking it and
                    // simplifying anyway is what opened the cracks at distance.
                    // Half the triangles first. A border that will not survive that much
                    // still collapses a smaller step, instead of staying full detail at every distance.
                    bool emitted = TryEmitLevel(nodes, group, positions, uvs, remap, vertexCount, locks, SimplifyRatio, 3, maxError, pending);
                    if (!emitted)
                        emitted = TryEmitLevel(nodes, group, positions, uvs, remap, vertexCount, locks, 0.75f, 3, maxError, pending);
                    if (emitted)
                        any = true;
                    else
                    {
                        // A group that cannot collapse this pass has to stay in the pool.
                        // Dropping it leaves that patch at full detail beside neighbors that did collapse.
                        for (int k = 0; k < group.Count; k++)
                            pending.Add(group[k]);
                    }
                }

                if (!any)
                    break;
                depth++;
            }

            for (int i = 0; i < pending.Count; i++)
                nodes[pending[i]].ParentError = TerminalError;

            progress?.Invoke(0.95f, "Packing");
            return Pack(nodes);
        }

        static unsafe List<Node> Clusterize(uint[] indices, float[] positions, int vertexCount, bool isLeaf)
        {
            var result = new List<Node>();
            if (indices.Length < 3)
                return result;

            uint bound = MeshOptNative.LF_MeshOpt_BuildMeshletsBound((uint)indices.Length, MaxVertices, MinTriangles);
            if (bound == 0)
                return result;
            var meshlets = new MeshOptNative.Meshlet[bound];
            var meshletVerts = new uint[indices.Length];
            var meshletTris = new byte[indices.Length];
            uint count;
            fixed (MeshOptNative.Meshlet* pm = meshlets)
            fixed (uint* pv = meshletVerts)
            fixed (byte* pt = meshletTris)
            fixed (uint* pi = indices)
            fixed (float* pp = positions)
            {
                count = MeshOptNative.LF_MeshOpt_BuildMeshletsFlexPtr(
                    pm, pv, pt, pi, (uint)indices.Length,
                    pp, (uint)vertexCount, 12,
                    MaxVertices, MinTriangles, MaxTriangles, 0f, 2f);
            }
            count = Math.Min(count, bound);

            var localVerts = new uint[MaxVertices];
            var localTris = new byte[MaxTriangles * 3];
            for (uint m = 0; m < count; m++)
            {
                var ml = meshlets[m];
                if (ml.VertexCount == 0 || ml.TriangleCount == 0 || ml.VertexCount > MaxVertices || ml.TriangleCount > MaxTriangles)
                    continue;
                int triBytes = (int)ml.TriangleCount * 3;
                Array.Copy(meshletVerts, (int)ml.VertexOffset, localVerts, 0, (int)ml.VertexCount);
                Array.Copy(meshletTris, (int)ml.TriangleOffset, localTris, 0, triBytes);
                if (_optimizeMeshlets)
                {
                    try
                    {
                        fixed (uint* ov = localVerts)
                        fixed (byte* ot = localTris)
                            MeshOptNative.LF_MeshOpt_OptimizeMeshletPtr(ov, ot, ml.TriangleCount, ml.VertexCount);
                    }
                    catch (EntryPointNotFoundException)
                    {
                        _optimizeMeshlets = false;
                    }
                    catch (DllNotFoundException)
                    {
                        _optimizeMeshlets = false;
                    }
                }

                var expanded = new uint[triBytes];
                for (int t = 0; t < triBytes; t++)
                {
                    int local = localTris[t];
                    if ((uint)local >= ml.VertexCount)
                        local = 0;
                    expanded[t] = localVerts[local];
                }

                var node = new Node
                {
                    Indices = expanded,
                    IsLeaf = isLeaf,
                    Bounds = MeshOptNative.LF_MeshOpt_ComputeClusterBounds(expanded, (uint)expanded.Length, positions, (uint)vertexCount, 12)
                };
                result.Add(node);
            }

            return result;
        }

        static List<List<int>> Partition(List<int> pending, List<Node> nodes, float[] positions, uint[] remap, int vertexCount)
        {
            int clusterCount = pending.Count;
            var groups = new List<List<int>>();
            if (clusterCount == 0)
                return groups;

            int total = 0;
            var counts = new uint[clusterCount];
            for (int i = 0; i < clusterCount; i++)
            {
                counts[i] = (uint)nodes[pending[i]].Indices.Length;
                total += (int)counts[i];
            }

            // Same position must count as the same vertex, or the UV seam splits the
            // sphere and the two sides are never locked to each other.
            var concatenated = new uint[total];
            int cursor = 0;
            for (int i = 0; i < clusterCount; i++)
            {
                var idx = nodes[pending[i]].Indices;
                for (int k = 0; k < idx.Length; k++)
                {
                    uint v = idx[k];
                    concatenated[cursor++] = v < (uint)remap.Length ? remap[v] : v;
                }
            }

            var dest = new uint[clusterCount];
            MeshOptNative.LF_MeshOpt_PartitionClusters(
                dest, concatenated, (uint)total, counts, (uint)clusterCount,
                positions, (uint)vertexCount, 12, PartitionSize);

            var map = new Dictionary<uint, List<int>>();
            for (int i = 0; i < clusterCount; i++)
            {
                if (!map.TryGetValue(dest[i], out var list))
                {
                    list = new List<int>();
                    map.Add(dest[i], list);
                    groups.Add(list);
                }
                list.Add(pending[i]);
            }

            return groups;
        }

        static void LockBoundaries(byte[] locks, List<List<int>> groups, List<Node> nodes, uint[] remap)
        {
            for (int i = 0; i < locks.Length; i++)
                locks[i] = (byte)(locks[i] & ~(1 | 128));

            for (int g = 0; g < groups.Count; g++)
            {
                var group = groups[g];
                for (int c = 0; c < group.Count; c++)
                {
                    var idx = nodes[group[c]].Indices;
                    for (int k = 0; k < idx.Length; k++)
                    {
                        uint r = remap[idx[k]];
                        locks[r] = (byte)(locks[r] | (locks[r] >> 7));
                    }
                }
                for (int c = 0; c < group.Count; c++)
                {
                    var idx = nodes[group[c]].Indices;
                    for (int k = 0; k < idx.Length; k++)
                    {
                        uint r = remap[idx[k]];
                        locks[r] = (byte)(locks[r] | 128);
                    }
                }
            }

            for (int i = 0; i < locks.Length; i++)
            {
                uint r = remap[i];
                locks[i] = (byte)((locks[r] & MeshOptNative.SimplifyVertexLock) | (locks[i] & MeshOptNative.SimplifyVertexProtect));
            }
        }

        static void ProtectHardEdges(byte[] locks, Mesh mesh, uint[] remap)
        {
            var verts = mesh.Vertices;
            int n = Math.Min(verts.Length, remap.Length);
            for (int i = 0; i < n; i++)
            {
                uint r = remap[i];
                if (r == (uint)i || r >= (uint)verts.Length)
                    continue;
                var a = Vertex.UnpackNormal(verts[i].PackedNormal);
                var b = Vertex.UnpackNormal(verts[r].PackedNormal);
                if (OpenTK.Mathematics.Vector3.Dot(a, b) < 0.5f)
                    locks[i] |= MeshOptNative.SimplifyVertexProtect;
            }
        }

        static bool TryEmitLevel(List<Node> nodes, List<int> group, float[] positions, float[] uvs, uint[] remap, int vertexCount, byte[] useLocks, float ratio, int minTris, float maxError, List<int> pending)
        {
            int mergedTris = 0;
            float prevError = 0f;
            for (int k = 0; k < group.Count; k++)
            {
                mergedTris += nodes[group[k]].Indices.Length;
                if (nodes[group[k]].SelfError > prevError)
                    prevError = nodes[group[k]].SelfError;
            }
            if (mergedTris < 9)
                return false;

            var merged = new uint[mergedTris];
            int cursor = 0;
            for (int k = 0; k < group.Count; k++)
            {
                var idx = nodes[group[k]].Indices;
                Array.Copy(idx, 0, merged, cursor, idx.Length);
                cursor += idx.Length;
            }

            int triCount = merged.Length / 3;
            uint target = (uint)Math.Max(minTris, (int)(triCount * ratio)) * 3u;
            if (target >= merged.Length)
                target = (uint)Math.Max(3, triCount / 2) * 3u;
            var groupLocks = (byte[])useLocks.Clone();
            LockOpenEdges(groupLocks, merged, remap);
            if (target >= merged.Length || !TrySimplify(merged, positions, uvs, vertexCount, groupLocks, target, maxError, out var simplified, out float error))
                return false;
            if (simplified.Length > (int)(merged.Length * SimplifyStuck) || error > maxError)
                return false;
            // The border this group shares with its neighbors has to be the same edges
            // afterwards. A new open edge here is a crack at every distance.
            if (!BorderKept(merged, simplified, remap))
                return false;

            float mergedError = Math.Max(prevError, error);
            var children = Clusterize(simplified, positions, vertexCount, isLeaf: false);
            if (children.Count == 0)
                return false;

            // Tight sphere of this cut, shared by the clusters that drop out and the ones that replace them.
            SphereOf(simplified, positions, vertexCount, out float mx, out float my, out float mz, out float mr);
            for (int k = 0; k < group.Count; k++)
            {
                var src = nodes[group[k]];
                src.ParentError = mergedError;
                src.ParentX = mx;
                src.ParentY = my;
                src.ParentZ = mz;
                src.ParentR = mr;
                src.HasParentSphere = true;
            }

            for (int c = 0; c < children.Count; c++)
            {
                var child = children[c];
                child.SelfError = mergedError;
                child.Bounds.CenterX = mx;
                child.Bounds.CenterY = my;
                child.Bounds.CenterZ = mz;
                child.Bounds.Radius = mr;
                nodes.Add(child);
                pending.Add(nodes.Count - 1);
            }
            return true;
        }

        static void LockOpenEdges(byte[] locks, uint[] indices, uint[] remap)
        {
            var uses = EdgeUses(indices, remap);
            var border = new HashSet<uint>();
            foreach (var kv in uses)
            {
                if (kv.Value != 1)
                    continue;
                border.Add(kv.Key.Item1);
                border.Add(kv.Key.Item2);
            }
            if (border.Count == 0)
                return;
            for (int i = 0; i < locks.Length; i++)
            {
                uint r = i < remap.Length ? remap[i] : (uint)i;
                if (border.Contains(r))
                    locks[i] |= MeshOptNative.SimplifyVertexLock;
            }
        }

        static bool BorderKept(uint[] before, uint[] after, uint[] remap)
        {
            var src = EdgeUses(before, remap);
            var dst = EdgeUses(after, remap);
            foreach (var kv in src)
            {
                if (kv.Value != 1)
                    continue;
                if (!dst.TryGetValue(kv.Key, out int n) || n < 1)
                    return false;
            }
            foreach (var kv in dst)
            {
                if (kv.Value != 1)
                    continue;
                if (!src.TryGetValue(kv.Key, out int n) || n != 1)
                    return false;
            }
            return true;
        }

        static Dictionary<(uint, uint), int> EdgeUses(uint[] indices, uint[] remap)
        {
            var edges = new Dictionary<(uint, uint), int>();
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                void Edge(uint a, uint b)
                {
                    if (a >= (uint)remap.Length || b >= (uint)remap.Length)
                        return;
                    uint ra = remap[a], rb = remap[b];
                    if (ra == rb)
                        return;
                    if (ra > rb)
                        (ra, rb) = (rb, ra);
                    var key = (ra, rb);
                    edges[key] = edges.TryGetValue(key, out int n) ? n + 1 : 1;
                }
                Edge(indices[i], indices[i + 1]);
                Edge(indices[i + 1], indices[i + 2]);
                Edge(indices[i + 2], indices[i]);
            }
            return edges;
        }

        static bool TrySimplify(uint[] merged, float[] positions, float[] uvs, int vertexCount, byte[] locks, uint target, float maxError, out uint[] simplified, out float error)
        {
            simplified = Array.Empty<uint>();
            error = 0f;
            var dst = new uint[merged.Length];
            uint options = MeshOptNative.SimplifySparse | MeshOptNative.SimplifyErrorAbsolute | MeshOptNative.SimplifyPermissive;
            uint n = MeshOptNative.LF_MeshOpt_SimplifyWithAttributesLocked(
                dst, merged, (uint)merged.Length,
                positions, (uint)vertexCount, 12,
                uvs, 8, UvAttributeWeights, 2,
                locks, target, maxError, options, ref error);
            // Sloppy simplify opens holes. A group that cannot reduce stays at this level.
            if (n >= merged.Length || n < 3)
                return false;

            if ((n % 3) != 0)
                n -= n % 3;
            simplified = new uint[n];
            Array.Copy(dst, simplified, n);
            return simplified.Length >= 3 && simplified.Length < merged.Length;
        }

        static ClusterLodAsset Pack(List<Node> nodes)
        {
            var ordered = new List<Node>(nodes.Count);
            for (int i = 0; i < nodes.Count; i++)
                if (nodes[i].IsLeaf && nodes[i].Indices.Length >= 3)
                    ordered.Add(nodes[i]);
            int leafCount = ordered.Count;
            for (int i = 0; i < nodes.Count; i++)
                if (!nodes[i].IsLeaf && nodes[i].Indices.Length >= 3)
                    ordered.Add(nodes[i]);
            if (leafCount == 0)
                return new ClusterLodAsset();

            var clusters = new ClusterGpu[ordered.Count];
            var vertIds = new List<uint>(ordered.Count * 32);
            var tris = new List<uint>(ordered.Count * 64);

            for (int i = 0; i < ordered.Count; i++)
            {
                var n = ordered[i];
                var map = new Dictionary<uint, uint>();
                uint vcount = 0;
                int triCount = n.Indices.Length / 3;
                uint triBase = (uint)tris.Count;
                uint vertBase = (uint)vertIds.Count;
                for (int t = 0; t < triCount; t++)
                {
                    uint i0 = n.Indices[t * 3];
                    uint i1 = n.Indices[t * 3 + 1];
                    uint i2 = n.Indices[t * 3 + 2];
                    uint l0 = Local(map, vertIds, ref vcount, i0);
                    uint l1 = Local(map, vertIds, ref vcount, i1);
                    uint l2 = Local(map, vertIds, ref vcount, i2);
                    if (vcount > MaxVertices)
                        break;
                    tris.Add(l0 | (l1 << 8) | (l2 << 16));
                }

                var b = n.Bounds;
                var selfSphere = new OpenTK.Mathematics.Vector4(b.CenterX, b.CenterY, b.CenterZ, Math.Max(b.Radius, 1e-5f));
                var parentSphere = n.HasParentSphere
                    ? new OpenTK.Mathematics.Vector4(n.ParentX, n.ParentY, n.ParentZ, Math.Max(n.ParentR, 1e-5f))
                    : selfSphere;
                clusters[i] = new ClusterGpu
                {
                    Sphere = selfSphere,
                    Cone = new OpenTK.Mathematics.Vector4(b.ConeAxisX, b.ConeAxisY, b.ConeAxisZ, b.ConeCutoff),
                    // Apex is the sphere ParentError is projected with (not the cone apex).
                    Apex = parentSphere,
                    SelfError = n.IsLeaf ? 0f : n.SelfError * LodErrorScale,
                    ParentError = n.ParentError >= TerminalError * 0.5f ? n.ParentError : n.ParentError * LodErrorScale,
                    VertexOffset = vertBase,
                    VertexCount = vcount,
                    TriOffset = triBase,
                    TriCount = (uint)Math.Max(0, tris.Count - (int)triBase)
                };
            }

            int leafTris = 0;
            for (int i = 0; i < leafCount && i < clusters.Length; i++)
                leafTris += (int)clusters[i].TriCount;
            return new ClusterLodAsset
            {
                Count = clusters.Length,
                LeafCount = leafCount,
                LeafTris = leafTris,
                Clusters = clusters,
                VertexIds = vertIds.ToArray(),
                PackedTris = tris.ToArray()
            };
        }

        static void SphereOf(uint[] indices, float[] positions, int vertexCount, out float x, out float y, out float z, out float radius)
        {
            var used = new bool[vertexCount];
            double sx = 0, sy = 0, sz = 0;
            int n = 0;
            for (int i = 0; i < indices.Length; i++)
            {
                uint v = indices[i];
                if (v >= (uint)vertexCount || used[v])
                    continue;
                used[v] = true;
                sx += positions[v * 3];
                sy += positions[v * 3 + 1];
                sz += positions[v * 3 + 2];
                n++;
            }
            if (n == 0)
            {
                x = y = z = 0f;
                radius = 1e-5f;
                return;
            }
            x = (float)(sx / n);
            y = (float)(sy / n);
            z = (float)(sz / n);
            float r2 = 0f;
            Array.Clear(used);
            for (int i = 0; i < indices.Length; i++)
            {
                uint v = indices[i];
                if (v >= (uint)vertexCount || used[v])
                    continue;
                used[v] = true;
                float dx = positions[v * 3] - x;
                float dy = positions[v * 3 + 1] - y;
                float dz = positions[v * 3 + 2] - z;
                float d2 = dx * dx + dy * dy + dz * dz;
                if (d2 > r2)
                    r2 = d2;
            }
            radius = MathF.Max(MathF.Sqrt(r2), 1e-5f);
        }

        static uint Local(Dictionary<uint, uint> map, List<uint> vertIds, ref uint count, uint vertex)
        {
            if (map.TryGetValue(vertex, out uint local))
                return local;
            local = count++;
            map.Add(vertex, local);
            vertIds.Add(vertex);
            return local;
        }
    }
}
