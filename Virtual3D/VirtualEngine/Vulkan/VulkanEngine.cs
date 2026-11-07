using System;
using Silk.NET.Vulkan;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Virtual3D.Core;

namespace Virtual3D.Vulkan
{
    public static class VulkanEngine
    {
        public static Draw.VulkanRTContext Context { get; private set; } = null!;
        public static VulkanTransfer Transfer { get; private set; } = null!;
        public static VulkanSwapchain Swapchain { get; private set; } = null!;

        private static bool _loggedInFlightFenceBusy;

        /// <summary>
        /// Set when QueueSubmit2 / transfer reports ErrorDeviceLost (TDR). Long-running jobs
        /// (lightmapper) must abort instead of hammering a dead device.
        /// </summary>
        public static bool DeviceLost { get; private set; }

        public static void MarkDeviceLost(string reason)
        {
            if (DeviceLost) return;
            DeviceLost = true;
            EngineDiagnostics.Log($"[Vulkan] DeviceLost: {reason}");
        }

        public static void ClearDeviceLost() => DeviceLost = false;

        public static unsafe void Initialize(Window* window, uint width, uint height)
        {
            DeviceLost = false;
            // Standalone/installer builds ship precompiled SPIR-V in engine.content — no dev shader tree.
            if (!(ProjectInfo.UseShippedEnginePack && VirtualInstall.IsInstallerRuntime))
            {
                string? shaderDir = Draw.VulkanShaderCompiler.ResolveActiveShaderDir();
                if (shaderDir != null)
                    Draw.VulkanShaderCompiler.CompileSplashShaders(shaderDir);
            }

            Context = new Draw.VulkanRTContext();
            Transfer = new VulkanTransfer(Context);
            Swapchain = new VulkanSwapchain(Context, window, width, height);
        }

        public static unsafe OneTimeCommandResult TransitionSwapchainImage(uint imageIndex, Silk.NET.Vulkan.ImageLayout oldLayout, Silk.NET.Vulkan.ImageLayout newLayout, bool async = false, Vector4? clearColor = null, Silk.NET.Vulkan.Semaphore waitSemaphore = default, bool useInFlightFenceForPresent = true)
        {
            return TransitionSwapchainImage(Swapchain, imageIndex, oldLayout, newLayout, async, clearColor, waitSemaphore, useInFlightFenceForPresent);
        }

        /// <returns>
        /// <see cref="OneTimeCommandResult.Succeeded"/> when the transition fence signaled;
        /// <see cref="OneTimeCommandResult.SubmittedTimedOut"/> when PresentSrc was queued but the
        /// wait timed out (safe to Present — do not re-barrier from ColorAttachment);
        /// <see cref="OneTimeCommandResult.Failed"/> when nothing was submitted.
        /// </returns>
        public static unsafe OneTimeCommandResult TransitionSwapchainImage(VulkanSwapchain swapchain, uint imageIndex, Silk.NET.Vulkan.ImageLayout oldLayout, Silk.NET.Vulkan.ImageLayout newLayout, bool async = false, Vector4? clearColor = null, Silk.NET.Vulkan.Semaphore waitSemaphore = default, bool useInFlightFenceForPresent = true)
        {
            var wait = oldLayout == Silk.NET.Vulkan.ImageLayout.Undefined
                ? swapchain.ImageAvailableSemaphore
                : waitSemaphore;
            var signal = default(Silk.NET.Vulkan.Semaphore);

            // Present transition must CPU-join. Prefer InFlightFence so game Acquire can wait it —
            // but if that fence is still live after a prior hang, fall back to the transfer sync
            // fence so we can still Present and release the acquired swapchain image.
            // Never pass InFlightFence through the async pool (slot recycling desync).
            bool presentTransition = newLayout == Silk.NET.Vulkan.ImageLayout.PresentSrcKhr;
            var submitFence = default(Silk.NET.Vulkan.Fence);
            if (presentTransition && useInFlightFenceForPresent)
            {
                var inFlight = swapchain.InFlightFence;
                var status = Context.Vk.GetFenceStatus(Context.Device, inFlight);
                if (status == Result.Success)
                {
                    // Signaled: Transfer will Reset then Submit (Acquire no longer Resets).
                    submitFence = inFlight;
                }
                else if (status == Result.NotReady)
                {
                    // Still live from a timed-out prior PresentSrc — brief join, else sync fallback.
                    const ulong quickWaitNs = 16_000_000UL;
                    if (Context.Vk.WaitForFences(Context.Device, 1, &inFlight, true, quickWaitNs) == Result.Success)
                        submitFence = inFlight;
                    else
                    {
                        if (!_loggedInFlightFenceBusy)
                        {
                            _loggedInFlightFenceBusy = true;
                            global::Virtual3D.Core.EngineDiagnostics.LogVerbose("[Vulkan] PresentSrc: InFlightFence busy — using transfer sync fence (further spam suppressed).");
                        }
                    }
                }
            }
            var waitStage = (oldLayout == ImageLayout.Undefined)
                ? PipelineStageFlags.AllCommandsBit
                : PipelineStageFlags.ColorAttachmentOutputBit;

            Action<VulkanCommandBuffer> record = cmd =>
            {
                if (clearColor.HasValue)
                {
                    // Barriers collapse TransferDstOptimal → General when VK_KHR_unified_image_layouts
                    // is enabled; CmdClearColorImage must use that same effective layout.
                    ImageLayout clearLayout = VulkanSync.NormalizeLayout(ImageLayout.TransferDstOptimal);
                    TransitionImage(cmd, swapchain.Images[imageIndex], oldLayout, ImageLayout.TransferDstOptimal);

                    var clearValue = new ClearColorValue(clearColor.Value.X, clearColor.Value.Y, clearColor.Value.Z, clearColor.Value.W);
                    var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
                    Context.Vk.CmdClearColorImage(cmd.Handle, swapchain.Images[imageIndex], clearLayout, &clearValue, 1, &range);

                    TransitionImage(cmd, swapchain.Images[imageIndex], ImageLayout.TransferDstOptimal, newLayout);
                }
                else
                {
                    TransitionImage(cmd, swapchain.Images[imageIndex], oldLayout, newLayout);
                }
            };

            if (async && !presentTransition)
            {
                Transfer.ExecuteOneTimeCommandAsync(record, wait, signal, submitFence, waitStage);
                return OneTimeCommandResult.Succeeded;
            }

            return Transfer.ExecuteOneTimeCommand(record, wait, signal, submitFence, waitStage);
        }

        public static unsafe void TransitionImage(VulkanCommandBuffer cmd, Silk.NET.Vulkan.Image image, Silk.NET.Vulkan.ImageLayout oldLayout, Silk.NET.Vulkan.ImageLayout newLayout)
        {
            var barrier = new Silk.NET.Vulkan.ImageMemoryBarrier
            {
                SType = Silk.NET.Vulkan.StructureType.ImageMemoryBarrier,
                OldLayout = oldLayout,
                NewLayout = newLayout,
                SrcQueueFamilyIndex = Silk.NET.Vulkan.Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Silk.NET.Vulkan.Vk.QueueFamilyIgnored,
                Image = image,
                SubresourceRange = new Silk.NET.Vulkan.ImageSubresourceRange(Silk.NET.Vulkan.ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };

            // Simple state mapping
            if (oldLayout == ImageLayout.Undefined) barrier.SrcAccessMask = 0;
            else if (oldLayout == ImageLayout.ColorAttachmentOptimal) barrier.SrcAccessMask = AccessFlags.ColorAttachmentWriteBit;
            else if (oldLayout == ImageLayout.TransferDstOptimal) barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
            else if (oldLayout == ImageLayout.PresentSrcKhr) barrier.SrcAccessMask = AccessFlags.MemoryReadBit;

            if (newLayout == ImageLayout.TransferDstOptimal) barrier.DstAccessMask = AccessFlags.TransferWriteBit;
            else if (newLayout == ImageLayout.ColorAttachmentOptimal) barrier.DstAccessMask = AccessFlags.ColorAttachmentWriteBit;
            else if (newLayout == ImageLayout.PresentSrcKhr) barrier.DstAccessMask = AccessFlags.MemoryReadBit;
            else if (newLayout == ImageLayout.General) barrier.DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit;

            cmd.SubmitBarriers(0, 0, null, 0, null, 1, &barrier);
        }

        public static void Shutdown()
        {
            Virtual3D.Core.EngineJobSystem.Shutdown();
            Swapchain?.Dispose();
            Transfer?.Dispose();
            if (Context != null)
            {
                // Free memory and buffers kept for reuse. The device is idle, so nothing still reads them.
                Context.SafeDeviceWaitIdle();
                VulkanStagingPool.Clear(Context);
                VulkanImageMemoryPool.Clear(Context);
            }
            Context?.Dispose();
        }
    }
}
