using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Vulkan
{
    public unsafe class VulkanCommandPool : IDisposable
    {
        private Draw.VulkanRTContext _ctx;
        private CommandPool _pool;
        /// <summary>
        /// VkCommandPool is not externally synchronized — allocate/free from the render
        /// thread and ThreadPool texture uploads must not overlap (debug THREADING ERROR).
        /// </summary>
        private readonly object _lock = new object();

        public CommandPool Handle => _pool;

        public VulkanCommandPool(Draw.VulkanRTContext ctx, CommandPoolCreateFlags flags = CommandPoolCreateFlags.ResetCommandBufferBit, uint? queueFamilyIndex = null)
        {
            _ctx = ctx;

            var poolInfo = new CommandPoolCreateInfo
            {
                SType = StructureType.CommandPoolCreateInfo,
                QueueFamilyIndex = queueFamilyIndex ?? _ctx.QueueFamilyIndex,
                Flags = flags
            };

            if (_ctx.Vk.CreateCommandPool(_ctx.Device, &poolInfo, null, out _pool) != Result.Success)
            {
                throw new Exception("Failed to create command pool.");
            }
        }

        public VulkanCommandBuffer AllocateCommandBuffer(CommandBufferLevel level = CommandBufferLevel.Primary)
        {
            lock (_lock)
                return new VulkanCommandBuffer(_ctx, this, level);
        }

        internal void FreeCommandBuffer(CommandBuffer commandBuffer)
        {
            if (commandBuffer.Handle == 0 || _pool.Handle == 0)
                return;
            lock (_lock)
            {
                var cb = commandBuffer;
                _ctx.Vk.FreeCommandBuffers(_ctx.Device, _pool, 1, &cb);
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_pool.Handle != 0)
                {
                    _ctx.Vk.DestroyCommandPool(_ctx.Device, _pool, null);
                    _pool = default;
                }
            }
        }
    }

    public unsafe class VulkanCommandBuffer : IDisposable
    {
        private Draw.VulkanRTContext _ctx;
        private VulkanCommandPool _pool;
        private CommandBuffer _commandBuffer;
        private readonly bool _ownsCommandBuffer;

        public CommandBuffer Handle => _commandBuffer;

        internal VulkanCommandBuffer(Draw.VulkanRTContext ctx, VulkanCommandPool pool, CommandBufferLevel level)
        {
            _ctx = ctx;
            _pool = pool;
            _ownsCommandBuffer = true;

            var allocInfo = new CommandBufferAllocateInfo
            {
                SType = StructureType.CommandBufferAllocateInfo,
                CommandPool = _pool.Handle,
                Level = level,
                CommandBufferCount = 1
            };

            // Caller (AllocateCommandBuffer) already holds _pool._lock.
            if (_ctx.Vk.AllocateCommandBuffers(_ctx.Device, &allocInfo, out _commandBuffer) != Result.Success)
            {
                throw new Exception("Failed to allocate command buffer.");
            }
        }

        internal VulkanCommandBuffer(Draw.VulkanRTContext ctx, CommandBuffer existing)
        {
            _ctx = ctx;
            _pool = null!;
            _commandBuffer = existing;
            _ownsCommandBuffer = false;
        }

        public void Begin(CommandBufferUsageFlags flags = CommandBufferUsageFlags.None)
        {
            var beginInfo = new CommandBufferBeginInfo
            {
                SType = StructureType.CommandBufferBeginInfo,
                Flags = flags
            };

            var result = _ctx.Vk.BeginCommandBuffer(_commandBuffer, &beginInfo);
            if (result != Result.Success)
            {
                throw new Exception($"Failed to begin recording command buffer ({result}).");
            }
        }

        public void End()
        {
            if (_ctx.Vk.EndCommandBuffer(_commandBuffer) != Result.Success)
            {
                throw new Exception("Failed to record command buffer.");
            }
        }

        public void SubmitAndWait()
        {
            End();
            _ctx.SafeSubmit(_commandBuffer);
            _ctx.SafeWaitIdle();
        }

        public void SubmitBarriers(
            DependencyFlags dependencyFlags,
            uint memoryBarrierCount, MemoryBarrier* pMemoryBarriers,
            uint bufferMemoryBarrierCount, BufferMemoryBarrier* pBufferMemoryBarriers,
            uint imageMemoryBarrierCount, ImageMemoryBarrier* pImageMemoryBarriers)
        {
            VulkanSync.SubmitBarriers(_ctx.Vk, _commandBuffer, dependencyFlags,
                memoryBarrierCount, pMemoryBarriers,
                bufferMemoryBarrierCount, pBufferMemoryBarriers,
                imageMemoryBarrierCount, pImageMemoryBarriers);
        }

        public void CmdCopyBufferToImage(Silk.NET.Vulkan.Buffer srcBuffer, Image dstImage, ImageLayout dstImageLayout, uint regionCount, BufferImageCopy* pRegions)
        {
            _ctx.Vk.CmdCopyBufferToImage(_commandBuffer, srcBuffer, dstImage, dstImageLayout, regionCount, pRegions);
        }

        public void Dispose()
        {
            if (_ownsCommandBuffer && _commandBuffer.Handle != 0)
            {
                var cb = _commandBuffer;
                _commandBuffer = default;
                _pool?.FreeCommandBuffer(cb);
            }
        }
    }
}
