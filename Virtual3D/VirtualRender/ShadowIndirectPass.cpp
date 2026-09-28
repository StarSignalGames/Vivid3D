#include "VirtualRender.h"

#include <vulkan/vulkan.h>

VR_API int __cdecl vr_record_shadow_indirect(const VrShadowIndirectPass* pass)
{
    if (pass == nullptr || pass->Cmd == 0 || pass->Pipeline == 0 || pass->PipelineLayout == 0)
        return 0;
    if (pass->DrawCount == 0)
        return 1;
    if (pass->IndexBuffer == 0 || pass->IndirectBuffer == 0 || pass->DescriptorSet == 0)
        return 0;
    if (pass->PushSize == 0 || pass->PushSize > sizeof(pass->Push))
        return 0;

    VkCommandBuffer cmd = (VkCommandBuffer)pass->Cmd;
    vkCmdBindPipeline(cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, (VkPipeline)pass->Pipeline);

    VkDescriptorSet set = (VkDescriptorSet)pass->DescriptorSet;
    vkCmdBindDescriptorSets(
        cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, (VkPipelineLayout)pass->PipelineLayout,
        0, 1, &set, 0, nullptr);

    vkCmdBindIndexBuffer(cmd, (VkBuffer)pass->IndexBuffer, 0, VK_INDEX_TYPE_UINT32);

    VkShaderStageFlags stages = VK_SHADER_STAGE_VERTEX_BIT | VK_SHADER_STAGE_FRAGMENT_BIT;
    vkCmdPushConstants(cmd, (VkPipelineLayout)pass->PipelineLayout, stages, 0, pass->PushSize, pass->Push);

    uint32_t stride = pass->DrawStride != 0 ? pass->DrawStride : 20u;
    vkCmdDrawIndexedIndirect(cmd, (VkBuffer)pass->IndirectBuffer, (VkDeviceSize)pass->IndirectOffset, pass->DrawCount, stride);
    return 1;
}
