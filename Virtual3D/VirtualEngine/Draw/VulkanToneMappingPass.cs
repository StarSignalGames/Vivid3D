using System;
using System.IO;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Graphics.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Converts the scene-linear HDR raster target to the SDR UI target. Skybox stays
    /// in HDR; editor gizmos are drawn afterward onto MainSdrColorImage so axis colors
    /// are not washed out by ACES.
    /// </summary>
    public unsafe partial class VulkanRasterManager
    {
        private Pipeline _toneMapPipeline;
        private PipelineLayout _toneMapLayout;
        private DescriptorSetLayout _toneMapDescriptorLayout;
        // Raster and post-process command buffers are recorded before either is submitted.
        // They require distinct descriptor sets per frame slot.
        private readonly DescriptorSet[] _toneMapDescriptorSets = new DescriptorSet[4];
        private bool _toneMapReady;
        private Format _toneMapPresentFormat = Format.R8G8B8A8Unorm;

        [StructLayout(LayoutKind.Sequential)]
        private struct ToneMapPush
        {
            public float Exposure;
            public float Contrast;
            public float Saturation;
            public float OutputMode;
            public float PaperWhite;
            public float MaxNits;
            /// <summary>1 = ACES film (ACES Tone Mapping PP); 0 = linear HDR→present resolve.</summary>
            public float ApplyAces;
            public float Pad2;
        }

        private void EnsureToneMapPipelineForPresentFormat()
        {
            Format want = HdrDisplay.PresentColorFormat;
            if (_toneMapReady && _toneMapPresentFormat == want && _toneMapPipeline.Handle != 0)
                return;
            DestroyToneMapResources();
            InitToneMapPipeline();
        }

        private void InitToneMapPipeline()
        {
            try
            {
                Format presentFormat = HdrDisplay.PresentColorFormat;
                var binding = new DescriptorSetLayoutBinding
                {
                    Binding = 0,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.FragmentBit
                };
                var descriptorInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = 1,
                    PBindings = &binding
                };
                if (_vk.CreateDescriptorSetLayout(_device, &descriptorInfo, null, out _toneMapDescriptorLayout) != Result.Success)
                    return;

                var pushRange = new PushConstantRange
                {
                    StageFlags = ShaderStageFlags.FragmentBit,
                    Offset = 0,
                    Size = (uint)sizeof(ToneMapPush)
                };
                var layouts = stackalloc DescriptorSetLayout[1] { _toneMapDescriptorLayout };
                var layoutInfo = new PipelineLayoutCreateInfo
                {
                    SType = StructureType.PipelineLayoutCreateInfo,
                    SetLayoutCount = 1,
                    PSetLayouts = layouts,
                    PushConstantRangeCount = 1,
                    PPushConstantRanges = &pushRange
                };
                if (_vk.CreatePipelineLayout(_device, &layoutInfo, null, out _toneMapLayout) != Result.Success)
                    return;

                string source = Path.Combine(VulkanShaderCompiler.SHADER_DIR, "tonemap.frag");
                string spv = source + ".spv";
                if (!VulkanShaderCompiler.CompileShader(source, spv, out var errors))
                {
                    Console.WriteLine($"[VulkanRaster] Tone-map shader compile failed: {errors}");
                    return;
                }
                VulkanShaderCompiler.ClearShaderPathCache();

                _toneMapPipeline = ((PipelineStateVK)CreateGraphicsPipeline(
                    VulkanShaderCompiler.LoadShaderBytes("fullscreen.vert.spv"),
                    VulkanShaderCompiler.LoadShaderBytes("tonemap.frag.spv"),
                    new[] { _toneMapDescriptorLayout },
                    1,
                    false,
                    false,
                    new[]
                    {
                        new Virtual3D.Graphics.PushConstantRangeDesc
                        {
                            Stages = Virtual3D.Graphics.ShaderStage.Fragment,
                            Offset = 0,
                            Size = (uint)sizeof(ToneMapPush)
                        }
                    },
                    additiveBlend: false,
                    colorFormat: presentFormat)).VkPipeline;
                if (_toneMapPipeline.Handle == 0)
                    return;

                var setLayouts = stackalloc DescriptorSetLayout[4]
                {
                    _toneMapDescriptorLayout, _toneMapDescriptorLayout,
                    _toneMapDescriptorLayout, _toneMapDescriptorLayout
                };
                var allocation = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 4,
                    PSetLayouts = setLayouts
                };
                fixed (DescriptorSet* sets = _toneMapDescriptorSets)
                    _vk.AllocateDescriptorSets(_device, &allocation, sets);

                _toneMapPresentFormat = presentFormat;
                _toneMapReady = true;
            }
            catch (Exception ex)
            {
                global::Virtual3D.Core.EngineDiagnostics.LogVerbose($"[VulkanRaster] Tone-map pipeline disabled: {ex.Message}");
            }
        }

        /// <param name="applyAces">
        /// True only for the ACES Tone Mapping PP. False = linear HDR→present (no film curve).
        /// </param>
        private void RenderToneMapPass(
            CommandBuffer cmd,
            int descriptorSetIndex = -1,
            float exposure = 1.0f,
            float contrast = 1.0f,
            float saturation = 1.0f,
            bool applyAces = false)
        {
            EnsureToneMapPipelineForPresentFormat();
            if (!_toneMapReady || _toneMapPipeline.Handle == 0)
                return;

            if (descriptorSetIndex < 0)
                descriptorSetIndex = _frameIndex;

            // Sample the buffer that received deferred/skybox/clouds (or hybrid compose) this frame.
            bool useHybrid = _rt.LastOutputIsHybrid && _rt.HybridHdrImage.Handle != 0;
            var sourceImage = useHybrid ? _rt.HybridHdrImage : _rt.RenderColorImage;
            var sourceView = useHybrid ? _rt.HybridHdrView : _rt.RenderColorView;
            if (sourceImage.Handle == 0 || _rt.MainSdrColorImage.Handle == 0)
                return;

            var sourceBarrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = sourceImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            VulkanSync.SubmitBarriers(_vk, cmd, 0, 0, null, 0, null, 1, &sourceBarrier);

            var sample = new DescriptorImageInfo { Sampler = _rt.Sampler, ImageView = sourceView, ImageLayout = ImageLayout.General };
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _toneMapDescriptorSets[descriptorSetIndex],
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &sample
            };
            UpdateDeferredDescriptorSet(_toneMapDescriptorSets[descriptorSetIndex], new ReadOnlySpan<WriteDescriptorSet>(&write, 1));

            var attachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _rt.MainSdrColorView,
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.DontCare,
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
            Hal(cmd).BindPipelineRaw(PipelineBindPoint.Graphics, _toneMapPipeline);
            // Draw2D samples the SDR texture using top-left UVs. Unlike the HDR raster
            // attachments, this final UI-facing target must not use Vulkan's Y-flipped
            // viewport convention or the whole presented scene is vertically inverted.
            var viewport = new Viewport(0, 0, (float)_rt.RenderWidth, (float)_rt.RenderHeight, 0, 1);
            Hal(cmd).SetViewportRaw(0, 1, &viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
            Hal(cmd).SetScissorRaw(0, 1, &scissor);
            var set = _toneMapDescriptorSets[descriptorSetIndex];
            Hal(cmd).BindDescriptorSetsRaw(PipelineBindPoint.Graphics, _toneMapLayout, 0, 1, &set);
            var push = new ToneMapPush
            {
                Exposure = exposure,
                Contrast = contrast,
                Saturation = saturation,
                OutputMode = HdrDisplay.TonemapOutputMode,
                PaperWhite = HdrDisplay.PaperWhiteNits,
                MaxNits = HdrDisplay.MaxNits,
                ApplyAces = applyAces ? 1f : 0f
            };
            Hal(cmd).PushConstantsRaw(_toneMapLayout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(ToneMapPush), &push);
            Hal(cmd).DrawRaw(3, 1, 0, 0);
            Hal(cmd).EndRendering();

            var outputBarrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = _rt.MainSdrColorImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            VulkanSync.SubmitBarriers(_vk, cmd, 0, 0, null, 0, null, 1, &outputBarrier);
        }

        /// <summary>
        /// ACES Tone Mapping PP → MainSdr (film curve). Outline + gizmos after.
        /// </summary>
        public void RenderToneMapAfterPostProcessing(CommandBuffer cmd, float exposure = 1.0f, float contrast = 1.0f, float saturation = 1.0f)
        {
            PresentToSdrAfterPostProcessing(cmd, exposure, contrast, saturation, applyAces: true);
        }

        /// <summary>
        /// Linear HDR→present when ACES PP is off (no film curve). Outline + gizmos after.
        /// </summary>
        public void RenderLinearPresentAfterPostProcessing(CommandBuffer cmd)
        {
            PresentToSdrAfterPostProcessing(cmd, 1f, 1f, 1f, applyAces: false);
        }

        private void PresentToSdrAfterPostProcessing(
            CommandBuffer cmd,
            float exposure,
            float contrast,
            float saturation,
            bool applyAces)
        {
            var outlineIds = ((uint)_frameIndex < (uint)_outlineEntitySnapshots.Length)
                ? _outlineEntitySnapshots[_frameIndex]
                : null;
            if (outlineIds != null && outlineIds.Count > 0)
                RecordSelectionOutlinePass?.Invoke(cmd, _outlineView, _outlineProj, _frameIndex, outlineIds);

            RenderToneMapPass(cmd, _frameIndex + 2, exposure, contrast, saturation, applyAces);
            if (_gizmoMatricesValid && !Renderer.EmissiveBloomDebugViewActive)
            {
                RenderGizmo(cmd, _gizmoProj, _gizmoView);
                RenderSceneNotes(cmd, _gizmoProj, _gizmoView);
            }

            // PP owns final MainSdr — snapshot into UiStable ring on this CB.
            _rt.RecordUiStablePublishIfPending(cmd);
        }

        private void DestroyToneMapResources()
        {
            _toneMapReady = false;
            _toneMapPresentFormat = Format.Undefined;
            if (_toneMapPipeline.Handle != 0) { _vk.DestroyPipeline(_device, _toneMapPipeline, null); _toneMapPipeline = default; }
            if (_toneMapLayout.Handle != 0) { _vk.DestroyPipelineLayout(_device, _toneMapLayout, null); _toneMapLayout = default; }
            if (_toneMapDescriptorLayout.Handle != 0) { _vk.DestroyDescriptorSetLayout(_device, _toneMapDescriptorLayout, null); _toneMapDescriptorLayout = default; }
        }
    }
}
