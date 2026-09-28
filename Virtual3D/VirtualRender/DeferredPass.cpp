#include "VirtualRender.h"

#include <vulkan/vulkan.h>

VR_API int __cdecl vr_record_deferred(const VrDeferredPass* pass)
{
    if (pass == nullptr || pass->Cmd == 0 || pass->Pipeline == 0 || pass->PipelineLayout == 0)
        return 0;
    if (pass->ColorView == 0 || pass->Width == 0 || pass->Height == 0)
        return 0;
    if (pass->PushSize == 0 || pass->PushSize > sizeof(pass->Push))
        return 0;
    for (int i = 0; i < 3; i++)
    {
        if (pass->Sets[i] == 0)
            return 0;
    }

    VkCommandBuffer cmd = (VkCommandBuffer)pass->Cmd;

    VkRenderingAttachmentInfo color{};
    color.sType = VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO;
    color.imageView = (VkImageView)pass->ColorView;
    color.imageLayout = VK_IMAGE_LAYOUT_GENERAL;
    color.loadOp = pass->Clear != 0 ? VK_ATTACHMENT_LOAD_OP_CLEAR : VK_ATTACHMENT_LOAD_OP_LOAD;
    color.storeOp = VK_ATTACHMENT_STORE_OP_STORE;
    color.clearValue.color.float32[3] = 1.0f;

    VkRenderingInfo rendering{};
    rendering.sType = VK_STRUCTURE_TYPE_RENDERING_INFO;
    rendering.renderArea.extent = { pass->Width, pass->Height };
    rendering.layerCount = 1;
    rendering.colorAttachmentCount = 1;
    rendering.pColorAttachments = &color;

    vkCmdBeginRendering(cmd, &rendering);

    vkCmdBindPipeline(cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, (VkPipeline)pass->Pipeline);

    VkViewport viewport{};
    viewport.x = 0.0f;
    viewport.y = (float)pass->Height;
    viewport.width = (float)pass->Width;
    viewport.height = -(float)pass->Height;
    viewport.minDepth = 0.0f;
    viewport.maxDepth = 1.0f;
    vkCmdSetViewport(cmd, 0, 1, &viewport);

    VkRect2D scissor{};
    scissor.extent = { pass->Width, pass->Height };
    vkCmdSetScissor(cmd, 0, 1, &scissor);

    VkDescriptorSet sets[3] = {
        (VkDescriptorSet)pass->Sets[0],
        (VkDescriptorSet)pass->Sets[1],
        (VkDescriptorSet)pass->Sets[2]
    };
    vkCmdBindDescriptorSets(
        cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, (VkPipelineLayout)pass->PipelineLayout,
        0, 3, sets, 0, nullptr);

    VkShaderStageFlags stages = VK_SHADER_STAGE_COMPUTE_BIT | VK_SHADER_STAGE_FRAGMENT_BIT;
    vkCmdPushConstants(cmd, (VkPipelineLayout)pass->PipelineLayout, stages, 0, pass->PushSize, pass->Push);
    vkCmdDraw(cmd, 3, 1, 0, 0);
    vkCmdEndRendering(cmd);
    return 1;
}
