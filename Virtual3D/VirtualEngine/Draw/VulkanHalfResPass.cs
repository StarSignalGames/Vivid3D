using System;
using System.IO;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Graphics.Vulkan;
using Virtual3D.Vulkan;
namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        private const int GBufferUpsamplePassesPerFrame = 4;
        private Pipeline _gbufferUpsamplePipeline;
        private Pipeline _gbufferUpsampleDepthPipeline;
        private Pipeline _lightingUpsamplePipeline;
        private PipelineLayout _gbufferUpsampleLayout;
        private PipelineLayout _lightingUpsampleLayout;
        private DescriptorSetLayout _gbufferUpsampleDescriptorLayout;
        private DescriptorSetLayout _lightingUpsampleDescriptorLayout;
        private DescriptorSet[] _gbufferUpsampleDescriptorSets = new DescriptorSet[2 * GBufferUpsamplePassesPerFrame];
        private DescriptorSet[] _lightingUpsampleDescriptorSets = new DescriptorSet[2];
        private bool _halfResPipelinesReady;
        private bool _gbufferUpsampleReady;
        private bool _halfResResolveWarned;

        private static int GBufferUpsampleDescriptorIndex(int frameIdx, int passIdx) =>
            frameIdx * GBufferUpsamplePassesPerFrame + passIdx;

        [StructLayout(LayoutKind.Sequential)]
        private struct GBufferUpsamplePush
        {
            public Vector2 FullResolution;
            public Vector2 HalfResolution;
            public int SampleComponents;
            public int DepthGuideScale;
            public int NormalGuideScale;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LightingUpsamplePush
        {
            public Vector2 FullResolution;
            public Vector2 HalfResolution;
        }

        private void DestroyGBufferUpsamplePipelines()
        {
            if (_gbufferUpsamplePipeline.Handle != 0)
            {
                _vk.DestroyPipeline(_device, _gbufferUpsamplePipeline, null);
                _gbufferUpsamplePipeline = default;
            }
            if (_gbufferUpsampleDepthPipeline.Handle != 0)
            {
                _vk.DestroyPipeline(_device, _gbufferUpsampleDepthPipeline, null);
                _gbufferUpsampleDepthPipeline = default;
            }
            _gbufferUpsampleReady = false;
        }

        private void InitHalfResPipelines()
        {
            var gbufferBindings = stackalloc DescriptorSetLayoutBinding[3];
            for (int i = 0; i < 3; i++)
            {
                gbufferBindings[i] = new DescriptorSetLayoutBinding
                {
                    Binding = (uint)i,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.FragmentBit
                };
            }
            var gbufferLayoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 3,
                PBindings = gbufferBindings
            };
            if (_vk.CreateDescriptorSetLayout(_device, &gbufferLayoutInfo, null, out _gbufferUpsampleDescriptorLayout) != Result.Success)
            {
                Console.WriteLine("[VulkanRaster] Half-res: failed to create gbuffer upsample descriptor layout.");
                return;
            }

            var lightingBindings = stackalloc DescriptorSetLayoutBinding[3];
            for (int i = 0; i < 3; i++)
            {
                lightingBindings[i] = new DescriptorSetLayoutBinding
                {
                    Binding = (uint)i,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.FragmentBit
                };
            }
            var lightingLayoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 3,
                PBindings = lightingBindings
            };
            if (_vk.CreateDescriptorSetLayout(_device, &lightingLayoutInfo, null, out _lightingUpsampleDescriptorLayout) != Result.Success)
            {
                Console.WriteLine("[VulkanRaster] Half-res: failed to create lighting upsample descriptor layout.");
                return;
            }

            var gbufferPush = new PushConstantRange { StageFlags = ShaderStageFlags.FragmentBit, Offset = 0, Size = (uint)sizeof(GBufferUpsamplePush) };
            var gbufferLayoutPtr = stackalloc DescriptorSetLayout[1] { _gbufferUpsampleDescriptorLayout };
            var gbufferPipeInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = gbufferLayoutPtr,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &gbufferPush
            };
            if (_vk.CreatePipelineLayout(_device, &gbufferPipeInfo, null, out _gbufferUpsampleLayout) != Result.Success)
            {
                Console.WriteLine("[VulkanRaster] Half-res: failed to create gbuffer upsample pipeline layout.");
                return;
            }

            var lightingPush = new PushConstantRange { StageFlags = ShaderStageFlags.FragmentBit, Offset = 0, Size = (uint)sizeof(LightingUpsamplePush) };
            var lightingLayoutPtr = stackalloc DescriptorSetLayout[1] { _lightingUpsampleDescriptorLayout };
            var lightingPipeInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = lightingLayoutPtr,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &lightingPush
            };
            if (_vk.CreatePipelineLayout(_device, &lightingPipeInfo, null, out _lightingUpsampleLayout) != Result.Success)
            {
                Console.WriteLine("[VulkanRaster] Half-res: failed to create lighting upsample pipeline layout.");
                return;
            }

            try
            {
                CompileHalfResShaderIfNeeded("gbuffer_upsample.frag");
                CompileHalfResShaderIfNeeded("lighting_upsample.frag");
                CompileHalfResShaderIfNeeded("deferred_light_clustered.frag");
                CompileHalfResShaderIfNeeded("vis_resolve.frag");

                string lightingSpv = "lighting_upsample.frag.spv";
                if (!VulkanShaderCompiler.TryLoadShaderBytes(lightingSpv, out _))
                {
                    Console.WriteLine("[VulkanRaster] Half-res: missing lighting upsample shader — half-res shading disabled.");
                    GameRenderer.HalfResShading = false;
                    return;
                }

                var vertCode = VulkanShaderCompiler.LoadShaderBytes("fullscreen.vert.spv");
                var lightingPushHal = new[]
                {
                    new Virtual3D.Graphics.PushConstantRangeDesc
                    {
                        Stages = Virtual3D.Graphics.ShaderStage.Fragment,
                        Offset = 0,
                        Size = (uint)sizeof(LightingUpsamplePush)
                    }
                };
                _lightingUpsamplePipeline = ((PipelineStateVK)CreateGraphicsPipeline(
                    vertCode,
                    VulkanShaderCompiler.LoadShaderBytes(lightingSpv),
                    new[] { _lightingUpsampleDescriptorLayout },
                    1,
                    false,
                    false,
                    lightingPushHal)).VkPipeline;

                string gbufferSpv = "gbuffer_upsample.frag.spv";
                if (VulkanShaderCompiler.TryLoadShaderBytes(gbufferSpv, out _))
                {
                    DestroyGBufferUpsamplePipelines();
                    var gbufferFrag = VulkanShaderCompiler.LoadShaderBytes(gbufferSpv);
                    var gbufferPushHal = new[]
                    {
                        new Virtual3D.Graphics.PushConstantRangeDesc
                        {
                            Stages = Virtual3D.Graphics.ShaderStage.Fragment,
                            Offset = 0,
                            Size = (uint)sizeof(GBufferUpsamplePush)
                        }
                    };
                    _gbufferUpsamplePipeline = ((PipelineStateVK)CreateGraphicsPipeline(
                        vertCode, gbufferFrag, new[] { _gbufferUpsampleDescriptorLayout }, 1, false, false,
                        gbufferPushHal, writeAlpha: true, additiveBlend: false, colorFormat: Format.R16G16B16A16Sfloat)).VkPipeline;
                    _gbufferUpsampleDepthPipeline = ((PipelineStateVK)CreateGraphicsPipeline(
                        vertCode, gbufferFrag, new[] { _gbufferUpsampleDescriptorLayout }, 1, false, false,
                        gbufferPushHal, writeAlpha: false, additiveBlend: false, colorFormat: Format.R32Sfloat)).VkPipeline;
                    _gbufferUpsampleReady = _gbufferUpsamplePipeline.Handle != 0 && _gbufferUpsampleDepthPipeline.Handle != 0;
                }

                const int gbufferUpsampleSetCount = 2 * GBufferUpsamplePassesPerFrame;
                var gAllocLayouts = stackalloc DescriptorSetLayout[gbufferUpsampleSetCount];
                for (int i = 0; i < gbufferUpsampleSetCount; i++)
                    gAllocLayouts[i] = _gbufferUpsampleDescriptorLayout;
                var gAllocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = (uint)gbufferUpsampleSetCount, PSetLayouts = gAllocLayouts };
                fixed (DescriptorSet* gSets = _gbufferUpsampleDescriptorSets)
                    _vk.AllocateDescriptorSets(_device, &gAllocInfo, gSets);

                var lAllocLayouts = stackalloc DescriptorSetLayout[2] { _lightingUpsampleDescriptorLayout, _lightingUpsampleDescriptorLayout };
                var lAllocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2, PSetLayouts = lAllocLayouts };
                fixed (DescriptorSet* lSets = _lightingUpsampleDescriptorSets)
                    _vk.AllocateDescriptorSets(_device, &lAllocInfo, lSets);

                _halfResPipelinesReady = _lightingUpsamplePipeline.Handle != 0;
                if (_halfResPipelinesReady)
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[VulkanRaster] Half-res lighting upsample pipeline ready.");
                if (_gbufferUpsampleReady)
                    global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[VulkanRaster] Half-res G-buffer upsample pipelines ready.");
                else if (GameRenderer.HalfResResolve)
                    Console.WriteLine("[VulkanRaster] Half-res resolve disabled — gbuffer_upsample shader missing.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VulkanRaster] Half-res init failed — disabled: {ex.Message}");
                GameRenderer.HalfResShading = false;
            }
        }

        private static void CompileHalfResShaderIfNeeded(string shaderName)
        {
            // Dual-variant deferred SPVs are owned by EnsureDeferredLightClusteredSpvs —
            // never force-recompile them here (was glslang + overwrite lean on every half-res init).
            if (shaderName.Equals("deferred_light_clustered.frag", StringComparison.OrdinalIgnoreCase))
                return;

            string srcPath = Path.Combine(VulkanShaderCompiler.SHADER_DIR, shaderName);
            string spvPath = srcPath + ".spv";
            if (!File.Exists(srcPath))
                return;

            if (File.Exists(spvPath)
                && File.GetLastWriteTimeUtc(spvPath) >= File.GetLastWriteTimeUtc(srcPath))
                return;

            if (VulkanShaderCompiler.CompileShader(srcPath, spvPath, out var errors))
                VulkanShaderCompiler.ClearShaderPathCache();
            else if (!string.IsNullOrEmpty(errors))
                Console.WriteLine($"[VulkanRaster] Half-res shader compile failed ({shaderName}): {errors}");
        }

        private void RenderHalfResGBufferUpsample(CommandBuffer cmd)
        {
            if (!_gbufferUpsampleReady)
                return;

            int frameIdx = _frameIndex;
            var fullRes = new Vector2(_rt.RenderWidth, _rt.RenderHeight);
            var halfRes = new Vector2(_rt.HalfRenderWidth, _rt.HalfRenderHeight);

            // Barriers: C# always owns these, regardless of who records draws.
            var halfBarriers = stackalloc ImageMemoryBarrier[5];
            halfBarriers[0] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rt.HalfAlbedoImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            halfBarriers[1] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rt.HalfNormalImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            halfBarriers[2] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rt.HalfVelocityImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            halfBarriers[3] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rt.HalfLinearDepthImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            halfBarriers[4] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rt.HalfResolveColorImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            VulkanSync.SubmitBarriers(_vk, cmd, 0, 0, null, 0, null, 5, halfBarriers);

            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout, ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);

            var hwDepthLayout = ImageLayout.ShaderReadOnlyOptimal;

            // Descriptor set updates happen in C# (only image view handles cross to Rust).
            PrepareGBufferUpsampleDS(frameIdx, 0, _rt.HalfLinearDepthView, _rt.MainDepthView, hwDepthLayout, _rt.HalfNormalView);
            PrepareGBufferUpsampleDS(frameIdx, 1, _rt.HalfNormalView,      _rt.MainDepthView, hwDepthLayout, _rt.HalfNormalView);
            PrepareGBufferUpsampleDS(frameIdx, 2, _rt.HalfVelocityView,    _rt.MainDepthView, hwDepthLayout, _rt.HalfNormalView);
            PrepareGBufferUpsampleDS(frameIdx, 3, _rt.HalfResolveColorView,_rt.MainDepthView, hwDepthLayout, _rt.HalfNormalView);

            Pipeline DepthPipe(int sc) => sc == 1 ? _gbufferUpsampleDepthPipeline : _gbufferUpsamplePipeline;

            bool byRust = TryRecordGBufferUpsampleRust(cmd,
                _gbufferUpsampleDescriptorSets[GBufferUpsampleDescriptorIndex(frameIdx, 0)], DepthPipe(1), _rt.MainLinearDepthView, 1, 1, 2,
                _gbufferUpsampleDescriptorSets[GBufferUpsampleDescriptorIndex(frameIdx, 1)], DepthPipe(4), _rt.MainNormalView,       4, 1, 1,
                _gbufferUpsampleDescriptorSets[GBufferUpsampleDescriptorIndex(frameIdx, 2)], DepthPipe(4), _rt.MainVelocityView,     4, 1, 1,
                _gbufferUpsampleDescriptorSets[GBufferUpsampleDescriptorIndex(frameIdx, 3)], DepthPipe(4), _rt.RenderColorView,      4, 1, 1);

            if (!byRust)
            {
                // Fallback: C# records each pass individually (including the mid-pass barriers).
                RunGBufferUpsamplePass(cmd, frameIdx, 0, fullRes, halfRes, _rt.MainLinearDepthView, _rt.MainDepthView, hwDepthLayout, _rt.HalfNormalView, ImageLayout.General, _rt.HalfLinearDepthView, 1, 1, 2);
                InsertHalfResColorReadBarrier(cmd, _rt.MainLinearDepthImage);
                RunGBufferUpsamplePass(cmd, frameIdx, 1, fullRes, halfRes, _rt.MainNormalView,      _rt.MainDepthView, hwDepthLayout, _rt.HalfNormalView, ImageLayout.General, _rt.HalfNormalView,       4, 1, 1);
                InsertHalfResColorReadBarrier(cmd, _rt.MainNormalImage);
                RunGBufferUpsamplePass(cmd, frameIdx, 2, fullRes, halfRes, _rt.MainVelocityView,    _rt.MainDepthView, hwDepthLayout, _rt.HalfNormalView, ImageLayout.General, _rt.HalfVelocityView,     4, 1, 1);
                RunGBufferUpsamplePass(cmd, frameIdx, 3, fullRes, halfRes, _rt.RenderColorView,     _rt.MainDepthView, hwDepthLayout, _rt.HalfNormalView, ImageLayout.General, _rt.HalfResolveColorView, 4, 1, 1);
            }
            else
            {
                // Rust ran all 4 passes in one call; insert the two mid-pass read barriers C# would have done.
                InsertHalfResColorReadBarrier(cmd, _rt.MainLinearDepthImage);
                InsertHalfResColorReadBarrier(cmd, _rt.MainNormalImage);
            }

            var fullBarriers = stackalloc ImageMemoryBarrier[4];
            fullBarriers[0] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rt.MainNormalImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            fullBarriers[1] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rt.MainVelocityImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            fullBarriers[2] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rt.MainLinearDepthImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            fullBarriers[3] = new ImageMemoryBarrier { SType = StructureType.ImageMemoryBarrier, SrcAccessMask = AccessFlags.ColorAttachmentWriteBit, DstAccessMask = AccessFlags.ShaderReadBit, OldLayout = ImageLayout.General, NewLayout = ImageLayout.General, Image = _rt.RenderColorImage, SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1) };
            VulkanSync.SubmitBarriers(_vk, cmd, 0, 0, null, 0, null, 4, fullBarriers);
        }

        // Helper: update the descriptor set for one G-buffer upsample pass.
        private void PrepareGBufferUpsampleDS(int frameIdx, int passIdx,
            ImageView halfSource, ImageView depthGuide, ImageLayout depthLayout, ImageView normalGuide)
        {
            int dsIndex = GBufferUpsampleDescriptorIndex(frameIdx, passIdx);
            var halfSample   = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = halfSource,   ImageLayout = ImageLayout.General };
            var depthGuideII = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = depthGuide,   ImageLayout = depthLayout };
            var normalGuideII = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = normalGuide, ImageLayout = ImageLayout.General };
            var writes = stackalloc WriteDescriptorSet[3];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _gbufferUpsampleDescriptorSets[dsIndex], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &halfSample };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _gbufferUpsampleDescriptorSets[dsIndex], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &depthGuideII };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _gbufferUpsampleDescriptorSets[dsIndex], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &normalGuideII };
            UpdateDeferredDescriptorSet(_gbufferUpsampleDescriptorSets[dsIndex], new ReadOnlySpan<WriteDescriptorSet>(writes, 3));
        }

        private void InsertHalfResColorReadBarrier(CommandBuffer cmd, Image image)
        {
            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            VulkanSync.SubmitBarriers(_vk, cmd, 0, 0, null, 0, null, 1, &barrier);
        }

        private void RunGBufferUpsamplePass(CommandBuffer cmd, int frameIdx, int passIdx, Vector2 fullRes, Vector2 halfRes, ImageView outputView, ImageView depthGuideView, ImageLayout depthGuideLayout, ImageView normalGuideView, ImageLayout normalGuideLayout, ImageView halfSourceView, int sampleComponents, int depthGuideScale, int normalGuideScale)
        {
            int dsIndex = GBufferUpsampleDescriptorIndex(frameIdx, passIdx);
            var halfSample = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = halfSourceView, ImageLayout = ImageLayout.General };
            var depthGuide = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = depthGuideView, ImageLayout = depthGuideLayout };
            var normalGuide = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = normalGuideView, ImageLayout = normalGuideLayout };
            var writes = stackalloc WriteDescriptorSet[3];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _gbufferUpsampleDescriptorSets[dsIndex], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &halfSample };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _gbufferUpsampleDescriptorSets[dsIndex], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &depthGuide };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _gbufferUpsampleDescriptorSets[dsIndex], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &normalGuide };
            UpdateDeferredDescriptorSet(_gbufferUpsampleDescriptorSets[dsIndex], new ReadOnlySpan<WriteDescriptorSet>(writes, 3));

            var attachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = outputView,
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.Clear,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = new ClearValue { Color = new ClearColorValue(0, 0, 0, 0) }
            };
            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &attachment
            };

            Hal(cmd).BeginRenderingRaw(&renderingInfo);
            var pipeline = sampleComponents == 1 ? _gbufferUpsampleDepthPipeline : _gbufferUpsamplePipeline;
            Hal(cmd).BindPipelineRaw(PipelineBindPoint.Graphics, pipeline);
            var viewport = new Viewport(0, (float)_rt.RenderHeight, (float)_rt.RenderWidth, -(float)_rt.RenderHeight, 0, 1);
            Hal(cmd).SetViewportRaw(0, 1, &viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
            Hal(cmd).SetScissorRaw(0, 1, &scissor);

            var ds = _gbufferUpsampleDescriptorSets[dsIndex];
            Hal(cmd).BindDescriptorSetsRaw(PipelineBindPoint.Graphics, _gbufferUpsampleLayout, 0, 1, &ds);
            var push = stackalloc GBufferUpsamplePush[1];
            push[0] = new GBufferUpsamplePush
            {
                FullResolution = fullRes,
                HalfResolution = halfRes,
                SampleComponents = sampleComponents,
                DepthGuideScale = depthGuideScale,
                NormalGuideScale = normalGuideScale
            };
            Hal(cmd).PushConstantsRaw(_gbufferUpsampleLayout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(GBufferUpsamplePush), push);
            Hal(cmd).DrawRaw(3, 1, 0, 0);
            Hal(cmd).EndRendering();
        }

        private void RenderHalfResLightingUpsample(CommandBuffer cmd)
        {
            if (!_halfResPipelinesReady)
                return;

            int frameIdx = _frameIndex;

            // Barrier: always C#.
            var litBarrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = _rt.HalfLitImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            VulkanSync.SubmitBarriers(_vk, cmd, 0, 0, null, 0, null, 1, &litBarrier);

            // Descriptor set update: always C#.
            var halfLit   = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = _rt.HalfLitView,   ImageLayout = ImageLayout.General };
            var fullDepth = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = _rt.MainDepthView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            var fullNormal = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = _rt.MainNormalView, ImageLayout = ImageLayout.General };
            var writes = stackalloc WriteDescriptorSet[3];
            writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _lightingUpsampleDescriptorSets[frameIdx], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &halfLit };
            writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _lightingUpsampleDescriptorSets[frameIdx], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &fullDepth };
            writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _lightingUpsampleDescriptorSets[frameIdx], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &fullNormal };
            UpdateDeferredDescriptorSet(_lightingUpsampleDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(writes, 3));

            var ds = _lightingUpsampleDescriptorSets[frameIdx];

            // Draw: Rust or C# fallback.
            if (!TryRecordLightingUpsampleRust(cmd, ds))
            {
                var attachment = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = _rt.RenderColorView,
                    ImageLayout = ImageLayout.General,
                    LoadOp = AttachmentLoadOp.Load,
                    StoreOp = AttachmentStoreOp.Store
                };
                var renderingInfo = new RenderingInfo
                {
                    SType = StructureType.RenderingInfo,
                    RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                    LayerCount = 1,
                    ColorAttachmentCount = 1,
                    PColorAttachments = &attachment
                };

                Hal(cmd).BeginRenderingRaw(&renderingInfo);
                Hal(cmd).BindPipelineRaw(PipelineBindPoint.Graphics, _lightingUpsamplePipeline);
                var viewport = new Viewport(0, (float)_rt.RenderHeight, (float)_rt.RenderWidth, -(float)_rt.RenderHeight, 0, 1);
                Hal(cmd).SetViewportRaw(0, 1, &viewport);
                var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
                Hal(cmd).SetScissorRaw(0, 1, &scissor);
                Hal(cmd).BindDescriptorSetsRaw(PipelineBindPoint.Graphics, _lightingUpsampleLayout, 0, 1, &ds);
                var push = stackalloc LightingUpsamplePush[1];
                push[0] = new LightingUpsamplePush
                {
                    FullResolution = new Vector2(_rt.RenderWidth, _rt.RenderHeight),
                    HalfResolution = new Vector2(_rt.HalfRenderWidth, _rt.HalfRenderHeight)
                };
                Hal(cmd).PushConstantsRaw(_lightingUpsampleLayout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(LightingUpsamplePush), push);
                Hal(cmd).DrawRaw(3, 1, 0, 0);
                Hal(cmd).EndRendering();
            }
        }
    }
}
