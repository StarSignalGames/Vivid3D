using System;
using System.Collections.Generic;
using Silk.NET.Vulkan;
using Virtual3D.Draw;

namespace Virtual3D.Vulkan
{
    /// <summary>
    /// Reuses host-visible staging buffers for texture uploads and readbacks. Creating a buffer allocates
    /// GPU memory, so doing that for every texture dominated small uploads. Buffers are bucketed by
    /// power-of-two size and handed out again after their copy has finished.
    /// Readback buffers are kept separate and prefer cached host memory: the CPU reads them back, and reading
    /// write-combined memory is very slow.
    /// </summary>
    /// <remarks>
    /// Only return a buffer after the command that used it has signalled. If the wait timed out the GPU
    /// may still read the buffer; dispose it instead of returning it.
    /// </remarks>
    public static class VulkanStagingPool
    {
        private const int MaxPerBucket = 8;
        private const ulong MinBucketBytes = 4096;

        private static readonly object Gate = new();
        private static readonly Dictionary<(VulkanRTContext Ctx, ulong Bucket), Stack<VulkanBuffer>> Free = new();
        private static readonly Dictionary<(VulkanRTContext Ctx, ulong Bucket), Stack<VulkanBuffer>> FreeReadback = new();

        /// <summary>Gets an upload staging buffer of at least <paramref name="size"/> bytes.</summary>
        public static VulkanBuffer Rent(VulkanRTContext ctx, ulong size)
            => RentFrom(Free, ctx, size, cachedReadback: false);

        /// <summary>Returns an upload staging buffer whose GPU work has finished.</summary>
        public static void Return(VulkanRTContext ctx, VulkanBuffer buffer)
            => ReturnTo(Free, ctx, buffer);

        /// <summary>Gets a readback buffer (cached host memory when the device has it) of at least <paramref name="size"/> bytes.</summary>
        public static VulkanBuffer RentReadback(VulkanRTContext ctx, ulong size)
            => RentFrom(FreeReadback, ctx, size, cachedReadback: true);

        /// <summary>Returns a readback buffer whose GPU work has finished.</summary>
        public static void ReturnReadback(VulkanRTContext ctx, VulkanBuffer buffer)
            => ReturnTo(FreeReadback, ctx, buffer);

        private static VulkanBuffer RentFrom(Dictionary<(VulkanRTContext Ctx, ulong Bucket), Stack<VulkanBuffer>> free,
            VulkanRTContext ctx, ulong size, bool cachedReadback)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            ulong bucket = BucketFor(size);

            lock (Gate)
            {
                if (free.TryGetValue((ctx, bucket), out var stack) && stack.Count > 0)
                    return stack.Pop();
            }

            var usage = BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit;
            var required = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
            MemoryPropertyFlags? preferred = cachedReadback
                ? MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCachedBit
                : null;
            return new VulkanBuffer(ctx.Vk, ctx.Device, ctx.PhysicalDevice, bucket, usage, required,
                debugName: cachedReadback ? "readback-staging" : "upload-staging", preferred: preferred);
        }

        private static void ReturnTo(Dictionary<(VulkanRTContext Ctx, ulong Bucket), Stack<VulkanBuffer>> free,
            VulkanRTContext ctx, VulkanBuffer buffer)
        {
            if (ctx == null || buffer == null)
                return;

            lock (Gate)
            {
                if (!free.TryGetValue((ctx, buffer.Size), out var stack))
                {
                    stack = new Stack<VulkanBuffer>();
                    free[(ctx, buffer.Size)] = stack;
                }
                if (stack.Count < MaxPerBucket)
                {
                    stack.Push(buffer);
                    return;
                }
            }

            buffer.Dispose();
        }

        /// <summary>Disposes every pooled staging buffer for <paramref name="ctx"/>. Call once the device is idle.</summary>
        public static void Clear(VulkanRTContext ctx)
        {
            if (ctx == null)
                return;

            var toDispose = new List<VulkanBuffer>();
            lock (Gate)
            {
                foreach (var pool in new[] { Free, FreeReadback })
                {
                    foreach (var key in new List<(VulkanRTContext Ctx, ulong Bucket)>(pool.Keys))
                    {
                        if (key.Ctx != ctx)
                            continue;
                        toDispose.AddRange(pool[key]);
                        pool.Remove(key);
                    }
                }
            }
            foreach (var buffer in toDispose)
                buffer.Dispose();
        }

        private static ulong BucketFor(ulong size)
        {
            ulong bucket = MinBucketBytes;
            while (bucket < size)
                bucket <<= 1;
            return bucket;
        }
    }
}
