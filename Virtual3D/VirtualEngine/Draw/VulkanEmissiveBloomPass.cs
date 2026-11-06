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
        private Pipeline _bloomPrefilterPipeline;
        private Pipeline _bloomBlurPipeline;
        private Pipeline _bloomCompositePipeline;
        private Pipeline _bloomCompositeReplacePipeline;
        private PipelineLayout _bloomPrefilterLayout;
        private PipelineLayout _bloomBlurLayout;
        private PipelineLayout _bloomCompositeLayout;
        private DescriptorSetLayout _bloomPrefilterDescriptorLayout;
        private DescriptorSetLayout _bloomBlurDescriptorLayout;
        private DescriptorSetLayout _bloomCompositeDescriptorLayout;
        private DescriptorSet[] _bloomPrefilterDescriptorSets = new DescriptorSet[2];
        private DescriptorSet[] _bloomBlurHorizDescriptorSets = new DescriptorSet[2];
        private DescriptorSet[] _bloomBlurVertDescriptorSets = new DescriptorSet[2];
        private DescriptorSet[] _bloomCompositeDescriptorSets = new DescriptorSet[2];
        private bool _bloomPipelinesReady;

        [StructLayout(LayoutKind.Sequential)]
        private struct BloomPrefilterPush
        {
            public Vector2 SrcFullResolution;
            public float Boost;
            public float Threshold;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BloomBlurPush
        {
            public int Width;
            public int Height;
            public int Horizontal;
            public float Radius;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BloomCompositePush
        {
            public Vector2 Resolution;
            public float Intensity;
            public float Pad0;
        }

        private void InitEmissiveBloomPipelines()
        {
            var prefilterBinding = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
            var prefilterLayoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 1, PBindings = &prefilterBinding };
            if (_vk.CreateDescriptorSetLayout(_device, &prefilterLayoutInfo, null, out _bloomPrefilterDescriptorLayout) != Result.Success)
            {
                Console.WriteLine("[VulkanRaster] Emissive bloom: failed to create prefilter descriptor layout.");
                return;
            }

            var blurBindings = stackalloc DescriptorSetLayoutBinding[2];
            blurBindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            blurBindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            var blurLayoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 2, PBindings = blurBindings };
            if (_vk.CreateDescriptorSetLayout(_device, &blurLayoutInfo, null, out _bloomBlurDescriptorLayout) != Result.Success)
            {
                Console.WriteLine("[VulkanRaster] Emissive bloom: failed to create blur descriptor layout.");
                return;
            }

            var compositeBinding = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
            var compositeLayoutInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 1, PBindings = &compositeBinding };
            if (_vk.CreateDescriptorSetLayout(_device, &compositeLayoutInfo, null, out _bloomCompositeDescriptorLayout) != Result.Success)
            {
                Console.WriteLine("[VulkanRaster] Emissive bloom: failed to create composite descriptor layout.");
                return;
            }

            var prefilterPush = new PushConstantRange { StageFlags = ShaderStageFlags.FragmentBit, Offset = 0, Size = (uint)sizeof(BloomPrefilterPush) };
            var prefilterLayoutPtr = stackalloc DescriptorSetLayout[1] { _bloomPrefilterDescriptorLayout };
            var prefilterPipeInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = prefilterLayoutPtr, PushConstantRangeCount = 1, PPushConstantRanges = &prefilterPush };
            if (_vk.CreatePipelineLayout(_device, &prefilterPipeInfo, null, out _bloomPrefilterLayout) != Result.Success)
            {
                Console.WriteLine("[VulkanRaster] Emissive bloom: failed to create prefilter pipeline layout.");
                return;
            }

            var blurPush = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = (uint)sizeof(BloomBlurPush) };
            var blurLayoutPtr = stackalloc DescriptorSetLayout[1] { _bloomBlurDescriptorLayout };
            var blurPipeInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = blurLayoutPtr, PushConstantRangeCount = 1, PPushConstantRanges = &blurPush };
            if (_vk.CreatePipelineLayout(_device, &blurPipeInfo, null, out _bloomBlurLayout) != Result.Success)
            {
                Console.WriteLine("[VulkanRaster] Emissive bloom: failed to create blur pipeline layout.");
                return;
            }

            var compositePush = new PushConstantRange { StageFlags = ShaderStageFlags.FragmentBit, Offset = 0, Size = (uint)sizeof(BloomCompositePush) };
            var compositeLayoutPtr = stackalloc DescriptorSetLayout[1] { _bloomCompositeDescriptorLayout };
            var compositePipeInfo = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = compositeLayoutPtr, PushConstantRangeCount = 1, PPushConstantRanges = &compositePush };
            if (_vk.CreatePipelineLayout(_device, &compositePipeInfo, null, out _bloomCompositeLayout) != Result.Success)
            {
                Console.WriteLine("[VulkanRaster] Emissive bloom: failed to create composite pipeline layout.");
                return;
            }

            try
            {
                CompileBloomShaderIfNeeded("bloom_prefilter.frag");
                CompileBloomShaderIfNeeded("bloom_blur.comp");
                CompileBloomShaderIfNeeded("bloom_composite.frag");

                string prefilterSpv = "bloom_prefilter.frag.spv";
                string blurSpv = "bloom_blur.comp.spv";
                string compositeSpv = "bloom_composite.frag.spv";
                if (!VulkanShaderCompiler.TryLoadShaderBytes(prefilterSpv, out _)
                    || !VulkanShaderCompiler.TryLoadShaderBytes(blurSpv, out _)
                    || !VulkanShaderCompiler.TryLoadShaderBytes(compositeSpv, out _))
                {
                    Console.WriteLine("[VulkanRaster] Emissive bloom: missing shaders — bloom disabled.");
                    Renderer.EnableEmissiveBloom = false;
                    return;
                }

                var bloomPrefilterPush = new[]
                {
                    new Virtual3D.Graphics.PushConstantRangeDesc
                    {
                        Stages = Virtual3D.Graphics.ShaderStage.Fragment,
                        Offset = 0,
                        Size = (uint)sizeof(BloomPrefilterPush)
                    }
                };
                var bloomBlurPush = new[]
                {
                    new Virtual3D.Graphics.PushConstantRangeDesc
                    {
                        Stages = Virtual3D.Graphics.ShaderStage.Compute,
                        Offset = 0,
                        Size = (uint)sizeof(BloomBlurPush)
                    }
                };
                var bloomCompositePush = new[]
                {
                    new Virtual3D.Graphics.PushConstantRangeDesc
                    {
                        Stages = Virtual3D.Graphics.ShaderStage.Fragment,
                        Offset = 0,
                        Size = (uint)sizeof(BloomCompositePush)
                    }
                };

                byte[] fullscreenVert = VulkanShaderCompiler.LoadShaderBytes("fullscreen.vert.spv");

                _bloomPrefilterPipeline = ((PipelineStateVK)CreateGraphicsPipeline(
                    fullscreenVert,
                    VulkanShaderCompiler.LoadShaderBytes(prefilterSpv),
                    new[] { _bloomPrefilterDescriptorLayout },
                    1,
                    false,
                    false,
                    bloomPrefilterPush)).VkPipeline;
                _bloomBlurPipeline = ((PipelineStateVK)CreateComputePipeline(
                    VulkanShaderCompiler.LoadShaderBytes(blurSpv),
                    new[] { _bloomBlurDescriptorLayout },
                    bloomBlurPush)).VkPipeline;
                _bloomCompositePipeline = ((PipelineStateVK)CreateGraphicsPipeline(
                    fullscreenVert,
                    VulkanShaderCompiler.LoadShaderBytes(compositeSpv),
                    new[] { _bloomCompositeDescriptorLayout },
                    1,
                    false,
                    false,
                    bloomCompositePush)).VkPipeline;
                _bloomCompositeReplacePipeline = ((PipelineStateVK)CreateGraphicsPipeline(
                    fullscreenVert,
                    VulkanShaderCompiler.LoadShaderBytes(compositeSpv),
                    new[] { _bloomCompositeDescriptorLayout },
                    1,
                    false,
                    false,
                    bloomCompositePush,
                    additiveBlend: false)).VkPipeline;

                if (_bloomPrefilterPipeline.Handle == 0 || _bloomBlurPipeline.Handle == 0 || _bloomCompositePipeline.Handle == 0 || _bloomCompositeReplacePipeline.Handle == 0)
                {
                    Console.WriteLine("[VulkanRaster] Emissive bloom: failed to create pipelines — bloom disabled.");
                    Renderer.EnableEmissiveBloom = false;
                    return;
                }

                var allocInfo = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _descriptorPool, DescriptorSetCount = 2 };

                var prefilterDsLayouts = stackalloc DescriptorSetLayout[2] { _bloomPrefilterDescriptorLayout, _bloomPrefilterDescriptorLayout };
                allocInfo.PSetLayouts = prefilterDsLayouts;
                Result prefilterAlloc;
                fixed (DescriptorSet* pPrefilter = _bloomPrefilterDescriptorSets)
                    prefilterAlloc = _vk.AllocateDescriptorSets(_device, &allocInfo, pPrefilter);

                var blurHorizDsLayouts = stackalloc DescriptorSetLayout[2] { _bloomBlurDescriptorLayout, _bloomBlurDescriptorLayout };
                allocInfo.PSetLayouts = blurHorizDsLayouts;
                Result blurHorizAlloc;
                fixed (DescriptorSet* pBlurHoriz = _bloomBlurHorizDescriptorSets)
                    blurHorizAlloc = _vk.AllocateDescriptorSets(_device, &allocInfo, pBlurHoriz);

                var blurVertDsLayouts = stackalloc DescriptorSetLayout[2] { _bloomBlurDescriptorLayout, _bloomBlurDescriptorLayout };
                allocInfo.PSetLayouts = blurVertDsLayouts;
                Result blurVertAlloc;
                fixed (DescriptorSet* pBlurVert = _bloomBlurVertDescriptorSets)
                    blurVertAlloc = _vk.AllocateDescriptorSets(_device, &allocInfo, pBlurVert);

                var compositeDsLayouts = stackalloc DescriptorSetLayout[2] { _bloomCompositeDescriptorLayout, _bloomCompositeDescriptorLayout };
                allocInfo.PSetLayouts = compositeDsLayouts;
                Result compositeAlloc;
                fixed (DescriptorSet* pComposite = _bloomCompositeDescriptorSets)
                    compositeAlloc = _vk.AllocateDescriptorSets(_device, &allocInfo, pComposite);

                if (prefilterAlloc != Result.Success || blurHorizAlloc != Result.Success
                    || blurVertAlloc != Result.Success || compositeAlloc != Result.Success
                    || _bloomBlurHorizDescriptorSets[0].Handle == 0 || _bloomBlurHorizDescriptorSets[1].Handle == 0
                    || _bloomBlurVertDescriptorSets[0].Handle == 0 || _bloomBlurVertDescriptorSets[1].Handle == 0)
                {
                    Console.WriteLine($"[VulkanRaster] Emissive bloom: descriptor alloc failed (prefilter={prefilterAlloc}, blurH={blurHorizAlloc}, blurV={blurVertAlloc}, composite={compositeAlloc}) — bloom disabled.");
                    Renderer.EnableEmissiveBloom = false;
                    Array.Clear(_bloomPrefilterDescriptorSets);
                    Array.Clear(_bloomBlurHorizDescriptorSets);
                    Array.Clear(_bloomBlurVertDescriptorSets);
                    Array.Clear(_bloomCompositeDescriptorSets);
                    return;
                }

                _bloomPipelinesReady = true;
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[VulkanRaster] Emissive bloom: prefilter + separable blur + composite.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VulkanRaster] Emissive bloom init failed — bloom disabled: {ex.Message}");
                Renderer.EnableEmissiveBloom = false;
            }
        }

        private static void CompileBloomShaderIfNeeded(string shaderName)
        {
            string srcPath = Path.Combine(VulkanShaderCompiler.SHADER_DIR, shaderName);
            string spvPath = srcPath + ".spv";
            if (!File.Exists(srcPath))
                return;

            if (VulkanShaderCompiler.CompileShader(srcPath, spvPath, out var errors))
                VulkanShaderCompiler.ClearShaderPathCache();
            else if (!string.IsNullOrEmpty(errors))
                Console.WriteLine($"[VulkanRaster] Emissive bloom shader compile failed ({shaderName}): {errors}");
        }

        /// <summary>
        /// Final HDR present target. After hybrid compose, that is HybridHdr; otherwise RenderColor.
        /// Bloom must composite onto this after sky/water so those passes cannot wipe the halo.
        /// </summary>
        private (Image Image, ImageView View) GetBloomColorTarget()
        {
            if (_rt.LastOutputIsHybrid && _rt.HybridHdrImage.Handle != 0)
                return (_rt.HybridHdrImage, _rt.HybridHdrView);
            return (_rt.RenderColorImage, _rt.RenderColorView);
        }

        /// <summary>
        /// True when HybridHdr is the present source (Full-RT and/or RT water). Full-RT has no
        /// raster underlay, so any Raytraced node requires the hybrid present path.
        /// </summary>
        private bool ShouldDeferBloomCompositeToHybrid()
        {
            var gr = GameRenderer.Current;
            if (gr == null || gr.SkipRaytracePass || _rt.HybridHdrImage.Handle == 0)
                return false;
            return gr.HasAnyRTNodes || WantsRtWater || _rt.HasRtPresentFailure;
        }

        /// <summary>
        /// Additive bloom onto the present HDR target (RenderColor or HybridHdr).
        /// Call after sky/water — or after hybrid compose + RT water when deferred.
        /// </summary>
        /// <param name="frameIdx">Raster/RT frame slot (0/1). When &lt; 0, uses the raster manager slot.</param>
        internal void RenderBloomCompositeForPresent(CommandBuffer cmd, int frameIdx = -1)
        {
            if (!ShouldRunEmissiveBloom() || !_bloomPipelinesReady)
                return;
            // Never record bloom into the RT CB while TraceRays is suspended (StopPlay / reload) —
            // HybridHdr / bloom mips may be mid-recreate and BeginRendering then DeviceLost.
            if (_rt.IsTraceSuspendedForReload)
                return;
            if (_rt.GetBloomMipView(0).Handle == 0)
                return;
            RenderBloomCompositePass(cmd, frameIdx);
        }

        /// <summary>
        /// Capture resolve emissive into bloom mip0 (before deferred overwrites RenderColor),
        /// then separable-blur for a soft halo.
        /// </summary>
        private void RenderBloomPrefilterAndBlurPass(CommandBuffer cmd)
        {
            if (!_bloomPipelinesReady || !ShouldRunEmissiveBloom() || _bloomPrefilterPipeline.Handle == 0 || _bloomBlurPipeline.Handle == 0)
                return;

            int frameIdx = _frameIndex;
            var (bloomW, bloomH) = _rt.GetBloomMipSize(0);
            if (bloomW <= 0 || bloomH <= 0)
                return;

            InsertBloomBarrier(cmd, _rt.RenderColorImage, AccessFlags.ColorAttachmentWriteBit, AccessFlags.ShaderReadBit);

            var srcSample = new DescriptorImageInfo
            {
                Sampler = _rt.BloomSampler,
                ImageView = _rt.RenderColorView,
                ImageLayout = ImageLayout.General
            };
            var prefilterWrite = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _bloomPrefilterDescriptorSets[frameIdx],
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &srcSample
            };
            UpdateDeferredDescriptorSet(_bloomPrefilterDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(&prefilterWrite, 1));

            var clearValue = new ClearValue { Color = new ClearColorValue(0, 0, 0, 0) };
            var bloomAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _rt.GetBloomMipView(0),
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.Clear,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = clearValue
            };
            var prefilterRendering = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)bloomW, (uint)bloomH)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &bloomAttachment
            };

            Hal(cmd).BeginRenderingRaw(&prefilterRendering);
            Hal(cmd).BindPipelineRaw(PipelineBindPoint.Graphics, _bloomPrefilterPipeline);

            var halfViewport = new Viewport(0, (float)bloomH, (float)bloomW, -(float)bloomH, 0, 1);
            Hal(cmd).SetViewportRaw(0, 1, &halfViewport);
            var halfScissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)bloomW, (uint)bloomH));
            Hal(cmd).SetScissorRaw(0, 1, &halfScissor);

            var prefilterDs = _bloomPrefilterDescriptorSets[frameIdx];
            Hal(cmd).BindDescriptorSetsRaw(PipelineBindPoint.Graphics, _bloomPrefilterLayout, 0, 1, &prefilterDs);
            var prefilterPush = stackalloc BloomPrefilterPush[1];
            prefilterPush[0] = new BloomPrefilterPush
            {
                SrcFullResolution = new Vector2(_rt.RenderWidth, _rt.RenderHeight),
                Boost = Renderer.EmissiveBloomBoost,
                Threshold = Renderer.EmissiveBloomThreshold
            };
            Hal(cmd).PushConstantsRaw(_bloomPrefilterLayout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(BloomPrefilterPush), prefilterPush);
            Hal(cmd).DrawRaw(3, 1, 0, 0);
            Hal(cmd).EndRendering();

            InsertBloomBarrier(cmd, _rt.GetBloomMipImage(0), AccessFlags.ColorAttachmentWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);

            RenderBloomBlurPass(cmd, frameIdx, bloomW, bloomH);
        }

        /// <returns>True when blur descriptors were written (or bloom is permanently unavailable).</returns>
        private bool TryUpdateBloomBlurDescriptorSets(int frameIdx)
        {
            if (!_bloomPipelinesReady)
                return true;

            var horizSet = _bloomBlurHorizDescriptorSets[frameIdx];
            var vertSet = _bloomBlurVertDescriptorSets[frameIdx];
            if (horizSet.Handle == 0 || vertSet.Handle == 0)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRaster] Bloom blur: descriptor set handle is 0 (frame={frameIdx}) — skipping update.");
                _bloomPipelinesReady = false;
                Renderer.EnableEmissiveBloom = false;
                return true;
            }

            var mip0 = _rt.GetBloomMipView(0);
            var temp = _rt.BloomTempView;
            if (mip0.Handle == 0 || temp.Handle == 0)
                return false;

            var horizSrc = new DescriptorImageInfo { ImageView = mip0, ImageLayout = ImageLayout.General };
            var horizDst = new DescriptorImageInfo { ImageView = temp, ImageLayout = ImageLayout.General };
            var horizWrites = stackalloc WriteDescriptorSet[2];
            horizWrites[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = horizSet, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &horizSrc };
            horizWrites[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = horizSet, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &horizDst };
            UpdateDeferredDescriptorSet(horizSet, new ReadOnlySpan<WriteDescriptorSet>(horizWrites, 2));

            var vertSrc = new DescriptorImageInfo { ImageView = temp, ImageLayout = ImageLayout.General };
            var vertDst = new DescriptorImageInfo { ImageView = mip0, ImageLayout = ImageLayout.General };
            var vertWrites = stackalloc WriteDescriptorSet[2];
            vertWrites[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = vertSet, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &vertSrc };
            vertWrites[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = vertSet, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &vertDst };
            UpdateDeferredDescriptorSet(vertSet, new ReadOnlySpan<WriteDescriptorSet>(vertWrites, 2));
            return true;
        }

        private void UpdateBloomBlurDescriptorSets(int frameIdx) => TryUpdateBloomBlurDescriptorSets(frameIdx);

        private void RenderBloomBlurPass(CommandBuffer cmd, int frameIdx, int bloomW, int bloomH)
        {
            float blurRadius = Math.Clamp(Renderer.EmissiveBloomBlurRadius, 1f, 8f);
            int blurIterations = Math.Clamp(Renderer.EmissiveBloomBlurPasses, 1, 6);

            var horizDs = _bloomBlurHorizDescriptorSets[frameIdx];
            var vertDs = _bloomBlurVertDescriptorSets[frameIdx];
            var blurPush = stackalloc BloomBlurPush[1];

            Hal(cmd).BindPipelineRaw(PipelineBindPoint.Compute, _bloomBlurPipeline);

            for (int iter = 0; iter < blurIterations; iter++)
            {
                blurPush[0] = new BloomBlurPush { Width = bloomW, Height = bloomH, Horizontal = 1, Radius = blurRadius };
                Hal(cmd).BindDescriptorSetsRaw(PipelineBindPoint.Compute, _bloomBlurLayout, 0, 1, &horizDs);
                Hal(cmd).PushConstantsRaw(_bloomBlurLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(BloomBlurPush), blurPush);
                Hal(cmd).DispatchRaw(((uint)bloomW + 7) / 8, ((uint)bloomH + 7) / 8, 1);
                InsertBloomBarrier(cmd, _rt.BloomTempImage, AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);

                blurPush[0] = new BloomBlurPush { Width = bloomW, Height = bloomH, Horizontal = 0, Radius = blurRadius };
                Hal(cmd).BindDescriptorSetsRaw(PipelineBindPoint.Compute, _bloomBlurLayout, 0, 1, &vertDs);
                Hal(cmd).PushConstantsRaw(_bloomBlurLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(BloomBlurPush), blurPush);
                Hal(cmd).DispatchRaw(((uint)bloomW + 7) / 8, ((uint)bloomH + 7) / 8, 1);
                InsertBloomBarrier(cmd, _rt.GetBloomMipImage(0), AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
            }

            InsertBloomBarrier(cmd, _rt.GetBloomMipImage(0), AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit);
        }

        /// <summary>
        /// Add blurred emissive bloom onto the deferred-lit scene.
        /// </summary>
        private void RenderBloomCompositePass(CommandBuffer cmd, int frameIdx = -1)
        {
            if (!_bloomPipelinesReady || !ShouldRunEmissiveBloom() || _bloomCompositePipeline.Handle == 0)
                return;

            if (frameIdx < 0)
                frameIdx = _frameIndex;
            frameIdx &= 1;

            var (colorImage, colorView) = GetBloomColorTarget();
            if (colorImage.Handle == 0 || colorView.Handle == 0 || _rt.GetBloomMipView(0).Handle == 0)
                return;

            // Hybrid compose is compute (ShaderWrite); RT water / sky are color attachments.
            // BeginRendering without this barrier races the prior write → DeviceLost (esp. StopPlay).
            InsertBloomBarrier(
                cmd,
                colorImage,
                AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderReadBit,
                AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit);

            if (Renderer.EmissiveBloomDebugSolidGreen)
            {
                var greenClear = new ClearValue { Color = new ClearColorValue(0, 1, 0, 1) };
                var greenAttachment = new RenderingAttachmentInfo
                {
                    SType = StructureType.RenderingAttachmentInfo,
                    ImageView = colorView,
                    ImageLayout = ImageLayout.General,
                    LoadOp = AttachmentLoadOp.Clear,
                    StoreOp = AttachmentStoreOp.Store,
                    ClearValue = greenClear
                };
                var greenInfo = new RenderingInfo
                {
                    SType = StructureType.RenderingInfo,
                    RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                    LayerCount = 1,
                    ColorAttachmentCount = 1,
                    PColorAttachments = &greenAttachment
                };
                Hal(cmd).BeginRenderingRaw(&greenInfo);
                Hal(cmd).EndRendering();
                InsertBloomBarrier(cmd, colorImage, AccessFlags.ColorAttachmentWriteBit, AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderReadBit);
                return;
            }

            var bloomSample = new DescriptorImageInfo
            {
                Sampler = _rt.BloomSampler,
                ImageView = _rt.GetBloomMipView(0),
                ImageLayout = ImageLayout.General
            };
            var compositeWrite = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _bloomCompositeDescriptorSets[frameIdx],
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &bloomSample
            };
            UpdateDeferredDescriptorSet(_bloomCompositeDescriptorSets[frameIdx], new ReadOnlySpan<WriteDescriptorSet>(&compositeWrite, 1));

            bool bloomOnly = Renderer.EmissiveBloomDebugShowBloomOnly;
            var clearValue = new ClearValue { Color = new ClearColorValue(0, 0, 0, 0) };
            var colorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = colorView,
                ImageLayout = ImageLayout.General,
                LoadOp = bloomOnly ? AttachmentLoadOp.Clear : AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = clearValue
            };

            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &colorAttachment
            };

            Hal(cmd).BeginRenderingRaw(&renderingInfo);
            Hal(cmd).BindPipelineRaw(PipelineBindPoint.Graphics, bloomOnly ? _bloomCompositeReplacePipeline : _bloomCompositePipeline);

            var viewport = new Viewport(0, (float)_rt.RenderHeight, (float)_rt.RenderWidth, -(float)_rt.RenderHeight, 0, 1);
            Hal(cmd).SetViewportRaw(0, 1, &viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
            Hal(cmd).SetScissorRaw(0, 1, &scissor);

            var compositeDs = _bloomCompositeDescriptorSets[frameIdx];
            Hal(cmd).BindDescriptorSetsRaw(PipelineBindPoint.Graphics, _bloomCompositeLayout, 0, 1, &compositeDs);

            var compositePush = stackalloc BloomCompositePush[1];
            compositePush[0] = new BloomCompositePush
            {
                Resolution = new Vector2(_rt.RenderWidth, _rt.RenderHeight),
                Intensity = Renderer.EmissiveBloomIntensity
            };
            Hal(cmd).PushConstantsRaw(_bloomCompositeLayout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(BloomCompositePush), compositePush);
            Hal(cmd).DrawRaw(3, 1, 0, 0);
            Hal(cmd).EndRendering();

            InsertBloomBarrier(cmd, colorImage, AccessFlags.ColorAttachmentWriteBit, AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderReadBit);
        }

        private void InsertBloomBarrier(CommandBuffer cmd, Image image, AccessFlags srcAccess, AccessFlags dstAccess)
        {
            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = srcAccess,
                DstAccessMask = dstAccess,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            VulkanSync.SubmitBarriers(_vk, cmd, 0, 0, null, 0, null, 1, &barrier);
        }

        private void DestroyEmissiveBloomResources()
        {
            _bloomPipelinesReady = false;
            Array.Clear(_bloomPrefilterDescriptorSets);
            Array.Clear(_bloomBlurHorizDescriptorSets);
            Array.Clear(_bloomBlurVertDescriptorSets);
            Array.Clear(_bloomCompositeDescriptorSets);
            if (_bloomPrefilterPipeline.Handle != 0) _vk.DestroyPipeline(_device, _bloomPrefilterPipeline, null);
            if (_bloomBlurPipeline.Handle != 0) _vk.DestroyPipeline(_device, _bloomBlurPipeline, null);
            if (_bloomCompositePipeline.Handle != 0) _vk.DestroyPipeline(_device, _bloomCompositePipeline, null);
            if (_bloomCompositeReplacePipeline.Handle != 0) _vk.DestroyPipeline(_device, _bloomCompositeReplacePipeline, null);
            if (_bloomPrefilterLayout.Handle != 0) _vk.DestroyPipelineLayout(_device, _bloomPrefilterLayout, null);
            if (_bloomBlurLayout.Handle != 0) _vk.DestroyPipelineLayout(_device, _bloomBlurLayout, null);
            if (_bloomCompositeLayout.Handle != 0) _vk.DestroyPipelineLayout(_device, _bloomCompositeLayout, null);
            if (_bloomPrefilterDescriptorLayout.Handle != 0) _vk.DestroyDescriptorSetLayout(_device, _bloomPrefilterDescriptorLayout, null);
            if (_bloomBlurDescriptorLayout.Handle != 0) _vk.DestroyDescriptorSetLayout(_device, _bloomBlurDescriptorLayout, null);
            if (_bloomCompositeDescriptorLayout.Handle != 0) _vk.DestroyDescriptorSetLayout(_device, _bloomCompositeDescriptorLayout, null);
            _bloomPrefilterPipeline = default;
            _bloomBlurPipeline = default;
            _bloomCompositePipeline = default;
            _bloomCompositeReplacePipeline = default;
            _bloomPrefilterLayout = default;
            _bloomBlurLayout = default;
            _bloomCompositeLayout = default;
            _bloomPrefilterDescriptorLayout = default;
            _bloomBlurDescriptorLayout = default;
            _bloomCompositeDescriptorLayout = default;
        }
    }
}
