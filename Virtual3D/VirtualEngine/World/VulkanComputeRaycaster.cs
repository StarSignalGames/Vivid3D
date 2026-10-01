using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Graphics;
using Gfx = Virtual3D.Graphics.Graphics;

namespace Virtual3D.World
{
    /// <summary>
    /// Vulkan compute mesh-BVH raycaster. Preferred GPU pick backend for
    /// <see cref="GameGraph.RayCast"/> / <see cref="GameGraph.RayCastBatch"/> when the
    /// Vulkan graphics API is alive (avoids OpenCL racing the render queue).
    /// </summary>
    public unsafe sealed class VulkanComputeRaycaster : IDisposable
    {
        private const int MaxInsts = 256;
        private const int MaxBatchRays = 16384;
        private const float MissT = 1e10f;

        private readonly object _gate = new();
        private bool _disposed;
        private bool _initAttempted;
        private bool _isInitialized;

        private GraphicsAPI? _api;
        private DescriptorSetLayout? _singleLayout;
        private DescriptorSetLayout? _batchLayout;
        private DescriptorPool? _pool;
        private PipelineState? _singlePipeline;
        private PipelineState? _batchPipeline;
        private ShaderModule? _singleCs;
        private ShaderModule? _batchCs;

        private GPUBuffer? _instBuffer;
        private GPUBuffer? _outTBuffer;
        private GPUBuffer? _outNodeBuffer;
        private int _instCapacity;

        private GPUBuffer? _batchStartBuf;
        private GPUBuffer? _batchDirBuf;
        private GPUBuffer? _batchResBuf;
        private GPUBuffer? _batchNodeBuf;
        private GPUBuffer? _batchNormalBuf;

        private readonly Dictionary<int, MeshGpu> _meshBuffers = new();
        private readonly Dictionary<int, NodeComponent> _componentRegistry = new();
        private readonly List<NodeComponent> _pickCandidates = new();
        private readonly List<Collidable> _gpuCollidables = new();
        private readonly List<List<Collidable>> _meshBuckets = new();
        private readonly float[] _outTScratch = new float[MaxInsts];
        private readonly int[] _outNodeScratch = new int[MaxInsts];
        private GPUInstance[] _hostInst = Array.Empty<GPUInstance>();
        private int _nextInstanceId = 1;

        private sealed class MeshGpu
        {
            public required Mesh Mesh;
            public required GPUBuffer VertexBuffer;
            public required GPUBuffer IndexBuffer;
            public required GPUBuffer BvhBuffer;
            public required GPUBuffer TriIndexBuffer;
            public int TriangleCount;
        }

        private struct Collidable
        {
            public GraphNode Node;
            public NodeComponent Comp;
            public Mesh Mesh;
            public float TAABB;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 16)]
        private struct GPUInstance
        {
            public Matrix4 WorldMatrix;
            public Matrix4 InvWorldMatrix;
            public int NodeId;
            public int Padding1, Padding2, Padding3;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SinglePush
        {
            public Vector4 RayStart;
            public Vector4 RayDir;
            public int VertexStride;
            public int VertexCount;
            public int TriCount;
            public int InstanceCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BatchPush
        {
            public int RayCount;
            public int VertexStride;
            public int VertexCount;
            public int TriCount;
            public int InstanceCount;
            public int Pad0, Pad1, Pad2;
        }

        public bool IsInitialized
        {
            get
            {
                EnsureInit();
                return _isInitialized;
            }
        }

        /// <summary>
        /// Vulkan compute pick uses ExecuteImmediate + device WaitIdle on the same GPU as the
        /// frame. That DeviceLost / TDR's AMD both while Playing and on editor mesh clicks
        /// (even when IsGpuFrameComplete looked clear). Keep OpenCL until pick is async /
        /// recorded into the frame CB without a nested WaitIdle.
        /// </summary>
        public static bool IsSafeToSubmit(GameGraph? graph = null)
        {
            _ = graph;
            return false;
        }

        public void PreloadNode(GraphNode node)
        {
            if (!EnsureInit()) return;
            CollectRenderablesRecursive(node, _pickCandidates);
            foreach (var comp in _pickCandidates)
            {
                Mesh? m = comp is StaticMeshComponent sm ? sm.Mesh
                    : comp is SkeletalMeshComponent sk ? sk.Mesh : null;
                if (m != null)
                    GetOrCreateMeshGpu(m);
            }
            _pickCandidates.Clear();
        }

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
            if (!EnsureInit())
                return RayCastHit.Miss;
            if (!IsSafeToSubmit(graph))
                return RayCastHit.Miss;

            Vector3 dir = end - start;
            float maxDist = dir.Length;
            if (maxDist > 1e-4f) dir /= maxDist;
            else return RayCastHit.Miss;

            lock (_gate)
            {
                _componentRegistry.Clear();
                _nextInstanceId = 1;
                graph.CollectPickCandidates(
                    start, dir, maxDist, _pickCandidates,
                    ignoreNodes, ignoreSubtrees,
                    includeSkeletalMeshes, collectAllStaticMeshes, injectInteractableMeshes);

                if (_pickCandidates.Count == 0)
                    return RayCastHit.Miss;

                _gpuCollidables.Clear();
                foreach (var comp in _pickCandidates)
                {
                    if (comp is SkeletalMeshComponent) continue;
                    if (comp.Owner == null) continue;
                    Mesh? m = comp is StaticMeshComponent sm ? sm.Mesh : null;
                    if (m?.Vertices == null || m.Indices == null) continue;
                    GameMaths.RayAABBIntersect(start, dir, comp.WorldAABB, out float tAABB);
                    _gpuCollidables.Add(new Collidable
                    {
                        Node = comp.Owner,
                        Comp = comp,
                        Mesh = m,
                        TAABB = tAABB
                    });
                }

                if (_gpuCollidables.Count == 0)
                    return RayCastHit.Miss;

                _gpuCollidables.Sort((a, b) => a.TAABB.CompareTo(b.TAABB));
                GroupCollidablesByMesh(_gpuCollidables);

                RayCastHit best = RayCastHit.Miss;
                best.Distance = float.MaxValue;

                foreach (var bucket in _meshBuckets)
                {
                    if (bucket.Count == 0) continue;
                    var meshGpu = GetOrCreateMeshGpu(bucket[0].Mesh);
                    if (meshGpu == null) continue;

                    for (int i = 0; i < bucket.Count; i += MaxInsts)
                    {
                        int count = Math.Min(bucket.Count - i, MaxInsts);
                        if (!DispatchSingleBucket(meshGpu, bucket, i, count, start, dir))
                            continue;

                        for (int j = 0; j < count; j++)
                        {
                            float t = _outTScratch[j];
                            int nid = _outNodeScratch[j];
                            if (nid < 0 || t >= maxDist || t >= best.Distance)
                                continue;
                            if (!_componentRegistry.TryGetValue(nid, out var hitComp))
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
                }

                return best.Hit ? best : RayCastHit.Miss;
            }
        }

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
            if (!EnsureInit())
            {
                for (int i = 0; i < rayCount; i++)
                    finalResults[i] = RayCastHit.Miss;
                return finalResults;
            }
            if (!IsSafeToSubmit(graph))
            {
                for (int i = 0; i < rayCount; i++)
                    finalResults[i] = RayCastHit.Miss;
                return finalResults;
            }

            lock (_gate)
            {
                var allComponents = new List<NodeComponent>();
                foreach (var root in graph.Roots)
                    CollectStaticRenderablesRecursive(root, allComponents);
                if (ignoreNodes != null && ignoreNodes.Count > 0)
                    allComponents.RemoveAll(c => GameGraph.IsIgnoredComponent(c, ignoreNodes, ignoreSubtrees));

                var meshGroups = new Dictionary<int, List<NodeComponent>>();
                foreach (var c in allComponents)
                {
                    if (c is not StaticMeshComponent sm || sm.Mesh == null) continue;
                    if (!meshGroups.TryGetValue(sm.Mesh.MeshId, out var list))
                    {
                        list = new List<NodeComponent>();
                        meshGroups[sm.Mesh.MeshId] = list;
                    }
                    list.Add(c);
                }

                Vector4[] hostStarts = new Vector4[rayCount];
                Vector4[] hostDirs = new Vector4[rayCount];
                float[] maxDists = new float[rayCount];
                for (int i = 0; i < rayCount; i++)
                {
                    Vector3 d = ends[i] - starts[i];
                    float len = d.Length;
                    hostStarts[i] = new Vector4(starts[i], 1f);
                    hostDirs[i] = new Vector4(len > 1e-4f ? d / len : Vector3.Zero, 0f);
                    maxDists[i] = len;
                    finalResults[i] = RayCastHit.Miss;
                }

                EnsureBatchScratch(Math.Min(rayCount, MaxBatchRays));

                for (int rBase = 0; rBase < rayCount; rBase += MaxBatchRays)
                {
                    int rCount = Math.Min(rayCount - rBase, MaxBatchRays);
                    float[] initRes = new float[rCount];
                    int[] initNodes = new int[rCount];
                    Vector4[] initNormals = new Vector4[rCount];
                    for (int i = 0; i < rCount; i++)
                    {
                        initRes[i] = MissT;
                        initNodes[i] = -1;
                    }

                    WriteBuffer(_batchResBuf!, initRes);
                    WriteBuffer(_batchNodeBuf!, initNodes);
                    WriteBuffer(_batchNormalBuf!, initNormals);

                    Vector4[] chunkStarts = new Vector4[rCount];
                    Vector4[] chunkDirs = new Vector4[rCount];
                    Array.Copy(hostStarts, rBase, chunkStarts, 0, rCount);
                    Array.Copy(hostDirs, rBase, chunkDirs, 0, rCount);
                    WriteBuffer(_batchStartBuf!, chunkStarts);
                    WriteBuffer(_batchDirBuf!, chunkDirs);

                    _componentRegistry.Clear();
                    _nextInstanceId = 1;

                    foreach (var kv in meshGroups)
                    {
                        var comps = kv.Value;
                        if (comps.Count == 0) continue;
                        Mesh? mesh = (comps[0] as StaticMeshComponent)?.Mesh;
                        if (mesh == null) continue;
                        var meshGpu = GetOrCreateMeshGpu(mesh);
                        if (meshGpu == null) continue;

                        for (int i = 0; i < comps.Count; i += MaxInsts)
                        {
                            int count = Math.Min(comps.Count - i, MaxInsts);
                            EnsureInstanceCapacity(count);
                            int gpuCount = 0;
                            for (int j = 0; j < count; j++)
                            {
                                var comp = comps[i + j];
                                if (comp.Owner == null) continue;
                                Matrix4 world = MeshPickUtility.GetPickWorldMatrix(comp);
                                if (!MeshPickUtility.TryInvertWorld(world, out Matrix4 inv))
                                    continue;
                                int id = _nextInstanceId++;
                                _hostInst[gpuCount++] = new GPUInstance
                                {
                                    WorldMatrix = world,
                                    InvWorldMatrix = inv,
                                    NodeId = id
                                };
                                _componentRegistry[id] = comp;
                            }
                            if (gpuCount == 0) continue;
                            WriteBuffer(_instBuffer!, _hostInst.AsSpan(0, gpuCount));
                            DispatchBatchBucket(meshGpu, gpuCount, rCount);
                        }
                    }

                    float[] outRes = new float[rCount];
                    int[] outNodes = new int[rCount];
                    Vector4[] outNormals = new Vector4[rCount];
                    ReadBuffer(_batchResBuf!, outRes);
                    ReadBuffer(_batchNodeBuf!, outNodes);
                    ReadBuffer(_batchNormalBuf!, outNormals);

                    for (int i = 0; i < rCount; i++)
                    {
                        float t = outRes[i];
                        int nid = outNodes[i];
                        if (nid < 0 || t >= maxDists[rBase + i] || t >= MissT * 0.5f)
                            continue;
                        if (!_componentRegistry.TryGetValue(nid, out var hitComp))
                            continue;
                        Vector3 origin = starts[rBase + i];
                        Vector3 d = hostDirs[rBase + i].Xyz;
                        finalResults[rBase + i] = new RayCastHit
                        {
                            Hit = true,
                            Distance = t,
                            Position = origin + d * t,
                            Normal = outNormals[i].Xyz,
                            HitNode = MeshPickUtility.ResolveSelectionNode(hitComp),
                            HitComponent = hitComp
                        };
                    }
                }

                return finalResults;
            }
        }

        /// <summary>Overlay-style batch: BVH candidates per ray via CollectPickCandidates is skipped;
        /// uses the same full-static batch path (OpenCL overlay used a lighter candidate set —
        /// Vulkan batch matches RayCastBatch for v1).</summary>
        public RayCastHit[] RayCastOverlayBatch(
            GameGraph graph,
            Vector3[] starts,
            Vector3[] ends,
            IReadOnlyCollection<GraphNode>? ignoreNodes,
            bool ignoreSubtrees = true)
            => RayCastBatch(graph, starts, ends, ignoreNodes, ignoreSubtrees);

        private bool DispatchSingleBucket(
            MeshGpu meshGpu,
            List<Collidable> bucket,
            int offset,
            int count,
            Vector3 start,
            Vector3 dir)
        {
            EnsureInstanceCapacity(count);
            int gpuCount = 0;
            for (int i = 0; i < count; i++)
            {
                var col = bucket[offset + i];
                Matrix4 world = MeshPickUtility.GetPickWorldMatrix(col.Comp);
                if (!MeshPickUtility.TryInvertWorld(world, out Matrix4 inv))
                    continue;
                int id = _nextInstanceId++;
                _hostInst[gpuCount] = new GPUInstance
                {
                    WorldMatrix = world,
                    InvWorldMatrix = inv,
                    NodeId = id
                };
                _componentRegistry[id] = col.Comp;
                gpuCount++;
            }
            if (gpuCount == 0) return false;

            WriteBuffer(_instBuffer!, _hostInst.AsSpan(0, gpuCount));

            // Init outputs to miss
            for (int i = 0; i < gpuCount; i++)
            {
                _outTScratch[i] = MissT;
                _outNodeScratch[i] = -1;
            }
            WriteBuffer(_outTBuffer!, _outTScratch.AsSpan(0, gpuCount));
            WriteBuffer(_outNodeBuffer!, _outNodeScratch.AsSpan(0, gpuCount));

            var push = new SinglePush
            {
                RayStart = new Vector4(start, 1f),
                RayDir = new Vector4(dir, 0f),
                VertexStride = Vertex.SizeInBytes / sizeof(float),
                VertexCount = meshGpu.Mesh.Vertices.Length,
                TriCount = meshGpu.TriangleCount,
                InstanceCount = gpuCount
            };

            var writes = new DescriptorWrite[]
            {
                BufferWrite(0, meshGpu.VertexBuffer),
                BufferWrite(1, meshGpu.IndexBuffer),
                BufferWrite(2, _instBuffer!),
                BufferWrite(3, meshGpu.BvhBuffer),
                BufferWrite(4, meshGpu.TriIndexBuffer),
                BufferWrite(5, _outTBuffer!, writable: true),
                BufferWrite(6, _outNodeBuffer!, writable: true),
            };

            var set = _pool!.Allocate(_singleLayout!);
            _api!.UpdateDescriptorSet(set, writes);

            SinglePush pushLocal = push;
            SinglePush* pPush = &pushLocal;
            try
            {
                _api.ExecuteImmediate(QueueKind.Compute, cmd =>
                {
                    cmd.BindComputePipeline(_singlePipeline!);
                    cmd.BindDescriptorSets(PipelineBindPoint.Compute, _singlePipeline!, 0, new[] { set });
                    cmd.PushConstants(ShaderStage.Compute, 0, (uint)sizeof(SinglePush), pPush);
                    uint groups = ((uint)gpuCount + 63u) / 64u;
                    cmd.Dispatch(groups, 1, 1);
                    cmd.MemoryBarrier(
                        PipelineStageMask.ComputeShader,
                        PipelineStageMask.AllCommands,
                        ResourceState.ShaderWrite,
                        ResourceState.TransferSrc);
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VulkanComputeRaycaster] Dispatch failed: {ex.Message}");
                return false;
            }

            ReadBuffer(_outTBuffer!, _outTScratch.AsSpan(0, gpuCount));
            ReadBuffer(_outNodeBuffer!, _outNodeScratch.AsSpan(0, gpuCount));
            return true;
        }

        private void DispatchBatchBucket(MeshGpu meshGpu, int instanceCount, int rayCount)
        {
            var push = new BatchPush
            {
                RayCount = rayCount,
                VertexStride = Vertex.SizeInBytes / sizeof(float),
                VertexCount = meshGpu.Mesh.Vertices.Length,
                TriCount = meshGpu.TriangleCount,
                InstanceCount = instanceCount
            };

            var writes = new DescriptorWrite[]
            {
                BufferWrite(0, _batchStartBuf!),
                BufferWrite(1, _batchDirBuf!),
                BufferWrite(2, meshGpu.VertexBuffer),
                BufferWrite(3, meshGpu.IndexBuffer),
                BufferWrite(4, _instBuffer!),
                BufferWrite(5, meshGpu.BvhBuffer),
                BufferWrite(6, meshGpu.TriIndexBuffer),
                BufferWrite(7, _batchResBuf!, writable: true),
                BufferWrite(8, _batchNodeBuf!, writable: true),
                BufferWrite(9, _batchNormalBuf!, writable: true),
            };

            var set = _pool!.Allocate(_batchLayout!);
            _api!.UpdateDescriptorSet(set, writes);

            BatchPush pushLocal = push;
            BatchPush* pPush = &pushLocal;
            try
            {
                _api.ExecuteImmediate(QueueKind.Compute, cmd =>
                {
                    cmd.BindComputePipeline(_batchPipeline!);
                    cmd.BindDescriptorSets(PipelineBindPoint.Compute, _batchPipeline!, 0, new[] { set });
                    cmd.PushConstants(ShaderStage.Compute, 0, (uint)sizeof(BatchPush), pPush);
                    uint groups = ((uint)rayCount + 63u) / 64u;
                    cmd.Dispatch(groups, 1, 1);
                    cmd.MemoryBarrier(
                        PipelineStageMask.ComputeShader,
                        PipelineStageMask.AllCommands,
                        ResourceState.ShaderWrite,
                        ResourceState.TransferSrc);
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VulkanComputeRaycaster] Batch dispatch failed: {ex.Message}");
            }
        }

        private static DescriptorWrite BufferWrite(uint binding, GPUBuffer buffer, bool writable = false)
            => new()
            {
                Binding = binding,
                Type = DescriptorType.StorageBuffer,
                Buffer = buffer,
                BufferOffset = 0,
                BufferRange = buffer.SizeBytes,
                Writable = writable
            };

        private bool EnsureInit()
        {
            if (_isInitialized) return true;
            if (_initAttempted) return false;
            _initAttempted = true;

            try
            {
                if (!Gfx.IsInitialized || Gfx.Backend != GraphicsBackend.Vulkan)
                    return false;

                _api = Gfx.API;

                byte[] singleSpv = VulkanShaderCompiler.LoadShaderBytes("scene_raycast.comp.spv");
                byte[] batchSpv = VulkanShaderCompiler.LoadShaderBytes("scene_raycast_batch.comp.spv");
                if (singleSpv == null || singleSpv.Length == 0 || batchSpv == null || batchSpv.Length == 0)
                {
                    Console.WriteLine("[VulkanComputeRaycaster] Missing scene_raycast shader SPIR-V.");
                    return false;
                }

                _singleCs = _api.CreateShaderModule(singleSpv);
                _batchCs = _api.CreateShaderModule(batchSpv);

                var singleBindings = new DescriptorBinding[7];
                for (uint i = 0; i < 7; i++)
                {
                    singleBindings[i] = new DescriptorBinding
                    {
                        Binding = i,
                        Type = DescriptorType.StorageBuffer,
                        Count = 1,
                        Stages = ShaderStage.Compute,
                        Writable = i >= 5
                    };
                }
                _singleLayout = _api.CreateDescriptorSetLayout(singleBindings);

                var batchBindings = new DescriptorBinding[10];
                for (uint i = 0; i < 10; i++)
                {
                    batchBindings[i] = new DescriptorBinding
                    {
                        Binding = i,
                        Type = DescriptorType.StorageBuffer,
                        Count = 1,
                        Stages = ShaderStage.Compute,
                        Writable = i >= 7
                    };
                }
                _batchLayout = _api.CreateDescriptorSetLayout(batchBindings);

                _pool = _api.CreateDescriptorPool(new DescriptorPoolDesc
                {
                    MaxSets = 4096,
                    FreeIndividualSets = false,
                    PoolSizes = new[]
                    {
                        new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, Count = 4096 * 10 }
                    }
                });

                _singlePipeline = _api.CreateComputePipeline(new ComputePipelineDesc
                {
                    CS = _singleCs,
                    SetLayouts = new[] { _singleLayout },
                    PushConstants = new[]
                    {
                        new PushConstantRangeDesc
                        {
                            Stages = ShaderStage.Compute,
                            Offset = 0,
                            Size = (uint)sizeof(SinglePush)
                        }
                    }
                });

                _batchPipeline = _api.CreateComputePipeline(new ComputePipelineDesc
                {
                    CS = _batchCs,
                    SetLayouts = new[] { _batchLayout },
                    PushConstants = new[]
                    {
                        new PushConstantRangeDesc
                        {
                            Stages = ShaderStage.Compute,
                            Offset = 0,
                            Size = (uint)sizeof(BatchPush)
                        }
                    }
                });

                EnsureInstanceCapacity(MaxInsts);
                EnsureBatchScratch(1024);

                _isInitialized = true;
                Console.WriteLine("[VulkanComputeRaycaster] Initialized.");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VulkanComputeRaycaster] Init failed: {ex.Message}");
                _isInitialized = false;
                return false;
            }
        }

        private void EnsureInstanceCapacity(int count)
        {
            if (_instBuffer != null && count <= _instCapacity)
                return;

            int newCap = Math.Max(count, Math.Max(MaxInsts, _instCapacity * 2));
            _instBuffer?.Dispose();
            _outTBuffer?.Dispose();
            _outNodeBuffer?.Dispose();

            _instBuffer = CreateHostStorage((ulong)(sizeof(GPUInstance) * newCap));
            _outTBuffer = CreateHostStorage((ulong)(sizeof(float) * newCap));
            _outNodeBuffer = CreateHostStorage((ulong)(sizeof(int) * newCap));
            _hostInst = new GPUInstance[newCap];
            _instCapacity = newCap;
        }

        private void EnsureBatchScratch(int rayCap)
        {
            rayCap = Math.Clamp(rayCap, 1, MaxBatchRays);
            ulong rays = (ulong)rayCap;
            if (_batchStartBuf != null && _batchStartBuf.SizeBytes >= rays * (ulong)sizeof(Vector4))
                return;

            _batchStartBuf?.Dispose();
            _batchDirBuf?.Dispose();
            _batchResBuf?.Dispose();
            _batchNodeBuf?.Dispose();
            _batchNormalBuf?.Dispose();

            _batchStartBuf = CreateHostStorage(rays * (ulong)sizeof(Vector4));
            _batchDirBuf = CreateHostStorage(rays * (ulong)sizeof(Vector4));
            _batchResBuf = CreateHostStorage(rays * sizeof(float));
            _batchNodeBuf = CreateHostStorage(rays * sizeof(int));
            _batchNormalBuf = CreateHostStorage(rays * (ulong)sizeof(Vector4));
        }

        private GPUBuffer CreateHostStorage(ulong bytes)
            => _api!.CreateBuffer(new BufferDesc
            {
                SizeBytes = Math.Max(bytes, 64),
                Usage = GPUBufferUsageFlags.Storage | GPUBufferUsageFlags.TransferSrc | GPUBufferUsageFlags.TransferDst,
                Memory = GPUMemoryUsage.HostVisible
            });

        private MeshGpu? GetOrCreateMeshGpu(Mesh mesh)
        {
            if (_meshBuffers.TryGetValue(mesh.MeshId, out var existing))
                return existing;
            if (mesh.Vertices == null || mesh.Indices == null || mesh.Indices.Length < 3)
                return null;

            mesh.EnsureBVH();
            if (mesh.FlatBVH == null || mesh.TriIndices == null)
                return null;

            fixed (Vertex* pV = mesh.Vertices)
            fixed (uint* pI = mesh.Indices)
            fixed (MeshBVH.GPUBVHNode* pN = mesh.FlatBVH)
            fixed (int* pT = mesh.TriIndices)
            {
                var vb = CreateHostStorage((ulong)(Vertex.SizeInBytes * mesh.Vertices.Length));
                var ib = CreateHostStorage((ulong)(sizeof(uint) * mesh.Indices.Length));
                var bb = CreateHostStorage((ulong)(sizeof(MeshBVH.GPUBVHNode) * mesh.FlatBVH.Length));
                var tb = CreateHostStorage((ulong)(sizeof(int) * mesh.TriIndices.Length));

                vb.Write(0, pV, (ulong)(Vertex.SizeInBytes * mesh.Vertices.Length));
                ib.Write(0, pI, (ulong)(sizeof(uint) * mesh.Indices.Length));
                bb.Write(0, pN, (ulong)(sizeof(MeshBVH.GPUBVHNode) * mesh.FlatBVH.Length));
                tb.Write(0, pT, (ulong)(sizeof(int) * mesh.TriIndices.Length));

                var gpu = new MeshGpu
                {
                    Mesh = mesh,
                    VertexBuffer = vb,
                    IndexBuffer = ib,
                    BvhBuffer = bb,
                    TriIndexBuffer = tb,
                    TriangleCount = mesh.Indices.Length / 3
                };
                _meshBuffers[mesh.MeshId] = gpu;
                return gpu;
            }
        }

        private void WriteBuffer<T>(GPUBuffer buffer, T[] data) where T : unmanaged
        {
            if (data.Length == 0) return;
            fixed (T* p = data)
                buffer.Write(0, p, (ulong)(sizeof(T) * data.Length));
        }

        private void WriteBuffer<T>(GPUBuffer buffer, Span<T> data) where T : unmanaged
        {
            if (data.IsEmpty) return;
            fixed (T* p = data)
                buffer.Write(0, p, (ulong)(sizeof(T) * data.Length));
        }

        private void ReadBuffer<T>(GPUBuffer buffer, T[] dest) where T : unmanaged
        {
            if (dest.Length == 0) return;
            void* mapped = buffer.MappedData;
            if (mapped == null) return;
            fixed (T* p = dest)
                Buffer.MemoryCopy(mapped, p, sizeof(T) * dest.Length, sizeof(T) * dest.Length);
        }

        private void ReadBuffer<T>(GPUBuffer buffer, Span<T> dest) where T : unmanaged
        {
            if (dest.IsEmpty) return;
            void* mapped = buffer.MappedData;
            if (mapped == null) return;
            fixed (T* p = dest)
                Buffer.MemoryCopy(mapped, p, sizeof(T) * dest.Length, sizeof(T) * dest.Length);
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

        private static void CollectRenderablesRecursive(GraphNode node, List<NodeComponent> list)
        {
            foreach (var c in node.Components)
            {
                if (c is StaticMeshComponent or SkeletalMeshComponent)
                    list.Add(c);
            }
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    CollectRenderablesRecursive(gn, list);
            }
        }

        private static void CollectStaticRenderablesRecursive(GraphNode node, List<NodeComponent> list)
        {
            if (!GraphNode.IsEffectivelyVisible(node)) return;
            foreach (var c in node.Components)
            {
                if (c.IsEnabled && c is StaticMeshComponent)
                    list.Add(c);
            }
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    CollectStaticRenderablesRecursive(gn, list);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_gate)
            {
                foreach (var m in _meshBuffers.Values)
                {
                    m.VertexBuffer.Dispose();
                    m.IndexBuffer.Dispose();
                    m.BvhBuffer.Dispose();
                    m.TriIndexBuffer.Dispose();
                }
                _meshBuffers.Clear();
                _instBuffer?.Dispose();
                _outTBuffer?.Dispose();
                _outNodeBuffer?.Dispose();
                _batchStartBuf?.Dispose();
                _batchDirBuf?.Dispose();
                _batchResBuf?.Dispose();
                _batchNodeBuf?.Dispose();
                _batchNormalBuf?.Dispose();
                _singlePipeline?.Dispose();
                _batchPipeline?.Dispose();
                _singleCs?.Dispose();
                _batchCs?.Dispose();
                _pool?.Dispose();
                _singleLayout?.Dispose();
                _batchLayout?.Dispose();
                _isInitialized = false;
            }
        }
    }
}
