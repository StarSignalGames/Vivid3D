using System;
using System.Collections.Generic;
using Silk.NET.Vulkan;
using Virtual3D.Draw;

namespace Virtual3D.Vulkan
{
    /// <summary>
    /// Keeps device memory from freed textures so a new texture of the same size and memory type can reuse it.
    /// Allocating device memory is one of the slowest steps when creating a texture. The memory is only
    /// rebound after the image using it has been destroyed, which Vulkan allows.
    /// </summary>
    public static unsafe class VulkanImageMemoryPool
    {
        private const int MaxPerKey = 8;

        private static readonly object Gate = new();
        private static readonly Dictionary<(VulkanRTContext Ctx, ulong Size, uint Type), Stack<DeviceMemory>> Free = new();

        /// <summary>Takes a free block of exactly <paramref name="size"/> bytes of memory type <paramref name="typeIndex"/>.</summary>
        public static bool TryRent(VulkanRTContext ctx, ulong size, uint typeIndex, out DeviceMemory memory)
        {
            lock (Gate)
            {
                if (Free.TryGetValue((ctx, size, typeIndex), out var stack) && stack.Count > 0)
                {
                    memory = stack.Pop();
                    return true;
                }
            }
            memory = default;
            return false;
        }

        /// <summary>Frees every pooled block for <paramref name="ctx"/>. Call once the device is idle.</summary>
        public static void Clear(VulkanRTContext ctx)
        {
            if (ctx == null)
                return;

            var toFree = new List<DeviceMemory>();
            lock (Gate)
            {
                foreach (var key in new List<(VulkanRTContext Ctx, ulong Size, uint Type)>(Free.Keys))
                {
                    if (key.Ctx != ctx)
                        continue;
                    toFree.AddRange(Free[key]);
                    Free.Remove(key);
                }
            }
            foreach (var memory in toFree)
                ctx.Vk.FreeMemory(ctx.Device, memory, null);
        }

        /// <summary>Returns a block whose image has been destroyed. Frees it when the pool for that size is full.</summary>
        public static void Return(VulkanRTContext ctx, DeviceMemory memory, ulong size, uint typeIndex)
        {
            if (ctx == null || memory.Handle == 0)
                return;

            lock (Gate)
            {
                if (!Free.TryGetValue((ctx, size, typeIndex), out var stack))
                {
                    stack = new Stack<DeviceMemory>();
                    Free[(ctx, size, typeIndex)] = stack;
                }
                if (stack.Count < MaxPerKey)
                {
                    stack.Push(memory);
                    return;
                }
            }

            ctx.Vk.FreeMemory(ctx.Device, memory, null);
        }
    }
}
