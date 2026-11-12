#include "VirtualRender.h"

#include <vulkan/vulkan.h>

static PFN_vkCmdBeginRendering g_cmdBeginRendering = nullptr;
static PFN_vkCmdEndRendering g_cmdEndRendering = nullptr;
static PFN_vkCmdSetCullMode g_cmdSetCullMode = nullptr;
static PFN_vkCmdSetDepthTestEnable g_cmdSetDepthTestEnable = nullptr;
static PFN_vkCmdSetDepthWriteEnable g_cmdSetDepthWriteEnable = nullptr;
static int g_procsReady = 0;

void VrLoadDeviceProcs(uint64_t device)
{
    g_procsReady = 0;
    g_cmdBeginRendering = nullptr;
    g_cmdEndRendering = nullptr;
    g_cmdSetCullMode = nullptr;
    g_cmdSetDepthTestEnable = nullptr;
    g_cmdSetDepthWriteEnable = nullptr;

    if (device == 0)
        return;

    VkDevice vkDevice = (VkDevice)device;
    g_cmdBeginRendering = (PFN_vkCmdBeginRendering)vkGetDeviceProcAddr(vkDevice, "vkCmdBeginRendering");
    g_cmdEndRendering = (PFN_vkCmdEndRendering)vkGetDeviceProcAddr(vkDevice, "vkCmdEndRendering");
    g_cmdSetCullMode = (PFN_vkCmdSetCullMode)vkGetDeviceProcAddr(vkDevice, "vkCmdSetCullMode");
    g_cmdSetDepthTestEnable = (PFN_vkCmdSetDepthTestEnable)vkGetDeviceProcAddr(vkDevice, "vkCmdSetDepthTestEnable");
    g_cmdSetDepthWriteEnable = (PFN_vkCmdSetDepthWriteEnable)vkGetDeviceProcAddr(vkDevice, "vkCmdSetDepthWriteEnable");

    g_procsReady = g_cmdBeginRendering != nullptr && g_cmdEndRendering != nullptr;
}

static void RecordSubPass(VkCommandBuffer cmd, const VrVisBufferPass* pass, const VrVisSubPass* sub)
{
    if (sub->DrawCount == 0 || sub->Pipeline == 0 || sub->InstanceBuffer == 0 || sub->IndirectBuffer == 0)
        return;

    vkCmdBindPipeline(cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, (VkPipeline)sub->Pipeline);

    if (pass->DynamicDepthCull != 0 &&
        g_cmdSetCullMode != nullptr &&
        g_cmdSetDepthTestEnable != nullptr &&
        g_cmdSetDepthWriteEnable != nullptr)
    {
        g_cmdSetDepthTestEnable(cmd, VK_TRUE);
        g_cmdSetDepthWriteEnable(cmd, VK_TRUE);
        g_cmdSetCullMode(cmd, (VkCullModeFlags)sub->CullMode);
    }

    VkShaderStageFlags stages =
        VK_SHADER_STAGE_VERTEX_BIT |
        VK_SHADER_STAGE_FRAGMENT_BIT |
        VK_SHADER_STAGE_TASK_BIT_EXT |
        VK_SHADER_STAGE_MESH_BIT_EXT;
    vkCmdPushConstants(cmd, (VkPipelineLayout)pass->PipelineLayout, stages, 0, pass->PushSize, pass->Push);

    VkBuffer instance = (VkBuffer)sub->InstanceBuffer;
    VkDeviceSize offset = 0;
    vkCmdBindVertexBuffers(cmd, 1, 1, &instance, &offset);

    uint32_t stride = pass->DrawStride != 0 ? pass->DrawStride : 20u;
    vkCmdDrawIndexedIndirect(cmd, (VkBuffer)sub->IndirectBuffer, 0, sub->DrawCount, stride);
}

VR_API int __cdecl vr_record_vis_buffer(const VrVisBufferPass* pass)
{
    if (!g_procsReady || pass == nullptr)
        return 0;
    if (pass->Cmd == 0 || pass->ColorView == 0 || pass->DepthView == 0)
        return 0;
    if (pass->Width == 0 || pass->Height == 0 || pass->PushSize == 0 || pass->PushSize > sizeof(pass->Push))
        return 0;
    if (pass->PipelineLayout == 0 || pass->IndexBuffer == 0)
        return 0;

    VkCommandBuffer cmd = (VkCommandBuffer)pass->Cmd;

    VkRenderingAttachmentInfo color{};
    color.sType = VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO;
    color.imageView = (VkImageView)pass->ColorView;
    color.imageLayout = VK_IMAGE_LAYOUT_GENERAL;
    color.loadOp = VK_ATTACHMENT_LOAD_OP_CLEAR;
    color.storeOp = VK_ATTACHMENT_STORE_OP_STORE;

    VkRenderingAttachmentInfo depth{};
    depth.sType = VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO;
    depth.imageView = (VkImageView)pass->DepthView;
    depth.imageLayout = VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL;
    depth.loadOp = VK_ATTACHMENT_LOAD_OP_CLEAR;
    depth.storeOp = VK_ATTACHMENT_STORE_OP_STORE;
    depth.clearValue.depthStencil.depth = 1.0f;
    depth.clearValue.depthStencil.stencil = 0;

    VkRenderingInfo rendering{};
    rendering.sType = VK_STRUCTURE_TYPE_RENDERING_INFO;
    rendering.renderArea.offset = { 0, 0 };
    rendering.renderArea.extent = { pass->Width, pass->Height };
    rendering.layerCount = 1;
    rendering.colorAttachmentCount = 1;
    rendering.pColorAttachments = &color;
    rendering.pDepthAttachment = &depth;

    g_cmdBeginRendering(cmd, &rendering);

    VkViewport viewport{};
    viewport.x = 0.0f;
    viewport.y = (float)pass->Height;
    viewport.width = (float)pass->Width;
    viewport.height = -(float)pass->Height;
    viewport.minDepth = 0.0f;
    viewport.maxDepth = 1.0f;
    vkCmdSetViewport(cmd, 0, 1, &viewport);

    VkRect2D scissor{};
    scissor.offset = { 0, 0 };
    scissor.extent = { pass->Width, pass->Height };
    vkCmdSetScissor(cmd, 0, 1, &scissor);

    vkCmdBindIndexBuffer(cmd, (VkBuffer)pass->IndexBuffer, 0, VK_INDEX_TYPE_UINT32);

    VkDescriptorSet sets[2] = {
        (VkDescriptorSet)pass->ResolveSet,
        (VkDescriptorSet)pass->TextureSet
    };
    vkCmdBindDescriptorSets(
        cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, (VkPipelineLayout)pass->PipelineLayout,
        0, 2, sets, 0, nullptr);

    RecordSubPass(cmd, pass, &pass->Culled);
    RecordSubPass(cmd, pass, &pass->NoCull);

    g_cmdEndRendering(cmd);
    return 1;
}
