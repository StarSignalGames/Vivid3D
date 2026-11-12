#include "VirtualRender.h"

#include <vulkan/vulkan.h>

VR_API int __cdecl vr_record_resolve(const VrResolvePass* pass)
{
    if (pass == nullptr || pass->Cmd == 0 || pass->Pipeline == 0 || pass->PipelineLayout == 0)
        return 0;
    if (pass->Width == 0 || pass->Height == 0 || pass->PushSize == 0 || pass->PushSize > sizeof(pass->Push))
        return 0;
    for (int i = 0; i < 5; i++)
    {
        if (pass->ColorViews[i] == 0)
            return 0;
    }

    VkCommandBuffer cmd = (VkCommandBuffer)pass->Cmd;

    VkRenderingAttachmentInfo colors[5]{};
    for (int i = 0; i < 5; i++)
    {
        colors[i].sType = VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO;
        colors[i].imageView = (VkImageView)pass->ColorViews[i];
        colors[i].imageLayout = VK_IMAGE_LAYOUT_GENERAL;
        colors[i].loadOp = VK_ATTACHMENT_LOAD_OP_CLEAR;
        colors[i].storeOp = VK_ATTACHMENT_STORE_OP_STORE;
        if (i == 4)
            colors[i].clearValue.color.float32[0] = pass->LinearDepthClear;
    }

    VkRenderingInfo rendering{};
    rendering.sType = VK_STRUCTURE_TYPE_RENDERING_INFO;
    rendering.renderArea.extent = { pass->Width, pass->Height };
    rendering.layerCount = 1;
    rendering.colorAttachmentCount = 5;
    rendering.pColorAttachments = colors;

    vkCmdBeginRendering(cmd, &rendering);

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

    vkCmdBindPipeline(cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, (VkPipeline)pass->Pipeline);

    if (pass->DynamicDepthCull != 0)
    {
        vkCmdSetDepthTestEnable(cmd, VK_FALSE);
        vkCmdSetDepthWriteEnable(cmd, VK_FALSE);
        vkCmdSetCullMode(cmd, VK_CULL_MODE_NONE);
    }

    VkDescriptorSet sets[3] = {
        (VkDescriptorSet)pass->ResolveSet,
        (VkDescriptorSet)pass->TextureSet,
        (VkDescriptorSet)pass->VisSet
    };
    vkCmdBindDescriptorSets(
        cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, (VkPipelineLayout)pass->PipelineLayout,
        0, 3, sets, 0, nullptr);

    VkShaderStageFlags stages = VK_SHADER_STAGE_VERTEX_BIT | VK_SHADER_STAGE_FRAGMENT_BIT;
    vkCmdPushConstants(cmd, (VkPipelineLayout)pass->PipelineLayout, stages, 0, pass->PushSize, pass->Push);
    vkCmdDraw(cmd, 3, 1, 0, 0);
    vkCmdEndRendering(cmd);
    return 1;
}
