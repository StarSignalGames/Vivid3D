using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Vulkan
{
    public unsafe class VulkanTransfer : IDisposable
    {
        private Draw.VulkanRTContext _ctx;
        private VulkanCommandPool _transferPool;
        private Fence _syncFence;
        private bool _syncFenceCreated;
        /// <summary>
        /// Serializes one-time transfers: shared sync fence + command pool must not be
        /// used from the render thread and ThreadPool texture uploads at once.
        /// </summary>
        private readonly object _gate = new object();

        public VulkanTransfer(Draw.VulkanRTContext ctx)
        {
            _ctx = ctx;
            // Create a pool specifically for short-lived transfer commands
            _transferPool = new VulkanCommandPool(_ctx, CommandPoolCreateFlags.TransientBit | CommandPoolCreateFlags.ResetCommandBufferBit);
        }

        private void EnsureSyncFence()
        {
            if (_syncFenceCreated) return;
            var fenceInfo = new FenceCreateInfo
            {
                SType = StructureType.FenceCreateInfo,
                Flags = FenceCreateFlags.SignaledBit
            };
            if (_ctx.Vk.CreateFence(_ctx.Device, &fenceInfo, null, out _syncFence) != Result.Success)
                throw new Exception("Failed to create VulkanTransfer sync fence.");
            _syncFenceCreated = true;
        }

        public VulkanCommandBuffer AllocateCommandBuffer(CommandBufferLevel level = CommandBufferLevel.Primary)
        {
            lock (_gate)
                return _transferPool.AllocateCommandBuffer(level);
        }

        public void ExecuteOneTimeCommand(Action<VulkanCommandBuffer> action)
        {
            ExecuteOneTimeCommand(action, default, default, default);
        }

        public void ExecuteOneTimeCommand(
            Action<VulkanCommandBuffer> action,
            Silk.NET.Vulkan.Semaphore waitSemaphore,
            Silk.NET.Vulkan.Semaphore signalSemaphore,
            Fence fence,
            PipelineStageFlags waitStage = PipelineStageFlags.ColorAttachmentOutputBit)
        {
            lock (_gate)
            {
                var cmd = _transferPool.AllocateCommandBuffer();
                cmd.Begin(CommandBufferUsageFlags.OneTimeSubmitBit);
                action(cmd);
                cmd.End();

                var cb = cmd.Handle;
                ReadOnlySpan<Silk.NET.Vulkan.Semaphore> waitSems = waitSemaphore.Handle != 0 ? stackalloc Silk.NET.Vulkan.Semaphore[] { waitSemaphore } : default;
                ReadOnlySpan<PipelineStageFlags2> waitStages = waitSemaphore.Handle != 0 ? stackalloc PipelineStageFlags2[] { (PipelineStageFlags2)waitStage } : default;
                ReadOnlySpan<Silk.NET.Vulkan.Semaphore> signalSems = signalSemaphore.Handle != 0 ? stackalloc Silk.NET.Vulkan.Semaphore[] { signalSemaphore } : default;

                // Prefer waiting on a transfer fence — SafeWaitIdle stalls the whole device
                // (editor UI + game) and causes video/texture upload micro-stutters.
                Fence submitFence = fence;
                if (submitFence.Handle == 0)
                {
                    EnsureSyncFence();
                    submitFence = _syncFence;
                    _ctx.Vk.ResetFences(_ctx.Device, 1, &submitFence);
                }
                else
                {
                    // Caller-supplied fences (swapchain InFlightFence) may still be SIGNALED when
                    // AcquireNextImage(nonBlocking:true) skipped wait/reset — editor hub / uncapped path.
                    // Submitting a signaled fence is a validation abort (VUID-vkQueueSubmit2-fence-04894).
                    Result fenceStatus = _ctx.Vk.GetFenceStatus(_ctx.Device, submitFence);
                    if (fenceStatus == Result.Success)
                        _ctx.Vk.ResetFences(_ctx.Device, 1, &submitFence);
                }

                _ctx.SafeSubmit(cb, submitFence, waitSems, waitStages, signalSems);
                _ctx.Vk.WaitForFences(_ctx.Device, 1, &submitFence, true, ulong.MaxValue);

                _ctx.Vk.ResetCommandBuffer(cb, 0);
                cmd.Dispose();
            }
        }

        private const int AsyncPoolSize = 16;
        private readonly VulkanCommandBuffer[] _asyncCmds = new VulkanCommandBuffer[AsyncPoolSize];
        private readonly Fence[] _slotFences = new Fence[AsyncPoolSize];
        private int _asyncIdx = 0;

        private void EnsureAsyncSlot(int idx)
        {
            if (_asyncCmds[idx] != null)
                return;

            _asyncCmds[idx] = _transferPool.AllocateCommandBuffer();

            var fenceInfo = new FenceCreateInfo
            {
                SType = StructureType.FenceCreateInfo,
                Flags = FenceCreateFlags.SignaledBit
            };
            _ctx.Vk.CreateFence(_ctx.Device, &fenceInfo, null, out _slotFences[idx]);
        }

        private void WaitForAsyncSlot(int idx)
        {
            var fence = _slotFences[idx];
            _ctx.Vk.WaitForFences(_ctx.Device, 1, &fence, true, ulong.MaxValue);
            _ctx.Vk.ResetFences(_ctx.Device, 1, &fence);

            var cmd = _asyncCmds[idx].Handle;
            _ctx.Vk.ResetCommandBuffer(cmd, 0);
        }

        public void ExecuteOneTimeCommandAsync(Action<VulkanCommandBuffer> action, Silk.NET.Vulkan.Semaphore waitSemaphore = default, Silk.NET.Vulkan.Semaphore signalSemaphore = default, Fence fence = default, PipelineStageFlags waitStage = PipelineStageFlags.ColorAttachmentOutputBit)
        {
            lock (_gate)
            {
                int idx = _asyncIdx;
                _asyncIdx = (_asyncIdx + 1) % AsyncPoolSize;

                EnsureAsyncSlot(idx);
                WaitForAsyncSlot(idx);

                var cmd = _asyncCmds[idx];
                cmd.Begin(CommandBufferUsageFlags.OneTimeSubmitBit);
                action(cmd);
                cmd.End();

                var cb = cmd.Handle;
                ReadOnlySpan<Silk.NET.Vulkan.Semaphore> waitSems = waitSemaphore.Handle != 0 ? stackalloc Silk.NET.Vulkan.Semaphore[] { waitSemaphore } : default;
                ReadOnlySpan<PipelineStageFlags2> waitStages = waitSemaphore.Handle != 0 ? stackalloc PipelineStageFlags2[] { (PipelineStageFlags2)waitStage } : default;
                ReadOnlySpan<Silk.NET.Vulkan.Semaphore> signalSems = signalSemaphore.Handle != 0 ? stackalloc Silk.NET.Vulkan.Semaphore[] { signalSemaphore } : default;

                // Always recycle with the slot fence. An external fence (swapchain
                // InFlightFence) must not steal this submit or the slot hangs on reuse.
                _ctx.SafeSubmit(cb, _slotFences[idx], waitSems, waitStages, signalSems);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                for (int i = 0; i < AsyncPoolSize; i++)
                {
                    if (_slotFences[i].Handle != 0)
                        _ctx.Vk.DestroyFence(_ctx.Device, _slotFences[i], null);
                }

                if (_syncFenceCreated && _syncFence.Handle != 0)
                {
                    _ctx.Vk.DestroyFence(_ctx.Device, _syncFence, null);
                    _syncFence = default;
                    _syncFenceCreated = false;
                }

                _transferPool?.Dispose();
            }
        }
    }
}
