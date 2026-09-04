using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Draw.Particles
{
    public sealed unsafe partial class ParticleSystemManager
    {
        private void CreateDescriptorResources()
        {
            DestroyDescriptorResources();
            CreateDescriptorSetLayout();
            CreateDescriptorPoolAndSets();
            UpdateAllDescriptorSets();
            _descriptorResourcesCreated = true;
        }

        private void DestroyDescriptorResources()
        {
            if (_descriptorPool.Handle != 0)
            {
                _vk.DestroyDescriptorPool(_device, _descriptorPool, null);
                _descriptorPool = default;
            }

            if (_particleDescriptorSetLayout.Handle != 0)
            {
                _vk.DestroyDescriptorSetLayout(_device, _particleDescriptorSetLayout, null);
                _particleDescriptorSetLayout = default;
            }

            _computeDescriptorSets = Array.Empty<DescriptorSet>();
            _graphicsDescriptorSets = Array.Empty<DescriptorSet>();
            _scrubGraphicsDescriptorSets = Array.Empty<DescriptorSet>();
            _descriptorResourcesCreated = false;
        }

        private void CreateDescriptorSetLayout()
        {
            const int bindingCount = (int)ParticleBindings.BindingCount;
            var bindings = stackalloc DescriptorSetLayoutBinding[bindingCount];

            bindings[0] = SsboBinding(ParticleBindings.ParticleRead, ShaderStageFlags.ComputeBit | ShaderStageFlags.VertexBit);
            bindings[1] = SsboBinding(ParticleBindings.ParticleWrite, ShaderStageFlags.ComputeBit);
            bindings[2] = SsboBinding(ParticleBindings.SpawnRequests, ShaderStageFlags.ComputeBit | ShaderStageFlags.VertexBit);
            bindings[3] = SsboBinding(ParticleBindings.IndirectCommands, ShaderStageFlags.ComputeBit);
            bindings[4] = SsboBinding(ParticleBindings.CounterBlock, ShaderStageFlags.ComputeBit | ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit);
            bindings[5] = SsboBinding(ParticleBindings.AliveIndicesQuad, ShaderStageFlags.ComputeBit | ShaderStageFlags.VertexBit);
            bindings[6] = SsboBinding(ParticleBindings.AliveIndicesRibbon, ShaderStageFlags.ComputeBit | ShaderStageFlags.VertexBit);
            bindings[7] = SsboBinding(ParticleBindings.AliveIndicesLightning, ShaderStageFlags.ComputeBit | ShaderStageFlags.VertexBit);
            bindings[8] = UniformBinding(ParticleBindings.SimParams, ShaderStageFlags.ComputeBit | ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit);
            bindings[9] = SsboBinding(ParticleBindings.DeadIndices, ShaderStageFlags.ComputeBit);
            bindings[10] = SsboBinding(ParticleBindings.AliveIndicesQuadPrev, ShaderStageFlags.ComputeBit);
            bindings[11] = SsboBinding(ParticleBindings.AliveIndicesQuadRender, ShaderStageFlags.ComputeBit | ShaderStageFlags.VertexBit);
            bindings[12] = SsboBinding(ParticleBindings.RibbonHistory, ShaderStageFlags.ComputeBit | ShaderStageFlags.VertexBit);
            bindings[13] = SsboBinding(ParticleBindings.AliveIndicesForceField, ShaderStageFlags.ComputeBit | ShaderStageFlags.VertexBit);
            bindings[14] = SsboBinding(ParticleBindings.AliveIndicesAfterburner, ShaderStageFlags.ComputeBit | ShaderStageFlags.VertexBit);
            bindings[15] = new DescriptorSetLayoutBinding
            {
                Binding = ParticleBindings.SceneDepth,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit,
            };
            bindings[16] = new DescriptorSetLayoutBinding
            {
                Binding = ParticleBindings.RainHeight,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.ComputeBit,
            };

            var layoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = ParticleBindings.BindingCount,
                PBindings = bindings,
            };

            _vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _particleDescriptorSetLayout);

            var pushRange = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.ComputeBit,
                Offset = 0,
                Size = 16,
            };

            var setLayout = _particleDescriptorSetLayout;
            var computePl = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &setLayout,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange,
            };
            _vk.CreatePipelineLayout(_device, &computePl, null, out _computePipelineLayout);

            DescriptorSetLayout* gfxSetLayouts = stackalloc DescriptorSetLayout[2];
            gfxSetLayouts[0] = _particleDescriptorSetLayout;
            gfxSetLayouts[1] = _textureDescriptorSetLayout;

            var gfxPush = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.VertexBit,
                Offset = 0,
                Size = (uint)ForceFieldMeshPush.SizeInBytes,
            };

            var graphicsPl = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 2,
                PSetLayouts = gfxSetLayouts,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &gfxPush,
            };
            _vk.CreatePipelineLayout(_device, &graphicsPl, null, out _graphicsPipelineLayout);
        }

        private static DescriptorSetLayoutBinding SsboBinding(uint binding, ShaderStageFlags stages) => new()
        {
            Binding = binding,
            DescriptorType = DescriptorType.StorageBuffer,
            DescriptorCount = 1,
            StageFlags = stages,
        };

        private static DescriptorSetLayoutBinding UniformBinding(uint binding, ShaderStageFlags stages) => new()
        {
            Binding = binding,
            DescriptorType = DescriptorType.UniformBuffer,
            DescriptorCount = 1,
            StageFlags = stages,
        };

        private void CreateDescriptorPoolAndSets()
        {
            const uint setsPerFrame = 2;
            // compute + graphics + scrub-graphics descriptor sets per ping-pong slot
            const uint setKinds = 3;
            // Bindings 0-14 are mostly SSBOs; binding 8 is UBO; binding 15 is combined image sampler.
            uint ssboPerSet = ParticleBindings.BindingCount - 3; // exclude UBO + 2 image samplers
            uint ssboCount = ssboPerSet * setsPerFrame * setKinds;
            var poolSizes = stackalloc DescriptorPoolSize[3];
            poolSizes[0] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = ssboCount };
            poolSizes[1] = new DescriptorPoolSize { Type = DescriptorType.UniformBuffer, DescriptorCount = setsPerFrame * setKinds };
            poolSizes[2] = new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = setsPerFrame * setKinds * 2 };

            var poolInfo = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                PoolSizeCount = 3,
                PPoolSizes = poolSizes,
                MaxSets = setsPerFrame * setKinds,
            };
            _vk.CreateDescriptorPool(_device, &poolInfo, null, out _descriptorPool);

            _computeDescriptorSets = new DescriptorSet[2];
            _graphicsDescriptorSets = new DescriptorSet[2];
            _scrubGraphicsDescriptorSets = new DescriptorSet[2];

            for (int i = 0; i < 2; i++)
            {
                var setLayout = _particleDescriptorSetLayout;
                var allocInfo = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 1,
                    PSetLayouts = &setLayout,
                };

                _vk.AllocateDescriptorSets(_device, &allocInfo, out _computeDescriptorSets[i]);
                _vk.AllocateDescriptorSets(_device, &allocInfo, out _graphicsDescriptorSets[i]);
                _vk.AllocateDescriptorSets(_device, &allocInfo, out _scrubGraphicsDescriptorSets[i]);
            }
        }

        private void UpdateAllDescriptorSets()
        {
            // Bind particle pool in-place (read=write=pool0). Alive lists ping-pong per frame.
            //
            // IMPORTANT: descriptor sets are allocated as a pair and must permanently encode the
            // ping-pong mapping for alive lists:
            // - set 0 writes AliveCurr -> alive[0] and reads AlivePrev -> alive[1]
            // - set 1 writes AliveCurr -> alive[1] and reads AlivePrev -> alive[0]
            // Then the runtime just selects the correct set by `_writePingIndex`.
            UpdateComputeDescriptorSet(_computeDescriptorSets[0], readPing: 0, writePing: 0, aliveCurrPing: 0, alivePrevPing: 1, resourceSlot: 0);
            UpdateComputeDescriptorSet(_computeDescriptorSets[1], readPing: 0, writePing: 0, aliveCurrPing: 1, alivePrevPing: 0, resourceSlot: 1);

            UpdateGraphicsDescriptorSet(_graphicsDescriptorSets[0], particlePing: 0, aliveCurrPing: 0, alivePrevPing: 1, resourceSlot: 0);
            UpdateGraphicsDescriptorSet(_graphicsDescriptorSets[1], particlePing: 0, aliveCurrPing: 1, alivePrevPing: 0, resourceSlot: 1);

            RefreshScrubGraphicsDescriptorSets();
        }

        /// <summary>
        /// Scrub overlay sets mirror graphics sets but permanently point alive-index bindings
        /// at dedicated scrub buffers (never updated mid-command-buffer).
        /// </summary>
        private void RefreshScrubGraphicsDescriptorSets()
        {
            if (_scrubGraphicsDescriptorSets.Length < 2 || _scrubAliveQuads == null)
                return;

            UpdateGraphicsDescriptorSet(_scrubGraphicsDescriptorSets[0], particlePing: 0, aliveCurrPing: 0, alivePrevPing: 1, resourceSlot: 0);
            UpdateGraphicsDescriptorSet(_scrubGraphicsDescriptorSets[1], particlePing: 0, aliveCurrPing: 1, alivePrevPing: 0, resourceSlot: 1);

            for (int i = 0; i < 2; i++)
            {
                var set = _scrubGraphicsDescriptorSets[i];
                SetGraphicsBufferBinding(set, ParticleBindings.AliveIndicesQuadRender, _scrubAliveQuads!);
                SetGraphicsBufferBinding(set, ParticleBindings.AliveIndicesRibbon, _scrubAliveRibbon!);
                SetGraphicsBufferBinding(set, ParticleBindings.AliveIndicesLightning, _scrubAliveLightning!);
                SetGraphicsBufferBinding(set, ParticleBindings.AliveIndicesForceField, _scrubAliveForceField!);
                SetGraphicsBufferBinding(set, ParticleBindings.AliveIndicesAfterburner, _scrubAliveAfterburner!);
            }
        }

        private void UpdateComputeDescriptorSet(DescriptorSet set, int readPing, int writePing, int aliveCurrPing, int alivePrevPing, int resourceSlot)
        {
            const int bindingCount = (int)ParticleBindings.BindingCount;
            var infos = stackalloc DescriptorBufferInfo[bindingCount];
            infos[0] = BufferInfo(_particlePools[readPing]!);
            infos[1] = BufferInfo(_particlePools[writePing]!);
            WriteDescriptorSetBindings(set, infos, aliveCurrPing, alivePrevPing, resourceSlot);
        }

        private void UpdateGraphicsDescriptorSet(DescriptorSet set, int particlePing, int aliveCurrPing, int alivePrevPing, int resourceSlot)
        {
            const int bindingCount = (int)ParticleBindings.BindingCount;
            var infos = stackalloc DescriptorBufferInfo[bindingCount];
            infos[0] = BufferInfo(_particlePools[particlePing]!);
            infos[1] = BufferInfo(_particlePools[particlePing]!);
            WriteDescriptorSetBindings(set, infos, aliveCurrPing, alivePrevPing, resourceSlot);
        }

        private void WriteDescriptorSetBindings(DescriptorSet set, DescriptorBufferInfo* infos, int aliveCurrPing, int alivePrevPing, int resourceSlot)
        {
            infos[2] = BufferInfo(_spawnRequestBuffers[resourceSlot]!);
            infos[3] = BufferInfo(_indirectDrawBuffer!);
            infos[4] = BufferInfo(_counterBuffer!);
            infos[5] = BufferInfo(_aliveIndicesQuad[aliveCurrPing]!);
            infos[6] = BufferInfo(_aliveIndicesRibbon!);
            infos[7] = BufferInfo(_aliveIndicesLightning!);
            infos[8] = BufferInfo(_simParamsBuffers[resourceSlot]!);
            infos[9] = BufferInfo(_deadIndices!);
            infos[10] = BufferInfo(_aliveIndicesQuad[alivePrevPing]!);
            infos[11] = BufferInfo(_aliveIndicesQuadRender!);
            infos[12] = BufferInfo(_ribbonHistory!);
            infos[13] = BufferInfo(_aliveIndicesForceField!);
            infos[14] = BufferInfo(_aliveIndicesAfterburner!);

            // Buffer bindings 0..14; SceneDepth (15) must always be written for a complete set.
            EnsureSceneDepthSampler();
            if (_sceneDepthImageView.Handle == 0)
            {
                // Placeholder until ConfigureSceneDepth — use a 1x1 if somehow missing.
                // Caller must ConfigureSceneDepth before first draw.
            }

            const int bufferBindingCount = (int)ParticleBindings.SceneDepth;
            var writes = stackalloc WriteDescriptorSet[bufferBindingCount + 2];
            for (int i = 0; i < bufferBindingCount; i++)
            {
                writes[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = set,
                    DstBinding = (uint)i,
                    DescriptorCount = 1,
                    DescriptorType = i == (int)ParticleBindings.SimParams
                        ? DescriptorType.UniformBuffer
                        : DescriptorType.StorageBuffer,
                    PBufferInfo = &infos[i],
                };
            }

            var depthInfo = new DescriptorImageInfo
            {
                Sampler = _sceneDepthSampler,
                ImageView = _sceneDepthImageView,
                ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal,
            };
            writes[bufferBindingCount] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = ParticleBindings.SceneDepth,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &depthInfo,
            };

            EnsureRainHeightSampler();
            bool rainReady = _rainHeightImageView.Handle != 0;
            var rainInfo = new DescriptorImageInfo
            {
                Sampler = rainReady && _rainHeightSampler.Handle != 0 ? _rainHeightSampler : _sceneDepthSampler,
                ImageView = rainReady ? _rainHeightImageView : _sceneDepthImageView,
                ImageLayout = rainReady ? ImageLayout.General : ImageLayout.DepthStencilReadOnlyOptimal,
            };
            writes[bufferBindingCount + 1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = ParticleBindings.RainHeight,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &rainInfo,
            };

            _vk.UpdateDescriptorSets(_device, (uint)(bufferBindingCount + 2), writes, 0, null);
        }

        private void CreateSceneDepthSampler()
        {
            if (_sceneDepthSampler.Handle != 0)
                return;
            var info = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Nearest,
                MinFilter = Filter.Nearest,
                MipmapMode = SamplerMipmapMode.Nearest,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge,
                MaxLod = 0,
            };
            _vk.CreateSampler(_device, &info, null, out _sceneDepthSampler);
        }

        private void EnsureSceneDepthSampler() => CreateSceneDepthSampler();

        private void UpdateSceneDepthDescriptors()
        {
            if (!_descriptorResourcesCreated || _sceneDepthImageView.Handle == 0)
                return;
            EnsureSceneDepthSampler();

            void WriteSet(DescriptorSet set)
            {
                var depthInfo = new DescriptorImageInfo
                {
                    Sampler = _sceneDepthSampler,
                    ImageView = _sceneDepthImageView,
                    ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal,
                };
                var write = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = set,
                    DstBinding = ParticleBindings.SceneDepth,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    PImageInfo = &depthInfo,
                };
                _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
            }

            for (int i = 0; i < _graphicsDescriptorSets.Length; i++)
                WriteSet(_graphicsDescriptorSets[i]);
            for (int i = 0; i < _scrubGraphicsDescriptorSets.Length; i++)
                WriteSet(_scrubGraphicsDescriptorSets[i]);
            for (int i = 0; i < _computeDescriptorSets.Length; i++)
                WriteSet(_computeDescriptorSets[i]);
        }

        private void EnsureRainHeightSampler()
        {
            if (_rainHeightSampler.Handle != 0)
                return;
            CreateSceneDepthSampler();
            _rainHeightSampler = _sceneDepthSampler;
        }

        private void UpdateRainHeightDescriptors()
        {
            if (!_descriptorResourcesCreated || _rainHeightImageView.Handle == 0)
                return;
            EnsureRainHeightSampler();

            void WriteSet(DescriptorSet set)
            {
                var rainInfo = new DescriptorImageInfo
                {
                    Sampler = _rainHeightSampler,
                    ImageView = _rainHeightImageView,
                    ImageLayout = ImageLayout.General,
                };
                var write = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = set,
                    DstBinding = ParticleBindings.RainHeight,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    PImageInfo = &rainInfo,
                };
                _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
            }

            for (int i = 0; i < _graphicsDescriptorSets.Length; i++)
                WriteSet(_graphicsDescriptorSets[i]);
            for (int i = 0; i < _scrubGraphicsDescriptorSets.Length; i++)
                WriteSet(_scrubGraphicsDescriptorSets[i]);
            for (int i = 0; i < _computeDescriptorSets.Length; i++)
                WriteSet(_computeDescriptorSets[i]);
        }

        private static DescriptorBufferInfo BufferInfo(VulkanBuffer buffer) => new()
        {
            Buffer = buffer.Buffer,
            Offset = 0,
            Range = Vk.WholeSize,
        };

        private void CreateComputePipelines(ParticleShaderBytecode bytecode)
        {
            _spawnPipeline = CreateComputePipeline(bytecode.SpawnCompute!, _computePipelineLayout);
            _simulatePipeline = CreateComputePipeline(bytecode.SimulateCompute!, _computePipelineLayout);
            _finalizePipeline = CreateComputePipeline(bytecode.FinalizeCompute!, _computePipelineLayout);
        }

        private void CreateGraphicsPipelines(ParticleShaderBytecode bytecode)
        {
            _billboardPipeline = CreateGraphicsPipeline(
                bytecode.BillboardVert!, bytecode.BillboardFrag!, _graphicsPipelineLayout,
                PrimitiveTopology.TriangleStrip);

            _ribbonPipeline = CreateGraphicsPipeline(
                bytecode.RibbonVert!, bytecode.RibbonFrag!, _graphicsPipelineLayout,
                PrimitiveTopology.TriangleStrip);

            _lightningPipeline = CreateGraphicsPipeline(
                bytecode.LightningVert!, bytecode.LightningFrag!, _graphicsPipelineLayout,
                PrimitiveTopology.TriangleStrip,
                depthTest: true,
                depthCompare: CompareOp.Less);

            _lightningPipelineDepthDebug = CreateGraphicsPipeline(
                bytecode.LightningVert!, bytecode.LightningFrag!, _graphicsPipelineLayout,
                PrimitiveTopology.TriangleStrip,
                depthTest: true,
                depthWrite: true,
                depthCompare: CompareOp.Less);

            _forceFieldPipeline = CreateGraphicsPipeline(
                bytecode.ForceFieldVert!, bytecode.ForceFieldFrag!, _graphicsPipelineLayout,
                PrimitiveTopology.TriangleList,
                depthTest: true,
                depthCompare: CompareOp.LessOrEqual);

            _forceFieldMeshPipeline = CreateForceFieldMeshPipeline(
                bytecode.ForceFieldMeshVert!, bytecode.ForceFieldFrag!, _graphicsPipelineLayout);

            // Additive cones overlap themselves (two shells, both faces, stacked discs).
            // From behind they project onto the hull, so a hardware depth test strobes.
            // Scene occlusion is the fragment soft-depth fade with a front bias.
            _afterburnerPipelineAdditive = CreateGraphicsPipeline(
                bytecode.AfterburnerVert!, bytecode.AfterburnerFrag!, _graphicsPipelineLayout,
                PrimitiveTopology.TriangleList,
                depthTest: false,
                depthCompare: CompareOp.LessOrEqual,
                blendMode: ParticleBlendMode.Additive,
                cullMode: CullModeFlags.None);

            _afterburnerPipelineAlpha = CreateGraphicsPipeline(
                bytecode.AfterburnerVert!, bytecode.AfterburnerFrag!, _graphicsPipelineLayout,
                PrimitiveTopology.TriangleList,
                depthTest: false,
                depthCompare: CompareOp.LessOrEqual,
                blendMode: ParticleBlendMode.Alpha,
                cullMode: CullModeFlags.None);

            _billboardOverlayPipeline = CreateGraphicsPipeline(
                bytecode.BillboardVert!, bytecode.BillboardFrag!, _graphicsPipelineLayout,
                PrimitiveTopology.TriangleStrip,
                depthTest: false,
                overlayLinearDepthOut: true);

            _ribbonOverlayPipeline = CreateGraphicsPipeline(
                bytecode.RibbonVert!, bytecode.RibbonFrag!, _graphicsPipelineLayout,
                PrimitiveTopology.TriangleStrip,
                overlayLinearDepthOut: true);

            _lightningOverlayPipeline = CreateGraphicsPipeline(
                bytecode.LightningVert!, bytecode.LightningFrag!, _graphicsPipelineLayout,
                PrimitiveTopology.TriangleStrip,
                depthTest: true,
                depthCompare: CompareOp.Less,
                overlayLinearDepthOut: true);

            _lightningOverlayPipelineDepthDebug = CreateGraphicsPipeline(
                bytecode.LightningVert!, bytecode.LightningFrag!, _graphicsPipelineLayout,
                PrimitiveTopology.TriangleStrip,
                depthTest: true,
                depthWrite: true,
                depthCompare: CompareOp.Less,
                overlayLinearDepthOut: true);

            _forceFieldOverlayPipeline = CreateGraphicsPipeline(
                bytecode.ForceFieldVert!, bytecode.ForceFieldFrag!, _graphicsPipelineLayout,
                PrimitiveTopology.TriangleList,
                depthTest: true,
                depthCompare: CompareOp.LessOrEqual,
                overlayLinearDepthOut: true);

            _forceFieldMeshOverlayPipeline = CreateForceFieldMeshPipeline(
                bytecode.ForceFieldMeshVert!, bytecode.ForceFieldFrag!, _graphicsPipelineLayout,
                overlayLinearDepthOut: true);

            _afterburnerOverlayPipelineAdditive = CreateGraphicsPipeline(
                bytecode.AfterburnerVert!, bytecode.AfterburnerFrag!, _graphicsPipelineLayout,
                PrimitiveTopology.TriangleList,
                depthTest: false,
                depthCompare: CompareOp.LessOrEqual,
                blendMode: ParticleBlendMode.Additive,
                cullMode: CullModeFlags.None,
                overlayLinearDepthOut: true);

            _afterburnerOverlayPipelineAlpha = CreateGraphicsPipeline(
                bytecode.AfterburnerVert!, bytecode.AfterburnerFrag!, _graphicsPipelineLayout,
                PrimitiveTopology.TriangleList,
                depthTest: false,
                depthCompare: CompareOp.LessOrEqual,
                blendMode: ParticleBlendMode.Alpha,
                cullMode: CullModeFlags.None,
                overlayLinearDepthOut: true);
        }

        private Pipeline CreateForceFieldMeshPipeline(byte[] vertCode, byte[] fragCode, PipelineLayout layout, bool overlayLinearDepthOut = false)
        {
            var binding = new VertexInputBindingDescription
            {
                Binding = 0,
                Stride = (uint)ForceFieldMeshVertex.SizeInBytes,
                InputRate = VertexInputRate.Vertex,
            };
            var attrs = stackalloc VertexInputAttributeDescription[2];
            attrs[0] = new VertexInputAttributeDescription
            {
                Location = 0,
                Binding = 0,
                Format = Format.R32G32B32Sfloat,
                Offset = 0,
            };
            attrs[1] = new VertexInputAttributeDescription
            {
                Location = 1,
                Binding = 0,
                Format = Format.R32G32B32Sfloat,
                Offset = sizeof(float) * 3,
            };

            var vertexInput = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
                VertexBindingDescriptionCount = 1,
                PVertexBindingDescriptions = &binding,
                VertexAttributeDescriptionCount = 2,
                PVertexAttributeDescriptions = attrs,
            };

            return CreateGraphicsPipeline(
                vertCode, fragCode, layout,
                PrimitiveTopology.TriangleList,
                depthTest: true,
                depthCompare: CompareOp.LessOrEqual,
                vertexInput: &vertexInput,
                overlayLinearDepthOut: overlayLinearDepthOut);
        }

        private Pipeline CreateComputePipeline(byte[] code, PipelineLayout layout)
        {
            var module = CreateShaderModule(code);
            var entryPoint = SilkMarshal.StringToPtr("main");
            try
            {
                var stageInfo = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.ComputeBit,
                    Module = module,
                    PName = (byte*)entryPoint,
                };

                var pipelineInfo = new ComputePipelineCreateInfo
                {
                    SType = StructureType.ComputePipelineCreateInfo,
                    Stage = stageInfo,
                    Layout = layout,
                };

                _vk.CreateComputePipelines(_device, default, 1, &pipelineInfo, null, out var pipeline);
                return pipeline;
            }
            finally
            {
                _vk.DestroyShaderModule(_device, module, null);
                SilkMarshal.FreeString(entryPoint);
            }
        }

        private Pipeline CreateGraphicsPipeline(
            byte[] vertCode,
            byte[] fragCode,
            PipelineLayout layout,
            PrimitiveTopology topology,
            bool depthTest = true,
            bool depthWrite = false,
            CompareOp depthCompare = CompareOp.LessOrEqual,
            PipelineVertexInputStateCreateInfo* vertexInput = null,
            ParticleBlendMode blendMode = ParticleBlendMode.Additive,
            CullModeFlags cullMode = CullModeFlags.None,
            bool overlayLinearDepthOut = false)
        {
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
                    PName = (byte*)entryPoint,
                };
                stages[1] = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.FragmentBit,
                    Module = fragModule,
                    PName = (byte*)entryPoint,
                };

                var emptyVertexInput = new PipelineVertexInputStateCreateInfo
                {
                    SType = StructureType.PipelineVertexInputStateCreateInfo,
                };
                PipelineVertexInputStateCreateInfo* vi = vertexInput != null ? vertexInput : &emptyVertexInput;

                var inputAssembly = new PipelineInputAssemblyStateCreateInfo
                {
                    SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                    Topology = topology,
                    PrimitiveRestartEnable = false,
                };

                var viewportState = new PipelineViewportStateCreateInfo
                {
                    SType = StructureType.PipelineViewportStateCreateInfo,
                    ViewportCount = 1,
                    ScissorCount = 1,
                };

                var rasterizer = new PipelineRasterizationStateCreateInfo
                {
                    SType = StructureType.PipelineRasterizationStateCreateInfo,
                    PolygonMode = PolygonMode.Fill,
                    CullMode = cullMode,
                    FrontFace = FrontFace.CounterClockwise,
                    LineWidth = 1f,
                };

                var multisample = new PipelineMultisampleStateCreateInfo
                {
                    SType = StructureType.PipelineMultisampleStateCreateInfo,
                    RasterizationSamples = SampleCountFlags.Count1Bit,
                };

                PipelineColorBlendAttachmentState colorBlendAttachment;
                if (blendMode == ParticleBlendMode.Alpha)
                {
                    colorBlendAttachment = new PipelineColorBlendAttachmentState
                    {
                        ColorWriteMask = ColorComponentFlags.RBit |
                                         ColorComponentFlags.GBit |
                                         ColorComponentFlags.BBit |
                                         ColorComponentFlags.ABit,
                        BlendEnable = !depthWrite,
                        SrcColorBlendFactor = BlendFactor.SrcAlpha,
                        DstColorBlendFactor = BlendFactor.OneMinusSrcAlpha,
                        ColorBlendOp = BlendOp.Add,
                        SrcAlphaBlendFactor = BlendFactor.One,
                        DstAlphaBlendFactor = BlendFactor.OneMinusSrcAlpha,
                        AlphaBlendOp = BlendOp.Add,
                    };
                }
                else
                {
                    // Additive (default for particles / afterburner jets)
                    colorBlendAttachment = new PipelineColorBlendAttachmentState
                    {
                        ColorWriteMask = ColorComponentFlags.RBit |
                                         ColorComponentFlags.GBit |
                                         ColorComponentFlags.BBit |
                                         ColorComponentFlags.ABit,
                        BlendEnable = !depthWrite,
                        SrcColorBlendFactor = BlendFactor.SrcAlpha,
                        DstColorBlendFactor = BlendFactor.One,
                        ColorBlendOp = BlendOp.Add,
                        SrcAlphaBlendFactor = BlendFactor.One,
                        DstAlphaBlendFactor = BlendFactor.One,
                        AlphaBlendOp = BlendOp.Add,
                    };
                }

                var depthOutBlendAttachment = new PipelineColorBlendAttachmentState
                {
                    ColorWriteMask = ColorComponentFlags.RBit,
                    BlendEnable = true,
                    SrcColorBlendFactor = BlendFactor.One,
                    DstColorBlendFactor = BlendFactor.One,
                    ColorBlendOp = BlendOp.Min,
                    SrcAlphaBlendFactor = BlendFactor.One,
                    DstAlphaBlendFactor = BlendFactor.One,
                    AlphaBlendOp = BlendOp.Add,
                };

                PipelineColorBlendStateCreateInfo colorBlend;
                var formatBuffer = stackalloc Format[2];
                Format* formats;
                uint formatCount;
                if (overlayLinearDepthOut)
                {
                    var attachments = stackalloc PipelineColorBlendAttachmentState[2];
                    attachments[0] = colorBlendAttachment;
                    attachments[1] = depthOutBlendAttachment;
                    colorBlend = new PipelineColorBlendStateCreateInfo
                    {
                        SType = StructureType.PipelineColorBlendStateCreateInfo,
                        AttachmentCount = 2,
                        PAttachments = attachments,
                    };
                    formatBuffer[0] = Format.R16G16B16A16Sfloat;
                    formatBuffer[1] = Format.R32Sfloat;
                    formats = formatBuffer;
                    formatCount = 2;
                }
                else
                {
                    colorBlend = new PipelineColorBlendStateCreateInfo
                    {
                        SType = StructureType.PipelineColorBlendStateCreateInfo,
                        AttachmentCount = 1,
                        PAttachments = &colorBlendAttachment,
                    };
                    formatBuffer[0] = Format.R16G16B16A16Sfloat;
                    formats = formatBuffer;
                    formatCount = 1;
                }

                var dynamicStates = stackalloc DynamicState[2];
                dynamicStates[0] = DynamicState.Viewport;
                dynamicStates[1] = DynamicState.Scissor;
                var dynamicState = new PipelineDynamicStateCreateInfo
                {
                    SType = StructureType.PipelineDynamicStateCreateInfo,
                    DynamicStateCount = 2,
                    PDynamicStates = dynamicStates,
                };

                var depthStencil = new PipelineDepthStencilStateCreateInfo
                {
                    SType = StructureType.PipelineDepthStencilStateCreateInfo,
                    DepthTestEnable = depthTest,
                    DepthWriteEnable = depthWrite,
                    DepthCompareOp = depthCompare,
                };

                var pipelineInfo = new GraphicsPipelineCreateInfo
                {
                    SType = StructureType.GraphicsPipelineCreateInfo,
                    StageCount = 2,
                    PStages = stages,
                    PVertexInputState = vi,
                    PInputAssemblyState = &inputAssembly,
                    PViewportState = &viewportState,
                    PRasterizationState = &rasterizer,
                    PMultisampleState = &multisample,
                    PDepthStencilState = &depthStencil,
                    PColorBlendState = &colorBlend,
                    PDynamicState = &dynamicState,
                    Layout = layout,
                    RenderPass = default,
                    Subpass = 0,
                };

                var pipelineRenderingInfo = new PipelineRenderingCreateInfo
                {
                    SType = StructureType.PipelineRenderingCreateInfo,
                    ColorAttachmentCount = formatCount,
                    PColorAttachmentFormats = formats,
                    DepthAttachmentFormat = Format.D32Sfloat,
                };
                pipelineInfo.PNext = &pipelineRenderingInfo;

                _vk.CreateGraphicsPipelines(_device, default, 1, &pipelineInfo, null, out var pipeline);
                return pipeline;
            }
            finally
            {
                _vk.DestroyShaderModule(_device, vertModule, null);
                _vk.DestroyShaderModule(_device, fragModule, null);
                SilkMarshal.FreeString(entryPoint);
            }
        }

        private ShaderModule CreateShaderModule(byte[] code)
        {
            fixed (byte* pCode = code)
            {
                var createInfo = new ShaderModuleCreateInfo
                {
                    SType = StructureType.ShaderModuleCreateInfo,
                    CodeSize = (nuint)code.Length,
                    PCode = (uint*)pCode,
                };

                _vk.CreateShaderModule(_device, &createInfo, null, out var module);
                return module;
            }
        }

        private void DestroyPipelines()
        {
            DestroyPipeline(ref _spawnPipeline);
            DestroyPipeline(ref _simulatePipeline);
            DestroyPipeline(ref _finalizePipeline);
            DestroyPipeline(ref _billboardPipeline);
            DestroyPipeline(ref _ribbonPipeline);
            DestroyPipeline(ref _lightningPipeline);
            DestroyPipeline(ref _lightningPipelineDepthDebug);
            DestroyPipeline(ref _forceFieldPipeline);
            DestroyPipeline(ref _forceFieldMeshPipeline);
            DestroyPipeline(ref _afterburnerPipelineAdditive);
            DestroyPipeline(ref _afterburnerPipelineAlpha);
            DestroyPipeline(ref _billboardOverlayPipeline);
            DestroyPipeline(ref _ribbonOverlayPipeline);
            DestroyPipeline(ref _lightningOverlayPipeline);
            DestroyPipeline(ref _lightningOverlayPipelineDepthDebug);
            DestroyPipeline(ref _forceFieldOverlayPipeline);
            DestroyPipeline(ref _forceFieldMeshOverlayPipeline);
            DestroyPipeline(ref _afterburnerOverlayPipelineAdditive);
            DestroyPipeline(ref _afterburnerOverlayPipelineAlpha);

            if (_computePipelineLayout.Handle != 0)
            {
                _vk.DestroyPipelineLayout(_device, _computePipelineLayout, null);
                _computePipelineLayout = default;
            }

            if (_graphicsPipelineLayout.Handle != 0)
            {
                _vk.DestroyPipelineLayout(_device, _graphicsPipelineLayout, null);
                _graphicsPipelineLayout = default;
            }
        }

        private void DestroyPipeline(ref Pipeline pipeline)
        {
            if (pipeline.Handle == 0)
                return;

            _vk.DestroyPipeline(_device, pipeline, null);
            pipeline = default;
        }
    }
}
