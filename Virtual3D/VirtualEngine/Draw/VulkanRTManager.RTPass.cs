using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRTManager
    {
        private static readonly ImageSubresourceRange ColorSubresource =
            new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);

        private static readonly ImageSubresourceRange DepthSubresource =
            new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, 1);

        private void InsertRTImageBarrier(
            CommandBuffer cmd,
            Image image,
            ImageLayout oldLayout,
            ImageLayout newLayout,
            AccessFlags srcAccess,
            AccessFlags dstAccess,
            ImageSubresourceRange subresource)
        {
            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = srcAccess,
                DstAccessMask = dstAccess,
                OldLayout = oldLayout,
                NewLayout = newLayout,
                Image = image,
                SubresourceRange = subresource,
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 1, &barrier);
        }

        /// <summary>
        /// C# Vulkan RT pass: G-buffer barriers → TraceRays → temporal accumulate →
        /// history copy → A-Trous denoise → hybrid compose. Native Rust is not used.
        /// </summary>
        private void RecordRTPassManaged(
            CommandBuffer cmd,
            Matrix4 view,
            Matrix4 proj,
            Vector3 camPos,
            float near,
            float far,
            int lightCount,
            bool hasRtGeometry)
        {
            var rw = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit;
            var caW = AccessFlags.ColorAttachmentWriteBit;
            var dsW = AccessFlags.DepthStencilAttachmentWriteBit;
            var shW = AccessFlags.ShaderWriteBit;
            var shR = AccessFlags.ShaderReadBit;
            var memRw = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit;

            InsertRTImageBarrier(cmd, _renderColorImage, ImageLayout.General, ImageLayout.General, caW, rw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderNormalImage, ImageLayout.General, ImageLayout.General, caW, rw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderAlbedoImage, ImageLayout.General, ImageLayout.General, caW, rw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderVelocityImage, ImageLayout.General, ImageLayout.General, caW, rw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderDepthImage, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.ShaderReadOnlyOptimal, dsW, shR, DepthSubresource);
            InsertRTImageBarrier(cmd, _rayResultImage, ImageLayout.General, ImageLayout.General, 0, shW, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderLinearDepthImage, ImageLayout.General, ImageLayout.General, caW, shR, ColorSubresource);

            var finalInvView = Matrix4.Invert(view);
            var camForward = -finalInvView.Column2.Xyz;
            var zRemap = Matrix4.CreateScale(1, 1, 0.5f) * Matrix4.CreateTranslation(0, 0, 0.5f);
            var vProj = proj * zRemap;
            var finalInvProj = Matrix4.Invert(vProj);

            if (hasRtGeometry)
            {
                Pipeline rtPipeline;
                PipelineLayout rtLayout;
                lock (_rtPipelineLock)
                {
                    rtPipeline = _rtPipeline;
                    rtLayout = _pipelineLayout;
                }

                if (rtPipeline.Handle != 0
                    && rtLayout.Handle != 0
                    && _raygenRegion.DeviceAddress != 0
                    && _ctx.RTPipeline != null)
                {
                    _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.RayTracingKhr, rtPipeline);
                    var dsArr = stackalloc DescriptorSet[2]
                    {
                        _rtDescriptorSets[GameRenderer.FrameIndex],
                        _textureDescriptorSet
                    };
                    _ctx.Vk.CmdBindDescriptorSets(
                        cmd, PipelineBindPoint.RayTracingKhr, rtLayout, 0, 2, dsArr, 0, null);

                    var constants = new RTConstants
                    {
                        InvView = finalInvView,
                        InvProj = finalInvProj,
                        CamPos = new Vector4(camPos, 1.0f),
                        LightCount = lightCount,
                        LightBufferAddress = _lightBuffer?.GetDeviceAddress() ?? 0,
                        MaterialBufferAddress = _materialBuffer?.GetDeviceAddress() ?? 0,
                        GeometryBufferAddress = _geometryBuffer?.GetDeviceAddress() ?? 0,
                        BoneBufferAddress = _boneBuffer?.GetDeviceAddress() ?? 0
                    };
                    _ctx.Vk.CmdPushConstants(
                        cmd,
                        rtLayout,
                        ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ClosestHitBitKhr,
                        0,
                        (uint)sizeof(RTConstants),
                        &constants);

                    fixed (StridedDeviceAddressRegionKHR* pRaygen = &_raygenRegion)
                    fixed (StridedDeviceAddressRegionKHR* pMiss = &_missRegion)
                    fixed (StridedDeviceAddressRegionKHR* pHit = &_hitRegion)
                    fixed (StridedDeviceAddressRegionKHR* pCallable = &_callableRegion)
                    {
                        _ctx.RTPipeline.CmdTraceRays(
                            cmd, pRaygen, pMiss, pHit, pCallable,
                            (uint)_renderWidth, (uint)_renderHeight, 1);
                    }

                    TemporalAccumulate(cmd, view, vProj, camPos, camForward);
                    CopyResultToHistory(cmd);
                    if (_denoisePipeline.Handle != 0)
                        Denoise(cmd);
                }
            }

            ComposeHybrid(cmd, proj, near, far);

            InsertRTImageBarrier(cmd, _renderColorImage, ImageLayout.General, ImageLayout.General, memRw, memRw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderDepthImage, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.ShaderReadOnlyOptimal, memRw, memRw, DepthSubresource);
            InsertRTImageBarrier(cmd, _hybridHdrImage, ImageLayout.General, ImageLayout.General, memRw, memRw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderAlbedoImage, ImageLayout.General, ImageLayout.General, memRw, memRw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderVelocityImage, ImageLayout.General, ImageLayout.General, memRw, memRw, ColorSubresource);
        }
    }
}
