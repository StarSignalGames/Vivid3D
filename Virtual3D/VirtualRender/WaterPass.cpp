#include "VirtualRender.h"

#include <vulkan/vulkan.h>

VR_API int __cdecl vr_record_water(const VrWaterPass* pass)
{
    if (pass == nullptr || pass->Cmd == 0 || pass->Pipeline == 0 || pass->PipelineLayout == 0)
        return 0;
    if (pass->DescriptorSet == 0 || pass->ColorView == 0 || pass->LinearDepthView == 0 || pass->DepthView == 0)
        return 0;
    if (pass->Width == 0 || pass->Height == 0)
        return 0;
    if (pass->DrawCount == 0)
        return 1;
    if (pass->Draws == nullptr)
        return 0;

    VkCommandBuffer cmd = (VkCommandBuffer)pass->Cmd;

    VkRenderingAttachmentInfo colors[2]{};
    colors[0].sType = VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO;
    colors[0].imageView = (VkImageView)pass->ColorView;
    colors[0].imageLayout = VK_IMAGE_LAYOUT_GENERAL;
    colors[0].loadOp = VK_ATTACHMENT_LOAD_OP_LOAD;
    colors[0].storeOp = VK_ATTACHMENT_STORE_OP_STORE;

    colors[1].sType = VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO;
    colors[1].imageView = (VkImageView)pass->LinearDepthView;
    colors[1].imageLayout = VK_IMAGE_LAYOUT_GENERAL;
    colors[1].loadOp = VK_ATTACHMENT_LOAD_OP_LOAD;
    colors[1].storeOp = VK_ATTACHMENT_STORE_OP_STORE;

    VkRenderingAttachmentInfo depth{};
    depth.sType = VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO;
    depth.imageView = (VkImageView)pass->DepthView;
    depth.imageLayout = VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL;
    depth.loadOp = VK_ATTACHMENT_LOAD_OP_LOAD;
    depth.storeOp = VK_ATTACHMENT_STORE_OP_STORE;

    VkRenderingInfo rendering{};
    rendering.sType = VK_STRUCTURE_TYPE_RENDERING_INFO;
    rendering.renderArea.extent = { pass->Width, pass->Height };
    rendering.layerCount = 1;
    rendering.colorAttachmentCount = 2;
    rendering.pColorAttachments = colors;
    rendering.pDepthAttachment = &depth;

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
        vkCmdSetDepthTestEnable(cmd, VK_TRUE);
        vkCmdSetDepthWriteEnable(cmd, VK_TRUE);
        vkCmdSetCullMode(cmd, VK_CULL_MODE_NONE);
    }

    VkDescriptorSet set = (VkDescriptorSet)pass->DescriptorSet;
    vkCmdBindDescriptorSets(
        cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, (VkPipelineLayout)pass->PipelineLayout,
        0, 1, &set, 0, nullptr);

    VkShaderStageFlags stages = VK_SHADER_STAGE_VERTEX_BIT | VK_SHADER_STAGE_FRAGMENT_BIT;
    for (uint32_t i = 0; i < pass->DrawCount; i++)
    {
        const VrWaterDraw& draw = pass->Draws[i];
        if (draw.VertexBuffer == 0 || draw.IndexBuffer == 0 || draw.IndexCount == 0)
            continue;

        vkCmdPushConstants(
            cmd, (VkPipelineLayout)pass->PipelineLayout, stages, 0,
            (uint32_t)sizeof(draw.Push), draw.Push);

        VkBuffer vbo = (VkBuffer)draw.VertexBuffer;
        VkDeviceSize offset = 0;
        vkCmdBindVertexBuffers(cmd, 0, 1, &vbo, &offset);
        vkCmdBindIndexBuffer(cmd, (VkBuffer)draw.IndexBuffer, 0, VK_INDEX_TYPE_UINT32);
        vkCmdDrawIndexed(cmd, draw.IndexCount, 1, draw.FirstIndex, 0, 0);
    }

    vkCmdEndRendering(cmd);
    return 1;
}
