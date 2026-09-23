using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using OpenTK.Mathematics;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Virtual3D.Core;
using Virtual3D.ECS;
using Virtual3D.Graphics.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        private enum OdoEligibilityResult
        {
            Eligible,
            Disabled,
            Skeletal,
            MissingMesh,
            MissingAsset,
            NonPbrMaterial,
            LightmappedMaterial,
            DisableCullingMaterial
        }

        private struct OdoRegisteredAsset
        {
            public Mesh SourceMesh;
            public int GroupStart;
            public int GroupCount;
            public int ClusterStart;
            public int ClusterCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct OdoCullPushConstants
        {
            public Matrix4 ViewProj;
            public Matrix4 PrevViewProj;
            public Vector4 CameraPos;
            public Vector2 ScreenSize;
            public float MaxMip;
            public uint CandidateCount;
            public uint BypassDepthFilter;
            public uint MaxVisibleClusters;
            public float TargetErrorPixels;
            public float RefineHysteresisPixels;
        }

        private enum OdoGpuTimestampQuery : uint
        {
            TotalStart = 0,
            AfterResetClear = 1,
            AfterCullDispatch = 2,
            AfterCountCopy = 3,
            RasterStart = 4,
            RasterEnd = 5,
            TotalEnd = 6,
            Count = 7
        }

        private DescriptorSetLayout _odoCullDescriptorSetLayout;
        private DescriptorSet[] _odoCullDescriptorSets = new DescriptorSet[2];
        private PipelineLayout _odoCullPipelineLayout;
        private Pipeline _odoCullPipeline;
        private Pipeline _odoVisPipeline;
        private Pipeline _odoVisWireframePipeline;
        private Pipeline _odoVisMeshPipeline;
        private Virtual3D.Graphics.PipelineState _halOdoCullPipeline = null!;
        private Virtual3D.Graphics.PipelineState _halOdoVisPipeline = null!;
        private Virtual3D.Graphics.PipelineState? _halOdoVisWireframePipeline;
        private Virtual3D.Graphics.PipelineState? _halOdoVisMeshPipeline;

        private readonly Dictionary<Mesh, int> _odoMeshToAssetIndex = new();
        private readonly List<OdoRegisteredAsset> _odoRegisteredAssets = new();
        private readonly List<OdoGroupData> _odoGroupDataList = new();
        private readonly List<OdoClusterData> _odoClusterDataList = new();
        private readonly List<OdoClusterVertexData> _odoClusterVertexDataList = new();
        private readonly List<uint> _odoIndexDataList = new();

        private readonly List<OdoInstanceRef> _odoCandidateList = new();
        private readonly List<OdoVisibleClusterInstance> _odoVisibleClusterList = new();
        private readonly List<DrawIndexedIndirectCommand> _odoIndirectList = new();

        private Virtual3D.Graphics.GPUBuffer? _odoGroupDataBuffer;
        private Virtual3D.Graphics.GPUBuffer? _odoClusterDataBuffer;
        private Virtual3D.Graphics.GPUBuffer? _odoClusterVertexBuffer;
        private Virtual3D.Graphics.GPUBuffer? _odoIndexBuffer;
        private Virtual3D.Graphics.GPUBuffer?[] _odoCandidateBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        private Virtual3D.Graphics.GPUBuffer?[] _odoVisibleClusterBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        private Virtual3D.Graphics.GPUBuffer?[] _odoDrawBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        private Virtual3D.Graphics.GPUBuffer?[] _odoDrawCountBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        private Virtual3D.Graphics.GPUBuffer?[] _odoMeshTaskDispatchBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        private bool _odoStaticBuffersDirty = true;

        public int LastOdoCandidateCount { get; private set; }
        public int LastOdoRegisteredClusterCount { get; private set; }
        public string LastOdoSkipSummary { get; private set; } = "ODO skip: no frame data";
        private bool HasOdoCandidates => _odoCandidateList.Count > 0;
        private int _odoRecordedDrawCount;
        private int _odoMorphingClusterCount;
        private int _odoFallbackTriangleCount;
        private int _odoEligibleCount;
        private int _odoSkipDisabledCount;
        private int _odoSkipSkeletalCount;
        private int _odoSkipMissingMeshCount;
        private int _odoSkipMissingAssetCount;
        private int _odoSkipNonPbrMaterialCount;
        private int _odoSkipLightmappedMaterialCount;
        private int _odoSkipDisableCullingCount;
        private int _odoRegisterFailCount;
        private bool _odoWireframeUnsupportedLogged;
        private int _lastCompletedOdoFrontierTriangleCount = -1;
        private int _lastCompletedOdoMorphingClusterCount = -1;
        private int _lastCompletedOdoVisibleClusterCount = -1;
        private readonly Dictionary<string, int> _odoMissingAssetReasons = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _odoActiveBuildStatuses = new(StringComparer.OrdinalIgnoreCase);
        private QueryPool[] _odoGpuTimestampPools = new QueryPool[2];
        private bool _odoGpuTimestampSupported;
        private float _odoGpuTimestampPeriodNs;
        private bool[] _odoGpuTimestampPending = new bool[2];
        private bool[] _odoGpuTimestampUsedMeshPath = new bool[2];
        private string _lastOdoRasterPath = "none";

        private void InitOdoPipelines()
        {
            EnsureOdoShaderCompiled("odo_vis_buffer.vert");
            EnsureOdoShaderCompiled("odo_vis_buffer.frag");
            EnsureOdoShaderCompiled("odo_instance_cull.comp");
            if (_rt.Context.SupportsTaskShaders)
            {
                EnsureOdoShaderCompiled("odo_vis_buffer.mesh");
            }
            InitOdoVisPipelines();
            InitOdoCullPipeline();
        }

        private void InitOdoGpuProfiling()
        {
            PhysicalDeviceProperties props;
            _vk.GetPhysicalDeviceProperties(_rt.Context.PhysicalDevice, out props);
            _odoGpuTimestampPeriodNs = props.Limits.TimestampPeriod;

            uint queueFamilyCount = 0;
            _vk.GetPhysicalDeviceQueueFamilyProperties(_rt.Context.PhysicalDevice, &queueFamilyCount, null);
            if (queueFamilyCount == 0 || _rt.Context.QueueFamilyIndex >= queueFamilyCount || _odoGpuTimestampPeriodNs <= 0.0f)
                return;

            var queueFamilies = stackalloc QueueFamilyProperties[(int)queueFamilyCount];
            _vk.GetPhysicalDeviceQueueFamilyProperties(_rt.Context.PhysicalDevice, &queueFamilyCount, queueFamilies);
            if (queueFamilies[_rt.Context.QueueFamilyIndex].TimestampValidBits == 0)
                return;

            _odoGpuTimestampSupported = true;
            for (int i = 0; i < _odoGpuTimestampPools.Length; i++)
            {
                var queryInfo = new QueryPoolCreateInfo
                {
                    SType = StructureType.QueryPoolCreateInfo,
                    QueryType = QueryType.Timestamp,
                    QueryCount = (uint)OdoGpuTimestampQuery.Count
                };
                _vk.CreateQueryPool(_device, &queryInfo, null, out _odoGpuTimestampPools[i]);
            }
        }

        private void DisposeOdoGpuProfiling()
        {
            for (int i = 0; i < _odoGpuTimestampPools.Length; i++)
            {
                if (_odoGpuTimestampPools[i].Handle != 0)
                {
                    _vk.DestroyQueryPool(_device, _odoGpuTimestampPools[i], null);
                    _odoGpuTimestampPools[i] = default;
                }
            }
        }

        private void BeginOdoGpuTimestampPass(CommandBuffer cmd, int frameIdx)
        {
            if (!_odoGpuTimestampSupported || _odoGpuTimestampPools[frameIdx].Handle == 0)
                return;

            Hal(cmd).ResetQueryPool((nint)(long)_odoGpuTimestampPools[frameIdx].Handle, 0, (uint)OdoGpuTimestampQuery.Count);
            Hal(cmd).WriteTimestamp(Virtual3D.Graphics.PipelineStageMask.TopOfPipe, (nint)(long)_odoGpuTimestampPools[frameIdx].Handle, (uint)OdoGpuTimestampQuery.TotalStart);
            _odoGpuTimestampPending[frameIdx] = true;
            _odoGpuTimestampUsedMeshPath[frameIdx] = false;
        }

        private void WriteOdoGpuTimestamp(CommandBuffer cmd, int frameIdx, OdoGpuTimestampQuery query, PipelineStageFlags stage)
        {
            if (!_odoGpuTimestampSupported || _odoGpuTimestampPools[frameIdx].Handle == 0 || !_odoGpuTimestampPending[frameIdx])
                return;

            Hal(cmd).WriteTimestamp(ToHalStage(stage), (nint)(long)_odoGpuTimestampPools[frameIdx].Handle, (uint)query);
        }

        private static Virtual3D.Graphics.PipelineStageMask ToHalStage(PipelineStageFlags stage)
        {
            if ((stage & PipelineStageFlags.TransferBit) != 0) return Virtual3D.Graphics.PipelineStageMask.Transfer;
            if ((stage & PipelineStageFlags.ComputeShaderBit) != 0) return Virtual3D.Graphics.PipelineStageMask.ComputeShader;
            if ((stage & PipelineStageFlags.AllGraphicsBit) != 0) return Virtual3D.Graphics.PipelineStageMask.AllGraphics;
            if ((stage & PipelineStageFlags.BottomOfPipeBit) != 0) return Virtual3D.Graphics.PipelineStageMask.AllCommands;
            return Virtual3D.Graphics.PipelineStageMask.TopOfPipe;
        }

        private void EndOdoGpuTimestampPass(CommandBuffer cmd, int frameIdx)
        {
            WriteOdoGpuTimestamp(cmd, frameIdx, OdoGpuTimestampQuery.TotalEnd, PipelineStageFlags.BottomOfPipeBit);
        }

        private unsafe void CaptureCompletedOdoGpuProfile(int frameIdx)
        {
            if (!_odoGpuTimestampSupported || !_odoGpuTimestampPending[frameIdx] || _odoGpuTimestampPools[frameIdx].Handle == 0)
                return;

            ulong* timestamps = stackalloc ulong[(int)OdoGpuTimestampQuery.Count];
            Result result = _vk.GetQueryPoolResults(
                _device,
                _odoGpuTimestampPools[frameIdx],
                0,
                (uint)OdoGpuTimestampQuery.Count,
                (nuint)(sizeof(ulong) * (int)OdoGpuTimestampQuery.Count),
                timestamps,
                (ulong)sizeof(ulong),
                QueryResultFlags.QueryResult64Bit);

            _odoGpuTimestampPending[frameIdx] = false;
            if (result != Result.Success)
                return;

            static double ToMs(ulong start, ulong end, float periodNs)
            {
                if (end <= start || periodNs <= 0.0f)
                    return 0.0;
                return (end - start) * periodNs / 1_000_000.0;
            }

            double prepMs = ToMs(timestamps[(int)OdoGpuTimestampQuery.TotalStart], timestamps[(int)OdoGpuTimestampQuery.AfterResetClear], _odoGpuTimestampPeriodNs);
            double cullMs = ToMs(timestamps[(int)OdoGpuTimestampQuery.AfterResetClear], timestamps[(int)OdoGpuTimestampQuery.AfterCullDispatch], _odoGpuTimestampPeriodNs);
            double copyMs = ToMs(timestamps[(int)OdoGpuTimestampQuery.AfterCullDispatch], timestamps[(int)OdoGpuTimestampQuery.AfterCountCopy], _odoGpuTimestampPeriodNs);
            double rasterMs = ToMs(timestamps[(int)OdoGpuTimestampQuery.RasterStart], timestamps[(int)OdoGpuTimestampQuery.RasterEnd], _odoGpuTimestampPeriodNs);
            double totalMs = ToMs(timestamps[(int)OdoGpuTimestampQuery.TotalStart], timestamps[(int)OdoGpuTimestampQuery.TotalEnd], _odoGpuTimestampPeriodNs);

            if (prepMs > 0.0)
                Profiler.AddCustomSample("GPU: ODO Prep/Clear", prepMs);
            if (cullMs > 0.0)
                Profiler.AddCustomSample("GPU: ODO Cull Compute", cullMs);
            if (copyMs > 0.0)
                Profiler.AddCustomSample("GPU: ODO Count Copy", copyMs);
            if (rasterMs > 0.0)
            {
                string rasterLabel = _odoGpuTimestampUsedMeshPath[frameIdx]
                    ? "GPU: ODO Raster Mesh"
                    : "GPU: ODO Raster Indexed";
                Profiler.AddCustomSample(rasterLabel, rasterMs);
                _lastOdoRasterPath = _odoGpuTimestampUsedMeshPath[frameIdx] ? "mesh-task" : "indexed";
            }
            if (totalMs > 0.0)
                Profiler.AddCustomSample("GPU: ODO Total", totalMs);
        }

        private static void EnsureOdoShaderCompiled(string sourceName)
        {
            string srcPath = Path.Combine(VulkanShaderCompiler.SHADER_DIR, sourceName);
            if (!File.Exists(srcPath))
                return;

            string spvPath = srcPath + ".spv";
            if (!File.Exists(spvPath) || File.GetLastWriteTimeUtc(srcPath) > File.GetLastWriteTimeUtc(spvPath))
                VulkanShaderCompiler.CompileShader(srcPath, spvPath, out _);
        }

        private void DestroyOdoVisPipelines()
        {
            _halOdoVisPipeline?.Dispose();
            _halOdoVisPipeline = null!;
            _halOdoVisWireframePipeline?.Dispose();
            _halOdoVisWireframePipeline = null;
            _halOdoVisMeshPipeline?.Dispose();
            _halOdoVisMeshPipeline = null;
            _odoVisPipeline = default;
            _odoVisWireframePipeline = default;
            _odoVisMeshPipeline = default;
        }

        private void InitOdoVisPipelines()
        {
            var vertCode = VulkanShaderCompiler.LoadShaderBytes("odo_vis_buffer.vert.spv");
            var fragCode = VulkanShaderCompiler.LoadShaderBytes("odo_vis_buffer.frag.spv");
            var vertModule = CreateShaderModule(vertCode);
            var fragModule = CreateShaderModule(fragCode);

            int samples = Math.Max(1, _rt.SceneMsaaSamples);
            var sampleFlags = Virtual3D.Graphics.Vulkan.VulkanConversions.ToVkSampleCount(samples);

            var entryPoint = SilkMarshal.StringToPtr("main");
            try
            {
                var shaderStages = stackalloc PipelineShaderStageCreateInfo[2];
                shaderStages[0] = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.VertexBit,
                    Module = vertModule,
                    PName = (byte*)entryPoint
                };
                shaderStages[1] = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.FragmentBit,
                    Module = fragModule,
                    PName = (byte*)entryPoint
                };

                var bindingDescs = stackalloc VertexInputBindingDescription[2];
                bindingDescs[0] = new VertexInputBindingDescription { Binding = 0, Stride = (uint)sizeof(RTVertex), InputRate = VertexInputRate.Vertex };
                bindingDescs[1] = new VertexInputBindingDescription { Binding = 1, Stride = (uint)sizeof(OdoVisibleClusterInstance), InputRate = VertexInputRate.Instance };

                var attributeDescs = stackalloc VertexInputAttributeDescription[5];
                attributeDescs[0] = new VertexInputAttributeDescription { Binding = 1, Location = 1, Format = Format.R32G32B32A32Sfloat, Offset = 0 };
                attributeDescs[1] = new VertexInputAttributeDescription { Binding = 1, Location = 2, Format = Format.R32G32B32A32Sfloat, Offset = 16 };
                attributeDescs[2] = new VertexInputAttributeDescription { Binding = 1, Location = 3, Format = Format.R32G32B32A32Sfloat, Offset = 32 };
                attributeDescs[3] = new VertexInputAttributeDescription { Binding = 1, Location = 4, Format = Format.R32G32B32A32Sfloat, Offset = 48 };
                attributeDescs[4] = new VertexInputAttributeDescription { Binding = 1, Location = 5, Format = Format.R32Uint, Offset = 64 };

                var vertexInputInfo = new PipelineVertexInputStateCreateInfo
                {
                    SType = StructureType.PipelineVertexInputStateCreateInfo,
                    VertexBindingDescriptionCount = 2,
                    PVertexBindingDescriptions = bindingDescs,
                    VertexAttributeDescriptionCount = 5,
                    PVertexAttributeDescriptions = attributeDescs
                };
                var inputAssembly = new PipelineInputAssemblyStateCreateInfo { SType = StructureType.PipelineInputAssemblyStateCreateInfo, Topology = PrimitiveTopology.TriangleList };
                var viewportState = new PipelineViewportStateCreateInfo { SType = StructureType.PipelineViewportStateCreateInfo, ViewportCount = 1, ScissorCount = 1 };
                var multisampling = new PipelineMultisampleStateCreateInfo { SType = StructureType.PipelineMultisampleStateCreateInfo, RasterizationSamples = sampleFlags };
                var depthStencil = new PipelineDepthStencilStateCreateInfo { SType = StructureType.PipelineDepthStencilStateCreateInfo, DepthTestEnable = true, DepthWriteEnable = true, DepthCompareOp = CompareOp.Less };
                var colorBlendAttachment = new PipelineColorBlendAttachmentState { ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit, BlendEnable = false };
                var colorBlending = new PipelineColorBlendStateCreateInfo { SType = StructureType.PipelineColorBlendStateCreateInfo, AttachmentCount = 1, PAttachments = &colorBlendAttachment };

                var dynamicStates = stackalloc DynamicState[5];
                uint dynamicStateCount = BuildGraphicsDynamicStateCount(dynamicStates);
                var dynamicStateInfo = new PipelineDynamicStateCreateInfo { SType = StructureType.PipelineDynamicStateCreateInfo, DynamicStateCount = dynamicStateCount, PDynamicStates = dynamicStates };

                GraphicsPipelineCreateInfo pipelineInfo = new GraphicsPipelineCreateInfo
                {
                    SType = StructureType.GraphicsPipelineCreateInfo,
                    StageCount = 2,
                    PStages = shaderStages,
                    PVertexInputState = &vertexInputInfo,
                    PInputAssemblyState = &inputAssembly,
                    PViewportState = &viewportState,
                    PMultisampleState = &multisampling,
                    PDepthStencilState = &depthStencil,
                    PColorBlendState = &colorBlending,
                    PDynamicState = &dynamicStateInfo,
                    Layout = _visPipelineLayout,
                    RenderPass = default,
                    Subpass = 0,
                    BasePipelineHandle = default,
                    BasePipelineIndex = -1
                };

                var visFormat = Format.R32G32Uint;
                var pipelineRenderingInfo = new PipelineRenderingCreateInfo
                {
                    SType = StructureType.PipelineRenderingCreateInfo,
                    ColorAttachmentCount = 1,
                    PColorAttachmentFormats = &visFormat,
                    DepthAttachmentFormat = Format.D32Sfloat
                };
                pipelineInfo.PNext = &pipelineRenderingInfo;

                var fillRasterizer = new PipelineRasterizationStateCreateInfo
                {
                    SType = StructureType.PipelineRasterizationStateCreateInfo,
                    PolygonMode = PolygonMode.Fill,
                    LineWidth = 1.0f,
                    CullMode = CullModeFlags.None,
                    FrontFace = FrontFace.CounterClockwise
                };
                pipelineInfo.PRasterizationState = &fillRasterizer;
                var odoVertexLayout = new Virtual3D.Graphics.VertexLayout
                {
                    Bindings = new[]
                    {
                        new Virtual3D.Graphics.VertexBindingDesc { Binding = 0, Stride = (uint)sizeof(RTVertex), PerInstance = false },
                        new Virtual3D.Graphics.VertexBindingDesc { Binding = 1, Stride = (uint)sizeof(OdoVisibleClusterInstance), PerInstance = true }
                    },
                    Attributes = new[]
                    {
                        new Virtual3D.Graphics.VertexAttributeDesc { Binding = 1, Location = 1, Format = Virtual3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 0 },
                        new Virtual3D.Graphics.VertexAttributeDesc { Binding = 1, Location = 2, Format = Virtual3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 16 },
                        new Virtual3D.Graphics.VertexAttributeDesc { Binding = 1, Location = 3, Format = Virtual3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 32 },
                        new Virtual3D.Graphics.VertexAttributeDesc { Binding = 1, Location = 4, Format = Virtual3D.Graphics.GPUFormat.R32G32B32A32Sfloat, Offset = 48 },
                        new Virtual3D.Graphics.VertexAttributeDesc { Binding = 1, Location = 5, Format = Virtual3D.Graphics.GPUFormat.R32Uint, Offset = 64 }
                    }
                };
                var odoPushConstants = new[] { new Virtual3D.Graphics.PushConstantRangeDesc { Stages = Virtual3D.Graphics.ShaderStage.AllGraphics, Offset = 0, Size = (uint)sizeof(VisPushConstants) } };
                _halOdoVisPipeline = CreateGraphicsPipeline(vertCode, fragCode,
                    new[] { _resolveDescriptorSetLayout, _rt.TextureDescriptorSetLayout }, 1, true, true,
                    odoPushConstants, writeAlpha: true, additiveBlend: false, vertexLayout: odoVertexLayout, cull: Virtual3D.Graphics.CullMode.None,
                    colorFormats: new[] { Virtual3D.Graphics.GPUFormat.R32G32Uint },
                    depthCompare: Virtual3D.Graphics.CompareOp.Less,
                    dynamicDepthCull: true,
                    sampleCount: samples);
                _odoVisPipeline = ((PipelineStateVK)_halOdoVisPipeline).VkPipeline;

                if (_rt.Context.SupportsFillModeNonSolid)
                {
                    var wireRasterizer = new PipelineRasterizationStateCreateInfo
                    {
                        SType = StructureType.PipelineRasterizationStateCreateInfo,
                        PolygonMode = PolygonMode.Line,
                        LineWidth = 1.0f,
                        CullMode = CullModeFlags.None,
                        FrontFace = FrontFace.CounterClockwise
                    };
                    pipelineInfo.PRasterizationState = &wireRasterizer;
                    _halOdoVisWireframePipeline = CreateGraphicsPipeline(vertCode, fragCode,
                        new[] { _resolveDescriptorSetLayout, _rt.TextureDescriptorSetLayout }, 1, true, true,
                        odoPushConstants, writeAlpha: true, additiveBlend: false, vertexLayout: odoVertexLayout, cull: Virtual3D.Graphics.CullMode.None,
                        polygonMode: Virtual3D.Graphics.PolygonMode.Line,
                        colorFormats: new[] { Virtual3D.Graphics.GPUFormat.R32G32Uint },
                        depthCompare: Virtual3D.Graphics.CompareOp.Less,
                        dynamicDepthCull: true,
                        sampleCount: samples);
                    _odoVisWireframePipeline = ((PipelineStateVK)_halOdoVisWireframePipeline).VkPipeline;
                }
                else
                {
                    _odoVisWireframePipeline = default;
                }
            }
            finally
            {
                SilkMarshal.FreeString(entryPoint);
                _vk.DestroyShaderModule(_device, vertModule, null);
                _vk.DestroyShaderModule(_device, fragModule, null);
            }

            TryInitOdoMeshVisPipeline();
        }

        private void TryInitOdoMeshVisPipeline()
        {
            _odoVisMeshPipeline = default;
            _halOdoVisMeshPipeline = null;
            if (!_rt.Context.SupportsTaskShaders)
                return;

            // Mesh-shader-only pipeline: no task stage. The compute cull pass already writes an
            // exact, compacted list of visible clusters and the indirect draw's group count
            // matches it exactly, so there is nothing left for a task shader to filter/amplify.
            var meshCode = VulkanShaderCompiler.LoadShaderBytes("odo_vis_buffer.mesh.spv");
            var fragCode = VulkanShaderCompiler.LoadShaderBytes("odo_vis_buffer.frag.spv");
            var meshModule = CreateShaderModule(meshCode);
            var fragModule = CreateShaderModule(fragCode);

            var entryPoint = SilkMarshal.StringToPtr("main");
            try
            {
                var shaderStages = stackalloc PipelineShaderStageCreateInfo[2];
                shaderStages[0] = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.MeshBitExt,
                    Module = meshModule,
                    PName = (byte*)entryPoint
                };
                shaderStages[1] = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.FragmentBit,
                    Module = fragModule,
                    PName = (byte*)entryPoint
                };

                var viewportState = new PipelineViewportStateCreateInfo
                {
                    SType = StructureType.PipelineViewportStateCreateInfo,
                    ViewportCount = 1,
                    ScissorCount = 1
                };
                var multisampling = new PipelineMultisampleStateCreateInfo
                {
                    SType = StructureType.PipelineMultisampleStateCreateInfo,
                    RasterizationSamples = Virtual3D.Graphics.Vulkan.VulkanConversions.ToVkSampleCount(Math.Max(1, _rt.SceneMsaaSamples))
                };
                var depthStencil = new PipelineDepthStencilStateCreateInfo
                {
                    SType = StructureType.PipelineDepthStencilStateCreateInfo,
                    DepthTestEnable = true,
                    DepthWriteEnable = true,
                    DepthCompareOp = CompareOp.Less
                };
                var colorBlendAttachment = new PipelineColorBlendAttachmentState
                {
                    ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
                    BlendEnable = false
                };
                var colorBlending = new PipelineColorBlendStateCreateInfo
                {
                    SType = StructureType.PipelineColorBlendStateCreateInfo,
                    AttachmentCount = 1,
                    PAttachments = &colorBlendAttachment
                };
                var dynamicStates = stackalloc DynamicState[5];
                uint dynamicStateCount = BuildGraphicsDynamicStateCount(dynamicStates);
                var dynamicStateInfo = new PipelineDynamicStateCreateInfo
                {
                    SType = StructureType.PipelineDynamicStateCreateInfo,
                    DynamicStateCount = dynamicStateCount,
                    PDynamicStates = dynamicStates
                };
                var rasterizer = new PipelineRasterizationStateCreateInfo
                {
                    SType = StructureType.PipelineRasterizationStateCreateInfo,
                    PolygonMode = PolygonMode.Fill,
                    LineWidth = 1.0f,
                    CullMode = CullModeFlags.None,
                    FrontFace = FrontFace.CounterClockwise
                };
                var visFormat = Format.R32G32Uint;
                var pipelineRenderingInfo = new PipelineRenderingCreateInfo
                {
                    SType = StructureType.PipelineRenderingCreateInfo,
                    ColorAttachmentCount = 1,
                    PColorAttachmentFormats = &visFormat,
                    DepthAttachmentFormat = Format.D32Sfloat
                };

                GraphicsPipelineCreateInfo pipelineInfo = new GraphicsPipelineCreateInfo
                {
                    SType = StructureType.GraphicsPipelineCreateInfo,
                    StageCount = 2,
                    PStages = shaderStages,
                    PVertexInputState = null,
                    PInputAssemblyState = null,
                    PViewportState = &viewportState,
                    PRasterizationState = &rasterizer,
                    PMultisampleState = &multisampling,
                    PDepthStencilState = &depthStencil,
                    PColorBlendState = &colorBlending,
                    PDynamicState = &dynamicStateInfo,
                    Layout = _visPipelineLayout,
                    RenderPass = default,
                    Subpass = 0,
                    BasePipelineHandle = default,
                    BasePipelineIndex = -1,
                    PNext = &pipelineRenderingInfo
                };

                try
                {
                    using var halMeshModule = Graphics!.CreateShaderModule(meshCode);
                    using var halFragModule = Graphics.CreateShaderModule(fragCode);
                    _halOdoVisMeshPipeline = Graphics.CreateGraphicsPipeline(new Virtual3D.Graphics.GraphicsPipelineDesc
                    {
                        MS = halMeshModule,
                        FS = halFragModule,
                        SetLayouts = WrapDescriptorLayouts(_resolveDescriptorSetLayout, _rt.TextureDescriptorSetLayout),
                        PushConstants = new[] { new Virtual3D.Graphics.PushConstantRangeDesc { Stages = Virtual3D.Graphics.ShaderStage.AllGraphics, Offset = 0, Size = (uint)sizeof(VisPushConstants) } },
                        ColorFormats = new[] { Virtual3D.Graphics.GPUFormat.R32G32Uint },
                        DepthFormat = Virtual3D.Graphics.GPUFormat.D32Sfloat,
                        HasDepth = true,
                        Blend = Virtual3D.Graphics.BlendState.Opaque,
                        Cull = Virtual3D.Graphics.CullMode.None,
                        DepthCompare = Virtual3D.Graphics.CompareOp.Less,
                        DepthTest = true,
                        DepthWrite = true,
                        Dynamic = _rt.Context.SupportsExtendedDynamicState
                            ? (Virtual3D.Graphics.DynamicStateFlags.DepthTest
                                | Virtual3D.Graphics.DynamicStateFlags.DepthWrite
                                | Virtual3D.Graphics.DynamicStateFlags.CullMode)
                            : Virtual3D.Graphics.DynamicStateFlags.None,
                        Topology = Virtual3D.Graphics.PrimitiveTopology.TriangleList,
                        PolygonMode = Virtual3D.Graphics.PolygonMode.Fill,
                        FrontFace = Virtual3D.Graphics.FrontFace.CounterClockwise,
                        SampleCount = Math.Max(1, _rt.SceneMsaaSamples)
                    });
                    _odoVisMeshPipeline = ((PipelineStateVK)_halOdoVisMeshPipeline).VkPipeline;
                }
                catch (Exception ex)
                {
                    _odoVisMeshPipeline = default;
                    _halOdoVisMeshPipeline = null;
                    Console.WriteLine($"[ODO] Mesh vis pipeline unavailable, falling back to indexed vis path: {ex.Message}");
                }
            }
            finally
            {
                SilkMarshal.FreeString(entryPoint);
                _vk.DestroyShaderModule(_device, meshModule, null);
                _vk.DestroyShaderModule(_device, fragModule, null);
            }
        }

        private void InitOdoCullPipeline()
        {
            var bindings = stackalloc DescriptorSetLayoutBinding[7];
            for (int i = 0; i < 6; i++)
                bindings[i] = new DescriptorSetLayoutBinding { Binding = (uint)i, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[6] = new DescriptorSetLayoutBinding { Binding = 6, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };

            var layoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 7, PBindings = bindings };
            _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _odoCullDescriptorSetLayout);

            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = (uint)sizeof(OdoCullPushConstants) };
            var setLayout = _odoCullDescriptorSetLayout;
            var plInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout, PushConstantRangeCount = 1, PPushConstantRanges = &pushRange };
            _vk.CreatePipelineLayout(_device, &plInfo, null, out _odoCullPipelineLayout);

            _halOdoCullPipeline = CreateComputePipeline(VulkanShaderCompiler.LoadShaderBytes("odo_instance_cull.comp.spv"),
                new[] { _odoCullDescriptorSetLayout },
                new[] { new Virtual3D.Graphics.PushConstantRangeDesc { Stages = Virtual3D.Graphics.ShaderStage.Compute, Offset = 0, Size = (uint)sizeof(OdoCullPushConstants) } });
            _odoCullPipeline = ((PipelineStateVK)_halOdoCullPipeline).VkPipeline;

            var setLayouts = stackalloc DescriptorSetLayout[2] { _odoCullDescriptorSetLayout, _odoCullDescriptorSetLayout };
            var allocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = setLayouts };
            fixed (DescriptorSet* pSets = _odoCullDescriptorSets)
                _vk.AllocateDescriptorSets(_device, &allocInfo, pSets);
        }

        private OdoEligibilityResult GetOdoEligibility(ERenderable renderable)
        {
            if (!GameRenderer.OdoRuntimeEnabled)
                return OdoEligibilityResult.Disabled;
            if (!renderable.UseODO)
                return OdoEligibilityResult.Disabled;
            if (!IsRasterVisibleKind(renderable.RenderKind))
                return OdoEligibilityResult.Disabled;
            if (renderable.IsSkeletal || renderable.Mesh == null)
                return renderable.Mesh == null ? OdoEligibilityResult.MissingMesh : OdoEligibilityResult.Skeletal;
            if (renderable.Mesh.OdoAsset is not { IsValid: true })
                return OdoEligibilityResult.MissingAsset;
            if (renderable.Material is MaterialPBR pbr)
            {
                if (pbr.LightmapMap != null)
                    return OdoEligibilityResult.LightmappedMaterial;
                if (pbr.DisableCulling)
                    return OdoEligibilityResult.DisableCullingMaterial;
                return OdoEligibilityResult.Eligible;
            }
            if (renderable.Material is UserMaterial userMat)
            {
                if (userMat.UsesAlphaBlend || userMat.UsesRefraction)
                    return OdoEligibilityResult.Disabled;
                return OdoEligibilityResult.Eligible;
            }
            return OdoEligibilityResult.NonPbrMaterial;
        }

        private int EnsureOdoAssetRegistered(Mesh sourceMesh)
        {
            if (sourceMesh.OdoAsset is not { IsValid: true } asset)
                return -1;

            if (_odoMeshToAssetIndex.TryGetValue(sourceMesh, out int existing))
                return existing;

            GetOrRegisterMeshGlobal(sourceMesh);
            if (!_globalMeshToIndex.TryGetValue(sourceMesh, out _))
                return -1;

            int vertexStart = _odoClusterVertexDataList.Count;
            for (int i = 0; i < asset.Vertices.Length; i++)
            {
                OdoClusterVertex vertex = asset.Vertices[i];
                _odoClusterVertexDataList.Add(new OdoClusterVertexData
                {
                    SourceVertexIndex = vertex.SourceVertexIndex,
                    Position = vertex.Position,
                    MorphTargetPosition = vertex.MorphTargetPosition,
                    PackedNormal = vertex.PackedNormal,
                    UV = vertex.UV,
                    PackedTangent = vertex.PackedTangent,
                    PackedColor = vertex.PackedColor,
                    LightmapUV = vertex.LightmapUV
                });
            }

            int indexStart = _odoIndexDataList.Count;
            _odoIndexDataList.AddRange(asset.Indices);

            int groupStart = _odoGroupDataList.Count;
            int clusterStart = _odoClusterDataList.Count;
            for (int i = 0; i < asset.Clusters.Length; i++)
            {
                OdoCluster src = asset.Clusters[i];
                _odoClusterDataList.Add(new OdoClusterData
                {
                    FirstIndex = (uint)(indexStart + src.LocalFirstIndex),
                    IndexCount = (uint)src.IndexCount,
                    VertexStart = (uint)(vertexStart + src.VertexStart),
                    VertexCount = (uint)src.VertexCount,
                    GroupIndex = groupStart + src.GroupIndex,
                    RefinedGroupIndex = src.RefinedGroupIndex >= 0 ? groupStart + src.RefinedGroupIndex : -1,
                    Padding0 = 0.0f,
                    Padding1 = 0.0f,
                    LocalSphere = new Vector4(src.LocalCenter.X, src.LocalCenter.Y, src.LocalCenter.Z, src.LocalRadius)
                });
            }

            for (int i = 0; i < asset.Groups.Length; i++)
            {
                OdoGroup group = asset.Groups[i];
                _odoGroupDataList.Add(new OdoGroupData
                {
                    Error = group.Error,
                    Depth = (uint)Math.Max(group.Depth, 0),
                    ClusterStart = (uint)(clusterStart + group.ClusterStart),
                    ClusterCount = (uint)Math.Max(group.ClusterCount, 0)
                });
            }

            int assetIndex = _odoRegisteredAssets.Count;
            _odoRegisteredAssets.Add(new OdoRegisteredAsset
            {
                SourceMesh = sourceMesh,
                GroupStart = groupStart,
                GroupCount = asset.Groups.Length,
                ClusterStart = clusterStart,
                ClusterCount = asset.Clusters.Length
            });
            _odoMeshToAssetIndex[sourceMesh] = assetIndex;
            _odoStaticBuffersDirty = true;
            LastOdoRegisteredClusterCount = _odoClusterDataList.Count;
            return assetIndex;
        }

        /// <summary>
        /// Refreshes world transforms in-place for the existing ODO candidate list without
        /// rebuilding it, so ODO-eligible entities that move/animate don't force the classic
        /// instance pool through a full structural rebuild every time they change. Candidate
        /// count/eligibility/asset registration is unaffected — only Model/NormalMatrix/PrevModel
        /// are patched, keyed by the entity index stored in InstanceKey.
        /// </summary>
        private void PatchOdoCandidateTransforms(ECSRegistry registry)
        {
            int count = _odoCandidateList.Count;
            for (int i = 0; i < count; i++)
            {
                var candidate = _odoCandidateList[i];
                int entityIdx = (int)candidate.InstanceKey;
                if ((uint)entityIdx >= (uint)registry.Transforms.Length)
                    continue;

                var model = registry.Transforms[entityIdx].WorldMatrix;
                var normalMatrix = model;
                normalMatrix.Invert();
                normalMatrix.Transpose();

                candidate.Model = model;
                candidate.NormalMatrix = normalMatrix;
                candidate.PrevModel = registry.Transforms[entityIdx].PrevMatrix;
                _odoCandidateList[i] = candidate;
            }
        }

        private void ClearOdoCandidates()
        {
            _odoCandidateList.Clear();
            _odoVisibleClusterList.Clear();
            _odoIndirectList.Clear();
            LastOdoCandidateCount = 0;
            _odoRecordedDrawCount = 0;
            _odoMorphingClusterCount = 0;
            _odoFallbackTriangleCount = 0;
            _odoEligibleCount = 0;
            _odoSkipDisabledCount = 0;
            _odoSkipSkeletalCount = 0;
            _odoSkipMissingMeshCount = 0;
            _odoSkipMissingAssetCount = 0;
            _odoSkipNonPbrMaterialCount = 0;
            _odoSkipLightmappedMaterialCount = 0;
            _odoSkipDisableCullingCount = 0;
            _odoRegisterFailCount = 0;
            _odoMissingAssetReasons.Clear();
            _odoActiveBuildStatuses.Clear();
            LastOdoSkipSummary = "ODO skip: no renderables evaluated";
        }

        private void AppendOdoCandidates(ERenderable renderable, uint instanceKey, Mesh sourceMesh, int fallbackTriangleCount, Matrix4 model, Matrix4 prevModel, Matrix4 normalMatrix, uint materialIndex)
        {
            _odoEligibleCount++;
            int assetIndex = EnsureOdoAssetRegistered(sourceMesh);
            if (assetIndex < 0)
            {
                _odoRegisterFailCount++;
                return;
            }

            OdoRegisteredAsset asset = _odoRegisteredAssets[assetIndex];
            _odoFallbackTriangleCount += fallbackTriangleCount;
            string buildStatus = sourceMesh.OdoBuildStatus ?? "unknown";
            _odoActiveBuildStatuses.TryGetValue(buildStatus, out int buildStatusCount);
            _odoActiveBuildStatuses[buildStatus] = buildStatusCount + 1;

            OdoAsset hierarchy = sourceMesh.OdoAsset!;
            for (int i = 0; i < hierarchy.RootGroupIndices.Length; i++)
            {
                int rootGroupIndex = hierarchy.RootGroupIndices[i];
                if ((uint)rootGroupIndex >= (uint)hierarchy.Groups.Length)
                    continue;

                _odoCandidateList.Add(new OdoInstanceRef
                {
                    Model = model,
                    NormalMatrix = normalMatrix,
                    PrevModel = prevModel,
                    MaterialIndex = materialIndex,
                    GroupIndex = asset.GroupStart + rootGroupIndex,
                    InstanceKey = instanceKey,
                    Flags = (uint)PackInstanceFlags(in renderable),
                });
            }

            LastOdoCandidateCount = _odoCandidateList.Count;
        }

        private void UploadOdoClusterData()
        {
            if (!GameRenderer.OdoRuntimeEnabled)
                return;

            Profiler.BeginSample("ODO: Upload Static Buffers");
            if (!_odoStaticBuffersDirty)
            {
                Profiler.EndSample("ODO: Upload Static Buffers");
                return;
            }

            UpdateStaticOdoBuffer(ref _odoGroupDataBuffer, _odoGroupDataList, BufferUsageFlags.StorageBufferBit);
            UpdateStaticOdoBuffer(ref _odoClusterDataBuffer, _odoClusterDataList, BufferUsageFlags.StorageBufferBit);
            UpdateStaticOdoBuffer(ref _odoClusterVertexBuffer, _odoClusterVertexDataList, BufferUsageFlags.StorageBufferBit);
            UpdateStaticOdoBuffer(ref _odoIndexBuffer, _odoIndexDataList, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndexBufferBit);
            _odoStaticBuffersDirty = false;
            LastOdoRegisteredClusterCount = _odoClusterDataList.Count;
            Profiler.EndSample("ODO: Upload Static Buffers");
        }

        private void UpdateStaticOdoBuffer<T>(ref Virtual3D.Graphics.GPUBuffer? buffer, List<T> data, BufferUsageFlags usage) where T : unmanaged
        {
            ulong size = (ulong)Math.Max(data.Count, 1) * (ulong)sizeof(T);
            if (buffer == null || buffer.SizeBytes < size)
            {
                buffer?.Dispose();
                buffer = CreateBuffer(size, usage,
                    MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            }

            if (data.Count == 0)
                return;

            var span = CollectionsMarshal.AsSpan(data);
            fixed (T* pData = span)
            {
                buffer!.Write(0, pData, size);
            }
        }

        private void UploadOdoFrameBuffers(int frameIdx)
        {
            // ODO is currently hard-disabled (OdoRuntimeEnabled=false). Skip all buffer/descriptor
            // work — updating ODO sets with a stale HiZ view was crashing vkUpdateDescriptorSets.
            if (!GameRenderer.OdoRuntimeEnabled)
                return;

            Profiler.BeginSample("ODO: Upload Frame Buffers");
            UpdateBuffer(ref _odoCandidateBuffers[frameIdx], _odoCandidateList, BufferUsageFlags.StorageBufferBit);

            ulong drawBytes = Math.Max((ulong)Math.Max((int)GameRenderer.OdoMaxVisibleClusters, _odoCandidateList.Count) * (ulong)sizeof(DrawIndexedIndirectCommand), 16UL);
            if (_odoDrawBuffers[frameIdx] == null || _odoDrawBuffers[frameIdx]!.SizeBytes < drawBytes)
            {
                _odoDrawBuffers[frameIdx]?.Dispose();
                _odoDrawBuffers[frameIdx] = CreateBuffer(drawBytes,
                    BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferDstBit,
                    MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            }

            ulong visibleBytes = Math.Max((ulong)Math.Max((int)GameRenderer.OdoMaxVisibleClusters, _odoCandidateList.Count) * (ulong)sizeof(OdoVisibleClusterInstance), 16UL);
            if (_odoVisibleClusterBuffers[frameIdx] == null || _odoVisibleClusterBuffers[frameIdx]!.SizeBytes < visibleBytes)
            {
                _odoVisibleClusterBuffers[frameIdx]?.Dispose();
                _odoVisibleClusterBuffers[frameIdx] = CreateBuffer(visibleBytes,
                    BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit | BufferUsageFlags.TransferDstBit,
                    MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            }

            if (_odoDrawCountBuffers[frameIdx] == null)
            {
                _odoDrawCountBuffers[frameIdx] = CreateBuffer(16,
                    BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit,
                    MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            }

            if (_odoMeshTaskDispatchBuffers[frameIdx] == null)
            {
                _odoMeshTaskDispatchBuffers[frameIdx] = CreateBuffer((ulong)sizeof(MeshTaskDispatchCommand),
                    BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferDstBit,
                    MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            }

            UpdateOdoDescriptorSet(frameIdx);
            UpdateResolveDescriptorSet(frameIdx);
            Profiler.EndSample("ODO: Upload Frame Buffers");
        }

        private void UpdateOdoDescriptorSet(int frameIdx)
        {
            if (!GameRenderer.OdoRuntimeEnabled)
                return;
            if (_odoCullDescriptorSets[frameIdx].Handle == 0)
                return;
            if (_odoCandidateBuffers[frameIdx] == null || _odoVisibleClusterBuffers[frameIdx] == null || _odoDrawBuffers[frameIdx] == null || _odoDrawCountBuffers[frameIdx] == null || _odoMeshTaskDispatchBuffers[frameIdx] == null || _odoClusterDataBuffer == null || _odoGroupDataBuffer == null)
                return;

            var b0 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_odoCandidateBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b1 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_odoClusterDataBuffer).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b2 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_odoGroupDataBuffer).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b3 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_odoDrawBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b4 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_odoVisibleClusterBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = Vk.WholeSize };
            var b5 = new DescriptorBufferInfo { Buffer = ((GPUBufferVK)_odoDrawCountBuffers[frameIdx]!).Inner.Buffer, Offset = 0, Range = 4 };
            // Bind THIS manager's RT — ambient Current can be null/wrong during Bake.
            var depthView = _rt.MainLinearDepthFullView.Handle != 0 ? _rt.MainLinearDepthFullView : _rt.Dummy2DView;
            var hiZSampler = _rt.HiZSampler.Handle != 0 ? _rt.HiZSampler : _rt.Sampler;
            if (depthView.Handle == 0 || hiZSampler.Handle == 0)
                return;
            var imgInfo = new DescriptorImageInfo { Sampler = hiZSampler, ImageView = depthView, ImageLayout = ImageLayout.General };

            var writes = stackalloc WriteDescriptorSet[7];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _odoCullDescriptorSets[frameIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b0 };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _odoCullDescriptorSets[frameIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b1 };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _odoCullDescriptorSets[frameIdx], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b2 };
            writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _odoCullDescriptorSets[frameIdx], DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b3 };
            writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _odoCullDescriptorSets[frameIdx], DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b4 };
            writes[5] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _odoCullDescriptorSets[frameIdx], DstBinding = 5, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &b5 };
            writes[6] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _odoCullDescriptorSets[frameIdx], DstBinding = 6, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &imgInfo };
            UpdateDeferredDescriptorSet(_odoCullDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 7));
        }

        private void DispatchOdoCullPass(CommandBuffer cmd, int frameIdx, uint candidateCount, Matrix4 viewProj)
        {
            if (candidateCount == 0 || _odoDrawCountBuffers[frameIdx] == null || _odoDrawBuffers[frameIdx] == null)
                return;

            Profiler.BeginSample("ODO: Record Cull Pass");

            _odoRecordedDrawCount = (int)Math.Min(candidateCount, GameRenderer.OdoMaxVisibleClusters);
            _odoMorphingClusterCount = _lastCompletedOdoMorphingClusterCount;
            LastOdoFrontierTriangleCount = _lastCompletedOdoFrontierTriangleCount;
            if (_lastCompletedOdoFrontierTriangleCount >= 0)
                LastActiveTriangleCount += _lastCompletedOdoFrontierTriangleCount;
            else
                LastActiveTriangleCount += _odoFallbackTriangleCount;
            float targetErrorPixels = GetEffectiveOdoTargetErrorPixels();
            float refineHysteresisPixels = GetEffectiveOdoRefineHysteresisPixels();

            if (_odoMeshTaskDispatchBuffers[frameIdx]!.MappedData != null)
            {
                var meshDispatch = (MeshTaskDispatchCommand*)_odoMeshTaskDispatchBuffers[frameIdx]!.MappedData;
                meshDispatch->GroupCountX = 0;
                meshDispatch->GroupCountY = 1;
                meshDispatch->GroupCountZ = 1;
            }

            Hal(cmd).FillBuffer(_odoDrawCountBuffers[frameIdx]!, 0, 4, 0);
            // The compute path overwrites the first visibleCount draws/clusters and downstream
            // stages consume only that compact prefix, so clearing the full payload buffers just
            // burns bandwidth without affecting correctness.
            VulkanSync.MemoryBarrier(_vk, cmd,
                AccessFlags.TransferWriteBit,
                AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                srcStageOverride: PipelineStageFlags2.TransferBit,
                dstStageOverride: PipelineStageFlags2.ComputeShaderBit);
            WriteOdoGpuTimestamp(cmd, frameIdx, OdoGpuTimestampQuery.AfterResetClear, PipelineStageFlags.TransferBit);

            var push = new OdoCullPushConstants
            {
                ViewProj = viewProj,
                PrevViewProj = _rt.PrevViewProj,
                CameraPos = new Vector4(_rt.CurrentCamPos, 0.0f),
                ScreenSize = new Vector2(_rt.RenderWidth, _rt.RenderHeight),
                MaxMip = _rt.MainLinearDepthMipLevels - 1.0f,
                CandidateCount = candidateCount,
                // ODO's per-cluster Hi-Z test is currently more expensive than the work it saves
                // on dense scenes, so keep it disabled until we have a cheaper coarse reject.
                BypassDepthFilter = 1u,
                MaxVisibleClusters = GameRenderer.OdoMaxVisibleClusters,
                TargetErrorPixels = targetErrorPixels,
                RefineHysteresisPixels = refineHysteresisPixels
            };
            FinalizeOdoSkipSummary();

            Hal(cmd).BindComputePipeline(_halOdoCullPipeline);
            var ds = _odoCullDescriptorSets[frameIdx];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Compute, _halOdoCullPipeline, 0, 1, &ds);
            Hal(cmd).PushConstants(_halOdoCullPipeline, Virtual3D.Graphics.ShaderStage.Compute, 0, (uint)sizeof(OdoCullPushConstants), &push);
            Hal(cmd).Dispatch(candidateCount, 1, 1);

            // Async compute queue: src/dst stage masks must stay compute/transfer-only.
            // Graphics consumption is synchronized via the timeline wait in SubmitECS.
            var drawCountReadyForCopy = new BufferMemoryBarrier
            {
                SType = StructureType.BufferMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.TransferReadBit,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Buffer = ((GPUBufferVK)_odoDrawCountBuffers[frameIdx]!).Inner.Buffer,
                Offset = 0,
                Size = 4
            };
            VulkanSync.BufferBarriers(
                _vk,
                cmd,
                stackalloc BufferMemoryBarrier[1] { drawCountReadyForCopy },
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.TransferBit);
            WriteOdoGpuTimestamp(cmd, frameIdx, OdoGpuTimestampQuery.AfterCullDispatch, PipelineStageFlags.ComputeShaderBit);

            var meshDispatchCopy = new BufferCopy
            {
                SrcOffset = 0,
                DstOffset = 0,
                Size = sizeof(uint)
            };
            Hal(cmd).CopyBuffer(
                _odoDrawCountBuffers[frameIdx]!,
                _odoMeshTaskDispatchBuffers[frameIdx]!,
                meshDispatchCopy.SrcOffset,
                meshDispatchCopy.DstOffset,
                meshDispatchCopy.Size);
            WriteOdoGpuTimestamp(cmd, frameIdx, OdoGpuTimestampQuery.AfterCountCopy, PipelineStageFlags.TransferBit);
            Profiler.EndSample("ODO: Record Cull Pass");
        }

        private void BuildOdoVisibleClustersCpu(int frameIdx, Matrix4 view, Matrix4 viewProj)
        {
            _odoVisibleClusterList.Clear();
            _odoIndirectList.Clear();
            _odoMorphingClusterCount = 0;
            LastOdoFrontierTriangleCount = 0;
            int candidateCount = _odoCandidateList.Count;
            if (candidateCount == 0)
            {
                _odoRecordedDrawCount = 0;
                if (_odoDrawCountBuffers[frameIdx]?.MappedData != null)
                    *(uint*)_odoDrawCountBuffers[frameIdx]!.MappedData = 0u;
                UpdateBuffer(ref _odoVisibleClusterBuffers[frameIdx], _odoVisibleClusterList, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit | BufferUsageFlags.TransferDstBit);
                UpdateBuffer(ref _odoDrawBuffers[frameIdx], _odoIndirectList, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferDstBit);
                UpdateResolveDescriptorSet(frameIdx);
                return;
            }
            float screenMax = Math.Max(_rt.RenderWidth, _rt.RenderHeight);
            Vector3 cameraPos = GetCameraWorldPosition(view);
            var visitedRootGroups = new HashSet<ulong>();
            var expandedGroups = new HashSet<ulong>();
            var processedGroups = new HashSet<ulong>();
            for (int i = 0; i < candidateCount; i++)
            {
                OdoInstanceRef candidate = _odoCandidateList[i];
                int groupIndex = candidate.GroupIndex;
                ulong rootKey = MakeOdoInstanceGroupKey(candidate.InstanceKey, groupIndex);
                if (groupIndex < 0 || !visitedRootGroups.Add(rootKey))
                    continue;

                EmitOdoVisibleGroupRecursive(candidate, groupIndex, viewProj, cameraPos, screenMax, expandedGroups, processedGroups);
            }

            _odoRecordedDrawCount = _odoIndirectList.Count;
            if (_odoDrawCountBuffers[frameIdx]?.MappedData != null)
                *(uint*)_odoDrawCountBuffers[frameIdx]!.MappedData = (uint)_odoRecordedDrawCount;
            LastActiveTriangleCount += LastOdoFrontierTriangleCount;
            UpdateBuffer(ref _odoVisibleClusterBuffers[frameIdx], _odoVisibleClusterList, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit | BufferUsageFlags.TransferDstBit);
            UpdateBuffer(ref _odoDrawBuffers[frameIdx], _odoIndirectList, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferDstBit);
            UpdateResolveDescriptorSet(frameIdx);
            FinalizeOdoSkipSummary();
        }

        private unsafe void CaptureCompletedOdoGpuStats(int frameIdx)
        {
            _lastCompletedOdoFrontierTriangleCount = -1;
            _lastCompletedOdoMorphingClusterCount = -1;
            _lastCompletedOdoVisibleClusterCount = -1;

            if (_odoDrawCountBuffers[frameIdx]?.MappedData == null || _odoVisibleClusterBuffers[frameIdx]?.MappedData == null)
                return;

            uint visibleCount = *(uint*)_odoDrawCountBuffers[frameIdx]!.MappedData;
            ulong maxVisibleByBuffer = _odoVisibleClusterBuffers[frameIdx]!.SizeBytes / (ulong)sizeof(OdoVisibleClusterInstance);
            uint cappedVisibleCount = (uint)Math.Min((ulong)visibleCount, Math.Min(maxVisibleByBuffer, (ulong)_odoClusterDataList.Count));
            if (cappedVisibleCount == 0)
            {
                _lastCompletedOdoVisibleClusterCount = 0;
                _lastCompletedOdoFrontierTriangleCount = 0;
                _lastCompletedOdoMorphingClusterCount = 0;
                return;
            }

            var visibleClusters = (OdoVisibleClusterInstance*)_odoVisibleClusterBuffers[frameIdx]!.MappedData;
            int frontierTriangles = 0;
            int morphingClusters = 0;
            for (uint i = 0; i < cappedVisibleCount; i++)
            {
                uint clusterIndex = visibleClusters[i].ClusterIndex;
                if (clusterIndex >= (uint)_odoClusterDataList.Count)
                    continue;

                frontierTriangles += (int)(_odoClusterDataList[(int)clusterIndex].IndexCount / 3u);
                if (visibleClusters[i].MorphFactor > 0.001f)
                    morphingClusters++;
            }

            _lastCompletedOdoVisibleClusterCount = (int)cappedVisibleCount;
            _lastCompletedOdoFrontierTriangleCount = frontierTriangles;
            _lastCompletedOdoMorphingClusterCount = morphingClusters;
        }

        private void EmitOdoVisibleGroupRecursive(OdoInstanceRef candidate, int groupIndex, Matrix4 viewProj, Vector3 cameraPos, float screenMax, HashSet<ulong> expandedGroups, HashSet<ulong> processedGroups)
        {
            ulong groupKey = MakeOdoInstanceGroupKey(candidate.InstanceKey, groupIndex);
            if (_odoVisibleClusterList.Count >= GameRenderer.OdoMaxVisibleClusters || groupIndex < 0 || !processedGroups.Add(groupKey))
                return;

            if (groupIndex >= _odoGroupDataList.Count)
                return;

            OdoGroupData group = _odoGroupDataList[groupIndex];
            int clusterCount = (int)group.ClusterCount;
            if (clusterCount <= 0)
                return;

            var visible = new bool[clusterCount];
            var refinedErrors = new float[clusterCount];
            var targetErrors = new float[clusterCount];
            var hysteresisPixels = new float[clusterCount];
            var childGroupsToExpand = new HashSet<int>();
            var refinedGroupsInGroup = new HashSet<int>();
            bool groupRefineFiner = false;

            for (int i = 0; i < clusterCount; i++)
            {
                uint clusterIndex = group.ClusterStart + (uint)i;
                if ((int)clusterIndex >= _odoClusterDataList.Count)
                    continue;

                OdoClusterData cluster = _odoClusterDataList[(int)clusterIndex];
                if (cluster.RefinedGroupIndex >= 0)
                    refinedGroupsInGroup.Add(cluster.RefinedGroupIndex);

                Vector3 localCenter = new Vector3(cluster.LocalSphere.X, cluster.LocalSphere.Y, cluster.LocalSphere.Z);
                Vector3 worldCenter = Vector3.TransformPosition(localCenter, candidate.Model);
                float worldScale = MaxScale(candidate.Model);
                float worldRadius = cluster.LocalSphere.W * worldScale;
                if (!SphereInFrustum(viewProj, worldCenter, worldRadius))
                    continue;

                visible[i] = true;
                GetAdaptiveOdoThresholds(cameraPos, candidate, cluster, screenMax, out targetErrors[i], out hysteresisPixels[i]);
                if (cluster.RefinedGroupIndex < 0)
                    continue;

                if (cluster.RefinedGroupIndex >= _odoGroupDataList.Count)
                    continue;

                OdoGroupData refinedGroup = _odoGroupDataList[cluster.RefinedGroupIndex];
                float refinedErrorPx = ComputeProjectedError(cameraPos, candidate, cluster, refinedGroup.Error, screenMax);
                refinedErrors[i] = refinedErrorPx;
                if (refinedErrorPx > targetErrors[i] + hysteresisPixels[i])
                    groupRefineFiner = true;
            }

            // Crack-free frontier: if any visible cluster needs finer detail, refine the whole
            // group together so coarse parent clusters never tile against partial child coverage.
            if (groupRefineFiner)
            {
                foreach (int refinedGroupIndex in refinedGroupsInGroup)
                    childGroupsToExpand.Add(refinedGroupIndex);
            }

            for (int i = 0; i < clusterCount; i++)
            {
                if (!visible[i])
                    continue;

                uint clusterIndex = group.ClusterStart + (uint)i;
                if ((int)clusterIndex >= _odoClusterDataList.Count)
                    continue;

                OdoClusterData cluster = _odoClusterDataList[(int)clusterIndex];
                ulong refinedGroupKey = cluster.RefinedGroupIndex >= 0
                    ? MakeOdoInstanceGroupKey(candidate.InstanceKey, cluster.RefinedGroupIndex)
                    : 0UL;
                if (cluster.RefinedGroupIndex >= 0 &&
                    (groupRefineFiner ||
                     childGroupsToExpand.Contains(cluster.RefinedGroupIndex) ||
                     expandedGroups.Contains(refinedGroupKey)))
                    continue;

                if (_odoVisibleClusterList.Count >= GameRenderer.OdoMaxVisibleClusters)
                    break;

                uint outIdx = (uint)_odoVisibleClusterList.Count;
                _odoIndirectList.Add(new DrawIndexedIndirectCommand
                {
                    IndexCount = cluster.IndexCount,
                    InstanceCount = 1,
                    FirstIndex = cluster.FirstIndex,
                    VertexOffset = 0,
                    FirstInstance = outIdx
                });

                float morphFactor = cluster.RefinedGroupIndex >= 0
                    ? ComputeMorphFactor(refinedErrors[i], targetErrors[i], hysteresisPixels[i])
                    : 0.0f;
                _odoVisibleClusterList.Add(new OdoVisibleClusterInstance
                {
                    Model = candidate.Model,
                    TaggedInstanceId = 0x80000000u | (outIdx + 1u),
                    MorphFactor = morphFactor,
                    MaterialIndex = candidate.MaterialIndex,
                    ClusterIndex = clusterIndex,
                    NormalMatrix = candidate.NormalMatrix,
                    PrevModel = candidate.PrevModel,
                    Flags = candidate.Flags
                });
                if (morphFactor > 0.001f)
                    _odoMorphingClusterCount++;
                LastOdoFrontierTriangleCount += (int)(cluster.IndexCount / 3u);
            }

            foreach (int childGroupIndex in childGroupsToExpand)
            {
                if (_odoVisibleClusterList.Count >= GameRenderer.OdoMaxVisibleClusters)
                    break;

                ulong childGroupKey = MakeOdoInstanceGroupKey(candidate.InstanceKey, childGroupIndex);
                if (!expandedGroups.Add(childGroupKey))
                    continue;

                EmitOdoVisibleGroupRecursive(candidate, childGroupIndex, viewProj, cameraPos, screenMax, expandedGroups, processedGroups);
            }
        }

        private static ulong MakeOdoInstanceGroupKey(uint instanceKey, int groupIndex)
        {
            return ((ulong)instanceKey << 32) | (uint)groupIndex;
        }

        private void RecordOdoVisBufferDraws(CommandBuffer cmd, Matrix4 view, Matrix4 vulkanProj)
        {
            if (!HasOdoCandidates || _odoVisibleClusterBuffers[_frameIndex] == null || _odoDrawBuffers[_frameIndex] == null || _odoIndexBuffer == null || _odoRecordedDrawCount <= 0)
                return;

            Profiler.BeginSample("ODO: Record Raster Pass");
            var push = new VisPushConstants
            {
                ViewProj = view * vulkanProj,
                View = view,
                PrevViewProj = _rt.PrevViewProj,
                ClipPlane = _waterPlanarPassActive ? _waterPlanarClipPlane : default
            };

            Virtual3D.Graphics.PipelineState selectedPipeline = _halOdoVisPipeline;
            bool viewportWireframe = GameRenderer.ViewportRenderMode == ViewportRenderMode.Wireframe;
            bool wantWireframe = GameRenderer.OdoDebugWireframe || viewportWireframe;
            bool useMeshShaderPath =
                GameRenderer.EnableOdoMeshShaderFastPath &&
                _odoVisMeshPipeline.Handle != 0 &&
                _rt.Context.SupportsTaskShaders &&
                _rt.Context.MeshShaderExtension != null &&
                !wantWireframe;
            if (wantWireframe)
            {
                if (_odoVisWireframePipeline.Handle != 0)
                {
                    selectedPipeline = _halOdoVisWireframePipeline!;
                }
                else if (!_odoWireframeUnsupportedLogged)
                {
                    Console.WriteLine("[ODO] Wireframe requested, but FillModeNonSolid is unavailable on this device/session.");
                    _odoWireframeUnsupportedLogged = true;
                }
            }
            else if (useMeshShaderPath)
            {
                selectedPipeline = _halOdoVisMeshPipeline!;
            }
            _lastOdoRasterPath = wantWireframe
                ? "wireframe"
                : (useMeshShaderPath ? "mesh" : "indexed");
            _odoGpuTimestampUsedMeshPath[_frameIndex] = useMeshShaderPath;
            Hal(cmd).BindPipeline(selectedPipeline);
            SetGraphicsDepthCullState(cmd, true, true, CullModeFlags.BackBit);
            var pushStages = Virtual3D.Graphics.ShaderStage.Vertex
                | Virtual3D.Graphics.ShaderStage.Fragment
                | Virtual3D.Graphics.ShaderStage.Task
                | Virtual3D.Graphics.ShaderStage.Mesh;
            Hal(cmd).PushConstants(selectedPipeline, pushStages, 0, (uint)sizeof(VisPushConstants), &push);

            var dsArr = stackalloc DescriptorSet[2];
            dsArr[0] = _resolveDescriptorSets[_frameIndex];
            dsArr[1] = _rt.TextureDescriptorSet;
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, selectedPipeline, 0, 2, dsArr);

            if (useMeshShaderPath)
            {
                WriteOdoGpuTimestamp(cmd, _frameIndex, OdoGpuTimestampQuery.RasterStart, PipelineStageFlags.AllGraphicsBit);
                _rt.Context.MeshShaderExtension!.CmdDrawMeshTasksIndirect(
                    cmd,
                    ((GPUBufferVK)_odoMeshTaskDispatchBuffers[_frameIndex]!).Inner.Buffer,
                    0,
                    1,
                    (uint)sizeof(MeshTaskDispatchCommand));
                WriteOdoGpuTimestamp(cmd, _frameIndex, OdoGpuTimestampQuery.RasterEnd, PipelineStageFlags.AllGraphicsBit);
                Profiler.EndSample("ODO: Record Raster Pass");
                return;
            }

            Hal(cmd).BindVertexBuffer(1, _odoVisibleClusterBuffers[_frameIndex]!, 0);
            Hal(cmd).BindIndexBuffer(_odoIndexBuffer, 0, Virtual3D.Graphics.IndexType.UInt32);

            WriteOdoGpuTimestamp(cmd, _frameIndex, OdoGpuTimestampQuery.RasterStart, PipelineStageFlags.AllGraphicsBit);
            Hal(cmd).DrawIndexedIndirectCount(
                _odoDrawBuffers[_frameIndex]!,
                0,
                _odoDrawCountBuffers[_frameIndex]!,
                0,
                (uint)GameRenderer.OdoMaxVisibleClusters,
                (uint)sizeof(DrawIndexedIndirectCommand));
            WriteOdoGpuTimestamp(cmd, _frameIndex, OdoGpuTimestampQuery.RasterEnd, PipelineStageFlags.AllGraphicsBit);
            Profiler.EndSample("ODO: Record Raster Pass");
        }

        private static float MaxScale(Matrix4 matrix)
        {
            Vector3 c0 = new Vector3(matrix.M11, matrix.M12, matrix.M13);
            Vector3 c1 = new Vector3(matrix.M21, matrix.M22, matrix.M23);
            Vector3 c2 = new Vector3(matrix.M31, matrix.M32, matrix.M33);
            return Math.Max(c0.Length, Math.Max(c1.Length, c2.Length));
        }

        private static float GetEffectiveOdoTargetErrorPixels()
        {
            // Keep the runtime budget in a sane range without forcing excessive detail.
            return Math.Clamp(GameRenderer.OdoTargetErrorPixels, 0.1f, 1.0f);
        }

        private static float GetEffectiveOdoRefineHysteresisPixels()
        {
            float target = GetEffectiveOdoTargetErrorPixels();
            return Math.Clamp(GameRenderer.OdoRefineHysteresisPixels, 0.05f, Math.Max(target * 0.5f, 0.05f));
        }

        private static float ComputeProjectedRadiusPixels(Vector3 cameraPos, OdoInstanceRef candidate, OdoClusterData cluster, float screenMax)
        {
            Vector3 localCenter = new Vector3(cluster.LocalSphere.X, cluster.LocalSphere.Y, cluster.LocalSphere.Z);
            Vector3 worldCenter = Vector3.TransformPosition(localCenter, candidate.Model);
            float worldScale = MaxScale(candidate.Model);
            float worldRadius = cluster.LocalSphere.W * worldScale;
            float distance = Math.Max((worldCenter - cameraPos).Length, 1e-3f);
            return worldRadius * screenMax / distance;
        }

        private static void GetAdaptiveOdoThresholds(Vector3 cameraPos, OdoInstanceRef candidate, OdoClusterData cluster, float screenMax, out float targetErrorPixels, out float refineHysteresisPixels)
        {
            float baseTarget = GetEffectiveOdoTargetErrorPixels();
            float baseHysteresis = GetEffectiveOdoRefineHysteresisPixels();
            float projectedRadiusPixels = ComputeProjectedRadiusPixels(cameraPos, candidate, cluster, screenMax);

            // Two-regime policy:
            // - small on-screen clusters get a looser budget so they simplify aggressively
            // - large on-screen clusters get a much tighter budget so they approach full detail
            // Blend smoothly in between so the frontier changes continuously with distance.
            float farTarget = Math.Min(Math.Max(baseTarget * 8.0f, 2.0f), 8.0f);
            float nearTarget = Math.Max(baseTarget * 0.02f, 0.02f);
            float farHysteresis = Math.Min(Math.Max(baseHysteresis * 8.0f, 0.5f), 2.0f);
            float nearHysteresis = Math.Max(baseHysteresis * 0.25f, 0.05f);

            const float farRadiusPixels = 48.0f;
            const float nearRadiusPixels = 192.0f;
            float t = Math.Clamp((projectedRadiusPixels - farRadiusPixels) / (nearRadiusPixels - farRadiusPixels), 0.0f, 1.0f);
            float smooth = t * t * (3.0f - 2.0f * t);

            targetErrorPixels = farTarget + (nearTarget - farTarget) * smooth;
            refineHysteresisPixels = farHysteresis + (nearHysteresis - farHysteresis) * smooth;
            refineHysteresisPixels = Math.Max(refineHysteresisPixels, Math.Max(targetErrorPixels * 0.5f, 0.05f));
        }

        private static float ComputeProjectedError(Vector3 cameraPos, OdoInstanceRef candidate, OdoClusterData cluster, float geometricError, float screenMax)
        {
            if (geometricError >= float.MaxValue * 0.5f)
                return float.MaxValue;

            Vector3 localCenter = new Vector3(cluster.LocalSphere.X, cluster.LocalSphere.Y, cluster.LocalSphere.Z);
            Vector3 worldCenter = Vector3.TransformPosition(localCenter, candidate.Model);
            float worldScale = MaxScale(candidate.Model);
            float distance = Math.Max((worldCenter - cameraPos).Length, 1e-3f);
            return geometricError * worldScale * screenMax / distance;
        }

        private float ComputeMorphFactor(float refinedErrorPixels, float targetErrorPixels, float refineHysteresisPixels)
        {
            if (refinedErrorPixels <= 0.0f || refineHysteresisPixels <= 1e-3f)
                return 0.0f;

            float start = targetErrorPixels - refineHysteresisPixels;
            float t = (refinedErrorPixels - start) / Math.Max(refineHysteresisPixels, 1e-3f);
            return Math.Clamp(t, 0.0f, 1.0f);
        }

        private static bool SphereInFrustum(Matrix4 viewProj, Vector3 center, float radius)
        {
            Span<Vector4> planes = stackalloc Vector4[6];
            planes[0] = new Vector4(viewProj.M14 + viewProj.M11, viewProj.M24 + viewProj.M21, viewProj.M34 + viewProj.M31, viewProj.M44 + viewProj.M41);
            planes[1] = new Vector4(viewProj.M14 - viewProj.M11, viewProj.M24 - viewProj.M21, viewProj.M34 - viewProj.M31, viewProj.M44 - viewProj.M41);
            planes[2] = new Vector4(viewProj.M14 + viewProj.M12, viewProj.M24 + viewProj.M22, viewProj.M34 + viewProj.M32, viewProj.M44 + viewProj.M42);
            planes[3] = new Vector4(viewProj.M14 - viewProj.M12, viewProj.M24 - viewProj.M22, viewProj.M34 - viewProj.M32, viewProj.M44 - viewProj.M42);
            planes[4] = new Vector4(viewProj.M13, viewProj.M23, viewProj.M33, viewProj.M43);
            planes[5] = new Vector4(viewProj.M14 - viewProj.M13, viewProj.M24 - viewProj.M23, viewProj.M34 - viewProj.M33, viewProj.M44 - viewProj.M43);

            for (int i = 0; i < planes.Length; i++)
            {
                Vector3 normal = planes[i].Xyz;
                float len = normal.Length;
                if (len < 1e-5f)
                    continue;
                Vector4 plane = planes[i] / len;
                if (Vector3.Dot(plane.Xyz, center) + plane.W < -radius)
                    return false;
            }

            return true;
        }

        private void RecordOdoEligibility(ERenderable renderable, OdoEligibilityResult result)
        {
            switch (result)
            {
                case OdoEligibilityResult.Disabled:
                    _odoSkipDisabledCount++;
                    break;
                case OdoEligibilityResult.Skeletal:
                    _odoSkipSkeletalCount++;
                    break;
                case OdoEligibilityResult.MissingMesh:
                    _odoSkipMissingMeshCount++;
                    break;
                case OdoEligibilityResult.MissingAsset:
                    _odoSkipMissingAssetCount++;
                    string reason = renderable.Mesh?.OdoBuildStatus ?? "unknown";
                    if (_odoMissingAssetReasons.TryGetValue(reason, out int count))
                        _odoMissingAssetReasons[reason] = count + 1;
                    else
                        _odoMissingAssetReasons[reason] = 1;
                    break;
                case OdoEligibilityResult.NonPbrMaterial:
                    _odoSkipNonPbrMaterialCount++;
                    break;
                case OdoEligibilityResult.LightmappedMaterial:
                    _odoSkipLightmappedMaterialCount++;
                    break;
                case OdoEligibilityResult.DisableCullingMaterial:
                    _odoSkipDisableCullingCount++;
                    break;
            }
        }

        private void FinalizeOdoSkipSummary()
        {
            string summary =
                $"ODO elig={_odoEligibleCount} d={_odoSkipDisabledCount} skel={_odoSkipSkeletalCount} " +
                $"nomesh={_odoSkipMissingMeshCount} noasset={_odoSkipMissingAssetCount} " +
                $"nonpbr={_odoSkipNonPbrMaterialCount} lightmap={_odoSkipLightmappedMaterialCount} " +
                $"nocull={_odoSkipDisableCullingCount} " +
                $"regfail={_odoRegisterFailCount}";

            if (_odoMissingAssetReasons.Count > 0)
            {
                var sb = new StringBuilder();
                bool first = true;
                foreach (var kvp in _odoMissingAssetReasons)
                {
                    if (!first)
                        sb.Append(',');
                    first = false;
                    sb.Append(kvp.Key);
                    sb.Append(':');
                    sb.Append(kvp.Value);
                }
                summary += $" | noasset_reasons={sb}";
            }

            if (LastOdoCandidateCount > 0 || LastOdoRegisteredClusterCount > 0)
            {
                summary += $" | active cand={LastOdoCandidateCount} reg={LastOdoRegisteredClusterCount} frontier={_odoRecordedDrawCount}";
                if (_odoMorphingClusterCount >= 0)
                    summary += $" morph={_odoMorphingClusterCount}";
                if (LastOdoFrontierTriangleCount >= 0)
                    summary += $" frontier_tris={LastOdoFrontierTriangleCount}";
                if (_odoActiveBuildStatuses.Count > 0)
                {
                    var sb = new StringBuilder();
                    bool first = true;
                    foreach (var kvp in _odoActiveBuildStatuses)
                    {
                        if (!first)
                            sb.Append(',');
                        first = false;
                        sb.Append(kvp.Key);
                        if (kvp.Value > 1)
                        {
                            sb.Append(':');
                            sb.Append(kvp.Value);
                        }
                    }
                    summary += $" build={sb}";
                }
            }

            LastOdoSkipSummary = summary;
        }
    }
}
