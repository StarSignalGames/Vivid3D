using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Graphics.Vulkan
{
    internal static unsafe class DescriptorSetWriter
    {
        public static void Update(Virtual3D.Draw.VulkanRTContext context, DescriptorSet set, ReadOnlySpan<DescriptorWrite> writes)
        {
            if (set is not DescriptorSetVK vkSet) throw new ArgumentException("Descriptor set must be Vulkan.", nameof(set));
            if (vkSet.Handle.Handle == 0)
                throw new InvalidOperationException("Descriptor set handle is null — refusing vkUpdateDescriptorSets.");
            var native = stackalloc WriteDescriptorSet[writes.Length];
            var buffers = stackalloc DescriptorBufferInfo[writes.Length];
            var images = stackalloc DescriptorImageInfo[writes.Length];
            for (int i = 0; i < writes.Length; i++)
            {
                native[i] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = vkSet.Handle, DstBinding = writes[i].Binding, DstArrayElement = writes[i].ArrayElement, DescriptorCount = 1, DescriptorType = VulkanConversions.ToVkDescriptor(writes[i].Type) };
                if (writes[i].Buffer is GPUBufferVK buffer)
                {
                    buffers[i] = new DescriptorBufferInfo { Buffer = buffer.VkBuffer, Offset = writes[i].BufferOffset, Range = writes[i].BufferRange };
                    native[i].PBufferInfo = &buffers[i];
                }
                else if (writes[i].BufferHandle != 0)
                {
                    buffers[i] = new DescriptorBufferInfo
                    {
                        Buffer = new Silk.NET.Vulkan.Buffer((ulong)(long)writes[i].BufferHandle),
                        Offset = writes[i].BufferOffset,
                        Range = writes[i].BufferRange
                    };
                    native[i].PBufferInfo = &buffers[i];
                }
                else
                {
                    var imageView = writes[i].ImageView is TextureViewVK view
                        ? view.Handle
                        : new ImageView((ulong)(long)writes[i].ImageViewHandle);
                    var sampler = writes[i].Sampler is SamplerVK samplerVk
                        ? samplerVk.Handle
                        : new Silk.NET.Vulkan.Sampler((ulong)(long)writes[i].SamplerHandle);

                    // Null image views crash the Vulkan loader with ExecutionEngineException.
                    if (imageView.Handle == 0 &&
                        (writes[i].Type == Virtual3D.Graphics.DescriptorType.CombinedImageSampler ||
                         writes[i].Type == Virtual3D.Graphics.DescriptorType.SampledImage ||
                         writes[i].Type == Virtual3D.Graphics.DescriptorType.StorageImage))
                    {
                        throw new InvalidOperationException(
                            $"Descriptor write binding {writes[i].Binding} has a null ImageView (type={writes[i].Type}).");
                    }

                    images[i] = new DescriptorImageInfo
                    {
                        ImageView = imageView,
                        Sampler = sampler,
                        ImageLayout = VulkanConversions.ToVk(writes[i].ImageState)
                    };
                    native[i].PImageInfo = &images[i];
                }
            }
            context.Vk.UpdateDescriptorSets(context.Device, (uint)writes.Length, native, 0, null);
        }
    }
}
