using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Silk.NET.Core.Native;
using Virtual3D.World;
using Virtual3D.Vulkan;
using Virtual3D.ECS;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        private Pipeline _waterPipeline;
        private PipelineLayout _waterLayout;
        private DescriptorSetLayout _waterSetLayout;
        private DescriptorPool _waterPool;
        private readonly DescriptorSet[] _waterSets = new DescriptorSet[2];
        private bool _waterReady;
        private bool _waterSurfacesActive;
        private readonly List<WaterComponent> _waterScratch = new(8);

        // Planar reflection / refraction frames — rendered via main vis/resolve/clustered lighting.
        private bool _waterPlanarPassActive;
        private Vector4 _waterPlanarClipPlane;
        private ImageView _overrideLitColorView;
        private Virtual3D.Graphics.PipelineState _halWaterPlanarAmbient = null!;
        private Virtual3D.Graphics.PipelineState _halWaterPlanarLight = null!;
        private Image _waterReflectColor, _waterRefractColor;
        private DeviceMemory _waterReflectColorMem, _waterRefractColorMem;
        private ImageView _waterReflectColorView, _waterRefractColorView;
        private Image _waterReflectDepth, _waterRefractDepth;
        private DeviceMemory _waterReflectDepthMem, _waterRefractDepthMem;
        private ImageView _waterReflectDepthView, _waterRefractDepthView;
        private ImageLayout _waterReflectColorLayout = ImageLayout.Undefined;
        private ImageLayout _waterRefractColorLayout = ImageLayout.Undefined;
        private ImageLayout _waterReflectDepthLayout = ImageLayout.Undefined;
        private ImageLayout _waterRefractDepthLayout = ImageLayout.Undefined;
        private int _waterPlanarW, _waterPlanarH;
        private bool _waterPlanarFramesValid;
        private Matrix4 _waterReflectView = Matrix4.Identity;

        [StructLayout(LayoutKind.Sequential)]
        private struct WaterPushConstants
        {
            public Matrix4 Model;
            public Matrix4 ViewProj;
            public Matrix4 ReflectViewProj;
            public Vector4 CamPosTime;
            public Vector4 Albedo;
            public Vector4 Params;
            public Vector4 AbsorptionEnv;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaterPlanarPushConstants
        {
            public Matrix4 Model;
            public Matrix4 View;
            public Matrix4 Proj;
            public Vector4 CamWater;   // xyz cam, w waterY
            public Vector4 Albedo;
            public ulong VertexAddress;
            public int AlbedoMapIdx;
            public int LightIndex;    // -1 ambient
            public int ClipMode;
            public int PassMode;      // 0 ambient, 1 light
        }

        private void InitWaterPipeline()
        {
            if (_waterReady)
                return;

            try
            {
                var bindings = stackalloc DescriptorSetLayoutBinding[6];
                for (uint i = 0; i < 6; i++)
                {
                    bindings[i] = new DescriptorSetLayoutBinding
                    {
                        Binding = i,
                        DescriptorType = DescriptorType.CombinedImageSampler,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.FragmentBit
                    };
                }

                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = 6,
                    PBindings = bindings
                };
                if (_vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _waterSetLayout) != Result.Success)
                    throw new Exception("water descriptor set layout");

                var pushRange = new PushConstantRange
                {
                    StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                    Offset = 0,
                    Size = (uint)sizeof(WaterPushConstants)
                };
                var setLayout = _waterSetLayout;
                var pipeLayoutInfo = new PipelineLayoutCreateInfo
                {
                    SType = StructureType.PipelineLayoutCreateInfo,
                    SetLayoutCount = 1,
                    PSetLayouts = &setLayout,
                    PushConstantRangeCount = 1,
                    PPushConstantRanges = &pushRange
                };
                if (_vk.CreatePipelineLayout(_device, &pipeLayoutInfo, null, out _waterLayout) != Result.Success)
                    throw new Exception("water pipeline layout");

                var poolSizes = stackalloc DescriptorPoolSize[1];
                poolSizes[0] = new DescriptorPoolSize
                {
                    Type = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 12
                };
                var poolInfo = new DescriptorPoolCreateInfo
                {
                    SType = StructureType.DescriptorPoolCreateInfo,
                    MaxSets = 2,
                    PoolSizeCount = 1,
                    PPoolSizes = poolSizes
                };
                if (_vk.CreateDescriptorPool(_device, &poolInfo, null, out _waterPool) != Result.Success)
                    throw new Exception("water descriptor pool");

                var layouts = stackalloc DescriptorSetLayout[2] { _waterSetLayout, _waterSetLayout };
                var alloc = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _waterPool,
                    DescriptorSetCount = 2,
                    PSetLayouts = layouts
                };
                fixed (DescriptorSet* sets = _waterSets)
                {
                    if (_vk.AllocateDescriptorSets(_device, &alloc, sets) != Result.Success)
                        throw new Exception("water descriptor sets");
                }

                var vertCode = VulkanShaderCompiler.LoadShaderBytes("water.vert.spv");
                var fragCode = VulkanShaderCompiler.LoadShaderBytes("water.frag.spv");
                var vertModule = CreateShaderModule(vertCode);
                var fragModule = CreateShaderModule(fragCode);
                var entryPoint = SilkMarshal.StringToPtr("main");
                try
                {
                    var stages = stackalloc PipelineShaderStageCreateInfo[2];
                    stages[0] = new PipelineShaderStageCreateInfo
                    {
                        SType = StructureType.PipelineShaderStageCreateInfo,
                        Stage = ShaderStageFlags.VertexBit,
                        Module = vertModule,
                        PName = (byte*)entryPoint
                    };
                    stages[1] = new PipelineShaderStageCreateInfo
                    {
                        SType = StructureType.PipelineShaderStageCreateInfo,
                        Stage = ShaderStageFlags.FragmentBit,
                        Module = fragModule,
                        PName = (byte*)entryPoint
                    };

                    var bindingDesc = new VertexInputBindingDescription
                    {
                        Binding = 0,
                        Stride = (uint)sizeof(RTVertex),
                        InputRate = VertexInputRate.Vertex
                    };
                    var attrs = stackalloc VertexInputAttributeDescription[4];
                    attrs[0] = new VertexInputAttributeDescription { Binding = 0, Location = 0, Format = Format.R32G32B32Sfloat, Offset = 0 };
                    attrs[1] = new VertexInputAttributeDescription { Binding = 0, Location = 1, Format = Format.A2B10G10R10UnormPack32, Offset = 12 };
                    attrs[2] = new VertexInputAttributeDescription { Binding = 0, Location = 2, Format = Format.R32G32Sfloat, Offset = 16 };
                    attrs[3] = new VertexInputAttributeDescription { Binding = 0, Location = 3, Format = Format.A2B10G10R10UnormPack32, Offset = 24 };

                    var vertexInput = new PipelineVertexInputStateCreateInfo
                    {
                        SType = StructureType.PipelineVertexInputStateCreateInfo,
                        VertexBindingDescriptionCount = 1,
                        PVertexBindingDescriptions = &bindingDesc,
                        VertexAttributeDescriptionCount = 4,
                        PVertexAttributeDescriptions = attrs
                    };
                    var inputAssembly = new PipelineInputAssemblyStateCreateInfo
                    {
                        SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                        Topology = PrimitiveTopology.TriangleList
                    };
                    var viewportState = new PipelineViewportStateCreateInfo
                    {
                        SType = StructureType.PipelineViewportStateCreateInfo,
                        ViewportCount = 1,
                        ScissorCount = 1
                    };
                    var rasterizer = new PipelineRasterizationStateCreateInfo
                    {
                        SType = StructureType.PipelineRasterizationStateCreateInfo,
                        PolygonMode = PolygonMode.Fill,
                        LineWidth = 1f,
                        CullMode = CullModeFlags.None,
                        FrontFace = FrontFace.CounterClockwise
                    };
                    var multisampling = new PipelineMultisampleStateCreateInfo
                    {
                        SType = StructureType.PipelineMultisampleStateCreateInfo,
                        RasterizationSamples = SampleCountFlags.Count1Bit
                    };
                    var depthStencil = new PipelineDepthStencilStateCreateInfo
                    {
                        SType = StructureType.PipelineDepthStencilStateCreateInfo,
                        DepthTestEnable = true,
                        // Write plane depth so rain particles / volume / soft-fade see water
                        // instead of cleared sky behind the surface.
                        DepthWriteEnable = true,
                        DepthCompareOp = CompareOp.LessOrEqual
                    };
                    var blendAttach = new PipelineColorBlendAttachmentState
                    {
                        ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
                        BlendEnable = false
                    };
                    var colorBlend = new PipelineColorBlendStateCreateInfo
                    {
                        SType = StructureType.PipelineColorBlendStateCreateInfo,
                        AttachmentCount = 1,
                        PAttachments = &blendAttach
                    };
                    var dynStates = stackalloc DynamicState[5];
                    uint dynCount = BuildGraphicsDynamicStateCount(dynStates);
                    var dynamicState = new PipelineDynamicStateCreateInfo
                    {
                        SType = StructureType.PipelineDynamicStateCreateInfo,
                        DynamicStateCount = dynCount,
                        PDynamicStates = dynStates
                    };

                    var pipeInfo = new GraphicsPipelineCreateInfo
                    {
                        SType = StructureType.GraphicsPipelineCreateInfo,
                        StageCount = 2,
                        PStages = stages,
                        PVertexInputState = &vertexInput,
                        PInputAssemblyState = &inputAssembly,
                        PViewportState = &viewportState,
                        PRasterizationState = &rasterizer,
                        PMultisampleState = &multisampling,
                        PDepthStencilState = &depthStencil,
                        PColorBlendState = &colorBlend,
                        PDynamicState = &dynamicState,
                        Layout = _waterLayout
                    };
                    var colorFmt = Format.R16G16B16A16Sfloat;
                    var renderingInfo = new PipelineRenderingCreateInfo
                    {
                        SType = StructureType.PipelineRenderingCreateInfo,
                        ColorAttachmentCount = 1,
                        PColorAttachmentFormats = &colorFmt,
                        DepthAttachmentFormat = Format.D32Sfloat
                    };
                    pipeInfo.PNext = &renderingInfo;

                    Pipeline pipeline;
                    if (_vk.CreateGraphicsPipelines(_device, default, 1, &pipeInfo, null, &pipeline) != Result.Success)
                        throw new Exception("CreateGraphicsPipelines");
                    _waterPipeline = pipeline;
                }
                finally
                {
                    _vk.DestroyShaderModule(_device, vertModule, null);
                    _vk.DestroyShaderModule(_device, fragModule, null);
                    SilkMarshal.Free(entryPoint);
                }

                _waterReady = true;
                Console.WriteLine("[VulkanRasterManager] Water pipeline ready (planar reflect/refract frames)");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VulkanRasterManager] Water pipeline init failed: {ex.Message}");
                DestroyWaterPipeline();
            }
        }

        private void InitWaterPlanarPipeline()
        {
            if (_halWaterPlanarAmbient != null && _halWaterPlanarLight != null)
                return;

            var vertCode = VulkanShaderCompiler.LoadShaderBytes("water_planar.vert.spv");
            var fragCode = VulkanShaderCompiler.LoadShaderBytes("water_planar.frag.spv");
            var layouts = new[]
            {
                _rt.TextureDescriptorSetLayout,
                _globalDescriptorSetLayout,
                _shadowDescriptorSetLayout
            };
            var push = new[]
            {
                new Virtual3D.Graphics.PushConstantRangeDesc
                {
                    Stages = Virtual3D.Graphics.ShaderStage.Vertex | Virtual3D.Graphics.ShaderStage.Fragment,
                    Offset = 0,
                    Size = (uint)sizeof(WaterPlanarPushConstants)
                }
            };

            _halWaterPlanarAmbient = CreateGraphicsPipeline(
                vertCode, fragCode, layouts, 1,
                depthTest: true, depthWrite: true, push,
                writeAlpha: true, additiveBlend: false,
                colorFormat: Format.R16G16B16A16Sfloat,
                cull: Virtual3D.Graphics.CullMode.None,
                colorBlends: [Virtual3D.Graphics.BlendState.Opaque],
                depthCompare: Virtual3D.Graphics.CompareOp.Less,
                hasDepthAttachment: true);

            _halWaterPlanarLight = CreateGraphicsPipeline(
                vertCode, fragCode, layouts, 1,
                depthTest: true, depthWrite: false, push,
                writeAlpha: true, additiveBlend: true,
                colorFormat: Format.R16G16B16A16Sfloat,
                cull: Virtual3D.Graphics.CullMode.None,
                colorBlends: [Virtual3D.Graphics.BlendState.Additive],
                depthCompare: Virtual3D.Graphics.CompareOp.LessOrEqual,
                hasDepthAttachment: true);
        }

        private void EnsureWaterPlanarResources()
        {
            if (_graphicsCbRecording)
                return;
            if (!_waterSurfacesActive)
                return;

            // Match main-camera resolution so screen UVs sample cleanly (half-res caused soft holes).
            int w = Math.Max(1, _rt.RenderWidth);
            int h = Math.Max(1, _rt.RenderHeight);
            if (_waterReflectColorView.Handle != 0
                && _waterRefractColorView.Handle != 0
                && w == _waterPlanarW
                && h == _waterPlanarH)
                return;

            WaitForOverlayGpuSafe();
            DestroyWaterPlanarResources();

            (_waterReflectColor, _waterReflectColorMem, _) = _rt.CreatePublicInternalImage(
                (uint)w, (uint)h, Format.R16G16B16A16Sfloat,
                ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit);
            _waterReflectColorView = _rt.CreatePublicView(_waterReflectColor, Format.R16G16B16A16Sfloat);

            (_waterRefractColor, _waterRefractColorMem, _) = _rt.CreatePublicInternalImage(
                (uint)w, (uint)h, Format.R16G16B16A16Sfloat,
                ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit);
            _waterRefractColorView = _rt.CreatePublicView(_waterRefractColor, Format.R16G16B16A16Sfloat);

            CreateWaterPlanarDepth(w, h, out _waterReflectDepth, out _waterReflectDepthMem, out _waterReflectDepthView);
            CreateWaterPlanarDepth(w, h, out _waterRefractDepth, out _waterRefractDepthMem, out _waterRefractDepthView);

            _waterReflectColorLayout = ImageLayout.Undefined;
            _waterRefractColorLayout = ImageLayout.Undefined;
            _waterReflectDepthLayout = ImageLayout.Undefined;
            _waterRefractDepthLayout = ImageLayout.Undefined;
            _waterPlanarW = w;
            _waterPlanarH = h;
            _waterPlanarFramesValid = false;
        }

        private void DestroyWaterPlanarResources()
        {
            void Kill(ref Image img, ref DeviceMemory mem, ref ImageView view)
            {
                if (view.Handle != 0 || img.Handle != 0)
                    _rt.DestroyPublicImage(img, mem, view);
                view = default;
                img = default;
                mem = default;
            }

            Kill(ref _waterReflectColor, ref _waterReflectColorMem, ref _waterReflectColorView);
            Kill(ref _waterRefractColor, ref _waterRefractColorMem, ref _waterRefractColorView);
            Kill(ref _waterReflectDepth, ref _waterReflectDepthMem, ref _waterReflectDepthView);
            Kill(ref _waterRefractDepth, ref _waterRefractDepthMem, ref _waterRefractDepthView);
            _waterPlanarW = 0;
            _waterPlanarH = 0;
            _waterPlanarFramesValid = false;
        }

        private void CreateWaterPlanarDepth(int w, int h, out Image image, out DeviceMemory memory, out ImageView view)
        {
            var imgInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = Format.D32Sfloat,
                Extent = new Extent3D((uint)w, (uint)h, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit,
                SharingMode = SharingMode.Exclusive,
                InitialLayout = ImageLayout.Undefined
            };
            _vk.CreateImage(_device, &imgInfo, null, out image);
            _vk.GetImageMemoryRequirements(_device, image, out MemoryRequirements req);
            var alloc = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = req.Size,
                MemoryTypeIndex = _rt.Context.FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            _vk.AllocateMemory(_device, &alloc, null, out memory);
            _vk.BindImageMemory(_device, image, memory, 0);
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = ImageViewType.Type2D,
                Format = Format.D32Sfloat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1)
            };
            _vk.CreateImageView(_device, &viewInfo, null, out view);
        }

        private void DestroyWaterPipeline()
        {
            DestroyWaterPlanarResources();
            _halWaterPlanarAmbient = null!;
            _halWaterPlanarLight = null!;
            if (_waterPipeline.Handle != 0)
            {
                _vk.DestroyPipeline(_device, _waterPipeline, null);
                _waterPipeline = default;
            }
            if (_waterLayout.Handle != 0)
            {
                _vk.DestroyPipelineLayout(_device, _waterLayout, null);
                _waterLayout = default;
            }
            if (_waterSetLayout.Handle != 0)
            {
                _vk.DestroyDescriptorSetLayout(_device, _waterSetLayout, null);
                _waterSetLayout = default;
            }
            if (_waterPool.Handle != 0)
            {
                _vk.DestroyDescriptorPool(_device, _waterPool, null);
                _waterPool = default;
            }
            _waterSets[0] = default;
            _waterSets[1] = default;
            _waterReady = false;
        }

        private void RefreshWaterSurfacesActive()
        {
            _waterSurfacesActive = false;
            _waterScratch.Clear();
            var graph = CurrentScene.Graph;
            if (graph == null)
                return;

            if (graph.WaterList.Count > 0)
            {
                for (int i = 0; i < graph.WaterList.Count; i++)
                {
                    var w = graph.WaterList[i];
                    if (w != null && w.IsEnabled && w.Mesh != null && w.Owner != null
                        && GraphNode.IsEffectivelyVisible(w.Owner))
                    {
                        if (w.Material?.NormalMap == null)
                            w.ApplyNormalMap();
                        // Prewarm GPU mesh on the collecting thread so the water draw
                        // does not skip a frame on deferred import (IndexCount == 0).
                        _rt.GetOrImportMesh(w.Mesh);
                        _waterScratch.Add(w);
                        _waterSurfacesActive = true;
                    }
                }
                return;
            }

            foreach (var root in graph.Roots)
                CollectWaterRecursive(root, _waterScratch);
            for (int i = 0; i < _waterScratch.Count; i++)
            {
                var w = _waterScratch[i];
                if (w.Material?.NormalMap == null)
                    w.ApplyNormalMap();
                if (w.Mesh != null)
                    _rt.GetOrImportMesh(w.Mesh);
            }
            _waterSurfacesActive = _waterScratch.Count > 0;
        }

        private static void CollectWaterRecursive(GraphNode? node, List<WaterComponent> dst)
        {
            if (node == null || !GraphNode.IsEffectivelyVisible(node))
                return;
            foreach (var c in node.Components)
            {
                if (c is WaterComponent w && w.IsEnabled && w.Mesh != null)
                    dst.Add(w);
            }
            foreach (var child in node.Children)
            {
                if (child is GraphNode gn)
                    CollectWaterRecursive(gn, dst);
            }
        }

        private static Matrix4 CreateWaterMirroredView(Matrix4 view, float waterY)
        {
            // Put the camera under the water plane looking the mirrored direction.
            // Reflecting the *world* (view * ScaleY) shows the TOP of the deck to the
            // camera; a mirrored eye looking up sees the underside facing the water.
            Matrix4 inv = view.Inverted();
            Vector3 eye = inv.ExtractTranslation();
            Vector3 forward = -inv.Row2.Xyz;
            if (forward.LengthSquared > 1e-8f)
                forward = Vector3.Normalize(forward);
            else
                forward = -Vector3.UnitZ;

            Vector3 mirEye = new Vector3(eye.X, 2f * waterY - eye.Y, eye.Z);
            Vector3 mirForward = new Vector3(forward.X, -forward.Y, forward.Z);
            if (mirForward.LengthSquared < 1e-8f)
                mirForward = Vector3.UnitY;
            else
                mirForward = Vector3.Normalize(mirForward);

            // Orthonormalize against world up so LookAt does not roll 180°.
            Vector3 mirRight = Vector3.Cross(mirForward, Vector3.UnitY);
            if (mirRight.LengthSquared < 1e-6f)
            {
                Vector3 right = inv.Row0.Xyz;
                mirRight = right.LengthSquared > 1e-8f ? Vector3.Normalize(right) : Vector3.UnitX;
            }
            else
                mirRight = Vector3.Normalize(mirRight);
            Vector3 mirUp = Vector3.Normalize(Vector3.Cross(mirRight, mirForward));

            return Matrix4.LookAt(mirEye, mirEye + mirForward, mirUp);
        }

        /// <summary>
        /// Planar reflect/refract frames via the main vis → resolve → clustered lighting path
        /// so mirror lighting matches the lit scene (same BRDF/shadows/IBL).
        /// Must run after shadows and before the main visibility pass (overwrites G-buffer).
        /// </summary>
        private void RecordWaterPlanarFrames(
            CommandBuffer cmd,
            ECSRegistry registry,
            System.Collections.Generic.IReadOnlyList<int> visibleEntities,
            Matrix4 view,
            Matrix4 proj,
            Matrix4 vulkanProj,
            Matrix4 vulkanProjBase,
            float near,
            float far)
        {
            _waterPlanarFramesValid = false;
            if (!_waterSurfacesActive || _waterScratch.Count == 0)
                return;
            if (_waterReflectColorView.Handle == 0 || _waterRefractColorView.Handle == 0)
                return;
            if (visibleEntities == null || visibleEntities.Count == 0)
                return;

            float waterY = _waterScratch[0].Owner?.WorldPosition.Y ?? 0f;
            _waterReflectView = CreateWaterMirroredView(view, waterY);

            // Stable UVs — no TAA jitter on planar cameras.
            Matrix4 planarVulkanProj = vulkanProjBase;

            try
            {
                RecordOneWaterPlanarDeferredPass(
                    cmd, registry, visibleEntities,
                    _waterReflectColor, ref _waterReflectColorLayout, _waterReflectColorView,
                    _waterReflectView, proj, planarVulkanProj, waterY, reflect: true, near, far);

                RecordOneWaterPlanarDeferredPass(
                    cmd, registry, visibleEntities,
                    _waterRefractColor, ref _waterRefractColorLayout, _waterRefractColorView,
                    view, proj, planarVulkanProj, waterY, reflect: false, near, far);

                // Planar passes overwrote light clusters — rebuild for the main camera.
                var invView = view.Inverted();
                var invProj = vulkanProj.Inverted();
                RenderClusteredLightingECSCompute(
                    cmd, _frameIndex, view, proj, vulkanProj, invProj, invView, invView.ExtractTranslation());

                _waterPlanarFramesValid = true;
            }
            finally
            {
                _waterPlanarPassActive = false;
                _waterPlanarClipPlane = default;
                _overrideLitColorView = default;
                Renderer.IsReflectionPass = false;
                Renderer.GlobalClipPlane = new Vector4(0, 0, 0, 1);
            }
        }

        private void RecordOneWaterPlanarDeferredPass(
            CommandBuffer cmd,
            ECSRegistry registry,
            System.Collections.Generic.IReadOnlyList<int> visibleEntities,
            Image colorImg, ref ImageLayout colorLayout, ImageView colorView,
            Matrix4 passView, Matrix4 proj, Matrix4 passVulkanProj,
            float waterY, bool reflect,
            float near, float far)
        {
            _waterPlanarPassActive = true;
            _waterPlanarClipPlane = reflect
                ? new Vector4(0f, 1f, 0f, -waterY)
                : new Vector4(0f, -1f, 0f, waterY);
            Renderer.IsReflectionPass = reflect;
            Renderer.GlobalClipPlane = _waterPlanarClipPlane;

            var passInvView = passView.Inverted();
            Vector3 camPos = passInvView.ExtractTranslation();
            var passInvProj = passVulkanProj.Inverted();
            var cullVulkanProj = passView * passVulkanProj;

            TransitionTrackedLayout(cmd, colorImg, Format.R16G16B16A16Sfloat, ref colorLayout,
                ImageLayout.General, ImageAspectFlags.ColorBit);
            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);

            RenderVisBufferECS(cmd, registry, visibleEntities, passView, proj, passVulkanProj, cullVulkanProj);
            RenderResolveECS(cmd, registry, visibleEntities, passView, proj, passVulkanProj);
            ClearGtaoNeutral(cmd);
            UpdateClusteredGDescriptors(_frameIndex);

            RenderClusteredLightingECSCompute(
                cmd, _frameIndex, passView, proj, passVulkanProj, passInvProj, passInvView, camPos);

            _overrideLitColorView = colorView;
            RenderClusteredLightingECSShading(
                cmd, passView, proj, passVulkanProj, passInvProj, passInvView, camPos);
            _overrideLitColorView = default;

            TransitionTrackedLayout(cmd, colorImg, Format.R16G16B16A16Sfloat, ref colorLayout,
                ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.ColorBit);
        }

        private void UpdateWaterDescriptors(int frameIdx)
        {
            if (!_waterReady || (uint)frameIdx >= 2u)
                return;

            // Binding 0: deferred-lit planar refraction (below-plane). Fall back to HDR grab.
            ImageView refractView = (_waterPlanarFramesValid && _waterRefractColorView.Handle != 0)
                ? _waterRefractColorView
                : (_refractionGrabView.Handle != 0 ? _refractionGrabView : _rt.Dummy2DView);
            ImageView reflectView = (_waterPlanarFramesValid && _waterReflectColorView.Handle != 0)
                ? _waterReflectColorView
                : _rt.Dummy2DView;
            ImageView depthView = _refractionDepthGrabView.Handle != 0
                ? _refractionDepthGrabView
                : _rt.Dummy2DView;

            ImageView normalView = _rt.Dummy2DView;
            for (int i = 0; i < _waterScratch.Count; i++)
            {
                var waterMat = _waterScratch[i].Material;
                var tex2d = waterMat?.NormalMap;
                if (tex2d != null)
                    _rt.GetOrImportTexture(tex2d);
                var tex = tex2d?.VulkanTexture;
                if (tex != null && tex.ImageView.Handle != 0)
                {
                    normalView = tex.ImageView;
                    break;
                }
            }

            var envFallback = SampledCubeView(
                Renderer.EnvironmentMap?.VulkanTexture?.ImageView ?? default,
                _rt.DummyCubeView);
            var prefView = SampledCubeView(
                Renderer.PrefilterMap?.VulkanTexture?.ImageView ?? default,
                envFallback);
            var brdfView = Sampled2DView(
                Renderer.BrdfLUT?.VulkanTexture?.ImageView ?? default,
                _rt.Dummy2DView);
            var brdfSampler = _rt.BloomSampler.Handle != 0 ? _rt.BloomSampler : _rt.Sampler;

            var infos = stackalloc DescriptorImageInfo[6];
            infos[0] = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = refractView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            infos[1] = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = reflectView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            infos[2] = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = normalView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            infos[3] = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = prefView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            infos[4] = new DescriptorImageInfo { Sampler = brdfSampler, ImageView = brdfView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            infos[5] = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = depthView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };

            var writes = stackalloc WriteDescriptorSet[6];
            for (uint i = 0; i < 6; i++)
            {
                writes[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = _waterSets[frameIdx],
                    DstBinding = i,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    PImageInfo = &infos[i]
                };
            }
            _vk.UpdateDescriptorSets(_device, 6, writes, 0, null);
        }

        private void RenderWaterSurfaces(CommandBuffer cmd, ECSRegistry registry, Matrix4 view, Matrix4 vulkanProj)
        {
            if (!_waterReady || !_waterSurfacesActive || _waterScratch.Count == 0)
                return;
            if (_waterPipeline.Handle == 0)
                return;

            try
            {
                if (_refractionGrabView.Handle != 0)
                {
                    CopyHdrToRefractionGrab(cmd);
                    if (_refractionGrabLayout != ImageLayout.ShaderReadOnlyOptimal)
                    {
                        _rt.TransitionPublicImageLayout(
                            cmd, _refractionGrabImage, Format.R16G16B16A16Sfloat,
                            _refractionGrabLayout, ImageLayout.ShaderReadOnlyOptimal);
                        _refractionGrabLayout = ImageLayout.ShaderReadOnlyOptimal;
                    }
                    if (_refractionDepthGrabView.Handle != 0
                        && _refractionDepthGrabLayout != ImageLayout.ShaderReadOnlyOptimal)
                    {
                        _rt.TransitionPublicImageLayout(
                            cmd, _refractionDepthGrabImage, Format.R32Sfloat,
                            _refractionDepthGrabLayout, ImageLayout.ShaderReadOnlyOptimal);
                        _refractionDepthGrabLayout = ImageLayout.ShaderReadOnlyOptimal;
                    }
                }

                float waterY = _waterScratch[0].Owner?.WorldPosition.Y ?? 0f;
                _waterReflectView = CreateWaterMirroredView(view, waterY);
                UpdateWaterDescriptors(_frameIndex);

                TransitionTrackedLayout(
                    cmd,
                    _rt.MainDepthImage,
                    Format.D32Sfloat,
                    ref _mainDepthLayout,
                    ImageLayout.DepthStencilAttachmentOptimal,
                    ImageAspectFlags.DepthBit);

                var colorAttachment = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = _rt.RenderColorView,
                    ImageLayout = ImageLayout.General,
                    LoadOp = AttachmentLoadOp.Load,
                    StoreOp = AttachmentStoreOp.Store
                };
                var depthAttachment = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = HalImageView(GBuffer.DepthView),
                    ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                    LoadOp = AttachmentLoadOp.Load,
                    StoreOp = AttachmentStoreOp.Store
                };
                var renderingInfo = new RenderingInfo
                {
                    SType = StructureType.RenderingInfo,
                    RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                    LayerCount = 1,
                    ColorAttachmentCount = 1,
                    PColorAttachments = &colorAttachment,
                    PDepthAttachment = &depthAttachment
                };

                BeginHalRendering(cmd, &renderingInfo);
                var viewport = new Viewport(0, _rt.RenderHeight, _rt.RenderWidth, -_rt.RenderHeight, 0, 1);
                SetViewport(cmd, in viewport);
                var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
                SetScissor(cmd, in scissor);

                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _waterPipeline);
                // Dynamic depth/cull after bind — binding resets EDS state on some drivers.
                SetGraphicsDepthCullState(cmd, true, true, CullModeFlags.None);
                var ds = _waterSets[_frameIndex];
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _waterLayout, 0, 1, &ds, 0, null);

                Vector3 camPos = view.Inverted().ExtractTranslation();
                float time = (float)(DateTime.UtcNow.TimeOfDay.TotalSeconds % 1000.0);
                bool hasEnv = Renderer.PrefilterMap?.VulkanTexture != null
                    || Renderer.EnvironmentMap?.VulkanTexture != null;
                // Same OpenTK compose order as VisPush / selection depth (view * proj).
                Matrix4 viewProj = view * vulkanProj;
                Matrix4 reflectViewProj = _waterReflectView * vulkanProj;

                for (int i = 0; i < _waterScratch.Count; i++)
                {
                    var water = _waterScratch[i];
                    if (water.Mesh == null || water.Owner == null)
                        continue;
                    var mat = water.Material;
                    if (mat?.NormalMap != null)
                        _rt.GetOrImportTexture(mat.NormalMap);

                    Vector4 albedo = mat?.AlbedoColor ?? new Vector4(0.05f, 0.15f, 0.25f, 1f);
                    float uvScale = mat != null
                        ? Math.Max(mat.WorldUvScale1.X, 0.02f)
                        : 0.12f;
                    albedo.W = uvScale;

                    var push = new WaterPushConstants
                    {
                        Model = water.Owner.WorldMatrix,
                        ViewProj = viewProj,
                        ReflectViewProj = reflectViewProj,
                        CamPosTime = new Vector4(camPos, mat?.Time ?? time),
                        Albedo = albedo,
                        Params = new Vector4(
                            mat?.Metallic ?? 0.05f,
                            mat?.Roughness ?? 0.12f,
                            Math.Max(mat?.RefractionStrength ?? 0.12f, 0.04f),
                            Math.Max(mat?.DepthFade ?? 0.55f, 0.2f)),
                        AbsorptionEnv = new Vector4(
                            mat?.AbsorptionColor.X ?? 0.03f,
                            mat?.AbsorptionColor.Y ?? 0.12f,
                            mat?.AbsorptionColor.Z ?? 0.20f,
                            hasEnv ? 1f : 0f)
                    };
                    _vk.CmdPushConstants(
                        cmd, _waterLayout,
                        ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
                        0, (uint)sizeof(WaterPushConstants), &push);

                    var meshResource = _rt.GetOrImportMesh(water.Mesh);
                    if (meshResource.IndexCount == 0)
                        continue;

                    Hal(cmd).BindVertexBuffer(0, HalBuffer(meshResource.VertexBuffer, Virtual3D.Graphics.GPUBufferUsage.Vertex), 0);
                    Hal(cmd).BindIndexBuffer(HalBuffer(meshResource.IndexBuffer, Virtual3D.Graphics.GPUBufferUsage.Index), 0, Virtual3D.Graphics.IndexType.UInt32);
                    Hal(cmd).DrawIndexed(meshResource.IndexCount, 1, 0, 0, 0);
                }

                Hal(cmd).EndRendering();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VulkanRaster] Water surfaces skipped: {ex.Message}");
            }
        }
    }
}
