using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

namespace Virtual3D.Vulkan
{
    /// <summary>
    /// Thin wrapper for one-shot descriptor pushes (no pool allocation per dispatch).
    /// </summary>
    public static unsafe class VulkanPushDescriptors
    {
        public static void Push(
            KhrPushDescriptor khrPushDescriptor,
            CommandBuffer cmd,
            PipelineBindPoint bindPoint,
            PipelineLayout layout,
            uint set,
            ReadOnlySpan<WriteDescriptorSet> writes)
        {
            if (writes.Length == 0)
                return;

            fixed (WriteDescriptorSet* pWrites = writes)
            {
                khrPushDescriptor.CmdPushDescriptorSet(
                    cmd, bindPoint, layout, set, (uint)writes.Length, pWrites);
            }
        }
    }
}
