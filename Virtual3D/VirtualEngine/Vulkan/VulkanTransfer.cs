using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Vulkan
{
    public enum OneTimeCommandResult
    {
        Succeeded = 0,
        Failed = 1,
        /// <summary>Submit reached the queue but the fence wait timed out — GPU work may still finish.</summary>
        SubmittedTimedOut = 2,
    }

    public unsafe class VulkanTransfer : IDisposable
    {
        /// <summary>2s for shared sync/async slots — infinite waits froze the editor on a wedged queue.</summary>
        private const ulong FenceTimeoutNs = 2_000_000_000UL;

        private Draw.VulkanRTContext _ctx;
        private VulkanCommandPool _transferPool;
        private Fence _syncFence;
        private bool _syncFenceCreated;
        /// <summary>
        /// Serializes one-time transfers: shared sync fence + command pool must not be
        /// used from the render thread and ThreadPool texture uploads at once.
        /// </summary>
        private readonly object _gate = new object();
        /// <summary>CB left live after a timed-out sync submit until the fence signals.</summary>
        private VulkanCommandBuffer? _pendingSyncCmd;
        /// <summary>CB left live after a timed-out caller-fence (swapchain) submit.</summary>
        private VulkanCommandBuffer? _pendingCallerCmd;
        private Fence _pendingCallerFence;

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

        public bool ExecuteOneTimeCommand(Action<VulkanCommandBuffer> action)
        {
            return ExecuteOneTimeCommand(action, default, default, default) == OneTimeCommandResult.Succeeded;
        }

        /// <returns>
        /// <see cref="OneTimeCommandResult.Succeeded"/> when the fence signaled;
        /// <see cref="OneTimeCommandResult.SubmittedTimedOut"/> when submit ran but the wait timed out
        /// (PresentSrc may already be applied — do not re-barrier from ColorAttachment);
        /// <see cref="OneTimeCommandResult.Failed"/> when nothing was submitted.
        /// </returns>
        public OneTimeCommandResult ExecuteOneTimeCommand(
            Action<VulkanCommandBuffer> action,
            Silk.NET.Vulkan.Semaphore waitSemaphore,
            Silk.NET.Vulkan.Semaphore signalSemaphore,
            Fence fence,
            PipelineStageFlags waitStage = PipelineStageFlags.ColorAttachmentOutputBit)
        {
            // A one-time command cannot start while another is being recorded on this thread: the shared
            // sync fence is not yet submitted, so the nested call would wait out its timeout and drop its work
            // (for example a texture upload, which then samples as black). Refuse at once and say why.
            if (_recordingOnThisThread)
            {
                Console.WriteLine("[VulkanTransfer] nested ExecuteOneTimeCommand rejected: a one-time command is " +
                                  "already being recorded on this thread. Upload textures (Tex2D.PrepareVulkanTexture) before recording.");
                return OneTimeCommandResult.Failed;
            }
            _recordingOnThisThread = true;
            try
            {
                return ExecuteOneTimeCommandCore(action, waitSemaphore, signalSemaphore, fence, waitStage);
            }
            finally
            {
                _recordingOnThisThread = false;
            }
        }

        [ThreadStatic] private static bool _recordingOnThisThread;

        private OneTimeCommandResult ExecuteOneTimeCommandCore(
            Action<VulkanCommandBuffer> action,
            Silk.NET.Vulkan.Semaphore waitSemaphore,
            Silk.NET.Vulkan.Semaphore signalSemaphore,
            Fence fence,
            PipelineStageFlags waitStage)
        {
            lock (_gate)
            {
                EnsureSyncFence();
                bool callerFence = fence.Handle != 0;

                // Drain a prior timed-out sync submit before reusing the shared fence/pool.
                if (_pendingSyncCmd != null)
                {
                    var pendingFence = _syncFence;
                    var pendingDone = _ctx.Vk.WaitForFences(_ctx.Device, 1, &pendingFence, true, FenceTimeoutNs);
                    if (pendingDone != Result.Success)
                    {
                        Console.WriteLine($"[VulkanTransfer] ExecuteOneTimeCommand skipped — prior sync fence still live ({pendingDone}).");
                        return OneTimeCommandResult.Failed;
                    }
                    ReleasePendingSyncCmd();
                }

                if (_pendingCallerCmd != null)
                {
                    var pendingCaller = _pendingCallerFence;
                    // Same fence reused for this present transition — must join before reset/submit.
                    if (callerFence && pendingCaller.Handle == fence.Handle)
                    {
                        var pendingDone = _ctx.Vk.WaitForFences(_ctx.Device, 1, &pendingCaller, true, FenceTimeoutNs);
                        if (pendingDone != Result.Success)
                        {
                            Console.WriteLine($"[VulkanTransfer] ExecuteOneTimeCommand skipped — prior caller fence still live ({pendingDone}).");
                            return OneTimeCommandResult.Failed;
                        }
                        ReleasePendingCallerCmd();
                    }
                    else if (pendingCaller.Handle != 0)
                    {
                        var status = _ctx.Vk.GetFenceStatus(_ctx.Device, pendingCaller);
                        if (status == Result.Success)
                            ReleasePendingCallerCmd();
                    }
                }

                Fence submitFence = fence;
                if (!callerFence)
                {
                    submitFence = _syncFence;
                    var idle = _ctx.Vk.WaitForFences(_ctx.Device, 1, &submitFence, true, FenceTimeoutNs);
                    if (idle != Result.Success)
                    {
                        Console.WriteLine($"[VulkanTransfer] ExecuteOneTimeCommand skipped — sync fence still live ({idle}).");
                        return OneTimeCommandResult.Failed;
                    }
                    _ctx.Vk.ResetFences(_ctx.Device, 1, &submitFence);
                }
                else
                {
                    // Caller-supplied fences (swapchain InFlightFence) may still be SIGNALED when
                    // AcquireNextImage(nonBlocking:true) skipped wait/reset — editor hub / uncapped path.
                    // Submitting a signaled fence is a validation abort (VUID-vkQueueSubmit2-fence-04894).
                    // Never skip reset+submit without the caller also skipping Present — a dropped
                    // PresentSrc transition leaves COLOR_ATTACHMENT and crashes QueuePresent.
                    Result fenceStatus = _ctx.Vk.GetFenceStatus(_ctx.Device, submitFence);
                    if (fenceStatus == Result.Success)
                    {
                        _ctx.Vk.ResetFences(_ctx.Device, 1, &submitFence);
                    }
                    else if (fenceStatus == Result.NotReady)
                    {
                        var callerIdle = _ctx.Vk.WaitForFences(_ctx.Device, 1, &submitFence, true, FenceTimeoutNs);
                        if (callerIdle != Result.Success)
                        {
                            Console.WriteLine($"[VulkanTransfer] ExecuteOneTimeCommand aborted — caller fence still live ({callerIdle}); not presenting.");
                            return OneTimeCommandResult.Failed;
                        }
                        _ctx.Vk.ResetFences(_ctx.Device, 1, &submitFence);
                    }
                    else
                    {
                        Console.WriteLine($"[VulkanTransfer] ExecuteOneTimeCommand skipped — caller fence status {fenceStatus}.");
                        return OneTimeCommandResult.Failed;
                    }
                }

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
                string fenceKind = callerFence ? "caller/InFlight" : "sync";
                Virtual3D.Draw.RtHangDiag.Note($"Transfer SUBMIT fence={fenceKind} handle=0x{submitFence.Handle:X}");
                _ctx.SafeSubmit(cb, submitFence, waitSems, waitStages, signalSems);
                var done = _ctx.Vk.WaitForFences(_ctx.Device, 1, &submitFence, true, FenceTimeoutNs);
                if (done != Result.Success)
                {
                    // GPU still owns the CB — freeing it device-lost. Hold until the next idle check.
                    if (!callerFence)
                        _pendingSyncCmd = cmd;
                    else
                    {
                        _pendingCallerCmd = cmd;
                        _pendingCallerFence = submitFence;
                    }
                    Console.WriteLine($"[VulkanTransfer] ExecuteOneTimeCommand fence wait failed ({done}) — leaving submit queued.");
                    Virtual3D.Draw.RtHangDiag.OnTransferTimeout($"fence={fenceKind} result={done}");
                    return OneTimeCommandResult.SubmittedTimedOut;
                }

                _ctx.Vk.ResetCommandBuffer(cb, 0);
                cmd.Dispose();
                return OneTimeCommandResult.Succeeded;
            }
        }

        private void ReleasePendingSyncCmd()
        {
            if (_pendingSyncCmd == null)
                return;
            var cb = _pendingSyncCmd.Handle;
            _ctx.Vk.ResetCommandBuffer(cb, 0);
            _pendingSyncCmd.Dispose();
            _pendingSyncCmd = null;
        }

        private void ReleasePendingCallerCmd()
        {
            if (_pendingCallerCmd == null)
                return;
            var cb = _pendingCallerCmd.Handle;
            _ctx.Vk.ResetCommandBuffer(cb, 0);
            _pendingCallerCmd.Dispose();
            _pendingCallerCmd = null;
            _pendingCallerFence = default;
        }

        /// <summary>
        /// After <see cref="OneTimeCommandResult.SubmittedTimedOut"/>, PresentSrc is still
        /// queued behind SceneView Raster+RT on the shared graphics queue. Join that fence
        /// with a long wait so QueuePresent can run once the layout is PresentSrc — skipping
        /// Present leaves ImageAvailable pending and crashes the next Acquire.
        /// </summary>
        public OneTimeCommandResult JoinPendingSubmit(ulong timeoutNs = 30_000_000_000UL)
        {
            lock (_gate)
            {
                if (_pendingCallerCmd != null && _pendingCallerFence.Handle != 0)
                {
                    var fence = _pendingCallerFence;
                    var done = _ctx.Vk.WaitForFences(_ctx.Device, 1, &fence, true, timeoutNs);
                    if (done != Result.Success)
                    {
                        Console.WriteLine($"[VulkanTransfer] JoinPendingSubmit caller fence still live ({done}).");
                        return OneTimeCommandResult.SubmittedTimedOut;
                    }
                    ReleasePendingCallerCmd();
                    return OneTimeCommandResult.Succeeded;
                }

                if (_pendingSyncCmd != null)
                {
                    var fence = _syncFence;
                    var done = _ctx.Vk.WaitForFences(_ctx.Device, 1, &fence, true, timeoutNs);
                    if (done != Result.Success)
                    {
                        Console.WriteLine($"[VulkanTransfer] JoinPendingSubmit sync fence still live ({done}).");
                        return OneTimeCommandResult.SubmittedTimedOut;
                    }
                    ReleasePendingSyncCmd();
                    return OneTimeCommandResult.Succeeded;
                }

                return OneTimeCommandResult.Succeeded;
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

        /// <returns>False when the slot fence did not signal in time — caller must not reuse the slot.</returns>
        private bool WaitForAsyncSlot(int idx)
        {
            var fence = _slotFences[idx];
            var done = _ctx.Vk.WaitForFences(_ctx.Device, 1, &fence, true, FenceTimeoutNs);
            if (done != Result.Success)
            {
                Console.WriteLine($"[VulkanTransfer] Async slot {idx} fence wait failed ({done}).");
                return false;
            }
            _ctx.Vk.ResetFences(_ctx.Device, 1, &fence);

            var cmd = _asyncCmds[idx].Handle;
            _ctx.Vk.ResetCommandBuffer(cmd, 0);
            return true;
        }

        public void ExecuteOneTimeCommandAsync(Action<VulkanCommandBuffer> action, Silk.NET.Vulkan.Semaphore waitSemaphore = default, Silk.NET.Vulkan.Semaphore signalSemaphore = default, Fence fence = default, PipelineStageFlags waitStage = PipelineStageFlags.ColorAttachmentOutputBit)
        {
            lock (_gate)
            {
                int idx = _asyncIdx;
                _asyncIdx = (_asyncIdx + 1) % AsyncPoolSize;

                EnsureAsyncSlot(idx);
                if (!WaitForAsyncSlot(idx))
                    return;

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
                ReleasePendingSyncCmd();
                ReleasePendingCallerCmd();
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
