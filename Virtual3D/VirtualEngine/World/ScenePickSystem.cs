using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using JoltPhysicsSharp;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.Graphics;
using Gfx = Virtual3D.Graphics.Graphics;
using BoundingBox = Virtual3D.Core.BoundingBox;

namespace Virtual3D.World
{
    /// <summary>
    /// Sole scene raycast path. Gameplay backend from <see cref="GlobalPhysics.PickBackend"/>;
    /// editor / bake queries with <c>ForceVulkanMeshPick</c> always use Vulkan triangle pick
    /// (<c>scene_pick_batch.comp</c> for multi-ray, <c>scene_pick.comp</c> for singles).
    /// Jolt <see cref="NarrowPhaseQuery"/> is play-mode bodies only — never used for nav bake.
    /// </summary>
    public unsafe sealed class ScenePickSystem : IDisposable
    {
        private const int MaxInsts = 256;
        private const int MaxBatchRays = 16384;
        private const float MissT = 1e10f;

        private readonly object _gate = new();
        private bool _disposed;
        private bool _initAttempted;
        private bool _isInitialized;

        private GameGraph? _graph;
        private bool _structureDirty = true;
        private readonly List<PickInstance> _instances = new();
        private readonly Dictionary<int, MeshGpu> _meshBuffers = new();
        private readonly Dictionary<int, NodeComponent> _idToComponent = new();
        private int _nextInstanceId = 1;

        private GraphicsAPI? _api;
        private DescriptorSetLayout? _singleLayout;
        private DescriptorSetLayout? _batchLayout;
        private DescriptorPool? _pool;
        private DescriptorSet? _singleSet;
        private DescriptorSet? _batchSet;
        private PipelineState? _singlePipeline;
        private PipelineState? _batchPipeline;
        private ShaderModule? _singleCs;
        private ShaderModule? _batchCs;

        // Jolt NarrowPhaseQuery filters (reused; configured under _gate).
        private readonly AcceptAllBroadPhaseFilter _joltBpFilter = new();
        private readonly AcceptAllObjectLayerFilter _joltObjFilter = new();
        private readonly ScenePickBodyFilter _joltBodyFilter = new();

        private GPUBuffer? _instBuffer;
        private GPUBuffer? _outTBuffer;
        private GPUBuffer? _outNodeBuffer;
        private int _instCapacity;
        private GPUInstance[] _hostInst = Array.Empty<GPUInstance>();
        private readonly float[] _outTScratch = new float[MaxInsts];
        private readonly int[] _outNodeScratch = new int[MaxInsts];

        private GPUBuffer? _batchStartBuf;
        private GPUBuffer? _batchDirBuf;
        private GPUBuffer? _batchResBuf;
        private GPUBuffer? _batchNodeBuf;
        private GPUBuffer? _batchNormalBuf;
        private int _batchCapacity;
        private Vector4[] _batchStartsHost = Array.Empty<Vector4>();
        private Vector4[] _batchDirsHost = Array.Empty<Vector4>();
        private float[] _batchResHost = Array.Empty<float>();
        private int[] _batchNodeHost = Array.Empty<int>();
        private Vector4[] _batchNormalHost = Array.Empty<Vector4>();
        private float[] _batchMaxDistHost = Array.Empty<float>();

        private readonly List<Collidable> _gpuCollidables = new();
        private readonly List<Collidable> _skeletalCollidables = new();
        private readonly List<List<Collidable>> _meshBuckets = new();

        private struct PickInstance
        {
            public NodeComponent Comp;
            public GraphNode Node;
            public Mesh Mesh;
            public int RegistryId;
            public BoundingBox WorldAABB;
            public Matrix4 World;
            public Matrix4 InvWorld;
        }

        private sealed class MeshGpu
        {
            public required Mesh Mesh;
            public required GPUBuffer VertexBuffer;
            public required GPUBuffer IndexBuffer;
            public required GPUBuffer BvhBuffer;
            public required GPUBuffer TriIndexBuffer;
            public int TriangleCount;
            public int SourceVertexCount;
            public int SourceIndexCount;
        }

        private struct Collidable
        {
            public GraphNode Node;
            public NodeComponent Comp;
            public Mesh Mesh;
            public int RegistryId;
            public float TAABB;
            public Matrix4 World;
            public Matrix4 InvWorld;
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

        public bool IsReady => EnsureInit();

        public void Bind(GameGraph? graph)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_graph, graph))
                    return;
                _graph = graph;
                _structureDirty = true;
            }
        }

        /// <summary>
        /// Graph topology / mesh geometry changed — drop GPU BLAS caches.
        /// </summary>
        public void InvalidateStructure()
        {
            lock (_gate)
            {
                _structureDirty = true;
                // Drop GPU pick BLAS caches — lightmap unwrap / ReplaceGeometry changes topology.
                DisposeMeshBuffersUnlocked();
            }
        }

        /// <summary>
        /// Instance poses changed — rebuild the pick instance list next cast.
        /// Keeps mesh GPU BLAS (do not dispose on every editor click).
        /// </summary>
        public void InvalidateInstanceList()
        {
            lock (_gate)
            {
                _structureDirty = true;
            }
        }

        private void DisposeMeshBuffersUnlocked()
        {
            foreach (var m in _meshBuffers.Values)
            {
                m.VertexBuffer.Dispose();
                m.IndexBuffer.Dispose();
                m.BvhBuffer.Dispose();
                m.TriIndexBuffer.Dispose();
            }
            _meshBuffers.Clear();
        }

        /// <summary>Rebuild instance list when graph structure/meshes change; refresh transforms for movers.</summary>
        public void SyncIfNeeded()
        {
            if (!EnsureInit() || _graph == null)
                return;

            lock (_gate)
            {
                if (_structureDirty)
                    RebuildInstanceListUnlocked();
                else
                    RefreshTransformsUnlocked();
            }
        }

        public RayCastHit RayCast(
            Vector3 start,
            Vector3 end,
            IReadOnlyCollection<GraphNode>? ignoreNodes = null,
            bool ignoreSubtrees = true,
            bool includeSkeletalMeshes = true,
            bool includeStaticMeshes = true,
            bool forceVulkanMeshPick = false)
        {
            if (!GlobalPhysics.Current.RaycastsEnabled)
                return RayCastHit.Miss;
            if (_graph == null)
                return RayCastHit.Miss;

            // Editor selection needs per-triangle mesh hits; Jolt bodies are often
            // box/capsule/convex and miss render-mesh detail.
            if (!forceVulkanMeshPick && GlobalPhysics.Current.PickBackend == ScenePickBackend.Jolt)
                return RayCastJolt(start, end, ignoreNodes, ignoreSubtrees, includeSkeletalMeshes, includeStaticMeshes);

            if (!EnsureInit())
                return RayCastHit.Miss;

            Vector3 dir = end - start;
            float maxDist = dir.Length;
            if (maxDist <= 1e-4f)
                return RayCastHit.Miss;
            dir /= maxDist;

            lock (_gate)
            {
                if (_structureDirty)
                    RebuildInstanceListUnlocked();
                else
                    RefreshTransformsUnlocked();

                _gpuCollidables.Clear();
                // Skeletal bind-pose BVH is often crumpled at the origin (Tripo/Assimp); GPU
                // triangle pick against it never hits the drawn skinned mesh. Test skeletal on
                // CPU/GPU-skinned positions only; keep Vulkan compute for static meshes.
                _skeletalCollidables.Clear();
                for (int i = 0; i < _instances.Count; i++)
                {
                    PickInstance inst = _instances[i];
                    if (!includeSkeletalMeshes && inst.Comp is SkeletalMeshComponent)
                        continue;
                    if (!includeStaticMeshes && IsStaticPickNode(inst))
                        continue;
                    if (IsOmittedPick(inst))
                        continue;
                    if (GameGraph.IsIgnoredComponent(inst.Comp, ignoreNodes, ignoreSubtrees))
                        continue;
                    if (!GameMaths.RayAABBIntersect(start, dir, inst.WorldAABB, out float tAabb) || tAabb > maxDist)
                        continue;

                    var col = new Collidable
                    {
                        Node = inst.Node,
                        Comp = inst.Comp,
                        Mesh = inst.Mesh,
                        RegistryId = inst.RegistryId,
                        TAABB = tAabb,
                        World = inst.World,
                        InvWorld = inst.InvWorld
                    };
                    if (inst.Comp is SkeletalMeshComponent)
                        _skeletalCollidables.Add(col);
                    else
                        _gpuCollidables.Add(col);
                }

                RayCastHit best = RayCastHit.Miss;
                best.Distance = float.MaxValue;

                if (_gpuCollidables.Count > 0)
                {
                    _gpuCollidables.Sort((a, b) => a.TAABB.CompareTo(b.TAABB));
                    GroupCollidablesByMesh(_gpuCollidables);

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
                                if (!_idToComponent.TryGetValue(nid, out var hitComp))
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

                    // CPU MeshBVH fallback when GPU miss/fail but AABB candidates exist
                    // (procedural primitives / sparse scenes / suspended TraceRays).
                    if (!best.Hit)
                        best = RayCastCpuFallback(_gpuCollidables, start, dir, maxDist);
                }

                // Always posed-triangle test skeletal candidates (bind BVH is not drawable space).
                if (_skeletalCollidables.Count > 0)
                {
                    RayCastHit skHit = RayCastCpuFallback(_skeletalCollidables, start, dir, maxDist);
                    if (skHit.Hit && skHit.Distance < best.Distance)
                        best = skHit;
                }

                return best.Hit ? best : RayCastHit.Miss;
            }
        }

        private static RayCastHit RayCastCpuFallback(
            List<Collidable> collidables,
            Vector3 start,
            Vector3 dir,
            float maxDist)
        {
            // Scene GPU pick tests bind-pose BVH; skinned chars need CPU posed tris.
            // IntersectComponent is gated by AllowCpuMeshPick (off for the GPU path) —
            // enable only for this fallback so skeletal editor clicks actually hit.
            bool prevCpu = MeshPickUtility.AllowCpuMeshPick;
            MeshPickUtility.AllowCpuMeshPick = true;
            RayCastHit best = RayCastHit.Miss;
            best.Distance = float.MaxValue;
            try
            {
                for (int i = 0; i < collidables.Count; i++)
                {
                    Collidable c = collidables[i];
                    RayCastHit hit = MeshPickUtility.IntersectComponent(c.Comp, start, dir, maxDist);
                    if (!hit.Hit || hit.Distance >= best.Distance)
                        continue;
                    best = hit;
                }
            }
            finally
            {
                MeshPickUtility.AllowCpuMeshPick = prevCpu;
            }
            return best;
        }

        /// <summary>
        /// Jolt NarrowPhaseQuery closest-hit cast against play-mode physics bodies.
        /// Miss when not Playing / no PhysicsSystem. Editor gizmos still use Vulkan
        /// <see cref="PickSpecificMesh"/>.
        /// </summary>
        private RayCastHit RayCastJolt(
            Vector3 start,
            Vector3 end,
            IReadOnlyCollection<GraphNode>? ignoreNodes,
            bool ignoreSubtrees,
            bool includeSkeletalMeshes,
            bool includeStaticMeshes)
        {
            PhysicsSystem? physics = _graph?.PhysicsSystem;
            if (physics == null || _graph == null)
                return RayCastHit.Miss;

            Vector3 delta = end - start;
            float maxDist = delta.Length;
            if (maxDist <= 1e-4f)
                return RayCastHit.Miss;

            lock (_gate)
            {
                _joltBodyFilter.Configure(_graph, ignoreNodes, ignoreSubtrees, includeStaticMeshes, includeSkeletalMeshes);

                NarrowPhaseQuery query = physics.NarrowPhaseQuery;
                if (!PhysicsJolt.CastRay(
                        query,
                        start,
                        delta,
                        out RayCastResult hit,
                        _joltBpFilter,
                        _joltObjFilter,
                        _joltBodyFilter))
                    return RayCastHit.Miss;

                float t = hit.Fraction * maxDist;
                if (t < 0f || t > maxDist)
                    return RayCastHit.Miss;

                Vector3 pos = start + delta * hit.Fraction;
                Vector3 normal = Vector3.Zero;
                GraphNode? hitNode = null;
                NodeComponent? hitComp = null;

                if (_graph.TryGetNodeFromBody(hit.BodyID, out GraphNode node))
                {
                    hitNode = node;
                    hitComp = FirstMeshComponent(node);
                }

                BodyLockInterface locks = physics.BodyLockInterface;
                locks.LockRead(in hit.BodyID, out BodyLockRead bodyLock);
                try
                {
                    if (bodyLock.Succeeded)
                    {
                        var sub = new SubShapeID(hit.subShapeID2);
                        var hitPos = new System.Numerics.Vector3(pos.X, pos.Y, pos.Z);
                        System.Numerics.Vector3 n = bodyLock.Body.GetWorldSpaceSurfaceNormal(in sub, in hitPos);
                        normal = new Vector3(n.X, n.Y, n.Z);
                        if (Vector3.Dot(normal, delta) > 0f)
                            normal = -normal;
                    }
                }
                finally
                {
                    locks.UnlockRead(ref bodyLock);
                }

                return new RayCastHit
                {
                    Hit = true,
                    Distance = t,
                    Position = pos,
                    Normal = normal,
                    HitNode = hitNode,
                    HitComponent = hitComp
                };
            }
        }

        private static NodeComponent? FirstMeshComponent(GraphNode node)
        {
            foreach (var c in node.Components)
            {
                if (!c.IsEnabled) continue;
                if (c is StaticMeshComponent or SkeletalMeshComponent)
                    return c;
            }
            return null;
        }

        /// <summary>
        /// True when this pick instance belongs to a physics-static node
        /// (<see cref="GraphNode.IsStatic"/> on the mesh owner / pick root).
        /// </summary>
        private static bool IsOmittedPick(in PickInstance inst)
        {
            if (inst.Node != null && inst.Node.IsOmittedFromScenePick)
                return true;
            GraphNode? owner = inst.Comp.Owner;
            return owner != null && owner.IsOmittedFromScenePick;
        }

        private static bool IsStaticPickNode(in PickInstance inst)
        {
            GraphNode? n = inst.Comp.Owner ?? inst.Node;
            if (n == null)
                return false;
            GraphNode pickRoot = MeshPickUtility.GetPickRoot(inst.Comp);
            return pickRoot.IsStatic || n.IsStatic;
        }

        public RayCastHit[] RayCastBatch(
            Vector3[] starts,
            Vector3[] ends,
            IReadOnlyCollection<GraphNode>? ignoreNodes = null,
            bool ignoreSubtrees = true,
            bool includeSkeletalMeshes = true,
            bool includeStaticMeshes = true,
            bool forceVulkanMeshPick = false)
        {
            int rayCount = starts?.Length ?? 0;
            var results = new RayCastHit[rayCount];
            if (rayCount == 0)
                return results;
            if (!GlobalPhysics.Current.RaycastsEnabled)
            {
                for (int i = 0; i < rayCount; i++)
                    results[i] = RayCastHit.Miss;
                return results;
            }

            // Jolt has no multi-ray compute path — only use it for small gameplay batches.
            bool useJolt = !forceVulkanMeshPick
                && GlobalPhysics.Current.PickBackend == ScenePickBackend.Jolt;
            if (useJolt)
            {
                for (int i = 0; i < rayCount; i++)
                    results[i] = RayCast(starts![i], ends[i], ignoreNodes, ignoreSubtrees,
                        includeSkeletalMeshes, includeStaticMeshes, forceVulkanMeshPick: false);
                return results;
            }

            if (_graph == null || !EnsureInit())
            {
                for (int i = 0; i < rayCount; i++)
                    results[i] = RayCastHit.Miss;
                return results;
            }

            lock (_gate)
            {
                if (_structureDirty)
                    RebuildInstanceListUnlocked();
                else
                    RefreshTransformsUnlocked();

                _gpuCollidables.Clear();
                for (int i = 0; i < _instances.Count; i++)
                {
                    PickInstance inst = _instances[i];
                    if (!includeSkeletalMeshes && inst.Comp is SkeletalMeshComponent)
                        continue;
                    if (!includeStaticMeshes && IsStaticPickNode(inst))
                        continue;
                    if (IsOmittedPick(inst))
                        continue;
                    if (GameGraph.IsIgnoredComponent(inst.Comp, ignoreNodes, ignoreSubtrees))
                        continue;

                    _gpuCollidables.Add(new Collidable
                    {
                        Node = inst.Node,
                        Comp = inst.Comp,
                        Mesh = inst.Mesh,
                        RegistryId = inst.RegistryId,
                        TAABB = 0f,
                        World = inst.World,
                        InvWorld = inst.InvWorld
                    });
                }

                if (_gpuCollidables.Count == 0)
                {
                    for (int i = 0; i < rayCount; i++)
                        results[i] = RayCastHit.Miss;
                    return results;
                }

                _gpuCollidables.Sort((a, b) => a.Mesh.MeshId.CompareTo(b.Mesh.MeshId));
                GroupCollidablesByMesh(_gpuCollidables);

                EnsureBatchCapacity(Math.Min(rayCount, MaxBatchRays));

                for (int rBase = 0; rBase < rayCount; rBase += MaxBatchRays)
                {
                    int rCount = Math.Min(rayCount - rBase, MaxBatchRays);

                    for (int i = 0; i < rCount; i++)
                    {
                        Vector3 s = starts![rBase + i];
                        Vector3 e = ends[rBase + i];
                        Vector3 dir = e - s;
                        float dist = dir.Length;
                        _batchStartsHost[i] = new Vector4(s, 1f);
                        if (dist > 1e-4f)
                        {
                            dir /= dist;
                            _batchDirsHost[i] = new Vector4(dir, 0f);
                            _batchMaxDistHost[i] = dist;
                        }
                        else
                        {
                            _batchDirsHost[i] = Vector4.Zero;
                            _batchMaxDistHost[i] = 0f;
                        }
                        _batchResHost[i] = MissT;
                        _batchNodeHost[i] = -1;
                        _batchNormalHost[i] = Vector4.Zero;
                    }

                    WriteBuffer(_batchStartBuf!, _batchStartsHost.AsSpan(0, rCount));
                    WriteBuffer(_batchDirBuf!, _batchDirsHost.AsSpan(0, rCount));
                    WriteBuffer(_batchResBuf!, _batchResHost.AsSpan(0, rCount));
                    WriteBuffer(_batchNodeBuf!, _batchNodeHost.AsSpan(0, rCount));
                    WriteBuffer(_batchNormalBuf!, _batchNormalHost.AsSpan(0, rCount));

                    foreach (var bucket in _meshBuckets)
                    {
                        if (bucket.Count == 0) continue;
                        var meshGpu = GetOrCreateMeshGpu(bucket[0].Mesh);
                        if (meshGpu == null) continue;

                        for (int i = 0; i < bucket.Count; i += MaxInsts)
                        {
                            int count = Math.Min(bucket.Count - i, MaxInsts);
                            if (!DispatchBatchBucket(meshGpu, bucket, i, count, rCount))
                                continue;
                        }
                    }

                    ReadBuffer(_batchResBuf!, _batchResHost.AsSpan(0, rCount));
                    ReadBuffer(_batchNodeBuf!, _batchNodeHost.AsSpan(0, rCount));
                    ReadBuffer(_batchNormalBuf!, _batchNormalHost.AsSpan(0, rCount));

                    for (int i = 0; i < rCount; i++)
                    {
                        float t = _batchResHost[i];
                        int nid = _batchNodeHost[i];
                        float maxDist = _batchMaxDistHost[i];
                        if (nid < 0 || maxDist <= 1e-4f || t >= maxDist || t >= MissT * 0.5f)
                        {
                            results[rBase + i] = RayCastHit.Miss;
                            continue;
                        }

                        if (!_idToComponent.TryGetValue(nid, out var hitComp))
                        {
                            results[rBase + i] = RayCastHit.Miss;
                            continue;
                        }

                        Vector3 origin = _batchStartsHost[i].Xyz;
                        Vector3 dir = _batchDirsHost[i].Xyz;
                        results[rBase + i] = new RayCastHit
                        {
                            Hit = true,
                            Distance = t,
                            Position = origin + dir * t,
                            Normal = _batchNormalHost[i].Xyz,
                            HitNode = MeshPickUtility.ResolveSelectionNode(hitComp),
                            HitComponent = hitComp
                        };
                    }
                }
            }

            return results;
        }

        /// <summary>
        /// Editor gizmo / tool pick against an explicit mesh + world matrix.
        /// Do not call during play.
        /// </summary>
        public RayCastHit PickSpecificMesh(Mesh mesh, Matrix4 world, Vector3 start, Vector3 end)
        {
            if (!GlobalPhysics.Current.RaycastsEnabled)
                return RayCastHit.Miss;
            if (!EnsureInit() || mesh == null)
                return RayCastHit.Miss;

            Vector3 dir = end - start;
            float maxDist = dir.Length;
            if (maxDist <= 1e-4f)
                return RayCastHit.Miss;
            dir /= maxDist;

            lock (_gate)
            {
                var meshGpu = GetOrCreateMeshGpu(mesh);
                if (meshGpu == null)
                    return RayCastHit.Miss;

                Matrix4 inv;
                try { inv = Matrix4.Invert(world); }
                catch { return RayCastHit.Miss; }

                const int regId = 1;
                EnsureInstanceCapacity(1);
                _hostInst[0] = new GPUInstance
                {
                    WorldMatrix = world,
                    InvWorldMatrix = inv,
                    NodeId = regId
                };
                WriteBuffer(_instBuffer!, _hostInst.AsSpan(0, 1));

                var push = new SinglePush
                {
                    RayStart = new Vector4(start, 1f),
                    RayDir = new Vector4(dir, 0f),
                    VertexStride = Vertex.SizeInBytes / sizeof(float),
                    VertexCount = meshGpu.Mesh.Vertices.Length,
                    TriCount = meshGpu.TriangleCount,
                    InstanceCount = 1
                };

                if (!DispatchSingle(meshGpu, push))
                    return RayCastHit.Miss;

                float t = _outTScratch[0];
                int nid = _outNodeScratch[0];
                if (nid < 0 || t >= maxDist || t >= MissT * 0.5f)
                    return RayCastHit.Miss;

                return new RayCastHit
                {
                    Hit = true,
                    Distance = t,
                    Position = start + dir * t
                };
            }
        }

        public void PreloadNode(GraphNode node)
        {
            if (!EnsureInit()) return;
            lock (_gate)
            {
                void Walk(GraphNode n)
                {
                    foreach (var c in n.Components)
                    {
                        Mesh? m = c is StaticMeshComponent sm ? sm.Mesh
                            : c is SkeletalMeshComponent sk ? sk.Mesh : null;
                        if (m != null)
                            GetOrCreateMeshGpu(m);
                    }
                    foreach (var child in n.Children)
                    {
                        if (child is GraphNode gn)
                            Walk(gn);
                    }
                }
                Walk(node);
            }
        }

        public void PreloadReady()
        {
            if (_graph == null || !EnsureInit()) return;
            lock (_gate)
            {
                foreach (var root in _graph.Roots)
                {
                    if (root != null)
                        PreloadNode(root);
                }
                _structureDirty = true;
            }
        }

        private void RebuildInstanceListUnlocked()
        {
            _instances.Clear();
            _idToComponent.Clear();
            _nextInstanceId = 1;
            if (_graph == null)
            {
                _structureDirty = false;
                return;
            }

            foreach (var root in _graph.Roots)
                CollectPickablesRecursive(root);

            _structureDirty = false;
        }

        private void CollectPickablesRecursive(GraphNode node)
        {
            if (!GraphNode.IsEffectivelyVisible(node))
                return;
            if (node.OmitFromScenePick)
                return;
            if (node.IsEditorTransient && node.Name is not null
                && (node.Name.StartsWith("Gizmo_", StringComparison.Ordinal)
                    || node.Name is "Translation Gizmo" or "Rotation Gizmo" or "Editor Camera"))
            {
                // Scene pick skips editor gizmos / camera; use PickSpecificMesh instead.
            }
            else
            {
                foreach (var c in node.Components)
                {
                    if (!c.IsEnabled) continue;
                    Mesh? mesh = null;
                    if (c is StaticMeshComponent sm) mesh = sm.Mesh;
                    else if (c is SkeletalMeshComponent sk)
                    {
                        // ModelRoot + bone links — same space as OnRender / skinning.comp.
                        MeshPickUtility.EnsurePickSetup(sk);
                        mesh = sk.Mesh;
                    }
                    if (mesh?.Vertices == null || mesh.Indices == null || mesh.Indices.Length < 3)
                        continue;

                    GetOrCreateMeshGpu(mesh);
                    // Skeletal draws with ModelRoot.WorldMatrix (skinned model-root space),
                    // not the mesh leaf Owner matrix — Owner often sits under Armature.
                    Matrix4 world = MeshPickUtility.GetPickWorldMatrix(c);
                    // Prefer a validated inverse — garbage Invert() at large world poses
                    // makes local-space GPU rays miss while the mesh still draws.
                    if (!MeshPickUtility.TryInvertWorld(world, out Matrix4 inv))
                        inv = Matrix4.Identity;

                    // Static: LocalAABB×Owner. Skeletal: posed/bone union (bind LocalAABB alone
                    // often crumples to the feet and drops pick + frustum when feet leave view).
                    BoundingBox aabb = c is SkeletalMeshComponent skBounds
                        ? MeshPickUtility.ComputeApproxWorldBoundsFromBones(skBounds, mesh)
                        : mesh.LocalAABB.Transform(world);
                    if (c is SkeletalMeshComponent)
                        c.WorldAABB = aabb;

                    int id = _nextInstanceId++;
                    _idToComponent[id] = c;
                    _instances.Add(new PickInstance
                    {
                        Comp = c,
                        Node = node,
                        Mesh = mesh,
                        RegistryId = id,
                        WorldAABB = aabb,
                        World = world,
                        InvWorld = inv
                    });
                }
            }

            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    CollectPickablesRecursive(gn);
            }
        }

        private void RefreshTransformsUnlocked()
        {
            for (int i = 0; i < _instances.Count; i++)
            {
                PickInstance inst = _instances[i];
                if (inst.Comp is SkeletalMeshComponent sk)
                    MeshPickUtility.EnsurePickSetup(sk);
                Matrix4 world = MeshPickUtility.GetPickWorldMatrix(inst.Comp);
                if (!MeshPickUtility.TryInvertWorld(world, out Matrix4 inv))
                    inv = Matrix4.Identity;

                BoundingBox aabb = inst.Comp is SkeletalMeshComponent skBounds
                    ? MeshPickUtility.ComputeApproxWorldBoundsFromBones(skBounds, inst.Mesh)
                    : inst.Mesh.LocalAABB.Transform(world);
                if (inst.Comp is SkeletalMeshComponent)
                    inst.Comp.WorldAABB = aabb;

                inst.World = world;
                inst.InvWorld = inv;
                inst.WorldAABB = aabb;
                _instances[i] = inst;
            }
        }

        private bool DispatchSingleBucket(
            MeshGpu meshGpu,
            List<Collidable> bucket,
            int startIndex,
            int count,
            Vector3 rayStart,
            Vector3 rayDir)
        {
            EnsureInstanceCapacity(count);
            for (int i = 0; i < count; i++)
            {
                Collidable c = bucket[startIndex + i];
                _hostInst[i] = new GPUInstance
                {
                    WorldMatrix = c.World,
                    InvWorldMatrix = c.InvWorld,
                    NodeId = c.RegistryId
                };
            }
            WriteBuffer(_instBuffer!, _hostInst.AsSpan(0, count));

            var push = new SinglePush
            {
                RayStart = new Vector4(rayStart, 1f),
                RayDir = new Vector4(rayDir, 0f),
                VertexStride = Vertex.SizeInBytes / sizeof(float),
                VertexCount = meshGpu.Mesh.Vertices.Length,
                TriCount = meshGpu.TriangleCount,
                InstanceCount = count
            };
            return DispatchSingle(meshGpu, push);
        }

        private bool DispatchSingle(MeshGpu meshGpu, SinglePush push)
        {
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

            var set = _singleSet!;
            _api!.UpdateDescriptorSet(set, writes);

            uint groups = ((uint)push.InstanceCount + 63u) / 64u;
            SinglePush* pPush = stackalloc SinglePush[1];
            *pPush = push;
            IntPtr pushPtr = (IntPtr)pPush;
            // After Shift+Esc, RT/BLAS may still be rebuilding — one-time pick submits during
            // that window DeviceLost the queue. Skip until TraceRays is allowed again.
            if (VulkanRTManager.Current is { IsTraceSuspendedForReload: true })
                return false;

            try
            {
                _api.ExecuteComputeAndWait(cmd =>
                {
                    cmd.BindComputePipeline(_singlePipeline!);
                    cmd.BindDescriptorSets(PipelineBindPoint.Compute, _singlePipeline!, 0, new[] { set });
                    cmd.PushConstants(ShaderStage.Compute, 0, (uint)sizeof(SinglePush), pushPtr.ToPointer());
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
                Console.WriteLine($"[ScenePickSystem] Dispatch failed: {ex.Message}");
                return false;
            }

            ReadBuffer(_outTBuffer!, _outTScratch.AsSpan(0, push.InstanceCount));
            ReadBuffer(_outNodeBuffer!, _outNodeScratch.AsSpan(0, push.InstanceCount));
            return true;
        }

        private bool DispatchBatchBucket(
            MeshGpu meshGpu,
            List<Collidable> bucket,
            int startIndex,
            int count,
            int rayCount)
        {
            EnsureInstanceCapacity(count);
            for (int i = 0; i < count; i++)
            {
                Collidable c = bucket[startIndex + i];
                _hostInst[i] = new GPUInstance
                {
                    WorldMatrix = c.World,
                    InvWorldMatrix = c.InvWorld,
                    NodeId = c.RegistryId
                };
            }
            WriteBuffer(_instBuffer!, _hostInst.AsSpan(0, count));

            var push = new BatchPush
            {
                RayCount = rayCount,
                VertexStride = Vertex.SizeInBytes / sizeof(float),
                VertexCount = meshGpu.Mesh.Vertices.Length,
                TriCount = meshGpu.TriangleCount,
                InstanceCount = count
            };
            return DispatchBatch(meshGpu, push);
        }

        private bool DispatchBatch(MeshGpu meshGpu, BatchPush push)
        {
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

            var set = _batchSet!;
            _api!.UpdateDescriptorSet(set, writes);

            if (VulkanRTManager.Current is { IsTraceSuspendedForReload: true })
                return false;

            uint groups = ((uint)push.RayCount + 63u) / 64u;
            BatchPush* pPush = stackalloc BatchPush[1];
            *pPush = push;
            IntPtr pushPtr = (IntPtr)pPush;
            try
            {
                _api.ExecuteComputeAndWait(cmd =>
                {
                    cmd.BindComputePipeline(_batchPipeline!);
                    cmd.BindDescriptorSets(PipelineBindPoint.Compute, _batchPipeline!, 0, new[] { set });
                    cmd.PushConstants(ShaderStage.Compute, 0, (uint)sizeof(BatchPush), pushPtr.ToPointer());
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
                Console.WriteLine($"[ScenePickSystem] Batch dispatch failed: {ex.Message}");
                return false;
            }

            return true;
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
                {
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[ScenePickSystem] Requires Vulkan graphics backend.");
                    return false;
                }

                _api = Gfx.API;

                byte[] singleSpv = VulkanShaderCompiler.LoadShaderBytes("scene_pick.comp.spv");
                byte[] batchSpv = VulkanShaderCompiler.LoadShaderBytes("scene_pick_batch.comp.spv");
                if (singleSpv == null || singleSpv.Length == 0 || batchSpv == null || batchSpv.Length == 0)
                {
                    Console.WriteLine("[ScenePickSystem] Missing scene_pick shader SPIR-V.");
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
                    // One reused set per pipeline — Allocate once at init, UpdateDescriptorSet per cast.
                    MaxSets = 8,
                    FreeIndividualSets = false,
                    PoolSizes = new[]
                    {
                        new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, Count = 128 }
                    }
                });
                _singleSet = _pool.Allocate(_singleLayout);
                _batchSet = _pool.Allocate(_batchLayout);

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
                EnsureBatchCapacity(MaxBatchRays);
                _isInitialized = true;
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[ScenePickSystem] Initialized (Vulkan compute batch + single, fence sync).");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ScenePickSystem] Init failed: {ex.Message}");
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

        private void EnsureBatchCapacity(int count)
        {
            if (_batchStartBuf != null && count <= _batchCapacity)
                return;

            int newCap = Math.Max(count, Math.Max(MaxBatchRays, _batchCapacity * 2));
            _batchStartBuf?.Dispose();
            _batchDirBuf?.Dispose();
            _batchResBuf?.Dispose();
            _batchNodeBuf?.Dispose();
            _batchNormalBuf?.Dispose();

            _batchStartBuf = CreateHostStorage((ulong)(sizeof(Vector4) * newCap));
            _batchDirBuf = CreateHostStorage((ulong)(sizeof(Vector4) * newCap));
            _batchResBuf = CreateHostStorage((ulong)(sizeof(float) * newCap));
            _batchNodeBuf = CreateHostStorage((ulong)(sizeof(int) * newCap));
            _batchNormalBuf = CreateHostStorage((ulong)(sizeof(Vector4) * newCap));
            _batchStartsHost = new Vector4[newCap];
            _batchDirsHost = new Vector4[newCap];
            _batchResHost = new float[newCap];
            _batchNodeHost = new int[newCap];
            _batchNormalHost = new Vector4[newCap];
            _batchMaxDistHost = new float[newCap];
            _batchCapacity = newCap;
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
            if (mesh.Vertices == null || mesh.Indices == null || mesh.Indices.Length < 3)
                return null;

            if (_meshBuffers.TryGetValue(mesh.MeshId, out var existing))
            {
                // Geometry changed (e.g. lightmap unwrap) but MeshId stayed the same.
                if (existing.SourceVertexCount == mesh.Vertices.Length
                    && existing.SourceIndexCount == mesh.Indices.Length)
                    return existing;

                existing.VertexBuffer.Dispose();
                existing.IndexBuffer.Dispose();
                existing.BvhBuffer.Dispose();
                existing.TriIndexBuffer.Dispose();
                _meshBuffers.Remove(mesh.MeshId);
                // Force CPU BLAS rebuild — stale FlatBVH after unwrap fails EnsureBVH early.
                mesh.ReplaceGeometry(mesh.Vertices, mesh.Indices);
            }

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
                    TriangleCount = mesh.Indices.Length / 3,
                    SourceVertexCount = mesh.Vertices.Length,
                    SourceIndexCount = mesh.Indices.Length
                };
                _meshBuffers[mesh.MeshId] = gpu;
                return gpu;
            }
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

        private void WriteBuffer<T>(GPUBuffer buffer, Span<T> data) where T : unmanaged
        {
            if (data.IsEmpty) return;
            fixed (T* p = data)
                buffer.Write(0, p, (ulong)(sizeof(T) * data.Length));
        }

        private void ReadBuffer<T>(GPUBuffer buffer, Span<T> dest) where T : unmanaged
        {
            if (dest.IsEmpty) return;
            void* mapped = buffer.MappedData;
            if (mapped == null) return;
            fixed (T* p = dest)
                Buffer.MemoryCopy(mapped, p, sizeof(T) * dest.Length, sizeof(T) * dest.Length);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_gate)
            {
                DisposeMeshBuffersUnlocked();
                _instBuffer?.Dispose();
                _outTBuffer?.Dispose();
                _outNodeBuffer?.Dispose();
                _batchStartBuf?.Dispose();
                _batchDirBuf?.Dispose();
                _batchResBuf?.Dispose();
                _batchNodeBuf?.Dispose();
                _batchNormalBuf?.Dispose();
                _batchCapacity = 0;
                _pool?.Dispose();
                _singlePipeline?.Dispose();
                _batchPipeline?.Dispose();
                _singleLayout?.Dispose();
                _batchLayout?.Dispose();
                _singleCs?.Dispose();
                _batchCs?.Dispose();
                _joltBpFilter.Dispose();
                _joltObjFilter.Dispose();
                _joltBodyFilter.Dispose();
                _instances.Clear();
                _idToComponent.Clear();
                _isInitialized = false;
            }
        }

        private sealed class AcceptAllBroadPhaseFilter : BroadPhaseLayerFilter
        {
            protected override bool ShouldCollide(BroadPhaseLayer layer) => true;
        }

        private sealed class AcceptAllObjectLayerFilter : ObjectLayerFilter
        {
            protected override bool ShouldCollide(ObjectLayer layer) => true;
        }

        private sealed class ScenePickBodyFilter : BodyFilter
        {
            private GameGraph? _graph;
            private IReadOnlyCollection<GraphNode>? _ignoreNodes;
            private bool _ignoreSubtrees = true;
            private bool _includeStaticMeshes = true;
            private bool _includeSkeletalMeshes = true;

            public void Configure(
                GameGraph graph,
                IReadOnlyCollection<GraphNode>? ignoreNodes,
                bool ignoreSubtrees,
                bool includeStaticMeshes,
                bool includeSkeletalMeshes)
            {
                _graph = graph;
                _ignoreNodes = ignoreNodes;
                _ignoreSubtrees = ignoreSubtrees;
                _includeStaticMeshes = includeStaticMeshes;
                _includeSkeletalMeshes = includeSkeletalMeshes;
            }

            protected override bool ShouldCollide(BodyID bodyID)
            {
                if (_graph == null)
                    return true;
                if (!_graph.TryGetNodeFromBody(bodyID, out GraphNode node))
                    return true;

                if (node.IsOmittedFromScenePick)
                    return false;

                // When IncludeStaticMeshes is false, skip non-hover statics (legacy). InteractionAim
                // includes statics so crate/wall tri-meshes can occlude items inside/behind them;
                // NodeInteractionSystem only promotes IsAimHoverTarget hits to CurrentTarget.
                if (!_includeStaticMeshes && node.IsStatic && !node.IsAimHoverTarget)
                    return false;

                if (!_includeSkeletalMeshes && HasSkeletalMesh(node) && !HasStaticMesh(node))
                    return false;

                if (_ignoreNodes != null && _ignoreNodes.Count > 0)
                {
                    if (IsIgnoredNode(node, _ignoreNodes, _ignoreSubtrees))
                        return false;
                }

                return true;
            }

            protected override bool ShouldCollideLocked(Body body) => ShouldCollide(body.ID);

            private static bool HasSkeletalMesh(GraphNode node)
            {
                foreach (var c in node.Components)
                {
                    if (c.IsEnabled && c is SkeletalMeshComponent)
                        return true;
                }
                return false;
            }

            private static bool HasStaticMesh(GraphNode node)
            {
                foreach (var c in node.Components)
                {
                    if (c.IsEnabled && c is StaticMeshComponent)
                        return true;
                }
                return false;
            }

            private static bool IsIgnoredNode(
                GraphNode node,
                IReadOnlyCollection<GraphNode> ignore,
                bool ignoreSubtrees)
            {
                if (Contains(ignore, node))
                    return true;
                if (!ignoreSubtrees)
                    return false;
                for (GraphNode? p = node.Parent as GraphNode; p != null; p = p.Parent as GraphNode)
                {
                    if (Contains(ignore, p))
                        return true;
                }
                return false;
            }

            private static bool Contains(IReadOnlyCollection<GraphNode> set, GraphNode node)
            {
                if (set is HashSet<GraphNode> hash)
                    return hash.Contains(node);
                foreach (var n in set)
                {
                    if (ReferenceEquals(n, node))
                        return true;
                }
                return false;
            }
        }
    }
}
