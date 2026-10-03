using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Vulkan
{
    /// <summary>
    /// Queue submission helpers built on <c>vkQueueSubmit2</c> (Vulkan 1.3 / sync2).
    /// </summary>
    public static unsafe class VulkanSubmit
    {
        private static readonly PipelineStageFlags2 SignalStageMask = PipelineStageFlags2.AllCommandsBit;

        /// <summary>
        /// Issues a command buffer with optional wait/signal semaphores using sync2 stage masks.
        /// Binary semaphores use value 0.
        /// </summary>
        public static void SubmitCommandBuffer(
            Vk vk, Queue queue, Fence fence,
            CommandBuffer commandBuffer,
            ReadOnlySpan<Silk.NET.Vulkan.Semaphore> waitSemaphores = default,
            ReadOnlySpan<PipelineStageFlags2> waitStages = default,
            ReadOnlySpan<Silk.NET.Vulkan.Semaphore> signalSemaphores = default)
        {
            if (waitSemaphores.Length != waitStages.Length)
                throw new ArgumentException("Wait semaphore and stage counts must match.");

            Span<SemaphoreSubmitInfo> waitInfos = default;
            Span<SemaphoreSubmitInfo> signalInfos = default;

            if (waitSemaphores.Length > 0)
            {
                waitInfos = stackalloc SemaphoreSubmitInfo[waitSemaphores.Length];
                for (int i = 0; i < waitSemaphores.Length; i++)
                {
                    waitInfos[i] = new SemaphoreSubmitInfo
                    {
                        SType = StructureType.SemaphoreSubmitInfo,
                        Semaphore = waitSemaphores[i],
                        Value = 0,
                        StageMask = waitStages[i],
                    };
                }
            }

            if (signalSemaphores.Length > 0)
            {
                signalInfos = stackalloc SemaphoreSubmitInfo[signalSemaphores.Length];
                for (int i = 0; i < signalSemaphores.Length; i++)
                {
                    signalInfos[i] = new SemaphoreSubmitInfo
                    {
                        SType = StructureType.SemaphoreSubmitInfo,
                        Semaphore = signalSemaphores[i],
                        Value = 0,
                        StageMask = SignalStageMask,
                    };
                }
            }

            SubmitCommandBuffer(vk, queue, fence, commandBuffer, waitInfos, signalInfos);
        }

        /// <summary>
        /// Issues a command buffer with full semaphore submit info (supports timeline values).
        /// </summary>
        public static void SubmitCommandBuffer(
            Vk vk, Queue queue, Fence fence,
            CommandBuffer commandBuffer,
            ReadOnlySpan<SemaphoreSubmitInfo> waitInfos,
            ReadOnlySpan<SemaphoreSubmitInfo> signalInfos)
        {
            Span<CommandBufferSubmitInfo> cmdInfos = stackalloc CommandBufferSubmitInfo[1];
            cmdInfos[0] = new CommandBufferSubmitInfo
            {
                SType = StructureType.CommandBufferSubmitInfo,
                CommandBuffer = commandBuffer,
            };

            fixed (SemaphoreSubmitInfo* pWait = waitInfos)
            fixed (CommandBufferSubmitInfo* pCmd = cmdInfos)
            fixed (SemaphoreSubmitInfo* pSignal = signalInfos)
            {
                var submit2 = new SubmitInfo2
                {
                    SType = StructureType.SubmitInfo2,
                    WaitSemaphoreInfoCount = (uint)waitInfos.Length,
                    PWaitSemaphoreInfos = waitInfos.Length > 0 ? pWait : null,
                    CommandBufferInfoCount = 1,
                    PCommandBufferInfos = pCmd,
                    SignalSemaphoreInfoCount = (uint)signalInfos.Length,
                    PSignalSemaphoreInfos = signalInfos.Length > 0 ? pSignal : null,
                };

                var result = vk.QueueSubmit2(queue, 1, &submit2, fence);
                if (result != Result.Success)
                {
                    if (result == Result.ErrorDeviceLost)
                        VulkanEngine.MarkDeviceLost("QueueSubmit2");
                    throw new Exception($"QueueSubmit2 failed: {result}");
                }
            }
        }
    }
}
