using System;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Graphics.Vulkan
{
    public unsafe sealed class CommandPoolVK : CommandPool
    {
        private readonly GraphicsAPIVK _api;
        private readonly VulkanCommandPool _pool;
        public override QueueKind Queue { get; }
        internal CommandPoolVK(GraphicsAPIVK api, QueueKind queue, bool resettable)
        {
            _api = api; Queue = queue;
            if (queue != QueueKind.Graphics && queue != QueueKind.Compute)
                throw new ArgumentOutOfRangeException(nameof(queue));
            uint family = queue == QueueKind.Compute
                ? api.Context.ComputeQueueFamilyIndex
                : api.Context.QueueFamilyIndex;
            _pool = new VulkanCommandPool(api.Context, resettable ? CommandPoolCreateFlags.ResetCommandBufferBit : 0, family);
        }
        public override CommandBuffer AllocatePrimary() => new CommandBufferVK(_api, _pool.AllocateCommandBuffer());
        public override void Reset() => _api.Context.Vk.ResetCommandPool(_api.Context.Device, _pool.Handle, 0);
        public override void Dispose() => _pool.Dispose();
    }
}
