using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Draw;
using Virtual3D.Vulkan;

namespace Virtual3D.UI
{
    /// <summary>
    /// Renders drag-preview UI into a shared offscreen target on the main Vulkan device,
    /// then readbacks pixels for a CPU layered OS window (no second swapchain).
    /// </summary>
    internal static unsafe class DragPreviewBitmapCapture
    {
        private static Draw2D? _renderer;
        private static VulkanCommandPool? _commandPool;
        private static VulkanCommandBuffer? _commandBuffer;
        private static Fence _submitFence;
        private static bool _submitFenceReady;
        private static Image _colorImage;
        private static DeviceMemory _colorMemory;
        private static ImageView _colorView;
        private static uint _width;
        private static uint _height;
        private static bool _resourcesReady;

        public static bool TryCapture(
            Action<Draw2D, Vector2> drawContent,
            Vector2 clientSize,
            out byte[] premultipliedBgra,
            out int width,
            out int height)
        {
            premultipliedBgra = Array.Empty<byte>();
            width = 0;
            height = 0;

            var ctx = VulkanEngine.Context;
            var rt = VulkanRTManager.Current;
            if (ctx == null || rt == null || drawContent == null)
                return false;

            int w = Math.Max(32, (int)MathF.Round(clientSize.X));
            int h = Math.Max(24, (int)MathF.Round(clientSize.Y));

            try
            {
                EnsureCommandResources(ctx);
                EnsureResources(ctx, (uint)w, (uint)h);

                _renderer ??= new Draw2D(w, h);
                _renderer.Resize(w, h);

                var theme = GameUI.CurrentTheme;
                var size = new Vector2(w, h);

                WaitForSubmitFence(ctx);
                _commandBuffer!.Begin(CommandBufferUsageFlags.OneTimeSubmitBit);
                _renderer.Begin(_commandBuffer, BlendMode.Alpha);
                _renderer.BeginOffscreen(_colorView, (uint)w, (uint)h);
                _renderer.DrawRoundedRect(new Vector2(3, 3), size, new Vector4(0, 0, 0, 0.35f), 6f);
                _renderer.DrawRoundedRectGradientVertical(
                    Vector2.Zero, size,
                    theme.DragPreviewBgTopColor,
                    theme.DragPreviewBgBottomColor,
                    6f);
                _renderer.DrawRoundedRectOutline(Vector2.Zero, size, theme.DragPreviewBorderColor, 6f, 1.2f);
                drawContent(_renderer, new Vector2(4, 4));
                _renderer.EndOffscreen();
                _commandBuffer.End();

                // Drain ALL queues (graphics + compute) before submitting the drag-preview
                // command buffer.  Compute work (terrain shaders, post-process) running on
                // the compute queue is NOT visible to QueueWaitIdle (graphics queue only).
                // A deferred compute-queue error can make the very next graphics submit return
                // ErrorDeviceLost even though the graphics queue itself was idle.
                // SafeDeviceWaitIdle calls vkDeviceWaitIdle, which covers every queue family.
                ctx.SafeDeviceWaitIdle();

                Fence fence = _submitFence;
                ctx.SafeSubmit(_commandBuffer.Handle, fence);
                ctx.Vk.WaitForFences(ctx.Device, 1, &fence, true, ulong.MaxValue);

                premultipliedBgra = ReadbackPremultipliedBgra(ctx, rt, (uint)w, (uint)h);
                width = w;
                height = h;
                return premultipliedBgra.Length > 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DragPreview] Offscreen capture failed: {ex.Message}");
                return false;
            }
        }

        public static void Dispose()
        {
            _renderer?.Dispose();
            _renderer = null;
            ReleaseCommandResources();
            ReleaseImageResources();
        }

        private static void EnsureCommandResources(VulkanRTContext ctx)
        {
            if (_commandBuffer != null) return;

            _commandPool = new VulkanCommandPool(ctx);
            _commandBuffer = _commandPool.AllocateCommandBuffer();

            var fenceInfo = new FenceCreateInfo
            {
                SType = StructureType.FenceCreateInfo,
                Flags = FenceCreateFlags.SignaledBit
            };
            if (ctx.Vk.CreateFence(ctx.Device, &fenceInfo, null, out _submitFence) != Result.Success)
                throw new InvalidOperationException("Failed to create drag-preview fence.");
            _submitFenceReady = true;
        }

        private static void WaitForSubmitFence(VulkanRTContext ctx)
        {
            if (!_submitFenceReady) return;
            fixed (Fence* pFence = &_submitFence)
            {
                ctx.Vk.WaitForFences(ctx.Device, 1, pFence, true, ulong.MaxValue);
                ctx.Vk.ResetFences(ctx.Device, 1, pFence);
            }
        }

        private static void ReleaseCommandResources()
        {
            var ctx = VulkanEngine.Context;
            if (ctx != null && _submitFenceReady)
            {
                ctx.Vk.DestroyFence(ctx.Device, _submitFence, null);
                _submitFence = default;
                _submitFenceReady = false;
            }

            _commandBuffer?.Dispose();
            _commandBuffer = null;
            _commandPool?.Dispose();
            _commandPool = null;
        }

        private static void EnsureResources(VulkanRTContext ctx, uint width, uint height)
        {
            if (_resourcesReady && _width == width && _height == height)
                return;

            ReleaseImageResources();

            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = VulkanEngine.Swapchain.ImageFormat,
                Extent = new Extent3D(width, height, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferSrcBit,
                SharingMode = SharingMode.Exclusive,
                InitialLayout = ImageLayout.Undefined
            };

            if (ctx.Vk.CreateImage(ctx.Device, &imageInfo, null, out _colorImage) != Result.Success)
                throw new InvalidOperationException("Failed to create drag-preview offscreen image.");

            ctx.Vk.GetImageMemoryRequirements(ctx.Device, _colorImage, out var memReqs);
            var allocInfo = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = memReqs.Size,
                MemoryTypeIndex = ctx.FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            if (ctx.Vk.AllocateMemory(ctx.Device, &allocInfo, null, out _colorMemory) != Result.Success)
                throw new InvalidOperationException("Failed to allocate drag-preview offscreen image memory.");
            ctx.Vk.BindImageMemory(ctx.Device, _colorImage, _colorMemory, 0);

            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = _colorImage,
                ViewType = ImageViewType.Type2D,
                Format = VulkanEngine.Swapchain.ImageFormat,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            if (ctx.Vk.CreateImageView(ctx.Device, &viewInfo, null, out _colorView) != Result.Success)
                throw new InvalidOperationException("Failed to create drag-preview offscreen image view.");

            VulkanRTManager.Current?.ExecuteOneTimeCommands(cmd =>
            {
                var barrier = new ImageMemoryBarrier
                {
                    SType = StructureType.ImageMemoryBarrier,
                    OldLayout = ImageLayout.Undefined,
                    NewLayout = ImageLayout.ColorAttachmentOptimal,
                    Image = _colorImage,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                    DstAccessMask = AccessFlags.ColorAttachmentWriteBit
                };
                VulkanSync.SubmitBarriers(ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier);
            });

            _width = width;
            _height = height;
            _resourcesReady = true;
        }

        private static byte[] ReadbackPremultipliedBgra(VulkanRTContext ctx, VulkanRTManager rt, uint width, uint height)
        {
            ulong rowPitch = (ulong)width * 4;
            ulong imageSize = rowPitch * height;

            using var staging = new VulkanBuffer(ctx.Vk, ctx.Device, ctx.PhysicalDevice, imageSize,
                BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

            rt.ExecuteOneTimeCommands(cmd =>
            {
                var toSrc = new ImageMemoryBarrier
                {
                    SType = StructureType.ImageMemoryBarrier,
                    OldLayout = ImageLayout.ColorAttachmentOptimal,
                    NewLayout = ImageLayout.TransferSrcOptimal,
                    Image = _colorImage,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                    SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
                    DstAccessMask = AccessFlags.TransferReadBit
                };
                VulkanSync.SubmitBarriers(ctx.Vk, cmd, 0, 0, null, 0, null, 1, &toSrc);

                var region = new BufferImageCopy
                {
                    ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                    ImageExtent = new Extent3D(width, height, 1)
                };
                ctx.Vk.CmdCopyImageToBuffer(cmd, _colorImage, ImageLayout.TransferSrcOptimal, staging.Buffer, 1, &region);

                var back = new ImageMemoryBarrier
                {
                    SType = StructureType.ImageMemoryBarrier,
                    OldLayout = ImageLayout.TransferSrcOptimal,
                    NewLayout = ImageLayout.ColorAttachmentOptimal,
                    Image = _colorImage,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                    SrcAccessMask = AccessFlags.TransferReadBit,
                    DstAccessMask = AccessFlags.ColorAttachmentWriteBit
                };
                VulkanSync.SubmitBarriers(ctx.Vk, cmd, 0, 0, null, 0, null, 1, &back);
            });

            int imageBytes = checked((int)imageSize);
            var rgba = new byte[imageBytes];
            System.Buffer.MemoryCopy(staging.MappedData, Unsafe.AsPointer(ref MemoryMarshal.GetReference(rgba.AsSpan())), imageSize, imageSize);

            var bgra = new byte[imageBytes];
            // The offscreen image shares the on-screen top-down projection, and the layered
            // window DIB is top-down too, so rows map 1:1. (No vertical flip: flipping here
            // turned the preview upside-down - text rendered above the icon and mirrored.)
            bool swapRedBlue = VulkanEngine.Swapchain.ImageFormat == Format.R8G8B8A8Unorm || 
                               VulkanEngine.Swapchain.ImageFormat == Format.R8G8B8A8Srgb;

            for (int y = 0; y < height; y++)
            {
                int srcRow = (int)((ulong)y * rowPitch);
                int dstRow = srcRow;
                for (int x = 0; x < width; x++)
                {
                    int si = srcRow + x * 4;
                    int di = dstRow + x * 4;
                    float a = rgba[si + 3] / 255f;
                    if (swapRedBlue)
                    {
                        bgra[di + 0] = (byte)Math.Clamp((int)MathF.Round(rgba[si + 2] * a), 0, 255);
                        bgra[di + 1] = (byte)Math.Clamp((int)MathF.Round(rgba[si + 1] * a), 0, 255);
                        bgra[di + 2] = (byte)Math.Clamp((int)MathF.Round(rgba[si + 0] * a), 0, 255);
                    }
                    else
                    {
                        bgra[di + 0] = (byte)Math.Clamp((int)MathF.Round(rgba[si + 0] * a), 0, 255);
                        bgra[di + 1] = (byte)Math.Clamp((int)MathF.Round(rgba[si + 1] * a), 0, 255);
                        bgra[di + 2] = (byte)Math.Clamp((int)MathF.Round(rgba[si + 2] * a), 0, 255);
                    }
                    bgra[di + 3] = rgba[si + 3];
                }
            }

            return bgra;
        }

        private static void ReleaseImageResources()
        {
            var ctx = VulkanEngine.Context;
            if (ctx == null || !_resourcesReady)
            {
                _resourcesReady = false;
                return;
            }

            if (_colorView.Handle != 0)
            {
                ctx.Vk.DestroyImageView(ctx.Device, _colorView, null);
                _colorView = default;
            }
            if (_colorImage.Handle != 0)
            {
                ctx.Vk.DestroyImage(ctx.Device, _colorImage, null);
                _colorImage = default;
            }
            if (_colorMemory.Handle != 0)
            {
                ctx.Vk.FreeMemory(ctx.Device, _colorMemory, null);
                _colorMemory = default;
            }

            _resourcesReady = false;
            _width = 0;
            _height = 0;
        }
    }
}
