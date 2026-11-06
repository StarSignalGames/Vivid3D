using System;
using Silk.NET.Vulkan;
using Silk.NET.Core.Native;

namespace Virtual3D.Vulkan
{
    public unsafe class VulkanPipeline : IDisposable
    {
        private Draw.VulkanRTContext _ctx;
        private Pipeline _pipeline;
        private PipelineLayout _layout;

        public Pipeline Handle => _pipeline;
        public PipelineLayout Layout => _layout;

        /// <summary>True when the pipeline samples from the shared bindless texture array.</summary>
        public bool Bindless { get; set; }

        public VulkanPipeline(Draw.VulkanRTContext ctx, 
            byte[] vertCode, byte[] fragCode, 
            DescriptorSetLayout[] descriptorLayouts, 
            Format colorFormat,
            bool enableBlending = true,
            BlendFactor srcBlend = BlendFactor.SrcAlpha,
            BlendFactor dstBlend = BlendFactor.OneMinusSrcAlpha,
            BlendOp blendOp = BlendOp.Add,
            PushConstantRange[]? pushConstants = null,
            SampleCountFlags rasterizationSamples = SampleCountFlags.Count1Bit,
            bool wideVertex2D = false)
        {
            _ctx = ctx;

            var vertModule = CreateShaderModule(vertCode);
            var fragModule = CreateShaderModule(fragCode);

            var vertStageInfo = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.VertexBit,
                Module = vertModule,
                PName = (byte*)SilkMarshal.StringToPtr("main")
            };

            var fragStageInfo = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.FragmentBit,
                Module = fragModule,
                PName = (byte*)SilkMarshal.StringToPtr("main")
            };

            var shaderStages = stackalloc[] { vertStageInfo, fragStageInfo };

            // Vertex Input: x, y, z, w, u, v, r, g, b, a (10 floats)
            var bindingDescription = new VertexInputBindingDescription
            {
                Binding = 0,
                Stride = wideVertex2D ? 76u : 40u,
                InputRate = VertexInputRate.Vertex
            };

            var attributeDescriptions = stackalloc VertexInputAttributeDescription[8];
            // Position
            attributeDescriptions[0] = new VertexInputAttributeDescription
            {
                Binding = 0,
                Location = 0,
                Format = Format.R32G32B32A32Sfloat,
                Offset = 0
            };
            // TexCoord
            attributeDescriptions[1] = new VertexInputAttributeDescription
            {
                Binding = 0,
                Location = 1,
                Format = Format.R32G32Sfloat,
                Offset = 4 * sizeof(float)
            };
            // Color
            attributeDescriptions[2] = new VertexInputAttributeDescription
            {
                Binding = 0,
                Location = 2,
                Format = Format.R32G32B32A32Sfloat,
                Offset = 6 * sizeof(float)
            };
            // Texture slot in the bindless array (read only by bindless shaders; 44-byte vertices).
            if (wideVertex2D)
            {
                attributeDescriptions[3] = new VertexInputAttributeDescription
                {
                    Binding = 0,
                    Location = 3,
                    Format = Format.R32Uint,
                    Offset = 10 * sizeof(float)
                };
                // Rounded-fill shape: size (vec2) and corner radius (float).
                attributeDescriptions[4] = new VertexInputAttributeDescription
                {
                    Binding = 0,
                    Location = 4,
                    Format = Format.R32G32Sfloat,
                    Offset = 44
                };
                attributeDescriptions[5] = new VertexInputAttributeDescription
                {
                    Binding = 0,
                    Location = 5,
                    Format = Format.R32Sfloat,
                    Offset = 52
                };
                attributeDescriptions[6] = new VertexInputAttributeDescription
                {
                    Binding = 0,
                    Location = 6,
                    Format = Format.R32G32B32A32Sfloat,
                    Offset = 56
                };
                attributeDescriptions[7] = new VertexInputAttributeDescription
                {
                    Binding = 0,
                    Location = 7,
                    Format = Format.R32Sfloat,
                    Offset = 72
                };
            }

            var vertexInputInfo = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = 1,
                PVertexBindingDescriptions = &bindingDescription,
                VertexAttributeDescriptionCount = wideVertex2D ? 8u : 3u,
                PVertexAttributeDescriptions = attributeDescriptions
            };

            var inputAssembly = new PipelineInputAssemblyStateCreateInfo
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = PrimitiveTopology.TriangleList,
                PrimitiveRestartEnable = false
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
                DepthClampEnable = false,
                RasterizerDiscardEnable = false,
                PolygonMode = PolygonMode.Fill,
                LineWidth = 1.0f,
                CullMode = CullModeFlags.None,
                FrontFace = FrontFace.Clockwise,
                DepthBiasEnable = false
            };

            var multisampling = new PipelineMultisampleStateCreateInfo
            {
                SType = StructureType.PipelineMultisampleStateCreateInfo,
                SampleShadingEnable = false,
                RasterizationSamples = rasterizationSamples == 0
                    ? SampleCountFlags.Count1Bit
                    : rasterizationSamples
            };

            var colorBlendAttachment = new PipelineColorBlendAttachmentState
            {
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
                BlendEnable = enableBlending,
                SrcColorBlendFactor = srcBlend,
                DstColorBlendFactor = dstBlend,
                ColorBlendOp = blendOp,
                SrcAlphaBlendFactor = srcBlend,
                DstAlphaBlendFactor = dstBlend,
                AlphaBlendOp = blendOp
            };

            var colorBlending = new PipelineColorBlendStateCreateInfo
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                LogicOpEnable = false,
                AttachmentCount = 1,
                PAttachments = &colorBlendAttachment
            };

            var dynamicStates = stackalloc[] { DynamicState.Viewport, DynamicState.Scissor };
            var dynamicState = new PipelineDynamicStateCreateInfo
            {
                SType = StructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount = 2,
                PDynamicStates = dynamicStates
            };

            // Default push constants if none provided
            if (pushConstants == null)
            {
                pushConstants = new PushConstantRange[]
                {
                    new PushConstantRange
                    {
                        StageFlags = ShaderStageFlags.VertexBit,
                        Offset = 0,
                        Size = 64
                    }
                };
            }

            fixed (DescriptorSetLayout* pLayouts = descriptorLayouts)
            fixed (PushConstantRange* pPush = pushConstants)
            {
                var pipelineLayoutInfo = new PipelineLayoutCreateInfo
                {
                    SType = StructureType.PipelineLayoutCreateInfo,
                    SetLayoutCount = descriptorLayouts != null ? (uint)descriptorLayouts.Length : 0,
                    PSetLayouts = pLayouts,
                    PushConstantRangeCount = (uint)pushConstants.Length,
                    PPushConstantRanges = pPush
                };

                if (_ctx.Vk.CreatePipelineLayout(_ctx.Device, &pipelineLayoutInfo, null, out _layout) != Result.Success)
                    throw new Exception("Failed to create pipeline layout.");
            }

            var renderingCreateInfo = new PipelineRenderingCreateInfo
            {
                SType = StructureType.PipelineRenderingCreateInfo,
                ColorAttachmentCount = 1,
                PColorAttachmentFormats = &colorFormat
            };

            var pipelineInfo = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                PNext = &renderingCreateInfo, // Dynamic rendering support
                StageCount = 2,
                PStages = shaderStages,
                PVertexInputState = &vertexInputInfo,
                PInputAssemblyState = &inputAssembly,
                PViewportState = &viewportState,
                PRasterizationState = &rasterizer,
                PMultisampleState = &multisampling,
                PColorBlendState = &colorBlending,
                PDynamicState = &dynamicState,
                Layout = _layout,
                RenderPass = default, // null since dynamic rendering
                Subpass = 0,
                BasePipelineHandle = default
            };

            if (_ctx.Vk.CreateGraphicsPipelines(_ctx.Device, default, 1, &pipelineInfo, null, out _pipeline) != Result.Success)
            {
                throw new Exception("Failed to create graphics pipeline.");
            }

            _ctx.Vk.DestroyShaderModule(_ctx.Device, vertModule, null);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, fragModule, null);
            SilkMarshal.Free((IntPtr)vertStageInfo.PName);
            SilkMarshal.Free((IntPtr)fragStageInfo.PName);
        }

        private ShaderModule CreateShaderModule(byte[] code)
        {
            fixed (byte* pCode = code)
            {
                var createInfo = new ShaderModuleCreateInfo
                {
                    SType = StructureType.ShaderModuleCreateInfo,
                    CodeSize = (nuint)code.Length,
                    PCode = (uint*)pCode
                };
                _ctx.Vk.CreateShaderModule(_ctx.Device, &createInfo, null, out var module);
                return module;
            }
        }

        public void Dispose()
        {
            if (_pipeline.Handle != 0)
            {
                _ctx.Vk.DestroyPipeline(_ctx.Device, _pipeline, null);
                _pipeline = default;
            }
            if (_layout.Handle != 0)
            {
                _ctx.Vk.DestroyPipelineLayout(_ctx.Device, _layout, null);
                _layout = default;
            }
        }
    }
}
