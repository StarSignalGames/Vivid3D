using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Vivid3D.Draw;
using Vivid3D.Vulkan;

namespace Vivid3D.UI
{
    /// <summary>
    /// Offscreen UI capture for documentation and tooling.
    /// Renders Draw2D content (or a control subtree) into a GPU target and readbacks BGRA8.
    /// </summary>
    public static unsafe class DocsUiCapture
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

        /// <summary>
        /// Capture arbitrary Draw2D content into a tightly sized offscreen buffer.
        /// </summary>
        public static bool TryCapture(
            Action<Draw2D> drawContent,
            Vector2 clientSize,
            out byte[] bgra,
            out int width,
            out int height,
            Vector4? clearColor = null)
        {
            bgra = Array.Empty<byte>();
            width = 0;
            height = 0;

            var ctx = VulkanEngine.Context;
            var rt = VulkanRTManager.Current;
            if (ctx == null || rt == null || drawContent == null)
            {
                Vivid3D.Core.EngineDiagnostics.PrintError(
                    $"[DocsUiCapture] Capture unavailable: VulkanEngine.Context={(ctx == null ? "null" : "ok")}, VulkanRTManager.Current={(rt == null ? "null" : "ok")}.");
                return false;
            }

            int w = Math.Max(8, (int)MathF.Ceiling(clientSize.X));
            int h = Math.Max(8, (int)MathF.Ceiling(clientSize.Y));
            var clear = clearColor ?? new Vector4(0.08f, 0.09f, 0.11f, 1f);

            try
            {
                EnsureCommandResources(ctx);
                EnsureResources(ctx, (uint)w, (uint)h);

                _renderer ??= new Draw2D(w, h);
                _renderer.Resize(w, h);

                WaitForSubmitFence(ctx);
                _commandBuffer!.Begin(CommandBufferUsageFlags.OneTimeSubmitBit);
                _renderer.Begin(_commandBuffer, BlendMode.Alpha);
                _renderer.BeginOffscreen(_colorView, (uint)w, (uint)h);
                _renderer.DrawRect(Vector2.Zero, new Vector2(w, h), clear, null);
                drawContent(_renderer);
                _renderer.EndOffscreen();
                _commandBuffer.End();

                ctx.SafeDeviceWaitIdle();

                Fence fence = _submitFence;
                ctx.SafeSubmit(_commandBuffer.Handle, fence);
                ctx.Vk.WaitForFences(ctx.Device, 1, &fence, true, ulong.MaxValue);

                bgra = ReadbackBgra(ctx, rt, (uint)w, (uint)h);
                width = w;
                height = h;
                return bgra.Length > 0;
            }
            catch (Exception ex)
            {
                Vivid3D.Core.EngineDiagnostics.PrintError($"[DocsUiCapture] Capture failed: {ex}");
                return false;
            }
        }

        /// <summary>
        /// Capture a single control (and its children) at its local origin.
        /// Temporarily zeroes Position so parent offsets are not applied.
        /// </summary>
        public static bool TryCaptureControl(
            UIControl control,
            out byte[] bgra,
            out int width,
            out int height,
            Vector4? clearColor = null)
        {
            bgra = Array.Empty<byte>();
            width = 0;
            height = 0;
            if (control == null) return false;

            float w = MathF.Max(8f, control.Size.X);
            float h = MathF.Max(8f, control.Size.Y);
            Vector2 oldPos = control.Position;
            bool wasVisible = control.IsVisible;
            control.IsVisible = true;
            control.Position = Vector2.Zero;

            try
            {
                return TryCapture(draw =>
                {
                    control.Render(draw, GameUI.CurrentFont);
                }, new Vector2(w, h), out bgra, out width, out height, clearColor);
            }
            finally
            {
                control.Position = oldPos;
                control.IsVisible = wasVisible;
            }
        }

        /// <summary>Capture an entire GameUI tree at the given client size.</summary>
        public static bool TryCaptureGameUi(
            GameUI ui,
            Vector2 clientSize,
            out byte[] bgra,
            out int width,
            out int height,
            Vector4? clearColor = null)
        {
            if (ui == null)
            {
                bgra = Array.Empty<byte>();
                width = 0;
                height = 0;
                return false;
            }

            return TryCapture(draw =>
            {
                ui.Render(draw);
            }, clientSize, out bgra, out width, out height, clearColor);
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
                throw new InvalidOperationException("Failed to create DocsUiCapture fence.");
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
                throw new InvalidOperationException("Failed to create DocsUiCapture offscreen image.");

            ctx.Vk.GetImageMemoryRequirements(ctx.Device, _colorImage, out var memReqs);
            var allocInfo = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = memReqs.Size,
                MemoryTypeIndex = ctx.FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            if (ctx.Vk.AllocateMemory(ctx.Device, &allocInfo, null, out _colorMemory) != Result.Success)
                throw new InvalidOperationException("Failed to allocate DocsUiCapture offscreen image memory.");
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
                throw new InvalidOperationException("Failed to create DocsUiCapture offscreen image view.");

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

        private static byte[] ReadbackBgra(VulkanRTContext ctx, VulkanRTManager rt, uint width, uint height)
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
            bool swapRedBlue = VulkanEngine.Swapchain.ImageFormat == Format.R8G8B8A8Unorm ||
                               VulkanEngine.Swapchain.ImageFormat == Format.R8G8B8A8Srgb;

            for (int y = 0; y < height; y++)
            {
                int row = (int)((ulong)y * rowPitch);
                for (int x = 0; x < width; x++)
                {
                    int i = row + x * 4;
                    if (swapRedBlue)
                    {
                        bgra[i + 0] = rgba[i + 2];
                        bgra[i + 1] = rgba[i + 1];
                        bgra[i + 2] = rgba[i + 0];
                    }
                    else
                    {
                        bgra[i + 0] = rgba[i + 0];
                        bgra[i + 1] = rgba[i + 1];
                        bgra[i + 2] = rgba[i + 2];
                    }
                    bgra[i + 3] = rgba[i + 3];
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
