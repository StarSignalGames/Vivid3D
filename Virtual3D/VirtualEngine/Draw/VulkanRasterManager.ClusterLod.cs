using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Graphics.Vulkan;
using Virtual3D.Vulkan;
using CommandBuffer = Silk.NET.Vulkan.CommandBuffer;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        const uint ClusterLodIndexBit = 0x80000000u;
        const int ClusterLodMaxVisible = 1 << 20;
        // Vulkan's required maxMeshWorkGroupCount[0] is 65535. One draw past that
        // keeps the first workgroups (the far grid rows) and drops the rest.
        const int ClusterMeshTaskChunk = 65535;
        const int ClusterMeshTaskDraws = 32;
        const uint ClusterMeshIndirectBytes = ClusterMeshTaskDraws * 12u;
        // Triangle counter sits after the indirect commands. The draw reads only the commands.
        const uint ClusterLodStatsBytes = 8u;
        const uint ClusterLodIndirectAlloc = ClusterMeshIndirectBytes + ClusterLodStatsBytes;

        [StructLayout(LayoutKind.Sequential)]
        struct ClusterJob
        {
            public uint InstanceIndex;
            public uint ClusterBegin;
            public uint LeafCount;
            public uint TotalCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ClusterCullParams
        {
            public Vector4 Plane0, Plane1, Plane2, Plane3, Plane4, Plane5;
            public Vector4 Camera;
            public float FocalPx;
            public float PixelTarget;
            public uint Flux;
            public uint JobCount;
            public uint MaxVisible;
            public uint Pad;
            public float ScreenW;
            public float ScreenH;
        }

        bool _clusterLodReady;
        DescriptorSetLayout _clusterLodSetLayout;
        DescriptorSet[] _clusterLodSets = new DescriptorSet[2];
        Virtual3D.Graphics.PipelineState? _halClusterCull;
        Virtual3D.Graphics.PipelineState? _halClusterFinalize;
        Virtual3D.Graphics.PipelineState? _halClusterVis;
        Virtual3D.Graphics.PipelineState? _halClusterVisWireframe;
        Virtual3D.Graphics.GPUBuffer? _clusterGpuBuffer;
        Virtual3D.Graphics.GPUBuffer? _clusterVertBuffer;
        Virtual3D.Graphics.GPUBuffer? _clusterTriBuffer;
        readonly Virtual3D.Graphics.GPUBuffer?[] _clusterJobBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _clusterVisibleBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _clusterIndirectBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _clusterParamBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly List<ClusterGpu> _clusterGpu = new();
        readonly List<uint> _clusterVerts = new();
        readonly List<uint> _clusterTris = new();
        int _clusterGpuUploaded;
        int _clusterVertsUploaded;
        int _clusterTrisUploaded;
        readonly List<ClusterJob> _clusterJobs = new();
        uint[] _clusterVisibleCpu = Array.Empty<uint>();
        int _cachedMeshletRevision = -1;
        bool _clusterDispatchThisFrame;
        public int LastFluxOriginalTris { get; private set; }
        public int LastFluxDrawnTris { get; private set; }
        readonly bool[] _clusterTriStatsReady = new bool[2];
        /// <summary>Indexed vis draw had its index count cleared for at least one mesh. Native vis does not emit the mesh shader, so the C# vis path must run.</summary>
        bool _clusterLodDrawsInIndirect;

        void InitClusterLodPipeline()
        {
            if (_minimalToolPreview || !_rt.Context.SupportsMeshShaders)
                return;
            try
            {
                var bindings = stackalloc DescriptorSetLayoutBinding[8];
                for (uint i = 0; i < 8; i++)
                {
                    bindings[i] = new DescriptorSetLayoutBinding
                    {
                        Binding = i,
                        DescriptorType = DescriptorType.StorageBuffer,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.ComputeBit | ShaderStageFlags.MeshBitExt
                    };
                }
                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = 8,
                    PBindings = bindings
                };
                if (_vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _clusterLodSetLayout) != Result.Success)
                    return;

                var setLayouts = stackalloc DescriptorSetLayout[2] { _clusterLodSetLayout, _clusterLodSetLayout };
                var alloc = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 2,
                    PSetLayouts = setLayouts
                };
                fixed (DescriptorSet* sets = _clusterLodSets)
                {
                    if (_vk.AllocateDescriptorSets(_device, &alloc, sets) != Result.Success)
                        return;
                }

                _halClusterCull = CreateComputePipeline(
                    VulkanShaderCompiler.LoadShaderBytes("cluster_lod_cull.comp.spv"),
                    new[] { _clusterLodSetLayout });
                _halClusterFinalize = CreateComputePipeline(
                    VulkanShaderCompiler.LoadShaderBytes("cluster_lod_finalize.comp.spv"),
                    new[] { _clusterLodSetLayout });

                var meshCode = VulkanShaderCompiler.LoadShaderBytes("cluster_lod_vis.mesh.spv");
                var fragCode = VulkanShaderCompiler.LoadShaderBytes("cluster_lod_vis.frag.spv");
                var wireMeshCode = VulkanShaderCompiler.LoadShaderBytes("cluster_lod_vis_wire.mesh.spv");
                var wireCode = VulkanShaderCompiler.LoadShaderBytes("cluster_lod_vis_wire.frag.spv");
                using var meshModule = Graphics!.CreateShaderModule(meshCode);
                using var fragModule = Graphics.CreateShaderModule(fragCode);
                using var wireMeshModule = Graphics.CreateShaderModule(wireMeshCode);
                using var wireModule = Graphics.CreateShaderModule(wireCode);
                var dynamic = Virtual3D.Graphics.DynamicStateFlags.None;
                if (_rt.Context.SupportsExtendedDynamicState)
                {
                    dynamic = Virtual3D.Graphics.DynamicStateFlags.DepthTest
                        | Virtual3D.Graphics.DynamicStateFlags.DepthWrite
                        | Virtual3D.Graphics.DynamicStateFlags.CullMode;
                }
                int samples = Math.Max(1, _rt.SceneMsaaSamples);
                var clusterVisDesc = new Virtual3D.Graphics.GraphicsPipelineDesc
                {
                    MS = meshModule,
                    FS = fragModule,
                    SetLayouts = WrapDescriptorLayouts(_resolveDescriptorSetLayout, _rt.TextureDescriptorSetLayout, _clusterLodSetLayout),
                    PushConstants = new[]
                    {
                        new Virtual3D.Graphics.PushConstantRangeDesc
                        {
                            Stages = Virtual3D.Graphics.ShaderStage.AllGraphics,
                            Offset = 0,
                            Size = (uint)sizeof(VisPushConstants)
                        }
                    },
                    ColorFormats = new[] { Virtual3D.Graphics.GPUFormat.R32G32Uint },
                    DepthFormat = Virtual3D.Graphics.GPUFormat.D32Sfloat,
                    HasDepth = true,
                    Blend = Virtual3D.Graphics.BlendState.Opaque,
                    // Back-face cull is off until meshlet winding matches the hardware path.
                    // Cull = Virtual3D.Graphics.CullMode.Back,
                    Cull = Virtual3D.Graphics.CullMode.None,
                    DepthCompare = Virtual3D.Graphics.CompareOp.Less,
                    DepthTest = true,
                    DepthWrite = true,
                    Dynamic = dynamic,
                    SampleCount = samples
                };
                _halClusterVis = Graphics.CreateGraphicsPipeline(clusterVisDesc);
                _clusterLodReady = _halClusterCull != null && _halClusterFinalize != null && _halClusterVis != null;
                if (_clusterLodReady)
                {
                    try
                    {
                        // Own mesh shader: edge positions come from the vertex buffer.
                        // Polygon mode Line never covered this vis target.
                        clusterVisDesc.MS = wireMeshModule;
                        clusterVisDesc.FS = wireModule;
                        _halClusterVisWireframe = Graphics.CreateGraphicsPipeline(clusterVisDesc);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("[ClusterLod] wireframe pipeline failed: " + ex.Message);
                        _halClusterVisWireframe = null;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ClusterLod] init failed: " + ex.Message);
                _clusterLodReady = false;
            }
        }

        void DisposeClusterLod()
        {
            _clusterLodReady = false;
            _halClusterCull?.Dispose();
            _halClusterFinalize?.Dispose();
            _halClusterVis?.Dispose();
            _halClusterVisWireframe?.Dispose();
            _halClusterCull = null;
            _halClusterFinalize = null;
            _halClusterVis = null;
            _halClusterVisWireframe = null;
            _clusterGpuBuffer?.Dispose();
            _clusterVertBuffer?.Dispose();
            _clusterTriBuffer?.Dispose();
            for (int i = 0; i < 2; i++)
            {
                _clusterJobBuffers[i]?.Dispose();
                _clusterVisibleBuffers[i]?.Dispose();
                _clusterIndirectBuffers[i]?.Dispose();
                _clusterParamBuffers[i]?.Dispose();
            }
        }

        bool MeshDrawsAsClusterLod(Mesh? mesh)
        {
            if (!_clusterLodReady || !GameRenderer.MeshletsEnabled || mesh == null || mesh.ClusterLodFailed)
                return false;
            var asset = EnsureClusterLod(mesh);
            return asset != null && asset.LeafCount > 0;
        }

        ClusterLodAsset? EnsureClusterLod(Mesh mesh)
        {
            if (mesh.ClusterLod != null)
                return mesh.ClusterLod;
            if (mesh.ClusterLodFailed || mesh.IsSkeletal)
                return null;
            if (mesh.TriangleCount < GameRenderer.MeshletTriangleThreshold)
                return null;
            ClusterLodAsset? asset;
            try
            {
                asset = ClusterLodBuilder.Build(mesh);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ClusterLod] build failed for mesh " + mesh.MeshId + ": " + ex.Message);
                mesh.ClusterLodFailed = true;
                return null;
            }
            if (asset == null || asset.LeafCount == 0 || asset.Clusters.Length == 0)
            {
                mesh.ClusterLodFailed = true;
                return null;
            }

            uint vertBase = (uint)_clusterVerts.Count;
            uint triBase = (uint)_clusterTris.Count;
            asset.Offset = _clusterGpu.Count;
            for (int i = 0; i < asset.Clusters.Length; i++)
            {
                var c = asset.Clusters[i];
                c.VertexOffset += vertBase;
                c.TriOffset += triBase;
                _clusterGpu.Add(c);
            }
            _clusterVerts.AddRange(asset.VertexIds);
            _clusterTris.AddRange(asset.PackedTris);
            asset.Clusters = Array.Empty<ClusterGpu>();
            asset.VertexIds = Array.Empty<uint>();
            asset.PackedTris = Array.Empty<uint>();
            mesh.ClusterLod = asset;
            return asset;
        }

        void UploadClusterAtlas()
        {
            var usage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit;
            var mem = MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
            if (_clusterGpu.Count > _clusterGpuUploaded)
            {
                ulong need = (ulong)(_clusterGpu.Count * sizeof(ClusterGpu));
                bool grew = _clusterGpuBuffer == null || _clusterGpuBuffer.SizeBytes < need;
                int from = grew ? 0 : _clusterGpuUploaded;
                EnsureBvhBuffer(ref _clusterGpuBuffer, need, usage, "clod.Clusters", mem);
                var slice = _clusterGpu.GetRange(from, _clusterGpu.Count - from).ToArray();
                if (slice.Length > 0)
                {
                    fixed (ClusterGpu* p = slice)
                        _clusterGpuBuffer!.Write((ulong)(from * sizeof(ClusterGpu)), p, (ulong)(slice.Length * sizeof(ClusterGpu)));
                }
                _clusterGpuUploaded = _clusterGpu.Count;
            }
            if (_clusterVerts.Count > _clusterVertsUploaded)
            {
                ulong need = (ulong)Math.Max(16, _clusterVerts.Count * 4);
                bool grew = _clusterVertBuffer == null || _clusterVertBuffer.SizeBytes < need;
                int from = grew ? 0 : _clusterVertsUploaded;
                EnsureBvhBuffer(ref _clusterVertBuffer, need, usage, "clod.Verts", mem);
                var slice = _clusterVerts.GetRange(from, _clusterVerts.Count - from).ToArray();
                if (slice.Length > 0)
                {
                    fixed (uint* p = slice)
                        _clusterVertBuffer!.Write((ulong)(from * 4), p, (ulong)(slice.Length * 4));
                }
                _clusterVertsUploaded = _clusterVerts.Count;
            }
            if (_clusterTris.Count > _clusterTrisUploaded)
            {
                ulong need = (ulong)Math.Max(16, _clusterTris.Count * 4);
                bool grew = _clusterTriBuffer == null || _clusterTriBuffer.SizeBytes < need;
                int from = grew ? 0 : _clusterTrisUploaded;
                EnsureBvhBuffer(ref _clusterTriBuffer, need, usage, "clod.Tris", mem);
                var slice = _clusterTris.GetRange(from, _clusterTris.Count - from).ToArray();
                if (slice.Length > 0)
                {
                    fixed (uint* p = slice)
                        _clusterTriBuffer!.Write((ulong)(from * 4), p, (ulong)(slice.Length * 4));
                }
                _clusterTrisUploaded = _clusterTris.Count;
            }
        }

        void DispatchClusterLodCull(CommandBuffer cmd, Matrix4 view, Matrix4 vulkanProj)
        {
            _clusterDispatchThisFrame = false;
            if (!_clusterLodReady || !GameRenderer.MeshletsEnabled || _halClusterCull == null || _halClusterFinalize == null)
                return;
            if (_instanceDataBuffers[_frameIndex] == null)
                return;

            _clusterJobs.Clear();
            int originalTris = 0;
            int leafTris = 0;
            int regular = _instanceVertexList.Count;
            for (int i = 0; i < regular && i < _instanceDataList.Count; i++)
            {
                if ((_instanceDataList[i].Flags & InstanceFlagSkeletal) != 0)
                    continue;
                uint meshIdx = _instanceDataList[i].MeshIndex;
                Mesh? mesh = _globalMeshes.Count > (int)meshIdx ? _globalMeshes[(int)meshIdx] : null;
                if (!MeshDrawsAsClusterLod(mesh) || mesh!.ClusterLod == null)
                    continue;
                var asset = mesh.ClusterLod;
                originalTris += mesh.TriangleCount;
                int leaves = Math.Min(asset.LeafCount, asset.Clusters.Length);
                for (int c = 0; c < leaves; c++)
                    leafTris += (int)asset.Clusters[c].TriCount;
                _clusterJobs.Add(new ClusterJob
                {
                    InstanceIndex = (uint)i,
                    ClusterBegin = (uint)asset.Offset,
                    LeafCount = (uint)asset.LeafCount,
                    TotalCount = (uint)asset.Count
                });
            }
            if (_clusterJobs.Count == 0)
            {
                LastFluxOriginalTris = 0;
                LastFluxDrawnTris = 0;
                return;
            }
            LastFluxOriginalTris = originalTris;

            UploadClusterAtlas();
            if (_clusterGpuBuffer == null || _clusterVertBuffer == null || _clusterTriBuffer == null)
                return;
            // Resolve reads these buffers. Only this frame's set is free: the other
            // slot's command buffer is still pending, and writing it is a validation error.
            int frame = _frameIndex;
            if (_clusterTriStatsReady[frame])
            {
                LastFluxDrawnTris = ReadClusterDrawnTris(frame);
                _clusterTriStatsReady[frame] = false;
            }
            UpdateResolveDescriptorSet(frame);
            var storage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit;
            var mem = MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
            EnsureBvhBuffer(ref _clusterJobBuffers[frame], (ulong)(_clusterJobs.Count * sizeof(ClusterJob)), storage, "clod.Jobs", mem);
            EnsureBvhBuffer(ref _clusterVisibleBuffers[frame], (ulong)ClusterLodMaxVisible * 8ul, storage, "clod.Visible", mem);
            EnsureBvhBuffer(ref _clusterIndirectBuffers[frame], ClusterLodIndirectAlloc,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferDstBit,
                "clod.Indirect", mem);
            EnsureBvhBuffer(ref _clusterParamBuffers[frame], (ulong)sizeof(ClusterCullParams), storage, "clod.Params", mem);

            var jobs = _clusterJobs.ToArray();
            fixed (ClusterJob* p = jobs)
                _clusterJobBuffers[frame]!.Write(0, p, (ulong)(jobs.Length * sizeof(ClusterJob)));

            Matrix4 viewProj = view * vulkanProj;
            float znear = 0.05f;
            var parms = new ClusterCullParams
            {
                Plane0 = NormPlane(viewProj.M14 + viewProj.M11, viewProj.M24 + viewProj.M21, viewProj.M34 + viewProj.M31, viewProj.M44 + viewProj.M41),
                Plane1 = NormPlane(viewProj.M14 - viewProj.M11, viewProj.M24 - viewProj.M21, viewProj.M34 - viewProj.M31, viewProj.M44 - viewProj.M41),
                Plane2 = NormPlane(viewProj.M14 + viewProj.M12, viewProj.M24 + viewProj.M22, viewProj.M34 + viewProj.M32, viewProj.M44 + viewProj.M42),
                Plane3 = NormPlane(viewProj.M14 - viewProj.M12, viewProj.M24 - viewProj.M22, viewProj.M34 - viewProj.M32, viewProj.M44 - viewProj.M42),
                Plane4 = NormPlane(viewProj.M14 + viewProj.M13, viewProj.M24 + viewProj.M23, viewProj.M34 + viewProj.M33, viewProj.M44 + viewProj.M43),
                Plane5 = NormPlane(viewProj.M14 - viewProj.M13, viewProj.M24 - viewProj.M23, viewProj.M34 - viewProj.M33, viewProj.M44 - viewProj.M43),
                Camera = new Vector4(view.Inverted().ExtractTranslation(), znear),
                FocalPx = Math.Max(1f, 0.5f * Math.Max(1f, _rt.RenderHeight) * Math.Abs(vulkanProj.M22)),
                PixelTarget = Math.Max(0.25f, GameRenderer.MeshletErrorPixels),
                Flux = GameRenderer.MeshletFlux ? 1u : 0u,
                JobCount = (uint)jobs.Length,
                MaxVisible = ClusterLodMaxVisible,
                ScreenW = Math.Max(1f, ActiveRasterWidth),
                ScreenH = Math.Max(1f, ActiveRasterHeight)
            };
            _clusterParamBuffers[frame]!.Write(0, &parms, (ulong)sizeof(ClusterCullParams));

            WriteClusterLodDescriptors(frame);
            // Flux off is every leaf. Writing that list on the CPU avoids the compute
            // cut dropping clusters, which showed up as one scrap of triangles per sphere.
            if (parms.Flux == 0)
            {
                int max = ClusterLodMaxVisible;
                int needed = 0;
                for (int j = 0; j < jobs.Length; j++)
                    needed += (int)jobs[j].LeafCount;
                if (needed > max)
                    needed = max;
                int words = needed * 2;
                if (_clusterVisibleCpu.Length < words)
                    _clusterVisibleCpu = new uint[Math.Max(words, 256)];
                int w = 0;
                for (int j = 0; j < jobs.Length && w / 2 < max; j++)
                {
                    uint begin = jobs[j].ClusterBegin;
                    uint leaves = jobs[j].LeafCount;
                    for (uint i = 0; i < leaves && w / 2 < max; i++)
                    {
                        _clusterVisibleCpu[w++] = jobs[j].InstanceIndex;
                        _clusterVisibleCpu[w++] = begin + i;
                    }
                }
                int leafGroups = w / 2;
                if (leafGroups > 0)
                {
                    fixed (uint* p = _clusterVisibleCpu)
                        _clusterVisibleBuffers[frame]!.Write(0, p, (ulong)(w * 4));
                    var tasks = stackalloc MeshTaskDispatchCommand[ClusterMeshTaskDraws];
                    for (int d = 0; d < ClusterMeshTaskDraws; d++)
                    {
                        int chunkBase = d * ClusterMeshTaskChunk;
                        if (chunkBase < leafGroups)
                        {
                            int count = Math.Min(ClusterMeshTaskChunk, leafGroups - chunkBase);
                            tasks[d] = new MeshTaskDispatchCommand
                            {
                                GroupCountX = (uint)count,
                                GroupCountY = 1,
                                GroupCountZ = 1
                            };
                        }
                        else
                            tasks[d] = default;
                    }
                    _clusterIndirectBuffers[frame]!.Write(0, tasks, ClusterMeshIndirectBytes);
                    _clusterDispatchThisFrame = true;
                }
                LastFluxDrawnTris = leafTris;
                _clusterTriStatsReady[frame] = false;
                return;
            }

            var indirect = (GPUBufferVK)_clusterIndirectBuffers[frame]!;
            _vk.CmdFillBuffer(cmd, indirect.Inner.Buffer, 0, ClusterLodIndirectAlloc, 0);
            var fillBarrier = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.TransferWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = indirect.Inner.Buffer,
                Offset = 0,
                Size = ClusterLodIndirectAlloc
            };
            VulkanSync.BufferBarriers(_vk, cmd, new ReadOnlySpan<BufferMemoryBarrier>(&fillBarrier, 1),
                srcStageOverride: PipelineStageFlags2.TransferBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);

            Hal(cmd).BindComputePipeline(_halClusterCull);
            var ds = _clusterLodSets[frame];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halClusterCull, 0, 1, &ds);
            uint groups = ((uint)jobs.Length + 63u) / 64u;
            Hal(cmd).Dispatch(groups, 1, 1);

            var mid = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = indirect.Inner.Buffer,
                Offset = 0,
                Size = ClusterMeshIndirectBytes
            };
            VulkanSync.BufferBarriers(_vk, cmd, new ReadOnlySpan<BufferMemoryBarrier>(&mid, 1),
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);

            Hal(cmd).BindComputePipeline(_halClusterFinalize);
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halClusterFinalize, 0, 1, &ds);
            Hal(cmd).Dispatch(1, 1, 1);

            var visible = (GPUBufferVK)_clusterVisibleBuffers[frame]!;
            var toDraw = stackalloc BufferMemoryBarrier[2];
            toDraw[0] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = visible.Inner.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };
            toDraw[1] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.IndirectCommandReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = indirect.Inner.Buffer,
                Offset = 0,
                Size = ClusterMeshIndirectBytes
            };
            VulkanSync.BufferBarriers(_vk, cmd, new ReadOnlySpan<BufferMemoryBarrier>(toDraw, 2),
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.DrawIndirectBit | PipelineStageFlags2.MeshShaderBitExt);
            _clusterTriStatsReady[frame] = true;
            _clusterDispatchThisFrame = true;
        }

        int ReadClusterDrawnTris(int frame)
        {
            var buf = _clusterIndirectBuffers[frame];
            if (buf?.MappedData == null || buf.SizeBytes < ClusterLodIndirectAlloc)
                return LastFluxDrawnTris;
            uint tris = *(uint*)((byte*)buf.MappedData + ClusterMeshIndirectBytes);
            if (tris > 50_000_000u)
                return 0;
            return (int)tris;
        }

        void RecordClusterLodVis(CommandBuffer cmd, VisPushConstants push)
        {
            if (!_clusterDispatchThisFrame || _halClusterVis == null || _rt.Context.MeshShaderExtension == null)
                return;
            bool wireframe = GameRenderer.ViewportRenderMode == ViewportRenderMode.Wireframe
                && _halClusterVisWireframe != null;
            var pipe = wireframe ? _halClusterVisWireframe! : _halClusterVis;
            Hal(cmd).BindPipeline(pipe);
            // SetGraphicsDepthCullState(cmd, true, true, CullModeFlags.BackBit);
            SetGraphicsDepthCullState(cmd, true, true, CullModeFlags.None);
            var stages = Virtual3D.Graphics.ShaderStage.Vertex
                | Virtual3D.Graphics.ShaderStage.Fragment
                | Virtual3D.Graphics.ShaderStage.Task
                | Virtual3D.Graphics.ShaderStage.Mesh;
            Hal(cmd).PushConstants(pipe, stages, 0, (uint)sizeof(VisPushConstants), &push);
            var dsArr = stackalloc DescriptorSet[3];
            dsArr[0] = _resolveDescriptorSets[_frameIndex];
            dsArr[1] = _rt.TextureDescriptorSet;
            dsArr[2] = _clusterLodSets[_frameIndex];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, pipe, 0, 3, dsArr);
            _rt.Context.MeshShaderExtension.CmdDrawMeshTasksIndirect(
                cmd,
                ((GPUBufferVK)_clusterIndirectBuffers[_frameIndex]!).Inner.Buffer,
                0, (uint)ClusterMeshTaskDraws, 12);
        }

        void WriteClusterLodDescriptors(int frame)
        {
            var b0 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_instanceDataBuffers[frame]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b1 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_clusterJobBuffers[frame]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b2 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_clusterGpuBuffer!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b3 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_clusterVertBuffer!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b4 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_clusterTriBuffer!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b5 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_clusterVisibleBuffers[frame]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b6 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_clusterParamBuffers[frame]!).Inner.Buffer, Offset = 0, Range = (ulong)sizeof(ClusterCullParams) };
            var b7 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_clusterIndirectBuffers[frame]!).Inner.Buffer, Offset = 0, Range = ClusterLodIndirectAlloc };
            var writes = stackalloc WriteDescriptorSet[8];
            DescriptorBufferInfo* infos = stackalloc DescriptorBufferInfo[8] { b0, b1, b2, b3, b4, b5, b6, b7 };
            for (uint i = 0; i < 8; i++)
            {
                writes[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = _clusterLodSets[frame],
                    DstBinding = i,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.StorageBuffer,
                    PBufferInfo = &infos[i]
                };
            }
            UpdateDeferredDescriptorSet(_clusterLodSets[frame], new ReadOnlySpan<WriteDescriptorSet>(writes, 8));
        }

        static Vector4 NormPlane(float x, float y, float z, float w)
        {
            float len = MathF.Sqrt(x * x + y * y + z * z);
            if (len < 1e-8f)
                return new Vector4(x, y, z, w);
            return new Vector4(x / len, y / len, z / len, w / len);
        }
    }
}
