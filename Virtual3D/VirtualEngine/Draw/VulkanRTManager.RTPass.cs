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
            bool hasRtGeometry,
            int frameIdx = -1)
        {
            if (frameIdx < 0)
                frameIdx = GameRenderer.FrameIndex;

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
            // Grid/gizmo leave depth in DepthStencilReadOnlyOptimal. A barrier that claims
            // ShaderReadOnlyOptimal is an illegal transition and hangs TraceRays.
            var depthLayout = ImageLayout.ShaderReadOnlyOptimal;
            var raster = VulkanRasterManager.FindForRt(this);
            if (raster != null)
            {
                var tracked = raster.MainDepthLayout;
                if (tracked == ImageLayout.ShaderReadOnlyOptimal || tracked == ImageLayout.DepthStencilReadOnlyOptimal)
                    depthLayout = tracked;
            }
            InsertRTImageBarrier(cmd, _renderDepthImage, depthLayout, depthLayout, dsW, shR, DepthSubresource);
            InsertRTImageBarrier(cmd, _rayResultImage, ImageLayout.General, ImageLayout.General, 0, shW, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderLinearDepthImage, ImageLayout.General, ImageLayout.General, caW, shR, ColorSubresource);

            var finalInvView = Matrix4.Invert(view);
            var camForward = -finalInvView.Column2.Xyz;
            var zRemap = Matrix4.CreateScale(1, 1, 0.5f) * Matrix4.CreateTranslation(0, 0, 0.5f);
            var vProj = proj * zRemap;
            var finalInvProj = Matrix4.Invert(vProj);

            var rasterForWater = VulkanRasterManager.FindForRt(this);
            bool wantsRtWater = RtSettings.EnableRtWater && rasterForWater != null && rasterForWater.WantsRtWater;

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
                    BindRtTraceDescriptorSets(cmd, frameIdx);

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
                    constants.ApplyRtSettings();
                    constants.GeometryCount = _rtGeometryCount;
                    // Must match pipeline layout push range (rgen|chit|miss) — VUID-vkCmdPushConstants-offset-01796.
                    _ctx.Vk.CmdPushConstants(
                        cmd,
                        rtLayout,
                        ShaderStageFlags.RaygenBitKhr | ShaderStageFlags.ClosestHitBitKhr | ShaderStageFlags.MissBitKhr,
                        0,
                        (uint)sizeof(RTConstants),
                        &constants);

                    fixed (StridedDeviceAddressRegionKHR* pRaygen = &_raygenRegion)
                    fixed (StridedDeviceAddressRegionKHR* pMiss = &_missRegion)
                    fixed (StridedDeviceAddressRegionKHR* pHit = &_hitRegion)
                    fixed (StridedDeviceAddressRegionKHR* pCallable = &_callableRegion)
                    {
                        RtHangDiag.Note($"TraceRays RECORD extent={_renderWidth}x{_renderHeight} lights={lightCount}");
                        _ctx.RTPipeline.CmdTraceRays(
                            cmd, pRaygen, pMiss, pHit, pCallable,
                            (uint)_renderWidth, (uint)_renderHeight, 1);
                    }

                    ApplyRtPostFilters(cmd, view, vProj, camPos, camForward);
                }
            }
            else if (_rayResultImage.Handle != 0)
            {
                // No TLAS instances: clear ray buffer so hybrid compose keeps raster (stale
                // depths would otherwise paint the whole Scene View black).
                // Alpha 10000 matches rgba16f-safe miss sentinel / raster sky clear.
                var clear = new ClearColorValue(0f, 0f, 0f, 10000f);
                var range = ColorSubresource;
                InsertRTImageBarrier(cmd, _rayResultImage, ImageLayout.General, ImageLayout.TransferDstOptimal, shW, AccessFlags.TransferWriteBit, ColorSubresource);
                _ctx.Vk.CmdClearColorImage(cmd, _rayResultImage, ImageLayout.TransferDstOptimal, &clear, 1, &range);
                InsertRTImageBarrier(cmd, _rayResultImage, ImageLayout.TransferDstOptimal, ImageLayout.General, AccessFlags.TransferWriteBit, shR, ColorSubresource);
            }

            // Water RT needs HybridHdr even when there are no Full-RT primaries (RasterizerRT-only).
            if (hasRtGeometry || wantsRtWater)
            {
                if (wantsRtWater && !hasRtGeometry && _hybridHdrImage.Handle != 0)
                    LastOutputIsHybrid = true;
                ComposeHybrid(cmd, proj, near, far, frameIdx);
            }

            bool waterTraced = false;
            if (wantsRtWater)
                waterTraced = RecordWaterRtPass(cmd, view, proj, camPos, frameIdx, lightCount);

            // Water without RT maps must not keep HybridHdr present + bloom (boot DeviceLost).
            if (LastOutputIsHybrid && !hasRtGeometry && !waterTraced)
                LastOutputIsHybrid = false;

            RenderHybridParticleOverlay(cmd, view, proj);

            // Bloom was deferred from raster so skybox / ComposeHybrid / RT water cannot wipe it.
            // Composite onto HybridHdr (LastOutputIsHybrid) after those passes.
            // Skip while suspended / mid-reload — recording BeginRendering on a dying HybridHdr DeviceLost.
            if (LastOutputIsHybrid && !_rtTraceSuspended)
                (rasterForWater ?? VulkanRasterManager.FindForRt(this))?.RenderBloomCompositeForPresent(cmd, frameIdx);

            InsertRTImageBarrier(cmd, _renderColorImage, ImageLayout.General, ImageLayout.General, memRw, memRw, ColorSubresource);
            // Must match the start barrier layout — claiming ShaderReadOnly when depth is
            // DepthStencilReadOnlyOptimal is an illegal transition and hangs the queue.
            InsertRTImageBarrier(cmd, _renderDepthImage, depthLayout, depthLayout, memRw, memRw, DepthSubresource);
            InsertRTImageBarrier(cmd, _hybridHdrImage, ImageLayout.General, ImageLayout.General, memRw, memRw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderAlbedoImage, ImageLayout.General, ImageLayout.General, memRw, memRw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderVelocityImage, ImageLayout.General, ImageLayout.General, memRw, memRw, ColorSubresource);
        }
    }
}
