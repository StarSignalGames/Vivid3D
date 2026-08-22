using System;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.ECS;
using Virtual3D.Graphics.Vulkan;
using Virtual3D.World;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Scene-MSAA terrain: draw into MSAA G-buffer + vis MSAA depth, then shader-resolve
    /// coverage into the existing 1× G-buffer. Uses vkCmdResolveImage only for depth (Min via
    /// dynamic rendering, same as vis). Color resolve is a fullscreen shader (not inline attachments).
    /// </summary>
    public unsafe partial class VulkanRasterManager
    {
        private int _appliedTerrainMsaaSamples = 1;
        private int _terrainMsaaWidth;
        private int _terrainMsaaHeight;

        private readonly Image[] _terrainMsaaColorImages = new Image[5];
        private readonly DeviceMemory[] _terrainMsaaColorMemory = new DeviceMemory[5];
        private readonly ImageView[] _terrainMsaaColorViews = new ImageView[5];
        private readonly ImageLayout[] _terrainMsaaColorLayouts = new ImageLayout[5];
        private readonly Format[] _terrainMsaaColorFormats =
        {
            Format.R16G16B16A16Sfloat, Format.R16G16B16A16Sfloat, Format.R16G16B16A16Sfloat,
            Format.R16G16B16A16Sfloat, Format.R32Sfloat
        };

        private Virtual3D.Graphics.PipelineState? _halTerrainPipelineMsaa;
        private Virtual3D.Graphics.PipelineState? _halTerrainMsaaResolvePipeline;
        private DescriptorSetLayout _terrainMsaaResolveLayout;
        private DescriptorSet _terrainMsaaResolveSet;
        private bool _terrainMsaaPipelinesReady;

        private bool TerrainMsaaReady =>
            _rt.HasSceneMsaa
            && _terrainMsaaPipelinesReady
            && _halTerrainPipelineMsaa != null
            && _halTerrainMsaaResolvePipeline != null
            && _terrainMsaaColorViews[0].Handle != 0
            && _terrainMsaaWidth == _rt.RenderWidth
            && _terrainMsaaHeight == _rt.RenderHeight
            && _appliedTerrainMsaaSamples == _rt.SceneMsaaSamples;

        private void EnsureTerrainMsaaResources()
        {
            if (_graphicsCbRecording)
                return;

            int samples = Math.Max(1, GameRenderer.SceneMsaaSampleCount);
            int w = Math.Max(1, _rt.RenderWidth);
            int h = Math.Max(1, _rt.RenderHeight);

            if (samples <= 1 || !_rt.HasSceneMsaa)
            {
                if (_appliedTerrainMsaaSamples > 1 || _terrainMsaaColorViews[0].Handle != 0)
                {
                    WaitForOverlayGpuSafe();
                    DestroyTerrainMsaaResources();
                }
                return;
            }

            bool sizeOrSamplesChanged = samples != _appliedTerrainMsaaSamples
                || w != _terrainMsaaWidth
                || h != _terrainMsaaHeight
                || _terrainMsaaColorViews[0].Handle == 0;

            if (!sizeOrSamplesChanged && _terrainMsaaPipelinesReady && _halTerrainPipelineMsaa != null)
                return;

            WaitForOverlayGpuSafe();
            try
            {
                if (sizeOrSamplesChanged)
                {
                    DestroyTerrainMsaaImages();
                    CreateTerrainMsaaImages(samples, w, h);
                }

                if (samples != _appliedTerrainMsaaSamples || !_terrainMsaaPipelinesReady || _halTerrainPipelineMsaa == null)
                {
                    DestroyTerrainMsaaPipelines();
                    InitTerrainMsaaPipelines(samples);
                }

                RefreshTerrainMsaaResolveDescriptors();
                _appliedTerrainMsaaSamples = samples;
                _terrainMsaaWidth = w;
                _terrainMsaaHeight = h;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TerrainMSAA] Resource setup failed: {ex.Message}");
                try { DestroyTerrainMsaaResources(); } catch { }
            }
        }

        private void CreateTerrainMsaaImages(int samples, int w, int h)
        {
            var sampleFlags = VulkanConversions.ToVkSampleCount(samples);
            uint uw = (uint)w;
            uint uh = (uint)h;
            var usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit;
            for (int i = 0; i < 5; i++)
            {
                (_terrainMsaaColorImages[i], _terrainMsaaColorMemory[i], _) = _rt.CreatePublicInternalImage(
                    uw, uh, _terrainMsaaColorFormats[i], usage, sampleFlags);
                _terrainMsaaColorViews[i] = _rt.CreatePublicView(_terrainMsaaColorImages[i], _terrainMsaaColorFormats[i]);
                _terrainMsaaColorLayouts[i] = ImageLayout.Undefined;
            }
            Console.WriteLine($"[TerrainMSAA] Allocated {samples}× {w}x{h} G-buffer targets.");
        }

        private void DestroyTerrainMsaaImages()
        {
            for (int i = 0; i < 5; i++)
            {
                if (_terrainMsaaColorViews[i].Handle == 0)
                    continue;
                _rt.DestroyPublicImage(_terrainMsaaColorImages[i], _terrainMsaaColorMemory[i], _terrainMsaaColorViews[i]);
                _terrainMsaaColorViews[i] = default;
                _terrainMsaaColorImages[i] = default;
                _terrainMsaaColorMemory[i] = default;
                _terrainMsaaColorLayouts[i] = ImageLayout.Undefined;
            }
        }

        private void DestroyTerrainMsaaPipelines()
        {
            _halTerrainPipelineMsaa?.Dispose();
            _halTerrainPipelineMsaa = null;
            _halTerrainMsaaResolvePipeline?.Dispose();
            _halTerrainMsaaResolvePipeline = null;
            _terrainMsaaPipelinesReady = false;
        }

        private void DestroyTerrainMsaaResources()
        {
            DestroyTerrainMsaaPipelines();
            DestroyTerrainMsaaImages();
            if (_terrainMsaaResolveLayout.Handle != 0)
            {
                _vk.DestroyDescriptorSetLayout(_device, _terrainMsaaResolveLayout, null);
                _terrainMsaaResolveLayout = default;
            }
            _terrainMsaaResolveSet = default;
            _appliedTerrainMsaaSamples = 1;
            _terrainMsaaWidth = 0;
            _terrainMsaaHeight = 0;
        }

        private static Virtual3D.Graphics.VertexLayout TerrainVertexLayout() => new()
        {
            Bindings = new[] { new Virtual3D.Graphics.VertexBindingDesc { Binding = 0, Stride = (uint)sizeof(RTVertex), PerInstance = false } },
            Attributes = new[]
            {
                new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 0, Format = Virtual3D.Graphics.GPUFormat.R32G32B32Sfloat, Offset = 0 },
                new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 1, Format = Virtual3D.Graphics.GPUFormat.R32Uint, Offset = 12 },
                new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 2, Format = Virtual3D.Graphics.GPUFormat.R32G32Sfloat, Offset = 16 },
                new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 3, Format = Virtual3D.Graphics.GPUFormat.R32Uint, Offset = 24 }
            }
        };

        private void InitTerrainMsaaPipelines(int samples)
        {
            if (_terrainMsaaResolveLayout.Handle == 0)
            {
                var bindings = stackalloc DescriptorSetLayoutBinding[5];
                for (int i = 0; i < 5; i++)
                {
                    bindings[i] = new DescriptorSetLayoutBinding
                    {
                        Binding = (uint)i,
                        DescriptorType = DescriptorType.CombinedImageSampler,
                        DescriptorCount = 1,
                        StageFlags = ShaderStageFlags.FragmentBit
                    };
                }
                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = 5,
                    PBindings = bindings
                };
                if (_vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _terrainMsaaResolveLayout) != Result.Success)
                    throw new Exception("Failed to create terrain MSAA resolve layout.");

                var resolveLayout = _terrainMsaaResolveLayout;
                var alloc = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 1,
                    PSetLayouts = &resolveLayout
                };
                DescriptorSet resolveSet;
                if (_vk.AllocateDescriptorSets(_device, &alloc, &resolveSet) != Result.Success)
                    throw new Exception("Failed to allocate terrain MSAA resolve set.");
                _terrainMsaaResolveSet = resolveSet;
            }

            var vertCode = VulkanShaderCompiler.LoadShaderBytes("terrain.vert.spv");
            var fragCode = VulkanShaderCompiler.LoadShaderBytes("terrain.frag.spv");
            var gbufFormats = new[]
            {
                Virtual3D.Graphics.GPUFormat.R16G16B16A16Sfloat, Virtual3D.Graphics.GPUFormat.R16G16B16A16Sfloat,
                Virtual3D.Graphics.GPUFormat.R16G16B16A16Sfloat, Virtual3D.Graphics.GPUFormat.R16G16B16A16Sfloat,
                Virtual3D.Graphics.GPUFormat.R32Sfloat
            };
            _halTerrainPipelineMsaa = CreateGraphicsPipeline(
                vertCode, fragCode, new[] { _terrainDescriptorLayout }, 5, true, true,
                new[] { new Virtual3D.Graphics.PushConstantRangeDesc
                {
                    Stages = Virtual3D.Graphics.ShaderStage.Vertex | Virtual3D.Graphics.ShaderStage.Fragment,
                    Offset = 0,
                    Size = (uint)sizeof(TerrainDrawPushConstants)
                } },
                vertexLayout: TerrainVertexLayout(),
                cull: Virtual3D.Graphics.CullMode.Back,
                additiveBlend: false,
                colorFormats: gbufFormats,
                dynamicDepthCull: true,
                sampleCount: samples);

            var fsVert = VulkanShaderCompiler.LoadShaderBytes("fullscreen.vert.spv");
            var resolveFrag = VulkanShaderCompiler.LoadShaderBytes("terrain_msaa_resolve.frag.spv");
            _halTerrainMsaaResolvePipeline = CreateGraphicsPipeline(
                fsVert, resolveFrag, new[] { _terrainMsaaResolveLayout }, 5, false, false,
                new[] { new Virtual3D.Graphics.PushConstantRangeDesc
                {
                    Stages = Virtual3D.Graphics.ShaderStage.Fragment,
                    Offset = 0,
                    Size = 16
                } },
                additiveBlend: false,
                colorFormats: gbufFormats,
                hasDepthAttachment: false);

            _terrainMsaaPipelinesReady = true;
        }

        private void RefreshTerrainMsaaResolveDescriptors()
        {
            if (_terrainMsaaResolveSet.Handle == 0)
                return;
            var infos = stackalloc DescriptorImageInfo[5];
            var writes = stackalloc WriteDescriptorSet[5];
            for (int i = 0; i < 5; i++)
            {
                infos[i] = new DescriptorImageInfo
                {
                    Sampler = _rt.NearestSampler,
                    ImageView = _terrainMsaaColorViews[i],
                    ImageLayout = ImageLayout.ShaderReadOnlyOptimal
                };
                writes[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = _terrainMsaaResolveSet,
                    DstBinding = (uint)i,
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    PImageInfo = &infos[i]
                };
            }
            UpdateDeferredDescriptorSet(_terrainMsaaResolveSet, new ReadOnlySpan<WriteDescriptorSet>(writes, 5));
        }

        private void RenderTerrainPassMsaa(
            CommandBuffer cmd,
            ECSRegistry registry,
            int entityIdx,
            TerrainData terrain,
            in VulkanMeshResource meshRes,
            Matrix4 view,
            Matrix4 proj)
        {
            UpdateTerrainDescriptors(_frameIndex, terrain);
            UpdateTerrainFrameUniforms(_frameIndex, view, _rt.RenderWidth, _rt.RenderHeight);

            TransitionTrackedLayout(cmd, _rt.MainDepthMsaaImage, Format.D32Sfloat, ref _mainDepthMsaaLayout,
                ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);

            for (int i = 0; i < 5; i++)
            {
                TransitionTrackedLayout(cmd, _terrainMsaaColorImages[i], _terrainMsaaColorFormats[i],
                    ref _terrainMsaaColorLayouts[i], ImageLayout.ColorAttachmentOptimal);
            }

            var colorClear = new ClearValue { Color = new ClearColorValue(0f, 0f, 0f, 0f) };
            var attachments = stackalloc RenderingAttachmentInfo[5];
            for (int i = 0; i < 5; i++)
            {
                attachments[i] = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = _terrainMsaaColorViews[i],
                    ImageLayout = ImageLayout.ColorAttachmentOptimal,
                    LoadOp = AttachmentLoadOp.Clear,
                    StoreOp = AttachmentStoreOp.Store,
                    ClearValue = colorClear
                };
            }

            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _rt.MainDepthMsaaView,
                ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };

            int w = _rt.RenderWidth;
            int h = _rt.RenderHeight;
            var drawInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)w, (uint)h)),
                LayerCount = 1,
                ColorAttachmentCount = 5,
                PColorAttachments = attachments,
                PDepthAttachment = &depthAttachment
            };

            Hal(cmd).BeginRenderingRaw(&drawInfo);
            Hal(cmd).BindPipeline(_halTerrainPipelineMsaa!);
            var viewport = new Viewport(0, (float)h, (float)w, -(float)h, 0, 1);
            SetViewport(cmd, in viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)w, (uint)h));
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
            var push = new TerrainDrawPushConstants
            {
                Model = model,
                NormalMatrix = normalMatrix,
                PrevModel = prevModel,
                ViewProj = view * (proj * zRemap)
            };
            Hal(cmd).PushConstants(_halTerrainPipelineMsaa!, Virtual3D.Graphics.ShaderStage.Vertex, 0,
                (uint)sizeof(TerrainDrawPushConstants), &push);
            var ds = _terrainDescriptorSets[_frameIndex];
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halTerrainPipelineMsaa!, 0, 1, &ds);
            Hal(cmd).BindVertexBuffer(0, HalBuffer(meshRes.VertexBuffer, Virtual3D.Graphics.GPUBufferUsage.Vertex), 0);
            Hal(cmd).BindIndexBuffer(HalBuffer(meshRes.IndexBuffer, Virtual3D.Graphics.GPUBufferUsage.Index), 0, Virtual3D.Graphics.IndexType.UInt32);
            Hal(cmd).DrawIndexed(meshRes.IndexCount, 1, 0, 0, 0);
            Hal(cmd).EndRendering();
            _mainDepthMsaaLayout = ImageLayout.DepthStencilAttachmentOptimal;
            for (int i = 0; i < 5; i++)
                _terrainMsaaColorLayouts[i] = ImageLayout.ColorAttachmentOptimal;

            for (int i = 0; i < 5; i++)
            {
                TransitionTrackedLayout(cmd, _terrainMsaaColorImages[i], _terrainMsaaColorFormats[i],
                    ref _terrainMsaaColorLayouts[i], ImageLayout.ShaderReadOnlyOptimal);
            }

            var resolveAttachments = stackalloc RenderingAttachmentInfo[5];
            resolveAttachments[0] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = HalImageView(GBuffer.ColorView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store };
            resolveAttachments[1] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = HalImageView(GBuffer.AlbedoView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store };
            resolveAttachments[2] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = HalImageView(GBuffer.NormalView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store };
            resolveAttachments[3] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = HalImageView(GBuffer.VelocityView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store };
            resolveAttachments[4] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = HalImageView(GBuffer.LinearDepthView), ImageLayout = ImageLayout.General, LoadOp = AttachmentLoadOp.Load, StoreOp = AttachmentStoreOp.Store };

            var resolveInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)w, (uint)h)),
                LayerCount = 1,
                ColorAttachmentCount = 5,
                PColorAttachments = resolveAttachments
            };

            Hal(cmd).BeginRenderingRaw(&resolveInfo);
            Hal(cmd).BindPipeline(_halTerrainMsaaResolvePipeline!);
            SetViewport(cmd, in viewport);
            SetScissor(cmd, in scissor);
            var resolveSet = _terrainMsaaResolveSet;
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halTerrainMsaaResolvePipeline!, 0, 1, &resolveSet);
            uint samples = (uint)Math.Max(1, _rt.SceneMsaaSamples);
            uint* pushSamples = stackalloc uint[4];
            pushSamples[0] = samples;
            Hal(cmd).PushConstants(_halTerrainMsaaResolvePipeline!, Virtual3D.Graphics.ShaderStage.Fragment, 0, 16, pushSamples);
            Hal(cmd).Draw(3, 1, 0, 0);
            Hal(cmd).EndRendering();

            ResolveMsaaDepthMinToMain(cmd, w, h);
        }

        private void ResolveMsaaDepthMinToMain(CommandBuffer cmd, int w, int h)
        {
            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);
            TransitionTrackedLayout(cmd, _rt.MainDepthMsaaImage, Format.D32Sfloat, ref _mainDepthMsaaLayout,
                ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);

            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _rt.MainDepthMsaaView,
                ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store,
                ResolveMode = ResolveModeFlags.MinBit,
                ResolveImageView = HalImageView(GBuffer.DepthView),
                ResolveImageLayout = ImageLayout.DepthStencilAttachmentOptimal
            };
            var info = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)w, (uint)h)),
                LayerCount = 1,
                PDepthAttachment = &depthAttachment
            };
            Hal(cmd).BeginRenderingRaw(&info);
            Hal(cmd).EndRendering();
            _mainDepthMsaaLayout = ImageLayout.DepthStencilAttachmentOptimal;
            _mainDepthLayout = ImageLayout.DepthStencilAttachmentOptimal;
            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);
        }
    }
}
