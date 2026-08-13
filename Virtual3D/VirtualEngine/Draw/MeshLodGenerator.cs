using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    public sealed class MeshOptimizerUnavailableException : InvalidOperationException
    {
        public MeshOptimizerUnavailableException(string message) : base(message) { }
    }

    public static class MeshLodGenerator
    {
        public const int MinSourceTriangles = 128;
        public const int MinLodTriangles = 12;
        public const float TargetError = 0.01f;

        public static readonly float[] DefaultTargetRatios = { 0.5f, 0.25f, 0.1f };
        // Multiples of the mesh's largest world AABB half-extent beyond the mesh bounds.
        public static readonly float[] DefaultDistanceThresholds = { 0.25f, 1.0f, 3.0f, 8.0f };

        private static readonly float[] NormalAttributeWeights = { 1f, 1f, 1f };
        private static readonly bool LegacyLodGenerationEnabled = false;
        private static bool _warnedUnavailable;

        public static bool EnsureValidLodGroup(Mesh sourceMesh)
        {
            // Legacy mesh LOD is retired engine-wide. Keep this API as a safe no-op for
            // callers outside the importer, while ensuring stale data cannot survive.
            if (!LegacyLodGenerationEnabled)
            {
                sourceMesh.LodGroup = null;
                return false;
            }

            if (sourceMesh.IsSkeletal)
            {
                sourceMesh.LodGroup = null;
                return false;
            }

            if (sourceMesh.TriangleCount < MinSourceTriangles)
            {
                MeshLodDiagnostics.LogGeneration(
                    "SKIP",
                    sourceMesh,
                    $"triangle_count={sourceMesh.TriangleCount} below MinSourceTriangles={MinSourceTriangles}");
                return false;
            }

            if (sourceMesh.LodGroup != null && IsValidLodChain(sourceMesh.LodGroup))
            {
                MeshLodDiagnostics.LogGeneration("VALID", sourceMesh, $"existing chain accepted with {sourceMesh.LodGroup.LevelCount} levels");
                return false;
            }

            if (sourceMesh.LodGroup != null)
            {
                MeshLodDiagnostics.LogLodGroupInvalid(sourceMesh, sourceMesh.LodGroup, "triangle counts not strictly decreasing");
                Console.WriteLine($"[MeshLodGenerator] Mesh {sourceMesh.MeshId}: invalid LOD chain, rebuilding.");
                sourceMesh.LodGroup = null;
            }

            MeshLodDiagnostics.LogGeneration("REBUILD", sourceMesh, "starting TryBuildLodGroup");
            return TryBuildLodGroup(sourceMesh);
        }

        private static bool IsValidLodChain(MeshLodGroup group)
        {
            if (group.Levels.Length <= 1)
                return false;

            int prevTris = group.Levels[0].TriangleCount;
            for (int i = 1; i < group.Levels.Length; i++)
            {
                int tris = group.Levels[i].TriangleCount;
                if (tris >= prevTris)
                    return false;
                prevTris = tris;
            }

            return true;
        }

        public static bool TryBuildLodGroup(Mesh sourceMesh, float[]? targetRatios = null, float[]? distanceThresholds = null)
        {
            // Legacy mesh LOD is retired engine-wide.
            if (!LegacyLodGenerationEnabled)
            {
                sourceMesh.LodGroup = null;
                return false;
            }

            if (sourceMesh.IsSkeletal)
            {
                sourceMesh.LodGroup = null;
                return false;
            }

            if (sourceMesh.LodGroup != null)
            {
                MeshLodDiagnostics.LogGeneration("SKIP", sourceMesh, "LodGroup already assigned");
                return true;
            }

            if (sourceMesh.TriangleCount < MinSourceTriangles)
            {
                MeshLodDiagnostics.LogGeneration("FAIL", sourceMesh, "triangle count below minimum");
                return false;
            }

            RequireMeshOptimizerAvailable(sourceMesh);

            targetRatios ??= DefaultTargetRatios;
            distanceThresholds ??= DefaultDistanceThresholds;

            var levels = new List<Mesh> { sourceMesh };
            var srcVertices = sourceMesh.Vertices;
            var srcIndices = sourceMesh.Indices;

            MeshLodDiagnostics.LogGeneration(
                "START",
                sourceMesh,
                $"source_tris={sourceMesh.TriangleCount} source_verts={sourceMesh.VertexCount} target_ratios=[{string.Join(", ", targetRatios)}]");

            try
            {
                for (int lodIndex = 0; lodIndex < targetRatios.Length; lodIndex++)
                {
                    uint targetIndexCount = (uint)Math.Max(MinLodTriangles * 3,
                        (int)(srcIndices.Length * targetRatios[lodIndex]));
                    targetIndexCount = (targetIndexCount / 3) * 3;

                    if (targetIndexCount >= srcIndices.Length)
                    {
                        MeshLodDiagnostics.LogGeneration(
                            "PASS_STOP",
                            sourceMesh,
                            $"pass={lodIndex} target_indices={targetIndexCount} >= current_indices={srcIndices.Length}");
                        break;
                    }

                    if (!TrySimplifyMesh(sourceMesh.MeshId, lodIndex, targetRatios[lodIndex], srcVertices, srcIndices, targetIndexCount, out var newVertices, out var newIndices))
                    {
                        MeshLodDiagnostics.LogGeneration("PASS_FAIL", sourceMesh, $"pass={lodIndex} all simplify methods failed");
                        break;
                    }

                    if (newIndices.Length < MinLodTriangles * 3)
                    {
                        MeshLodDiagnostics.LogGeneration(
                            "PASS_STOP",
                            sourceMesh,
                            $"pass={lodIndex} produced {newIndices.Length / 3} tris below MinLodTriangles={MinLodTriangles}");
                        break;
                    }

                    var lodMesh = new Mesh(newVertices, newIndices);
                    lodMesh.EnsureBVH();
                    levels.Add(lodMesh);

                    MeshLodDiagnostics.LogGeneration(
                        "PASS_OK",
                        sourceMesh,
                        $"pass={lodIndex} created mesh_id={lodMesh.MeshId} tris={lodMesh.TriangleCount} verts={lodMesh.VertexCount}");

                    srcVertices = newVertices;
                    srcIndices = newIndices;
                }

                if (levels.Count <= 1)
                {
                    MeshLodDiagnostics.LogGeneration("FAIL", sourceMesh, "no usable LOD levels after simplify passes");
                    Console.WriteLine($"[MeshLodGenerator] Mesh {sourceMesh.MeshId}: simplification produced no usable LOD levels.");
                    return false;
                }

                Vector3 center = (sourceMesh.AABBMin + sourceMesh.AABBMax) * 0.5f;
                Vector3 halfExtents = (sourceMesh.AABBMax - sourceMesh.AABBMin) * 0.5f;
                float referenceExtent = Math.Max(halfExtents.X, Math.Max(halfExtents.Y, halfExtents.Z));
                if (referenceExtent < 1e-4f)
                    referenceExtent = 1f;

                int thresholdCount = Math.Min(distanceThresholds.Length, levels.Count - 1);
                var thresholds = new float[thresholdCount];
                Array.Copy(distanceThresholds, thresholds, thresholdCount);

                sourceMesh.LodGroup = MeshLodGroup.Create(
                    sourceMesh,
                    levels.ToArray(),
                    thresholds,
                    center,
                    referenceExtent);

                MeshLodDiagnostics.LogLodGroupBuilt(sourceMesh, sourceMesh.LodGroup);
                Console.WriteLine($"[MeshLodGenerator] Mesh {sourceMesh.MeshId}: {sourceMesh.TriangleCount} tris -> {levels.Count} LOD levels ({levels[^1].TriangleCount} tris coarsest)");
                return true;
            }
            catch (Exception ex)
            {
                MeshLodDiagnostics.LogGeneration("EXCEPTION", sourceMesh, ex.ToString());
                Console.WriteLine($"[MeshLodGenerator] Failed for mesh {sourceMesh.MeshId}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Builds a standalone simplification chain for systems that want progressive mesh levels
        /// without depending on the legacy MeshLodGroup runtime selector.
        /// Returns an array that always starts with <paramref name="sourceMesh"/> when successful.
        /// </summary>
        public static Mesh[]? BuildSimplifiedLevelMeshes(Mesh sourceMesh, float[]? targetRatios = null)
        {
            if (sourceMesh.IsSkeletal || sourceMesh.TriangleCount < MinSourceTriangles)
                return null;

            RequireMeshOptimizerAvailable(sourceMesh);
            targetRatios ??= DefaultTargetRatios;

            var levels = new List<Mesh> { sourceMesh };
            var srcVertices = sourceMesh.Vertices;
            var srcIndices = sourceMesh.Indices;

            for (int lodIndex = 0; lodIndex < targetRatios.Length; lodIndex++)
            {
                uint targetIndexCount = (uint)Math.Max(MinLodTriangles * 3,
                    (int)(srcIndices.Length * targetRatios[lodIndex]));
                targetIndexCount = (targetIndexCount / 3) * 3;

                if (targetIndexCount >= srcIndices.Length)
                    break;

                if (!TrySimplifyMesh(sourceMesh.MeshId, lodIndex, targetRatios[lodIndex], srcVertices, srcIndices, targetIndexCount, out var newVertices, out var newIndices))
                    break;

                if (newIndices.Length < MinLodTriangles * 3)
                    break;

                var lodMesh = new Mesh(newVertices, newIndices);
                lodMesh.EnsureBVH();
                levels.Add(lodMesh);

                srcVertices = newVertices;
                srcIndices = newIndices;
            }

            return levels.Count > 1 ? levels.ToArray() : null;
        }

        private static void RequireMeshOptimizerAvailable(Mesh sourceMesh)
        {
            if (MeshOptNative.IsAvailable)
                return;

            MeshLodDiagnostics.LogGeneration("FAIL", sourceMesh, "MeshOptNative unavailable — hard fail requested");
            if (!_warnedUnavailable)
            {
                Console.WriteLine("[MeshLodGenerator] LFCAccelerator meshoptimizer exports unavailable — hard failing because high-quality LOD/ODO generation requires meshoptimizer.");
                _warnedUnavailable = true;
            }

            throw new MeshOptimizerUnavailableException(
                $"Meshoptimizer is unavailable for mesh {sourceMesh.MeshId}. " +
                "Rebuild or restore LFCAccelerator.dll with the required meshoptimizer exports.");
        }

        private static bool TrySimplifyMesh(
            int sourceMeshId,
            int passIndex,
            float targetRatio,
            Vertex[] vertices,
            uint[] indices,
            uint targetIndexCount,
            out Vertex[] outVertices,
            out uint[] outIndices)
        {
            outVertices = Array.Empty<Vertex>();
            outIndices = Array.Empty<uint>();

            int vertexCount = vertices.Length;
            int indexCount = indices.Length;

            float[] positions = new float[vertexCount * 3];
            float[] normalAttributes = new float[vertexCount * 3];
            for (int i = 0; i < vertexCount; i++)
            {
                positions[i * 3 + 0] = vertices[i].Position.X;
                positions[i * 3 + 1] = vertices[i].Position.Y;
                positions[i * 3 + 2] = vertices[i].Position.Z;

                Vector3 normal = UnpackNormal(vertices[i].PackedNormal);
                normalAttributes[i * 3 + 0] = normal.X;
                normalAttributes[i * 3 + 1] = normal.Y;
                normalAttributes[i * 3 + 2] = normal.Z;
            }

            var simplified = new uint[indexCount];
            float resultError = 0f;
            uint simplifiedCount = 0;
            string method = "none";

            simplifiedCount = MeshOptNative.LF_MeshOpt_Simplify(
                simplified,
                indices,
                (uint)indexCount,
                positions,
                (uint)vertexCount,
                12,
                targetIndexCount,
                TargetError,
                MeshOptNative.SimplifyPrune,
                ref resultError);
            method = "Simplify";
            LogSimplifyAttempt(sourceMeshId, passIndex, targetRatio, targetIndexCount, indexCount, method, simplifiedCount, resultError);

            if (simplifiedCount >= indexCount)
            {
                simplifiedCount = MeshOptNative.LF_MeshOpt_SimplifyWithAttributes(
                    simplified,
                    indices,
                    (uint)indexCount,
                    positions,
                    (uint)vertexCount,
                    12,
                    normalAttributes,
                    12,
                    NormalAttributeWeights,
                    3,
                    targetIndexCount,
                    TargetError,
                    MeshOptNative.SimplifyPrune,
                    ref resultError);
                method = "SimplifyWithAttributes";
                LogSimplifyAttempt(sourceMeshId, passIndex, targetRatio, targetIndexCount, indexCount, method, simplifiedCount, resultError);
            }

            if (simplifiedCount >= indexCount)
            {
                simplifiedCount = MeshOptNative.LF_MeshOpt_SimplifySloppy(
                    simplified,
                    indices,
                    (uint)indexCount,
                    positions,
                    (uint)vertexCount,
                    12,
                    targetIndexCount,
                    TargetError,
                    ref resultError);
                method = "SimplifySloppy";
                LogSimplifyAttempt(sourceMeshId, passIndex, targetRatio, targetIndexCount, indexCount, method, simplifiedCount, resultError);
            }

            if (simplifiedCount < 3 || simplifiedCount % 3 != 0)
            {
                MeshLodDiagnostics.LogSimplifyStep(
                    sourceMeshId, passIndex, targetRatio, targetIndexCount, indexCount,
                    method, simplifiedCount, resultError, false, "invalid index count");
                return false;
            }

            if (simplifiedCount >= indexCount)
            {
                MeshLodDiagnostics.LogSimplifyStep(
                    sourceMeshId, passIndex, targetRatio, targetIndexCount, indexCount,
                    method, simplifiedCount, resultError, false, "no reduction achieved");
                return false;
            }

            if (!TryFinalizeSimplifiedMesh(vertices, simplified, simplifiedCount, out outVertices, out outIndices))
            {
                MeshLodDiagnostics.LogSimplifyStep(
                    sourceMeshId, passIndex, targetRatio, targetIndexCount, indexCount,
                    method, simplifiedCount, resultError, false, "vertex fetch finalize failed");
                return false;
            }

            MeshLodDiagnostics.LogSimplifyStep(
                sourceMeshId, passIndex, targetRatio, targetIndexCount, indexCount,
                method, simplifiedCount, resultError, true,
                $"final_tris={outIndices.Length / 3} final_verts={outVertices.Length}");
            return true;
        }

        private static void LogSimplifyAttempt(
            int sourceMeshId,
            int passIndex,
            float targetRatio,
            uint targetIndexCount,
            int indexCount,
            string method,
            uint simplifiedCount,
            float resultError)
        {
            bool reduced = simplifiedCount > 0 && simplifiedCount < indexCount;
            MeshLodDiagnostics.LogSimplifyStep(
                sourceMeshId,
                passIndex,
                targetRatio,
                targetIndexCount,
                indexCount,
                method,
                simplifiedCount,
                resultError,
                reduced);
        }

        private static bool TryFinalizeSimplifiedMesh(
            Vertex[] vertices,
            uint[] simplified,
            uint simplifiedCount,
            out Vertex[] outVertices,
            out uint[] outIndices)
        {
            outVertices = Array.Empty<Vertex>();
            outIndices = Array.Empty<uint>();

            int vertexCount = vertices.Length;

            var cacheOpt = new uint[simplifiedCount];
            MeshOptNative.LF_MeshOpt_OptimizeVertexCache(cacheOpt, simplified, simplifiedCount, (uint)vertexCount);

            var remap = new uint[vertexCount];
            uint uniqueVertexCount = MeshOptNative.LF_MeshOpt_OptimizeVertexFetchRemap(
                remap, cacheOpt, simplifiedCount, (uint)vertexCount);

            if (uniqueVertexCount == 0)
                return false;

            var remappedIndices = new uint[simplifiedCount];
            MeshOptNative.LF_MeshOpt_RemapIndexBuffer(remappedIndices, cacheOpt, simplifiedCount, remap);

            int vertexBytes = vertexCount * Vertex.SizeInBytes;
            var srcBytes = new byte[vertexBytes];
            MemoryMarshal.AsBytes(vertices.AsSpan()).CopyTo(srcBytes);

            int dstBytes = (int)uniqueVertexCount * Vertex.SizeInBytes;
            var dstBytesArr = new byte[dstBytes];
            MeshOptNative.LF_MeshOpt_RemapVertexBuffer(
                dstBytesArr,
                srcBytes,
                (uint)vertexCount,
                (uint)Vertex.SizeInBytes,
                remap);

            outVertices = MemoryMarshal.Cast<byte, Vertex>(dstBytesArr.AsSpan()).ToArray();
            outIndices = remappedIndices;
            return true;
        }

        private static Vector3 UnpackNormal(uint packed)
        {
            float x = ((packed & 1023) / 1023.0f) * 2f - 1f;
            float y = (((packed >> 10) & 1023) / 1023.0f) * 2f - 1f;
            float z = (((packed >> 20) & 1023) / 1023.0f) * 2f - 1f;
            return new Vector3(x, y, z).Normalized();
        }
    }
}
