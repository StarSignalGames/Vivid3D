#include "VirtualRender.h"

#include <vulkan/vulkan.h>

VR_API int __cdecl vr_record_cluster_compute(const VrClusterComputePass* pass)
{
    if (pass == nullptr || pass->Cmd == 0)
        return 0;
    if (pass->GenPipeline == 0 || pass->CullPipeline == 0)
        return 0;
    if (pass->GenLayout == 0 || pass->CullLayout == 0 || pass->DescriptorSet == 0)
        return 0;
    if (pass->CounterBuffer == 0 || pass->GridX == 0 || pass->GridY == 0 || pass->GridZ == 0)
        return 0;
    if (pass->PushSize == 0 || pass->PushSize > sizeof(pass->Push))
        return 0;

    VkCommandBuffer cmd = (VkCommandBuffer)pass->Cmd;
    VkDescriptorSet set = (VkDescriptorSet)pass->DescriptorSet;
    VkShaderStageFlags stages = VK_SHADER_STAGE_COMPUTE_BIT | VK_SHADER_STAGE_FRAGMENT_BIT;

    vkCmdBindPipeline(cmd, VK_PIPELINE_BIND_POINT_COMPUTE, (VkPipeline)pass->GenPipeline);
    vkCmdBindDescriptorSets(
        cmd, VK_PIPELINE_BIND_POINT_COMPUTE, (VkPipelineLayout)pass->GenLayout,
        0, 1, &set, 0, nullptr);
    vkCmdPushConstants(cmd, (VkPipelineLayout)pass->GenLayout, stages, 0, pass->PushSize, pass->Push);
    vkCmdDispatch(cmd, pass->GridX, pass->GridY, pass->GridZ);

    VkMemoryBarrier afterGen{};
    afterGen.sType = VK_STRUCTURE_TYPE_MEMORY_BARRIER;
    afterGen.srcAccessMask = VK_ACCESS_SHADER_WRITE_BIT;
    afterGen.dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
    vkCmdPipelineBarrier(
        cmd,
        VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT,
        VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT,
        0, 1, &afterGen, 0, nullptr, 0, nullptr);

    vkCmdFillBuffer(cmd, (VkBuffer)pass->CounterBuffer, 0, 4, 0);

    VkMemoryBarrier afterFill{};
    afterFill.sType = VK_STRUCTURE_TYPE_MEMORY_BARRIER;
    afterFill.srcAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
    afterFill.dstAccessMask = VK_ACCESS_SHADER_READ_BIT | VK_ACCESS_SHADER_WRITE_BIT;
    vkCmdPipelineBarrier(
        cmd,
        VK_PIPELINE_STAGE_TRANSFER_BIT,
        VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT,
        0, 1, &afterFill, 0, nullptr, 0, nullptr);

    vkCmdBindPipeline(cmd, VK_PIPELINE_BIND_POINT_COMPUTE, (VkPipeline)pass->CullPipeline);
    vkCmdBindDescriptorSets(
        cmd, VK_PIPELINE_BIND_POINT_COMPUTE, (VkPipelineLayout)pass->CullLayout,
        0, 1, &set, 0, nullptr);
    vkCmdPushConstants(cmd, (VkPipelineLayout)pass->CullLayout, stages, 0, pass->PushSize, pass->Push);
    uint32_t cullX = (pass->GridX + 15u) / 16u;
    uint32_t cullY = (pass->GridY + 15u) / 16u;
    vkCmdDispatch(cmd, cullX, cullY, pass->GridZ);

    VkMemoryBarrier afterCull{};
    afterCull.sType = VK_STRUCTURE_TYPE_MEMORY_BARRIER;
    afterCull.srcAccessMask = VK_ACCESS_SHADER_WRITE_BIT;
    afterCull.dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
    vkCmdPipelineBarrier(
        cmd,
        VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT,
        VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT,
        0, 1, &afterCull, 0, nullptr, 0, nullptr);
    return 1;
}
