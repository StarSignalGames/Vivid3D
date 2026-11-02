using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Vulkan
{
    /// <summary>
    /// Vulkan synchronization helpers built on <c>vkCmdPipelineBarrier2</c> (Vulkan 1.3 / sync2).
    /// Each barrier carries its own src/dst stage masks inferred from access flags and layouts.
    /// </summary>
    public static unsafe class VulkanSync
    {
        private const int MaxBarriersPerBatch = 16;

        private static PipelineStageFlags2 _shaderReadStages =
            PipelineStageFlags2.VertexShaderBit |
            PipelineStageFlags2.FragmentShaderBit |
            PipelineStageFlags2.ComputeShaderBit;

        private static PipelineStageFlags2 ShaderReadStages => _shaderReadStages;
        private static PipelineStageFlags2 ShaderWriteStages => _shaderReadStages;

        /// <summary>
        /// When true, VK_KHR_unified_image_layouts (or Vulkan 1.4 equivalent) is enabled and internal
        /// layout transitions can be collapsed to <see cref="ImageLayout.General"/> without penalty.
        /// Layouts owned by the presentation engine (<see cref="ImageLayout.PresentSrcKhr"/>) and the
        /// initial "no state" layout (<see cref="ImageLayout.Undefined"/>) are preserved.
        /// </summary>
        public static bool UnifiedImageLayoutsEnabled { get; private set; }

        public static void ConfigureUnifiedImageLayouts(bool enabled) => UnifiedImageLayoutsEnabled = enabled;

        /// <summary>
        /// Returns the layout to use for a given transition endpoint. When unified layouts are on,
        /// internal layouts collapse to <see cref="ImageLayout.General"/>.
        /// Use this for copy/blit/clear image-layout args so they match barrier endpoints.
        /// </summary>
        public static ImageLayout NormalizeLayout(ImageLayout layout)
        {
            if (!UnifiedImageLayoutsEnabled) return layout;
            return layout switch
            {
                ImageLayout.Undefined => ImageLayout.Undefined,
                ImageLayout.PresentSrcKhr => ImageLayout.PresentSrcKhr,
                ImageLayout.Preinitialized => ImageLayout.Preinitialized,
                _ => ImageLayout.General,
            };
        }

        /// <summary>
        /// Restricts shader stage bits used in inferred barriers to features enabled on the logical device.
        /// </summary>
        public static void ConfigureDeviceFeatures(in PhysicalDeviceFeatures features, bool rayTracingPipeline)
        {
            _shaderReadStages =
                PipelineStageFlags2.VertexShaderBit |
                PipelineStageFlags2.FragmentShaderBit |
                PipelineStageFlags2.ComputeShaderBit;

            if (features.GeometryShader)
                _shaderReadStages |= PipelineStageFlags2.GeometryShaderBit;
            if (features.TessellationShader)
            {
                _shaderReadStages |= PipelineStageFlags2.TessellationControlShaderBit;
                _shaderReadStages |= PipelineStageFlags2.TessellationEvaluationShaderBit;
            }
            if (rayTracingPipeline)
                _shaderReadStages |= PipelineStageFlags2.RayTracingShaderBitKhr;
        }

        public static PipelineStageFlags2 ToStage2(PipelineStageFlags stage) => (PipelineStageFlags2)stage;
        public static AccessFlags2 ToAccess2(AccessFlags access) => (AccessFlags2)access;

        /// <summary>
        /// Maps access flags to the pipeline stages that may perform those accesses (Vulkan 1.3 sync2 rules).
        /// </summary>
        public static PipelineStageFlags2 StagesForAccess(AccessFlags2 access, bool source)
        {
            if (access == 0)
                return source ? PipelineStageFlags2.TopOfPipeBit : PipelineStageFlags2.BottomOfPipeBit;

            PipelineStageFlags2 stages = 0;

            if ((access & AccessFlags2.IndirectCommandReadBit) != 0)
                stages |= PipelineStageFlags2.DrawIndirectBit;
            if ((access & AccessFlags2.IndexReadBit) != 0)
                stages |= PipelineStageFlags2.IndexInputBit | PipelineStageFlags2.VertexInputBit;
            if ((access & AccessFlags2.VertexAttributeReadBit) != 0)
                stages |= PipelineStageFlags2.VertexAttributeInputBit;
            if ((access & AccessFlags2.UniformReadBit) != 0)
                stages |= ShaderReadStages;
            if ((access & AccessFlags2.InputAttachmentReadBit) != 0)
                stages |= PipelineStageFlags2.FragmentShaderBit;
            if ((access & AccessFlags2.ShaderReadBit) != 0)
                stages |= ShaderReadStages;
            if ((access & AccessFlags2.ShaderWriteBit) != 0)
                stages |= ShaderWriteStages;
            if ((access & AccessFlags2.ColorAttachmentReadBit) != 0)
                stages |= PipelineStageFlags2.ColorAttachmentOutputBit;
            if ((access & AccessFlags2.ColorAttachmentWriteBit) != 0)
                stages |= PipelineStageFlags2.ColorAttachmentOutputBit;
            if ((access & AccessFlags2.DepthStencilAttachmentReadBit) != 0)
                stages |= PipelineStageFlags2.EarlyFragmentTestsBit | PipelineStageFlags2.LateFragmentTestsBit;
            if ((access & AccessFlags2.DepthStencilAttachmentWriteBit) != 0)
                stages |= PipelineStageFlags2.EarlyFragmentTestsBit | PipelineStageFlags2.LateFragmentTestsBit;
            if ((access & AccessFlags2.TransferReadBit) != 0)
                stages |= PipelineStageFlags2.TransferBit;
            if ((access & AccessFlags2.TransferWriteBit) != 0)
                stages |= PipelineStageFlags2.TransferBit;
            if ((access & AccessFlags2.HostReadBit) != 0)
                stages |= PipelineStageFlags2.HostBit;
            if ((access & AccessFlags2.HostWriteBit) != 0)
                stages |= PipelineStageFlags2.HostBit;
            if ((access & AccessFlags2.MemoryReadBit) != 0)
                stages |= PipelineStageFlags2.AllCommandsBit;
            if ((access & AccessFlags2.MemoryWriteBit) != 0)
                stages |= PipelineStageFlags2.AllCommandsBit;
            if ((access & AccessFlags2.AccelerationStructureReadBitKhr) != 0)
                stages |= PipelineStageFlags2.AccelerationStructureBuildBitKhr | PipelineStageFlags2.RayTracingShaderBitKhr;
            if ((access & AccessFlags2.AccelerationStructureWriteBitKhr) != 0)
                stages |= PipelineStageFlags2.AccelerationStructureBuildBitKhr;
            if ((access & AccessFlags2.FragmentShadingRateAttachmentReadBitKhr) != 0)
                stages |= PipelineStageFlags2.FragmentShadingRateAttachmentBitKhr;

            if (stages == 0)
                return source ? PipelineStageFlags2.TopOfPipeBit : PipelineStageFlags2.BottomOfPipeBit;

            return stages;
        }

        public static PipelineStageFlags2 StagesForLayoutTransition(ImageLayout oldLayout, ImageLayout newLayout, bool source)
        {
            if (oldLayout == newLayout)
                return 0;

            if (source)
            {
                return oldLayout switch
                {
                    ImageLayout.Undefined => PipelineStageFlags2.TopOfPipeBit,
                    ImageLayout.TransferDstOptimal => PipelineStageFlags2.TransferBit,
                    ImageLayout.ColorAttachmentOptimal => PipelineStageFlags2.ColorAttachmentOutputBit,
                    ImageLayout.DepthStencilAttachmentOptimal => PipelineStageFlags2.LateFragmentTestsBit,
                    ImageLayout.TransferSrcOptimal => PipelineStageFlags2.TransferBit,
                    ImageLayout.ShaderReadOnlyOptimal => PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit,
                    ImageLayout.General => ShaderWriteStages | PipelineStageFlags2.ColorAttachmentOutputBit,
                    _ => PipelineStageFlags2.AllCommandsBit,
                };
            }

            return newLayout switch
            {
                ImageLayout.TransferDstOptimal => PipelineStageFlags2.TransferBit,
                ImageLayout.TransferSrcOptimal => PipelineStageFlags2.TransferBit,
                ImageLayout.ColorAttachmentOptimal => PipelineStageFlags2.ColorAttachmentOutputBit,
                ImageLayout.DepthStencilAttachmentOptimal => PipelineStageFlags2.EarlyFragmentTestsBit | PipelineStageFlags2.LateFragmentTestsBit,
                ImageLayout.DepthStencilReadOnlyOptimal => PipelineStageFlags2.EarlyFragmentTestsBit | PipelineStageFlags2.LateFragmentTestsBit,
                ImageLayout.ShaderReadOnlyOptimal => PipelineStageFlags2.FragmentShaderBit,
                ImageLayout.General => ShaderReadStages | PipelineStageFlags2.ColorAttachmentOutputBit,
                _ => PipelineStageFlags2.AllCommandsBit,
            };
        }

        private static PipelineStageFlags2 ResolveSrcStages(AccessFlags2 access, ImageLayout oldLayout, ImageLayout newLayout)
        {
            PipelineStageFlags2 stages = StagesForAccess(access, source: true);
            PipelineStageFlags2 layoutStages = StagesForLayoutTransition(oldLayout, newLayout, source: true);
            if (layoutStages != 0)
                stages = access == 0 ? layoutStages : stages | layoutStages;
            return stages;
        }

        private static PipelineStageFlags2 ResolveDstStages(AccessFlags2 access, ImageLayout oldLayout, ImageLayout newLayout)
        {
            PipelineStageFlags2 stages = StagesForAccess(access, source: false);
            PipelineStageFlags2 layoutStages = StagesForLayoutTransition(oldLayout, newLayout, source: false);
            if (layoutStages != 0)
                stages = access == 0 ? layoutStages : stages | layoutStages;
            return stages;
        }

        private static MemoryBarrier2 BuildMemoryBarrier2(
            MemoryBarrier barrier,
            PipelineStageFlags2? srcOverride = null,
            PipelineStageFlags2? dstOverride = null)
        {
            var srcAccess = ToAccess2(barrier.SrcAccessMask);
            var dstAccess = ToAccess2(barrier.DstAccessMask);
            return new MemoryBarrier2
            {
                SType = StructureType.MemoryBarrier2,
                SrcStageMask = srcOverride ?? StagesForAccess(srcAccess, source: true),
                DstStageMask = dstOverride ?? StagesForAccess(dstAccess, source: false),
                SrcAccessMask = srcAccess,
                DstAccessMask = dstAccess,
            };
        }

        private static BufferMemoryBarrier2 BuildBufferBarrier2(
            BufferMemoryBarrier barrier,
            PipelineStageFlags2? srcOverride = null,
            PipelineStageFlags2? dstOverride = null)
        {
            var srcAccess = ToAccess2(barrier.SrcAccessMask);
            var dstAccess = ToAccess2(barrier.DstAccessMask);
            return new BufferMemoryBarrier2
            {
                SType = StructureType.BufferMemoryBarrier2,
                SrcStageMask = srcOverride ?? StagesForAccess(srcAccess, source: true),
                DstStageMask = dstOverride ?? StagesForAccess(dstAccess, source: false),
                SrcAccessMask = srcAccess,
                DstAccessMask = dstAccess,
                SrcQueueFamilyIndex = barrier.SrcQueueFamilyIndex,
                DstQueueFamilyIndex = barrier.DstQueueFamilyIndex,
                Buffer = barrier.Buffer,
                Offset = barrier.Offset,
                Size = barrier.Size,
            };
        }

        private static ImageMemoryBarrier2 BuildImageBarrier2(
            ImageMemoryBarrier barrier,
            PipelineStageFlags2? srcOverride = null,
            PipelineStageFlags2? dstOverride = null)
        {
            var srcAccess = ToAccess2(barrier.SrcAccessMask);
            var dstAccess = ToAccess2(barrier.DstAccessMask);

            // Stage resolution uses the *original* layouts so that TransferSrc/Dst still map
            // to TransferBit etc. — the normalization below only collapses the layout fields
            // that the driver observes for the transition itself.
            var srcStages = srcOverride ?? ResolveSrcStages(srcAccess, barrier.OldLayout, barrier.NewLayout);
            var dstStages = dstOverride ?? ResolveDstStages(dstAccess, barrier.OldLayout, barrier.NewLayout);

            var oldLayout = NormalizeLayout(barrier.OldLayout);
            var newLayout = NormalizeLayout(barrier.NewLayout);

            // Default C# structs leave queue-family indices at 0. For non-transfer barriers
            // Vulkan expects IGNORE; leaving 0 can be misread as a transfer involving QF 0.
            uint srcQf = barrier.SrcQueueFamilyIndex;
            uint dstQf = barrier.DstQueueFamilyIndex;
            if (srcQf == 0 && dstQf == 0)
            {
                srcQf = Vk.QueueFamilyIgnored;
                dstQf = Vk.QueueFamilyIgnored;
            }

            return new ImageMemoryBarrier2
            {
                SType = StructureType.ImageMemoryBarrier2,
                SrcStageMask = srcStages,
                DstStageMask = dstStages,
                SrcAccessMask = srcAccess,
                DstAccessMask = dstAccess,
                OldLayout = oldLayout,
                NewLayout = newLayout,
                SrcQueueFamilyIndex = srcQf,
                DstQueueFamilyIndex = dstQf,
                Image = barrier.Image,
                SubresourceRange = barrier.SubresourceRange,
            };
        }

        public static void PipelineBarrier2(
            Vk vk, CommandBuffer cmd, DependencyInfo dependencyInfo)
        {
            vk.CmdPipelineBarrier2(cmd, &dependencyInfo);
        }

        public static void PipelineBarrier2(
            Vk vk, CommandBuffer cmd,
            DependencyFlags dependencyFlags,
            ReadOnlySpan<MemoryBarrier2> memoryBarriers,
            ReadOnlySpan<BufferMemoryBarrier2> bufferBarriers,
            ReadOnlySpan<ImageMemoryBarrier2> imageBarriers)
        {
            if (memoryBarriers.Length > MaxBarriersPerBatch ||
                bufferBarriers.Length > MaxBarriersPerBatch ||
                imageBarriers.Length > MaxBarriersPerBatch)
            {
                throw new InvalidOperationException(
                    $"VulkanSync supports at most {MaxBarriersPerBatch} barriers per type.");
            }

            fixed (MemoryBarrier2* pMemory = memoryBarriers)
            fixed (BufferMemoryBarrier2* pBuffer = bufferBarriers)
            fixed (ImageMemoryBarrier2* pImage = imageBarriers)
            {
                var dependencyInfo = new DependencyInfo
                {
                    SType = StructureType.DependencyInfo,
                    DependencyFlags = dependencyFlags,
                    MemoryBarrierCount = (uint)memoryBarriers.Length,
                    PMemoryBarriers = memoryBarriers.Length > 0 ? pMemory : null,
                    BufferMemoryBarrierCount = (uint)bufferBarriers.Length,
                    PBufferMemoryBarriers = bufferBarriers.Length > 0 ? pBuffer : null,
                    ImageMemoryBarrierCount = (uint)imageBarriers.Length,
                    PImageMemoryBarriers = imageBarriers.Length > 0 ? pImage : null,
                };
                vk.CmdPipelineBarrier2(cmd, &dependencyInfo);
            }
        }

        /// <summary>
        /// Issues sync2 barriers with per-barrier inferred stage masks.
        /// </summary>
        public static void SubmitBarriers(
            Vk vk, CommandBuffer cmd,
            DependencyFlags dependencyFlags,
            uint memoryBarrierCount, MemoryBarrier* pMemoryBarriers,
            uint bufferMemoryBarrierCount, BufferMemoryBarrier* pBufferMemoryBarriers,
            uint imageMemoryBarrierCount, ImageMemoryBarrier* pImageMemoryBarriers)
        {
            if (memoryBarrierCount > MaxBarriersPerBatch ||
                bufferMemoryBarrierCount > MaxBarriersPerBatch ||
                imageMemoryBarrierCount > MaxBarriersPerBatch)
            {
                throw new InvalidOperationException(
                    $"VulkanSync.SubmitBarriers supports at most {MaxBarriersPerBatch} barriers per type.");
            }

            Span<MemoryBarrier2> memorySpan = default;
            Span<BufferMemoryBarrier2> bufferSpan = default;
            Span<ImageMemoryBarrier2> imageSpan = default;

            if (memoryBarrierCount > 0)
            {
                memorySpan = stackalloc MemoryBarrier2[(int)memoryBarrierCount];
                for (uint i = 0; i < memoryBarrierCount; i++)
                    memorySpan[(int)i] = BuildMemoryBarrier2(pMemoryBarriers[i]);
            }

            if (bufferMemoryBarrierCount > 0)
            {
                bufferSpan = stackalloc BufferMemoryBarrier2[(int)bufferMemoryBarrierCount];
                for (uint i = 0; i < bufferMemoryBarrierCount; i++)
                    bufferSpan[(int)i] = BuildBufferBarrier2(pBufferMemoryBarriers[i]);
            }

            if (imageMemoryBarrierCount > 0)
            {
                imageSpan = stackalloc ImageMemoryBarrier2[(int)imageMemoryBarrierCount];
                int written = 0;
                for (uint i = 0; i < imageMemoryBarrierCount; i++)
                {
                    if (pImageMemoryBarriers[i].Image.Handle == 0)
                        continue;
                    imageSpan[written++] = BuildImageBarrier2(pImageMemoryBarriers[i]);
                }
                imageSpan = imageSpan.Slice(0, written);
            }

            if (imageSpan.Length == 0 && memorySpan.Length == 0 && bufferSpan.Length == 0)
                return;

            PipelineBarrier2(vk, cmd, dependencyFlags, memorySpan, bufferSpan, imageSpan);
        }

        public static void MemoryBarrier(
            Vk vk, CommandBuffer cmd,
            AccessFlags srcAccess, AccessFlags dstAccess,
            DependencyFlags dependencyFlags = 0,
            PipelineStageFlags2? srcStageOverride = null,
            PipelineStageFlags2? dstStageOverride = null)
        {
            var barrier = new MemoryBarrier
            {
                SType = StructureType.MemoryBarrier,
                SrcAccessMask = srcAccess,
                DstAccessMask = dstAccess,
            };
            var barrier2 = BuildMemoryBarrier2(barrier, srcStageOverride, dstStageOverride);
            PipelineBarrier2(vk, cmd, dependencyFlags, stackalloc MemoryBarrier2[] { barrier2 }, default, default);
        }

        public static void ImageBarrier(
            Vk vk, CommandBuffer cmd,
            ImageMemoryBarrier barrier,
            DependencyFlags dependencyFlags = 0,
            PipelineStageFlags2? srcStageOverride = null,
            PipelineStageFlags2? dstStageOverride = null)
        {
            var barrier2 = BuildImageBarrier2(barrier, srcStageOverride, dstStageOverride);
            PipelineBarrier2(vk, cmd, dependencyFlags, default, default, stackalloc ImageMemoryBarrier2[] { barrier2 });
        }

        public static void BufferBarriers(
            Vk vk, CommandBuffer cmd,
            ReadOnlySpan<BufferMemoryBarrier> barriers,
            DependencyFlags dependencyFlags = 0,
            PipelineStageFlags2? srcStageOverride = null,
            PipelineStageFlags2? dstStageOverride = null)
        {
            if (barriers.Length == 0)
                return;

            Span<BufferMemoryBarrier2> bufferSpan = stackalloc BufferMemoryBarrier2[barriers.Length];
            for (int i = 0; i < barriers.Length; i++)
                bufferSpan[i] = BuildBufferBarrier2(barriers[i], srcStageOverride, dstStageOverride);

            PipelineBarrier2(vk, cmd, dependencyFlags, default, bufferSpan, default);
        }

        public static void ImageBarriers(
            Vk vk, CommandBuffer cmd,
            ReadOnlySpan<ImageMemoryBarrier> barriers,
            DependencyFlags dependencyFlags = 0,
            PipelineStageFlags2? srcStageOverride = null,
            PipelineStageFlags2? dstStageOverride = null)
        {
            if (barriers.Length == 0)
                return;

            Span<ImageMemoryBarrier2> imageSpan = stackalloc ImageMemoryBarrier2[barriers.Length];
            for (int i = 0; i < barriers.Length; i++)
                imageSpan[i] = BuildImageBarrier2(barriers[i], srcStageOverride, dstStageOverride);

            PipelineBarrier2(vk, cmd, dependencyFlags, default, default, imageSpan);
        }

        /// <summary>
        /// Issues buffer and image barriers in one sync2 dependency with per-barrier stage masks.
        /// </summary>
        public static void Barriers(
            Vk vk, CommandBuffer cmd,
            ReadOnlySpan<BufferMemoryBarrier> bufferBarriers,
            ReadOnlySpan<ImageMemoryBarrier> imageBarriers,
            DependencyFlags dependencyFlags = 0)
        {
            Span<BufferMemoryBarrier2> bufferSpan = default;
            Span<ImageMemoryBarrier2> imageSpan = default;

            if (bufferBarriers.Length > 0)
            {
                bufferSpan = stackalloc BufferMemoryBarrier2[bufferBarriers.Length];
                for (int i = 0; i < bufferBarriers.Length; i++)
                    bufferSpan[i] = BuildBufferBarrier2(bufferBarriers[i]);
            }

            if (imageBarriers.Length > 0)
            {
                imageSpan = stackalloc ImageMemoryBarrier2[imageBarriers.Length];
                for (int i = 0; i < imageBarriers.Length; i++)
                    imageSpan[i] = BuildImageBarrier2(imageBarriers[i]);
            }

            PipelineBarrier2(vk, cmd, dependencyFlags, default, bufferSpan, imageSpan);
        }

        private static AccessFlags AccessForLayout(ImageLayout layout, bool write)
        {
            return layout switch
            {
                ImageLayout.Undefined => 0,
                ImageLayout.ColorAttachmentOptimal => write
                    ? AccessFlags.ColorAttachmentWriteBit
                    : AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit,
                ImageLayout.DepthStencilAttachmentOptimal => write
                    ? AccessFlags.DepthStencilAttachmentWriteBit
                    : AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit,
                ImageLayout.DepthStencilReadOnlyOptimal => AccessFlags.DepthStencilAttachmentReadBit,
                ImageLayout.TransferSrcOptimal => AccessFlags.TransferReadBit,
                ImageLayout.TransferDstOptimal => AccessFlags.TransferWriteBit,
                ImageLayout.ShaderReadOnlyOptimal => AccessFlags.ShaderReadBit,
                ImageLayout.General => write
                    ? AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit
                    : AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentReadBit,
                _ => write ? AccessFlags.MemoryWriteBit : AccessFlags.MemoryReadBit
            };
        }

        /// <summary>
        /// Shared image layout transition helper used by raster and RT paths.
        /// </summary>
        public static void TransitionImageLayout(
            Vk vk, CommandBuffer cmd, Image image, Format format,
            ImageLayout oldLayout, ImageLayout newLayout,
            ImageAspectFlags aspect = ImageAspectFlags.ColorBit,
            uint mipLevels = 1, uint layerCount = 1,
            bool isComputeCommandBuffer = false)
        {
            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = oldLayout,
                NewLayout = newLayout,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(aspect, 0, mipLevels, 0, layerCount),
            };

            PipelineStageFlags2? srcOverride = null;
            PipelineStageFlags2? dstOverride = null;

            if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.General)
            {
                barrier.SrcAccessMask = 0;
                if (isComputeCommandBuffer)
                {
                    barrier.DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit;
                    dstOverride = PipelineStageFlags2.ComputeShaderBit;
                }
                else
                {
                    barrier.DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit;
                    dstOverride = PipelineStageFlags2.FragmentShaderBit |
                                    PipelineStageFlags2.ComputeShaderBit |
                                    PipelineStageFlags2.ColorAttachmentOutputBit;
                }
            }
            else if (oldLayout == ImageLayout.General && newLayout == ImageLayout.ShaderReadOnlyOptimal)
            {
                barrier.SrcAccessMask = AccessFlags.ShaderWriteBit;
                barrier.DstAccessMask = AccessFlags.ShaderReadBit;
                srcOverride = isComputeCommandBuffer
                    ? PipelineStageFlags2.ComputeShaderBit
                    : PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.ColorAttachmentOutputBit;
                dstOverride = isComputeCommandBuffer
                    ? PipelineStageFlags2.ComputeShaderBit
                    : PipelineStageFlags2.FragmentShaderBit;
            }
            else if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.TransferDstOptimal)
            {
                barrier.SrcAccessMask = 0;
                barrier.DstAccessMask = AccessFlags.TransferWriteBit;
            }
            else if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.DepthStencilAttachmentOptimal)
            {
                barrier.SrcAccessMask = 0;
                barrier.DstAccessMask = AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit;
            }
            else if (oldLayout == ImageLayout.TransferDstOptimal && newLayout == ImageLayout.ShaderReadOnlyOptimal)
            {
                barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
                barrier.DstAccessMask = AccessFlags.ShaderReadBit;
            }
            else if (oldLayout == ImageLayout.ShaderReadOnlyOptimal && newLayout == ImageLayout.TransferSrcOptimal)
            {
                barrier.SrcAccessMask = AccessFlags.ShaderReadBit;
                barrier.DstAccessMask = AccessFlags.TransferReadBit;
                srcOverride = PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit;
                dstOverride = PipelineStageFlags2.TransferBit;
            }
            else if (oldLayout == ImageLayout.TransferSrcOptimal && newLayout == ImageLayout.ShaderReadOnlyOptimal)
            {
                barrier.SrcAccessMask = AccessFlags.TransferReadBit;
                barrier.DstAccessMask = AccessFlags.ShaderReadBit;
                srcOverride = PipelineStageFlags2.TransferBit;
                dstOverride = isComputeCommandBuffer
                    ? PipelineStageFlags2.ComputeShaderBit
                    : PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit;
            }
            else if (oldLayout == ImageLayout.General && newLayout == ImageLayout.ColorAttachmentOptimal)
            {
                barrier.SrcAccessMask = AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit;
                barrier.DstAccessMask = AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit;
                srcOverride = PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.ColorAttachmentOutputBit;
                dstOverride = PipelineStageFlags2.ColorAttachmentOutputBit;
            }
            else if (oldLayout == ImageLayout.ColorAttachmentOptimal && newLayout == ImageLayout.General)
            {
                barrier.SrcAccessMask = AccessFlags.ColorAttachmentWriteBit;
                barrier.DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit;
                srcOverride = PipelineStageFlags2.ColorAttachmentOutputBit;
                dstOverride = PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit;
            }
            else if (oldLayout == ImageLayout.ColorAttachmentOptimal && newLayout == ImageLayout.ShaderReadOnlyOptimal)
            {
                barrier.SrcAccessMask = AccessFlags.ColorAttachmentWriteBit;
                barrier.DstAccessMask = AccessFlags.ShaderReadBit;
                srcOverride = PipelineStageFlags2.ColorAttachmentOutputBit;
                dstOverride = PipelineStageFlags2.FragmentShaderBit;
            }
            else if (oldLayout == ImageLayout.ShaderReadOnlyOptimal && newLayout == ImageLayout.DepthStencilAttachmentOptimal)
            {
                barrier.SrcAccessMask = AccessFlags.ShaderReadBit;
                barrier.DstAccessMask = AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit;
                srcOverride = PipelineStageFlags2.FragmentShaderBit;
            }
            else if (oldLayout == ImageLayout.ShaderReadOnlyOptimal && newLayout == ImageLayout.DepthStencilReadOnlyOptimal)
            {
                barrier.SrcAccessMask = AccessFlags.ShaderReadBit;
                barrier.DstAccessMask = AccessFlags.DepthStencilAttachmentReadBit;
                srcOverride = PipelineStageFlags2.FragmentShaderBit;
            }
            else if (oldLayout == ImageLayout.DepthStencilAttachmentOptimal && newLayout == ImageLayout.ShaderReadOnlyOptimal)
            {
                barrier.SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit;
                barrier.DstAccessMask = AccessFlags.ShaderReadBit;
                srcOverride = PipelineStageFlags2.LateFragmentTestsBit;
                dstOverride = PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit;
            }
            else if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.ColorAttachmentOptimal)
            {
                barrier.SrcAccessMask = 0;
                barrier.DstAccessMask = AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit;
                dstOverride = PipelineStageFlags2.ColorAttachmentOutputBit;
            }
            else if (oldLayout == ImageLayout.ColorAttachmentOptimal && newLayout == ImageLayout.TransferSrcOptimal)
            {
                barrier.SrcAccessMask = AccessFlags.ColorAttachmentWriteBit;
                barrier.DstAccessMask = AccessFlags.TransferReadBit;
                srcOverride = PipelineStageFlags2.ColorAttachmentOutputBit;
                dstOverride = PipelineStageFlags2.TransferBit;
            }
            else if (oldLayout == ImageLayout.TransferSrcOptimal && newLayout == ImageLayout.ColorAttachmentOptimal)
            {
                barrier.SrcAccessMask = AccessFlags.TransferReadBit;
                barrier.DstAccessMask = AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit;
                srcOverride = PipelineStageFlags2.TransferBit;
                dstOverride = PipelineStageFlags2.ColorAttachmentOutputBit;
            }
            else if (oldLayout == ImageLayout.ShaderReadOnlyOptimal && newLayout == ImageLayout.TransferDstOptimal)
            {
                barrier.SrcAccessMask = AccessFlags.ShaderReadBit;
                barrier.DstAccessMask = AccessFlags.TransferWriteBit;
                srcOverride = PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit;
                dstOverride = PipelineStageFlags2.TransferBit;
            }
            else
            {
                // Unmatched pairs used to emit 0/0 access — AMD hangs on those layout transitions.
                barrier.SrcAccessMask = AccessForLayout(oldLayout, write: true);
                barrier.DstAccessMask = AccessForLayout(newLayout, write: false);
            }

            ImageBarrier(vk, cmd, barrier, srcStageOverride: srcOverride, dstStageOverride: dstOverride);
        }
    }
}
