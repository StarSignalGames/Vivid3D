using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Silk.NET.OpenCL;
using OpenTK.Mathematics;
using Virtual3D.Draw;
using Virtual3D.Core;

namespace Virtual3D.World
{
    public unsafe class GPURaycaster : IDisposable
    {
        private CL _cl;
        private nint _device;
        private nint _context;
        private nint _queue;
        private nint _program;
        private nint _kernel;
        private bool _isInitialized = false;

        private nint _instBuffer;
        private nint _resBuffer;
        private nint _diagBuffer;
        private GPUInstance[] _hostInstBuffer;
        private Dictionary<int, GraphNode> _nodeRegistry = new Dictionary<int, GraphNode>();
        private Dictionary<int, NodeComponent> _componentRegistry = new Dictionary<int, NodeComponent>();
        
        private int _maxInsts = 256;
        private int _instBufferCapacity;

        // Reused scratch — avoids per-raycast allocations.
        private readonly List<NodeComponent> _pickCandidates = new();
        private readonly List<Collidable> _gpuCollidables = new();
        private readonly List<Collidable> _cpuFallback = new();
        private readonly List<List<Collidable>> _meshBuckets = new();
        private readonly int[] _resultScratch = new int[2];
        private readonly int[] _diagScratch = new int[32];
        private bool _queueNeedsFinish;
        private int _nextInstanceId = 1;

        private class MeshBuffers
        {
            public Mesh Mesh;
            public nint VertexBuffer;
            public nint IndexBuffer;
            public nint BVHBuffer;
            public nint TriIndexBuffer;
            public int TriangleCount;
        }

        private Dictionary<int, MeshBuffers> _meshBuffers = new Dictionary<int, MeshBuffers>();

        [StructLayout(LayoutKind.Sequential, Pack = 16)]
        struct GPUInstance
        {
            public Matrix4 WorldMatrix;
            public Matrix4 InvWorldMatrix;
            public int NodeId;
            public int Padding1, Padding2, Padding3;
        }

        public GPURaycaster()
        {
            _cl = CL.GetApi();
            if (_cl == null) return;
            InitializeOpenCL();
        }

        private void InitializeOpenCL()
        {
            try
            {
                uint pCount = 0;
                _cl.GetPlatformIDs(0, (nint*)null, &pCount);
                if (pCount == 0) return;
                nint[] platforms = new nint[pCount];
                fixed (nint* pP = platforms) _cl.GetPlatformIDs(pCount, pP, (uint*)null);

                foreach (var p in platforms)
                {
                    uint dCount = 0;
                    _cl.GetDeviceIDs(p, DeviceType.Gpu, 0, (nint*)null, &dCount);
                    if (dCount > 0)
                    {
                        nint[] devices = new nint[dCount];
                        fixed (nint* pD = devices) _cl.GetDeviceIDs(p, DeviceType.Gpu, dCount, pD, (uint*)null);
                        _device = devices[0];
                        break;
                    }
                }

                if (_device == 0) return;

                int err;
                nint dev = _device;
                _context = _cl.CreateContext((nint*)null, 1, &dev, default(NotifyCallback), null, &err);
                _queue = _cl.CreateCommandQueueWithProperties(_context, _device, (QueueProperties*)null, &err);

                CompileKernel();
                CreateScratchBuffers();
                _isInitialized = true;
                Console.WriteLine("[GPURaycaster] Spatial-Aware Pipeline Initialized.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GPURaycaster] Init Error: {ex.Message}");
            }
        }

        private void CompileKernel()
        {
            string source = @"
#pragma OPENCL EXTENSION cl_khr_int64_base_atomics : enable

typedef struct { float4 min; float4 max; } BVHNode; 

bool ray_tri_intersect(float3 orig, float3 dir, float3 v0, float3 v1, float3 v2, float* outT) {
    float3 edge1 = v1 - v0; float3 edge2 = v2 - v0;
    float3 h = cross(dir, edge2); float a = dot(edge1, h);
    if (a > -0.000001f && a < 0.000001f) return false;
    float f = 1.0f / a; float3 s = orig - v0;
    float u = f * dot(s, h); if (u < 0.0f || u > 1.0f) return false;
    float3 q = cross(s, edge1); float v = f * dot(dir, q);
    if (v < 0.0f || u + v > 1.0f) return false;
    float t = f * dot(edge2, q);
    if (t > 0.000000000001f) { *outT = t; return true; }
    return false;
}

bool ray_aabb_intersect(float3 orig, float3 dir, float3 aabbMin, float3 aabbMax, float* outT) {
    float3 invDir = 1.0f / (dir + (float3)( (dir.x==0?1e-9f:0), (dir.y==0?1e-9f:0), (dir.z==0?1e-9f:0) ));
    float3 t1 = (aabbMin - orig) * invDir;
    float3 t2 = (aabbMax - orig) * invDir;
    float3 tMin = min(t1, t2);
    float3 tMax = max(t1, t2);
    float near = max(max(tMin.x, tMin.y), tMin.z);
    float far = min(min(tMax.x, tMax.y), tMax.z);
    if (near <= far + 0.0001f && far > 0) { *outT = near; return true; }
    return false;
}

float3 transform_pos(float3 p, float4 r0, float4 r1, float4 r2, float4 r3) {
    float3 res;
    res.x = p.x * r0.x + p.y * r1.x + p.z * r2.x + r3.x;
    res.y = p.x * r0.y + p.y * r1.y + p.z * r2.y + r3.y;
    res.z = p.x * r0.z + p.y * r1.z + p.z * r2.z + r3.z;
    return res;
}

float3 transform_dir(float3 p, float4 r0, float4 r1, float4 r2) {
    float3 res;
    res.x = p.x * r0.x + p.y * r1.x + p.z * r2.x;
    res.y = p.x * r0.y + p.y * r1.y + p.z * r2.y;
    res.z = p.x * r0.z + p.y * r1.z + p.z * r2.z;
    return res;
}

// Atomically keep the closest (distance, nodeId) pair. Separate atomic_min + xchg races
// and can store instance B's id with instance A's distance.
// Pack must match host layout results[0]=tBits, results[1]=nodeId (little-endian long).
void consider_hit(__global int* results, float worldT, int nodeId) {
    if (!(worldT > 0.0f) || worldT > 1e10f) return;
    int tBits = as_int(worldT);
    long neu = ((long)(uint)nodeId << 32) | (uint)tBits;
    __global volatile long* pack = (__global volatile long*)results;
    while (true) {
        long old = atom_xor(pack, (long)0); // atomic load
        int oldT = (int)old; // low 32 bits
        // Positive float bit patterns compare in the same order as the floats.
        if (tBits >= oldT) return;
        if (atom_cmpxchg(pack, old, neu) == old) return;
    }
}

__kernel void raycast_kernel(
    const float4 rayStart, const float4 rayDir,
    __global const float* vertices, const int vertexStride, const int vertexCount,
    __global const uint* indices, const int triCount,
    __global const float4* instanceData, const int instanceCount,
    __global const float4* bvhData, __global const int* triIndices,
    __global int* results, __global int* diagnostics) 
{
    int instId = get_global_id(0);
    if (instId >= instanceCount) return;

    // Instance layout: [4 x WorldMatrix] [4 x InvWorldMatrix] [1 x NodeId/Padding] = 9 float4s
    int instBase = instId * 9;
    float4 iR0 = instanceData[instBase + 4];
    float4 iR1 = instanceData[instBase + 5];
    float4 iR2 = instanceData[instBase + 6];
    float4 iR3 = instanceData[instBase + 7];
    int nodeId = as_int(instanceData[instBase + 8].x);
    
    // Transform ray to local space
    float3 localStart = transform_pos(rayStart.xyz, iR0, iR1, iR2, iR3);
    float3 localDir = transform_dir(rayDir.xyz, iR0, iR1, iR2);
    float scale = length(localDir);
    localDir = normalize(localDir);

    if (bvhData == 0 || triIndices == 0) return;
    
    int stack[32];
    int stackPtr = 0;
    stack[stackPtr++] = 0; 

    while (stackPtr > 0) {
        int nodeIdx = stack[--stackPtr];
        float4 rawMin = bvhData[nodeIdx * 2];
        float4 rawMax = bvhData[nodeIdx * 2 + 1];
        float3 nMin = rawMin.xyz;
        float3 nMax = rawMax.xyz;
        
        float tAABB;
        if (ray_aabb_intersect(localStart, localDir, nMin, nMax, &tAABB)) {
            int triInNode = (int)rawMax.w;
            if (triInNode > 0) { // Leaf
                int triStart = (int)rawMin.w;
                for (int i = 0; i < triInNode; i++) {
                    int tPtr = triStart + i;
                    if (tPtr >= triCount) continue;

                    int triIndex = triIndices[tPtr];
                    if (triIndex + 2 >= triCount * 3) continue;

                    int i0 = indices[triIndex] * vertexStride;
                    int i1 = indices[triIndex + 1] * vertexStride;
                    int i2 = indices[triIndex + 2] * vertexStride;
                    if (i2 + 2 >= vertexCount * vertexStride) continue;

                    float3 v0 = (float3)(vertices[i0], vertices[i0 + 1], vertices[i0 + 2]);
                    float3 v1 = (float3)(vertices[i1], vertices[i1 + 1], vertices[i1 + 2]);
                    float3 v2 = (float3)(vertices[i2], vertices[i2 + 1], vertices[i2 + 2]);
                    
                    float tTri;
                    if (ray_tri_intersect(localStart, localDir, v0, v1, v2, &tTri)) {
                        float worldT = tTri / scale;
                        consider_hit(results, worldT, nodeId);
                    }
                }
            } else { // Internal
                int left = (int)rawMin.w;
                int right = -(int)rawMax.w;
                if (stackPtr < 30) {
                    stack[stackPtr++] = right;
                    stack[stackPtr++] = left;
                }
            }
        }
    }
}

__kernel void raycast_batch_kernel(
    __global const float4* rayStarts, __global const float4* rayDirs, const int rayCount,
    __global const float* vertices, const int vertexStride, const int vertexCount,
    __global const uint* indices, const int triCount,
    __global const float4* instanceData, const int instanceCount,
    __global const float4* bvhData, __global const int* triIndices,
    __global int* results, __global int* resultNodeIds,
    __global float4* resultNormals)
{
    int rayId = get_global_id(0);
    if (rayId >= rayCount) return;

    float3 rayStart = rayStarts[rayId].xyz;
    float3 rayDir = rayDirs[rayId].xyz;
    float bestT = as_float(results[rayId]);
    int bestNodeId = resultNodeIds[rayId];
    float3 bestNormal = resultNormals[rayId].xyz;

    for (int instId = 0; instId < instanceCount; instId++) {
        int instBase = instId * 9;
        // World matrix (for normals) then InvWorld (for ray → local)
        float4 wR0 = instanceData[instBase + 0];
        float4 wR1 = instanceData[instBase + 1];
        float4 wR2 = instanceData[instBase + 2];
        float4 iR0 = instanceData[instBase + 4];
        float4 iR1 = instanceData[instBase + 5];
        float4 iR2 = instanceData[instBase + 6];
        float4 iR3 = instanceData[instBase + 7];
        int nodeId = as_int(instanceData[instBase + 8].x);
        
        float3 localStart = transform_pos(rayStart, iR0, iR1, iR2, iR3);
        float3 localDir = transform_dir(rayDir, iR0, iR1, iR2);
        float scale = length(localDir);
        localDir = normalize(localDir);

        int stack[32];
        int stackPtr = 0;
        stack[stackPtr++] = 0; 

        while (stackPtr > 0) {
            int nodeIdx = stack[--stackPtr];
            float4 rawMin = bvhData[nodeIdx * 2];
            float4 rawMax = bvhData[nodeIdx * 2 + 1];
            float tAABB;
            if (ray_aabb_intersect(localStart, localDir, rawMin.xyz, rawMax.xyz, &tAABB)) {
                int triInNode = (int)rawMax.w;
                if (triInNode > 0) {
                    int triStart = (int)rawMin.w;
                    for (int i = 0; i < triInNode; i++) {
                        int ti = triIndices[triStart + i];
                        int i0 = indices[ti] * vertexStride;
                        int i1 = indices[ti+1] * vertexStride;
                        int i2 = indices[ti+2] * vertexStride;
                        float3 v0 = (float3)(vertices[i0], vertices[i0+1], vertices[i0+2]);
                        float3 v1 = (float3)(vertices[i1], vertices[i1+1], vertices[i1+2]);
                        float3 v2 = (float3)(vertices[i2], vertices[i2+1], vertices[i2+2]);
                        float tTri;
                        if (ray_tri_intersect(localStart, localDir, v0, v1, v2, &tTri)) {
                            float worldT = tTri / scale;
                            if (worldT < bestT) {
                                bestT = worldT;
                                bestNodeId = nodeId;
                                float3 localN = normalize(cross(v1 - v0, v2 - v0));
                                float3 worldN = normalize(transform_dir(localN, wR0, wR1, wR2));
                                // Face the incoming ray
                                if (dot(worldN, rayDir) > 0.0f)
                                    worldN = -worldN;
                                bestNormal = worldN;
                            }
                        }
                    }
                } else {
                    if (stackPtr < 30) {
                        stack[stackPtr++] = -(int)rawMax.w;
                        stack[stackPtr++] = (int)rawMin.w;
                    }
                }
            }
        }
    }
    results[rayId] = as_int(bestT);
    resultNodeIds[rayId] = bestNodeId;
    resultNormals[rayId] = (float4)(bestNormal, 0.0f);
}
";
            int err;
            byte* pSrc = (byte*)Marshal.StringToHGlobalAnsi(source);
            nuint len = (nuint)source.Length;
            _program = _cl.CreateProgramWithSource(_context, 1, &pSrc, &len, &err);
            Marshal.FreeHGlobal((nint)pSrc);
            nint dev = _device;
            int buildErr = _cl.BuildProgram(_program, 1, &dev, (byte*)null, default(ObjectNotifyCallback), null);
            if (buildErr != 0)
            {
                nuint logSize;
                _cl.GetProgramBuildInfo(_program, _device, ProgramBuildInfo.BuildLog, 0, null, &logSize);
                byte[] log = new byte[logSize];
                fixed (byte* pLog = log) _cl.GetProgramBuildInfo(_program, _device, ProgramBuildInfo.BuildLog, logSize, pLog, null);
                Console.WriteLine($"[GPURaycaster] Build Error ({buildErr}): {System.Text.Encoding.ASCII.GetString(log)}");
            }
            _kernel = _cl.CreateKernel(_program, "raycast_kernel", &err);
            _batchKernel = _cl.CreateKernel(_program, "raycast_batch_kernel", &err);
            if (err != 0 || _kernel == 0) Console.WriteLine($"[GPURaycaster] CreateKernel Error: {err}");
        }

        private nint _batchKernel;
        private nint _batchStartBuf;
        private nint _batchDirBuf;
        private nint _batchResBuf;
        private nint _batchNodeBuf;
        private nint _batchNormalBuf;
        private int _maxBatchSize = 16384; // 16k rays per batch

        /// <summary>True when OpenCL GPU raycasting initialized successfully.</summary>
        public bool IsInitialized => _isInitialized && _batchKernel != 0;

        private void CreateScratchBuffers()
        {
            int err;
            _instBufferCapacity = _maxInsts;
            _hostInstBuffer = new GPUInstance[_instBufferCapacity];
            _instBuffer = _cl.CreateBuffer(_context, MemFlags.ReadWrite, (nuint)(sizeof(GPUInstance) * _instBufferCapacity), null, &err);
            _resBuffer = _cl.CreateBuffer(_context, MemFlags.ReadWrite, (nuint)(sizeof(int) * 2), null, &err);
            _diagBuffer = _cl.CreateBuffer(_context, MemFlags.ReadWrite, (nuint)(sizeof(int) * _diagScratch.Length), null, &err);

            // Batch buffers
            _batchStartBuf = _cl.CreateBuffer(_context, MemFlags.ReadWrite, (nuint)(sizeof(Vector4) * _maxBatchSize), null, &err);
            _batchDirBuf = _cl.CreateBuffer(_context, MemFlags.ReadWrite, (nuint)(sizeof(Vector4) * _maxBatchSize), null, &err);
            _batchResBuf = _cl.CreateBuffer(_context, MemFlags.ReadWrite, (nuint)(sizeof(int) * _maxBatchSize), null, &err);
            _batchNodeBuf = _cl.CreateBuffer(_context, MemFlags.ReadWrite, (nuint)(sizeof(int) * _maxBatchSize), null, &err);
            _batchNormalBuf = _cl.CreateBuffer(_context, MemFlags.ReadWrite, (nuint)(sizeof(Vector4) * _maxBatchSize), null, &err);
        }

        public RayCastHit[] RayCastBatch(GameGraph graph, Vector3[] starts, Vector3[] ends)
            => RayCastBatch(graph, starts, ends, ignoreNodes: null, ignoreSubtrees: true);

        public RayCastHit[] RayCastBatch(
            GameGraph graph,
            Vector3[] starts,
            Vector3[] ends,
            IReadOnlyCollection<GraphNode>? ignoreNodes,
            bool ignoreSubtrees = true)
        {
            int rayCount = starts.Length;
            var finalResults = new RayCastHit[rayCount];
            if (rayCount == 0) return finalResults;
            if (!_isInitialized || _batchKernel == 0)
            {
                FillMissHits(finalResults);
                return finalResults;
            }

            // 1. Collect static mesh components only (OpenCL uses bind-pose + mesh BVH cache).
            var allComponents = new List<NodeComponent>();
            foreach (var root in graph.Roots)
                CollectStaticRenderablesRecursive(root, allComponents);
            if (ignoreNodes != null && ignoreNodes.Count > 0)
                allComponents.RemoveAll(c => GameGraph.IsIgnoredComponent(c, ignoreNodes, ignoreSubtrees));

            // Group by mesh for batch processing
            var meshGroups = allComponents
                .Select(c => new { Comp = c, Mesh = (c as StaticMeshComponent)?.Mesh })
                .Where(x => x.Mesh != null)
                .GroupBy(x => x.Mesh!.MeshId)
                .ToList();

            // 2. Prepare Ray Data
            Vector4[] hostStarts = new Vector4[rayCount];
            Vector4[] hostDirs = new Vector4[rayCount];
            float[] maxDists = new float[rayCount];

            for (int i = 0; i < rayCount; i++) {
                Vector3 dir = ends[i] - starts[i];
                float d = dir.Length;
                hostStarts[i] = new Vector4(starts[i], 1.0f);
                hostDirs[i] = new Vector4(d > 0.0001f ? dir / d : Vector3.Zero, 0.0f);
                maxDists[i] = d;
                finalResults[i] = new RayCastHit { Hit = false };
            }

            // 3. Process in Chunks (Avoid GPU Buffer Overflow)
            for (int rBase = 0; rBase < rayCount; rBase += _maxBatchSize)
            {
                int rCount = Math.Min(rayCount - rBase, _maxBatchSize);

                // Init results on GPU for this chunk
                int[] initRes = Enumerable.Repeat(as_int(1e10f), rCount).ToArray();
                int[] initNodes = Enumerable.Repeat(-1, rCount).ToArray();
                Vector4[] initNormals = new Vector4[rCount];
                
                fixed (Vector4* pS = &hostStarts[rBase]) _cl.EnqueueWriteBuffer(_queue, _batchStartBuf, true, 0, (nuint)(sizeof(Vector4) * rCount), pS, 0, null, null);
                fixed (Vector4* pD = &hostDirs[rBase]) _cl.EnqueueWriteBuffer(_queue, _batchDirBuf, true, 0, (nuint)(sizeof(Vector4) * rCount), pD, 0, null, null);
                fixed (int* pR = initRes) _cl.EnqueueWriteBuffer(_queue, _batchResBuf, true, 0, (nuint)(sizeof(int) * rCount), pR, 0, null, null);
                fixed (int* pN = initNodes) _cl.EnqueueWriteBuffer(_queue, _batchNodeBuf, true, 0, (nuint)(sizeof(int) * rCount), pN, 0, null, null);
                fixed (Vector4* pNorm = initNormals) _cl.EnqueueWriteBuffer(_queue, _batchNormalBuf, true, 0, (nuint)(sizeof(Vector4) * rCount), pNorm, 0, null, null);

                // Process each mesh group for this chunk of rays
                _nodeRegistry.Clear();
                foreach (var group in meshGroups)
                {
                    var mesh = group.First().Mesh!;
                    var buffers = GetMeshBuffers(mesh);
                    var comps = group.Select(x => x.Comp).ToList();

                    for (int i = 0; i < comps.Count; i += _maxInsts)
                    {
                        var sub = comps.GetRange(i, Math.Min(comps.Count - i, _maxInsts));
                        RunBatchKernel(buffers, sub, rCount);
                        // Finish before next instance upload — shared _instBuffer.
                        _cl.Finish(_queue);
                    }
                }

                // Read back results for this chunk
                int[] resT = new int[rCount];
                int[] resN = new int[rCount];
                Vector4[] resNormals = new Vector4[rCount];
                fixed (int* pT = resT) _cl.EnqueueReadBuffer(_queue, _batchResBuf, true, 0, (nuint)(sizeof(int) * rCount), pT, 0, null, null);
                fixed (int* pN = resN) _cl.EnqueueReadBuffer(_queue, _batchNodeBuf, true, 0, (nuint)(sizeof(int) * rCount), pN, 0, null, null);
                fixed (Vector4* pNorm = resNormals) _cl.EnqueueReadBuffer(_queue, _batchNormalBuf, true, 0, (nuint)(sizeof(Vector4) * rCount), pNorm, 0, null, null);

                for (int i = 0; i < rCount; i++)
                {
                    float t = as_float(resT[i]);
                    int nid = resN[i];
                    if (nid != -1 && t <= maxDists[rBase + i] + 0.01f)
                    {
                        // Always accept the geometric hit even if node id lookup fails —
                        // particle collision only needs Position/Normal/Distance.
                        finalResults[rBase + i].Hit = true;
                        finalResults[rBase + i].Distance = t;
                        finalResults[rBase + i].Position = hostStarts[rBase + i].Xyz + hostDirs[rBase + i].Xyz * t;
                        if (_nodeRegistry.TryGetValue(nid, out var node))
                            finalResults[rBase + i].HitNode = node;
                        Vector3 n = resNormals[i].Xyz;
                        if (n.LengthSquared > 1e-8f)
                            finalResults[rBase + i].Normal = n.Normalized();
                    }
                }
            }

            return finalResults;
        }

        private sealed class OverlayGroup
        {
            public MeshBuffers Buffers = null!;
            public readonly List<GPUInstance> Build = new();
            public GPUInstance[] Instances = Array.Empty<GPUInstance>();
        }

        private readonly List<OverlayGroup> _overlayGroups = new();
        private readonly List<NodeComponent> _overlayCollect = new();
        private readonly Dictionary<int, GraphNode> _overlayNodes = new();
        private GameGraph? _overlayGraph;
        private GraphNode? _overlayIgnoreRoot;
        private int _overlayRootCount;
        private int _overlayIgnoreCount;
        private readonly Vector4[] _overlayRayStarts = new Vector4[8];
        private readonly Vector4[] _overlayRayDirs = new Vector4[8];
        private readonly float[] _overlayRayMax = new float[8];
        private readonly int[] _overlayResT = new int[8];
        private readonly int[] _overlayResN = new int[8];
        private readonly Vector4[] _overlayResNrm = new Vector4[8];

        private static void FillMissHits(RayCastHit[] hits)
        {
            for (int i = 0; i < hits.Length; i++)
                hits[i] ??= new RayCastHit { Hit = false };
        }

        /// <summary>
        /// 6-axis editor guides: snapshot static instances when the ignore set / graph
        /// topology changes, then only upload rays and dispatch. Does not walk WorldMatrix
        /// every mouse sample.
        /// </summary>
        public RayCastHit[] RayCastOverlayBatch(
            GameGraph graph,
            Vector3[] starts,
            Vector3[] ends,
            IReadOnlyCollection<GraphNode>? ignoreNodes,
            bool ignoreSubtrees)
        {
            int rayCount = starts.Length;
            var finalResults = new RayCastHit[rayCount];
            if (rayCount == 0 || !_isInitialized || _batchKernel == 0)
            {
                FillMissHits(finalResults);
                return finalResults;
            }

            GraphNode? ignoreRoot = null;
            if (ignoreNodes != null)
            {
                foreach (var n in ignoreNodes)
                {
                    ignoreRoot = n;
                    break;
                }
            }

            int ignoreCount = ignoreNodes?.Count ?? 0;
            bool rebuild = !ReferenceEquals(_overlayGraph, graph)
                || _overlayRootCount != graph.Roots.Count
                || !ReferenceEquals(_overlayIgnoreRoot, ignoreRoot)
                || _overlayIgnoreCount != ignoreCount
                || _overlayGroups.Count == 0;

            if (rebuild)
                RebuildOverlayCache(graph, ignoreNodes, ignoreSubtrees, ignoreRoot, ignoreCount);

            if (_overlayGroups.Count == 0)
            {
                FillMissHits(finalResults);
                return finalResults;
            }

            int nRays = Math.Min(rayCount, _maxBatchSize);
            if (nRays > _overlayRayStarts.Length)
                nRays = _overlayRayStarts.Length;

            for (int i = 0; i < nRays; i++)
            {
                Vector3 dir = ends[i] - starts[i];
                float d = dir.Length;
                _overlayRayStarts[i] = new Vector4(starts[i], 1.0f);
                _overlayRayDirs[i] = new Vector4(d > 0.0001f ? dir / d : Vector3.Zero, 0.0f);
                _overlayRayMax[i] = d;
                finalResults[i] = new RayCastHit { Hit = false };
            }

            int infBits = as_int(1e10f);
            for (int i = 0; i < nRays; i++)
            {
                _overlayResT[i] = infBits;
                _overlayResN[i] = -1;
                _overlayResNrm[i] = default;
            }

            fixed (Vector4* pS = _overlayRayStarts) _cl.EnqueueWriteBuffer(_queue, _batchStartBuf, true, 0, (nuint)(sizeof(Vector4) * nRays), pS, 0, null, null);
            fixed (Vector4* pD = _overlayRayDirs) _cl.EnqueueWriteBuffer(_queue, _batchDirBuf, true, 0, (nuint)(sizeof(Vector4) * nRays), pD, 0, null, null);
            fixed (int* pR = _overlayResT) _cl.EnqueueWriteBuffer(_queue, _batchResBuf, true, 0, (nuint)(sizeof(int) * nRays), pR, 0, null, null);
            fixed (int* pN = _overlayResN) _cl.EnqueueWriteBuffer(_queue, _batchNodeBuf, true, 0, (nuint)(sizeof(int) * nRays), pN, 0, null, null);
            fixed (Vector4* pNorm = _overlayResNrm) _cl.EnqueueWriteBuffer(_queue, _batchNormalBuf, true, 0, (nuint)(sizeof(Vector4) * nRays), pNorm, 0, null, null);

            for (int g = 0; g < _overlayGroups.Count; g++)
            {
                var group = _overlayGroups[g];
                var insts = group.Instances;
                for (int i = 0; i < insts.Length; i += _maxInsts)
                {
                    int count = Math.Min(insts.Length - i, _maxInsts);
                    RunOverlayKernel(group.Buffers, insts, i, count, nRays);
                    // Finish before next instance upload — shared _instBuffer.
                    _cl.Finish(_queue);
                }
            }

            fixed (int* pT = _overlayResT) _cl.EnqueueReadBuffer(_queue, _batchResBuf, true, 0, (nuint)(sizeof(int) * nRays), pT, 0, null, null);
            fixed (int* pN = _overlayResN) _cl.EnqueueReadBuffer(_queue, _batchNodeBuf, true, 0, (nuint)(sizeof(int) * nRays), pN, 0, null, null);
            fixed (Vector4* pNorm = _overlayResNrm) _cl.EnqueueReadBuffer(_queue, _batchNormalBuf, true, 0, (nuint)(sizeof(Vector4) * nRays), pNorm, 0, null, null);

            for (int i = 0; i < nRays; i++)
            {
                float t = as_float(_overlayResT[i]);
                int nid = _overlayResN[i];
                if (nid != -1 && t <= _overlayRayMax[i] + 0.01f)
                {
                    finalResults[i].Hit = true;
                    finalResults[i].Distance = t;
                    finalResults[i].Position = _overlayRayStarts[i].Xyz + _overlayRayDirs[i].Xyz * t;
                    if (_overlayNodes.TryGetValue(nid, out var node))
                        finalResults[i].HitNode = node;
                    Vector3 nrm = _overlayResNrm[i].Xyz;
                    if (nrm.LengthSquared > 1e-8f)
                        finalResults[i].Normal = nrm.Normalized();
                }
            }

            return finalResults;
        }

        private void RebuildOverlayCache(
            GameGraph graph,
            IReadOnlyCollection<GraphNode>? ignoreNodes,
            bool ignoreSubtrees,
            GraphNode? ignoreRoot,
            int ignoreCount)
        {
            _overlayGraph = graph;
            _overlayIgnoreRoot = ignoreRoot;
            _overlayIgnoreCount = ignoreCount;
            _overlayRootCount = graph.Roots.Count;
            _overlayGroups.Clear();
            _overlayNodes.Clear();
            _overlayCollect.Clear();

            var roots = graph.Roots;
            for (int r = 0; r < roots.Count; r++)
                CollectStaticRenderablesRecursive(roots[r], _overlayCollect);

            var groupsByMesh = new Dictionary<int, OverlayGroup>();
            for (int c = 0; c < _overlayCollect.Count; c++)
            {
                var comp = _overlayCollect[c];
                if (ignoreNodes != null && GameGraph.IsIgnoredComponent(comp, ignoreNodes, ignoreSubtrees))
                    continue;
                if (comp is not StaticMeshComponent sm || sm.Mesh == null || comp.Owner == null)
                    continue;

                int meshId = sm.Mesh.MeshId;
                if (!groupsByMesh.TryGetValue(meshId, out var group))
                {
                    group = new OverlayGroup { Buffers = GetMeshBuffers(sm.Mesh) };
                    groupsByMesh[meshId] = group;
                    _overlayGroups.Add(group);
                }

                var owner = comp.Owner;
                int id = owner.GetHashCode();
                Matrix4 world = MeshPickUtility.GetPickWorldMatrix(comp);
                group.Build.Add(new GPUInstance
                {
                    WorldMatrix = world,
                    InvWorldMatrix = Matrix4.Invert(world),
                    NodeId = id
                });
                _overlayNodes[id] = owner;
            }

            for (int i = 0; i < _overlayGroups.Count; i++)
            {
                var group = _overlayGroups[i];
                group.Instances = group.Build.ToArray();
                group.Build.Clear();
            }
        }

        private void RunOverlayKernel(MeshBuffers mb, GPUInstance[] instances, int offset, int count, int rayCount)
        {
            for (int i = 0; i < count; i++)
                _hostInstBuffer[i] = instances[offset + i];

            fixed (GPUInstance* pI = _hostInstBuffer)
                _cl.EnqueueWriteBuffer(_queue, _instBuffer, true, 0, (nuint)(sizeof(GPUInstance) * count), pI, 0, null, null);

            int vertexStride = Vertex.SizeInBytes / sizeof(float);
            int vertexCount = mb.Mesh.Vertices.Length;
            int triCount = mb.Mesh.Indices.Length / 3;

            nint vB = mb.VertexBuffer; nint iB = mb.IndexBuffer; nint iI = _instBuffer;
            nint bN = mb.BVHBuffer; nint tI = mb.TriIndexBuffer;
            nint resT = _batchResBuf; nint resN = _batchNodeBuf; nint resNorm = _batchNormalBuf;
            nint bStarts = _batchStartBuf; nint bDirs = _batchDirBuf;

            _cl.SetKernelArg(_batchKernel, 0, (nuint)sizeof(nint), &bStarts);
            _cl.SetKernelArg(_batchKernel, 1, (nuint)sizeof(nint), &bDirs);
            _cl.SetKernelArg(_batchKernel, 2, (nuint)sizeof(int), &rayCount);
            _cl.SetKernelArg(_batchKernel, 3, (nuint)sizeof(nint), &vB);
            _cl.SetKernelArg(_batchKernel, 4, (nuint)sizeof(int), &vertexStride);
            _cl.SetKernelArg(_batchKernel, 5, (nuint)sizeof(int), &vertexCount);
            _cl.SetKernelArg(_batchKernel, 6, (nuint)sizeof(nint), &iB);
            _cl.SetKernelArg(_batchKernel, 7, (nuint)sizeof(int), &triCount);
            _cl.SetKernelArg(_batchKernel, 8, (nuint)sizeof(nint), &iI);
            _cl.SetKernelArg(_batchKernel, 9, (nuint)sizeof(int), &count);
            _cl.SetKernelArg(_batchKernel, 10, (nuint)sizeof(nint), &bN);
            _cl.SetKernelArg(_batchKernel, 11, (nuint)sizeof(nint), &tI);
            _cl.SetKernelArg(_batchKernel, 12, (nuint)sizeof(nint), &resT);
            _cl.SetKernelArg(_batchKernel, 13, (nuint)sizeof(nint), &resN);
            _cl.SetKernelArg(_batchKernel, 14, (nuint)sizeof(nint), &resNorm);

            nuint lS = 32; nuint gS = (((nuint)rayCount + lS - 1) / lS * lS);
            _cl.EnqueueNdrangeKernel(_queue, _batchKernel, 1, null, &gS, &lS, 0, null, null);
        }

        private void RunBatchKernel(MeshBuffers mb, List<NodeComponent> instances, int rayCount)
        {
            // Same world matrix path as single-ray OpenCL picks.
            for (int i = 0; i < instances.Count; i++)
            {
                var comp = instances[i];
                var owner = comp.Owner!;
                int id = owner.GetHashCode();
                Matrix4 world = MeshPickUtility.GetPickWorldMatrix(comp);
                _hostInstBuffer[i] = new GPUInstance { 
                    WorldMatrix = world, 
                    InvWorldMatrix = Matrix4.Invert(world),
                    NodeId = id 
                };
                _nodeRegistry[id] = owner;
            }
            fixed (GPUInstance* pI = _hostInstBuffer) 
                _cl.EnqueueWriteBuffer(_queue, _instBuffer, true, 0, (nuint)(sizeof(GPUInstance) * instances.Count), pI, 0, null, null);

            // Set Arguments
            int iCount = instances.Count;
            int vertexStride = Vertex.SizeInBytes / sizeof(float);
            int vertexCount = mb.Mesh.Vertices.Length;
            int triCount = mb.Mesh.Indices.Length / 3;

            nint vB = mb.VertexBuffer; nint iB = mb.IndexBuffer; nint iI = _instBuffer; 
            nint bN = mb.BVHBuffer; nint tI = mb.TriIndexBuffer;
            nint resT = _batchResBuf; nint resN = _batchNodeBuf; nint resNorm = _batchNormalBuf;
            nint bStarts = _batchStartBuf; nint bDirs = _batchDirBuf;

            _cl.SetKernelArg(_batchKernel, 0, (nuint)sizeof(nint), &bStarts);
            _cl.SetKernelArg(_batchKernel, 1, (nuint)sizeof(nint), &bDirs);
            _cl.SetKernelArg(_batchKernel, 2, (nuint)sizeof(int), &rayCount);
            _cl.SetKernelArg(_batchKernel, 3, (nuint)sizeof(nint), &vB);
            _cl.SetKernelArg(_batchKernel, 4, (nuint)sizeof(int), &vertexStride);
            _cl.SetKernelArg(_batchKernel, 5, (nuint)sizeof(int), &vertexCount);
            _cl.SetKernelArg(_batchKernel, 6, (nuint)sizeof(nint), &iB);
            _cl.SetKernelArg(_batchKernel, 7, (nuint)sizeof(int), &triCount);
            _cl.SetKernelArg(_batchKernel, 8, (nuint)sizeof(nint), &iI);
            _cl.SetKernelArg(_batchKernel, 9, (nuint)sizeof(int), &iCount);
            _cl.SetKernelArg(_batchKernel, 10, (nuint)sizeof(nint), &bN);
            _cl.SetKernelArg(_batchKernel, 11, (nuint)sizeof(nint), &tI);
            _cl.SetKernelArg(_batchKernel, 12, (nuint)sizeof(nint), &resT);
            _cl.SetKernelArg(_batchKernel, 13, (nuint)sizeof(nint), &resN);
            _cl.SetKernelArg(_batchKernel, 14, (nuint)sizeof(nint), &resNorm);

            nuint lS = 32; nuint gS = (((nuint)rayCount + lS - 1) / lS * lS);
            _cl.EnqueueNdrangeKernel(_queue, _batchKernel, 1, null, &gS, &lS, 0, null, null);
        }

        public void PreloadNode(GraphNode node)
        {
            if (!_isInitialized) return;
            
            // Collect all meshes in this node hierarchy
            var allComponents = new List<NodeComponent>();
            CollectRenderablesRecursive(node, allComponents);
            
            foreach (var comp in allComponents)
            {
                Mesh? m = null;
                if (comp is StaticMeshComponent sm) m = sm.Mesh;
                else if (comp is SkeletalMeshComponent sk) m = sk.Mesh;
                if (m != null) GetMeshBuffers(m);
            }
        }

        private void CollectStaticRenderablesRecursive(GraphNode node, List<NodeComponent> components)
        {
            if (!GraphNode.IsEffectivelyVisible(node)) return;
            foreach (var component in node.Components)
            {
                if (component.IsEnabled && component is StaticMeshComponent)
                    components.Add(component);
            }
            foreach (var child in node.Children)
            {
                if (child is GraphNode childNode)
                    CollectStaticRenderablesRecursive(childNode, components);
            }
        }

        private void CollectRenderablesRecursive(GraphNode node, List<NodeComponent> components)
        {
            if (!GraphNode.IsEffectivelyVisible(node)) return;
            foreach (var component in node.Components)
            {
                if (component.IsEnabled && (component is StaticMeshComponent || component is SkeletalMeshComponent))
                {
                    components.Add(component);
                }
            }
            foreach (var child in node.Children)
            {
                if (child is GraphNode childNode) CollectRenderablesRecursive(childNode, components);
            }
        }

        private struct Collidable {
            public GraphNode Node;
            public NodeComponent Comp;
            public Mesh Mesh;
            public float TAABB;
        }

        public RayCastHit RayCast(GameGraph graph, Vector3 start, Vector3 end)
            => RayCast(graph, start, end, ignoreNodes: null, ignoreSubtrees: true, includeSkeletalMeshes: true, collectAllStaticMeshes: false, injectInteractableMeshes: false);

        public RayCastHit RayCast(
            GameGraph graph,
            Vector3 start,
            Vector3 end,
            IReadOnlyCollection<GraphNode>? ignoreNodes,
            bool ignoreSubtrees = true,
            bool includeSkeletalMeshes = true,
            bool collectAllStaticMeshes = false,
            bool injectInteractableMeshes = false)
        {
            if (!_isInitialized || _kernel == 0) {
                MeshPickDebug.Line("GPURaycaster not initialized — abort");
                Console.WriteLine($"[GPURaycaster] Error: Not initialized or Kernel is 0. Init={_isInitialized}, Kernel={_kernel}");
                return RayCastHit.Miss;
            }

            Vector3 dir = end - start;
            float maxDist = dir.Length;
            if (maxDist > 0.0001f) dir /= maxDist;
            else return RayCastHit.Miss;

            MeshPickDebug.Section("GPURaycaster (OpenCL)");
            MeshPickDebug.Line(collectAllStaticMeshes
                ? "All statics → OpenCL (no BVH)"
                : injectInteractableMeshes
                    ? "BVH + interactable inject → OpenCL"
                    : includeSkeletalMeshes
                        ? "Static → OpenCL | Skeletal → CPU posed triangles"
                        : "Static only → OpenCL");

            _componentRegistry.Clear();
            _nextInstanceId = 1;
            graph.CollectPickCandidates(start, dir, maxDist, _pickCandidates, ignoreNodes, ignoreSubtrees, includeSkeletalMeshes, collectAllStaticMeshes, injectInteractableMeshes);

            if (_pickCandidates.Count == 0)
            {
                MeshPickDebug.Line("No pick candidates — miss");
                return RayCastHit.Miss;
            }

            RayCastHit best = RayCastHit.Miss;
            best.Distance = float.MaxValue;

            if (includeSkeletalMeshes)
            {
                // Skeletal GPU skin pick is not on the OpenCL path yet. CPU posed-triangle
                // picking is retired (AllowCpuMeshPick=false) — skeletal aim/pick misses.
            }

            _gpuCollidables.Clear();
            foreach (var comp in _pickCandidates)
            {
                if (comp is SkeletalMeshComponent)
                    continue;
                if (comp.Owner == null) continue;

                Mesh? m = comp is StaticMeshComponent sm ? sm.Mesh : null;
                if (m?.Vertices == null || m.Indices == null) continue;

                GameMaths.RayAABBIntersect(start, dir, comp.WorldAABB, out float tAABB);
                _gpuCollidables.Add(new Collidable { Node = comp.Owner, Comp = comp, Mesh = m, TAABB = tAABB });
            }

            if (_gpuCollidables.Count == 0)
                return best.Hit ? best : RayCastHit.Miss;

            _gpuCollidables.Sort((a, b) => a.TAABB.CompareTo(b.TAABB));
            GroupCollidablesByMesh(_gpuCollidables);

            // CRITICAL: each mesh bucket must Finish before the next write to the shared
            // instance buffer. Queuing all buckets then Finish once let later WriteBuffer
            // overwrite earlier kernels' instance data — wrong NodeId/matrix → Use flickered
            // between crate and rifle (or any two meshes).
            _cpuFallback.Clear();
            foreach (var bucket in _meshBuckets)
            {
                if (bucket.Count == 0) continue;
                var buffers = GetMeshBuffers(bucket[0].Mesh);
                for (int i = 0; i < bucket.Count; i += _maxInsts)
                {
                    int count = Math.Min(bucket.Count - i, _maxInsts);
                    ResetResultBuffers();
                    if (!QueueRayCastMeshBatch(buffers, bucket, i, count, start, dir))
                        continue;
                    FinishQueue();

                    float t = as_float(_resultScratch[0]);
                    int nid = _resultScratch[1];
                    if (nid == -1 || t >= maxDist)
                        continue;
                    if (!_componentRegistry.TryGetValue(nid, out var hitComp))
                        continue;
                    if (best.Hit && t >= best.Distance)
                        continue;

                    best = new RayCastHit
                    {
                        Hit = true,
                        Distance = t,
                        Position = start + dir * t,
                        HitNode = MeshPickUtility.ResolveSelectionNode(hitComp),
                        HitComponent = hitComp
                    };
                }
            }

            // CPU mesh accuracy retests retired — OpenCL result is authoritative.
            return best.Hit ? best : RayCastHit.Miss;
        }

        private void ResetResultBuffers()
        {
            _resultScratch[0] = as_int(1e10f);
            _resultScratch[1] = -1;
            Array.Clear(_diagScratch, 0, _diagScratch.Length);

            fixed (int* pInit = _resultScratch)
                _cl.EnqueueWriteBuffer(_queue, _resBuffer, false, 0, (nuint)(sizeof(int) * 2), pInit, 0, null, null);
            fixed (int* pDInit = _diagScratch)
                _cl.EnqueueWriteBuffer(_queue, _diagBuffer, false, 0, (nuint)(sizeof(int) * _diagScratch.Length), pDInit, 0, null, null);
            _queueNeedsFinish = true;
        }

        private void FinishQueue()
        {
            if (!_queueNeedsFinish) return;
            _cl.Finish(_queue);
            _queueNeedsFinish = false;

            fixed (int* pRes = _resultScratch)
                _cl.EnqueueReadBuffer(_queue, _resBuffer, true, 0, (nuint)(sizeof(int) * 2), pRes, 0, null, null);
        }

        private void GroupCollidablesByMesh(List<Collidable> sorted)
        {
            foreach (var bucket in _meshBuckets)
                bucket.Clear();

            int bucketIndex = -1;
            int lastMeshId = -1;
            foreach (var c in sorted)
            {
                if (bucketIndex < 0 || c.Mesh.MeshId != lastMeshId)
                {
                    bucketIndex++;
                    lastMeshId = c.Mesh.MeshId;
                    if (bucketIndex >= _meshBuckets.Count)
                        _meshBuckets.Add(new List<Collidable>());
                }
                _meshBuckets[bucketIndex].Add(c);
            }

            if (bucketIndex + 1 < _meshBuckets.Count)
                _meshBuckets.RemoveRange(bucketIndex + 1, _meshBuckets.Count - bucketIndex - 1);
        }

        private void EnsureInstanceBufferCapacity(int count)
        {
            if (count <= _instBufferCapacity)
                return;

            int newCap = Math.Max(count, _instBufferCapacity * 2);
            if (newCap < _maxInsts) newCap = _maxInsts;

            if (_instBuffer != 0) _cl.ReleaseMemObject(_instBuffer);

            int err;
            _instBuffer = _cl.CreateBuffer(_context, MemFlags.ReadWrite, (nuint)(sizeof(GPUInstance) * newCap), null, &err);
            _hostInstBuffer = new GPUInstance[newCap];
            _instBufferCapacity = newCap;
        }



        private bool QueueRayCastMeshBatch(MeshBuffers mb, List<Collidable> bucket, int offset, int count, Vector3 start, Vector3 dir)
        {
            EnsureInstanceBufferCapacity(count);

            int gpuCount = 0;
            for (int i = 0; i < count; i++)
            {
                var col = bucket[offset + i];
                var comp = col.Comp;
                // Stable per-cast ids — Object.GetHashCode collisions remapped the wrong mesh
                // and made Interaction Use-prompts flicker between targets / null.
                int id = _nextInstanceId++;
                Matrix4 world = MeshPickUtility.GetPickWorldMatrix(comp);
                if (!MeshPickUtility.TryInvertWorld(world, out Matrix4 inv))
                {
                    _cpuFallback.Add(col);
                    continue;
                }

                _hostInstBuffer[gpuCount] = new GPUInstance
                {
                    WorldMatrix = world,
                    InvWorldMatrix = inv,
                    NodeId = id
                };
                _componentRegistry[id] = comp;
                gpuCount++;
            }

            if (gpuCount == 0)
                return false;

            // Blocking write so the kernel cannot race a later bucket's instance upload.
            fixed (GPUInstance* pI = _hostInstBuffer)
                _cl.EnqueueWriteBuffer(_queue, _instBuffer, true, 0, (nuint)(sizeof(GPUInstance) * gpuCount), pI, 0, null, null);

            Vector4 rs = new Vector4(start, 1.0f);
            Vector4 rd = new Vector4(dir, 0.0f);
            nuint lS = 32;
            nuint gS = (((nuint)gpuCount + lS - 1) / lS * lS);
            nint vB = mb.VertexBuffer;
            nint iB = mb.IndexBuffer;
            nint iI = _instBuffer;
            nint iR = _resBuffer;
            nint bN = mb.BVHBuffer;
            nint tI = mb.TriIndexBuffer;
            nint diag = _diagBuffer;

            int vertexStride = Vertex.SizeInBytes / sizeof(float);
            int vertexCount = mb.Mesh.Vertices.Length;
            int triCount = mb.Mesh.Indices.Length / 3;

            _cl.SetKernelArg(_kernel, 0, (nuint)sizeof(Vector4), &rs);
            _cl.SetKernelArg(_kernel, 1, (nuint)sizeof(Vector4), &rd);
            _cl.SetKernelArg(_kernel, 2, (nuint)sizeof(nint), &vB);
            _cl.SetKernelArg(_kernel, 3, (nuint)sizeof(int), &vertexStride);
            _cl.SetKernelArg(_kernel, 4, (nuint)sizeof(int), &vertexCount);
            _cl.SetKernelArg(_kernel, 5, (nuint)sizeof(nint), &iB);
            _cl.SetKernelArg(_kernel, 6, (nuint)sizeof(int), &triCount);
            _cl.SetKernelArg(_kernel, 7, (nuint)sizeof(nint), &iI);
            _cl.SetKernelArg(_kernel, 8, (nuint)sizeof(int), &gpuCount);
            _cl.SetKernelArg(_kernel, 9, (nuint)sizeof(nint), &bN);
            _cl.SetKernelArg(_kernel, 10, (nuint)sizeof(nint), &tI);
            _cl.SetKernelArg(_kernel, 11, (nuint)sizeof(nint), &iR);
            _cl.SetKernelArg(_kernel, 12, (nuint)sizeof(nint), &diag);

            _cl.EnqueueNdrangeKernel(_queue, _kernel, 1, null, &gS, &lS, 0, null, null);
            _queueNeedsFinish = true;
            return true;
        }

        private MeshBuffers GetMeshBuffers(Mesh mesh)
        {
            // Static meshes only: bind-pose vertices + BVH uploaded once per MeshId.
            if (_meshBuffers.TryGetValue(mesh.MeshId, out var mb)) return mb;

            int err = 0;
            mb = new MeshBuffers { Mesh = mesh, TriangleCount = mesh.Indices.Length / 3 };
            
            fixed (Vertex* pV = mesh.Vertices)
                mb.VertexBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)(Vertex.SizeInBytes * mesh.Vertices.Length), pV, &err);
            if (err != 0) Console.WriteLine($"[GPURaycaster] VertexBuffer Error: {err}");

            fixed (uint* pI = mesh.Indices)
                mb.IndexBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)(sizeof(uint) * mesh.Indices.Length), pI, &err);
            if (err != 0) Console.WriteLine($"[GPURaycaster] IndexBuffer Error: {err}");
            
            // Upload BVH if available
            mesh.EnsureBVH();
            if (mesh.FlatBVH != null && mesh.TriIndices != null)
            {
                fixed (MeshBVH.GPUBVHNode* pN = mesh.FlatBVH)
                    mb.BVHBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)(sizeof(MeshBVH.GPUBVHNode) * mesh.FlatBVH.Length), pN, &err);
                if (err != 0) Console.WriteLine($"[GPURaycaster] BVH SubBuffer Error: {err}");
                fixed (int* pT = mesh.TriIndices)
                    mb.TriIndexBuffer = _cl.CreateBuffer(_context, MemFlags.ReadOnly | MemFlags.CopyHostPtr, (nuint)(sizeof(int) * mesh.TriIndices.Length), pT, &err);
                if (err != 0) Console.WriteLine($"[GPURaycaster] TriIdx SubBuffer Error: {err}");
            }

            if (mb.VertexBuffer == 0 || mb.IndexBuffer == 0) Console.WriteLine($"[GPURaycaster] ERROR: Buffer Creation Failed!");

            _meshBuffers[mesh.MeshId] = mb;
            return mb;
        }

        private float as_float(int i) => *(float*)&i;
        private int as_int(float f) => *(int*)&f;

        public void Dispose()
        {
            if (!_isInitialized) return;
            foreach (var mb in _meshBuffers.Values) 
            { 
                _cl.ReleaseMemObject(mb.VertexBuffer); 
                _cl.ReleaseMemObject(mb.IndexBuffer); 
                if (mb.BVHBuffer != 0) _cl.ReleaseMemObject(mb.BVHBuffer);
                if (mb.TriIndexBuffer != 0) _cl.ReleaseMemObject(mb.TriIndexBuffer);
            }
            if (_instBuffer != 0) _cl.ReleaseMemObject(_instBuffer);
            if (_resBuffer != 0) _cl.ReleaseMemObject(_resBuffer);
            if (_diagBuffer != 0) _cl.ReleaseMemObject(_diagBuffer);

            // Release batch buffers
            if (_batchStartBuf != 0) _cl.ReleaseMemObject(_batchStartBuf);
            if (_batchDirBuf != 0) _cl.ReleaseMemObject(_batchDirBuf);
            if (_batchResBuf != 0) _cl.ReleaseMemObject(_batchResBuf);
            if (_batchNodeBuf != 0) _cl.ReleaseMemObject(_batchNodeBuf);
            if (_batchNormalBuf != 0) _cl.ReleaseMemObject(_batchNormalBuf);

            _cl.ReleaseKernel(_kernel); 
            if (_batchKernel != 0) _cl.ReleaseKernel(_batchKernel);
            _cl.ReleaseProgram(_program); 
            _cl.ReleaseCommandQueue(_queue); 
            _cl.ReleaseContext(_context);
        }
    }
}
