#include "VirtualRender.h"

#include <vector>
#include <vulkan/vulkan.h>

void VrClearDescriptorCache()
{
}

static bool IsImageType(uint32_t type)
{
    return type == VK_DESCRIPTOR_TYPE_SAMPLER
        || type == VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER
        || type == VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE
        || type == VK_DESCRIPTOR_TYPE_STORAGE_IMAGE;
}

static bool IsBufferType(uint32_t type)
{
    return type == VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER
        || type == VK_DESCRIPTOR_TYPE_STORAGE_BUFFER;
}

// One Vulkan write per array element. A single descriptorCount>1 update did not
// match the C# writer and left spot/point shadow arrays sampling garbage.
VR_API int __cdecl vr_write_descriptors(const VrDescBatch* batch)
{
    uint64_t device = VrBoundDevice();
    if (device == 0 || batch == nullptr || batch->WriteCount == 0 || batch->Writes == nullptr)
        return 0;
    if (batch->ImageCount > 0 && batch->Images == nullptr)
        return 0;
    if (batch->BufferCount > 0 && batch->Buffers == nullptr)
        return 0;

    uint32_t elementCount = 0;
    for (uint32_t i = 0; i < batch->WriteCount; i++)
    {
        const VrDescWrite& write = batch->Writes[i];
        if (write.Set == 0 || write.Count == 0)
            return 0;
        bool image = IsImageType(write.Type);
        bool buffer = IsBufferType(write.Type);
        if (image == buffer)
            return 0;
        if (image)
        {
            if (write.ResourceIndex + write.Count > batch->ImageCount)
                return 0;
            for (uint32_t e = 0; e < write.Count; e++)
            {
                if (batch->Images[write.ResourceIndex + e].View == 0 && write.Type != VK_DESCRIPTOR_TYPE_SAMPLER)
                    return 0;
            }
        }
        else if (write.ResourceIndex + write.Count > batch->BufferCount)
        {
            return 0;
        }
        else
        {
            for (uint32_t e = 0; e < write.Count; e++)
            {
                if (batch->Buffers[write.ResourceIndex + e].Buffer == 0)
                    return 0;
            }
        }
        elementCount += write.Count;
    }

    std::vector<VkDescriptorImageInfo> images(batch->ImageCount);
    std::vector<VkDescriptorBufferInfo> buffers(batch->BufferCount);
    for (uint32_t i = 0; i < batch->ImageCount; i++)
    {
        images[i].sampler = (VkSampler)batch->Images[i].Sampler;
        images[i].imageView = (VkImageView)batch->Images[i].View;
        images[i].imageLayout = (VkImageLayout)batch->Images[i].Layout;
    }
    for (uint32_t i = 0; i < batch->BufferCount; i++)
    {
        buffers[i].buffer = (VkBuffer)batch->Buffers[i].Buffer;
        buffers[i].offset = batch->Buffers[i].Offset;
        buffers[i].range = batch->Buffers[i].Range;
    }

    std::vector<VkWriteDescriptorSet> writes(elementCount);
    uint32_t dst = 0;
    for (uint32_t i = 0; i < batch->WriteCount; i++)
    {
        const VrDescWrite& src = batch->Writes[i];
        for (uint32_t e = 0; e < src.Count; e++)
        {
            VkWriteDescriptorSet& write = writes[dst++];
            write.sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
            write.dstSet = (VkDescriptorSet)src.Set;
            write.dstBinding = src.Binding;
            write.dstArrayElement = src.ArrayElement + e;
            write.descriptorCount = 1;
            write.descriptorType = (VkDescriptorType)src.Type;
            if (IsImageType(src.Type))
                write.pImageInfo = &images[src.ResourceIndex + e];
            else
                write.pBufferInfo = &buffers[src.ResourceIndex + e];
        }
    }

    vkUpdateDescriptorSets((VkDevice)device, elementCount, writes.data(), 0, nullptr);
    return 1;
}
