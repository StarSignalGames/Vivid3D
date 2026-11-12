#include "VirtualRender.h"

#include <vulkan/vulkan.h>

VR_API int __cdecl vr_record_hiz(const VrHiZPass* pass)
{
    if (pass == nullptr || pass->Cmd == 0 || pass->Pipeline == 0 || pass->PipelineLayout == 0)
        return 0;
    if (pass->DepthImage == 0 || pass->Width == 0 || pass->Height == 0)
        return 0;
    if (pass->MipLevels < 2 || pass->MipLevels > 17)
        return 0;

    uint32_t steps = pass->MipLevels - 1u;
    if (steps > 16u)
        return 0;
    for (uint32_t i = 0; i < steps; i++)
    {
        if (pass->DescriptorSets[i] == 0)
            return 0;
    }

    VkCommandBuffer cmd = (VkCommandBuffer)pass->Cmd;
    VkPipelineLayout layout = (VkPipelineLayout)pass->PipelineLayout;
    VkImage depthImage = (VkImage)pass->DepthImage;

    vkCmdBindPipeline(cmd, VK_PIPELINE_BIND_POINT_COMPUTE, (VkPipeline)pass->Pipeline);

    uint32_t curW = pass->Width;
    uint32_t curH = pass->Height;

    for (uint32_t i = 0; i < steps; i++)
    {
        VkImageMemoryBarrier barrier{};
        barrier.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
        barrier.srcAccessMask = (i == 0)
            ? VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT
            : VK_ACCESS_SHADER_WRITE_BIT;
        barrier.dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
        barrier.oldLayout = VK_IMAGE_LAYOUT_GENERAL;
        barrier.newLayout = VK_IMAGE_LAYOUT_GENERAL;
        barrier.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        barrier.image = depthImage;
        barrier.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
        barrier.subresourceRange.baseMipLevel = i;
        barrier.subresourceRange.levelCount = 1;
        barrier.subresourceRange.baseArrayLayer = 0;
        barrier.subresourceRange.layerCount = 1;

        VkPipelineStageFlags srcStage = (i == 0)
            ? VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT
            : VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT;
        vkCmdPipelineBarrier(
            cmd, srcStage, VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT,
            0, 0, nullptr, 0, nullptr, 1, &barrier);

        VkDescriptorSet set = (VkDescriptorSet)pass->DescriptorSets[i];
        vkCmdBindDescriptorSets(
            cmd, VK_PIPELINE_BIND_POINT_COMPUTE, layout,
            0, 1, &set, 0, nullptr);

        float push[2] = {
            1.0f / (float)curW,
            1.0f / (float)curH
        };
        vkCmdPushConstants(
            cmd, layout, VK_SHADER_STAGE_COMPUTE_BIT,
            0, sizeof(push), push);

        uint32_t nextW = curW > 1u ? curW / 2u : 1u;
        uint32_t nextH = curH > 1u ? curH / 2u : 1u;
        vkCmdDispatch(cmd, (nextW + 15u) / 16u, (nextH + 15u) / 16u, 1);

        curW = nextW;
        curH = nextH;
    }

    VkImageMemoryBarrier finalBarrier{};
    finalBarrier.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
    finalBarrier.srcAccessMask = VK_ACCESS_SHADER_WRITE_BIT;
    finalBarrier.dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
    finalBarrier.oldLayout = VK_IMAGE_LAYOUT_GENERAL;
    finalBarrier.newLayout = VK_IMAGE_LAYOUT_GENERAL;
    finalBarrier.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    finalBarrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    finalBarrier.image = depthImage;
    finalBarrier.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
    finalBarrier.subresourceRange.baseMipLevel = 0;
    finalBarrier.subresourceRange.levelCount = pass->MipLevels;
    finalBarrier.subresourceRange.baseArrayLayer = 0;
    finalBarrier.subresourceRange.layerCount = 1;
    vkCmdPipelineBarrier(
        cmd,
        VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT,
        VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT,
        0, 0, nullptr, 0, nullptr, 1, &finalBarrier);
    return 1;
}
