using System;
using Silk.NET.Vulkan;
using Virtual3D.Draw;

namespace Virtual3D.Vulkan
{
    /// <summary>
    /// GPU to CPU readback of a 2D 8-bit colour texture (4 bytes per texel, row-major, no padding).
    /// Used by the test suite and by screenshot capture. Blocks until the copy has finished.
    /// </summary>
    public static unsafe class VulkanReadback
    {
        /// <summary>
        /// Copies <paramref name="texture"/> to host memory. The texture's layout is restored afterwards.
        /// Returns the texel bytes in the texture's own channel order (RGBA or BGRA, as created).
        /// </summary>
        public static byte[] ReadTexels(VulkanRTContext ctx, VulkanTransfer transfer, VulkanTexture texture, byte[]? destination = null)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            if (transfer == null) throw new ArgumentNullException(nameof(transfer));
            if (texture == null) throw new ArgumentNullException(nameof(texture));

            uint w = texture.Width;
            uint h = texture.Height;
            ulong size = (ulong)w * h * 4UL;
            var image = texture.Image;
            // Use the layout the image is really in: a never-written target is Undefined, and a barrier from
            // Undefined is valid (its contents are not read back). Guessing a layout here is a validation error.
            var oldLayout = texture.CachedLayout;
            // Restore to a real layout: Undefined is not a valid target, so an unwritten target goes to its preferred layout.
            var restoreLayout = oldLayout == ImageLayout.Undefined ? texture.PreferredLayout : oldLayout;

            // A caller-supplied destination avoids allocating and zeroing a new array on every read.
            if (destination != null && (ulong)destination.Length != size)
                throw new ArgumentException("Destination must be exactly width*height*4 bytes.", nameof(destination));
            var bytes = destination ?? new byte[size];
            var staging = VulkanStagingPool.RentReadback(ctx, size);

            bool ok = false;
            try
            {
            ok = transfer.ExecuteOneTimeCommand(cmd =>
            {
                var toSrc = new ImageMemoryBarrier
                {
                    SType = StructureType.ImageMemoryBarrier,
                    OldLayout = oldLayout,
                    NewLayout = ImageLayout.TransferSrcOptimal,
                    Image = image,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                    SrcAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ColorAttachmentWriteBit | AccessFlags.TransferWriteBit,
                    DstAccessMask = AccessFlags.TransferReadBit
                };
                VulkanSync.SubmitBarriers(ctx.Vk, cmd.Handle, 0, 0, null, 0, null, 1, &toSrc);

                var region = new BufferImageCopy
                {
                    ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                    ImageExtent = new Extent3D(w, h, 1)
                };
                ctx.Vk.CmdCopyImageToBuffer(cmd.Handle, image, ImageLayout.TransferSrcOptimal, staging.Buffer, 1, &region);

                var back = new ImageMemoryBarrier
                {
                    SType = StructureType.ImageMemoryBarrier,
                    OldLayout = ImageLayout.TransferSrcOptimal,
                    NewLayout = restoreLayout,
                    Image = image,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                    SrcAccessMask = AccessFlags.TransferReadBit,
                    DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ColorAttachmentWriteBit | AccessFlags.TransferWriteBit
                };
                VulkanSync.SubmitBarriers(ctx.Vk, cmd.Handle, 0, 0, null, 0, null, 1, &back);
            });
            }
            finally
            {
                // Copy out before the buffer can be reused. Only a finished copy may return its buffer;
                // a timed-out one is still in use by the GPU, so it is disposed instead.
                if (ok)
                {
                    fixed (byte* dst = bytes)
                    {
                        staging.InvalidateHostRange();
                        System.Buffer.MemoryCopy(staging.MappedData, dst, size, size);
                    }
                    VulkanStagingPool.ReturnReadback(ctx, staging);
                }
                else
                {
                    staging.Dispose();
                }
            }

            if (!ok)
                throw new InvalidOperationException("Texture readback command failed.");

            texture.CachedLayout = restoreLayout;
            return bytes;
        }
    }
}
