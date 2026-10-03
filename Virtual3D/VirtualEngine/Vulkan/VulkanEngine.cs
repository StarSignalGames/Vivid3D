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

        public static unsafe void TransitionSwapchainImage(uint imageIndex, Silk.NET.Vulkan.ImageLayout oldLayout, Silk.NET.Vulkan.ImageLayout newLayout, bool async = false, Vector4? clearColor = null, Silk.NET.Vulkan.Semaphore waitSemaphore = default)
        {
            TransitionSwapchainImage(Swapchain, imageIndex, oldLayout, newLayout, async, clearColor, waitSemaphore);
        }

        public static unsafe void TransitionSwapchainImage(VulkanSwapchain swapchain, uint imageIndex, Silk.NET.Vulkan.ImageLayout oldLayout, Silk.NET.Vulkan.ImageLayout newLayout, bool async = false, Vector4? clearColor = null, Silk.NET.Vulkan.Semaphore waitSemaphore = default)
        {
            var wait = oldLayout == Silk.NET.Vulkan.ImageLayout.Undefined
                ? swapchain.ImageAvailableSemaphore
                : waitSemaphore;
            var signal = default(Silk.NET.Vulkan.Semaphore);

            // Present transition must CPU-join. Use the swapchain InFlightFence on the
            // sync path so Game Acquire(nonBlocking:false) can wait/reset it next frame — without
            // this, fences stay unsignaled after Reset and Acquire hangs after maxFramesInFlight.
            // Never pass InFlightFence through the async pool (slot recycling desync).
            // Do NOT make present transition async + Present-wait-on-semaphore: Windows WSI
            // vblank-paces QueuePresent waits and tanks uncapped editor/play FPS.
            bool presentTransition = newLayout == Silk.NET.Vulkan.ImageLayout.PresentSrcKhr;
            var submitFence = presentTransition ? swapchain.InFlightFence : default(Silk.NET.Vulkan.Fence);
            
            var waitStage = (oldLayout == ImageLayout.Undefined)
                ? PipelineStageFlags.AllCommandsBit
                : PipelineStageFlags.ColorAttachmentOutputBit;

            Action<VulkanCommandBuffer> record = cmd =>
            {
                if (clearColor.HasValue)
                {
                    TransitionImage(cmd, swapchain.Images[imageIndex], oldLayout, ImageLayout.TransferDstOptimal);

                    var clearValue = new ClearColorValue(clearColor.Value.X, clearColor.Value.Y, clearColor.Value.Z, clearColor.Value.W);
                    var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
                    Context.Vk.CmdClearColorImage(cmd.Handle, swapchain.Images[imageIndex], ImageLayout.TransferDstOptimal, &clearValue, 1, &range);

                    TransitionImage(cmd, swapchain.Images[imageIndex], ImageLayout.TransferDstOptimal, newLayout);
                }
                else
                {
                    TransitionImage(cmd, swapchain.Images[imageIndex], oldLayout, newLayout);
                }
            };

            if (async && !presentTransition)
                Transfer.ExecuteOneTimeCommandAsync(record, wait, signal, submitFence, waitStage);
            else
                Transfer.ExecuteOneTimeCommand(record, wait, signal, submitFence, waitStage);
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
            Context?.Dispose();
        }
    }
}
