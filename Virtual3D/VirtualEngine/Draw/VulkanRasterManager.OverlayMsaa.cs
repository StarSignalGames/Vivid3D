using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Graphics.Vulkan;

namespace Virtual3D.Draw
{
    /// <summary>
    /// Overlay MSAA for editor grid / gizmos.
    /// Safe path: color-only MSAA draw → vkCmdResolveImage → alpha blend onto HDR/SDR.
    /// No depth replicate, no inline resolve attachment (both hung AMD previously).
    /// </summary>
    public unsafe partial class VulkanRasterManager
    {
        private int _appliedOverlayMsaaSamples = 1;
        private int _overlayMsaaWidth;
        private int _overlayMsaaHeight;
        private Format _gizmoMsaaPresentFormat = Format.Undefined;

        private Image _overlayMsaaColorImage;
        private DeviceMemory _overlayMsaaColorMemory;
        private ImageView _overlayMsaaColorView;
        private ImageLayout _overlayMsaaColorLayout = ImageLayout.Undefined;

        private Image _overlayResolveColorImage;
        private DeviceMemory _overlayResolveColorMemory;
        private ImageView _overlayResolveColorView;
        private ImageLayout _overlayResolveColorLayout = ImageLayout.Undefined;

        private Image _gizmoMsaaColorImage;
        private DeviceMemory _gizmoMsaaColorMemory;
        private ImageView _gizmoMsaaColorView;
        private ImageLayout _gizmoMsaaColorLayout = ImageLayout.Undefined;

        private Image _gizmoResolveColorImage;
        private DeviceMemory _gizmoResolveColorMemory;
        private ImageView _gizmoResolveColorView;
        private ImageLayout _gizmoResolveColorLayout = ImageLayout.Undefined;

        private Virtual3D.Graphics.PipelineState? _halGridPipelineMsaa;
        private Virtual3D.Graphics.PipelineState? _halMeshEditWirePipelineMsaa;
        private Virtual3D.Graphics.PipelineState? _halMeshEditLinePipelineMsaa;
        private Virtual3D.Graphics.PipelineState? _halMeshEditPointPipelineMsaa;
        private Virtual3D.Graphics.PipelineState? _halMeshEditSolidPipelineMsaa;
        private Virtual3D.Graphics.PipelineState? _halGizmoPipelineMsaa;
        private Virtual3D.Graphics.PipelineState? _halOverlayBlendHdrPipeline;
        private Virtual3D.Graphics.PipelineState? _halOverlayBlendSdrPipeline;

        private DescriptorSetLayout _overlaySampleDescriptorLayout;
        private DescriptorSet _overlayBlendHdrSet;
        private DescriptorSet _overlayBlendSdrSet;
        private DescriptorSetLayout _overlayDepthDescriptorLayout;
        private DescriptorSet _overlaySceneDepthSet;
        private bool _overlayMsaaPipelinesReady;

        /// <summary>True while the graphics CB for this manager is open for recording.</summary>
        private bool _graphicsCbRecording;

        private bool OverlayMsaaReady =>
            GameRenderer.OverlayMsaaSampleCount > 1
            && _overlayMsaaPipelinesReady
            && _halGridPipelineMsaa != null
            && _halGizmoPipelineMsaa != null
            && _halOverlayBlendHdrPipeline != null
            && _halOverlayBlendSdrPipeline != null
            && _overlayMsaaColorView.Handle != 0
            && _overlayResolveColorView.Handle != 0
            && _gizmoMsaaColorView.Handle != 0
            && _gizmoResolveColorView.Handle != 0
            && _overlayMsaaWidth == _rt.RenderWidth
            && _overlayMsaaHeight == _rt.RenderHeight
            && _appliedOverlayMsaaSamples == GameRenderer.OverlayMsaaSampleCount;

        /// <summary>
        /// Call only when the graphics CB is not recording (e.g. after WaitFence, before Begin).
        /// Uses frame fences only — never vkDeviceWaitIdle (deadlocks with UI present on AMD).
        /// </summary>
        private void EnsureOverlayMsaaResources()
        {
            if (_graphicsCbRecording)
                return;

            int samples = Math.Max(1, GameRenderer.OverlayMsaaSampleCount);
            int w = Math.Max(1, _rt.RenderWidth);
            int h = Math.Max(1, _rt.RenderHeight);
            Format presentFmt = HdrDisplay.PresentColorFormat;

            if (samples <= 1)
            {
                if (_appliedOverlayMsaaSamples > 1 || _overlayMsaaColorView.Handle != 0 || _gizmoMsaaColorView.Handle != 0)
                {
                    WaitForOverlayGpuSafe();
                    DestroyOverlayMsaaResources();
                }
                return;
            }

            bool sizeOrSamplesChanged = samples != _appliedOverlayMsaaSamples
                || w != _overlayMsaaWidth
                || h != _overlayMsaaHeight
                || _overlayMsaaColorView.Handle == 0
                || _overlayResolveColorView.Handle == 0;

            bool gizmoFmtChanged = presentFmt != _gizmoMsaaPresentFormat
                || _gizmoMsaaColorView.Handle == 0
                || _gizmoResolveColorView.Handle == 0;

            if (!sizeOrSamplesChanged && !gizmoFmtChanged && _overlayMsaaPipelinesReady
                && _halGridPipelineMsaa != null && _halGizmoPipelineMsaa != null)
                return;

            WaitForOverlayGpuSafe();

            try
            {
                if (sizeOrSamplesChanged)
                {
                    DestroyOverlayMsaaImages();
                    CreateOverlayMsaaImages(samples, w, h);
                }
                else if (gizmoFmtChanged)
                {
                    DestroyGizmoMsaaImages();
                    CreateGizmoMsaaImages(samples, w, h, presentFmt);
                }

                if (samples != _appliedOverlayMsaaSamples || !_overlayMsaaPipelinesReady
                    || _halGridPipelineMsaa == null || gizmoFmtChanged)
                {
                    DestroyOverlayMsaaPipelines();
                    InitOverlayMsaaPipelines(samples, presentFmt);
                }

                // Descriptor writes only here (other slot idle) — never mid-record.
                RefreshOverlayBlendDescriptors();

                _appliedOverlayMsaaSamples = samples;
                _overlayMsaaWidth = w;
                _overlayMsaaHeight = h;
                _gizmoMsaaPresentFormat = presentFmt;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[OverlayMSAA] Resource setup failed: {ex.Message}");
                try { DestroyOverlayMsaaResources(); } catch { }
            }
        }

        private void WaitForOverlayGpuSafe()
        {
            // RenderECS already waited + reset the current slot's fence. Waiting it again
            // deadlocks forever (unsignaled, submit has not happened yet) — that froze the
            // SceneView while the UI swapchain kept running. Only wait the other in-flight slot.
            int other = (_frameIndex + 1) & 1;
            WaitForFrameGpuComplete(other);
        }

        private bool IsAnyHalGraphicsRecording() => _graphicsCbRecording;

        private void CreateOverlayMsaaImages(int samples, int w, int h)
        {
            var sampleFlags = Virtual3D.Graphics.Vulkan.VulkanConversions.ToVkSampleCount(samples);
            uint uw = (uint)w;
            uint uh = (uint)h;

            (_overlayMsaaColorImage, _overlayMsaaColorMemory, _) = _rt.CreatePublicInternalImage(
                uw, uh, Format.R16G16B16A16Sfloat,
                ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferSrcBit,
                sampleFlags);
            _overlayMsaaColorView = _rt.CreatePublicView(_overlayMsaaColorImage, Format.R16G16B16A16Sfloat);
            _overlayMsaaColorLayout = ImageLayout.Undefined;

            (_overlayResolveColorImage, _overlayResolveColorMemory, _) = _rt.CreatePublicInternalImage(
                uw, uh, Format.R16G16B16A16Sfloat,
                ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit);
            _overlayResolveColorView = _rt.CreatePublicView(_overlayResolveColorImage, Format.R16G16B16A16Sfloat);
            _overlayResolveColorLayout = ImageLayout.Undefined;

            CreateGizmoMsaaImages(samples, w, h, HdrDisplay.PresentColorFormat);
            Console.WriteLine($"[OverlayMSAA] Allocated {samples}× {w}x{h} grid/gizmo targets.");
        }

        private void CreateGizmoMsaaImages(int samples, int w, int h, Format presentFmt)
        {
            var sampleFlags = Virtual3D.Graphics.Vulkan.VulkanConversions.ToVkSampleCount(samples);
            uint uw = (uint)w;
            uint uh = (uint)h;

            (_gizmoMsaaColorImage, _gizmoMsaaColorMemory, _) = _rt.CreatePublicInternalImage(
                uw, uh, presentFmt,
                ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferSrcBit,
                sampleFlags);
            _gizmoMsaaColorView = _rt.CreatePublicView(_gizmoMsaaColorImage, presentFmt);
            _gizmoMsaaColorLayout = ImageLayout.Undefined;

            (_gizmoResolveColorImage, _gizmoResolveColorMemory, _) = _rt.CreatePublicInternalImage(
                uw, uh, presentFmt,
                ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit);
            _gizmoResolveColorView = _rt.CreatePublicView(_gizmoResolveColorImage, presentFmt);
            _gizmoResolveColorLayout = ImageLayout.Undefined;
        }

        private void DestroyGizmoMsaaImages()
        {
            if (_gizmoMsaaColorView.Handle != 0)
            {
                _rt.DestroyPublicImage(_gizmoMsaaColorImage, _gizmoMsaaColorMemory, _gizmoMsaaColorView);
                _gizmoMsaaColorView = default;
                _gizmoMsaaColorImage = default;
                _gizmoMsaaColorMemory = default;
                _gizmoMsaaColorLayout = ImageLayout.Undefined;
            }
            if (_gizmoResolveColorView.Handle != 0)
            {
                _rt.DestroyPublicImage(_gizmoResolveColorImage, _gizmoResolveColorMemory, _gizmoResolveColorView);
                _gizmoResolveColorView = default;
                _gizmoResolveColorImage = default;
                _gizmoResolveColorMemory = default;
                _gizmoResolveColorLayout = ImageLayout.Undefined;
            }
        }

        private void DestroyOverlayMsaaImages()
        {
            if (_overlayMsaaColorView.Handle != 0)
            {
                _rt.DestroyPublicImage(_overlayMsaaColorImage, _overlayMsaaColorMemory, _overlayMsaaColorView);
                _overlayMsaaColorView = default;
                _overlayMsaaColorImage = default;
                _overlayMsaaColorMemory = default;
                _overlayMsaaColorLayout = ImageLayout.Undefined;
            }
            if (_overlayResolveColorView.Handle != 0)
            {
                _rt.DestroyPublicImage(_overlayResolveColorImage, _overlayResolveColorMemory, _overlayResolveColorView);
                _overlayResolveColorView = default;
                _overlayResolveColorImage = default;
                _overlayResolveColorMemory = default;
                _overlayResolveColorLayout = ImageLayout.Undefined;
            }
            DestroyGizmoMsaaImages();
        }

        private void DestroyOverlayMsaaPipelines()
        {
            _halGridPipelineMsaa?.Dispose();
            _halGridPipelineMsaa = null;
            _halMeshEditWirePipelineMsaa?.Dispose();
            _halMeshEditWirePipelineMsaa = null;
            _halMeshEditLinePipelineMsaa?.Dispose();
            _halMeshEditLinePipelineMsaa = null;
            _halMeshEditPointPipelineMsaa?.Dispose();
            _halMeshEditPointPipelineMsaa = null;
            _halMeshEditSolidPipelineMsaa?.Dispose();
            _halMeshEditSolidPipelineMsaa = null;
            _halGizmoPipelineMsaa?.Dispose();
            _halGizmoPipelineMsaa = null;
            _halOverlayBlendHdrPipeline?.Dispose();
            _halOverlayBlendHdrPipeline = null;
            _halOverlayBlendSdrPipeline?.Dispose();
            _halOverlayBlendSdrPipeline = null;
            _overlayMsaaPipelinesReady = false;
        }

        private void DestroyOverlayMsaaResources()
        {
            DestroyOverlayMsaaPipelines();
            DestroyOverlayMsaaImages();
            if (_overlaySampleDescriptorLayout.Handle != 0)
            {
                _vk.DestroyDescriptorSetLayout(_device, _overlaySampleDescriptorLayout, null);
                _overlaySampleDescriptorLayout = default;
            }
            if (_overlayDepthDescriptorLayout.Handle != 0)
            {
                _vk.DestroyDescriptorSetLayout(_device, _overlayDepthDescriptorLayout, null);
                _overlayDepthDescriptorLayout = default;
            }
            _overlayBlendHdrSet = default;
            _overlayBlendSdrSet = default;
            _overlaySceneDepthSet = default;
            _appliedOverlayMsaaSamples = 1;
            _overlayMsaaWidth = 0;
            _overlayMsaaHeight = 0;
            _gizmoMsaaPresentFormat = Format.Undefined;
        }

        private void InitOverlayMsaaPipelines(int samples, Format presentFmt)
        {
            if (_overlaySampleDescriptorLayout.Handle == 0)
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
                if (_vk.CreateDescriptorSetLayout(_device, &layoutInfo, null, out _overlaySampleDescriptorLayout) != Result.Success)
                    throw new Exception("Failed to create overlay sample descriptor layout.");

                var setLayouts = stackalloc DescriptorSetLayout[2]
                {
                    _overlaySampleDescriptorLayout,
                    _overlaySampleDescriptorLayout
                };
                var allocInfo = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 2,
                    PSetLayouts = setLayouts
                };
                var sets = stackalloc DescriptorSet[2];
                if (_vk.AllocateDescriptorSets(_device, &allocInfo, sets) != Result.Success)
                    throw new Exception("Failed to allocate overlay descriptor sets.");
                _overlayBlendHdrSet = sets[0];
                _overlayBlendSdrSet = sets[1];
            }

            if (_overlayDepthDescriptorLayout.Handle == 0)
            {
                var depthBinding = new DescriptorSetLayoutBinding
                {
                    Binding = 0,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.FragmentBit
                };
                var depthLayoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = 1,
                    PBindings = &depthBinding
                };
                if (_vk.CreateDescriptorSetLayout(_device, &depthLayoutInfo, null, out _overlayDepthDescriptorLayout) != Result.Success)
                    throw new Exception("Failed to create overlay depth descriptor layout.");

                var depthLayout = _overlayDepthDescriptorLayout;
                var depthAlloc = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 1,
                    PSetLayouts = &depthLayout
                };
                DescriptorSet depthSet;
                if (_vk.AllocateDescriptorSets(_device, &depthAlloc, &depthSet) != Result.Success)
                    throw new Exception("Failed to allocate overlay depth descriptor set.");
                _overlaySceneDepthSet = depthSet;
            }

            var gridVertexLayout = new Virtual3D.Graphics.VertexLayout
            {
                Bindings = new[] { new Virtual3D.Graphics.VertexBindingDesc { Binding = 0, Stride = 64, PerInstance = false } },
                Attributes = new[]
                {
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 0, Format = Virtual3D.Graphics.GPUFormat.R32G32B32Sfloat, Offset = 0 },
                    new Virtual3D.Graphics.VertexAttributeDesc { Binding = 0, Location = 4, Format = Virtual3D.Graphics.GPUFormat.R8G8B8A8Unorm, Offset = 28 }
                }
            };

            var gridVert = VulkanShaderCompiler.LoadShaderBytes("grid.vert.spv");
            var gridFrag = VulkanShaderCompiler.LoadShaderBytes("overlay_grid.frag.spv");
            var overlayPush = new[] { new Virtual3D.Graphics.PushConstantRangeDesc { Stages = Virtual3D.Graphics.ShaderStage.Vertex, Offset = 0, Size = 64 } };
            var overlayColor = new[] { Virtual3D.Graphics.GPUFormat.R16G16B16A16Sfloat };
            var overlayBlend = new[] { Virtual3D.Graphics.BlendState.Alpha };
            _halGridPipelineMsaa = CreateGraphicsPipeline(
                gridVert, gridFrag, new[] { _overlayDepthDescriptorLayout }, 1, false, false,
                overlayPush,
                vertexLayout: gridVertexLayout,
                cull: Virtual3D.Graphics.CullMode.None,
                colorFormats: overlayColor,
                colorBlends: overlayBlend,
                hasDepthAttachment: false,
                additiveBlend: false,
                sampleCount: samples);

            var editVert = VulkanShaderCompiler.LoadShaderBytes("overlay_edit.vert.spv");
            _halMeshEditWirePipelineMsaa = CreateGraphicsPipeline(
                editVert, gridFrag, new[] { _overlayDepthDescriptorLayout }, 1, false, false,
                overlayPush, vertexLayout: gridVertexLayout, cull: Virtual3D.Graphics.CullMode.None,
                polygonMode: Virtual3D.Graphics.PolygonMode.Line,
                colorFormats: overlayColor, colorBlends: overlayBlend,
                hasDepthAttachment: false, additiveBlend: false, sampleCount: samples);
            _halMeshEditLinePipelineMsaa = CreateGraphicsPipeline(
                editVert, gridFrag, new[] { _overlayDepthDescriptorLayout }, 1, false, false,
                overlayPush, vertexLayout: gridVertexLayout, cull: Virtual3D.Graphics.CullMode.None,
                colorFormats: overlayColor, colorBlends: overlayBlend,
                hasDepthAttachment: false, additiveBlend: false, sampleCount: samples,
                topology: Virtual3D.Graphics.PrimitiveTopology.LineList);
            _halMeshEditPointPipelineMsaa = CreateGraphicsPipeline(
                editVert, gridFrag, new[] { _overlayDepthDescriptorLayout }, 1, false, false,
                overlayPush, vertexLayout: gridVertexLayout, cull: Virtual3D.Graphics.CullMode.None,
                colorFormats: overlayColor, colorBlends: overlayBlend,
                hasDepthAttachment: false, additiveBlend: false, sampleCount: samples,
                topology: Virtual3D.Graphics.PrimitiveTopology.PointList);
            _halMeshEditSolidPipelineMsaa = CreateGraphicsPipeline(
                editVert, gridFrag, new[] { _overlayDepthDescriptorLayout }, 1, false, false,
                overlayPush, vertexLayout: gridVertexLayout, cull: Virtual3D.Graphics.CullMode.None,
                colorFormats: overlayColor, colorBlends: overlayBlend,
                hasDepthAttachment: false, additiveBlend: false, sampleCount: samples);

            var gizmoVert = VulkanShaderCompiler.LoadShaderBytes("gizmo.vert.spv");
            var gizmoFrag = VulkanShaderCompiler.LoadShaderBytes("overlay_gizmo.frag.spv");
            var gizmoFormats = new[] { VulkanConversions.FromVk(presentFmt) };
            _halGizmoPipelineMsaa = CreateGraphicsPipeline(
                gizmoVert, gizmoFrag, new[] { _overlayDepthDescriptorLayout }, 1, false, false,
                new[] { new Virtual3D.Graphics.PushConstantRangeDesc { Stages = Virtual3D.Graphics.ShaderStage.Vertex, Offset = 0, Size = 64 } },
                vertexLayout: gridVertexLayout,
                cull: Virtual3D.Graphics.CullMode.None,
                colorFormat: presentFmt,
                colorFormats: gizmoFormats,
                colorBlends: new[] { Virtual3D.Graphics.BlendState.Alpha },
                hasDepthAttachment: false,
                additiveBlend: false,
                sampleCount: samples);

            var fsVert = VulkanShaderCompiler.LoadShaderBytes("fullscreen.vert.spv");
            var blendFrag = VulkanShaderCompiler.LoadShaderBytes("overlay_blend.frag.spv");
            _halOverlayBlendHdrPipeline = CreateGraphicsPipeline(
                fsVert, blendFrag, new[] { _overlaySampleDescriptorLayout }, 1, false, false,
                colorFormats: new[] { Virtual3D.Graphics.GPUFormat.R16G16B16A16Sfloat },
                colorBlends: new[] { Virtual3D.Graphics.BlendState.Alpha },
                hasDepthAttachment: false,
                additiveBlend: false);

            _halOverlayBlendSdrPipeline = CreateGraphicsPipeline(
                fsVert, blendFrag, new[] { _overlaySampleDescriptorLayout }, 1, false, false,
                colorFormat: presentFmt,
                colorFormats: gizmoFormats,
                colorBlends: new[] { Virtual3D.Graphics.BlendState.Alpha },
                hasDepthAttachment: false,
                additiveBlend: false);

            _overlayMsaaPipelinesReady = true;
        }

        private void WriteOverlaySampleDescriptor(DescriptorSet set, ImageView view, ImageLayout layout)
        {
            var sample = new DescriptorImageInfo
            {
                Sampler = _rt.Sampler,
                ImageView = view,
                ImageLayout = layout
            };
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &sample
            };
            UpdateDeferredDescriptorSet(set, new ReadOnlySpan<WriteDescriptorSet>(&write, 1));
        }

        private void RefreshOverlayBlendDescriptors()
        {
            if (_overlayBlendHdrSet.Handle != 0 && _overlayResolveColorView.Handle != 0)
                WriteOverlaySampleDescriptor(_overlayBlendHdrSet, _overlayResolveColorView, ImageLayout.ShaderReadOnlyOptimal);
            if (_overlayBlendSdrSet.Handle != 0 && _gizmoResolveColorView.Handle != 0)
                WriteOverlaySampleDescriptor(_overlayBlendSdrSet, _gizmoResolveColorView, ImageLayout.ShaderReadOnlyOptimal);
            RefreshOverlaySceneDepthDescriptor();
        }

        private void RefreshOverlaySceneDepthDescriptor()
        {
            if (_overlaySceneDepthSet.Handle == 0)
                return;
            var sample = new DescriptorImageInfo
            {
                Sampler = _rt.NearestSampler,
                ImageView = Sampled2DView(_rt.MainDepthView, _rt.Dummy2DView),
                ImageLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _overlaySceneDepthSet,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &sample
            };
            UpdateDeferredDescriptorSet(_overlaySceneDepthSet, new ReadOnlySpan<WriteDescriptorSet>(&write, 1));
        }

        private void SetOverlayFullscreenViewport(CommandBuffer cmd, bool yFlip)
        {
            Viewport viewport = yFlip
                ? new Viewport(0, (float)_rt.RenderHeight, (float)_rt.RenderWidth, -(float)_rt.RenderHeight, 0, 1)
                : new Viewport(0, 0, (float)_rt.RenderWidth, (float)_rt.RenderHeight, 0, 1);
            SetViewport(cmd, in viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
            SetScissor(cmd, in scissor);
        }

        private void ResolveMsaaColor(CommandBuffer cmd, Image srcMsaa, ref ImageLayout srcLayout, Format format,
            Image dst1x, ref ImageLayout dstLayout)
        {
            TransitionTrackedLayout(cmd, srcMsaa, format, ref srcLayout, ImageLayout.TransferSrcOptimal);
            TransitionTrackedLayout(cmd, dst1x, format, ref dstLayout, ImageLayout.TransferDstOptimal);

            var region = new ImageResolve
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                Extent = new Extent3D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight, 1)
            };
            _vk.CmdResolveImage(cmd, srcMsaa, ImageLayout.TransferSrcOptimal, dst1x, ImageLayout.TransferDstOptimal, 1, &region);
            srcLayout = ImageLayout.TransferSrcOptimal;
            dstLayout = ImageLayout.TransferDstOptimal;
        }

        private void RenderGridMsaa(CommandBuffer cmd, Matrix4 proj, Matrix4 view)
        {
            var mesh = GetGridMesh?.Invoke();
            var collisionMesh = GetCollisionBoxOverlayMesh?.Invoke();

            VulkanMeshResource res = default!;
            VulkanMeshResource collisionRes = default!;
            bool hasGrid = mesh != null && _rt.TryGetCachedMesh(mesh, out res!) && res.IndexCount > 0;
            bool hasCollision = collisionMesh != null
                && _rt.TryGetCachedMesh(collisionMesh, out collisionRes!)
                && collisionRes.IndexCount > 0;
            bool hasMeshEdit = AnyMeshEditOverlay();
            if (!hasGrid && !hasCollision && !hasMeshEdit) return;
            if (!OverlayMsaaReady) return;

            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);

            TransitionTrackedLayout(cmd, _overlayMsaaColorImage, Format.R16G16B16A16Sfloat,
                ref _overlayMsaaColorLayout, ImageLayout.ColorAttachmentOptimal);

            var colorClear = new ClearValue { Color = new ClearColorValue(0f, 0f, 0f, 0f) };
            var msaaColorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _overlayMsaaColorView,
                ImageLayout = ImageLayout.ColorAttachmentOptimal,
                LoadOp = AttachmentLoadOp.Clear,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = colorClear
            };
            var gridInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &msaaColorAttachment
            };

            Hal(cmd).BeginRenderingRaw(&gridInfo);
            Hal(cmd).BindPipeline(_halGridPipelineMsaa!);
            SetOverlayFullscreenViewport(cmd, yFlip: true);
            var depthSet = _overlaySceneDepthSet;
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halGridPipelineMsaa!, 0, 1, &depthSet);

            var mvp = view * proj;
            Hal(cmd).PushConstants(Virtual3D.Graphics.ShaderStage.Vertex, 0, 64, &mvp);
            if (hasGrid)
            {
                Hal(cmd).BindVertexBuffer(0, HalBuffer(res.VertexBuffer, Virtual3D.Graphics.GPUBufferUsage.Vertex), 0);
                Hal(cmd).BindIndexBuffer(HalBuffer(res.IndexBuffer, Virtual3D.Graphics.GPUBufferUsage.Index), 0, Virtual3D.Graphics.IndexType.UInt32);
                Hal(cmd).DrawIndexed(res.IndexCount, 1, 0, 0, 0);
            }
            if (hasCollision)
            {
                Hal(cmd).BindVertexBuffer(0, HalBuffer(collisionRes.VertexBuffer, Virtual3D.Graphics.GPUBufferUsage.Vertex), 0);
                Hal(cmd).BindIndexBuffer(HalBuffer(collisionRes.IndexBuffer, Virtual3D.Graphics.GPUBufferUsage.Index), 0, Virtual3D.Graphics.IndexType.UInt32);
                Hal(cmd).DrawIndexed(collisionRes.IndexCount, 1, 0, 0, 0);
            }
            DrawMeshEditOverlaysMsaa(cmd, in mvp, depthSet);
            Hal(cmd).EndRendering();
            _overlayMsaaColorLayout = ImageLayout.ColorAttachmentOptimal;

            ResolveMsaaColor(cmd, _overlayMsaaColorImage, ref _overlayMsaaColorLayout, Format.R16G16B16A16Sfloat,
                _overlayResolveColorImage, ref _overlayResolveColorLayout);

            TransitionTrackedLayout(cmd, _overlayResolveColorImage, Format.R16G16B16A16Sfloat,
                ref _overlayResolveColorLayout, ImageLayout.ShaderReadOnlyOptimal);

            var mainColorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.ColorView),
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
                PColorAttachments = &mainColorAttachment
            };

            Hal(cmd).BeginRenderingRaw(&blendInfo);
            Hal(cmd).BindPipeline(_halOverlayBlendHdrPipeline!);
            SetOverlayFullscreenViewport(cmd, yFlip: true);
            var blendSet = _overlayBlendHdrSet;
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halOverlayBlendHdrPipeline!, 0, 1, &blendSet);
            Hal(cmd).Draw(3, 1, 0, 0);
            Hal(cmd).EndRendering();
        }

        private void DrawMeshEditOverlaysMsaa(CommandBuffer cmd, in Matrix4 mvp, DescriptorSet depthSet)
        {
            DrawMeshEditPartMsaa(cmd, _halMeshEditWirePipelineMsaa, GetMeshEditOverlayWireMesh?.Invoke(), mvp, depthSet);
            DrawMeshEditPartMsaa(cmd, _halMeshEditPointPipelineMsaa, GetMeshEditOverlayPointMesh?.Invoke(), mvp, depthSet);
            DrawMeshEditPartMsaa(cmd, _halMeshEditSolidPipelineMsaa, GetMeshEditOverlaySelectSolidMesh?.Invoke(), mvp, depthSet);
            DrawMeshEditPartMsaa(cmd, _halMeshEditLinePipelineMsaa, GetMeshEditOverlaySelectLineMesh?.Invoke(), mvp, depthSet);
            DrawMeshEditPartMsaa(cmd, _halMeshEditPointPipelineMsaa, GetMeshEditOverlaySelectPointMesh?.Invoke(), mvp, depthSet);
        }

        private void DrawMeshEditPartMsaa(
            CommandBuffer cmd,
            Virtual3D.Graphics.PipelineState? pipeline,
            Mesh? mesh,
            Matrix4 mvp,
            DescriptorSet depthSet)
        {
            if (pipeline == null || !OverlayHasGeometry(mesh))
                return;
            Hal(cmd).BindPipeline(pipeline);
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline, 0, 1, &depthSet);
            Hal(cmd).PushConstants(Virtual3D.Graphics.ShaderStage.Vertex, 0, 64, &mvp);
            DrawCachedUnlitMesh(cmd, mesh);
        }

        private void RenderGizmoMsaa(CommandBuffer cmd, Matrix4 proj, Matrix4 view)
        {
            if (_halGizmoPipelineMsaa == null || _gizmoMsaaColorView.Handle == 0 || _gizmoResolveColorView.Handle == 0)
                return;
            if (_rt.MainSdrColorView.Handle == 0) return;
            if (_appliedOverlayMsaaSamples != GameRenderer.OverlayMsaaSampleCount)
                return;

            List<GizmoDrawSnapshot>? draws = null;
            if ((uint)_frameIndex < (uint)_gizmoDrawSnapshots.Length)
                draws = _gizmoDrawSnapshots[_frameIndex];
            if (draws == null || draws.Count == 0)
                return;

            _gizmoView = view;
            _gizmoProj = proj;
            _gizmoMatricesValid = true;

            Format presentFmt = HdrDisplay.PresentColorFormat;
            TransitionTrackedLayout(cmd, _rt.MainDepthImage, Format.D32Sfloat, ref _mainDepthLayout,
                ImageLayout.ShaderReadOnlyOptimal, ImageAspectFlags.DepthBit);
            TransitionTrackedLayout(cmd, _gizmoMsaaColorImage, presentFmt,
                ref _gizmoMsaaColorLayout, ImageLayout.ColorAttachmentOptimal);

            var colorClear = new ClearValue { Color = new ClearColorValue(0f, 0f, 0f, 0f) };
            var msaaColorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _gizmoMsaaColorView,
                ImageLayout = ImageLayout.ColorAttachmentOptimal,
                LoadOp = AttachmentLoadOp.Clear,
                StoreOp = AttachmentStoreOp.Store,
                ClearValue = colorClear
            };
            var drawInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &msaaColorAttachment
            };

            Hal(cmd).BeginRenderingRaw(&drawInfo);
            Hal(cmd).BindPipeline(_halGizmoPipelineMsaa);
            SetOverlayFullscreenViewport(cmd, yFlip: true);
            var gizmoDepthSet = _overlaySceneDepthSet;
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halGizmoPipelineMsaa, 0, 1, &gizmoDepthSet);

            for (int i = 0; i < draws.Count; i++)
            {
                var draw = draws[i];
                if (draw.Mesh == null) continue;
                var mvp = draw.World * view * proj;
                Hal(cmd).PushConstants(Virtual3D.Graphics.ShaderStage.Vertex, 0, 64, &mvp);
                if (!_rt.TryGetCachedMesh(draw.Mesh, out var res)) continue;
                Hal(cmd).BindVertexBuffer(0, HalBuffer(res.VertexBuffer, Virtual3D.Graphics.GPUBufferUsage.Vertex), 0);
                Hal(cmd).BindIndexBuffer(HalBuffer(res.IndexBuffer, Virtual3D.Graphics.GPUBufferUsage.Index), 0, Virtual3D.Graphics.IndexType.UInt32);
                Hal(cmd).DrawIndexed(res.IndexCount, 1, 0, 0, 0);
            }
            Hal(cmd).EndRendering();
            _gizmoMsaaColorLayout = ImageLayout.ColorAttachmentOptimal;

            ResolveMsaaColor(cmd, _gizmoMsaaColorImage, ref _gizmoMsaaColorLayout, presentFmt,
                _gizmoResolveColorImage, ref _gizmoResolveColorLayout);

            TransitionTrackedLayout(cmd, _gizmoResolveColorImage, presentFmt,
                ref _gizmoResolveColorLayout, ImageLayout.ShaderReadOnlyOptimal);

            var sdrAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _rt.MainSdrColorView,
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
                PColorAttachments = &sdrAttachment
            };

            Hal(cmd).BeginRenderingRaw(&blendInfo);
            Hal(cmd).BindPipeline(_halOverlayBlendSdrPipeline!);
            SetOverlayFullscreenViewport(cmd, yFlip: true);
            var blendSet = _overlayBlendSdrSet;
            BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, _halOverlayBlendSdrPipeline!, 0, 1, &blendSet);
            Hal(cmd).Draw(3, 1, 0, 0);
            Hal(cmd).EndRendering();
        }
    }
}
