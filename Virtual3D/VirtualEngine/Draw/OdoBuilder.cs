using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public static class OdoBuilder
    {
        public const int MinSourceTriangles = 128;
        public const int MaxClusterTriangles = 64;
        private const int MaxClusterVertices = 64;
        // meshopt_buildMeshletsFlex expects triangle limits divisible by 4.
        private const int MinClusterTriangles = ((MaxClusterTriangles / 3 + 3) / 4) * 4;
        private const int TargetPartitionSize = 16;
        private const float SimplifyRatio = 0.5f;
        private const float SimplifyThreshold = 0.85f;
        private const float SimplifyErrorMergePrevious = 1.0f;
        private const float SimplifyErrorMergeAdditive = 0.0f;
        private const float SimplifyErrorFactorSloppy = 2.0f;
        private const int AttributeCount = 8;
        // All attribute weights are zero: simplification is driven purely by position quadric
        // error. Normal/tangent quality at LOD levels is not perceptible from distance, and
        // giving them non-zero weights on faceted meshes (per-face normals = wildly different
        // normals at each weld group) causes every collapse to incur a huge attribute cost,
        // leaving the simplifier with only a handful of viable collapses per group. UV-seam
        // protection is handled explicitly via SimplifyVertexProtect flags set in
        // BuildBaseVertexLocks, which is the correct mechanism for seam preservation.
        private static readonly float[] AttributeWeights = { 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f };
        private static readonly bool OdoGenerationEnabled = false;

        public static bool EnsureValidOdoAsset(Mesh sourceMesh, string? debugNameHint = null)
        {
            // ODO is retired engine-wide. Make direct calls harmless and discard stale data.
            if (!OdoGenerationEnabled)
            {
                sourceMesh.OdoAsset?.DisposeOwnedMeshes(sourceMesh);
                sourceMesh.OdoAsset = null;
                sourceMesh.OdoBuildStatus = "disabled";
                return false;
            }

            if (sourceMesh.IsSkeletal)
            {
                sourceMesh.OdoAsset = null;
                sourceMesh.OdoBuildStatus = "skeletal";
                return false;
            }

            if (sourceMesh.TriangleCount < MinSourceTriangles)
            {
                sourceMesh.OdoAsset = null;
                sourceMesh.OdoBuildStatus = $"below_min_tris:{sourceMesh.TriangleCount}";
                return false;
            }

            if (sourceMesh.OdoAsset is { IsValid: true } existingAsset)
            {
                if (!NeedsHierarchyRebuild(sourceMesh, existingAsset))
                {
                    sourceMesh.OdoBuildStatus = "valid";
                    return false;
                }

                sourceMesh.OdoBuildStatus = $"rebuild_trivial_odo:g{existingAsset.Groups.Length}:c{existingAsset.Clusters.Length}";
            }

            sourceMesh.OdoAsset = Build(sourceMesh, debugNameHint);
            if (sourceMesh.OdoAsset is { IsValid: true } builtAsset)
                sourceMesh.OdoBuildStatus = $"{sourceMesh.OdoBuildStatus}|valid:g{builtAsset.Groups.Length}:c{builtAsset.Clusters.Length}";
            else
                sourceMesh.OdoBuildStatus = "build_failed";
            return sourceMesh.OdoAsset is { IsValid: true };
        }

        private static bool NeedsHierarchyRebuild(Mesh sourceMesh, OdoAsset asset)
        {
            if (!asset.IsValid)
                return true;

            // Large meshes should not collapse to a single trivial cluster/group.
            if (sourceMesh.TriangleCount > MaxClusterTriangles)
            {
                if (asset.Groups.Length <= 1 || asset.Clusters.Length <= 1)
                    return true;

                bool hasRefinement = false;
                for (int i = 0; i < asset.Clusters.Length; i++)
                {
                    if (asset.Clusters[i].RefinedGroupIndex >= 0)
                    {
                        hasRefinement = true;
                        break;
                    }
                }

                if (!hasRefinement)
                    return true;
            }

            return false;
        }

        private static OdoAsset? Build(Mesh sourceMesh, string? debugNameHint = null)
        {
            var debugLog = debugNameHint != null ? new List<string>() : null;
            OdoAsset? result;
            try
            {
                result = BuildInternal(sourceMesh, debugLog);
            }
            catch (Exception ex)
            {
                debugLog?.Add($"EXCEPTION during build: {ex}");
                if (debugNameHint != null)
                    WriteOdoDebugFile(debugNameHint, sourceMesh, null, debugLog!);
                throw;
            }

            if (debugNameHint != null)
                WriteOdoDebugFile(debugNameHint, sourceMesh, result, debugLog!);
            return result;
        }

        private static void WriteOdoDebugFile(string debugNameHint, Mesh sourceMesh, OdoAsset? asset, List<string> debugLog)
        {
            try
            {
                string outPath = debugNameHint + "_odo.txt";

                var sb = new StringBuilder();
                sb.AppendLine($"ODO cook debug export: {Path.GetFileName(debugNameHint)}");
                sb.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                sb.AppendLine($"Build status: {sourceMesh.OdoBuildStatus}");
                sb.AppendLine();
                sb.AppendLine("--- Build log ---");
                foreach (string line in debugLog)
                    sb.AppendLine(line);
                sb.AppendLine();

                if (asset is { IsValid: true })
                {
                    sb.AppendLine("--- Groups ---");
                    for (int i = 0; i < asset.Groups.Length; i++)
                    {
                        OdoGroup g = asset.Groups[i];
                        bool isRoot = Array.IndexOf(asset.RootGroupIndices, i) >= 0;
                        sb.AppendLine(
                            $"[{i}] depth={g.Depth} clusterStart={g.ClusterStart} clusterCount={g.ClusterCount} " +
                            $"error={(g.Error >= float.MaxValue * 0.5f ? "inf" : g.Error.ToString("F6", CultureInfo.InvariantCulture))}" +
                            (isRoot ? " [ROOT]" : ""));
                    }

                    sb.AppendLine();
                    sb.AppendLine("--- Clusters ---");
                    for (int i = 0; i < asset.Clusters.Length; i++)
                    {
                        OdoCluster c = asset.Clusters[i];
                        sb.AppendLine(
                            $"[{i}] group={c.GroupIndex} refinedGroup={c.RefinedGroupIndex} " +
                            $"triangles={c.IndexCount / 3} vertexCount={c.VertexCount} radius={c.LocalRadius:F4}");
                    }

                    sb.AppendLine();
                    sb.AppendLine("--- Per-depth totals ---");
                    var depthTris = new Dictionary<int, long>();
                    var depthClusters = new Dictionary<int, int>();
                    for (int i = 0; i < asset.Clusters.Length; i++)
                    {
                        OdoCluster c = asset.Clusters[i];
                        int d = asset.Groups[c.GroupIndex].Depth;
                        depthTris.TryGetValue(d, out long t);
                        depthTris[d] = t + c.IndexCount / 3;
                        depthClusters.TryGetValue(d, out int cc);
                        depthClusters[d] = cc + 1;
                    }
                    foreach (var kv in depthTris)
                        sb.AppendLine($"depth={kv.Key}: clusters={depthClusters[kv.Key]} totalTriangles={kv.Value}");
                }
                else
                {
                    sb.AppendLine("(no valid asset produced)");
                }

                File.WriteAllText(outPath, sb.ToString());
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ODO] Failed to write debug file for '{debugNameHint}': {ex.Message}");
            }
        }

        private static OdoAsset? BuildInternal(Mesh sourceMesh, List<string>? debugLog)
        {
            if (!MeshOptNative.IsAvailable)
            {
                sourceMesh.OdoBuildStatus = "meshopt_unavailable";
                return null;
            }

            if (sourceMesh.Vertices == null || sourceMesh.Indices == null || sourceMesh.Indices.Length < 3)
            {
                sourceMesh.OdoBuildStatus = "invalid_source_mesh";
                return null;
            }

            WorkingMeshData working = BuildWorkingMeshData(sourceMesh, debugLog);
            if (debugLog != null)
            {
                int lockedCount = 0, protectedCount = 0;
                for (int i = 0; i < working.BaseVertexLocks.Length; i++)
                {
                    if ((working.BaseVertexLocks[i] & MeshOptNative.SimplifyVertexLock) != 0) lockedCount++;
                    if ((working.BaseVertexLocks[i] & MeshOptNative.SimplifyVertexProtect) != 0) protectedCount++;
                }
                debugLog.Add($"Source mesh: vertices={sourceMesh.Vertices.Length} indices={sourceMesh.Indices.Length} triangles={sourceMesh.Indices.Length / 3}");
                debugLog.Add($"Base vertex locks: hardLocked={lockedCount} uvProtected={protectedCount} (of {working.BaseVertexLocks.Length})");
            }

            List<WorkingCluster> workingClusters = Clusterize(sourceMesh.Indices, working.SourcePositionsVec, null, out string baseClusterDebug);
            if (workingClusters.Count == 0)
            {
                sourceMesh.OdoBuildStatus = "no_base_clusters";
                return null;
            }
            debugLog?.Add($"Base clusterize: {baseClusterDebug}");

            var assetGroups = new List<OdoGroup>();
            var assetClusters = new List<OdoCluster>();
            var assetVertices = new List<OdoClusterVertex>();
            var assetIndices = new List<uint>();
            var emittedGroupPositions = new List<Dictionary<uint, Vector3>>();
            var pending = new List<int>(workingClusters.Count);

            for (int i = 0; i < workingClusters.Count; i++)
                pending.Add(i);

            int depth = 0;
            while (pending.Count > 1)
            {
                List<List<int>> groups = PartitionPending(working, workingClusters, pending);
                debugLog?.Add($"--- depth={depth}: {pending.Count} pending clusters -> {groups.Count} partition groups ---");
                pending.Clear();
                ApplyBoundaryLocks(working.PositionRemap, working.BaseVertexLocks, working.LockScratch, workingClusters, groups);

                for (int groupIdx = 0; groupIdx < groups.Count; groupIdx++)
                {
                    List<int> group = groups[groupIdx];
                    if (group.Count == 0)
                        continue;

                    uint[] mergedIndices = MergeAbsoluteIndices(workingClusters, group);
                    if (mergedIndices.Length < 3)
                        continue;

                    ClusterBounds mergedBounds = MergeBounds(workingClusters, group);
                    Dictionary<uint, Vector3> groupPositions = BuildGroupPositionMap(workingClusters, group);
                    SimplifyResult simplified = SimplifyGroup(working, mergedIndices, groupPositions);
                    int refinedGroupIndex;
                    int mergedTriCountForLog = mergedIndices.Length / 3;
                    bool ratioFailed = simplified.Success && simplified.Indices.Length > mergedIndices.Length * SimplifyThreshold;

                    if (!simplified.Success || ratioFailed)
                    {
                        debugLog?.Add(
                            $"depth={depth} group={groupIdx} FAIL srcClusters={group.Count} inputTris={mergedTriCountForLog} " +
                            $"targetTris={simplified.TargetIndexCount / 3} resultTris={(simplified.Success ? simplified.Indices.Length / 3 : 0)} " +
                            $"reason={(simplified.Success ? "ratio_exceeded" : "simplify_rejected")} error={simplified.Error} " +
                            $"verts={simplified.InputVertexCount} locked={simplified.LockedVertexCount} uvProtected={simplified.ProtectedVertexCount} " +
                            $"=> passthrough_to_next_depth");

                        mergedBounds.Error = float.MaxValue;
                        refinedGroupIndex = OutputGroup(
                            depth,
                            mergedBounds,
                            group,
                            working.SourcePositionsVec,
                            sourceMesh.Vertices,
                            workingClusters,
                            assetGroups,
                            assetClusters,
                            assetVertices,
                            assetIndices,
                            emittedGroupPositions);

                        // Simplification can fail on locked boundaries (common on dense planes). Without
                        // continuing the hierarchy, those triangles only exist at this depth and never
                        // get a coarse maxDepth root — producing constant holes when ODO selects roots.
                        if (group.Count > 1)
                        {
                            WorkingCluster passthrough = BuildSingleCluster(mergedIndices, working.SourcePositionsVec, null);
                            passthrough.RefinedGroupIndex = refinedGroupIndex;
                            passthrough.Bounds.Error = mergedBounds.Error;
                            workingClusters.Add(passthrough);
                            pending.Add(workingClusters.Count - 1);
                        }

                        continue;
                    }

                    debugLog?.Add(
                        $"depth={depth} group={groupIdx} OK srcClusters={group.Count} inputTris={mergedTriCountForLog} " +
                        $"targetTris={simplified.TargetIndexCount / 3} resultTris={simplified.Indices.Length / 3} error={simplified.Error} " +
                        $"verts={simplified.InputVertexCount} locked={simplified.LockedVertexCount} uvProtected={simplified.ProtectedVertexCount}");

                    mergedBounds.Error = MathF.Max(mergedBounds.Error * SimplifyErrorMergePrevious, simplified.Error) +
                                         simplified.Error * SimplifyErrorMergeAdditive;

                    refinedGroupIndex = OutputGroup(
                        depth,
                        mergedBounds,
                        group,
                        working.SourcePositionsVec,
                        sourceMesh.Vertices,
                        workingClusters,
                        assetGroups,
                        assetClusters,
                        assetVertices,
                        assetIndices,
                        emittedGroupPositions);

                    List<WorkingCluster> split = Clusterize(simplified.Indices, working.SourcePositionsVec, simplified.UpdatedPositions);
                    for (int i = 0; i < split.Count; i++)
                    {
                        WorkingCluster cluster = split[i];
                        cluster.RefinedGroupIndex = refinedGroupIndex;
                        cluster.Bounds.Error = mergedBounds.Error;
                        workingClusters.Add(cluster);
                        pending.Add(workingClusters.Count - 1);
                    }
                }

                depth++;
            }

            if (pending.Count == 1)
            {
                ClusterBounds terminal = workingClusters[pending[0]].Bounds;
                terminal.Error = float.MaxValue;
                OutputGroup(
                    depth,
                    terminal,
                    pending,
                    working.SourcePositionsVec,
                    sourceMesh.Vertices,
                    workingClusters,
                    assetGroups,
                    assetClusters,
                    assetVertices,
                    assetIndices,
                    emittedGroupPositions);
            }

            int maxDepth = -1;
            for (int i = 0; i < assetGroups.Count; i++)
                maxDepth = Math.Max(maxDepth, assetGroups[i].Depth);

            var rootGroupIndices = new List<int>();
            for (int i = 0; i < assetGroups.Count; i++)
            {
                if (assetGroups[i].Depth == maxDepth)
                    rootGroupIndices.Add(i);
            }

            sourceMesh.OdoBuildStatus = $"built:{baseClusterDebug},groups={assetGroups.Count},clusters={assetClusters.Count}";

            if (debugLog != null)
            {
                int rootTriCount = 0;
                for (int i = 0; i < rootGroupIndices.Count; i++)
                {
                    OdoGroup rg = assetGroups[rootGroupIndices[i]];
                    for (int c = 0; c < rg.ClusterCount; c++)
                        rootTriCount += assetClusters[rg.ClusterStart + c].IndexCount / 3;
                }
                debugLog.Add(
                    $"=== RESULT: maxDepth={maxDepth} groups={assetGroups.Count} clusters={assetClusters.Count} " +
                    $"rootGroups={rootGroupIndices.Count} rootTriangles={rootTriCount} (coarsest triangle count ODO can ever draw) ===");
                if (rootTriCount >= sourceMesh.Indices.Length / 3)
                    debugLog.Add("WARNING: coarsest root triangle count equals/exceeds the source mesh — the hierarchy never actually reduces detail.");
            }

            return new OdoAsset
            {
                MaxDepth = Math.Max(maxDepth, 0),
                RootGroupIndices = rootGroupIndices.ToArray(),
                Groups = assetGroups.ToArray(),
                Clusters = assetClusters.ToArray(),
                Vertices = assetVertices.ToArray(),
                Indices = assetIndices.ToArray()
            };
        }

        private static WorkingMeshData BuildWorkingMeshData(Mesh sourceMesh, List<string>? debugLog = null)
        {
            Vertex[] vertices = sourceMesh.Vertices;
            int vertexCount = vertices.Length;
            var positions = new float[vertexCount * 3];
            var positionsVec = new Vector3[vertexCount];
            var attributes = new float[vertexCount * AttributeCount];

            Vector3 boundsMin = new Vector3(float.MaxValue);
            Vector3 boundsMax = new Vector3(float.MinValue);

            for (int i = 0; i < vertexCount; i++)
            {
                Vertex vertex = vertices[i];
                positions[i * 3 + 0] = vertex.Position.X;
                positions[i * 3 + 1] = vertex.Position.Y;
                positions[i * 3 + 2] = vertex.Position.Z;
                positionsVec[i] = vertex.Position;
                boundsMin = Vector3.ComponentMin(boundsMin, vertex.Position);
                boundsMax = Vector3.ComponentMax(boundsMax, vertex.Position);

                Vector3 normal = UnpackNormal(vertex.PackedNormal);
                Vector3 tangent = UnpackNormal(vertex.PackedTangent);
                int attrOffset = i * AttributeCount;
                attributes[attrOffset + 0] = normal.X;
                attributes[attrOffset + 1] = normal.Y;
                attributes[attrOffset + 2] = normal.Z;
                attributes[attrOffset + 3] = vertex.UV.X;
                attributes[attrOffset + 4] = vertex.UV.Y;
                attributes[attrOffset + 5] = tangent.X;
                attributes[attrOffset + 6] = tangent.Y;
                attributes[attrOffset + 7] = tangent.Z;
            }

            // meshopt_generatePositionRemap (and meshopt_simplifyWithAttributes' own internal
            // position remap) weld vertices using an exact bit-for-bit memcmp of their position
            // floats — there is no tolerance anywhere in this path. Many exporters (FBX
            // triangulation, per-face vertex duplication for flat/faceted shading, etc.) emit
            // vertices that are meant to be coincident but differ by a few ULPs, so an exact-match
            // remap sees zero shared vertices and every triangle looks like an isolated island
            // with no shared edges to collapse — simplification then can only do trivial,
            // near-zero reduction no matter how far the camera is.
            //
            // To fix this we quantize a scratch copy of the positions to a small tolerance
            // relative to the mesh bounds, use that to compute a weld remap, and then SNAP every
            // vertex's real position to its canonical (weld-group representative) quantized value.
            // This makes genuinely-coincident vertices bit-identical everywhere downstream
            // (clusterization, group merging, and the local position buffers handed to
            // meshopt_simplifyWithAttributes), so meshopt's own internal exact-match remap
            // reproduces the same welding we already computed. The snap only moves vertices by at
            // most weldEpsilon (tiny relative to mesh size), so intentional gaps/cracks far larger
            // than that tolerance are left completely untouched.
            Vector3 extent = Vector3.ComponentMax(boundsMax - boundsMin, new Vector3(0f));
            float maxExtent = Math.Max(extent.X, Math.Max(extent.Y, extent.Z));
            float weldEpsilon = Math.Max(maxExtent * 1e-5f, 1e-6f);

            var quantizedPositions = new float[vertexCount * 3];
            for (int i = 0; i < positions.Length; i++)
                quantizedPositions[i] = (float)Math.Round(positions[i] / weldEpsilon) * weldEpsilon;

            var remap = new uint[vertexCount];
            MeshOptNative.LF_MeshOpt_GeneratePositionRemap(remap, quantizedPositions, (uint)vertexCount, 12);

            for (int i = 0; i < vertexCount; i++)
            {
                int canonical = (int)remap[i];
                positions[i * 3 + 0] = quantizedPositions[canonical * 3 + 0];
                positions[i * 3 + 1] = quantizedPositions[canonical * 3 + 1];
                positions[i * 3 + 2] = quantizedPositions[canonical * 3 + 2];
                positionsVec[i] = new Vector3(positions[i * 3 + 0], positions[i * 3 + 1], positions[i * 3 + 2]);
            }

            if (debugLog != null)
            {
                int uniqueWelded = 0;
                for (int i = 0; i < remap.Length; i++)
                {
                    if (remap[i] == i) uniqueWelded++;
                }
                debugLog.Add($"Position weld: epsilon={weldEpsilon:G6} uniqueWeldedVertices={uniqueWelded} (of {vertexCount})");
            }

            byte[] baseLocks = BuildBaseVertexLocks(attributes, remap);
            // No explicit hard lock on open/silhouette boundary vertices: meshopt's simplifier
            // already classifies genuinely unpaired edges as border per submesh and applies a
            // strong soft quadric penalty to discourage moving them (see classifyVertices'
            // `!hasEdge(...)` protect check), without an absolute veto. An explicit
            // SimplifyVertexLock here is immune to SimplifyPermissive and, on meshes built from
            // many small disconnected shards/fragments (e.g. a "cracked ground" look), locks a
            // huge fraction of all vertices — freezing simplification entirely regardless of
            // camera distance.

            return new WorkingMeshData
            {
                SourcePositions = positions,
                SourcePositionsVec = positionsVec,
                SourceAttributes = attributes,
                PositionRemap = remap,
                BaseVertexLocks = baseLocks,
                LockScratch = new byte[vertexCount]
            };
        }

        // Only UV is checked for hard attribute-seam protection. Normal/tangent are intentionally
        // excluded:
        // 1) They are decoded from a 10-bit packed format, so two "identical" directions re-encoded
        //    independently differ by quantization noise even with no real shading seam.
        // 2) Many stylized/faceted meshes (flat/hard-shaded look, e.g. a "cracked ground" material)
        //    legitimately give every triangle its own normal, so nearly every position-duplicate
        //    vertex would "genuinely" differ in normal even though there is no topological seam to
        //    preserve. Hard-locking on that basis defeats simplification almost entirely.
        // The simplifier's attribute quadric still weighs normal/tangent similarity as a soft cost
        // (see AttributeWeights), so shading fidelity is preserved without a hard collapse veto.
        // UV islands, by contrast, must stay hard-locked or texturing breaks across LODs.
        private const float UvProtectThreshold = 1e-4f;
        private const int UvAttributeOffset = 3;
        private const int UvAttributeCount = 2;

        private static byte[] BuildBaseVertexLocks(float[] sourceAttributes, uint[] positionRemap)
        {
            var locks = new byte[positionRemap.Length];
            for (int i = 0; i < positionRemap.Length; i++)
            {
                int canonical = (int)positionRemap[i];
                if (canonical == i)
                    continue;

                int aOffset = i * AttributeCount + UvAttributeOffset;
                int bOffset = canonical * AttributeCount + UvAttributeOffset;
                for (int j = 0; j < UvAttributeCount; j++)
                {
                    if (MathF.Abs(sourceAttributes[aOffset + j] - sourceAttributes[bOffset + j]) > UvProtectThreshold)
                    {
                        locks[i] |= MeshOptNative.SimplifyVertexProtect;
                        break;
                    }
                }
            }

            return locks;
        }

        private static List<List<int>> PartitionPending(WorkingMeshData working, List<WorkingCluster> clusters, List<int> pending)
        {
            var validPending = new List<int>(pending.Count);
            for (int i = 0; i < pending.Count; i++)
            {
                WorkingCluster cluster = clusters[pending[i]];
                if (cluster.AbsoluteIndices != null && cluster.AbsoluteIndices.Length >= 3)
                    validPending.Add(pending[i]);
            }

            if (validPending.Count <= 1)
                return validPending.Count == 0 ? new List<List<int>>() : new List<List<int>> { validPending };

            if (validPending.Count <= TargetPartitionSize)
                return new List<List<int>> { validPending };

            int totalIndexCount = 0;
            for (int i = 0; i < validPending.Count; i++)
                totalIndexCount += clusters[validPending[i]].AbsoluteIndices.Length;

            var clusterIndices = new uint[totalIndexCount];
            var clusterIndexCounts = new uint[validPending.Count];
            int write = 0;
            for (int i = 0; i < validPending.Count; i++)
            {
                WorkingCluster cluster = clusters[validPending[i]];
                clusterIndexCounts[i] = (uint)cluster.AbsoluteIndices.Length;
                for (int j = 0; j < cluster.AbsoluteIndices.Length; j++)
                    clusterIndices[write++] = working.PositionRemap[(int)cluster.AbsoluteIndices[j]];
            }

            var partitionIds = new uint[validPending.Count];
            uint partitionCount = MeshOptNative.LF_MeshOpt_PartitionClusters(
                partitionIds,
                clusterIndices,
                (uint)clusterIndices.Length,
                clusterIndexCounts,
                (uint)validPending.Count,
                working.SourcePositions,
                (uint)working.SourcePositionsVec.Length,
                12,
                TargetPartitionSize);

            if (partitionCount == 0)
                return new List<List<int>> { validPending };

            var partitions = new List<List<int>>((int)partitionCount);
            for (int i = 0; i < partitionCount; i++)
                partitions.Add(new List<int>(TargetPartitionSize + (TargetPartitionSize / 3)));

            for (int i = 0; i < validPending.Count; i++)
                partitions[(int)partitionIds[i]].Add(validPending[i]);

            return partitions;
        }

        private static void ApplyBoundaryLocks(
            uint[] positionRemap,
            byte[] baseLocks,
            byte[] scratchLocks,
            List<WorkingCluster> clusters,
            List<List<int>> groups)
        {
            _ = positionRemap;
            _ = clusters;
            _ = groups;

            // Only the cook-time UV-seam protect bit survives here (see BuildBaseVertexLocks).
            // No partition-wide or open-silhouette locking is added — both were found to lock a
            // large fraction of the mesh on dense/fragmented content and prevent simplification.
            Array.Copy(baseLocks, scratchLocks, baseLocks.Length);
        }

        private static uint[] MergeAbsoluteIndices(List<WorkingCluster> clusters, List<int> group)
        {
            int total = 0;
            for (int i = 0; i < group.Count; i++)
                total += clusters[group[i]].AbsoluteIndices.Length;

            var merged = new uint[total];
            int offset = 0;
            for (int i = 0; i < group.Count; i++)
            {
                uint[] indices = clusters[group[i]].AbsoluteIndices;
                Array.Copy(indices, 0, merged, offset, indices.Length);
                offset += indices.Length;
            }

            return merged;
        }

        private static Dictionary<uint, Vector3> BuildGroupPositionMap(List<WorkingCluster> clusters, List<int> group)
        {
            var positions = new Dictionary<uint, Vector3>();
            for (int i = 0; i < group.Count; i++)
            {
                WorkingCluster cluster = clusters[group[i]];
                for (int j = 0; j < cluster.UniqueVertexIds.Length; j++)
                {
                    uint sourceIndex = cluster.UniqueVertexIds[j];
                    if (!positions.ContainsKey(sourceIndex))
                        positions.Add(sourceIndex, cluster.UniquePositions[j]);
                }
            }

            return positions;
        }

        private static SimplifyResult SimplifyGroup(WorkingMeshData working, uint[] mergedIndices, Dictionary<uint, Vector3> groupPositions)
        {
            var localToSource = new List<uint>();
            var sourceToLocal = new Dictionary<uint, uint>();
            var localIndices = new uint[mergedIndices.Length];

            for (int i = 0; i < mergedIndices.Length; i++)
            {
                uint sourceIndex = mergedIndices[i];
                if (!sourceToLocal.TryGetValue(sourceIndex, out uint localIndex))
                {
                    localIndex = (uint)localToSource.Count;
                    sourceToLocal.Add(sourceIndex, localIndex);
                    localToSource.Add(sourceIndex);
                }

                localIndices[i] = localIndex;
            }

            var localPositions = new float[localToSource.Count * 3];
            var localAttributes = new float[localToSource.Count * AttributeCount];
            var localLocks = new byte[localToSource.Count];

            for (int i = 0; i < localToSource.Count; i++)
            {
                uint sourceIndex = localToSource[i];
                Vector3 position = groupPositions[sourceIndex];
                localPositions[i * 3 + 0] = position.X;
                localPositions[i * 3 + 1] = position.Y;
                localPositions[i * 3 + 2] = position.Z;
                Array.Copy(working.SourceAttributes, (int)sourceIndex * AttributeCount, localAttributes, i * AttributeCount, AttributeCount);
                localLocks[i] = working.LockScratch[(int)sourceIndex];
            }

            // Build a position-deduplicated index buffer so the simplifier sees proper shared
            // vertex topology.  The classifyVertices pass inside meshopt_simplifyWithUpdate uses
            // the adjacency built from the raw index buffer (no position remap applied).  With
            // per-face vertices every local vertex appears in exactly one triangle, every edge is
            // "open", and every vertex is classified Kind_Border.  Kind_Border→Kind_Border
            // collapses are only allowed along the loop[] sequence — which here is just the
            // triangle's own three edges — so at most a handful of degenerate collapses are
            // possible per triangle before InternalSolve moves one position-duplicate's coords,
            // invalidating the one-time-built position remap for all remaining duplicates and
            // making further simplification impossible.
            //
            // Giving meshopt one vertex per unique snapped position fixes all three problems:
            //   (a) adjacent triangles share actual vertex indices → Kind_Manifold for interiors
            //   (b) SimplifyLockBorder locks the outer group boundary (Kind_Border → Kind_Locked)
            //       so simplified clusters stay crack-free with their neighbours
            //   (c) InternalSolve can safely update positions with no stale duplicates
            var posKeyToDedup = new Dictionary<(int, int, int), uint>();
            var dedupToRepLocal = new List<int>(); // dedup index → representative local vertex

            var dedupLocalIndices = new uint[localIndices.Length];
            for (int i = 0; i < localIndices.Length; i++)
            {
                int li = (int)localIndices[i];
                var key = (
                    BitConverter.SingleToInt32Bits(localPositions[li * 3 + 0]),
                    BitConverter.SingleToInt32Bits(localPositions[li * 3 + 1]),
                    BitConverter.SingleToInt32Bits(localPositions[li * 3 + 2]));
                if (!posKeyToDedup.TryGetValue(key, out uint di))
                {
                    di = (uint)dedupToRepLocal.Count;
                    posKeyToDedup.Add(key, di);
                    dedupToRepLocal.Add(li);
                }
                dedupLocalIndices[i] = di;
            }

            int dedupVertCount = dedupToRepLocal.Count;
            var dedupPositions = new float[dedupVertCount * 3];
            var dedupLocks = new byte[dedupVertCount];

            for (int di = 0; di < dedupVertCount; di++)
            {
                int li = dedupToRepLocal[di];
                dedupPositions[di * 3 + 0] = localPositions[li * 3 + 0];
                dedupPositions[di * 3 + 1] = localPositions[li * 3 + 1];
                dedupPositions[di * 3 + 2] = localPositions[li * 3 + 2];
            }
            // A deduplicated position is locked/protected if ANY local vertex at that position
            // carries the flag, so aggregate with bitwise OR across all wedges.
            for (int li = 0; li < localToSource.Count; li++)
            {
                var key = (
                    BitConverter.SingleToInt32Bits(localPositions[li * 3 + 0]),
                    BitConverter.SingleToInt32Bits(localPositions[li * 3 + 1]),
                    BitConverter.SingleToInt32Bits(localPositions[li * 3 + 2]));
                uint di = posKeyToDedup[key];
                dedupLocks[di] |= localLocks[li];
            }

            int lockedVertexCount = 0;
            int protectedVertexCount = 0;
            for (int i = 0; i < dedupLocks.Length; i++)
            {
                if ((dedupLocks[i] & MeshOptNative.SimplifyVertexLock) != 0)
                    lockedVertexCount++;
                if ((dedupLocks[i] & MeshOptNative.SimplifyVertexProtect) != 0)
                    protectedVertexCount++;
            }

            int mergedTriangles = mergedIndices.Length / 3;
            int targetIndexCount = Math.Max(3, (int)(mergedTriangles * SimplifyRatio) * 3);
            float error = 0.0f;

            // Simplify on the deduplicated mesh (one vertex per unique snapped position).
            // SimplifyLockBorder: outer group boundary (Kind_Border) → Kind_Locked, preserving
            //   the crack-free seam with adjacent groups.
            // No attributes are passed; all attribute weights are zero so simplification is
            //   purely geometric.
            // Deliberately no meshopt_simplifySloppy fallback here: sloppy simplification
            //   re-triangulates via a spatial grid and does not respect borders, producing
            //   visible, constant holes baked into the LOD hierarchy.
            uint simplifiedCount = MeshOptNative.LF_MeshOpt_SimplifyWithUpdate(
                dedupLocalIndices,
                (uint)dedupLocalIndices.Length,
                dedupPositions,
                (uint)dedupVertCount,
                12,
                null,    // no attributes
                0,
                null,    // no attribute weights
                0,
                dedupLocks,
                (uint)targetIndexCount,
                float.MaxValue,
                MeshOptNative.SimplifyErrorAbsolute | MeshOptNative.SimplifyPermissive | MeshOptNative.SimplifyLockBorder,
                ref error);

            int simplifiedCountInt = (int)simplifiedCount;

            if (simplifiedCountInt < 3)
            {
                return new SimplifyResult
                {
                    Success = false,
                    Indices = Array.Empty<uint>(),
                    UpdatedPositions = new Dictionary<uint, Vector3>(),
                    Error = error,
                    InputVertexCount = dedupVertCount,
                    LockedVertexCount = lockedVertexCount,
                    ProtectedVertexCount = protectedVertexCount,
                    TargetIndexCount = targetIndexCount
                };
            }

            // Map simplified dedup indices back to source indices and capture updated positions.
            // InternalSolve has written the optimal QEM positions into dedupPositions; record
            // them as positionOverrides so the next-level clusterizer uses them.
            var updatedPositions = new Dictionary<uint, Vector3>();
            var simplifiedAbsoluteIndices = new uint[simplifiedCountInt];
            for (int i = 0; i < simplifiedCountInt; i++)
            {
                int di = (int)dedupLocalIndices[i];
                int repLocalIdx = dedupToRepLocal[di];
                uint sourceIndex = localToSource[repLocalIdx];
                simplifiedAbsoluteIndices[i] = sourceIndex;
                if (!updatedPositions.ContainsKey(sourceIndex))
                {
                    updatedPositions.Add(sourceIndex, new Vector3(
                        dedupPositions[di * 3 + 0],
                        dedupPositions[di * 3 + 1],
                        dedupPositions[di * 3 + 2]));
                }
            }

            return new SimplifyResult
            {
                Success = true,
                Indices = simplifiedAbsoluteIndices,
                UpdatedPositions = updatedPositions,
                Error = error,
                InputVertexCount = dedupVertCount,
                LockedVertexCount = lockedVertexCount,
                ProtectedVertexCount = protectedVertexCount,
                TargetIndexCount = targetIndexCount
            };
        }

        private static List<WorkingCluster> Clusterize(uint[] absoluteIndices, Vector3[] sourcePositions, Dictionary<uint, Vector3>? positionOverrides)
        {
            return Clusterize(absoluteIndices, sourcePositions, positionOverrides, out _);
        }

        private static List<WorkingCluster> Clusterize(uint[] absoluteIndices, Vector3[] sourcePositions, Dictionary<uint, Vector3>? positionOverrides, out string debugLabel)
        {
            if (absoluteIndices.Length < 3)
            {
                debugLabel = "tri=0";
                return new List<WorkingCluster>();
            }

            var sourceToDense = new Dictionary<uint, uint>();
            var denseToSource = new List<uint>();
            var densePositions = new List<Vector3>();
            var denseIndices = new uint[absoluteIndices.Length];

            for (int i = 0; i < absoluteIndices.Length; i++)
            {
                uint sourceIndex = absoluteIndices[i];
                if (!sourceToDense.TryGetValue(sourceIndex, out uint denseIndex))
                {
                    denseIndex = (uint)denseToSource.Count;
                    sourceToDense.Add(sourceIndex, denseIndex);
                    denseToSource.Add(sourceIndex);
                    densePositions.Add(GetPosition(sourcePositions, positionOverrides, sourceIndex));
                }

                denseIndices[i] = denseIndex;
            }

            float[] densePositionFloats = ToFloatArray(densePositions);
            uint bound = MeshOptNative.LF_MeshOpt_BuildMeshletsBound((uint)denseIndices.Length, MaxClusterVertices, MinClusterTriangles);
            uint meshletArraySize = Math.Max(bound, 1u);
            uint vertexArraySize = Math.Max((uint)denseIndices.Length, 1u);
            uint triangleArraySize = Math.Max((uint)denseIndices.Length, 1u);

            var meshlets = new MeshOptNative.Meshlet[meshletArraySize];
            var meshletVertices = new uint[vertexArraySize];
            var meshletTriangles = new byte[triangleArraySize];
            uint flexCount = MeshOptNative.LF_MeshOpt_BuildMeshletsFlex(
                meshlets,
                meshletVertices,
                meshletTriangles,
                denseIndices,
                (uint)denseIndices.Length,
                densePositionFloats,
                (uint)denseToSource.Count,
                12,
                MaxClusterVertices,
                MinClusterTriangles,
                MaxClusterTriangles,
                0.0f,
                2.0f);
            uint meshletCount = flexCount;
            uint spatialCount = 0;
            string selectedMode = "flex";

            if (meshletCount <= 1 && absoluteIndices.Length > MaxClusterTriangles * 3)
            {
                var spatialMeshlets = new MeshOptNative.Meshlet[meshletArraySize];
                var spatialVertices = new uint[vertexArraySize];
                var spatialTriangles = new byte[triangleArraySize];
                spatialCount = MeshOptNative.LF_MeshOpt_BuildMeshletsSpatial(
                    spatialMeshlets,
                    spatialVertices,
                    spatialTriangles,
                    denseIndices,
                    (uint)denseIndices.Length,
                    densePositionFloats,
                    (uint)denseToSource.Count,
                    12,
                    MaxClusterVertices,
                    MinClusterTriangles,
                    MaxClusterTriangles,
                    0.5f);

                if (spatialCount > meshletCount)
                {
                    meshletCount = spatialCount;
                    meshlets = spatialMeshlets;
                    meshletVertices = spatialVertices;
                    meshletTriangles = spatialTriangles;
                    selectedMode = "spatial";
                }
            }

            if (meshletCount == 0)
            {
                debugLabel = $"tri={absoluteIndices.Length / 3},flex=0,spatial={spatialCount},emit=single,mode={selectedMode}";
                return new List<WorkingCluster> { BuildSingleCluster(absoluteIndices, sourcePositions, positionOverrides) };
            }

            var result = new List<WorkingCluster>((int)meshletCount);
            for (int meshletIndex = 0; meshletIndex < meshletCount; meshletIndex++)
            {
                MeshOptNative.Meshlet meshlet = meshlets[meshletIndex];
                int vertexCount = (int)meshlet.VertexCount;
                int indexCount = (int)meshlet.TriangleCount * 3;
                if (vertexCount <= 0 || indexCount < 3)
                    continue;

                var uniqueVertexIds = new uint[vertexCount];
                var uniquePositions = new Vector3[vertexCount];

                for (int i = 0; i < vertexCount; i++)
                {
                    uint denseVertexIndex = meshletVertices[(int)meshlet.VertexOffset + i];
                    uint sourceIndex = denseToSource[(int)denseVertexIndex];
                    uniqueVertexIds[i] = sourceIndex;
                    uniquePositions[i] = densePositions[(int)denseVertexIndex];
                }

                var localIndices = new uint[indexCount];
                var absoluteClusterIndices = new uint[indexCount];
                for (int i = 0; i < indexCount; i++)
                {
                    uint localIndex = meshletTriangles[(int)meshlet.TriangleOffset + i];
                    localIndices[i] = localIndex;
                    absoluteClusterIndices[i] = uniqueVertexIds[(int)localIndex];
                }

                result.Add(new WorkingCluster
                {
                    UniqueVertexIds = uniqueVertexIds,
                    UniquePositions = uniquePositions,
                    LocalIndices = localIndices,
                    AbsoluteIndices = absoluteClusterIndices,
                    Bounds = ComputeBounds(uniquePositions),
                    RefinedGroupIndex = -1
                });
            }

            if (result.Count == 0)
            {
                debugLabel = $"tri={absoluteIndices.Length / 3},flex={flexCount},spatial={spatialCount},emit=single(empty),mode={selectedMode}";
                return new List<WorkingCluster> { BuildSingleCluster(absoluteIndices, sourcePositions, positionOverrides) };
            }

            debugLabel = $"tri={absoluteIndices.Length / 3},flex={flexCount},spatial={spatialCount},emit={result.Count},mode={selectedMode}";

            return result;
        }

        private static WorkingCluster BuildSingleCluster(uint[] absoluteIndices, Vector3[] sourcePositions, Dictionary<uint, Vector3>? positionOverrides)
        {
            var sourceToLocal = new Dictionary<uint, uint>();
            var uniqueIds = new List<uint>();
            var uniquePositions = new List<Vector3>();
            var localIndices = new uint[absoluteIndices.Length];

            for (int i = 0; i < absoluteIndices.Length; i++)
            {
                uint sourceIndex = absoluteIndices[i];
                if (!sourceToLocal.TryGetValue(sourceIndex, out uint localIndex))
                {
                    localIndex = (uint)uniqueIds.Count;
                    sourceToLocal.Add(sourceIndex, localIndex);
                    uniqueIds.Add(sourceIndex);
                    uniquePositions.Add(GetPosition(sourcePositions, positionOverrides, sourceIndex));
                }

                localIndices[i] = localIndex;
            }

            Vector3[] positionsArray = uniquePositions.ToArray();
            return new WorkingCluster
            {
                UniqueVertexIds = uniqueIds.ToArray(),
                UniquePositions = positionsArray,
                LocalIndices = localIndices,
                AbsoluteIndices = (uint[])absoluteIndices.Clone(),
                Bounds = ComputeBounds(positionsArray),
                RefinedGroupIndex = -1
            };
        }

        private static ClusterBounds MergeBounds(List<WorkingCluster> clusters, List<int> group)
        {
            Vector3 min = new(float.MaxValue);
            Vector3 max = new(float.MinValue);
            float error = 0.0f;
            for (int i = 0; i < group.Count; i++)
            {
                ClusterBounds bounds = clusters[group[i]].Bounds;
                Vector3 extent = new(bounds.Radius);
                min = Vector3.ComponentMin(min, bounds.Center - extent);
                max = Vector3.ComponentMax(max, bounds.Center + extent);
                error = MathF.Max(error, bounds.Error);
            }

            Vector3 center = (min + max) * 0.5f;
            float radius = 0.0f;
            for (int i = 0; i < group.Count; i++)
            {
                ClusterBounds bounds = clusters[group[i]].Bounds;
                radius = MathF.Max(radius, (bounds.Center - center).Length + bounds.Radius);
            }

            return new ClusterBounds
            {
                Center = center,
                Radius = MathF.Max(radius, 1e-4f),
                Error = error
            };
        }

        private static ClusterBounds ComputeBounds(Vector3[] positions)
        {
            Vector3 min = new(float.MaxValue);
            Vector3 max = new(float.MinValue);
            for (int i = 0; i < positions.Length; i++)
            {
                min = Vector3.ComponentMin(min, positions[i]);
                max = Vector3.ComponentMax(max, positions[i]);
            }

            Vector3 center = (min + max) * 0.5f;
            float radius = 0.0f;
            for (int i = 0; i < positions.Length; i++)
                radius = MathF.Max(radius, (positions[i] - center).Length);

            if (radius < 1e-5f)
                radius = MathF.Max((max - min).Length * 0.5f, 1e-4f);

            return new ClusterBounds
            {
                Center = center,
                Radius = radius,
                Error = 0.0f
            };
        }

        private static int OutputGroup(
            int depth,
            ClusterBounds groupBounds,
            List<int> group,
            Vector3[] sourcePositions,
            Vertex[] sourceVertices,
            List<WorkingCluster> workingClusters,
            List<OdoGroup> assetGroups,
            List<OdoCluster> assetClusters,
            List<OdoClusterVertex> assetVertices,
            List<uint> assetIndices,
            List<Dictionary<uint, Vector3>> emittedGroupPositions)
        {
            int groupIndex = assetGroups.Count;
            int clusterStart = assetClusters.Count;
            var groupPositions = new Dictionary<uint, Vector3>();

            for (int i = 0; i < group.Count; i++)
            {
                WorkingCluster cluster = workingClusters[group[i]];
                int vertexStart = assetVertices.Count;
                int indexStart = assetIndices.Count;

                Dictionary<uint, Vector3>? refinedPositions = null;
                if (cluster.RefinedGroupIndex >= 0 && cluster.RefinedGroupIndex < emittedGroupPositions.Count)
                    refinedPositions = emittedGroupPositions[cluster.RefinedGroupIndex];

                for (int vertexIndex = 0; vertexIndex < cluster.UniqueVertexIds.Length; vertexIndex++)
                {
                    uint sourceIndex = cluster.UniqueVertexIds[vertexIndex];
                    Vector3 position = cluster.UniquePositions[vertexIndex];
                    Vertex sourceVertex = sourceVertices[(int)sourceIndex];
                    Vector3 morphTarget = position;
                    if (cluster.RefinedGroupIndex >= 0)
                    {
                        if (refinedPositions != null && refinedPositions.TryGetValue(sourceIndex, out Vector3 refinedPosition))
                            morphTarget = refinedPosition;
                        else
                            morphTarget = sourcePositions[(int)sourceIndex];
                    }

                    assetVertices.Add(new OdoClusterVertex
                    {
                        SourceVertexIndex = sourceIndex,
                        Position = position,
                        MorphTargetPosition = morphTarget,
                        PackedNormal = sourceVertex.PackedNormal,
                        UV = sourceVertex.UV,
                        PackedTangent = sourceVertex.PackedTangent,
                        PackedColor = sourceVertex.PackedColor,
                        LightmapUV = sourceVertex.BoneWeights.Xy
                    });

                    if (!groupPositions.ContainsKey(sourceIndex))
                        groupPositions.Add(sourceIndex, position);
                }

                assetIndices.AddRange(cluster.LocalIndices);
                assetClusters.Add(new OdoCluster
                {
                    GroupIndex = groupIndex,
                    RefinedGroupIndex = cluster.RefinedGroupIndex,
                    LocalFirstIndex = indexStart,
                    IndexCount = cluster.LocalIndices.Length,
                    VertexStart = vertexStart,
                    VertexCount = cluster.UniqueVertexIds.Length,
                    LocalCenter = cluster.Bounds.Center,
                    LocalRadius = cluster.Bounds.Radius
                });
            }

            assetGroups.Add(new OdoGroup
            {
                Depth = depth,
                ClusterStart = clusterStart,
                ClusterCount = assetClusters.Count - clusterStart,
                Error = groupBounds.Error
            });
            emittedGroupPositions.Add(groupPositions);
            return groupIndex;
        }

        private static Vector3 GetPosition(Vector3[] sourcePositions, Dictionary<uint, Vector3>? overrides, uint sourceIndex)
        {
            if (overrides != null && overrides.TryGetValue(sourceIndex, out Vector3 position))
                return position;
            return sourcePositions[(int)sourceIndex];
        }

        private static float[] ToFloatArray(List<Vector3> positions)
        {
            var result = new float[positions.Count * 3];
            for (int i = 0; i < positions.Count; i++)
            {
                result[i * 3 + 0] = positions[i].X;
                result[i * 3 + 1] = positions[i].Y;
                result[i * 3 + 2] = positions[i].Z;
            }

            return result;
        }

        private static Vector3 UnpackNormal(uint packed)
        {
            float x = ((packed & 1023) / 1023.0f) * 2f - 1f;
            float y = (((packed >> 10) & 1023) / 1023.0f) * 2f - 1f;
            float z = (((packed >> 20) & 1023) / 1023.0f) * 2f - 1f;
            return new Vector3(x, y, z).Normalized();
        }

        private sealed class WorkingMeshData
        {
            public float[] SourcePositions = Array.Empty<float>();
            public Vector3[] SourcePositionsVec = Array.Empty<Vector3>();
            public float[] SourceAttributes = Array.Empty<float>();
            public uint[] PositionRemap = Array.Empty<uint>();
            public byte[] BaseVertexLocks = Array.Empty<byte>();
            public byte[] LockScratch = Array.Empty<byte>();
        }

        private struct WorkingCluster
        {
            public uint[] UniqueVertexIds;
            public Vector3[] UniquePositions;
            public uint[] LocalIndices;
            public uint[] AbsoluteIndices;
            public ClusterBounds Bounds;
            public int RefinedGroupIndex;
        }

        private struct ClusterBounds
        {
            public Vector3 Center;
            public float Radius;
            public float Error;
        }

        private struct SimplifyResult
        {
            public bool Success;
            public uint[] Indices;
            public Dictionary<uint, Vector3> UpdatedPositions;
            public float Error;
            public int InputVertexCount;
            public int LockedVertexCount;
            public int ProtectedVertexCount;
            public int TargetIndexCount;
        }
    }
}
