using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Virtual3D.ECS;
using Virtual3D.Graphics.Vulkan;
using Virtual3D.Vulkan;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        private const int TerrainMaxLayers = 6;

        private Pipeline _terrainPipeline;
        private PipelineLayout _terrainPipelineLayout;
        private Virtual3D.Graphics.PipelineState _halTerrainPipeline = null!;
        private DescriptorSetLayout _terrainDescriptorLayout;
        private DescriptorSet[] _terrainDescriptorSets = new DescriptorSet[2];
        private Virtual3D.Graphics.GPUBuffer?[] _terrainLayerUniformBuffers = new Virtual3D.Graphics.GPUBuffer?[2];
        private Virtual3D.Graphics.GPUBuffer?[] _terrainFrameUniformBuffers = new Virtual3D.Graphics.GPUBuffer?[2];

        [StructLayout(LayoutKind.Sequential)]
        private struct TerrainDrawPushConstants
        {
            public Matrix4 Model;
            public Matrix4 NormalMatrix;
            public Matrix4 PrevModel;
            public Matrix4 ViewProj;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TerrainFrameUniforms
        {
            public Matrix4 View;
            public Matrix4 PrevViewProj;
            /// <summary>xy = projection jitter in NDC; zw = resolve pass width/height for velocity UV.</summary>
            public Vector4 Jitter;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TerrainLayerUniforms
        {
            public Vector4 TileScales0;
            public Vector4 TileScales1;
            public Vector4 ActiveMask;
            public Vector4 Surface; // roughness, ao, pad, pad
        }

        private void InitTerrainPipeline()
        {
            var bindings = stackalloc DescriptorSetLayoutBinding[6];
            bindings[0] = new DescriptorSetLayoutBinding
            {
                Binding = 0,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = TerrainMaxLayers,
                StageFlags = ShaderStageFlags.FragmentBit
            };
            bindings[1] = new DescriptorSetLayoutBinding
            {
                Binding = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = TerrainMaxLayers,
                StageFlags = ShaderStageFlags.FragmentBit
            };
            bindings[2] = new DescriptorSetLayoutBinding
            {
                Binding = 2,
                DescriptorType = DescriptorType.UniformBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit
            };
            bindings[3] = new DescriptorSetLayoutBinding
            {
                Binding = 3,
                DescriptorType = DescriptorType.UniformBuffer,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.VertexBit
            };
            bindings[4] = new DescriptorSetLayoutBinding
            {
                Binding = 4,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = TerrainMaxLayers,
                StageFlags = ShaderStageFlags.FragmentBit
            };
            bindings[5] = new DescriptorSetLayoutBinding
            {
                Binding = 5,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = TerrainMaxLayers,
                StageFlags = ShaderStageFlags.FragmentBit
            };

            var layoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 6,
                PBindings = bindings
            };
            _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _terrainDescriptorLayout);

            if (sizeof(TerrainDrawPushConstants) > 256)
                throw new InvalidOperationException($"TerrainDrawPushConstants is {sizeof(TerrainDrawPushConstants)} bytes; Vulkan maxPushConstantsSize is 256.");

            var pushRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.VertexBit,
                Offset = 0,
                Size = (uint)sizeof(TerrainDrawPushConstants)
            };
            var setLayout = _terrainDescriptorLayout;
            var pipelineLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &setLayout,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange
            };
            _vk.CreatePipelineLayout(_device, &pipelineLayoutInfo, null, out _terrainPipelineLayout);

            for (int i = 0; i < 2; i++)
            {
                _terrainLayerUniformBuffers[i] = CreateBuffer(
                    (uint)sizeof(TerrainLayerUniforms),
                    BufferUsageFlags.UniformBufferBit,
                    MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
                _terrainFrameUniformBuffers[i] = CreateBuffer(
                    (uint)sizeof(TerrainFrameUniforms),
                    BufferUsageFlags.UniformBufferBit,
                    MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

                var allocInfo = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 1,
                    PSetLayouts = &setLayout
                };
                fixed (DescriptorSet* pSet = &_terrainDescriptorSets[i])
                    _vk.AllocateDescriptorSets(_device, &allocInfo, pSet);
            }

            var vertCode = VulkanShaderCompiler.LoadShaderBytes("terrain.vert.spv");
            var fragCode = VulkanShaderCompiler.LoadShaderBytes("terrain.frag.spv");
            var vertModule = CreateShaderModule(vertCode);
            var fragModule = CreateShaderModule(fragCode);

            var entryPoint = SilkMarshal.StringToPtr("main");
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

            var bindingDesc = new VertexInputBindingDescription
            {
                Binding = 0,
                Stride = (uint)sizeof(RTVertex),
                InputRate = VertexInputRate.Vertex
            };

            var attributeDescs = stackalloc VertexInputAttributeDescription[4];
            attributeDescs[0] = new VertexInputAttributeDescription { Binding = 0, Location = 0, Format = Format.R32G32B32Sfloat, Offset = 0 };
            attributeDescs[1] = new VertexInputAttributeDescription { Binding = 0, Location = 1, Format = Format.R32Uint, Offset = 12 };
            attributeDescs[2] = new VertexInputAttributeDescription { Binding = 0, Location = 2, Format = Format.R32G32Sfloat, Offset = 16 };
            attributeDescs[3] = new VertexInputAttributeDescription { Binding = 0, Location = 3, Format = Format.R32Uint, Offset = 24 };

            var vertexInputInfo = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = 1,
                PVertexBindingDescriptions = &bindingDesc,
                VertexAttributeDescriptionCount = 4,
                PVertexAttributeDescriptions = attributeDescs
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
                CullMode = CullModeFlags.BackBit,
                FrontFace = FrontFace.CounterClockwise,
                LineWidth = 1.0f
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
                DepthWriteEnable = true,
                DepthCompareOp = CompareOp.LessOrEqual
            };

            var colorBlendAttachments = stackalloc PipelineColorBlendAttachmentState[5];
            for (int i = 0; i < 5; i++)
            {
                colorBlendAttachments[i] = new PipelineColorBlendAttachmentState
                {
                    ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
                    BlendEnable = false
                };
            }

            var colorBlending = new PipelineColorBlendStateCreateInfo
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = 5,
                PAttachments = colorBlendAttachments
            };

            var dynamicStates = stackalloc DynamicState[5];
            uint dynamicStateCount = BuildGraphicsDynamicStateCount(dynamicStates);
            var dynamicStateInfo = new PipelineDynamicStateCreateInfo
            {
                SType = StructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount = dynamicStateCount,
                PDynamicStates = dynamicStates
            };

            var colorFormats = stackalloc Format[5];
            colorFormats[0] = Format.R16G16B16A16Sfloat;
            colorFormats[1] = Format.R16G16B16A16Sfloat;
            colorFormats[2] = Format.R16G16B16A16Sfloat;
            colorFormats[3] = Format.R16G16B16A16Sfloat;
            colorFormats[4] = Format.R32Sfloat;

            var pipelineInfo = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                StageCount = 2,
                PStages = shaderStages,
                PVertexInputState = &vertexInputInfo,
                PInputAssemblyState = &inputAssembly,
                PViewportState = &viewportState,
                PRasterizationState = &rasterizer,
                PMultisampleState = &multisampling,
                PDepthStencilState = &depthStencil,
                PColorBlendState = &colorBlending,
                PDynamicState = &dynamicStateInfo,
                Layout = _terrainPipelineLayout
            };

            var pipelineRenderingInfo = new PipelineRenderingCreateInfo
            {
                SType = StructureType.PipelineRenderingCreateInfo,
                ColorAttachmentCount = 5,
                PColorAttachmentFormats = colorFormats,
                DepthAttachmentFormat = Format.D32Sfloat
            };
            pipelineInfo.PNext = &pipelineRenderingInfo;

            _halTerrainPipeline = CreateGraphicsPipeline(vertCode, fragCode, new[] { _terrainDescriptorLayout }, 5, true, true,
                new[] { new Virtual3D.Graphics.PushConstantRangeDesc { Stages = Virtual3D.Graphics.ShaderStage.Vertex | Virtual3D.Graphics.ShaderStage.Fragment, Offset = 0, Size = (uint)sizeof(TerrainDrawPushConstants) } },
                vertexLayout: new Virtual3D.Graphics.VertexLayout
                {
                    Bindings = new[] { new Virtual3D.Graphics.VertexBindingDesc { Binding = 0, Stride = (uint)sizeof(RTVertex), PerInstance = false } },
                    Attributes = new[]
                    {
                        new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 0, Format = Virtual3D.Graphics.GPUFormat.R32G32B32Sfloat, Offset = 0 },
                        new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 1, Format = Virtual3D.Graphics.GPUFormat.R32Uint, Offset = 12 },
                        new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 2, Format = Virtual3D.Graphics.GPUFormat.R32G32Sfloat, Offset = 16 },
                        new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 3, Format = Virtual3D.Graphics.GPUFormat.R32Uint, Offset = 24 }
                    }
                },
                cull: Virtual3D.Graphics.CullMode.Back,
                additiveBlend: false,
                colorFormats: new[]
                {
                    Virtual3D.Graphics.GPUFormat.R16G16B16A16Sfloat, Virtual3D.Graphics.GPUFormat.R16G16B16A16Sfloat,
                    Virtual3D.Graphics.GPUFormat.R16G16B16A16Sfloat, Virtual3D.Graphics.GPUFormat.R16G16B16A16Sfloat,
                    Virtual3D.Graphics.GPUFormat.R32Sfloat
                },
                dynamicDepthCull: true);
            _terrainPipeline = ((PipelineStateVK)_halTerrainPipeline).VkPipeline;

            _vk.DestroyShaderModule(_device, vertModule, null);
            _vk.DestroyShaderModule(_device, fragModule, null);
            SilkMarshal.Free(entryPoint);
        }

        private void UpdateTerrainDescriptors(int frameIdx, TerrainData terrain)
        {
            if (_terrainDescriptorSets[frameIdx].Handle == 0)
                return;

            var sampler = GetSampler();
            const int mapCount = TerrainMaxLayers * 4;
            var imageInfos = stackalloc DescriptorImageInfo[mapCount];
            var albedoViews = stackalloc ImageView[TerrainMaxLayers];
            var layerMapViews = stackalloc ImageView[TerrainMaxLayers];
            var normalViews = stackalloc ImageView[TerrainMaxLayers];
            var specularViews = stackalloc ImageView[TerrainMaxLayers];

            for (int i = 0; i < TerrainMaxLayers; i++)
            {
                var layer = terrain.Layers[i];
                Tex2D? albedo = layer.AlbedoMap;
                Tex2D? layerMap = layer.LayerMapTexture;
                Tex2D? normal = layer.NormalMap ?? TerrainLayer.GetDefaultFlatNormal();
                Tex2D? specular = layer.SpecularMap;

                if (albedo != null)
                    _rt.GetOrImportTexture(albedo);
                if (layerMap != null)
                    _rt.GetOrImportTexture(layerMap);
                if (normal != null)
                    _rt.GetOrImportTexture(normal);
                if (specular != null)
                    _rt.GetOrImportTexture(specular);

                albedoViews[i] = albedo?.VulkanTexture != null
                    ? albedo.VulkanTexture.ImageView
                    : _rt.Dummy2DView;
                layerMapViews[i] = layerMap?.VulkanTexture != null
                    ? layerMap.VulkanTexture.ImageView
                    : _rt.Dummy2DView;
                normalViews[i] = normal?.VulkanTexture != null
                    ? normal.VulkanTexture.ImageView
                    : _rt.Dummy2DView;
                specularViews[i] = specular?.VulkanTexture != null
                    ? specular.VulkanTexture.ImageView
                    : _rt.Dummy2DView;

                imageInfos[i] = new DescriptorImageInfo
                {
                    Sampler = sampler,
                    ImageView = albedoViews[i],
                    ImageLayout = ImageLayout.ShaderReadOnlyOptimal
                };
                imageInfos[TerrainMaxLayers + i] = new DescriptorImageInfo
                {
                    Sampler = sampler,
                    ImageView = layerMapViews[i],
                    ImageLayout = ImageLayout.ShaderReadOnlyOptimal
                };
                imageInfos[TerrainMaxLayers * 2 + i] = new DescriptorImageInfo
                {
                    Sampler = sampler,
                    ImageView = normalViews[i],
                    ImageLayout = ImageLayout.ShaderReadOnlyOptimal
                };
                imageInfos[TerrainMaxLayers * 3 + i] = new DescriptorImageInfo
                {
                    Sampler = sampler,
                    ImageView = specularViews[i],
                    ImageLayout = ImageLayout.ShaderReadOnlyOptimal
                };
            }

            var layerUniforms = new TerrainLayerUniforms
            {
                TileScales0 = new Vector4(
                    terrain.Layers[0].TileScale,
                    terrain.Layers[1].TileScale,
                    terrain.Layers[2].TileScale,
                    terrain.Layers[3].TileScale),
                TileScales1 = new Vector4(
                    terrain.Layers[4].TileScale,
                    terrain.Layers[5].TileScale,
                    0f, 0f),
                ActiveMask = new Vector4(
                    terrain.Layers[0].IsActive ? 1f : 0f,
                    terrain.Layers[1].IsActive ? 1f : 0f,
                    terrain.Layers[2].IsActive ? 1f : 0f,
                    terrain.Layers[3].IsActive ? 1f : 0f),
                Surface = new Vector4(
                    0.9f,
                    1.0f,
                    terrain.Layers[4].IsActive ? 1f : 0f,
                    terrain.Layers[5].IsActive ? 1f : 0f)
            };

            _terrainLayerUniformBuffers[frameIdx]!.Write(0, &layerUniforms, (ulong)sizeof(TerrainLayerUniforms));

            var bufferInfo = new DescriptorBufferInfo
            {
                Buffer = ((GPUBufferVK)_terrainLayerUniformBuffers[frameIdx]!).Inner.Buffer,
                Offset = 0,
                Range = (ulong)sizeof(TerrainLayerUniforms)
            };
            var frameBufferInfo = new DescriptorBufferInfo
            {
                Buffer = ((GPUBufferVK)_terrainFrameUniformBuffers[frameIdx]!).Inner.Buffer,
                Offset = 0,
                Range = (ulong)sizeof(TerrainFrameUniforms)
            };

            var writes = stackalloc WriteDescriptorSet[6];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _terrainDescriptorSets[frameIdx],
                DstBinding = 0,
                DescriptorCount = TerrainMaxLayers,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = imageInfos
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _terrainDescriptorSets[frameIdx],
                DstBinding = 1,
                DescriptorCount = TerrainMaxLayers,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = imageInfos + TerrainMaxLayers
            };
            writes[2] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _terrainDescriptorSets[frameIdx],
                DstBinding = 2,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.UniformBuffer,
                PBufferInfo = &bufferInfo
            };
            writes[3] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _terrainDescriptorSets[frameIdx],
                DstBinding = 3,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.UniformBuffer,
                PBufferInfo = &frameBufferInfo
            };
            writes[4] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _terrainDescriptorSets[frameIdx],
                DstBinding = 4,
                DescriptorCount = TerrainMaxLayers,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = imageInfos + TerrainMaxLayers * 2
            };
            writes[5] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _terrainDescriptorSets[frameIdx],
                DstBinding = 5,
                DescriptorCount = TerrainMaxLayers,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = imageInfos + TerrainMaxLayers * 3
            };
            UpdateDeferredDescriptorSet(_terrainDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 6));
        }

        private void UpdateTerrainFrameUniforms(int frameIdx, Matrix4 view, int passW, int passH)
        {
            var jitter = Renderer.CurrentJitter;
            var frameUniforms = new TerrainFrameUniforms
            {
                View = view,
                PrevViewProj = _rt.PrevViewProj,
                Jitter = new Vector4(jitter.X, jitter.Y, passW, passH)
            };
            _terrainFrameUniformBuffers[frameIdx]!.Write(0, &frameUniforms, (ulong)sizeof(TerrainFrameUniforms));
        }

        private static bool TryFindTerrainEntity(ECSRegistry registry, out int entityIdx, out TerrainData terrain)
        {
            for (int i = 0; i < registry.EntityCount; i++)
            {
                if (!registry.EntityActive[i] || (registry.ComponentMask[i] & ECSRegistry.MaskRenderable) == 0)
                    continue;

                if (registry.Renderables[i].Material is MaterialTerrain mat && mat.Terrain != null)
                {
                    entityIdx = i;
                    terrain = mat.Terrain;
                    return true;
                }
            }

            entityIdx = -1;
            terrain = null!;
            return false;
        }

        private void RenderTerrainPass(CommandBuffer cmd, ECSRegistry registry, Matrix4 view, Matrix4 proj, Matrix4 vulkanProj, bool halfResResolve)
        {
            if (_terrainPipeline.Handle == 0)
                return;
            if (!TryFindTerrainEntity(registry, out int entityIdx, out TerrainData terrain))
                return;

            ref var renderable = ref registry.Renderables[entityIdx];
            if (renderable.Mesh == null)
                return;

            _rt.GetOrImportMesh(renderable.Mesh);
            if (!_rt.TryGetCachedMesh(renderable.Mesh, out var meshRes))
                return;

            if (TerrainMsaaReady)
            {
                RenderTerrainPassMsaa(cmd, registry, entityIdx, terrain, meshRes, view, proj);
                return;
            }

            UpdateTerrainDescriptors(_frameIndex, terrain);
            int passW = halfResResolve ? _rt.HalfRenderWidth : _rt.RenderWidth;
            int passH = halfResResolve ? _rt.HalfRenderHeight : _rt.RenderHeight;
            UpdateTerrainFrameUniforms(_frameIndex, view, passW, passH);

            var attachments = stackalloc RenderingAttachmentInfo[5];
            attachments[0] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = halfResResolve ? HalImageView(GBuffer.HalfResolveColorView) : HalImageView(GBuffer.ColorView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store };
            attachments[1] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = halfResResolve ? HalImageView(GBuffer.HalfAlbedoView) : HalImageView(GBuffer.AlbedoView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store };
            attachments[2] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = halfResResolve ? HalImageView(GBuffer.HalfNormalView) : HalImageView(GBuffer.NormalView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store };
            attachments[3] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = halfResResolve ? HalImageView(GBuffer.HalfVelocityView) : HalImageView(GBuffer.VelocityView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store };
            attachments[4] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = halfResResolve ? HalImageView(GBuffer.HalfLinearDepthView) : HalImageView(GBuffer.LinearDepthView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store };

            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _rt.MainDepthView,
                ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };

            // Vis pass leaves depth in ShaderReadOnlyOptimal; terrain writes depth again.
            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);

            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)passW, (uint)passH)),
                LayerCount = 1,
                ColorAttachmentCount = 5,
                PColorAttachments = attachments,
                PDepthAttachment = &depthAttachment
            };

            BeginHalRendering(cmd, &renderingInfo);
            Hal(cmd).BindPipeline(_halTerrainPipeline);

            var viewport = new Viewport(0, (float)passH, (float)passW, -(float)passH, 0, 1);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)passW, (uint)passH));
            SetViewport(cmd, in viewport);
            SetScissor(cmd, in scissor);
            SetGraphicsDepthCullState(cmd, true, true, CullModeFlags.BackBit);

            ref var transform = ref registry.Transforms[entityIdx];
            var model = transform.WorldMatrix;
            var prevModel = transform.PrevMatrix;
            var normalMatrix = model;
            normalMatrix.Invert();
            normalMatrix.Transpose();

            var zRemap = new Matrix4(
                1, 0, 0, 0,
                0, 1, 0, 0,
                0, 0, 0.5f, 0,
                0, 0, 0.5f, 1);
            var vProj = proj * zRemap;

            var push = new TerrainDrawPushConstants
            {
                Model = model,
                NormalMatrix = normalMatrix,
                PrevModel = prevModel,
                ViewProj = view * vProj
            };
            Hal(cmd).PushConstants(_halTerrainPipeline, Virtual3D.Graphics.ShaderStage.Vertex, 0, (uint)sizeof(TerrainDrawPushConstants), &push);

            var ds = _terrainDescriptorSets[_frameIndex];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halTerrainPipeline, 0, 1, &ds);

            Hal(cmd).BindVertexBuffer(0, HalBuffer(meshRes.VertexBuffer, Virtual3D.Graphics.GPUBufferUsage.Vertex), 0);
            Hal(cmd).BindIndexBuffer(HalBuffer(meshRes.IndexBuffer, Virtual3D.Graphics.GPUBufferUsage.Index), 0, Virtual3D.Graphics.IndexType.UInt32);
            Hal(cmd).DrawIndexed(meshRes.IndexCount, 1, 0, 0, 0);

            Hal(cmd).EndRendering();

            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);
        }
    }
}
