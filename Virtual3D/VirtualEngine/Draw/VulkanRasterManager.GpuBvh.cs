using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Core;
using Virtual3D.Graphics.Vulkan;
using Virtual3D.Vulkan;
using CommandBuffer = Silk.NET.Vulkan.CommandBuffer;
using DescriptorSetLayout = Silk.NET.Vulkan.DescriptorSetLayout;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        private const int BvhWaveSize = 32;
        // 128 seeds left a 10k-leaf tree on four warps, so node fetches waited on
        // each other. A wider frontier keeps the same bytes in flight together.
        private const int BvhMaxWaveSeeds = 4096;

        private Pipeline _bvhCullPipeline;
        private PipelineLayout _bvhCullPipelineLayout;
        private DescriptorSetLayout _bvhCullDescriptorSetLayout;
        private readonly DescriptorSet[] _bvhCullDescriptorSets = new DescriptorSet[2];
        private Virtual3D.Graphics.PipelineState _halBvhCullPipeline = null!;

        // Permanent / shared forests (not ping-ponged) — static range uploaded once per static topology.
        private Virtual3D.Graphics.GPUBuffer? _bvhNodeBuffer;
        private Virtual3D.Graphics.GPUBuffer? _bvhLeafBuffer;
        private Virtual3D.Graphics.GPUBuffer? _bvhSrcInstanceBuffer;
        private Virtual3D.Graphics.GPUBuffer? _bvhSeedBuffer;
        private Virtual3D.Graphics.GPUBuffer? _bvhConeBuffer;
        private Virtual3D.Graphics.GPUBuffer? _bvhCullParamsBuffer;

        // Per-frame write targets for cull output (view 0 = main camera).
        private Virtual3D.Graphics.GPUBuffer?[] _bvhIndirectBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        private Virtual3D.Graphics.GPUBuffer?[] _bvhCountBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        private Virtual3D.Graphics.GPUBuffer?[] _bvhCountReadbackBuffers = new Virtual3D.Graphics.GPUBuffer?[2];

        // Phase 2: per-cascade cull outputs [frame, cascade] — BVH nodes stay bound/hot.
        private Virtual3D.Graphics.GPUBuffer?[,]? _bvhCascadeIndirectBuffers; // [2,4]
        private Virtual3D.Graphics.GPUBuffer?[,]? _bvhCascadeCountBuffers;
        private Virtual3D.Graphics.GPUBuffer?[,]? _bvhCascadeCulledBuffers;
        private readonly DescriptorSet[] _bvhCascadeCullSets = new DescriptorSet[GameRenderer.DirectionalCascadeCount];

        // Phase 3 — material/mesh radix sort.
        // Two descriptor sets per frame (A→B and B→A): Vulkan forbids updating a set
        // after it has been used in the same command buffer without UPDATE_AFTER_BIND.
        private Virtual3D.Graphics.PipelineState _halBvhSortPipeline = null!;
        private Pipeline _bvhSortPipeline;
        private PipelineLayout _bvhSortPipelineLayout;
        private DescriptorSetLayout _bvhSortDescriptorSetLayout;
        private readonly DescriptorSet[] _bvhSortSetsAtoB = new DescriptorSet[2];
        private readonly DescriptorSet[] _bvhSortSetsBtoA = new DescriptorSet[2];
        private Virtual3D.Graphics.GPUBuffer?[] _bvhSortIndirectPing = new Virtual3D.Graphics.GPUBuffer?[2];
        private Virtual3D.Graphics.GPUBuffer?[] _bvhSortHistBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        private Virtual3D.Graphics.GPUBuffer?[] _bvhSortCulledPing = new Virtual3D.Graphics.GPUBuffer?[2];
        private bool _bvhSortReady;

        // Collapse same-mesh instanceCount=1 draws into multi-instance draws (Bench grids).
        private Virtual3D.Graphics.PipelineState _halBvhMergePipeline = null!;
        private Pipeline _bvhMergePipeline;
        private PipelineLayout _bvhMergePipelineLayout;
        private DescriptorSetLayout _bvhMergeDescriptorSetLayout;
        private readonly DescriptorSet[] _bvhMergeSets = new DescriptorSet[2];
        private bool _bvhMergeReady;

        private readonly List<GpuBvhNode> _bvhNodeScratch = new();
        private readonly List<GpuBvhLeafDraw> _bvhLeafScratch = new();
        private readonly List<BoundingBox> _bvhBoundsScratch = new();
        private readonly List<uint> _bvhLeafIndexScratch = new();
        private readonly List<uint> _bvhParentScratch = new();
        private readonly List<CulledInstanceData> _bvhSrcInstanceScratch = new();
        private readonly List<GpuBvhLeafDraw> _bvhOrderedLeafScratch = new();
        private readonly List<uint> _bvhSeedScratch = new();
        private readonly List<int> _bvhStaticInstScratch = new();
        private readonly List<int> _bvhDynInstScratch = new();
        private readonly List<BoundingBox> _bvhPartBoundsScratch = new();
        private readonly List<GpuBvhNode> _bvhPartNodeScratch = new();
        private readonly List<uint> _bvhPartLeafIndexScratch = new();
        private readonly List<uint> _bvhPartParentScratch = new();
        private readonly List<GpuBvhLeafDraw> _bvhPartLeafScratch = new();
        private readonly List<GpuBvhNormalCone> _bvhConeScratch = new();
        private readonly Frustum _bvhFrustum = new();

        private int[] _bvhLeafNodeByInstance = Array.Empty<int>();
        private int[] _bvhRefitVisitStamp = Array.Empty<int>();
        private int _bvhRefitStampCounter;
        private ulong _bvhStaticTopologyKey;
        private ulong _bvhDynTopologyKey;
        private bool _bvhHasTopology;
        private bool _bvhStaticGpuResident;
        private bool _bvhNodesGpuDirty = true;
        private bool _bvhLeavesGpuDirty = true;
        private bool _bvhSrcGpuDirty = true;
        private bool _bvhSeedsGpuDirty = true;
        private bool _bvhDynNodesGpuDirty = true;
        private bool _bvhConesGpuDirty = true;
        /// <summary>When true with static resident, only rewrite dynamic instance slots in src SSBO.</summary>
        private bool _bvhSrcPatchDynamicOnly;

        private int _bvhStaticNodeCount;
        private int _bvhStaticLeafCount;
        private uint _bvhRootIndex;
        private int _bvhNodeCount;
        private int _bvhLeafCount;
        private int _bvhMaxCommands;
        private int _bvhSeedCount;
        private bool _bvhCullReady;
        private bool _bvhUploadedThisFrame;
        // Set from the transform patch when a matrix actually changes. 0 = camera-only frame.
        private int _bvhStaticMatricesDirty;
        private int _bvhDynMatricesDirty;
        private int _bvhOutputsReadyMask;
        private int _bvhVisPoseGeneration;
        private int _bvhVisCacheMask;
        private bool _bvhIndirectTransferReady;
        private readonly ulong[] _bvhVisCacheKey = new ulong[2];
        private readonly ulong[] _bvhVisPendingKey = new ulong[2];
        private readonly int[] _bvhVisCacheConfirmed = new int[2];
        private readonly int[] _bvhVisPendingValid = new int[2];
        private Virtual3D.Graphics.GPUBuffer?[] _bvhVisCacheIndirect = new Virtual3D.Graphics.GPUBuffer?[2];
        private Virtual3D.Graphics.GPUBuffer?[] _bvhVisCacheCount = new Virtual3D.Graphics.GPUBuffer?[2];
        private Virtual3D.Graphics.GPUBuffer?[] _bvhVisCacheCulled = new Virtual3D.Graphics.GPUBuffer?[2];
        private uint _bvhLastRenderedCount;
        private int _bvhTotalMeshes;
        private GameRenderer.InstanceCullMode _bvhLastBuiltMode = (GameRenderer.InstanceCullMode)(-1);

        private static bool UseGpuBvhCullPath()
            => !UseCpuInstanceCullPath()
               && GameRenderer.CullMode == GameRenderer.InstanceCullMode.GpuBvhCull;

        private void InitGpuBvhCullPipeline()
        {
            if (_minimalToolPreview)
                return;

            try
            {
                string src = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "bvh_frustum_cull.comp");
                string spv = src + ".spv";
                if (!File.Exists(spv) || File.GetLastWriteTimeUtc(spv) < File.GetLastWriteTimeUtc(src))
                {
                    if (!VulkanShaderCompiler.CompileShader(src, spv, out string error))
                        throw new InvalidOperationException("bvh_frustum_cull.comp: " + error);
                }

                // 0–8 SSBO, 9 Hi-Z sampler, 10 vis-history SSBO
                const uint bindingCount = 11;
                var bindings = stackalloc DescriptorSetLayoutBinding[(int)bindingCount];
                for (uint i = 0; i < bindingCount; i++)
                {
                    bindings[i] = new DescriptorSetLayoutBinding
                    {
                        Binding = i,
                        DescriptorType = i == 9
                            ? DescriptorType.CombinedImageSampler
                            : DescriptorType.StorageBuffer,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.ComputeBit
                    };
                }
                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = bindingCount,
                    PBindings = bindings
                };
                _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _bvhCullDescriptorSetLayout);

                var pushRange = new PushConstantRange
                {
                    StageFlags = ShaderStageFlags.ComputeBit,
                    Offset = 0,
                    Size = (uint)sizeof(GpuBvhCullPushConstants)
                };
                var setLayout = _bvhCullDescriptorSetLayout;
                var plInfo = new PipelineLayoutCreateInfo
                {
                    SType = StructureType.PipelineLayoutCreateInfo,
                    SetLayoutCount = 1,
                    PSetLayouts = &setLayout,
                    PushConstantRangeCount = 1,
                    PPushConstantRanges = &pushRange
                };
                _vk.CreatePipelineLayout(_device, &plInfo, null, out _bvhCullPipelineLayout);

                _halBvhCullPipeline = CreateComputePipeline(
                    VulkanShaderCompiler.LoadShaderBytes("bvh_frustum_cull.comp.spv"),
                    new[] { _bvhCullDescriptorSetLayout },
                    new[]
                    {
                        new Virtual3D.Graphics.PushConstantRangeDesc
                        {
                            Stages = Virtual3D.Graphics.ShaderStage.Compute,
                            Offset = 0,
                            Size = (uint)sizeof(GpuBvhCullPushConstants)
                        }
                    });
                _bvhCullPipeline = ((PipelineStateVK)_halBvhCullPipeline).VkPipeline;

                var setLayouts = stackalloc DescriptorSetLayout[2]
                {
                    _bvhCullDescriptorSetLayout,
                    _bvhCullDescriptorSetLayout
                };
                var allocInfo = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 2,
                    PSetLayouts = setLayouts
                };
                fixed (DescriptorSet* sets = _bvhCullDescriptorSets)
                {
                    if (_vk.AllocateDescriptorSets(_device, &allocInfo, sets) != Result.Success)
                        throw new Exception("Failed to allocate BVH cull descriptor sets.");
                }

                // Shared forests: HostVisible|DeviceLocal so we can Write() without a staging cmd,
                // but they are permanent (not ping-pong) — static range uploaded only on static rebake.
                var sharedUsage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit;
                var sharedMem = MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
                EnsureBvhBuffer(ref _bvhNodeBuffer, 32 * 64, sharedUsage, "bvh.Nodes.Shared", sharedMem);
                EnsureBvhBuffer(ref _bvhLeafBuffer, 16 * 64, sharedUsage, "bvh.Leaves.Shared", sharedMem);
                EnsureBvhBuffer(ref _bvhSrcInstanceBuffer, (ulong)(64 * sizeof(CulledInstanceData)), sharedUsage, "bvh.Src.Shared", sharedMem);
                EnsureBvhBuffer(ref _bvhSeedBuffer, BvhMaxWaveSeeds * 4ul, sharedUsage, "bvh.Seeds.Shared", sharedMem);
                EnsureBvhBuffer(ref _bvhConeBuffer, 16 * 64, sharedUsage, "bvh.Cones.Shared", sharedMem);
                EnsureBvhBuffer(ref _bvhCullParamsBuffer, (ulong)sizeof(GpuBvhCullParams), sharedUsage, "bvh.CullParams", sharedMem);

                for (int i = 0; i < 2; i++)
                {
                    EnsureBvhBuffer(ref _bvhIndirectBuffers[i], (ulong)(64 * sizeof(DrawIndexedIndirectCommand)),
                        BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit,
                        "bvh.Indirect");
                    EnsureBvhBuffer(ref _bvhCountBuffers[i], 16,
                        BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit,
                        "bvh.Count");
                    EnsureBvhBuffer(ref _bvhCountReadbackBuffers[i], 16,
                        BufferUsageFlags.TransferDstBit, "bvh.CountReadback",
                        MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
                    UpdateBvhCullDescriptorSet(i);
                }

                if (sizeof(GpuBvhNode) != 32)
                    throw new InvalidOperationException($"GpuBvhNode size is {sizeof(GpuBvhNode)}; expected 32.");
                if (sizeof(GpuBvhCullPushConstants) > 128)
                    Console.WriteLine($"[GpuBvhCull] WARNING: push constants are {sizeof(GpuBvhCullPushConstants)} bytes (Vulkan min guarantee is 128).");

                _bvhCullReady = true;
                InitGpuBvhMaterialSortPipeline();
                InitGpuBvhMergePipeline();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GpuBvhCull] Init failed — falling back to instance cull: {ex.Message}");
                _bvhCullReady = false;
            }
        }

        private void EnsureBvhBuffer(
            ref Virtual3D.Graphics.GPUBuffer? buffer,
            ulong minBytes,
            BufferUsageFlags usage,
            string name,
            MemoryPropertyFlags? hostProps = null)
        {
            if (buffer != null && buffer.SizeBytes >= minBytes)
                return;
            buffer?.Dispose();
            var mem = hostProps ?? (MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            buffer = CreateBuffer(Math.Max(minBytes, 16ul), usage, mem, name);
        }

        private unsafe void UpdateBvhCullDescriptorSet(int frameIdx)
        {
            if (!_bvhCullReady
                || _bvhNodeBuffer == null
                || _bvhLeafBuffer == null
                || _bvhIndirectBuffers[frameIdx] == null
                || _bvhCountBuffers[frameIdx] == null
                || _bvhSrcInstanceBuffer == null
                || _culledInstanceBuffers[frameIdx] == null
                || _bvhSeedBuffer == null
                || _bvhConeBuffer == null
                || _bvhCullParamsBuffer == null)
                return;

            EnsureCullVisibilityHistoryCapacity(Math.Max(_instanceVertexList.Count, 1024));
            if (_cullVisibilityHistoryBuffer == null)
                return;

            var b0 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_bvhNodeBuffer!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b1 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_bvhLeafBuffer!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b2 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_bvhIndirectBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b3 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_bvhCountBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = 4 };
            var b4 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_bvhSrcInstanceBuffer!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b5 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_culledInstanceBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b6 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_bvhSeedBuffer!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b7 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_bvhConeBuffer!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b8 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_bvhCullParamsBuffer!).Inner.Buffer, Offset = 0, Range = (ulong)sizeof(GpuBvhCullParams) };
            var b10 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_cullVisibilityHistoryBuffer!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };

            var depthView = _rt.MainLinearDepthFullView.Handle != 0 ? _rt.MainLinearDepthFullView : _rt.Dummy2DView;
            var hiZSampler = _rt.HiZSampler.Handle != 0 ? _rt.HiZSampler : _rt.Sampler;
            var imgInfo = new DescriptorImageInfo
            {
                Sampler = hiZSampler,
                ImageView = depthView,
                ImageLayout = ImageLayout.General
            };

            var writes = stackalloc WriteDescriptorSet[11];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _bvhCullDescriptorSets[frameIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b0 };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _bvhCullDescriptorSets[frameIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b1 };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _bvhCullDescriptorSets[frameIdx], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b2 };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _bvhCullDescriptorSets[frameIdx], DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b3 };
            writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _bvhCullDescriptorSets[frameIdx], DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b4 };
            writes[5] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _bvhCullDescriptorSets[frameIdx], DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b5 };
            writes[6] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _bvhCullDescriptorSets[frameIdx], DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b6 };
            writes[7] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _bvhCullDescriptorSets[frameIdx], DstBinding = 7, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b7 };
            writes[8] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _bvhCullDescriptorSets[frameIdx], DstBinding = 8, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b8 };
            writes[9] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _bvhCullDescriptorSets[frameIdx], DstBinding = 9, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &imgInfo };
            writes[10] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _bvhCullDescriptorSets[frameIdx], DstBinding = 10, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b10 };
            UpdateDeferredDescriptorSet(_bvhCullDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 11));
        }

        private ulong ComputeBvhPartitionTopologyKey(List<int> instances)
        {
            unchecked
            {
                ulong h = (ulong)(uint)instances.Count ^ (ulong)(uint)GameRenderer.MeshletStructureRevision;
                for (int n = 0; n < instances.Count; n++)
                {
                    int i = instances[n];
                    uint meshIdx = _instanceDataList[i].MeshIndex;
                    uint indexCount = (int)meshIdx < _globalMeshIndexCounts.Count
                        ? _globalMeshIndexCounts[(int)meshIdx]
                        : 0u;
                    h = h * 16777619uL ^ (uint)i;
                    h = h * 16777619uL ^ meshIdx;
                    h = h * 16777619uL ^ indexCount;
                }
                return h;
            }
        }

        private void PartitionBvhInstances()
        {
            _bvhStaticInstScratch.Clear();
            _bvhDynInstScratch.Clear();
            int count = _instanceVertexList.Count;
            for (int i = 0; i < count; i++)
            {
                if (IsBvhStaticInstance(_instanceDataList[i].Flags))
                    _bvhStaticInstScratch.Add(i);
                else
                    _bvhDynInstScratch.Add(i);
            }
        }

        private void GatherBvhInstanceBoundsAndSrc()
        {
            _bvhBoundsScratch.Clear();
            _bvhSrcInstanceScratch.Clear();
            int count = _instanceVertexList.Count;
            for (int i = 0; i < count; i++)
            {
                uint meshIdx = _instanceDataList[i].MeshIndex;
                Mesh? mesh = _globalMeshes.Count > (int)meshIdx ? _globalMeshes[(int)meshIdx] : null;
                // Prefer skeletal posed/bone world AABB — bind LocalAABB×Model often sits on the feet.
                BoundingBox world = (uint)i < (uint)_instanceWorldCullAabb.Count
                    ? _instanceWorldCullAabb[i]
                    : mesh != null
                        ? mesh.LocalAABB.Transform(_instanceDataList[i].Model)
                        : new BoundingBox(Vector3.Zero, Vector3.Zero);
                _bvhBoundsScratch.Add(world);
                uint mat = _instanceDataList[i].MaterialIndex;
                _bvhSrcInstanceScratch.Add(new CulledInstanceData
                {
                    ModelView = _instanceDataList[i].Model,
                    InstanceID = (uint)i,
                    Pad0 = (mat << 16) | (meshIdx & 0xFFFFu) // materialKey for Phase 3 sort
                });
            }
        }

        private void InvalidateBvhTopologyCache()
        {
            _bvhHasTopology = false;
            _bvhStaticTopologyKey = 0;
            _bvhDynTopologyKey = 0;
            _bvhStaticGpuResident = false;
            _bvhNodesGpuDirty = true;
            _bvhLeavesGpuDirty = true;
            _bvhSrcGpuDirty = true;
            _bvhSeedsGpuDirty = true;
            _bvhDynNodesGpuDirty = true;
            _bvhConesGpuDirty = true;
            _bvhSrcPatchDynamicOnly = false;
            _bvhStaticNodeCount = 0;
            _bvhStaticLeafCount = 0;
            _bvhOutputsReadyMask = 0;
            InvalidateBvhVisCache();
        }

        /// <summary>
        /// Drops the retained draw list. The next two matching culls rebuild it;
        /// the second one is the occlusion result that later frames reuse.
        /// </summary>
        private void InvalidateBvhVisCache()
        {
            _bvhVisCacheMask = 0;
            _bvhVisPoseGeneration++;
            _bvhVisCacheConfirmed[0] = 0;
            _bvhVisCacheConfirmed[1] = 0;
            _bvhVisPendingValid[0] = 0;
            _bvhVisPendingValid[1] = 0;
        }

        private void BuildPartitionForest(
            List<int> instances,
            List<GpuBvhNode> nodesOut,
            List<GpuBvhLeafDraw> leavesOut,
            List<uint> leafIndexOut,
            List<uint>? parentsOut)
        {
            nodesOut.Clear();
            leavesOut.Clear();
            leafIndexOut.Clear();
            parentsOut?.Clear();
            _bvhPartBoundsScratch.Clear();
            if (instances.Count == 0)
                return;

            for (int n = 0; n < instances.Count; n++)
            {
                int i = instances[n];
                _bvhPartBoundsScratch.Add(_bvhBoundsScratch[i]);

                uint meshIdx = _instanceDataList[i].MeshIndex;
                Mesh? mesh = _globalMeshes.Count > (int)meshIdx ? _globalMeshes[(int)meshIdx] : null;
                var meshData = mesh != null && (int)meshIdx < _globalMeshData.Count
                    ? _globalMeshData[(int)meshIdx]
                    : default;
                uint indexCount = mesh != null && (int)meshIdx < _globalMeshIndexCounts.Count
                    ? _globalMeshIndexCounts[(int)meshIdx]
                    : 0u;
                if (MeshDrawsAsClusterLod(mesh, install: false))
                    indexCount |= ClusterLodIndexBit;
                leavesOut.Add(new GpuBvhLeafDraw
                {
                    IndexCount = indexCount,
                    FirstIndex = meshData.IndexOffset,
                    VertexOffset = 0,
                    SourceInstance = (uint)i
                });
            }

            GpuBvhBuilder.BuildFromBounds(_bvhPartBoundsScratch, nodesOut, leafIndexOut, parentsOut);

            // Remap leaf table → global SourceInstance; reorder leaf draws to match tree leaf order.
            _bvhOrderedLeafScratch.Clear();
            for (int li = 0; li < leafIndexOut.Count; li++)
            {
                uint local = leafIndexOut[li];
                if (local >= (uint)leavesOut.Count)
                    continue;
                var leaf = leavesOut[(int)local];
                // leaf.SourceInstance already global (set above from instances[local]).
                // leafIndexOut[li] indexes into part bounds (= instances order), so:
                leaf.SourceInstance = (uint)instances[(int)local];
                _bvhOrderedLeafScratch.Add(leaf);
            }
            leavesOut.Clear();
            leavesOut.AddRange(_bvhOrderedLeafScratch);
        }

        private void RebuildWaveSeeds()
        {
            _bvhSeedScratch.Clear();
            if (_bvhNodeCount <= 0)
            {
                _bvhSeedCount = 0;
                return;
            }

            int budget = BvhMaxWaveSeeds;
            if (_bvhStaticNodeCount > 0)
            {
                GpuBvhBuilder.CollectWaveSeeds(_bvhNodeScratch, 0, Math.Max(1, budget / 2), _bvhSeedScratch);
            }

            if (_bvhStaticNodeCount < _bvhNodeCount)
            {
                int remain = BvhMaxWaveSeeds - _bvhSeedScratch.Count;
                if (remain > 0)
                    GpuBvhBuilder.CollectWaveSeeds(_bvhNodeScratch, (uint)_bvhStaticNodeCount, remain, _bvhSeedScratch);
            }

            if (_bvhSeedScratch.Count == 0 && _bvhNodeCount > 0)
                _bvhSeedScratch.Add(_bvhRootIndex);

            _bvhSeedCount = _bvhSeedScratch.Count;
            _bvhSeedsGpuDirty = true;
        }

        private void MapLeafNodesForRefit()
        {
            int count = _instanceVertexList.Count;
            if (_bvhLeafNodeByInstance.Length < count)
                _bvhLeafNodeByInstance = new int[Math.Max(count, 64)];
            for (int i = 0; i < count; i++)
                _bvhLeafNodeByInstance[i] = -1;

            for (int n = 0; n < _bvhNodeScratch.Count; n++)
            {
                var node = _bvhNodeScratch[n];
                if (!node.IsLeaf)
                    continue;
                uint leafTable = node.RightOrLeaf;
                if (leafTable >= (uint)_bvhLeafScratch.Count)
                    continue;
                uint srcInst = _bvhLeafScratch[(int)leafTable].SourceInstance;
                if (srcInst < (uint)count)
                    _bvhLeafNodeByInstance[srcInst] = n;
            }

            if (_bvhRefitVisitStamp.Length < _bvhNodeScratch.Count)
                _bvhRefitVisitStamp = new int[Math.Max(_bvhNodeScratch.Count, 64)];
        }

        /// <summary>
        /// Full topology rebuild — static forest + dynamic forest concatenated.
        /// Static GPU range is marked resident so subsequent frames skip re-upload.
        /// </summary>
        private void RebuildGpuBvhFromInstancePool()
        {
            _bvhUploadedThisFrame = false;
            _bvhNodeScratch.Clear();
            _bvhLeafScratch.Clear();
            _bvhLeafIndexScratch.Clear();
            _bvhParentScratch.Clear();
            _bvhSeedScratch.Clear();
            _bvhLeafCount = 0;
            _bvhNodeCount = 0;
            _bvhMaxCommands = 0;
            _bvhSeedCount = 0;
            _bvhRootIndex = 0;
            _bvhTotalMeshes = _instanceVertexList.Count;
            _bvhLastBuiltMode = GameRenderer.CullMode;
            InvalidateBvhTopologyCache();

            if (!_bvhCullReady || !UseGpuBvhCullPath() || _instanceVertexList.Count == 0)
                return;

            GatherBvhInstanceBoundsAndSrc();
            PartitionBvhInstances();

            ulong staticKey = ComputeBvhPartitionTopologyKey(_bvhStaticInstScratch);
            ulong dynKey = ComputeBvhPartitionTopologyKey(_bvhDynInstScratch);

            // --- Static forest (parents needed for normal-cone merge) ---
            var staticParents = new List<uint>();
            BuildPartitionForest(_bvhStaticInstScratch, _bvhPartNodeScratch, _bvhPartLeafScratch,
                _bvhPartLeafIndexScratch, staticParents);
            _bvhStaticNodeCount = _bvhPartNodeScratch.Count;
            _bvhStaticLeafCount = _bvhPartLeafScratch.Count;
            _bvhNodeScratch.AddRange(_bvhPartNodeScratch);
            _bvhLeafScratch.AddRange(_bvhPartLeafScratch);

            // --- Dynamic forest (appended; indices offset) ---
            BuildPartitionForest(_bvhDynInstScratch, _bvhPartNodeScratch, _bvhPartLeafScratch,
                _bvhPartLeafIndexScratch, _bvhPartParentScratch);
            int dynNodeStart = _bvhNodeScratch.Count;
            int dynNodeCount = _bvhPartNodeScratch.Count;
            uint nodeOffset = (uint)_bvhStaticNodeCount;
            uint leafOffset = (uint)_bvhStaticLeafCount;
            _bvhNodeScratch.AddRange(_bvhPartNodeScratch);
            GpuBvhBuilder.OffsetForestInPlace(_bvhNodeScratch, dynNodeStart, dynNodeCount, nodeOffset, leafOffset);

            _bvhParentScratch.Clear();
            _bvhParentScratch.AddRange(staticParents);
            for (int i = 0; i < _bvhPartParentScratch.Count; i++)
            {
                uint p = _bvhPartParentScratch[i];
                _bvhParentScratch.Add(p == GpuBvhBuilder.NoParent ? GpuBvhBuilder.NoParent : p + nodeOffset);
            }

            _bvhLeafScratch.AddRange(_bvhPartLeafScratch);

            _bvhNodeCount = _bvhNodeScratch.Count;
            _bvhLeafCount = _bvhLeafScratch.Count;
            _bvhMaxCommands = _bvhLeafCount;
            // Prefer static root when present; Wave seeds cover both forests.
            _bvhRootIndex = _bvhStaticNodeCount > 0 ? 0u : (_bvhNodeCount > 0 ? (uint)_bvhStaticNodeCount : 0u);

            MapLeafNodesForRefit();
            // Static instances: clear leaf-node map so refit never touches them.
            for (int n = 0; n < _bvhStaticInstScratch.Count; n++)
            {
                int i = _bvhStaticInstScratch[n];
                if ((uint)i < (uint)_bvhLeafNodeByInstance.Length)
                    _bvhLeafNodeByInstance[i] = -1;
            }

            RebuildBvhNormalCones(fullRebuild: true);

            RebuildWaveSeeds();

            _bvhStaticTopologyKey = staticKey;
            _bvhDynTopologyKey = dynKey;
            _bvhHasTopology = _bvhLeafCount > 0;
            _bvhNodesGpuDirty = true;
            _bvhLeavesGpuDirty = true;
            _bvhSrcGpuDirty = true;
            _bvhSrcPatchDynamicOnly = false;
            _bvhDynNodesGpuDirty = true;
            _bvhStaticGpuResident = false;
        }

        private void RebuildBvhNormalCones(bool fullRebuild)
        {
            if (!GameRenderer.EnableGpuBvhNormalCones)
            {
                // Keep a Disabled cone per node so the shader early-outs (cosAngle <= 0).
                _bvhConeScratch.Clear();
                for (int i = 0; i < _bvhNodeScratch.Count; i++)
                    _bvhConeScratch.Add(GpuBvhNormalCone.Disabled);
                _bvhConesGpuDirty = fullRebuild;
                return;
            }

            GpuBvhBuilder.BuildNormalCones(
                _bvhNodeScratch,
                _bvhParentScratch,
                _bvhLeafScratch,
                srcInst =>
                {
                    if (srcInst >= (uint)_instanceDataList.Count)
                        return GpuBvhNormalCone.Disabled;
                    uint meshIdx = _instanceDataList[(int)srcInst].MeshIndex;
                    Mesh? mesh = _globalMeshes.Count > (int)meshIdx ? _globalMeshes[(int)meshIdx] : null;
                    return GpuBvhBuilder.TransformCone(
                        GpuBvhBuilder.GetCachedMeshNormalCone(mesh),
                        _instanceDataList[(int)srcInst].Model);
                },
                _bvhConeScratch);
            _bvhConesGpuDirty = true;
        }

        /// <summary>
        /// Prefer dynamic-only AABB refit when both partitions' topologies are stable.
        /// </summary>
        private void UpdateGpuBvhFromInstancePool()
        {
            _bvhTotalMeshes = _instanceVertexList.Count;
            _bvhLastBuiltMode = GameRenderer.CullMode;

            if (!_bvhCullReady || !UseGpuBvhCullPath() || _instanceVertexList.Count == 0)
            {
                _bvhUploadedThisFrame = false;
                InvalidateBvhTopologyCache();
                _bvhLeafCount = 0;
                _bvhNodeCount = 0;
                return;
            }

            PartitionBvhInstances();
            ulong staticKey = ComputeBvhPartitionTopologyKey(_bvhStaticInstScratch);
            ulong dynKey = ComputeBvhPartitionTopologyKey(_bvhDynInstScratch);

            bool staticDirty = System.Threading.Interlocked.Exchange(ref _bvhStaticMatricesDirty, 0) != 0;
            bool dynDirty = System.Threading.Interlocked.Exchange(ref _bvhDynMatricesDirty, 0) != 0;
            if (staticDirty || dynDirty)
                InvalidateBvhVisCache();
            bool topologySame = _bvhHasTopology
                && staticKey == _bvhStaticTopologyKey
                && dynKey == _bvhDynTopologyKey
                && _bvhNodeCount > 0
                && _bvhParentScratch.Count == _bvhNodeCount
                && _bvhLeafNodeByInstance.Length >= _instanceVertexList.Count
                && _bvhSrcInstanceScratch.Count == _instanceVertexList.Count
                && _bvhBoundsScratch.Count == _instanceVertexList.Count;

            // Nothing moved. The resident tree and instance matrices are still valid.
            // Rebuilding them per camera frame was the cull cost that scaled with instance count.
            if (topologySame && _bvhStaticGpuResident && !staticDirty && !dynDirty && _bvhDynInstScratch.Count == 0)
                return;

            if (topologySame && _bvhStaticGpuResident && !staticDirty && _bvhDynInstScratch.Count > 0)
            {
                PatchDynamicBvhSlots();
                GpuBvhBuilder.RefitFromBounds(
                    _bvhBoundsScratch,
                    _bvhNodeScratch,
                    _bvhParentScratch,
                    _bvhLeafNodeByInstance,
                    _bvhRefitVisitStamp,
                    ref _bvhRefitStampCounter);
                if (GameRenderer.EnableGpuBvhNormalCones)
                    RebuildBvhNormalCones(fullRebuild: false);
                _bvhDynNodesGpuDirty = true;
                _bvhSrcGpuDirty = true;
                _bvhSrcPatchDynamicOnly = true;
                return;
            }

            RebuildGpuBvhFromInstancePool();
        }

        private void PatchDynamicBvhSlots()
        {
            for (int n = 0; n < _bvhDynInstScratch.Count; n++)
            {
                int i = _bvhDynInstScratch[n];
                if ((uint)i >= (uint)_instanceDataList.Count)
                    continue;
                uint meshIdx = _instanceDataList[i].MeshIndex;
                Mesh? mesh = _globalMeshes.Count > (int)meshIdx ? _globalMeshes[(int)meshIdx] : null;
                _bvhBoundsScratch[i] = (uint)i < (uint)_instanceWorldCullAabb.Count
                    ? _instanceWorldCullAabb[i]
                    : mesh != null
                        ? mesh.LocalAABB.Transform(_instanceDataList[i].Model)
                        : new BoundingBox(Vector3.Zero, Vector3.Zero);
                uint mat = _instanceDataList[i].MaterialIndex;
                _bvhSrcInstanceScratch[i] = new CulledInstanceData
                {
                    ModelView = _instanceDataList[i].Model,
                    InstanceID = (uint)i,
                    Pad0 = (mat << 16) | (meshIdx & 0xFFFFu)
                };
            }
        }

        private void UploadGpuBvhBuffers(int frameIdx)
        {
            if (_bvhUploadedThisFrame && _bvhStaticGpuResident
                && !_bvhNodesGpuDirty && !_bvhLeavesGpuDirty && !_bvhSrcGpuDirty
                && !_bvhSeedsGpuDirty && !_bvhConesGpuDirty && !_bvhDynNodesGpuDirty
                && (_bvhOutputsReadyMask & (1 << frameIdx)) != 0)
                return;

            _bvhUploadedThisFrame = false;
            if (!_bvhCullReady || !UseGpuBvhCullPath() || _bvhLeafCount <= 0 || _bvhNodeCount <= 0)
                return;

            var sharedUsage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit;
            var sharedMem = MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
            var usageIndirect = sharedUsage | BufferUsageFlags.IndirectBufferBit;
            var usageCount = usageIndirect | BufferUsageFlags.TransferSrcBit;

            EnsureBvhBuffer(ref _bvhNodeBuffer,
                Math.Max((ulong)(_bvhNodeCount * sizeof(GpuBvhNode)), 64ul), sharedUsage, "bvh.Nodes.Shared", sharedMem);
            EnsureBvhBuffer(ref _bvhLeafBuffer,
                Math.Max((ulong)(_bvhLeafCount * sizeof(GpuBvhLeafDraw)), 64ul), sharedUsage, "bvh.Leaves.Shared", sharedMem);
            EnsureBvhBuffer(ref _bvhSrcInstanceBuffer,
                Math.Max((ulong)(_bvhSrcInstanceScratch.Count * sizeof(CulledInstanceData)), 64ul), sharedUsage, "bvh.Src.Shared", sharedMem);
            EnsureBvhBuffer(ref _bvhSeedBuffer,
                Math.Max((ulong)(Math.Max(_bvhSeedCount, 1) * sizeof(uint)), 64ul), sharedUsage, "bvh.Seeds.Shared", sharedMem);
            EnsureBvhBuffer(ref _bvhConeBuffer,
                Math.Max((ulong)(Math.Max(_bvhConeScratch.Count, 1) * sizeof(GpuBvhNormalCone)), 64ul), sharedUsage, "bvh.Cones.Shared", sharedMem);

            // Static range: upload once until static topology changes.
            bool uploadAllNodes = _bvhNodesGpuDirty || !_bvhStaticGpuResident;
            bool wroteNodes = false;
            if (uploadAllNodes)
            {
                WriteBvhList(_bvhNodeBuffer!, _bvhNodeScratch, 0);
                _bvhStaticGpuResident = true;
                _bvhNodesGpuDirty = false;
                _bvhDynNodesGpuDirty = false;
                wroteNodes = true;
            }
            else if (_bvhDynNodesGpuDirty && _bvhStaticNodeCount < _bvhNodeCount)
            {
                WriteBvhListRange(_bvhNodeBuffer!, _bvhNodeScratch, _bvhStaticNodeCount, _bvhNodeCount - _bvhStaticNodeCount,
                    (ulong)_bvhStaticNodeCount * (ulong)sizeof(GpuBvhNode));
                _bvhDynNodesGpuDirty = false;
                wroteNodes = true;
            }

            if (_bvhLeavesGpuDirty)
            {
                WriteBvhList(_bvhLeafBuffer!, _bvhLeafScratch, 0);
                _bvhLeavesGpuDirty = false;
            }

            if (_bvhSrcGpuDirty)
            {
                if (_bvhSrcPatchDynamicOnly
                    && _bvhStaticGpuResident
                    && _bvhDynInstScratch.Count > 0
                    && _bvhDynInstScratch.Count < _bvhSrcInstanceScratch.Count)
                {
                    // Patch only dynamic instance slots — avoid rewriting the whole src SSBO.
                    WriteBvhSrcInstanceSlots(_bvhSrcInstanceBuffer!, _bvhSrcInstanceScratch, _bvhDynInstScratch);
                }
                else
                {
                    WriteBvhList(_bvhSrcInstanceBuffer!, _bvhSrcInstanceScratch, 0);
                }
                _bvhSrcGpuDirty = false;
                _bvhSrcPatchDynamicOnly = false;
            }

            if (_bvhSeedsGpuDirty)
            {
                WriteBvhUintList(_bvhSeedBuffer!, _bvhSeedScratch);
                _bvhSeedsGpuDirty = false;
            }

            bool coneSizeMismatch = (ulong)_bvhConeScratch.Count != (_bvhConeBuffer!.SizeBytes / (ulong)sizeof(GpuBvhNormalCone));
            if (_bvhConesGpuDirty || coneSizeMismatch || wroteNodes)
            {
                if (!coneSizeMismatch
                    && _bvhStaticGpuResident
                    && !_bvhNodesGpuDirty
                    && _bvhStaticNodeCount > 0
                    && _bvhStaticNodeCount < _bvhConeScratch.Count)
                {
                    WriteBvhListRange(_bvhConeBuffer!, _bvhConeScratch, _bvhStaticNodeCount,
                        _bvhConeScratch.Count - _bvhStaticNodeCount,
                        (ulong)_bvhStaticNodeCount * (ulong)sizeof(GpuBvhNormalCone));
                }
                else
                {
                    WriteBvhList(_bvhConeBuffer!, _bvhConeScratch, 0);
                }
                _bvhConesGpuDirty = false;
            }

            // Second half is the parallel merge scratch. Draws read only the compacted front.
            // TransferSrc lets a settled frame copy the merged list aside and copy it back.
            if (!_bvhIndirectTransferReady)
            {
                for (int i = 0; i < 2; i++)
                {
                    try { _bvhIndirectBuffers[i]?.Dispose(); } catch { }
                    _bvhIndirectBuffers[i] = null;
                }
                _bvhIndirectTransferReady = true;
            }
            ulong cmdBytes = Math.Max((ulong)(_bvhMaxCommands * sizeof(DrawIndexedIndirectCommand)), 64ul) * 2ul;
            var usageIndirectCopy = usageIndirect | BufferUsageFlags.TransferSrcBit;
            EnsureBvhBuffer(ref _bvhIndirectBuffers[frameIdx], cmdBytes, usageIndirectCopy, "bvh.Indirect");
            EnsureBvhBuffer(ref _bvhCountBuffers[frameIdx], 16, usageCount, "bvh.Count");

            ulong culledBytes = Math.Max((ulong)_bvhMaxCommands * (ulong)sizeof(CulledInstanceData), 64ul);
            EnsureCulledInstanceBufferCapacity(frameIdx, _bvhMaxCommands);
            EnsureBvhBuffer(ref _culledInstanceBuffers[frameIdx], culledBytes,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit,
                "bvh.CulledInstances");

            UpdateBvhCullDescriptorSet(frameIdx);
            UpdateBvhCullDescriptorSet(frameIdx ^ 1); // shared forests — keep both sets coherent
            _bvhOutputsReadyMask |= 1 << frameIdx;
            _bvhUploadedThisFrame = true;
        }

        private static void WriteBvhList<T>(Virtual3D.Graphics.GPUBuffer buffer, List<T> data, ulong dstOffset) where T : unmanaged
        {
            if (data.Count == 0)
                return;
            ulong size = (ulong)(data.Count * sizeof(T));
            var span = CollectionsMarshal.AsSpan(data);
            fixed (T* p = span)
                buffer.Write(dstOffset, p, size);
        }

        private static void WriteBvhListRange<T>(Virtual3D.Graphics.GPUBuffer buffer, List<T> data, int start, int count, ulong dstOffset) where T : unmanaged
        {
            if (count <= 0 || start < 0 || start + count > data.Count)
                return;
            ulong size = (ulong)(count * sizeof(T));
            var span = CollectionsMarshal.AsSpan(data).Slice(start, count);
            fixed (T* p = span)
                buffer.Write(dstOffset, p, size);
        }

        private static void WriteBvhUintList(Virtual3D.Graphics.GPUBuffer buffer, List<uint> data)
        {
            if (data.Count == 0)
            {
                uint zero = 0;
                buffer.Write(0, &zero, 4);
                return;
            }
            ulong size = (ulong)(data.Count * sizeof(uint));
            var span = CollectionsMarshal.AsSpan(data);
            fixed (uint* p = span)
                buffer.Write(0, p, size);
        }

        private static void WriteBvhSrcInstanceSlots(
            Virtual3D.Graphics.GPUBuffer buffer,
            List<CulledInstanceData> src,
            List<int> slots)
        {
            if (slots.Count == 0)
                return;
            ulong stride = (ulong)sizeof(CulledInstanceData);
            var span = CollectionsMarshal.AsSpan(src);
            for (int n = 0; n < slots.Count; n++)
            {
                int i = slots[n];
                if ((uint)i >= (uint)span.Length)
                    continue;
                fixed (CulledInstanceData* p = &span[i])
                    buffer.Write((ulong)i * stride, p, stride);
            }
        }

        private void EnsureGpuBvhReadyForFrame(int frameIdx)
        {
            if (!_bvhCullReady || !UseGpuBvhCullPath() || _instanceVertexList.Count == 0)
                return;

            if (_bvhUploadedThisFrame
                && _bvhLastBuiltMode == GameRenderer.CullMode
                && _bvhLeafCount > 0
                && !_bvhDynNodesGpuDirty
                && !_bvhSrcGpuDirty
                && !_bvhSeedsGpuDirty
                && _bvhStaticGpuResident)
                return;

            PartitionBvhInstances();
            ulong staticKey = ComputeBvhPartitionTopologyKey(_bvhStaticInstScratch);
            ulong dynKey = ComputeBvhPartitionTopologyKey(_bvhDynInstScratch);

            if (!_bvhHasTopology
                || _bvhLastBuiltMode != GameRenderer.CullMode
                || staticKey != _bvhStaticTopologyKey
                || dynKey != _bvhDynTopologyKey)
            {
                RebuildGpuBvhFromInstancePool();
            }
            else if (_bvhDynNodesGpuDirty || _bvhSrcGpuDirty)
            {
                GatherBvhInstanceBoundsAndSrc();
                GpuBvhBuilder.RefitFromBounds(
                    _bvhBoundsScratch,
                    _bvhNodeScratch,
                    _bvhParentScratch,
                    _bvhLeafNodeByInstance,
                    _bvhRefitVisitStamp,
                    ref _bvhRefitStampCounter);
                _bvhDynNodesGpuDirty = true;
                _bvhSrcGpuDirty = true;
                _bvhSrcPatchDynamicOnly = true;
                // Cones already refreshed in UpdateGpuBvhFromInstancePool on transform patch.
            }

            UploadGpuBvhBuffers(frameIdx);
        }

        private void EnsureBvhCascadeOutputBuffers(int frameIdx)
        {
            if (_bvhCascadeIndirectBuffers == null)
            {
                _bvhCascadeIndirectBuffers = new Virtual3D.Graphics.GPUBuffer?[2, GameRenderer.DirectionalCascadeCount];
                _bvhCascadeCountBuffers = new Virtual3D.Graphics.GPUBuffer?[2, GameRenderer.DirectionalCascadeCount];
                _bvhCascadeCulledBuffers = new Virtual3D.Graphics.GPUBuffer?[2, GameRenderer.DirectionalCascadeCount];
            }

            var usageIndirect = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferDstBit;
            var usageCount = usageIndirect | BufferUsageFlags.TransferSrcBit;
            ulong cmdBytes = Math.Max((ulong)(_bvhMaxCommands * sizeof(DrawIndexedIndirectCommand)), 64ul);
            ulong culledBytes = Math.Max((ulong)_bvhMaxCommands * (ulong)sizeof(CulledInstanceData), 64ul);

            for (int c = 0; c < GameRenderer.DirectionalCascadeCount; c++)
            {
                EnsureBvhBuffer(ref _bvhCascadeIndirectBuffers![frameIdx, c], cmdBytes, usageIndirect, $"bvh.Cascade{c}.Indirect");
                EnsureBvhBuffer(ref _bvhCascadeCountBuffers![frameIdx, c], 16, usageCount, $"bvh.Cascade{c}.Count");
                EnsureBvhBuffer(ref _bvhCascadeCulledBuffers![frameIdx, c], culledBytes,
                    BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit, $"bvh.Cascade{c}.Culled");
            }
        }

        private unsafe void BindBvhCullOutputs(
            int frameIdx,
            Virtual3D.Graphics.GPUBuffer indirect,
            Virtual3D.Graphics.GPUBuffer count,
            Virtual3D.Graphics.GPUBuffer culled)
        {
            var b2 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)indirect).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b3 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)count).Inner.Buffer, Offset = 0, Range = 4 };
            var b5 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)culled).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var writes = stackalloc WriteDescriptorSet[3];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _bvhCullDescriptorSets[frameIdx], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b2 };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _bvhCullDescriptorSets[frameIdx], DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b3 };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _bvhCullDescriptorSets[frameIdx], DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b5 };
            UpdateDeferredDescriptorSet(_bvhCullDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 3));
        }

        private unsafe void DispatchBvhCullOneView(
            CommandBuffer cmd,
            int frameIdx,
            Matrix4 viewProj,
            Virtual3D.Graphics.GPUBuffer indirect,
            Virtual3D.Graphics.GPUBuffer count,
            Virtual3D.Graphics.GPUBuffer culled,
            bool recordReadback)
        {
            BindBvhCullOutputs(frameIdx, indirect, count, culled);
            // drawCount + visibleInstances (+ pad) — merge writes both words.
            Hal(cmd).FillBuffer(count, 0, 16, 0);

            VulkanSync.MemoryBarrier(_vk, cmd,
                AccessFlags.TransferWriteBit | AccessFlags.HostWriteBit,
                AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                srcStageOverride: PipelineStageFlags2.TransferBit | PipelineStageFlags2.HostBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);

            _bvhFrustum.Extract(viewProj);
            Vector3 cam = _rt.CurrentCamPos;
            var push = new GpuBvhCullPushConstants
            {
                MaxCommands = (uint)_bvhMaxCommands,
                NodeCount = (uint)_bvhNodeCount,
                LeafCount = (uint)_bvhLeafCount,
                SrcCount = (uint)_bvhSrcInstanceScratch.Count,
                SeedCount = (uint)_bvhSeedCount,
                CamX = cam.X,
                CamY = cam.Y,
                CamZ = cam.Z
            };
            for (int i = 0; i < 6; i++)
            {
                Vector4 p = _bvhFrustum.Planes[i];
                push.Planes[i * 4 + 0] = p.X;
                push.Planes[i * 4 + 1] = p.Y;
                push.Planes[i * 4 + 2] = p.Z;
                push.Planes[i * 4 + 3] = p.W;
            }

            Hal(cmd).BindComputePipeline(_halBvhCullPipeline);
            var ds = _bvhCullDescriptorSets[frameIdx];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halBvhCullPipeline, 0, 1, &ds);
            Hal(cmd).PushConstants(_halBvhCullPipeline, Virtual3D.Graphics.ShaderStage.Compute, 0, (uint)sizeof(GpuBvhCullPushConstants), &push);

            // One thread, one list. Wave seeds raced and the surviving set changed with the camera.
            Hal(cmd).Dispatch(1, 1, 1);

            // Barrier before optional sort/merge (compute→compute). Final draw barrier after merge.
            Span<BufferMemoryBarrier> mid = stackalloc BufferMemoryBarrier[3];
            mid[0] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = ((GPUBufferVK)culled).Inner.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };
            mid[1] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = ((GPUBufferVK)indirect).Inner.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };
            mid[2] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = ((GPUBufferVK)count).Inner.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };
            VulkanSync.BufferBarriers(_vk, cmd, mid,
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);

            // Cascade / non-main views: no sort/merge — barrier for any consumer.
            if (!recordReadback)
                BarrierBvhCullOutputsForDraw(cmd, indirect, count, culled);
        }

        private void BarrierBvhCullOutputsForDraw(
            CommandBuffer cmd,
            Virtual3D.Graphics.GPUBuffer indirect,
            Virtual3D.Graphics.GPUBuffer count,
            Virtual3D.Graphics.GPUBuffer culled)
        {
            Span<BufferMemoryBarrier> barriers = stackalloc BufferMemoryBarrier[3];
            barriers[0] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.VertexAttributeReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = ((GPUBufferVK)culled).Inner.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };
            barriers[1] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.IndirectCommandReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = ((GPUBufferVK)indirect).Inner.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };
            barriers[2] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.IndirectCommandReadBit | AccessFlags.TransferReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = ((GPUBufferVK)count).Inner.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };
            VulkanSync.BufferBarriers(_vk, cmd, barriers,
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.DrawIndirectBit | PipelineStageFlags2.VertexAttributeInputBit | PipelineStageFlags2.TransferBit);
        }

        private void UploadBvhCullParams(Matrix4 vulkanProj)
        {
            var sharedUsage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit;
            var sharedMem = MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
            EnsureBvhBuffer(ref _bvhCullParamsBuffer, (ulong)sizeof(GpuBvhCullParams), sharedUsage, "bvh.CullParams", sharedMem);
            if (_bvhCullParamsBuffer == null)
                return;
            float screenH = Math.Max(1f, _rt.RenderHeight);
            float screenW = Math.Max(1f, _rt.RenderWidth);
            float focal = Math.Max(1f, 0.5f * screenH * Math.Abs(vulkanProj.M22));
            uint flags = 0;
            if (GameRenderer.EnableGpuBvhSubpixelReject)
                flags |= 1u;
            // Bit 1 is the Hi-Z occlusion flag. Left clear: the pyramid test hides small
            // props from some angles and the vis cache replays that, which flickers.
            if (GameRenderer.MeshletsEnabled && _clusterLodReady)
                flags |= 4u;
            var parms = new GpuBvhCullParams
            {
                PrevViewProj = _rt.PrevViewProj,
                ScreenSize = new Vector2(screenW, screenH),
                MaxMip = Math.Max(0f, _rt.MainLinearDepthMipLevels - 1f),
                OcclBias = 0.05f,
                FocalPx = focal,
                ScreenH = screenH,
                Flags = flags,
                BypassHzb = 1u
            };
            unsafe
            {
                _bvhCullParamsBuffer.Write(0, &parms, (ulong)sizeof(GpuBvhCullParams));
            }
        }

        private unsafe void DispatchGpuBvhCullPass(CommandBuffer cmd, int frameIdx, Matrix4 viewProj)
        {
            EnsureGpuBvhReadyForFrame(frameIdx);
            if (!_bvhCullReady || !_bvhUploadedThisFrame || _bvhLeafCount <= 0 || _bvhNodeCount <= 0 || _bvhSeedCount <= 0)
                return;

            // No per-slot replay. Slot 0 and slot 1 were confirming different lists and
            // the viewport blitted them in turn, so small props flickered with the camera.
            {
                EnsureCullVisibilityHistoryCapacity(Math.Max(_instanceVertexList.Count, 1024));
                FlushCullVisibilityHistoryClear(cmd);
                UpdateBvhCullDescriptorSet(frameIdx);
                UploadBvhCullParams(viewProj);

                // View 0 — main camera (drives VisBuffer).
                DispatchBvhCullOneView(
                    cmd, frameIdx, viewProj,
                    _bvhIndirectBuffers[frameIdx]!,
                    _bvhCountBuffers[frameIdx]!,
                    _culledInstanceBuffers[frameIdx]!,
                    recordReadback: true);

                // The serial list is already in draw order. The parallel sort and merge
                // rewrote it from many threads and dropped a camera-dependent subset.
                BarrierBvhCullOutputsForDraw(
                    cmd,
                    _bvhIndirectBuffers[frameIdx]!,
                    _bvhCountBuffers[frameIdx]!,
                    _culledInstanceBuffers[frameIdx]!);
            }

            RecordBvhCountReadback(cmd, frameIdx);

            // Phase 2 — opt-in cascade cull only. Shadows run before VisBuffer and still use
            // CPU caster BVH; these outputs are unused unless a consume path is wired. When
            // enabled, skip duplicate VPs (current CSM writes the same matrix ×4) and skip
            // any cascade that matches the main camera VP.
            if (!GameRenderer.EnableGpuBvhMultiViewCull)
                return;

            ref var csm = ref _directionalCsmCpu[0];
            if (csm.Info.W < 0.5f)
                return;

            Span<Matrix4> cascadeVPs = stackalloc Matrix4[4]
            {
                csm.CascadeViewProj0,
                csm.CascadeViewProj1,
                csm.CascadeViewProj2,
                csm.CascadeViewProj3
            };

            // Deduplicate: only dispatch unique matrices that differ from the main view.
            Span<int> uniqueToCascade = stackalloc int[4];
            int uniqueCount = 0;
            for (int c = 0; c < GameRenderer.DirectionalCascadeCount; c++)
            {
                if (MatrixAlmostEqual(cascadeVPs[c], viewProj))
                    continue;
                bool dup = false;
                for (int u = 0; u < uniqueCount; u++)
                {
                    if (MatrixAlmostEqual(cascadeVPs[c], cascadeVPs[uniqueToCascade[u]]))
                    {
                        dup = true;
                        break;
                    }
                }
                if (dup)
                    continue;
                uniqueToCascade[uniqueCount++] = c;
            }
            if (uniqueCount == 0)
                return;

            EnsureBvhCascadeOutputBuffers(frameIdx);
            for (int u = 0; u < uniqueCount; u++)
            {
                int c = uniqueToCascade[u];
                DispatchBvhCullOneView(
                    cmd, frameIdx, cascadeVPs[c],
                    _bvhCascadeIndirectBuffers![frameIdx, c]!,
                    _bvhCascadeCountBuffers![frameIdx, c]!,
                    _bvhCascadeCulledBuffers![frameIdx, c]!,
                    recordReadback: false);
            }

            // Restore main-camera output bindings for the subsequent VisBuffer draw.
            BindBvhCullOutputs(
                frameIdx,
                _bvhIndirectBuffers[frameIdx]!,
                _bvhCountBuffers[frameIdx]!,
                _culledInstanceBuffers[frameIdx]!);
        }

        private static ulong MixBvhVis(ulong hash, ulong value)
        {
            hash ^= value;
            return hash * 1099511628211ul;
        }

        /// <summary>
        /// Quantized frustum plus the inputs that change who survives. A sub-degree
        /// hold stays in the same cell; a real turn does not.
        /// </summary>
        private ulong ComputeBvhVisCacheKey(Matrix4 viewProj)
        {
            _bvhFrustum.Extract(viewProj);
            ulong hash = 14695981039346656037ul;
            for (int i = 0; i < 6; i++)
            {
                Vector4 p = _bvhFrustum.Planes[i];
                hash = MixBvhVis(hash, (uint)(int)MathF.Round(p.X * 512f));
                hash = MixBvhVis(hash, (uint)(int)MathF.Round(p.Y * 512f));
                hash = MixBvhVis(hash, (uint)(int)MathF.Round(p.Z * 512f));
                hash = MixBvhVis(hash, (uint)(int)MathF.Round(p.W * 512f));
            }

            hash = MixBvhVis(hash, (ulong)(uint)Math.Max(1, _rt.RenderWidth));
            hash = MixBvhVis(hash, (ulong)(uint)Math.Max(1, _rt.RenderHeight));
            hash = MixBvhVis(hash, (ulong)(uint)(_bypassHiZFrames > 0 || _minimalToolPreview || !GameRenderer.EnableOcclusionCulling ? 1 : 0));
            uint flags = 0;
            if (GameRenderer.EnableGpuBvhSubpixelReject)
                flags |= 1u;
            if (GameRenderer.EnableOcclusionCulling)
                flags |= 2u;
            if (GameRenderer.MeshletsEnabled && _clusterLodReady)
                flags |= 4u;
            if (GameRenderer.EnableGpuBvhMaterialSort)
                flags |= 8u;
            hash = MixBvhVis(hash, flags);
            hash = MixBvhVis(hash, _bvhStaticTopologyKey);
            hash = MixBvhVis(hash, _bvhDynTopologyKey);
            hash = MixBvhVis(hash, (ulong)(uint)_bvhVisPoseGeneration);
            hash = MixBvhVis(hash, (ulong)(uint)_bvhLeafCount);
            hash = MixBvhVis(hash, (ulong)(uint)_bvhMaxCommands);
            hash = MixBvhVis(hash, (ulong)(uint)_bvhSeedCount);
            return hash;
        }

        private bool TryRestoreBvhVisCache(CommandBuffer cmd, int frameIdx, ulong visKey)
        {
            if ((uint)frameIdx > 1u)
                return false;
            if (_bvhVisCacheConfirmed[frameIdx] == 0 || (_bvhVisCacheMask & (1 << frameIdx)) == 0)
                return false;
            if (_bvhVisCacheKey[frameIdx] != visKey)
                return false;

            var indirect = _bvhIndirectBuffers[frameIdx];
            var count = _bvhCountBuffers[frameIdx];
            var culled = _culledInstanceBuffers[frameIdx];
            var cachedIndirect = _bvhVisCacheIndirect[frameIdx];
            var cachedCount = _bvhVisCacheCount[frameIdx];
            var cachedCulled = _bvhVisCacheCulled[frameIdx];
            if (indirect == null || count == null || culled == null
                || cachedIndirect == null || cachedCount == null || cachedCulled == null)
                return false;
            if (cachedIndirect.SizeBytes < indirect.SizeBytes
                || cachedCount.SizeBytes < 16
                || cachedCulled.SizeBytes < culled.SizeBytes)
                return false;

            Hal(cmd).CopyBuffer(cachedIndirect, indirect, 0, 0, indirect.SizeBytes);
            Hal(cmd).CopyBuffer(cachedCount, count, 0, 0, 16);
            Hal(cmd).CopyBuffer(cachedCulled, culled, 0, 0, culled.SizeBytes);

            Span<BufferMemoryBarrier> ready = stackalloc BufferMemoryBarrier[3];
            ready[0] = BvhTransferWriteBarrier(((GPUBufferVK)indirect).Inner.Buffer);
            ready[1] = BvhTransferWriteBarrier(((GPUBufferVK)count).Inner.Buffer);
            ready[2] = BvhTransferWriteBarrier(((GPUBufferVK)culled).Inner.Buffer);
            VulkanSync.BufferBarriers(_vk, cmd, ready,
                srcStageOverride: PipelineStageFlags2.TransferBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.DrawIndirectBit | PipelineStageFlags2.VertexAttributeInputBit | PipelineStageFlags2.TransferBit);
            return true;
        }

        private static BufferMemoryBarrier BvhTransferWriteBarrier(Silk.NET.Vulkan.Buffer buffer)
        {
            return new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.TransferWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.IndirectCommandReadBit | AccessFlags.VertexAttributeReadBit | AccessFlags.TransferReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };
        }

        /// <summary>
        /// Copies the pre-claim merged draws. The first matching cull is kept as pending
        /// because occlusion may still be drawing last frame's visible set. The second
        /// identical cull is the one later frames restore.
        /// </summary>
        private void RememberBvhVisCache(CommandBuffer cmd, int frameIdx, ulong visKey)
        {
            if ((uint)frameIdx > 1u)
                return;
            var indirect = _bvhIndirectBuffers[frameIdx];
            var count = _bvhCountBuffers[frameIdx];
            var culled = _culledInstanceBuffers[frameIdx];
            if (indirect == null || count == null || culled == null)
                return;

            var copyUsage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit;
            EnsureBvhBuffer(ref _bvhVisCacheIndirect[frameIdx], indirect.SizeBytes,
                copyUsage | BufferUsageFlags.IndirectBufferBit, "bvh.VisCache.Indirect");
            EnsureBvhBuffer(ref _bvhVisCacheCount[frameIdx], 16,
                copyUsage | BufferUsageFlags.IndirectBufferBit, "bvh.VisCache.Count");
            EnsureBvhBuffer(ref _bvhVisCacheCulled[frameIdx], culled.SizeBytes,
                copyUsage | BufferUsageFlags.VertexBufferBit, "bvh.VisCache.Culled");
            if (_bvhVisCacheIndirect[frameIdx] == null || _bvhVisCacheCount[frameIdx] == null || _bvhVisCacheCulled[frameIdx] == null)
                return;

            Span<BufferMemoryBarrier> see = stackalloc BufferMemoryBarrier[3];
            see[0] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.TransferReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = ((GPUBufferVK)indirect).Inner.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };
            see[1] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.TransferReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = ((GPUBufferVK)count).Inner.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };
            see[2] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.TransferReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = ((GPUBufferVK)culled).Inner.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };
            VulkanSync.BufferBarriers(_vk, cmd, see,
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.TransferBit);

            Hal(cmd).CopyBuffer(indirect, _bvhVisCacheIndirect[frameIdx]!, 0, 0, indirect.SizeBytes);
            Hal(cmd).CopyBuffer(count, _bvhVisCacheCount[frameIdx]!, 0, 0, 16);
            Hal(cmd).CopyBuffer(culled, _bvhVisCacheCulled[frameIdx]!, 0, 0, culled.SizeBytes);

            // Claim rewrites the live list. The copy has to finish reading it first.
            Span<BufferMemoryBarrier> done = stackalloc BufferMemoryBarrier[3];
            done[0] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.TransferReadBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = ((GPUBufferVK)indirect).Inner.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };
            done[1] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.TransferReadBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.TransferReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = ((GPUBufferVK)count).Inner.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };
            done[2] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.TransferReadBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.VertexAttributeReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = ((GPUBufferVK)culled).Inner.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };
            VulkanSync.BufferBarriers(_vk, cmd, done,
                srcStageOverride: PipelineStageFlags2.TransferBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.DrawIndirectBit | PipelineStageFlags2.VertexAttributeInputBit | PipelineStageFlags2.TransferBit);

            bool occlusionSettled = _bypassHiZFrames <= 0 && !_minimalToolPreview && GameRenderer.EnableOcclusionCulling;
            bool secondPass = _bvhVisPendingValid[frameIdx] != 0 && _bvhVisPendingKey[frameIdx] == visKey;
            _bvhVisCacheKey[frameIdx] = visKey;
            _bvhVisCacheMask |= 1 << frameIdx;
            _bvhVisPendingKey[frameIdx] = visKey;
            _bvhVisPendingValid[frameIdx] = 1;
            // While the camera is moving, Hi-Z is bypassed and the list is frustum-only.
            // Confirm that immediately. A trusted pyramid confirms on the second identical
            // cull, after the one-frame grace has dropped newly hidden leaves.
            _bvhVisCacheConfirmed[frameIdx] = (!occlusionSettled || secondPass) ? 1 : 0;
        }

        private static bool MatrixAlmostEqual(in Matrix4 a, in Matrix4 b)
        {
            const float eps = 1e-5f;
            return MathF.Abs(a.M11 - b.M11) < eps && MathF.Abs(a.M12 - b.M12) < eps
                && MathF.Abs(a.M13 - b.M13) < eps && MathF.Abs(a.M14 - b.M14) < eps
                && MathF.Abs(a.M21 - b.M21) < eps && MathF.Abs(a.M22 - b.M22) < eps
                && MathF.Abs(a.M23 - b.M23) < eps && MathF.Abs(a.M24 - b.M24) < eps
                && MathF.Abs(a.M31 - b.M31) < eps && MathF.Abs(a.M32 - b.M32) < eps
                && MathF.Abs(a.M33 - b.M33) < eps && MathF.Abs(a.M34 - b.M34) < eps
                && MathF.Abs(a.M41 - b.M41) < eps && MathF.Abs(a.M42 - b.M42) < eps
                && MathF.Abs(a.M43 - b.M43) < eps && MathF.Abs(a.M44 - b.M44) < eps;
        }

        private void RecordBvhCountReadback(CommandBuffer cmd, int frameIdx)
        {
            if (_bvhCountBuffers[frameIdx] == null || _bvhCountReadbackBuffers[frameIdx] == null)
                return;

            // word0 = drawCount (after merge), word1 = visibleInstances
            Hal(cmd).CopyBuffer(
                _bvhCountBuffers[frameIdx]!,
                _bvhCountReadbackBuffers[frameIdx]!,
                0, 0, 8);
        }

        private unsafe void InitGpuBvhMergePipeline()
        {
            _bvhMergeReady = false;
            try
            {
                string src = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "bvh_merge_instanced.comp");
                string spv = src + ".spv";
                if (!File.Exists(spv) || File.GetLastWriteTimeUtc(spv) < File.GetLastWriteTimeUtc(src))
                {
                    if (!VulkanShaderCompiler.CompileShader(src, spv, out string error))
                        throw new InvalidOperationException("bvh_merge_instanced.comp: " + error);
                }

                var bindings = stackalloc DescriptorSetLayoutBinding[2];
                for (uint i = 0; i < 2; i++)
                {
                    bindings[i] = new DescriptorSetLayoutBinding
                    {
                        Binding = i,
                        DescriptorType = DescriptorType.StorageBuffer,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.ComputeBit
                    };
                }
                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = 2,
                    PBindings = bindings
                };
                _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _bvhMergeDescriptorSetLayout);

                var pushRange = new PushConstantRange
                {
                    StageFlags = ShaderStageFlags.ComputeBit,
                    Offset = 0,
                    Size = (uint)sizeof(GpuBvhMergePush)
                };
                var setLayout = _bvhMergeDescriptorSetLayout;
                var plInfo = new PipelineLayoutCreateInfo
                {
                    SType = StructureType.PipelineLayoutCreateInfo,
                    SetLayoutCount = 1,
                    PSetLayouts = &setLayout,
                    PushConstantRangeCount = 1,
                    PPushConstantRanges = &pushRange
                };
                _vk.CreatePipelineLayout(_device, &plInfo, null, out _bvhMergePipelineLayout);

                _halBvhMergePipeline = CreateComputePipeline(
                    VulkanShaderCompiler.LoadShaderBytes("bvh_merge_instanced.comp.spv"),
                    new[] { _bvhMergeDescriptorSetLayout },
                    new[]
                    {
                        new Virtual3D.Graphics.PushConstantRangeDesc
                        {
                            Stages = Virtual3D.Graphics.ShaderStage.Compute,
                            Offset = 0,
                            Size = (uint)sizeof(GpuBvhMergePush)
                        }
                    });
                _bvhMergePipeline = ((PipelineStateVK)_halBvhMergePipeline).VkPipeline;

                var setLayouts = stackalloc DescriptorSetLayout[2]
                {
                    _bvhMergeDescriptorSetLayout,
                    _bvhMergeDescriptorSetLayout
                };
                var allocInfo = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 2,
                    PSetLayouts = setLayouts
                };
                fixed (DescriptorSet* sets = _bvhMergeSets)
                {
                    if (_vk.AllocateDescriptorSets(_device, &allocInfo, sets) != Result.Success)
                        throw new Exception("Failed to allocate BVH merge descriptor sets.");
                }

                _bvhMergeReady = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GpuBvhMerge] Init failed (cull still works): {ex.Message}");
                _bvhMergeReady = false;
            }
        }

        private unsafe void DispatchGpuBvhMergeInstanced(CommandBuffer cmd, int frameIdx, bool updateDescriptors = true)
        {
            if (!_bvhMergeReady || _bvhMaxCommands <= 0
                || _bvhIndirectBuffers[frameIdx] == null
                || _bvhCountBuffers[frameIdx] == null)
                return;

            // The set is already referenced by the first merge in this command buffer.
            // Writing it again is invalid and was the device loss that dropped the cut.
            if (updateDescriptors)
            {
            var b0 = new DescriptorBufferInfo
            {
                Buffer = ((GPUBufferVK)_bvhIndirectBuffers[frameIdx]!).Inner.Buffer,
                Offset = 0,
                Range = Vk.WholeSize
            };
            var b1 = new DescriptorBufferInfo
            {
                Buffer = ((GPUBufferVK)_bvhCountBuffers[frameIdx]!).Inner.Buffer,
                Offset = 0,
                Range = 16
            };
            var writes = stackalloc WriteDescriptorSet[2];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _bvhMergeSets[frameIdx],
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &b0
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _bvhMergeSets[frameIdx],
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &b1
            };
            UpdateDeferredDescriptorSet(_bvhMergeSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 2));
            }

            Hal(cmd).BindComputePipeline(_halBvhMergePipeline);
            var ds = _bvhMergeSets[frameIdx];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halBvhMergePipeline, 0, 1, &ds);
            var push = new GpuBvhMergePush { MaxCmds = (uint)_bvhMaxCommands };
            Hal(cmd).PushConstants(_halBvhMergePipeline, Virtual3D.Graphics.ShaderStage.Compute, 0,
                (uint)sizeof(GpuBvhMergePush), &push);
            Hal(cmd).Dispatch(1, 1, 1);
        }

        private unsafe void InitGpuBvhMaterialSortPipeline()
        {
            _bvhSortReady = false;
            try
            {
                string src = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "bvh_indirect_material_sort.comp");
                string spv = src + ".spv";
                if (!File.Exists(spv) || File.GetLastWriteTimeUtc(spv) < File.GetLastWriteTimeUtc(src))
                {
                    if (!VulkanShaderCompiler.CompileShader(src, spv, out string error))
                        throw new InvalidOperationException("bvh_indirect_material_sort.comp: " + error);
                }

                const uint bindingCount = 6;
                var bindings = stackalloc DescriptorSetLayoutBinding[(int)bindingCount];
                for (uint i = 0; i < bindingCount; i++)
                {
                    bindings[i] = new DescriptorSetLayoutBinding
                    {
                        Binding = i,
                        DescriptorType = DescriptorType.StorageBuffer,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.ComputeBit
                    };
                }
                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = bindingCount,
                    PBindings = bindings
                };
                _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _bvhSortDescriptorSetLayout);

                var pushRange = new PushConstantRange
                {
                    StageFlags = ShaderStageFlags.ComputeBit,
                    Offset = 0,
                    Size = (uint)sizeof(GpuBvhMaterialSortPush)
                };
                var setLayout = _bvhSortDescriptorSetLayout;
                var plInfo = new PipelineLayoutCreateInfo
                {
                    SType = StructureType.PipelineLayoutCreateInfo,
                    SetLayoutCount = 1,
                    PSetLayouts = &setLayout,
                    PushConstantRangeCount = 1,
                    PPushConstantRanges = &pushRange
                };
                _vk.CreatePipelineLayout(_device, &plInfo, null, out _bvhSortPipelineLayout);

                _halBvhSortPipeline = CreateComputePipeline(
                    VulkanShaderCompiler.LoadShaderBytes("bvh_indirect_material_sort.comp.spv"),
                    new[] { _bvhSortDescriptorSetLayout },
                    new[]
                    {
                        new Virtual3D.Graphics.PushConstantRangeDesc
                        {
                            Stages = Virtual3D.Graphics.ShaderStage.Compute,
                            Offset = 0,
                            Size = (uint)sizeof(GpuBvhMaterialSortPush)
                        }
                    });
                _bvhSortPipeline = ((PipelineStateVK)_halBvhSortPipeline).VkPipeline;

                // 4 sets: frame0 A→B, frame0 B→A, frame1 A→B, frame1 B→A
                var setLayouts = stackalloc DescriptorSetLayout[4]
                {
                    _bvhSortDescriptorSetLayout,
                    _bvhSortDescriptorSetLayout,
                    _bvhSortDescriptorSetLayout,
                    _bvhSortDescriptorSetLayout
                };
                var allocInfo = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 4,
                    PSetLayouts = setLayouts
                };
                var allocated = stackalloc DescriptorSet[4];
                if (_vk.AllocateDescriptorSets(_device, &allocInfo, allocated) != Result.Success)
                    throw new Exception("Failed to allocate BVH sort descriptor sets.");
                _bvhSortSetsAtoB[0] = allocated[0];
                _bvhSortSetsBtoA[0] = allocated[1];
                _bvhSortSetsAtoB[1] = allocated[2];
                _bvhSortSetsBtoA[1] = allocated[3];

                _bvhSortReady = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GpuBvhSort] Init failed (cull still works): {ex.Message}");
                _bvhSortReady = false;
            }
        }

        private unsafe void WriteBvhSortDescriptorSet(
            DescriptorSet set,
            int frameIdx,
            Virtual3D.Graphics.GPUBuffer inCmds,
            Virtual3D.Graphics.GPUBuffer inCulled,
            Virtual3D.Graphics.GPUBuffer outCmds,
            Virtual3D.Graphics.GPUBuffer outCulled)
        {
            var b0 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)inCmds).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b1 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)inCulled).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b2 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)outCmds).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b3 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)outCulled).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b4 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_bvhCountBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = 16 };
            var b5 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_bvhSortHistBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var writes = stackalloc WriteDescriptorSet[6];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b0 };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b1 };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b2 };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b3 };
            writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b4 };
            writes[5] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b5 };
            UpdateDeferredDescriptorSet(set, new ReadOnlySpan<WriteDescriptorSet>(writes, 6));
        }

        private unsafe void DispatchGpuBvhMaterialSort(CommandBuffer cmd, int frameIdx)
        {
            if (!_bvhSortReady || _bvhMaxCommands <= 0)
                return;

            ulong cmdBytes = Math.Max((ulong)(_bvhMaxCommands * sizeof(DrawIndexedIndirectCommand)), 64ul);
            ulong culledBytes = Math.Max((ulong)_bvhMaxCommands * (ulong)sizeof(CulledInstanceData), 64ul);
            var usageIndirect = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferDstBit;
            EnsureBvhBuffer(ref _bvhSortIndirectPing[frameIdx], cmdBytes, usageIndirect, "bvh.Sort.IndirectPing");
            EnsureBvhBuffer(ref _bvhSortCulledPing[frameIdx], culledBytes,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit, "bvh.Sort.CulledPing");
            EnsureBvhBuffer(ref _bvhSortHistBuffers[frameIdx], 256ul * 2ul * 4ul,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, "bvh.Sort.Hist");

            Virtual3D.Graphics.GPUBuffer aCmds = _bvhIndirectBuffers[frameIdx]!;
            Virtual3D.Graphics.GPUBuffer aCulled = _culledInstanceBuffers[frameIdx]!;
            Virtual3D.Graphics.GPUBuffer bCmds = _bvhSortIndirectPing[frameIdx]!;
            Virtual3D.Graphics.GPUBuffer bCulled = _bvhSortCulledPing[frameIdx]!;

            // Bindings fixed before any dispatch — never rewrite a set mid-CB.
            WriteBvhSortDescriptorSet(_bvhSortSetsAtoB[frameIdx], frameIdx, aCmds, aCulled, bCmds, bCulled);
            WriteBvhSortDescriptorSet(_bvhSortSetsBtoA[frameIdx], frameIdx, bCmds, bCulled, aCmds, aCulled);

            Hal(cmd).BindComputePipeline(_halBvhSortPipeline);
            uint sortGroups = Math.Max(1u, ((uint)_bvhMaxCommands + 511u) / 512u);
            var histBuf = _bvhSortHistBuffers[frameIdx]!;
            for (uint digit = 0; digit < 4; digit++)
            {
                bool aToB = (digit & 1u) == 0u;
                var ds = aToB ? _bvhSortSetsAtoB[frameIdx] : _bvhSortSetsBtoA[frameIdx];
                BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halBvhSortPipeline, 0, 1, &ds);

                // FillBuffer is transfer. The previous digit's histogram/prefix is still
                // compute. Without this, the clear overlaps that compute, bins collide,
                // and a different subset of draws is dropped every frame.
                if (digit > 0)
                {
                    var histBusy = new BufferMemoryBarrier
                    {
                        SType = StructureType.BufferMemoryBarrier,
                        SrcAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                        DstAccessMask = AccessFlags.TransferWriteBit,
                        SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                        DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                        Buffer = ((GPUBufferVK)histBuf).Inner.Buffer,
                        Offset = 0,
                        Size = Vk.WholeSize
                    };
                    VulkanSync.BufferBarriers(_vk, cmd, new ReadOnlySpan<BufferMemoryBarrier>(&histBusy, 1),
                        srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                        dstStageOverride: PipelineStageFlags2.TransferBit);
                }

                // Histogram and prefix bases both start at zero.
                Hal(cmd).FillBuffer(histBuf, 0, 256ul * 2ul * 4ul, 0);
                Span<BufferMemoryBarrier> fillBar = stackalloc BufferMemoryBarrier[1];
                fillBar[0] = new BufferMemoryBarrier
                {
                    SType = StructureType.BufferMemoryBarrier,
                    SrcAccessMask = AccessFlags.TransferWriteBit,
                    DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Buffer = ((GPUBufferVK)histBuf).Inner.Buffer,
                    Offset = 0,
                    Size = Vk.WholeSize
                };
                VulkanSync.BufferBarriers(_vk, cmd, fillBar,
                    srcStageOverride: PipelineStageFlags2.TransferBit,
                    dstStageOverride: PipelineStageFlags2.ComputeShaderBit);
                fillBar[0].SrcAccessMask = AccessFlags.ShaderWriteBit;

                uint phase0 = 0, phase1 = 1, phase2 = 2;
                uint groups0 = sortGroups, groups1 = 1u, groups2 = sortGroups;
                for (int phase = 0; phase < 3; phase++)
                {
                    uint groups = phase == 0 ? groups0 : phase == 1 ? groups1 : groups2;
                    uint phaseId = phase == 0 ? phase0 : phase == 1 ? phase1 : phase2;
                    var push = new GpuBvhMaterialSortPush
                    {
                        Digit = digit | (phaseId << 8),
                        MaxCmds = (uint)_bvhMaxCommands
                    };
                    Hal(cmd).PushConstants(_halBvhSortPipeline, Virtual3D.Graphics.ShaderStage.Compute, 0,
                        (uint)sizeof(GpuBvhMaterialSortPush), &push);
                    Hal(cmd).Dispatch(groups, 1, 1);
                    VulkanSync.BufferBarriers(_vk, cmd, fillBar,
                        srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                        dstStageOverride: PipelineStageFlags2.ComputeShaderBit);
                }

                Span<BufferMemoryBarrier> barriers = stackalloc BufferMemoryBarrier[2];
                var outCmds = aToB ? bCmds : aCmds;
                var outCulled = aToB ? bCulled : aCulled;
                barriers[0] = new BufferMemoryBarrier
                {
                    SType = StructureType.BufferMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Buffer = ((GPUBufferVK)outCmds).Inner.Buffer,
                    Offset = 0,
                    Size = Vk.WholeSize
                };
                barriers[1] = new BufferMemoryBarrier
                {
                    SType = StructureType.BufferMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.VertexAttributeReadBit,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Buffer = ((GPUBufferVK)outCulled).Inner.Buffer,
                    Offset = 0,
                    Size = Vk.WholeSize
                };
                VulkanSync.BufferBarriers(_vk, cmd, barriers,
                    srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                    dstStageOverride: PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.VertexAttributeInputBit | PipelineStageFlags2.DrawIndirectBit);
            }
        }

        private void DrawGpuBvhIndirect(CommandBuffer cmd, int frameIdx)
        {
            if (!_bvhCullReady || !_bvhUploadedThisFrame || _bvhMaxCommands <= 0)
                return;

            Hal(cmd).BindVertexBuffer(1, _culledInstanceBuffers[frameIdx]!, 0);
            Hal(cmd).DrawIndexedIndirectCount(
                _bvhIndirectBuffers[frameIdx]!,
                0,
                _bvhCountBuffers[frameIdx]!,
                0,
                (uint)_bvhMaxCommands,
                (uint)sizeof(DrawIndexedIndirectCommand));
        }

        private void FlushGpuCullStats(int frameIdx)
        {
            int readSlot = (frameIdx + 1) & 1;

            if (UseGpuBvhCullPath() && _bvhCullReady)
            {
                var rb = _bvhCountReadbackBuffers[readSlot];
                if (rb?.MappedData != null)
                {
                    uint drawCount = *(uint*)rb.MappedData;
                    uint visible = *((uint*)rb.MappedData + 1);
                    // Pre-merge frames / failed merge: visibleInstances may be 0 — fall back to drawCount.
                    if (visible == 0 && drawCount > 0)
                        visible = drawCount;
                    _bvhLastRenderedCount = visible;
                    LastBvhDrawCount = (int)drawCount;
                    int total = Math.Max(_bvhTotalMeshes, (int)visible);
                    LastCullNotCulled = (int)visible;
                    LastCullCulled = Math.Max(0, total - (int)visible);
                    LastCullTotal = total;
                }
                return;
            }

            if (!UseCpuInstanceCullPath())
            {
                var counter = _cullCounterBuffers[readSlot];
                int total = _instanceCullSubmittedTotal[readSlot];
                if (counter?.MappedData != null && total > 0)
                {
                    uint rendered = *(uint*)counter.MappedData;
                    if (rendered > (uint)total)
                        rendered = (uint)total;
                    LastCullNotCulled = (int)rendered;
                    LastCullCulled = Math.Max(0, total - (int)rendered);
                    LastCullTotal = total;
                }
                return;
            }

            int cpuTotal = _instanceVertexList.Count;
            LastCullNotCulled = cpuTotal;
            LastCullCulled = 0;
            LastCullTotal = cpuTotal;
        }

        private void DisposeGpuBvhCull()
        {
            _halBvhCullPipeline = DisposeHalPipeline(_halBvhCullPipeline, ref _bvhCullPipeline)!;
            SafeDestroyPipelineLayout(ref _bvhCullPipelineLayout);
            SafeDestroyDescriptorSetLayout(ref _bvhCullDescriptorSetLayout);
            _halBvhSortPipeline = DisposeHalPipeline(_halBvhSortPipeline, ref _bvhSortPipeline)!;
            SafeDestroyPipelineLayout(ref _bvhSortPipelineLayout);
            SafeDestroyDescriptorSetLayout(ref _bvhSortDescriptorSetLayout);
            _bvhSortReady = false;
            try { _bvhNodeBuffer?.Dispose(); } catch { }
            try { _bvhLeafBuffer?.Dispose(); } catch { }
            try { _bvhSrcInstanceBuffer?.Dispose(); } catch { }
            try { _bvhSeedBuffer?.Dispose(); } catch { }
            try { _bvhConeBuffer?.Dispose(); } catch { }
            try { _bvhCullParamsBuffer?.Dispose(); } catch { }
            _bvhNodeBuffer = null;
            _bvhLeafBuffer = null;
            _bvhSrcInstanceBuffer = null;
            _bvhSeedBuffer = null;
            _bvhConeBuffer = null;
            _bvhCullParamsBuffer = null;
            for (int i = 0; i < 2; i++)
            {
                try { _bvhIndirectBuffers[i]?.Dispose(); } catch { }
                try { _bvhCountBuffers[i]?.Dispose(); } catch { }
                try { _bvhCountReadbackBuffers[i]?.Dispose(); } catch { }
                try { _bvhSortIndirectPing[i]?.Dispose(); } catch { }
                try { _bvhSortHistBuffers[i]?.Dispose(); } catch { }
                try { _bvhSortCulledPing[i]?.Dispose(); } catch { }
                try { _bvhVisCacheIndirect[i]?.Dispose(); } catch { }
                try { _bvhVisCacheCount[i]?.Dispose(); } catch { }
                try { _bvhVisCacheCulled[i]?.Dispose(); } catch { }
                _bvhIndirectBuffers[i] = null;
                _bvhVisCacheIndirect[i] = null;
                _bvhVisCacheCount[i] = null;
                _bvhVisCacheCulled[i] = null;
                _bvhCountBuffers[i] = null;
                _bvhCountReadbackBuffers[i] = null;
                _bvhSortIndirectPing[i] = null;
                _bvhSortHistBuffers[i] = null;
                _bvhSortCulledPing[i] = null;
            }
            if (_bvhCascadeIndirectBuffers != null)
            {
                for (int f = 0; f < 2; f++)
                for (int c = 0; c < GameRenderer.DirectionalCascadeCount; c++)
                {
                    try { _bvhCascadeIndirectBuffers[f, c]?.Dispose(); } catch { }
                    try { _bvhCascadeCountBuffers![f, c]?.Dispose(); } catch { }
                    try { _bvhCascadeCulledBuffers![f, c]?.Dispose(); } catch { }
                }
                _bvhCascadeIndirectBuffers = null;
                _bvhCascadeCountBuffers = null;
                _bvhCascadeCulledBuffers = null;
            }
            _bvhCullReady = false;
            InvalidateBvhTopologyCache();
        }
    }
}
