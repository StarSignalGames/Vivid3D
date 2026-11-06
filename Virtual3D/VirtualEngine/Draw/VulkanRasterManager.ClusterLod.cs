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
        // Clipmap level cut. 4 chunks cover Max, and one command is one page chunk.
        const int FluxLevelMax = 65535 * 4;
        const int FluxLevelChunks = 4;
        const int FluxPageCmdCap = 256;
        const int FluxCmdsPerPass = FluxPageCmdCap * FluxLevelChunks;
        const int FluxLevelSlices = 4;
        const uint ClusterMeshIndirectBytes = ClusterMeshTaskDraws * 12u;
        // Triangle counter sits after the indirect commands. The draw reads only the commands.
        const uint ClusterLodStatsBytes = 8u;
        const uint ClusterLodIndirectAlloc = ClusterMeshIndirectBytes + ClusterLodStatsBytes;
        // Selected cuts at or under this draw with the hardware vertex shader.
        const int ClusterHwMaxTris = 2_000_000;
        const int ClusterHwMaxJobs = 256;
        const int ClusterHwMaxInstance = 4096;
        const uint ClusterHwTriBytes = 24u;
        // Indexed draws start at this byte. It is the GLSL offset of HwIndirect.draws.
        const uint ClusterHwDrawOffset = 3120u;
        const uint ClusterHwIndirectBytes = 32768u;

        [StructLayout(LayoutKind.Sequential)]
        struct ClusterJob
        {
            public uint InstanceIndex;
            public uint ClusterBegin;
            public uint LeafCount;
            public uint TotalCount;
            public uint OriginalTris;
            public uint SelectedTris;
            public uint LeafTris;
            public uint Pad;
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
            public uint OriginalTris;
            public uint MaxInstance;
            /// <summary>Triangles of Flux meshes outside the view. Finalize subtracts them in full.</summary>
            public uint RemovedTris;
        }

        readonly Frustum _fluxJobFrustum = new();

        /// <summary>
        /// Cap parallel Flux cooks — NYBridge-scale scenes used to Task.Run one job per mesh
        /// (status bar flood + thread-pool thrash right after the scene becomes visible).
        /// </summary>
        const int ClusterLodCookMaxParallel = 2;
        static readonly object ClusterLodCookQueueGate = new();
        static readonly Queue<(Mesh Mesh, int Stamp)> ClusterLodCookQueue = new();
        static int ClusterLodCookRunning;

        bool _clusterLodReady;
        int _clusterVisSamples;
        DescriptorSetLayout _clusterLodSetLayout;
        DescriptorSet[] _clusterLodSets = new DescriptorSet[2];
        Virtual3D.Graphics.PipelineState? _halClusterCull;
        Virtual3D.Graphics.PipelineState? _halClusterFinalize;
        Virtual3D.Graphics.PipelineState? _halClusterVis;
        Virtual3D.Graphics.PipelineState? _halClusterVisHw;
        Virtual3D.Graphics.PipelineState? _halClusterExpand;
        Virtual3D.Graphics.PipelineState? _halClusterHwPrepare;
        Virtual3D.Graphics.PipelineState? _halClusterClaim;
        Virtual3D.Graphics.PipelineState? _halClusterVisWireframe;
        Virtual3D.Graphics.GPUBuffer? _clusterGpuBuffer;
        Virtual3D.Graphics.GPUBuffer? _clusterVertBuffer;
        Virtual3D.Graphics.GPUBuffer? _clusterTriBuffer;
        readonly Virtual3D.Graphics.GPUBuffer?[] _clusterJobBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _clusterVisibleBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _clusterIndirectBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _clusterParamBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _clusterHwTriBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _clusterHwIndirectBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        // Directional shadows draw this cut. 20M triangles covers Bench6's camera cut with room to spare.
        const int FluxShadowMaxSlots = 16384;
        const int FluxShadowMaxTris = 20_000_000;
        const ulong FluxShadowIndexCap = 512ul * 1024ul * 1024ul;
        [StructLayout(LayoutKind.Sequential)]
        struct FluxShadowPush
        {
            public uint Mode;
            public uint Count;
            public uint IndexBase;
            public uint MaxIndices;
            public uint OriginalTris;
            public uint RangeBase;
        }
        DescriptorPool _fluxShadowPool;
        DescriptorSetLayout _fluxShadowSetLayout;
        readonly DescriptorSet[] _fluxShadowSets = new DescriptorSet[2];
        readonly DescriptorSet[] _fluxViewCullSets = new DescriptorSet[2];
        readonly DescriptorSet[] _fluxCasterCullSets = new DescriptorSet[2];
        Virtual3D.Graphics.PipelineState? _halFluxShadow;
        bool _fluxShadowInitFailed;
        int _fluxShadowLogCount;
        readonly Virtual3D.Graphics.GPUBuffer?[] _fluxViewJobBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _fluxShadowJobBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _fluxViewParamBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _fluxShadowParamBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _fluxShadowInstanceBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _fluxVisibleBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _fluxIndirectBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _fluxRangeBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _fluxCursorBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _fluxIndexBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly List<ClusterJob> _fluxViewJobs = new();
        readonly List<ClusterJob> _fluxShadowJobs = new();
        InstanceData[] _fluxShadowInstanceCpu = Array.Empty<InstanceData>();
        float _fluxViewFocalPx;
        Vector4 _fluxViewCamera;
        readonly List<ClusterGpu> _clusterGpu = new();
        readonly List<uint> _clusterVerts = new();
        readonly List<uint> _clusterTris = new();
        int _clusterCookStamp = -1;
        int _clusterGpuUploaded;
        int _clusterVertsUploaded;
        int _clusterTrisUploaded;
        readonly List<ClusterJob> _clusterJobs = new();
        uint[] _clusterVisibleCpu = Array.Empty<uint>();
        int _cachedMeshletRevision = -1;
        bool _clusterDispatchThisFrame;
        int _fluxCullPoseKey;
        int _fluxLodSubmittedPose;
        bool _fluxLodRefresh;
        Vector4 _fluxShadowCamera;
        float _fluxShadowFocal = 1f;
        float _fluxShadowTarget = 1f;
        readonly Virtual3D.Graphics.GPUBuffer?[] _fluxJobBoundBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _fluxLodStamps = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _fluxLodDirty = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly List<FluxAabb>[] _fluxPrevAabb = { new List<FluxAabb>(), new List<FluxAabb>() };
        readonly List<FluxAabb> _fluxCurrAabb = new List<FluxAabb>();
        readonly List<FluxAabb> _fluxGoneAabb = new List<FluxAabb>();
        readonly HashSet<uint> _fluxLiveIds = new HashSet<uint>();
        readonly List<Vector4> _fluxJobBounds = new List<Vector4>();
        struct FluxAabb
        {
            public uint Instance;
            public Vector4 Min;
            public Vector4 Max;
        }
        bool _fluxDirectionalDeferred;
        bool _fluxPageReady;
        DescriptorSetLayout _fluxPageSetLayout;
        DescriptorSetLayout _fluxPageArgsLayout;
        DescriptorPool _fluxPagePool;
        readonly DescriptorSet[] _fluxPageSets = new DescriptorSet[64];
        readonly DescriptorSet[] _fluxPageArgSets = new DescriptorSet[64];
        readonly Virtual3D.Graphics.GPUBuffer?[] _fluxPageArgs = new Virtual3D.Graphics.GPUBuffer?[2];
        readonly Virtual3D.Graphics.GPUBuffer?[] _fluxLevelCuts = new Virtual3D.Graphics.GPUBuffer?[2];
        DescriptorSetLayout _fluxLevelLayout;
        readonly DescriptorSet[] _fluxLevelSets = new DescriptorSet[2 * FluxLevelSlices];
        Virtual3D.Graphics.PipelineState? _halFluxPage;
        Virtual3D.Graphics.PipelineState? _halFluxPageArgs;
        Virtual3D.Graphics.PipelineState? _halFluxLevel;
        int _fluxPageLogCount;
        bool _clusterClaimArmed;
        int _clusterHwJobs;
        uint[] _clusterJobOfInst = Array.Empty<uint>();
        public int LastFluxOriginalTris { get; private set; }
        public int LastFluxDrawnTris { get; private set; }
        string _fluxSkipNote = "";
        readonly bool[] _clusterTriStatsReady = new bool[2];
        /// <summary>Indexed vis draw had its index count cleared for at least one mesh. Native vis does not emit the mesh shader, so the C# vis path must run.</summary>
        bool _clusterLodDrawsInIndirect;

        void SyncClusterVisSampleCount()
        {
            if (!_clusterLodReady || _halClusterVis == null || Graphics == null)
                return;
            int samples = Math.Max(1, _rt.SceneMsaaSamples);
            if (samples == _clusterVisSamples)
                return;

            Virtual3D.Graphics.PipelineState? vis = null;
            Virtual3D.Graphics.PipelineState? wire = null;
            Virtual3D.Graphics.PipelineState? hw = null;
            try
            {
                var dynamic = Virtual3D.Graphics.DynamicStateFlags.None;
                if (_rt.Context.SupportsExtendedDynamicState)
                {
                    dynamic = Virtual3D.Graphics.DynamicStateFlags.DepthTest
                        | Virtual3D.Graphics.DynamicStateFlags.DepthWrite
                        | Virtual3D.Graphics.DynamicStateFlags.CullMode;
                }
                using var meshModule = Graphics.CreateShaderModule(VulkanShaderCompiler.LoadShaderBytes("cluster_lod_vis.mesh.spv"));
                using var fragModule = Graphics.CreateShaderModule(VulkanShaderCompiler.LoadShaderBytes("cluster_lod_vis.frag.spv"));
                using var wireMeshModule = Graphics.CreateShaderModule(VulkanShaderCompiler.LoadShaderBytes("cluster_lod_vis_wire.mesh.spv"));
                using var wireModule = Graphics.CreateShaderModule(VulkanShaderCompiler.LoadShaderBytes("cluster_lod_vis_wire.frag.spv"));
                var desc = new Virtual3D.Graphics.GraphicsPipelineDesc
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
                    Cull = Virtual3D.Graphics.CullMode.None,
                    DepthCompare = Virtual3D.Graphics.CompareOp.Less,
                    DepthTest = true,
                    DepthWrite = true,
                    Dynamic = dynamic,
                    SampleCount = samples
                };
                vis = Graphics.CreateGraphicsPipeline(desc);
                try
                {
                    desc.MS = wireMeshModule;
                    desc.FS = wireModule;
                    wire = Graphics.CreateGraphicsPipeline(desc);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ClusterLod] wireframe sample change failed: " + ex.Message);
                }
                if (_halClusterVisHw != null)
                {
                    using var hwVertModule = Graphics.CreateShaderModule(VulkanShaderCompiler.LoadShaderBytes("cluster_lod_vis_hw.vert.spv"));
                    using var hwFragModule = Graphics.CreateShaderModule(VulkanShaderCompiler.LoadShaderBytes("cluster_lod_vis_hw.frag.spv"));
                    desc.MS = null;
                    desc.TS = null;
                    desc.VS = hwVertModule;
                    desc.FS = hwFragModule;
                    hw = Graphics.CreateGraphicsPipeline(desc);
                }

                _halClusterVis?.Dispose();
                _halClusterVisWireframe?.Dispose();
                _halClusterVis = vis;
                _halClusterVisWireframe = wire;
                vis = null;
                wire = null;
                if (hw != null)
                {
                    _halClusterVisHw?.Dispose();
                    _halClusterVisHw = hw;
                    hw = null;
                }
                _clusterVisSamples = samples;
            }
            catch (Exception ex)
            {
                vis?.Dispose();
                wire?.Dispose();
                hw?.Dispose();
                Console.WriteLine("[ClusterLod] sample change failed: " + ex.Message);
                _halClusterVis?.Dispose();
                _halClusterVisWireframe?.Dispose();
                _halClusterVisHw?.Dispose();
                _halClusterVis = null;
                _halClusterVisWireframe = null;
                _halClusterVisHw = null;
                _clusterLodReady = false;
            }
        }

        void InitClusterLodPipeline()
        {
            if (_minimalToolPreview || !_rt.Context.SupportsMeshShaders)
                return;
            try
            {
                var bindings = stackalloc DescriptorSetLayoutBinding[14];
                for (uint i = 0; i < 14; i++)
                {
                    bindings[i] = new DescriptorSetLayoutBinding
                    {
                        Binding = i,
                        DescriptorType = DescriptorType.StorageBuffer,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.ComputeBit | ShaderStageFlags.MeshBitExt
                            | ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit
                    };
                }
                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = 14,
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
                    new[] { _clusterLodSetLayout },
                    new[]
                    {
                        new Virtual3D.Graphics.PushConstantRangeDesc
                        {
                            Stages = Virtual3D.Graphics.ShaderStage.Compute,
                            Offset = 0,
                            Size = 4
                        }
                    });
                _halClusterClaim = CreateComputePipeline(
                    VulkanShaderCompiler.LoadShaderBytes("cluster_lod_claim.comp.spv"),
                    new[] { _clusterLodSetLayout },
                    new[]
                    {
                        new Virtual3D.Graphics.PushConstantRangeDesc
                        {
                            Stages = Virtual3D.Graphics.ShaderStage.Compute,
                            Offset = 0,
                            Size = 4
                        }
                    });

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
                _clusterVisSamples = samples;
                _clusterLodReady = _halClusterCull != null && _halClusterFinalize != null && _halClusterVis != null
                    && _halClusterClaim != null;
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
                    try
                    {
                        _halClusterExpand = CreateComputePipeline(
                            VulkanShaderCompiler.LoadShaderBytes("cluster_lod_expand.comp.spv"),
                            new[] { _clusterLodSetLayout });
                        _halClusterHwPrepare = CreateComputePipeline(
                            VulkanShaderCompiler.LoadShaderBytes("cluster_lod_hw_prepare.comp.spv"),
                            new[] { _clusterLodSetLayout });
                        var hwVert = VulkanShaderCompiler.LoadShaderBytes("cluster_lod_vis_hw.vert.spv");
                        var hwFrag = VulkanShaderCompiler.LoadShaderBytes("cluster_lod_vis_hw.frag.spv");
                        using var hwVertModule = Graphics.CreateShaderModule(hwVert);
                        using var hwFragModule = Graphics.CreateShaderModule(hwFrag);
                        var hwDesc = clusterVisDesc;
                        hwDesc.MS = null;
                        hwDesc.TS = null;
                        hwDesc.VS = hwVertModule;
                        hwDesc.FS = hwFragModule;
                        _halClusterVisHw = Graphics.CreateGraphicsPipeline(hwDesc);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("[ClusterLod] hardware cut failed: " + ex.Message);
                        _halClusterExpand?.Dispose();
                        _halClusterExpand = null;
                        _halClusterHwPrepare?.Dispose();
                        _halClusterHwPrepare = null;
                        _halClusterVisHw?.Dispose();
                        _halClusterVisHw = null;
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
            _clusterVisSamples = 0;
            _halClusterCull?.Dispose();
            _halClusterFinalize?.Dispose();
            _halClusterVis?.Dispose();
            _halClusterVisHw?.Dispose();
            _halClusterExpand?.Dispose();
            _halClusterHwPrepare?.Dispose();
            _halClusterClaim?.Dispose();
            _halClusterVisWireframe?.Dispose();
            _halClusterCull = null;
            _halClusterFinalize = null;
            _halClusterVis = null;
            _halClusterVisHw = null;
            _halClusterExpand = null;
            _halClusterHwPrepare = null;
            _halClusterClaim = null;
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
                _clusterHwTriBuffers[i]?.Dispose();
                _clusterHwIndirectBuffers[i]?.Dispose();
                _fluxViewJobBuffers[i]?.Dispose();
                _fluxShadowJobBuffers[i]?.Dispose();
                _fluxViewParamBuffers[i]?.Dispose();
                _fluxShadowParamBuffers[i]?.Dispose();
                _fluxShadowInstanceBuffers[i]?.Dispose();
                _fluxVisibleBuffers[i]?.Dispose();
                _fluxIndirectBuffers[i]?.Dispose();
                _fluxRangeBuffers[i]?.Dispose();
                _fluxCursorBuffers[i]?.Dispose();
                _fluxIndexBuffers[i]?.Dispose();
            }
            _halFluxShadow?.Dispose();
            _halFluxShadow = null;
            if (_fluxShadowPool.Handle != 0)
                _vk.DestroyDescriptorPool(_device, _fluxShadowPool, null);
            if (_fluxShadowSetLayout.Handle != 0)
                _vk.DestroyDescriptorSetLayout(_device, _fluxShadowSetLayout, null);
            _fluxShadowPool = default;
            _fluxShadowSetLayout = default;
        }

        bool MeshDrawsAsClusterLod(Mesh? mesh, bool install)
        {
            if (!_clusterLodReady || !GameRenderer.MeshletsEnabled || mesh == null)
                return false;
            if (mesh.ClusterLodFailed && mesh.ClusterLodCookStamp == GameRenderer.MeshletCookStamp)
                return false;
            var asset = EnsureClusterLod(mesh, install);
            return asset != null && asset.LeafCount > 0;
        }

        /// <summary>
        /// A finished cook is waiting. The draw list must be rebuilt in the same pass that
        /// installs it, or the full mesh and the Flux cut both stay on screen.
        /// </summary>
        bool ClusterLodCookWaiting()
        {
            int stamp = GameRenderer.MeshletCookStamp;
            for (int i = 0; i < _globalMeshes.Count; i++)
            {
                var mesh = _globalMeshes[i];
                if (mesh == null)
                    continue;
                if (mesh.ClusterLod != null && mesh.ClusterLodCookStamp == stamp)
                    continue;
                lock (mesh.ClusterLodGate)
                {
                    if (mesh.ClusterLodReadyStamp == stamp)
                        return true;
                }
            }
            return false;
        }

        ClusterLodAsset? EnsureClusterLod(Mesh mesh, bool install)
        {
            int stamp = GameRenderer.MeshletCookStamp;
            if (mesh.ClusterLod != null && mesh.ClusterLodCookStamp == stamp)
                return mesh.ClusterLod;
            if (mesh.ClusterLodFailed && mesh.ClusterLodCookStamp == stamp)
                return null;
            // Cull and the mesh-shader dispatch only read a cook the draw-list rebuild already
            // installed. Installing here would add the cut on top of the full mesh.
            if (!install)
                return null;
            if (_clusterCookStamp != stamp)
            {
                _clusterGpu.Clear();
                _clusterVerts.Clear();
                _clusterTris.Clear();
                _clusterGpuUploaded = 0;
                _clusterVertsUploaded = 0;
                _clusterTrisUploaded = 0;
                _clusterCookStamp = stamp;
            }
            mesh.ClusterLod = null;
            mesh.ClusterLodFailed = false;
            if (mesh.IsSkeletal)
                return null;
            if (mesh.TriangleCount < GameRenderer.MeshletTriangleThreshold)
                return null;

            ClusterLodAsset? cooked = null;
            bool cookedFailed = false;
            lock (mesh.ClusterLodGate)
            {
                if (mesh.ClusterLodReadyStamp == stamp)
                {
                    cooked = mesh.ClusterLodReady;
                    cookedFailed = mesh.ClusterLodReadyFailed || cooked == null;
                    mesh.ClusterLodReady = null;
                    mesh.ClusterLodReadyStamp = -1;
                    mesh.ClusterLodReadyFailed = false;
                }
            }
            if (cookedFailed)
            {
                mesh.ClusterLodFailed = true;
                mesh.ClusterLodCookStamp = stamp;
                return null;
            }
            if (cooked != null)
                return InstallClusterLod(mesh, cooked, stamp);

            // A cook that ended without a result used to leave the stamp set, so every
            // later attempt returned here and the mesh stayed on the full draw.
            if (mesh.ClusterLodCookingStamp == stamp && System.Threading.Volatile.Read(ref mesh.ClusterLodCookActive) == 0)
                mesh.ClusterLodCookingStamp = -1;

            if (mesh.ClusterLodCookingStamp == stamp)
                return null;

            if (Virtual3D.Core.ProjectInfo.Mode == Virtual3D.Core.EngineMode.Editor
                && !Virtual3D.Core.ProjectInfo.IsStandaloneGamePlayer)
            {
                mesh.ClusterLodCookingStamp = stamp;
                mesh.ClusterLodFailReason = "";
                System.Threading.Interlocked.Exchange(ref mesh.ClusterLodCookActive, 1);
                EnqueueClusterLodCook(mesh, stamp);
                return null;
            }

            ClusterLodAsset? asset;
            try
            {
                asset = ClusterLodBuilder.Build(mesh);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ClusterLod] build failed for mesh " + mesh.MeshId + ": " + ex.Message);
                mesh.ClusterLodFailed = true;
                mesh.ClusterLodCookStamp = stamp;
                return null;
            }
            if (asset == null || asset.LeafCount == 0 || asset.Clusters.Length == 0)
            {
                mesh.ClusterLodFailed = true;
                mesh.ClusterLodCookStamp = stamp;
                return null;
            }
            return InstallClusterLod(mesh, asset, stamp);
        }

        static void EnqueueClusterLodCook(Mesh mesh, int stamp)
        {
            lock (ClusterLodCookQueueGate)
            {
                ClusterLodCookQueue.Enqueue((mesh, stamp));
                PumpClusterLodCookQueue();
            }
        }

        static void PumpClusterLodCookQueue()
        {
            while (ClusterLodCookRunning < ClusterLodCookMaxParallel && ClusterLodCookQueue.Count > 0)
            {
                var (mesh, stamp) = ClusterLodCookQueue.Dequeue();
                if (mesh.ClusterLodCookingStamp != stamp
                    || System.Threading.Volatile.Read(ref mesh.ClusterLodCookActive) == 0)
                {
                    System.Threading.Interlocked.Exchange(ref mesh.ClusterLodCookActive, 0);
                    continue;
                }

                ClusterLodCookRunning++;
                int triCount = mesh.TriangleCount;
                try
                {
                    Virtual3D.Core.EngineJobProgress.RunEditorAsync(
                        "Flux " + triCount.ToString("N0") + " tris",
                        () =>
                        {
                            try
                            {
                                CookClusterLod(mesh, stamp);
                            }
                            finally
                            {
                                lock (ClusterLodCookQueueGate)
                                {
                                    ClusterLodCookRunning = Math.Max(0, ClusterLodCookRunning - 1);
                                    PumpClusterLodCookQueue();
                                }
                            }
                        },
                        "Clustering");
                }
                catch (Exception ex)
                {
                    ClusterLodCookRunning = Math.Max(0, ClusterLodCookRunning - 1);
                    System.Threading.Interlocked.Exchange(ref mesh.ClusterLodCookActive, 0);
                    mesh.ClusterLodCookingStamp = -1;
                    mesh.ClusterLodFailReason = ex.Message;
                    Console.WriteLine("[ClusterLod] cook start failed for mesh " + mesh.MeshId + ": " + ex.Message);
                }
            }
        }

        static void CookClusterLod(Mesh mesh, int stamp)
        {
            ClusterLodAsset? asset = null;
            bool failed = false;
            try
            {
                asset = ClusterLodBuilder.Build(mesh, (p, status) =>
                    Virtual3D.Core.EngineJobProgress.ReportCurrent(p, status));
                if (asset == null || asset.LeafCount == 0 || asset.Clusters.Length == 0)
                {
                    failed = true;
                    if (mesh.Indices == null || mesh.Indices.Length < 3)
                        mesh.ClusterLodFailReason = "no indices";
                    else if (!MeshOptNative.IsAvailable)
                        mesh.ClusterLodFailReason = MeshOptNative.LoadError.Length == 0
                            ? "meshopt unavailable"
                            : MeshOptNative.LoadError;
                    else
                        mesh.ClusterLodFailReason = "no clusters";
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[ClusterLod] build failed for mesh " + mesh.MeshId + ": " + ex.Message);
                mesh.ClusterLodFailReason = ex.Message;
                failed = true;
            }

            lock (mesh.ClusterLodGate)
            {
                if (mesh.ClusterLodCookingStamp == stamp)
                {
                    mesh.ClusterLodReady = failed ? null : asset;
                    mesh.ClusterLodReadyFailed = failed;
                    mesh.ClusterLodReadyStamp = stamp;
                }
            }
            System.Threading.Interlocked.Exchange(ref mesh.ClusterLodCookActive, 0);
        }

        ClusterLodAsset? InstallClusterLod(Mesh mesh, ClusterLodAsset asset, int stamp)
        {
            VSM.FluxShadowLod.Build(mesh, asset.Clusters, asset.VertexIds, asset.PackedTris);
            asset.CookStamp = stamp;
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
            mesh.ClusterLodCookStamp = stamp;
            return asset;
        }

        void UploadClusterAtlas()
        {
            var usage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit;
            var mem = MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
            // Write list spans directly — GetRange().ToArray() on Flux cook install was a
            // multi-MB alloc hitch while running into newly visible bridge meshes.
            if (_clusterGpu.Count > _clusterGpuUploaded)
            {
                ulong need = (ulong)(_clusterGpu.Count * sizeof(ClusterGpu));
                bool grew = _clusterGpuBuffer == null || _clusterGpuBuffer.SizeBytes < need;
                int from = grew ? 0 : _clusterGpuUploaded;
                EnsureBvhBuffer(ref _clusterGpuBuffer, need, usage, "clod.Clusters", mem);
                var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_clusterGpu).Slice(from);
                if (span.Length > 0)
                {
                    fixed (ClusterGpu* p = span)
                        _clusterGpuBuffer!.Write((ulong)(from * sizeof(ClusterGpu)), p, (ulong)(span.Length * sizeof(ClusterGpu)));
                }
                _clusterGpuUploaded = _clusterGpu.Count;
            }
            if (_clusterVerts.Count > _clusterVertsUploaded)
            {
                ulong need = (ulong)Math.Max(16, _clusterVerts.Count * 4);
                bool grew = _clusterVertBuffer == null || _clusterVertBuffer.SizeBytes < need;
                int from = grew ? 0 : _clusterVertsUploaded;
                EnsureBvhBuffer(ref _clusterVertBuffer, need, usage, "clod.Verts", mem);
                var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_clusterVerts).Slice(from);
                if (span.Length > 0)
                {
                    fixed (uint* p = span)
                        _clusterVertBuffer!.Write((ulong)(from * 4), p, (ulong)(span.Length * 4));
                }
                _clusterVertsUploaded = _clusterVerts.Count;
            }
            if (_clusterTris.Count > _clusterTrisUploaded)
            {
                ulong need = (ulong)Math.Max(16, _clusterTris.Count * 4);
                bool grew = _clusterTriBuffer == null || _clusterTriBuffer.SizeBytes < need;
                int from = grew ? 0 : _clusterTrisUploaded;
                EnsureBvhBuffer(ref _clusterTriBuffer, need, usage, "clod.Tris", mem);
                var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_clusterTris).Slice(from);
                if (span.Length > 0)
                {
                    fixed (uint* p = span)
                        _clusterTriBuffer!.Write((ulong)(from * 4), p, (ulong)(span.Length * 4));
                }
                _clusterTrisUploaded = _clusterTris.Count;
            }
        }

        void DispatchClusterLodCull(CommandBuffer cmd, Matrix4 view, Matrix4 vulkanProj)
        {
            _clusterDispatchThisFrame = false;
            _clusterHwJobs = 0;
            _clusterClaimArmed = false;
            if (!_clusterLodReady || !GameRenderer.MeshletsEnabled || _halClusterCull == null || _halClusterFinalize == null)
                return;
            if (_instanceDataBuffers[_frameIndex] == null)
                return;

            _clusterJobs.Clear();
            _fluxJobBounds.Clear();
            _fluxCurrAabb.Clear();
            Matrix4 viewProj = view * vulkanProj;
            _fluxJobFrustum.Extract(viewProj);
            int sceneTris = 0;
            int offScreenTris = 0;
            int leafTris = 0;
            uint maxInstance = 0;
            int below = 0, failed = 0, cooking = 0, installed = 0, maxTris = 0;
            string failReason = "";
            bool deferCut = false;
            int threshold = GameRenderer.MeshletTriangleThreshold;
            int stamp = GameRenderer.MeshletCookStamp;
            Mesh? seenA = null, seenB = null;
            int regular = _instanceVertexList.Count;
            for (int i = 0; i < regular && i < _instanceDataList.Count; i++)
            {
                if ((_instanceDataList[i].Flags & InstanceFlagSkeletal) != 0)
                    continue;
                uint meshIdx = _instanceDataList[i].MeshIndex;
                Mesh? mesh = _globalMeshes.Count > (int)meshIdx ? _globalMeshes[(int)meshIdx] : null;
                if (mesh == null)
                    continue;
                sceneTris += mesh.TriangleCount;
                bool haveCut = mesh.ClusterLod != null && mesh.ClusterLodCookStamp == stamp && mesh.ClusterLod.LeafCount > 0;
                if (haveCut && deferCut)
                    continue;
                if (!haveCut)
                {
                    int tris = mesh.TriangleCount;
                    if (tris > maxTris)
                        maxTris = tris;
                    bool first = mesh != seenA && mesh != seenB;
                    if (first)
                    {
                        if (seenA == null) seenA = mesh;
                        else seenB = mesh;
                    }
                    if (tris < threshold)
                    {
                        if (first) below++;
                        continue;
                    }
                    if (mesh.ClusterLodFailed && mesh.ClusterLodCookStamp == stamp)
                    {
                        if (first)
                        {
                            failed++;
                            if (failReason.Length == 0)
                                failReason = mesh.ClusterLodFailReason;
                        }
                        continue;
                    }
                    if (!first)
                        continue;
                    bool hadAsset = haveCut;
                    var cookedNow = EnsureClusterLod(mesh, install: true);
                    if (cookedNow != null && cookedNow.LeafCount > 0 && !hadAsset)
                    {
                        // The indexed mesh for this frame is already recorded. Installing the
                        // cut on top of it draws both. The next rebuild marks those draws.
                        // One install/rebuild per frame — running the bridge used to stack
                        // several Flux installs + full resolve rebuilds in one hitch.
                        installed++;
                        deferCut = true;
                        _forceResolveBufferRebuild = true;
                        break;
                    }
                    if (mesh.ClusterLodCookingStamp == stamp && mesh.ClusterLod == null)
                        cooking++;
                    else if (mesh.ClusterLodFailed)
                    {
                        failed++;
                        if (failReason.Length == 0)
                            failReason = mesh.ClusterLodFailReason;
                    }
                    continue;
                }
                if (!MeshDrawsAsClusterLod(mesh, install: false) || mesh.ClusterLod == null)
                    continue;
                var asset = mesh.ClusterLod;
                int meshLeaves = asset.LeafTris;
                if (meshLeaves <= 0)
                {
                    int leaves = Math.Min(asset.LeafCount, asset.Clusters.Length);
                    for (int c = 0; c < leaves; c++)
                        meshLeaves += (int)asset.Clusters[c].TriCount;
                    asset.LeafTris = meshLeaves;
                }
                var world = mesh.LocalAABB.Transform(_instanceDataList[i].Model);
                // One workgroup per instance is the expensive part. An off-screen
                // sphere never becomes a job, so it is not walked or drawn.
                if (!_fluxJobFrustum.Intersects(world))
                {
                    offScreenTris += mesh.TriangleCount;
                    continue;
                }
                leafTris += meshLeaves;
                maxInstance = Math.Max(maxInstance, (uint)i + 1u);
                _clusterJobs.Add(new ClusterJob
                {
                    InstanceIndex = (uint)i,
                    ClusterBegin = (uint)asset.Offset,
                    LeafCount = (uint)asset.LeafCount,
                    TotalCount = (uint)asset.Count,
                    OriginalTris = (uint)Math.Max(mesh.TriangleCount, 0),
                    LeafTris = (uint)Math.Max(meshLeaves, 0)
                });
                var box = new FluxAabb
                {
                    Instance = (uint)i,
                    Min = new Vector4(world.Min, 0f),
                    Max = new Vector4(world.Max, 0f)
                };
                _fluxJobBounds.Add(box.Min);
                _fluxJobBounds.Add(box.Max);
                if ((_instanceDataList[i].Flags & InstanceFlagShadowCaster) != 0)
                    _fluxCurrAabb.Add(box);
            }
            _fluxSkipNote = _clusterJobs.Count > 0
                ? "running"
                : "below=" + below.ToString() + " fail=" + failed.ToString()
                    + " cook=" + cooking.ToString() + " installed=" + installed.ToString()
                    + " maxTris=" + maxTris.ToString() + " th=" + threshold.ToString()
                    + (failReason.Length == 0 ? "" : " " + failReason);
            if (_clusterJobs.Count == 0)
            {
                LastFluxOriginalTris = offScreenTris > 0 ? sceneTris : 0;
                LastFluxDrawnTris = offScreenTris > 0 ? Math.Max(0, sceneTris - offScreenTris) : 0;
                return;
            }
            LastFluxOriginalTris = sceneTris;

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
            EnsureBvhBuffer(ref _clusterVisibleBuffers[frame], (ulong)ClusterLodMaxVisible * 8ul * 2ul, storage, "clod.Visible", mem);
            EnsureBvhBuffer(ref _clusterIndirectBuffers[frame], ClusterLodIndirectAlloc,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferDstBit,
                "clod.Indirect", mem);
            EnsureBvhBuffer(ref _clusterParamBuffers[frame], (ulong)sizeof(ClusterCullParams), storage, "clod.Params", mem);
            var hwIndirectUsage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferDstBit;
            EnsureBvhBuffer(ref _clusterHwIndirectBuffers[frame], ClusterHwIndirectBytes, hwIndirectUsage, "clod.HwIndirect", mem);
            var indexUsage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit | BufferUsageFlags.IndexBufferBit;
            EnsureBvhBuffer(ref _clusterHwTriBuffers[frame], (ulong)ClusterHwMaxTris * ClusterHwTriBytes, indexUsage, "clod.HwTris", mem);
            WriteFluxWins(frame, 0);
            _clusterClaimArmed = true;

            var jobs = _clusterJobs.ToArray();
            fixed (ClusterJob* p = jobs)
                _clusterJobBuffers[frame]!.Write(0, p, (ulong)(jobs.Length * sizeof(ClusterJob)));

            float znear = 0.05f;
            bool indexedCut = _halClusterExpand != null && _halClusterHwPrepare != null && _halClusterVisHw != null
                && GameRenderer.ViewportRenderMode != ViewportRenderMode.Wireframe
                && jobs.Length > 0 && jobs.Length <= ClusterHwMaxJobs;
            uint highestInstance = 0;
            for (int j = 0; j < jobs.Length; j++)
                highestInstance = Math.Max(highestInstance, jobs[j].InstanceIndex);
            if (highestInstance >= ClusterHwMaxInstance)
                indexedCut = false;
            if (indexedCut)
            {
                if (_clusterJobOfInst.Length < ClusterHwMaxInstance)
                    _clusterJobOfInst = new uint[ClusterHwMaxInstance];
                Array.Fill(_clusterJobOfInst, 0xFFFFFFFFu);
                for (int j = 0; j < jobs.Length; j++)
                    _clusterJobOfInst[jobs[j].InstanceIndex] = (uint)j;
                const ulong jobOfInstOffset = 8240;
                fixed (uint* map = _clusterJobOfInst)
                    _clusterHwIndirectBuffers[frame]!.Write(jobOfInstOffset, map, (ulong)(_clusterJobOfInst.Length * 4));
                _clusterHwJobs = jobs.Length;
            }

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
                Pad = indexedCut ? 1u : 0u,
                ScreenW = Math.Max(1f, ActiveRasterWidth),
                ScreenH = Math.Max(1f, ActiveRasterHeight),
                OriginalTris = (uint)Math.Max(sceneTris, 0),
                MaxInstance = maxInstance,
                RemovedTris = (uint)Math.Max(offScreenTris, 0)
            };
            _clusterParamBuffers[frame]!.Write(0, &parms, (ulong)sizeof(ClusterCullParams));
            // Shadow pages must use this same camera. A coarser cell kept the previous cut
            // and the new surface caught its own shadow.
            _fluxShadowCamera = parms.Camera;
            _fluxShadowFocal = parms.FocalPx;
            _fluxShadowTarget = parms.PixelTarget;
            _fluxCullPoseKey = BitConverter.SingleToInt32Bits(parms.Camera.X);
            _fluxCullPoseKey = _fluxCullPoseKey * 397 ^ BitConverter.SingleToInt32Bits(parms.Camera.Y);
            _fluxCullPoseKey = _fluxCullPoseKey * 397 ^ BitConverter.SingleToInt32Bits(parms.Camera.Z);
            _fluxCullPoseKey = _fluxCullPoseKey * 397 ^ BitConverter.SingleToInt32Bits(parms.FocalPx);
            _fluxCullPoseKey = _fluxCullPoseKey * 397 ^ BitConverter.SingleToInt32Bits(parms.PixelTarget);

            PrepareFluxLodChange(cmd, frame, parms.Flux != 0);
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
                _clusterHwJobs = 0;
                WriteFluxWins(frame, 1);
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
            VulkanSync.MemoryBarrier(_vk, cmd,
                AccessFlags.HostWriteBit | AccessFlags.TransferWriteBit,
                AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                srcStageOverride: PipelineStageFlags2.HostBit | PipelineStageFlags2.TransferBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);

            Hal(cmd).BindComputePipeline(_halClusterCull);
            var ds = _clusterLodSets[frame];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halClusterCull, 0, 1, &ds);
            // One workgroup per instance. X is capped at the required device limit; Y continues the list.
            uint jobCount = (uint)jobs.Length;
            const uint jobChunk = 65535u;
            uint jobRows = (jobCount + jobChunk - 1u) / jobChunk;
            uint jobCols = jobRows <= 1u ? jobCount : jobChunk;
            Hal(cmd).Dispatch(jobCols, jobRows, 1);

            var jobBuf = (GPUBufferVK)_clusterJobBuffers[frame]!;
            var visibleBuf = (GPUBufferVK)_clusterVisibleBuffers[frame]!;
            var stampBuf = (GPUBufferVK)_fluxLodStamps[frame]!;
            var hwBuf = (GPUBufferVK)_clusterHwIndirectBuffers[frame]!;
            GPUBufferVK[] fluxBufs = { indirect, jobBuf, visibleBuf, stampBuf, hwBuf };
            ulong[] fluxSizes =
            {
                ClusterLodIndirectAlloc, jobBuf.SizeBytes, visibleBuf.SizeBytes,
                stampBuf.SizeBytes, ClusterHwIndirectBytes
            };
            var fluxBars = stackalloc BufferMemoryBarrier[5];
            for (int b = 0; b < 5; b++)
            {
                fluxBars[b] = new BufferMemoryBarrier
                {
                    SType = StructureType.BufferMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Buffer = fluxBufs[b].Inner.Buffer,
                    Offset = 0,
                    Size = fluxSizes[b]
                };
            }
            var fluxSpan = new ReadOnlySpan<BufferMemoryBarrier>(fluxBars, 5);
            VulkanSync.BufferBarriers(_vk, cmd, fluxSpan,
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);
            Hal(cmd).BindComputePipeline(_halClusterFinalize);
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halClusterFinalize, 0, 1, &ds);
            uint decideMode = 0;
            Hal(cmd).PushConstants(_halClusterFinalize, Virtual3D.Graphics.ShaderStage.Compute, 0, 4, &decideMode);
            Hal(cmd).Dispatch(1, 1, 1);

            VulkanSync.BufferBarriers(_vk, cmd, fluxSpan,
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);
            uint compactMode = 1;
            Hal(cmd).PushConstants(_halClusterFinalize, Virtual3D.Graphics.ShaderStage.Compute, 0, 4, &compactMode);
            Hal(cmd).Dispatch((uint)((ClusterLodMaxVisible + 255) / 256), 1, 1);

            VulkanSync.BufferBarriers(_vk, cmd, fluxSpan,
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);
            uint splitMode = 2;
            Hal(cmd).PushConstants(_halClusterFinalize, Virtual3D.Graphics.ShaderStage.Compute, 0, 4, &splitMode);
            Hal(cmd).Dispatch(1, 1, 1);

            var hwIndirect = _clusterHwIndirectBuffers[frame] as GPUBufferVK;
            if (parms.Pad != 0 && _halClusterExpand != null && hwIndirect != null)
            {
                var toExpand = stackalloc BufferMemoryBarrier[3];
                toExpand[0] = new BufferMemoryBarrier
                {
                    SType = StructureType.BufferMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.IndirectCommandReadBit,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Buffer = indirect.Inner.Buffer,
                    Offset = 0,
                    Size = ClusterLodIndirectAlloc
                };
                toExpand[1] = new BufferMemoryBarrier
                {
                    SType = StructureType.BufferMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.IndirectCommandReadBit,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Buffer = hwIndirect.Inner.Buffer,
                    Offset = 0,
                    Size = ClusterHwIndirectBytes
                };
                toExpand[2] = new BufferMemoryBarrier
                {
                    SType = StructureType.BufferMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.ShaderReadBit,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Buffer = ((GPUBufferVK)_clusterVisibleBuffers[frame]!).Inner.Buffer,
                    Offset = 0,
                    Size = Vk.WholeSize
                };
                VulkanSync.BufferBarriers(_vk, cmd, new ReadOnlySpan<BufferMemoryBarrier>(toExpand, 3),
                    srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                    dstStageOverride: PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.DrawIndirectBit);

                Hal(cmd).BindComputePipeline(_halClusterHwPrepare);
                BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halClusterHwPrepare, 0, 1, &ds);
                Hal(cmd).Dispatch(1, 1, 1);

                var prepared = new BufferMemoryBarrier
                {
                    SType = StructureType.BufferMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Buffer = hwIndirect.Inner.Buffer,
                    Offset = 0,
                    Size = ClusterHwIndirectBytes
                };
                VulkanSync.BufferBarriers(_vk, cmd, new ReadOnlySpan<BufferMemoryBarrier>(&prepared, 1),
                    srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                    dstStageOverride: PipelineStageFlags2.ComputeShaderBit);

                Hal(cmd).BindComputePipeline(_halClusterExpand);
                BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halClusterExpand, 0, 1, &ds);
                _vk.CmdDispatchIndirect(cmd, hwIndirect.Inner.Buffer, 16);
            }

            var visible = (GPUBufferVK)_clusterVisibleBuffers[frame]!;
            var toDraw = stackalloc BufferMemoryBarrier[4];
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
            int drawBarriers = 2;
            if (hwIndirect != null)
            {
                toDraw[2] = new BufferMemoryBarrier
                {
                    SType = StructureType.BufferMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.IndirectCommandReadBit,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Buffer = hwIndirect.Inner.Buffer,
                    Offset = ClusterHwDrawOffset,
                    Size = (ulong)ClusterHwMaxJobs * 20u
                };
                toDraw[3] = new BufferMemoryBarrier
                {
                    SType = StructureType.BufferMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.IndexReadBit | AccessFlags.ShaderReadBit,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Buffer = ((GPUBufferVK)_clusterHwTriBuffers[frame]!).Inner.Buffer,
                    Offset = 0,
                    Size = Vk.WholeSize
                };
                drawBarriers = 4;
            }
            VulkanSync.BufferBarriers(_vk, cmd, new ReadOnlySpan<BufferMemoryBarrier>(toDraw, drawBarriers),
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.DrawIndirectBit | PipelineStageFlags2.MeshShaderBitExt
                    | PipelineStageFlags2.VertexShaderBit | PipelineStageFlags2.IndexInputBit | PipelineStageFlags2.FragmentShaderBit
                    | PipelineStageFlags2.ComputeShaderBit);
            _clusterTriStatsReady[frame] = true;
            _clusterDispatchThisFrame = true;
        }

        int ReadClusterDrawnTris(int frame)
        {
            var buf = _clusterIndirectBuffers[frame];
            if (buf?.MappedData == null || buf.SizeBytes < ClusterLodIndirectAlloc)
                return LastFluxDrawnTris;
            uint tris = *(uint*)((byte*)buf.MappedData + ClusterMeshIndirectBytes);
            if (tris > 1_000_000_000u)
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

            if (!wireframe && _clusterHwJobs > 0 && _halClusterVisHw != null
                && _clusterHwIndirectBuffers[_frameIndex] is GPUBufferVK hwDraw
                && _clusterHwTriBuffers[_frameIndex] is GPUBufferVK hwIndex)
            {
                Hal(cmd).BindPipeline(_halClusterVisHw);
                SetGraphicsDepthCullState(cmd, true, true, CullModeFlags.None);
                Hal(cmd).PushConstants(_halClusterVisHw, stages, 0, (uint)sizeof(VisPushConstants), &push);
                BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halClusterVisHw, 0, 3, dsArr);
                Hal(cmd).BindIndexBuffer(hwIndex, 0, Virtual3D.Graphics.IndexType.UInt32);
                Hal(cmd).DrawIndexedIndirect(hwDraw, ClusterHwDrawOffset, (uint)_clusterHwJobs, 20);
            }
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
            var b8 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_clusterHwTriBuffers[frame]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b9 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_clusterHwIndirectBuffers[frame]!).Inner.Buffer, Offset = 0, Range = ClusterHwIndirectBytes };
            var bvhCmds = _bvhIndirectBuffers[frame] ?? _clusterHwIndirectBuffers[frame];
            var b10 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)bvhCmds!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b11 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_fluxJobBoundBuffers[frame]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b12 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_fluxLodStamps[frame]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b13 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_fluxLodDirty[frame]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var writes = stackalloc WriteDescriptorSet[14];
            DescriptorBufferInfo* infos = stackalloc DescriptorBufferInfo[14] { b0, b1, b2, b3, b4, b5, b6, b7, b8, b9, b10, b11, b12, b13 };
            for (uint i = 0; i < 14; i++)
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
            UpdateDeferredDescriptorSet(_clusterLodSets[frame], new ReadOnlySpan<WriteDescriptorSet>(writes, 14));
        }

        /// <summary>
        /// Casters that left the view, plus a zero dirty count the cull then appends to
        /// when a caster's Flux cut changes. Stamps remember the previous cut per frame slot.
        /// </summary>
        void PrepareFluxLodChange(CommandBuffer cmd, int frame, bool flux)
        {
            var storage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit;
            var mem = MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
            int jobs = Math.Max(_fluxJobBounds.Count / 2, 1);
            uint maxInstance = 1;
            for (int j = 0; j < _clusterJobs.Count; j++)
                maxInstance = Math.Max(maxInstance, _clusterJobs[j].InstanceIndex + 1u);
            ulong boundBytes = (ulong)jobs * 32ul;
            ulong stampBytes = (ulong)maxInstance * 64ul;
            const ulong dirtyBytes = 16ul + 4096ul * 32ul;
            bool stampNew = _fluxLodStamps[frame] == null || _fluxLodStamps[frame]!.SizeBytes < stampBytes;
            EnsureBvhBuffer(ref _fluxJobBoundBuffers[frame], boundBytes, storage, "clod.JobBounds", mem);
            EnsureBvhBuffer(ref _fluxLodStamps[frame], stampBytes, storage, "clod.LodStamp", mem);
            EnsureBvhBuffer(ref _fluxLodDirty[frame], dirtyBytes, storage, "clod.LodDirty", mem);
            if (stampNew)
                _vk.CmdFillBuffer(cmd, ((GPUBufferVK)_fluxLodStamps[frame]!).Inner.Buffer, 0, stampBytes, 0);

            _fluxGoneAabb.Clear();
            _fluxLodRefresh = false;
            if (flux)
            {
                _fluxLiveIds.Clear();
                for (int i = 0; i < _fluxCurrAabb.Count; i++)
                    _fluxLiveIds.Add(_fluxCurrAabb[i].Instance);
                var prev = _fluxPrevAabb[frame];
                for (int i = 0; i < prev.Count; i++)
                {
                    if (!_fluxLiveIds.Contains(prev[i].Instance))
                        _fluxGoneAabb.Add(prev[i]);
                }
                prev.Clear();
                prev.AddRange(_fluxCurrAabb);
                _fluxLodRefresh = _fluxGoneAabb.Count > 0 || _fluxCullPoseKey != _fluxLodSubmittedPose;
                if (_fluxJobBounds.Count > 0)
                {
                    var upload = _fluxJobBounds.ToArray();
                    fixed (Vector4* p = upload)
                        _fluxJobBoundBuffers[frame]!.Write(0, p, (ulong)(upload.Length * 16));
                }
            }

            uint count = 0;
            if (flux)
                count = (uint)_fluxGoneAabb.Count;
            var dirty = _fluxLodDirty[frame]!;
            if (count > 4096u)
            {
                uint overflow = 4097u;
                dirty.Write(0, &overflow, 4);
            }
            else
            {
                dirty.Write(0, &count, 4);
                if (count > 0)
                {
                    var boxes = new Vector4[count * 2];
                    for (int i = 0; i < count; i++)
                    {
                        boxes[i * 2] = _fluxGoneAabb[i].Min;
                        boxes[i * 2 + 1] = _fluxGoneAabb[i].Max;
                    }
                    fixed (Vector4* p = boxes)
                        dirty.Write(16, p, (ulong)(boxes.Length * 16));
                }
            }
        }

        void WriteFluxWins(int frame, uint value)
        {
            var buf = _clusterHwIndirectBuffers[frame];
            if (buf == null)
                return;
            buf.Write(40, &value, sizeof(uint));
        }

        /// <summary>
        /// Flux meshes keep their real index count, marked on vertexOffset. Clear the mark,
        /// and drop the draw when the cut is the one on screen.
        /// </summary>
        void ClaimClusterHardwareDraws(CommandBuffer cmd)
        {
            if (_halClusterClaim == null || _bvhMaxCommands <= 0)
                return;
            if (!UseGpuBvhCullPath() || !_bvhCullReady || !_bvhUploadedThisFrame)
                return;
            int frame = _frameIndex;
            if (_bvhIndirectBuffers[frame] == null || _clusterHwIndirectBuffers[frame] == null)
                return;
            if (_clusterLodSets[frame].Handle == default)
                return;
            if (!_clusterClaimArmed)
            {
                WriteFluxWins(frame, 0);
                var b9 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_clusterHwIndirectBuffers[frame]!).Inner.Buffer, Offset = 0, Range = ClusterHwIndirectBytes };
                var b10 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_bvhIndirectBuffers[frame]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
                var infos = stackalloc DescriptorBufferInfo[2] { b9, b10 };
                var writes = stackalloc WriteDescriptorSet[2];
                writes[0] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = _clusterLodSets[frame],
                    DstBinding = 9,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.StorageBuffer,
                    PBufferInfo = &infos[0]
                };
                writes[1] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = _clusterLodSets[frame],
                    DstBinding = 10,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.StorageBuffer,
                    PBufferInfo = &infos[1]
                };
                UpdateDeferredDescriptorSet(_clusterLodSets[frame], new ReadOnlySpan<WriteDescriptorSet>(writes, 2));
            }

            var seeWins = stackalloc BufferMemoryBarrier[2];
            seeWins[0] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.HostWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = ((GPUBufferVK)_clusterHwIndirectBuffers[frame]!).Inner.Buffer,
                Offset = 0,
                Size = ClusterHwIndirectBytes
            };
            int seeCount = 1;
            if (_fluxLodStamps[frame] != null)
            {
                seeWins[1] = new BufferMemoryBarrier
                {
                    SType = StructureType.BufferMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.ShaderReadBit,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Buffer = ((GPUBufferVK)_fluxLodStamps[frame]!).Inner.Buffer,
                    Offset = 0,
                    Size = Vk.WholeSize
                };
                seeCount = 2;
            }
            VulkanSync.BufferBarriers(_vk, cmd, new ReadOnlySpan<BufferMemoryBarrier>(seeWins, seeCount),
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.HostBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);

            Hal(cmd).BindComputePipeline(_halClusterClaim);
            var ds = _clusterLodSets[frame];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halClusterClaim, 0, 1, &ds);
            uint count = (uint)_bvhMaxCommands;
            Hal(cmd).PushConstants(_halClusterClaim, Virtual3D.Graphics.ShaderStage.Compute, 0, 4, &count);
            Hal(cmd).Dispatch((count + 255u) / 256u, 1, 1);

            // The instance id lived in vertexOffset, so the first merge could not combine
            // the grid. Claim has cleared that tag. Merge the indexed draws now, without
            // touching the descriptor set the earlier merge already recorded.
            if (_bvhMergeReady && _bvhCountBuffers[frame] != null)
            {
                var seeClaim = stackalloc BufferMemoryBarrier[2];
                seeClaim[0] = new BufferMemoryBarrier
                {
                    SType = StructureType.BufferMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Buffer = ((GPUBufferVK)_bvhIndirectBuffers[frame]!).Inner.Buffer,
                    Offset = 0,
                    Size = Vk.WholeSize
                };
                seeClaim[1] = new BufferMemoryBarrier
                {
                    SType = StructureType.BufferMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.IndirectCommandReadBit | AccessFlags.TransferReadBit,
                    DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Buffer = ((GPUBufferVK)_bvhCountBuffers[frame]!).Inner.Buffer,
                    Offset = 0,
                    Size = Vk.WholeSize
                };
                VulkanSync.BufferBarriers(_vk, cmd, new ReadOnlySpan<BufferMemoryBarrier>(seeClaim, 2),
                    srcStageOverride: PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.DrawIndirectBit | PipelineStageFlags2.TransferBit,
                    dstStageOverride: PipelineStageFlags2.ComputeShaderBit);
                DispatchGpuBvhMergeInstanced(cmd, frame, updateDescriptors: false);
            }

            var done = stackalloc BufferMemoryBarrier[2];
            done[0] = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.IndirectCommandReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = ((GPUBufferVK)_bvhIndirectBuffers[frame]!).Inner.Buffer,
                Offset = 0,
                Size = Vk.WholeSize
            };
            int doneCount = 1;
            if (_bvhCountBuffers[frame] != null)
            {
                done[1] = new BufferMemoryBarrier
                {
                    SType = StructureType.BufferMemoryBarrier,
                    SrcAccessMask = AccessFlags.ShaderWriteBit,
                    DstAccessMask = AccessFlags.IndirectCommandReadBit | AccessFlags.TransferReadBit,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Buffer = ((GPUBufferVK)_bvhCountBuffers[frame]!).Inner.Buffer,
                    Offset = 0,
                    Size = Vk.WholeSize
                };
                doneCount = 2;
            }
            VulkanSync.BufferBarriers(_vk, cmd, new ReadOnlySpan<BufferMemoryBarrier>(done, doneCount),
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.DrawIndirectBit | PipelineStageFlags2.TransferBit);
            if (_bvhMergeReady)
                RecordBvhCountReadback(cmd, frame);
        }

        int CollectViewFluxJobs()
        {
            _fluxViewJobs.Clear();
            if (!GameRenderer.MeshletFlux)
                return 0;
            int originalTris = 0;
            int regular = _instanceVertexList.Count;
            for (int i = 0; i < regular && i < _instanceDataList.Count; i++)
            {
                if ((_instanceDataList[i].Flags & InstanceFlagSkeletal) != 0)
                    continue;
                uint meshIdx = _instanceDataList[i].MeshIndex;
                Mesh? mesh = _globalMeshes.Count > (int)meshIdx ? _globalMeshes[(int)meshIdx] : null;
                if (!MeshDrawsAsClusterLod(mesh, false) || mesh!.ClusterLod == null)
                    continue;
                var asset = mesh.ClusterLod;
                originalTris += mesh.TriangleCount;
                _fluxViewJobs.Add(new ClusterJob
                {
                    InstanceIndex = (uint)i,
                    ClusterBegin = (uint)asset.Offset,
                    LeafCount = (uint)asset.LeafCount,
                    TotalCount = (uint)asset.Count
                });
            }
            return originalTris;
        }

        bool EnsureFluxShadowPipelines()
        {
            if (_halFluxShadow != null && _fluxShadowSets[0].Handle != 0)
                return true;
            if (_fluxShadowInitFailed || _clusterLodSetLayout.Handle == 0 || Graphics == null || _halClusterCull == null)
                return false;
            try
            {
                var bindings = stackalloc DescriptorSetLayoutBinding[11];
                for (uint i = 0; i < 11; i++)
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
                    BindingCount = 11,
                    PBindings = bindings
                };
                if (_vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _fluxShadowSetLayout) != Result.Success)
                {
                    _fluxShadowInitFailed = true;
                    return false;
                }
                const int sets = 6;
                var poolSize = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = (uint)(sets * 11) };
                var poolInfo = new DescriptorPoolCreateInfo
                {
                    SType = StructureType.DescriptorPoolCreateInfo,
                    MaxSets = sets,
                    PoolSizeCount = 1,
                    PPoolSizes = &poolSize
                };
                if (_vk.CreateDescriptorPool(_device, &poolInfo, null, out _fluxShadowPool) != Result.Success)
                {
                    _fluxShadowInitFailed = true;
                    return false;
                }
                var layouts = stackalloc DescriptorSetLayout[sets];
                for (int i = 0; i < sets; i++)
                    layouts[i] = i < 2 ? _fluxShadowSetLayout : _clusterLodSetLayout;
                var alloc = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _fluxShadowPool,
                    DescriptorSetCount = sets,
                    PSetLayouts = layouts
                };
                var allocated = stackalloc DescriptorSet[sets];
                if (_vk.AllocateDescriptorSets(_device, &alloc, allocated) != Result.Success)
                {
                    _fluxShadowInitFailed = true;
                    return false;
                }
                _fluxShadowSets[0] = allocated[0];
                _fluxShadowSets[1] = allocated[1];
                _fluxViewCullSets[0] = allocated[2];
                _fluxViewCullSets[1] = allocated[3];
                _fluxCasterCullSets[0] = allocated[4];
                _fluxCasterCullSets[1] = allocated[5];
                _halFluxShadow = CreateComputePipeline(
                    VulkanShaderCompiler.LoadShaderBytes("vsm_flux_indices.comp.spv"),
                    new[] { _fluxShadowSetLayout },
                    new[]
                    {
                        new Virtual3D.Graphics.PushConstantRangeDesc
                        {
                            Stages = Virtual3D.Graphics.ShaderStage.Compute,
                            Offset = 0,
                            Size = (uint)sizeof(FluxShadowPush)
                        }
                    });
                return _halFluxShadow != null;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[VSM] Flux shadow init failed: " + ex.Message);
                _fluxShadowInitFailed = true;
                return false;
            }
        }

        void WriteFluxStorageSet(DescriptorSet set,
            Silk.NET.Vulkan.Buffer b0, Silk.NET.Vulkan.Buffer b1, Silk.NET.Vulkan.Buffer b2,
            Silk.NET.Vulkan.Buffer b3, Silk.NET.Vulkan.Buffer b4, Silk.NET.Vulkan.Buffer b5,
            Silk.NET.Vulkan.Buffer b6, Silk.NET.Vulkan.Buffer b7, Silk.NET.Vulkan.Buffer b8,
            Silk.NET.Vulkan.Buffer b9, Silk.NET.Vulkan.Buffer b10)
        {
            var infos = stackalloc DescriptorBufferInfo[11];
            var bufs = stackalloc Silk.NET.Vulkan.Buffer[11] { b0, b1, b2, b3, b4, b5, b6, b7, b8, b9, b10 };
            var writes = stackalloc WriteDescriptorSet[11];
            for (int i = 0; i < 11; i++)
            {
                infos[i] = new DescriptorBufferInfo { Buffer = bufs[i], Offset = 0, Range = Vk.WholeSize };
                writes[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = set,
                    DstBinding = (uint)i,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.StorageBuffer,
                    PBufferInfo = &infos[i]
                };
            }
            _vk.UpdateDescriptorSets(_device, 11, writes, 0, null);
        }

        /// <summary>
        /// Directional clipmap tiles draw the same Flux cut as the view. The error test uses
        /// the camera, not the light, and the same half-triangle rule as the visibility pass.
        /// The returned index buffer starts with a copy of the mesh indices so every other caster
        /// still draws. Point and spot lights do not call this.
        /// </summary>
        Silk.NET.Vulkan.Buffer? PrepareDirectionalFluxIndices(
            CommandBuffer cmd, VulkanBuffer staticInstances, int staticCount, VulkanBuffer dynamicInstances, int dynamicCount)
        {
            // The clipmap draws the view's cluster list. Swapping the index buffer cleared the pages.
            return null;
        }

        Silk.NET.Vulkan.Buffer? PrepareDirectionalFluxIndicesCore(
            CommandBuffer cmd, VulkanBuffer staticInstances, int staticCount, VulkanBuffer dynamicInstances, int dynamicCount)
        {
            if (!_clusterLodReady || !GameRenderer.MeshletsEnabled || !GameRenderer.MeshletFlux || _halClusterCull == null)
                return null;
            if (_globalIndexBuffer == null || _globalIndexCount <= 0)
                return null;
            UploadClusterAtlas();
            if (_clusterGpuBuffer == null || _clusterVertBuffer == null || _clusterTriBuffer == null)
                return null;
            int frame = _frameIndex % 2;
            if (_instanceDataBuffers[frame] == null)
                return null;
            int originalTris = CollectViewFluxJobs();
            int slots = Math.Max(0, staticCount) + Math.Max(0, dynamicCount);
            _fluxShadowJobs.Clear();
            if (slots > 0 && slots <= FluxShadowMaxSlots)
            {
                if (_fluxShadowInstanceCpu.Length < slots)
                    _fluxShadowInstanceCpu = new InstanceData[slots];
                Array.Clear(_fluxShadowInstanceCpu, 0, slots);
                int s = 0, d = 0;
                for (int i = 0; i < _vsmObjects.Count; i++)
                {
                    var obj = _vsmObjects[i];
                    int slot = obj.IsDynamic ? staticCount + d++ : s++;
                    if ((uint)slot >= (uint)slots)
                        continue;
                    var mesh = obj.SourceMesh;
                    if (!MeshDrawsAsClusterLod(mesh, false) || mesh!.ClusterLod == null)
                        continue;
                    var asset = mesh.ClusterLod;
                    _fluxShadowInstanceCpu[slot].Model = obj.Model;
                    _fluxShadowJobs.Add(new ClusterJob
                    {
                        InstanceIndex = (uint)slot,
                        ClusterBegin = (uint)asset.Offset,
                        LeafCount = (uint)asset.LeafCount,
                        TotalCount = (uint)asset.Count
                    });
                }
            }
            if (_fluxViewJobs.Count == 0 || _fluxShadowJobs.Count == 0)
                return null;
            if (!EnsureFluxShadowPipelines())
                return null;

            ulong indexBytes = ((ulong)_globalIndexCount + (ulong)FluxShadowMaxTris * 3ul) * 4ul;
            if (indexBytes > FluxShadowIndexCap || indexBytes < 16ul)
                return null;
            var storage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit;
            var host = MemoryPropertyFlags.DeviceLocalBit | MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
            var device = MemoryPropertyFlags.DeviceLocalBit;
            EnsureBvhBuffer(ref _fluxViewJobBuffers[frame], (ulong)(_fluxViewJobs.Count * sizeof(ClusterJob)), storage, "vsm.FluxViewJobs", host);
            EnsureBvhBuffer(ref _fluxShadowJobBuffers[frame], (ulong)(_fluxShadowJobs.Count * sizeof(ClusterJob)), storage, "vsm.FluxJobs", host);
            EnsureBvhBuffer(ref _fluxViewParamBuffers[frame], (ulong)sizeof(ClusterCullParams), storage, "vsm.FluxViewParams", host);
            EnsureBvhBuffer(ref _fluxShadowParamBuffers[frame], (ulong)sizeof(ClusterCullParams), storage, "vsm.FluxParams", host);
            EnsureBvhBuffer(ref _fluxShadowInstanceBuffers[frame], (ulong)(slots * sizeof(InstanceData)), storage, "vsm.FluxInstances", host);
            EnsureBvhBuffer(ref _fluxVisibleBuffers[frame], (ulong)ClusterLodMaxVisible * 8ul, storage, "vsm.FluxVisible", device);
            EnsureBvhBuffer(ref _fluxIndirectBuffers[frame], ClusterLodIndirectAlloc, storage, "vsm.FluxIndirect", device);
            EnsureBvhBuffer(ref _fluxRangeBuffers[frame], (ulong)FluxShadowMaxSlots * 8ul, storage, "vsm.FluxRanges", device);
            EnsureBvhBuffer(ref _fluxCursorBuffers[frame], (ulong)(FluxShadowMaxSlots + 1) * 4ul, storage, "vsm.FluxCursors", device);
            EnsureBvhBuffer(ref _fluxIndexBuffers[frame], indexBytes,
                storage | BufferUsageFlags.IndexBufferBit, "vsm.FluxIndices", device);

            var viewJobs = _fluxViewJobs.ToArray();
            var shadowJobs = _fluxShadowJobs.ToArray();
            fixed (ClusterJob* p = viewJobs)
                _fluxViewJobBuffers[frame]!.Write(0, p, (ulong)(viewJobs.Length * sizeof(ClusterJob)));
            fixed (ClusterJob* p = shadowJobs)
                _fluxShadowJobBuffers[frame]!.Write(0, p, (ulong)(shadowJobs.Length * sizeof(ClusterJob)));
            fixed (InstanceData* p = _fluxShadowInstanceCpu)
                _fluxShadowInstanceBuffers[frame]!.Write(0, p, (ulong)(slots * sizeof(InstanceData)));

            Vector4 cam = _fluxViewCamera.W > 0f ? _fluxViewCamera : new Vector4(_rt.CurrentCamPos, 0.05f);
            float focal = _fluxViewFocalPx;
            if (focal < 1f)
            {
                var zRemap = new Matrix4(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0.5f, 0, 0, 0, 0.5f, 1);
                var vulkanProj = Renderer.ApplyProjectionJitter(_currentProj * zRemap, Renderer.CurrentJitter);
                focal = Math.Max(1f, 0.5f * Math.Max(1f, _rt.RenderHeight) * Math.Abs(vulkanProj.M22));
            }
            var viewParams = new ClusterCullParams
            {
                Camera = cam,
                FocalPx = Math.Max(1f, focal),
                PixelTarget = Math.Max(0.25f, GameRenderer.MeshletErrorPixels),
                Flux = 1,
                JobCount = (uint)viewJobs.Length,
                MaxVisible = ClusterLodMaxVisible,
                OriginalTris = (uint)Math.Max(originalTris, 0)
            };
            var shadowParams = viewParams;
            shadowParams.JobCount = (uint)shadowJobs.Length;
            _fluxViewParamBuffers[frame]!.Write(0, &viewParams, (ulong)sizeof(ClusterCullParams));
            _fluxShadowParamBuffers[frame]!.Write(0, &shadowParams, (ulong)sizeof(ClusterCullParams));

            var clusters = VkOf(_clusterGpuBuffer);
            var verts = VkOf(_clusterVertBuffer);
            var tris = VkOf(_clusterTriBuffer);
            var visible = VkOf(_fluxVisibleBuffers[frame]!);
            var indirect = VkOf(_fluxIndirectBuffers[frame]!);
            var indices = VkOf(_fluxIndexBuffers[frame]!);
            var ranges = VkOf(_fluxRangeBuffers[frame]!);
            var cursors = VkOf(_fluxCursorBuffers[frame]!);
            var globalIndices = VkOf(_globalIndexBuffer);
            var dummy = indirect;
            WriteFluxStorageSet(_fluxShadowSets[frame],
                clusters, verts, tris, visible, indirect, indices, ranges, cursors, globalIndices,
                staticInstances.Buffer, dynamicInstances.Buffer);
            WriteFluxStorageSet(_fluxViewCullSets[frame],
                VkOf(_instanceDataBuffers[frame]!), VkOf(_fluxViewJobBuffers[frame]!), clusters, verts, tris,
                visible, VkOf(_fluxViewParamBuffers[frame]!), indirect, dummy, dummy, dummy);
            WriteFluxStorageSet(_fluxCasterCullSets[frame],
                VkOf(_fluxShadowInstanceBuffers[frame]!), VkOf(_fluxShadowJobBuffers[frame]!), clusters, verts, tris,
                visible, VkOf(_fluxShadowParamBuffers[frame]!), indirect, dummy, dummy, dummy);

            void Sync(PipelineStageFlags2 src, PipelineStageFlags2 dst, AccessFlags from, AccessFlags to)
                => VulkanSync.MemoryBarrier(_vk, cmd, from, to, srcStageOverride: src, dstStageOverride: dst);
            void DispatchThreads(uint threads)
            {
                if (threads == 0)
                    return;
                uint groups = (threads + 127u) / 128u;
                const uint chunk = 65535u;
                uint rows = (groups + chunk - 1u) / chunk;
                uint cols = rows <= 1u ? groups : chunk;
                Hal(cmd).Dispatch(cols, rows, 1);
            }
            void Flux(uint mode, uint count, uint indexBase, uint maxIndices, uint original, uint rangeBase, uint threads)
            {
                var push = new FluxShadowPush
                {
                    Mode = mode,
                    Count = count,
                    IndexBase = indexBase,
                    MaxIndices = maxIndices,
                    OriginalTris = original,
                    RangeBase = rangeBase
                };
                Hal(cmd).PushConstants(_halFluxShadow!, Virtual3D.Graphics.ShaderStage.Compute, 0, (uint)sizeof(FluxShadowPush), &push);
                DispatchThreads(threads);
            }
            void Cull(DescriptorSet set, int jobCount)
            {
                Hal(cmd).BindComputePipeline(_halClusterCull);
                var ds = set;
                BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halClusterCull, 0, 1, &ds);
                uint n = (uint)jobCount;
                const uint chunk = 65535u;
                uint rows = (n + chunk - 1u) / chunk;
                uint cols = rows <= 1u ? n : chunk;
                Hal(cmd).Dispatch(cols, Math.Max(rows, 1u), 1);
            }

            var readWrite = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit;
            // The page draw binds this buffer for every caster. Copy the mesh indices in with a
            // transfer, and zero the ranges, so a caster keeps its full mesh unless the cut is written.
            var copy = new BufferCopy { SrcOffset = 0, DstOffset = 0, Size = (ulong)_globalIndexCount * 4ul };
            _vk.CmdCopyBuffer(cmd, globalIndices, indices, 1, &copy);
            _vk.CmdFillBuffer(cmd, ranges, 0, (ulong)FluxShadowMaxSlots * 8ul, 0);
            _vk.CmdFillBuffer(cmd, indirect, 0, ClusterLodIndirectAlloc, 0);
            _vk.CmdFillBuffer(cmd, cursors, 0, (ulong)(FluxShadowMaxSlots + 1) * 4ul, 0);
            Sync(PipelineStageFlags2.TransferBit | PipelineStageFlags2.HostBit, PipelineStageFlags2.ComputeShaderBit,
                AccessFlags.TransferWriteBit | AccessFlags.HostWriteBit, readWrite);
            var fluxSet = _fluxShadowSets[frame];
            Sync(PipelineStageFlags2.TransferBit, PipelineStageFlags2.ComputeShaderBit, AccessFlags.TransferWriteBit, readWrite);
            Cull(_fluxViewCullSets[frame], viewJobs.Length);
            Sync(PipelineStageFlags2.ComputeShaderBit, PipelineStageFlags2.ComputeShaderBit, AccessFlags.ShaderWriteBit, readWrite);

            Hal(cmd).BindComputePipeline(_halFluxShadow!);
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halFluxShadow!, 0, 1, &fluxSet);
            Flux(1, 0, 0, 0, (uint)Math.Max(originalTris, 0), 0, 1);
            Sync(PipelineStageFlags2.ComputeShaderBit, PipelineStageFlags2.TransferBit, AccessFlags.ShaderWriteBit, AccessFlags.TransferWriteBit);
            _vk.CmdFillBuffer(cmd, indirect, 0, ClusterLodIndirectAlloc, 0);
            Sync(PipelineStageFlags2.TransferBit, PipelineStageFlags2.ComputeShaderBit, AccessFlags.TransferWriteBit, readWrite);
            Cull(_fluxCasterCullSets[frame], shadowJobs.Length);
            Sync(PipelineStageFlags2.ComputeShaderBit, PipelineStageFlags2.ComputeShaderBit, AccessFlags.ShaderWriteBit, readWrite);

            Hal(cmd).BindComputePipeline(_halFluxShadow!);
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halFluxShadow!, 0, 1, &fluxSet);
            uint slotCount = (uint)slots;
            Flux(2, slotCount, 0, 0, 0, 0, ClusterLodMaxVisible);
            Sync(PipelineStageFlags2.ComputeShaderBit, PipelineStageFlags2.ComputeShaderBit, AccessFlags.ShaderWriteBit, readWrite);
            Flux(3, slotCount, (uint)_globalIndexCount, (uint)FluxShadowMaxTris * 3u, 0, 0, 1);
            Sync(PipelineStageFlags2.ComputeShaderBit, PipelineStageFlags2.TransferBit | PipelineStageFlags2.ComputeShaderBit,
                AccessFlags.ShaderWriteBit, AccessFlags.TransferWriteBit | readWrite);
            if (slotCount > 0)
                _vk.CmdFillBuffer(cmd, cursors, 0, (ulong)slotCount * 4ul, 0);
            Sync(PipelineStageFlags2.TransferBit | PipelineStageFlags2.ComputeShaderBit, PipelineStageFlags2.ComputeShaderBit,
                AccessFlags.TransferWriteBit | AccessFlags.ShaderWriteBit, readWrite);
            Flux(4, slotCount, 0, 0, 0, 0, ClusterLodMaxVisible);
            // The page cull reads these ranges and only then replaces indexCount/firstIndex.
            // Writing the caster struct here was replacing its model, so the cut had no place to land.
            if (_directionalClipmap != null && _fluxRangeBuffers[frame] != null)
            {
                _directionalClipmap.FluxRangeBuffer = ((GPUBufferVK)_fluxRangeBuffers[frame]!).Inner;
                _directionalClipmap.FluxRangesActive = true;
            }
            Sync(PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.TransferBit,
                PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.VertexInputBit,
                AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit,
                AccessFlags.ShaderReadBit | AccessFlags.IndexReadBit);
            return indices;
        }

        /// <summary>
        /// Depth-only mesh pipeline that draws the view's Flux clusters into clipmap pages.
        /// False leaves directional shadows on the full mesh.
        /// </summary>
        bool EnsureFluxPageDraw()
        {
            if (_fluxPageReady)
                return _halFluxPage != null;
            _fluxPageReady = true;
            if (!_rt.Context.SupportsMeshShaders || _clusterLodSetLayout.Handle == 0 || Graphics == null)
                return false;
            try
            {
                var pageBindings = stackalloc DescriptorSetLayoutBinding[4];
                for (uint i = 0; i < 4; i++)
                {
                    pageBindings[i] = new DescriptorSetLayoutBinding
                    {
                        Binding = i,
                        DescriptorType = DescriptorType.StorageBuffer,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.MeshBitExt | ShaderStageFlags.FragmentBit
                    };
                }
                var pageInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = 4,
                    PBindings = pageBindings
                };
                if (_vk.CreateDescriptorSetLayout(_device, &pageInfo, null, out _fluxPageSetLayout) != Result.Success)
                    return false;

                var argBindings = stackalloc DescriptorSetLayoutBinding[6];
                for (uint i = 0; i < 6; i++)
                {
                    argBindings[i] = new DescriptorSetLayoutBinding
                    {
                        Binding = i,
                        DescriptorType = DescriptorType.StorageBuffer,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.ComputeBit
                    };
                }
                var argInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = 6,
                    PBindings = argBindings
                };
                if (_vk.CreateDescriptorSetLayout(_device, &argInfo, null, out _fluxPageArgsLayout) != Result.Success)
                    return false;

                var levelBindings = stackalloc DescriptorSetLayoutBinding[9];
                for (uint i = 0; i < 9; i++)
                {
                    levelBindings[i] = new DescriptorSetLayoutBinding
                    {
                        Binding = i,
                        DescriptorType = DescriptorType.StorageBuffer,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.ComputeBit
                    };
                }
                var levelInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = 9,
                    PBindings = levelBindings
                };
                if (_vk.CreateDescriptorSetLayout(_device, &levelInfo, null, out _fluxLevelLayout) != Result.Success)
                    return false;

                var poolSizes = stackalloc DescriptorPoolSize[1];
                poolSizes[0] = new DescriptorPoolSize
                {
                    Type = DescriptorType.StorageBuffer,
                    DescriptorCount = 64u * 4u + 64u * 6u + (uint)_fluxLevelSets.Length * 9u
                };
                var poolInfo = new DescriptorPoolCreateInfo
                {
                    SType = StructureType.DescriptorPoolCreateInfo,
                    MaxSets = 128 + (uint)_fluxLevelSets.Length,
                    PoolSizeCount = 1,
                    PPoolSizes = poolSizes
                };
                if (_vk.CreateDescriptorPool(_device, &poolInfo, null, out _fluxPagePool) != Result.Success)
                    return false;

                var pageLayouts = stackalloc DescriptorSetLayout[64];
                var argLayouts = stackalloc DescriptorSetLayout[64];
                for (int i = 0; i < 64; i++)
                {
                    pageLayouts[i] = _fluxPageSetLayout;
                    argLayouts[i] = _fluxPageArgsLayout;
                }
                var pageAlloc = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _fluxPagePool,
                    DescriptorSetCount = 64,
                    PSetLayouts = pageLayouts
                };
                var argAlloc = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _fluxPagePool,
                    DescriptorSetCount = 64,
                    PSetLayouts = argLayouts
                };
                var levelLayouts = stackalloc DescriptorSetLayout[_fluxLevelSets.Length];
                for (int i = 0; i < _fluxLevelSets.Length; i++)
                    levelLayouts[i] = _fluxLevelLayout;
                var levelAlloc = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _fluxPagePool,
                    DescriptorSetCount = (uint)_fluxLevelSets.Length,
                    PSetLayouts = levelLayouts
                };
                fixed (DescriptorSet* pageSets = _fluxPageSets)
                fixed (DescriptorSet* argSets = _fluxPageArgSets)
                fixed (DescriptorSet* levelSets = _fluxLevelSets)
                {
                    if (_vk.AllocateDescriptorSets(_device, &pageAlloc, pageSets) != Result.Success)
                        return false;
                    if (_vk.AllocateDescriptorSets(_device, &argAlloc, argSets) != Result.Success)
                        return false;
                    if (_vk.AllocateDescriptorSets(_device, &levelAlloc, levelSets) != Result.Success)
                        return false;
                }

                _halFluxLevel = CreateComputePipeline(
                    VulkanShaderCompiler.LoadShaderBytes("vsm_flux_level_select.comp.spv"),
                    new[] { _fluxLevelLayout },
                    new[]
                    {
                        new Virtual3D.Graphics.PushConstantRangeDesc
                        {
                            Stages = Virtual3D.Graphics.ShaderStage.Compute,
                            Offset = 0,
                            Size = 64
                        }
                    });
                _halFluxPageArgs = CreateComputePipeline(
                    VulkanShaderCompiler.LoadShaderBytes("vsm_flux_mesh_args.comp.spv"),
                    new[] { _fluxPageArgsLayout },
                    new[]
                    {
                        new Virtual3D.Graphics.PushConstantRangeDesc
                        {
                            Stages = Virtual3D.Graphics.ShaderStage.Compute,
                            Offset = 0,
                            Size = 12
                        }
                    });
                var meshCode = VulkanShaderCompiler.LoadShaderBytes("vsm_flux_page.mesh.spv");
                var fragCode = VulkanShaderCompiler.LoadShaderBytes("vsm_page_depth.frag.spv");
                using var meshModule = Graphics.CreateShaderModule(meshCode);
                using var fragModule = Graphics.CreateShaderModule(fragCode);
                var desc = new Virtual3D.Graphics.GraphicsPipelineDesc
                {
                    MS = meshModule,
                    FS = fragModule,
                    SetLayouts = WrapDescriptorLayouts(_clusterLodSetLayout, _fluxPageSetLayout),
                    PushConstants = new[]
                    {
                        new Virtual3D.Graphics.PushConstantRangeDesc
                        {
                            Stages = Virtual3D.Graphics.ShaderStage.Mesh | Virtual3D.Graphics.ShaderStage.Fragment,
                            Offset = 0,
                            Size = 64
                        }
                    },
                    ColorFormats = Array.Empty<Virtual3D.Graphics.GPUFormat>(),
                    DepthFormat = Virtual3D.Graphics.GPUFormat.D32Sfloat,
                    HasDepth = true,
                    Blend = Virtual3D.Graphics.BlendState.Opaque,
                    Cull = Virtual3D.Graphics.CullMode.None,
                    DepthCompare = Virtual3D.Graphics.CompareOp.LessOrEqual,
                    DepthTest = true,
                    DepthWrite = true,
                    DepthBiasEnable = true,
                    DepthBiasConstant = 1.5f,
                    DepthBiasSlope = 2.5f,
                    Dynamic = Virtual3D.Graphics.DynamicStateFlags.Viewport | Virtual3D.Graphics.DynamicStateFlags.Scissor,
                    SampleCount = 1
                };
                _halFluxPage = Graphics.CreateGraphicsPipeline(desc);
                return _halFluxPage != null && _halFluxPageArgs != null && _halFluxLevel != null;
            }
            catch (Exception ex)
            {
                if (_fluxPageLogCount++ < 3)
                    Console.WriteLine("[VSM] Flux page shadows unavailable: " + ex.Message);
                return false;
            }
        }

        void PrepareFluxPageDraws(CommandBuffer cmd, List<VSM.VSMDirectionalLight> active)
        {
            if (_halFluxPage == null || _halFluxPageArgs == null || _halFluxLevel == null || !_clusterDispatchThisFrame)
                return;
            int frame = _frameIndex;
            if ((uint)frame >= 2u)
                return;
            var jobs = _clusterJobBuffers[frame] as GPUBufferVK;
            var instances = _instanceDataBuffers[frame] as GPUBufferVK;
            var hw = _clusterHwIndirectBuffers[frame] as GPUBufferVK;
            var clusters = _clusterGpuBuffer as GPUBufferVK;
            if (jobs == null || instances == null || hw == null || clusters == null || _clusterJobs.Count == 0)
                return;
            EnsureBvhBuffer(ref _fluxPageArgs[frame], 16ul * (ulong)FluxCmdsPerPass * 2ul * 12ul,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferDstBit,
                "vsm.FluxPageArgs", MemoryPropertyFlags.DeviceLocalBit);
            ulong sliceRaw = 32ul + 4ul * (ulong)FluxLevelMax * 8ul;
            ulong sliceStride = (sliceRaw + 255ul) & ~255ul;
            EnsureBvhBuffer(ref _fluxLevelCuts[frame], sliceStride * (ulong)FluxLevelSlices,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit,
                "vsm.FluxLevel", MemoryPropertyFlags.DeviceLocalBit);
            var args = _fluxPageArgs[frame] as GPUBufferVK;
            var levels = _fluxLevelCuts[frame] as GPUBufferVK;
            if (args == null || levels == null)
                return;

            var infos = stackalloc DescriptorBufferInfo[9];
            var writes = stackalloc WriteDescriptorSet[9];
            int selecting = 0;
            for (int i = 0; i < active.Count && selecting < FluxLevelSlices; i++)
            {
                var light = active[i];
                if ((uint)light.LightId >= 16u || light.Counters == null || light.PageTable == null || light.Requests == null
                    || light.StaticPageList == null || light.DynamicPageList == null)
                    continue;
                int setIndex = frame * FluxLevelSlices + selecting;
                WriteFluxLevelSet(_fluxLevelSets[setIndex], instances.Inner.Buffer, jobs.Inner.Buffer, clusters.Inner.Buffer,
                    levels.Inner.Buffer, (ulong)selecting * sliceStride, sliceStride,
                    light.Requests.Buffer, light.StaticPageList.Buffer, light.DynamicPageList.Buffer, light.Counters.Buffer,
                    hw.Inner.Buffer, infos, writes);
                _vk.CmdFillBuffer(cmd, levels.Inner.Buffer, (ulong)selecting * sliceStride, 16, 0);
                selecting++;
            }
            if (selecting == 0)
                return;

            VulkanSync.MemoryBarrier(_vk, cmd,
                AccessFlags.TransferWriteBit | AccessFlags.ShaderWriteBit,
                AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                srcStageOverride: PipelineStageFlags2.TransferBit | PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);

            Hal(cmd).BindComputePipeline(_halFluxLevel);
            selecting = 0;
            for (int i = 0; i < active.Count && selecting < FluxLevelSlices; i++)
            {
                var light = active[i];
                if ((uint)light.LightId >= 16u || light.Counters == null || light.PageTable == null || light.Requests == null
                    || light.StaticPageList == null || light.DynamicPageList == null)
                    continue;
                var set = _fluxLevelSets[frame * FluxLevelSlices + selecting];
                BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halFluxLevel, 0, 1, &set);
                float page0 = VSM.VSMLimits.PageWorldSize(0, light.Level0Half);
                var push = new FluxLevelSelectPush
                {
                    JobCount = (uint)_clusterJobs.Count,
                    PixelTarget = _fluxShadowTarget,
                    FocalPx = _fluxShadowFocal,
                    ZNear = _fluxShadowCamera.W,
                    Camera = _fluxShadowCamera,
                    Right = new Vector4(light.Right, 0f),
                    Up = new Vector4(light.Up, 0f)
                };
                Hal(cmd).PushConstants(_halFluxLevel, Virtual3D.Graphics.ShaderStage.Compute, 0, 64, &push);
                uint n = (uint)_clusterJobs.Count;
                const uint chunk = 65535u;
                uint rows = (n + chunk - 1u) / chunk;
                uint cols = rows <= 1u ? n : chunk;
                Hal(cmd).Dispatch(cols, Math.Max(rows, 1u), 1);
                selecting++;
            }

            VulkanSync.MemoryBarrier(_vk, cmd, AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit,
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);

            selecting = 0;
            for (int i = 0; i < active.Count && selecting < FluxLevelSlices; i++)
            {
                var light = active[i];
                var counters = light.Counters;
                var pageTable = light.PageTable;
                var requests = light.Requests;
                var staticList = light.StaticPageList;
                var dynamicList = light.DynamicPageList;
                if ((uint)light.LightId >= 16u || counters == null || pageTable == null
                    || requests == null || staticList == null || dynamicList == null)
                    continue;
                ulong levelOffset = (ulong)selecting * sliceStride;
                int pageBase = frame * 32 + light.LightId * 2;
                WriteFluxPageSet(_fluxPageSets[pageBase], pageTable, requests, staticList, levels.Inner.Buffer, levelOffset, sliceStride, infos, writes);
                WriteFluxPageSet(_fluxPageSets[pageBase + 1], pageTable, requests, dynamicList, levels.Inner.Buffer, levelOffset, sliceStride, infos, writes);
                int argBase = frame * 32 + light.LightId * 2;
                uint staticBase = (uint)(light.LightId * FluxCmdsPerPass * 2);
                WriteFluxArgSet(_fluxPageArgSets[argBase], levels.Inner.Buffer, levelOffset, sliceStride, hw.Inner.Buffer, counters.Buffer, args.Inner.Buffer, staticList.Buffer, requests.Buffer, infos, writes);
                WriteFluxArgSet(_fluxPageArgSets[argBase + 1], levels.Inner.Buffer, levelOffset, sliceStride, hw.Inner.Buffer, counters.Buffer, args.Inner.Buffer, dynamicList.Buffer, requests.Buffer, infos, writes);

                Hal(cmd).BindComputePipeline(_halFluxPageArgs);
                var staticSet = _fluxPageArgSets[argBase];
                BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halFluxPageArgs, 0, 1, &staticSet);
                var argPush = new FluxPageArgsPush { DynamicPass = 0, OutBase = staticBase, MaxPages = (uint)FluxPageCmdCap };
                Hal(cmd).PushConstants(_halFluxPageArgs, Virtual3D.Graphics.ShaderStage.Compute, 0, 12, &argPush);
                Hal(cmd).Dispatch((uint)((FluxCmdsPerPass + 31) / 32), 1, 1);
                var dynamicSet = _fluxPageArgSets[argBase + 1];
                BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halFluxPageArgs, 0, 1, &dynamicSet);
                argPush.DynamicPass = 1;
                argPush.OutBase = staticBase + (uint)FluxCmdsPerPass;
                Hal(cmd).PushConstants(_halFluxPageArgs, Virtual3D.Graphics.ShaderStage.Compute, 0, 12, &argPush);
                Hal(cmd).Dispatch((uint)((FluxCmdsPerPass + 31) / 32), 1, 1);
                selecting++;
            }

            VulkanSync.MemoryBarrier(_vk, cmd,
                AccessFlags.ShaderWriteBit, AccessFlags.IndirectCommandReadBit | AccessFlags.ShaderReadBit,
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.DrawIndirectBit | PipelineStageFlags2.MeshShaderBitExt);
        }

        void DrawFluxPageClusters(CommandBuffer cmd, VSM.VSMDirectionalLight light)
        {
            if (_halFluxPage == null || !_clusterDispatchThisFrame || _rt.Context.MeshShaderExtension == null)
                return;
            int frame = _frameIndex;
            if ((uint)frame >= 2u || (uint)light.LightId >= 16u)
                return;
            var args = _fluxPageArgs[frame] as GPUBufferVK;
            if (args == null || _clusterLodSets[frame].Handle == 0)
                return;
            Hal(cmd).BindPipeline(_halFluxPage);
            var push = new FluxPagePush
            {
                Orientation = new Vector4(light.Orientation, 0f),
                Right = new Vector4(light.Right, 0f),
                Up = new Vector4(light.Up, 0f),
                Depth = new Vector4(light.OriginD, light.DepthRange, light.CenterR, light.CenterU)
            };
            var stages = Virtual3D.Graphics.ShaderStage.Mesh | Virtual3D.Graphics.ShaderStage.Fragment;
            Hal(cmd).PushConstants(_halFluxPage, stages, 0, 64, &push);
            var sets = stackalloc DescriptorSet[2];
            sets[0] = _clusterLodSets[frame];
            int pageBase = frame * 32 + light.LightId * 2;
            sets[1] = _fluxPageSets[pageBase];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halFluxPage, 0, 2, sets);
            uint staticOffset = (uint)(light.LightId * FluxCmdsPerPass * 2 * 12);
            _rt.Context.MeshShaderExtension.CmdDrawMeshTasksIndirect(cmd, args.Inner.Buffer, staticOffset, (uint)FluxLevelChunks, 12);
        }

        void WriteFluxPageSet(DescriptorSet set, VulkanBuffer pages, VulkanBuffer requests, VulkanBuffer list,
            Silk.NET.Vulkan.Buffer levels, ulong levelOffset, ulong levelRange,
            DescriptorBufferInfo* infos, WriteDescriptorSet* writes)
        {
            infos[0] = new DescriptorBufferInfo { Buffer = pages.Buffer, Offset = 0, Range = Vk.WholeSize };
            infos[1] = new DescriptorBufferInfo { Buffer = requests.Buffer, Offset = 0, Range = Vk.WholeSize };
            infos[2] = new DescriptorBufferInfo { Buffer = list.Buffer, Offset = 0, Range = Vk.WholeSize };
            infos[3] = new DescriptorBufferInfo { Buffer = levels, Offset = levelOffset, Range = levelRange };
            for (uint i = 0; i < 4; i++)
            {
                writes[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = set,
                    DstBinding = i,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.StorageBuffer,
                    PBufferInfo = &infos[i]
                };
            }
            _vk.UpdateDescriptorSets(_device, 4, writes, 0, null);
        }

        void WriteFluxArgSet(DescriptorSet set, Silk.NET.Vulkan.Buffer levels, ulong levelOffset, ulong levelRange,
            Silk.NET.Vulkan.Buffer hw, Silk.NET.Vulkan.Buffer counters, Silk.NET.Vulkan.Buffer args,
            Silk.NET.Vulkan.Buffer pageList, Silk.NET.Vulkan.Buffer requests,
            DescriptorBufferInfo* infos, WriteDescriptorSet* writes)
        {
            infos[0] = new DescriptorBufferInfo { Buffer = levels, Offset = levelOffset, Range = levelRange };
            infos[1] = new DescriptorBufferInfo { Buffer = hw, Offset = 0, Range = Vk.WholeSize };
            infos[2] = new DescriptorBufferInfo { Buffer = counters, Offset = 0, Range = Vk.WholeSize };
            infos[3] = new DescriptorBufferInfo { Buffer = args, Offset = 0, Range = Vk.WholeSize };
            infos[4] = new DescriptorBufferInfo { Buffer = pageList, Offset = 0, Range = Vk.WholeSize };
            infos[5] = new DescriptorBufferInfo { Buffer = requests, Offset = 0, Range = Vk.WholeSize };
            for (uint i = 0; i < 6; i++)
            {
                writes[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = set,
                    DstBinding = i,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.StorageBuffer,
                    PBufferInfo = &infos[i]
                };
            }
            _vk.UpdateDescriptorSets(_device, 6, writes, 0, null);
        }

        void WriteFluxLevelSet(DescriptorSet set,
            Silk.NET.Vulkan.Buffer instances, Silk.NET.Vulkan.Buffer jobs, Silk.NET.Vulkan.Buffer clusters,
            Silk.NET.Vulkan.Buffer levels, ulong levelOffset, ulong levelRange,
            Silk.NET.Vulkan.Buffer requests, Silk.NET.Vulkan.Buffer staticPages, Silk.NET.Vulkan.Buffer dynamicPages,
            Silk.NET.Vulkan.Buffer counters, Silk.NET.Vulkan.Buffer fluxWords, DescriptorBufferInfo* infos, WriteDescriptorSet* writes)
        {
            infos[0] = new DescriptorBufferInfo { Buffer = instances, Offset = 0, Range = Vk.WholeSize };
            infos[1] = new DescriptorBufferInfo { Buffer = jobs, Offset = 0, Range = Vk.WholeSize };
            infos[2] = new DescriptorBufferInfo { Buffer = clusters, Offset = 0, Range = Vk.WholeSize };
            infos[3] = new DescriptorBufferInfo { Buffer = levels, Offset = levelOffset, Range = levelRange };
            infos[4] = new DescriptorBufferInfo { Buffer = requests, Offset = 0, Range = Vk.WholeSize };
            infos[5] = new DescriptorBufferInfo { Buffer = staticPages, Offset = 0, Range = Vk.WholeSize };
            infos[6] = new DescriptorBufferInfo { Buffer = dynamicPages, Offset = 0, Range = Vk.WholeSize };
            infos[7] = new DescriptorBufferInfo { Buffer = counters, Offset = 0, Range = Vk.WholeSize };
            infos[8] = new DescriptorBufferInfo { Buffer = fluxWords, Offset = 0, Range = Vk.WholeSize };
            for (uint i = 0; i < 9; i++)
            {
                writes[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = set,
                    DstBinding = i,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.StorageBuffer,
                    PBufferInfo = &infos[i]
                };
            }
            _vk.UpdateDescriptorSets(_device, 9, writes, 0, null);
        }

        struct FluxPageArgsPush
        {
            public uint DynamicPass;
            public uint OutBase;
            public uint MaxPages;
        }

        struct FluxLevelSelectPush
        {
            public uint JobCount;
            public float PixelTarget;
            public float FocalPx;
            public float ZNear;
            public Vector4 Camera;
            public Vector4 Right;
            public Vector4 Up;
        }

        struct FluxPagePush
        {
            public Vector4 Orientation;
            public Vector4 Right;
            public Vector4 Up;
            public Vector4 Depth;
        }

        static Silk.NET.Vulkan.Buffer VkOf(Virtual3D.Graphics.GPUBuffer buffer)
            => ((GPUBufferVK)buffer).Inner.Buffer;

        static Vector4 NormPlane(float x, float y, float z, float w)
        {
            float len = MathF.Sqrt(x * x + y * y + z * z);
            if (len < 1e-8f)
                return new Vector4(x, y, z, w);
            return new Vector4(x / len, y / len, z / len, w / len);
        }
    }
}
