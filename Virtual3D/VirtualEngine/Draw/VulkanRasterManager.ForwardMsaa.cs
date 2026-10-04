using System;
using Silk.NET.Vulkan;
using Virtual3D.Graphics.Vulkan;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Scene-MSAA for MaterialForward / transparent user materials.
    /// Color-only MSAA draw against vis MSAA depth, then vkCmdResolveImage + alpha blend onto HDR.
    /// </summary>
    public unsafe partial class VulkanRasterManager
    {
        private int _appliedForwardMsaaSamples = 1;
        private int _forwardMsaaWidth;
        private int _forwardMsaaHeight;

        private Image _forwardMsaaColorImage;
        private DeviceMemory _forwardMsaaColorMemory;
        private ImageView _forwardMsaaColorView;
        private ImageLayout _forwardMsaaColorLayout = ImageLayout.Undefined;

        private Image _forwardResolveColorImage;
        private DeviceMemory _forwardResolveColorMemory;
        private ImageView _forwardResolveColorView;
        private ImageLayout _forwardResolveColorLayout = ImageLayout.Undefined;

        private Virtual3D.Graphics.PipelineState? _halForwardMsaaBlendPipeline;
        private DescriptorSetLayout _forwardMsaaBlendLayout;
        private DescriptorSet _forwardMsaaBlendSet;
        private bool _forwardMsaaPipelinesReady;

        private bool ForwardMsaaReady =>
            _rt.HasSceneMsaa
            && _forwardMsaaPipelinesReady
            && _halForwardMsaaBlendPipeline != null
            && _forwardMsaaColorView.Handle != 0
            && _forwardResolveColorView.Handle != 0
            && _forwardMsaaWidth == _rt.RenderWidth
            && _forwardMsaaHeight == _rt.RenderHeight
            && _appliedForwardMsaaSamples == _rt.SceneMsaaSamples;

        private int ForwardMsaaSampleCount => ForwardMsaaReady ? Math.Max(1, _rt.SceneMsaaSamples) : 1;

        private void EnsureForwardMsaaResources()
        {
            if (_graphicsCbRecording)
                return;

            int samples = Math.Max(1, GameRenderer.SceneMsaaSampleCount);
            int w = Math.Max(1, _rt.RenderWidth);
            int h = Math.Max(1, _rt.RenderHeight);

            if (samples <= 1 || !_rt.HasSceneMsaa)
            {
                if (_appliedForwardMsaaSamples > 1 || _forwardMsaaColorView.Handle != 0)
                {
                    WaitForOverlayGpuSafe();
                    DestroyForwardMsaaResources();
                }
                return;
            }

            bool changed = samples != _appliedForwardMsaaSamples
                || w != _forwardMsaaWidth
                || h != _forwardMsaaHeight
                || _forwardMsaaColorView.Handle == 0;

            if (!changed && _forwardMsaaPipelinesReady)
                return;

            WaitForOverlayGpuSafe();
            try
            {
                if (changed)
                {
                    DestroyForwardMsaaImages();
                    CreateForwardMsaaImages(samples, w, h);
                }

                if (samples != _appliedForwardMsaaSamples || !_forwardMsaaPipelinesReady)
                {
                    DestroyForwardMsaaPipelines();
                    InitForwardMsaaPipelines();
                    // Sample-count is part of the forward PSO key; drop 1× caches so they rebuild.
                    foreach (var pipeline in _forwardPipelines.Values)
                        pipeline.Dispose();
                    _forwardPipelines.Clear();
                }

                RefreshForwardMsaaBlendDescriptor();
                _appliedForwardMsaaSamples = samples;
                _forwardMsaaWidth = w;
                _forwardMsaaHeight = h;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ForwardMSAA] Resource setup failed: {ex.Message}");
                try { DestroyForwardMsaaResources(); } catch { }
            }
        }

        private void CreateForwardMsaaImages(int samples, int w, int h)
        {
            var sampleFlags = VulkanConversions.ToVkSampleCount(samples);
            uint uw = (uint)w;
            uint uh = (uint)h;
            (_forwardMsaaColorImage, _forwardMsaaColorMemory, _) = _rt.CreatePublicInternalImage(
                uw, uh, Format.R16G16B16A16Sfloat,
                ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferSrcBit,
                sampleFlags);
            _forwardMsaaColorView = _rt.CreatePublicView(_forwardMsaaColorImage, Format.R16G16B16A16Sfloat);
            _forwardMsaaColorLayout = ImageLayout.Undefined;

            (_forwardResolveColorImage, _forwardResolveColorMemory, _) = _rt.CreatePublicInternalImage(
                uw, uh, Format.R16G16B16A16Sfloat,
                ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit);
            _forwardResolveColorView = _rt.CreatePublicView(_forwardResolveColorImage, Format.R16G16B16A16Sfloat);
            _forwardResolveColorLayout = ImageLayout.Undefined;
            Console.WriteLine($"[ForwardMSAA] Allocated {samples}× {w}x{h} HDR target.");
        }

        private void DestroyForwardMsaaImages()
        {
            if (_forwardMsaaColorView.Handle != 0)
            {
                _rt.DestroyPublicImage(_forwardMsaaColorImage, _forwardMsaaColorMemory, _forwardMsaaColorView);
                _forwardMsaaColorView = default;
                _forwardMsaaColorImage = default;
                _forwardMsaaColorMemory = default;
                _forwardMsaaColorLayout = ImageLayout.Undefined;
            }
            if (_forwardResolveColorView.Handle != 0)
            {
                _rt.DestroyPublicImage(_forwardResolveColorImage, _forwardResolveColorMemory, _forwardResolveColorView);
                _forwardResolveColorView = default;
                _forwardResolveColorImage = default;
                _forwardResolveColorMemory = default;
                _forwardResolveColorLayout = ImageLayout.Undefined;
            }
        }

        private void DestroyForwardMsaaPipelines()
        {
            _halForwardMsaaBlendPipeline?.Dispose();
            _halForwardMsaaBlendPipeline = null;
            _forwardMsaaPipelinesReady = false;
        }

        private void DestroyForwardMsaaResources()
        {
            DestroyForwardMsaaPipelines();
            DestroyForwardMsaaImages();
            if (_forwardMsaaBlendLayout.Handle != 0)
            {
                _vk.DestroyDescriptorSetLayout(_device, _forwardMsaaBlendLayout, null);
                _forwardMsaaBlendLayout = default;
            }
            _forwardMsaaBlendSet = default;
            _appliedForwardMsaaSamples = 1;
            _forwardMsaaWidth = 0;
            _forwardMsaaHeight = 0;
        }

        private void InitForwardMsaaPipelines()
        {
            if (_forwardMsaaBlendLayout.Handle == 0)
            {
                var binding = new DescriptorSetLayoutBinding
                {
                    Binding = 0,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.FragmentBit
                };
                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = 1,
                    PBindings = &binding
                };
                if (_vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _forwardMsaaBlendLayout) != Result.Success)
                    throw new Exception("Failed to create forward MSAA blend layout.");

                var blendLayout = _forwardMsaaBlendLayout;
                var alloc = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 1,
                    PSetLayouts = &blendLayout
                };
                DescriptorSet blendSet;
                if (_vk.AllocateDescriptorSets(_device, &alloc, &blendSet) != Result.Success)
                    throw new Exception("Failed to allocate forward MSAA blend set.");
                _forwardMsaaBlendSet = blendSet;
            }

            var fsVert = VulkanShaderCompiler.LoadShaderBytes("fullscreen.vert.spv");
            var blendFrag = VulkanShaderCompiler.LoadShaderBytes("overlay_blend.frag.spv");
            _halForwardMsaaBlendPipeline = CreateGraphicsPipeline(
                fsVert, blendFrag, new[] { _forwardMsaaBlendLayout }, 1, false, false,
                colorFormats: new[] { Virtual3D.Graphics.GPUFormat.R16G16B16A16Sfloat },
                colorBlends: new[] { Virtual3D.Graphics.BlendState.Alpha },
                hasDepthAttachment: false,
                additiveBlend: false);
            _forwardMsaaPipelinesReady = true;
        }

        private void RefreshForwardMsaaBlendDescriptor()
        {
            if (_forwardMsaaBlendSet.Handle == 0 || _forwardResolveColorView.Handle == 0)
                return;
            var sample = new DescriptorImageInfo
            {
                Sampler = _rt.Sampler,
                ImageView = _forwardResolveColorView,
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _forwardMsaaBlendSet,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &sample
            };
            UpdateDeferredDescriptorSet(_forwardMsaaBlendSet, new ReadOnlySpan<WriteDescriptorSet>(&write, 1));
        }

        private void BeginForwardMsaaColorDepth(CommandBuffer cmd, bool depthWrite, bool clearColor = true)
        {
            TransitionTrackedLayout(cmd, _forwardMsaaColorImage, Format.R16G16B16A16Sfloat,
                ref _forwardMsaaColorLayout, ImageLayout.ColorAttachmentOptimal);
            TransitionTrackedLayout(cmd, _rt.MainDepthMsaaImage, Format.D32Sfloat, ref _mainDepthMsaaLayout,
                ImageLayout.DepthStencilAttachmentOptimal, ImageAspectFlags.DepthBit);

            var colorClear = new ClearValue { Color = new ClearColorValue(0f, 0f, 0f, 0f) };
            var colorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _forwardMsaaColorView,
                ImageLayout = ImageLayout.ColorAttachmentOptimal,
                LoadOp = clearColor ? AttachmentLoadOp.Clear : AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = colorClear
            };
            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _rt.MainDepthMsaaView,
                ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = depthWrite ? AttachmentStoreOp.Store : AttachmentStoreOp.Store
            };
            var info = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &colorAttachment,
                PDepthAttachment = &depthAttachment
            };
            Hal(cmd).BeginRenderingRaw(&info);
            var viewport = new Viewport(0, _rt.RenderHeight, _rt.RenderWidth, -_rt.RenderHeight, 0, 1);
            SetViewport(cmd, in viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
            SetScissor(cmd, in scissor);
        }

        private void EndForwardMsaaAndComposite(CommandBuffer cmd, bool endRendering = true)
        {
            if (endRendering)
                Hal(cmd).EndRendering();
            _forwardMsaaColorLayout = ImageLayout.ColorAttachmentOptimal;
            _mainDepthMsaaLayout = ImageLayout.DepthStencilAttachmentOptimal;

            ResolveMsaaColor(cmd, _forwardMsaaColorImage, ref _forwardMsaaColorLayout, Format.R16G16B16A16Sfloat,
                _forwardResolveColorImage, ref _forwardResolveColorLayout);
            TransitionTrackedLayout(cmd, _forwardResolveColorImage, Format.R16G16B16A16Sfloat,
                ref _forwardResolveColorLayout, ImageLayout.ShaderReadOnlyOptimal);

            var mainColor = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _rt.RenderColorView,
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };
            var blendInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &mainColor
            };
            Hal(cmd).BeginRenderingRaw(&blendInfo);
            Hal(cmd).BindPipeline(_halForwardMsaaBlendPipeline!);
            var viewport = new Viewport(0, (float)_rt.RenderHeight, (float)_rt.RenderWidth, -(float)_rt.RenderHeight, 0, 1);
            SetViewport(cmd, in viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
            SetScissor(cmd, in scissor);
            var blendSet = _forwardMsaaBlendSet;
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halForwardMsaaBlendPipeline!, 0, 1, &blendSet);
            Hal(cmd).Draw(3, 1, 0, 0);
            Hal(cmd).EndRendering();
        }
    }
}
