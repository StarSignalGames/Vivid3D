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

        private float _traceScaleLastFrame = 1f;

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

        private void BlitScaledRtOutputsToFull(CommandBuffer cmd)
        {
            uint sw = (uint)_rtScaleW;
            uint sh = (uint)_rtScaleH;
            uint fw = (uint)_renderWidth;
            uint fh = (uint)_renderHeight;
            if (sw == 0 || sh == 0 || _rtScaleLitImage.Handle == 0)
                return;

            void BlitOne(Image src, Image dst)
            {
                InsertRTImageBarrier(cmd, src, ImageLayout.General, ImageLayout.TransferSrcOptimal,
                    AccessFlags.ShaderWriteBit, AccessFlags.TransferReadBit, ColorSubresource);
                InsertRTImageBarrier(cmd, dst, ImageLayout.General, ImageLayout.TransferDstOptimal,
                    AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, AccessFlags.TransferWriteBit, ColorSubresource);

                var blit = new ImageBlit
                {
                    SrcOffsets = new ImageBlit.SrcOffsetsBuffer
                    {
                        Element0 = new Offset3D(0, 0, 0),
                        Element1 = new Offset3D((int)sw, (int)sh, 1)
                    },
                    SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                    DstOffsets = new ImageBlit.DstOffsetsBuffer
                    {
                        Element0 = new Offset3D(0, 0, 0),
                        Element1 = new Offset3D((int)fw, (int)fh, 1)
                    },
                    DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1)
                };
                // Nearest: preserve hitT in alpha for hybrid_compose (linear blur broke depth gate → raster-only look).
                _ctx.Vk.CmdBlitImage(cmd, src, ImageLayout.TransferSrcOptimal, dst, ImageLayout.TransferDstOptimal, 1, &blit, Filter.Nearest);

                InsertRTImageBarrier(cmd, src, ImageLayout.TransferSrcOptimal, ImageLayout.General,
                    AccessFlags.TransferReadBit, AccessFlags.ShaderWriteBit, ColorSubresource);
                InsertRTImageBarrier(cmd, dst, ImageLayout.TransferDstOptimal, ImageLayout.General,
                    AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, ColorSubresource);
            }

            BlitOne(_rtScaleLitImage, _rayResultImage);
            BlitOne(_rtScaleNormalImage, _renderNormalImage);
            BlitOne(_rtScaleAlbedoImage, _renderAlbedoImage);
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

            // Scale images are created in Resize / EnsureResources only — never Destroy/Create
            // or ExecuteOneTimeCommands here (mid-record nested submit → play DeviceLost).
            float traceScale = RtSettings.TraceResolutionScale;
            bool scaledTrace = RtSettings.UseScaledTracing
                && _rtScaleLitView.Handle != 0
                && _rtScaleNormalView.Handle != 0
                && _rtScaleAlbedoView.Handle != 0
                && _rtScaleLitImage.Handle != 0
                && _rtScaleW > 0 && _rtScaleH > 0
                && _rtHalfTraceDescriptorSets[frameIdx].Handle != 0;
            if (Math.Abs(traceScale - _traceScaleLastFrame) > 0.0005f)
            {
                _rtHistoryValid = false;
                RequestRtQualitySettle();
                _traceScaleLastFrame = traceScale;
            }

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
            if (scaledTrace)
            {
                InsertRTImageBarrier(cmd, _rtScaleLitImage, ImageLayout.General, ImageLayout.General, 0, shW, ColorSubresource);
                InsertRTImageBarrier(cmd, _rtScaleNormalImage, ImageLayout.General, ImageLayout.General, 0, shW, ColorSubresource);
                InsertRTImageBarrier(cmd, _rtScaleAlbedoImage, ImageLayout.General, ImageLayout.General, 0, shW, ColorSubresource);
            }

            var finalInvView = Matrix4.Invert(view);
            var camForward = -finalInvView.Column2.Xyz;
            var zRemap = Matrix4.CreateScale(1, 1, 0.5f) * Matrix4.CreateTranslation(0, 0, 0.5f);
            var vProj = proj * zRemap;
            var finalInvProj = Matrix4.Invert(vProj);

            var rasterForWater = VulkanRasterManager.FindForRt(this);
            bool wantsRtWater = RtSettings.UseRtWater && rasterForWater != null && rasterForWater.WantsRtWater;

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
                    uint traceW = scaledTrace ? (uint)_rtScaleW : (uint)_renderWidth;
                    uint traceH = scaledTrace ? (uint)_rtScaleH : (uint)_renderHeight;

                    _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.RayTracingKhr, rtPipeline);
                    // Scaled TraceRays uses a dedicated descriptor set (never mutated mid-record).
                    BindRtTraceDescriptorSets(cmd, frameIdx, scaledTrace);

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
                        RtHangDiag.Note($"TraceRays RECORD extent={traceW}x{traceH} scale={traceScale:0.###} lights={lightCount}");
                        _ctx.RTPipeline.CmdTraceRays(
                            cmd, pRaygen, pMiss, pHit, pCallable,
                            traceW, traceH, 1);
                    }

                    if (scaledTrace)
                        BlitScaledRtOutputsToFull(cmd);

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

            if (HasRtPresentFailure && _hybridHdrImage.Handle != 0)
            {
                // Full-RT not producing: solid status HDR — do not ComposeHybrid from raster.
                var err = RtFailureIsBuilding
                    ? new ClearColorValue(0.35f, 0.22f, 0.04f, 1f)
                    : new ClearColorValue(0.45f, 0.04f, 0.04f, 1f);
                var range = ColorSubresource;
                InsertRTImageBarrier(cmd, _hybridHdrImage, ImageLayout.General, ImageLayout.TransferDstOptimal, shW | shR, AccessFlags.TransferWriteBit, ColorSubresource);
                _ctx.Vk.CmdClearColorImage(cmd, _hybridHdrImage, ImageLayout.TransferDstOptimal, &err, 1, &range);
                InsertRTImageBarrier(cmd, _hybridHdrImage, ImageLayout.TransferDstOptimal, ImageLayout.General, AccessFlags.TransferWriteBit, shR | shW, ColorSubresource);
                LastOutputIsHybrid = true;
            }
            // Water RT needs HybridHdr even when there are no Full-RT primaries (RasterizerRT-only).
            else if (hasRtGeometry || wantsRtWater)
            {
                if (wantsRtWater && !hasRtGeometry && _hybridHdrImage.Handle != 0)
                    LastOutputIsHybrid = true;
                ComposeHybrid(cmd, proj, near, far, frameIdx);
            }

            bool waterTraced = false;
            if (wantsRtWater && !HasRtPresentFailure)
                waterTraced = RecordWaterRtPass(cmd, view, proj, camPos, frameIdx, lightCount);

            // Water without RT maps must not keep HybridHdr present + bloom (boot DeviceLost).
            // Keep HybridHdr when Full-RT failed — that buffer holds the error color.
            if (LastOutputIsHybrid && !hasRtGeometry && !waterTraced && !HasRtPresentFailure)
                LastOutputIsHybrid = false;

            RenderHybridParticleOverlay(cmd, view, proj);

            // Bloom was deferred from raster so skybox / ComposeHybrid / RT water cannot wipe it.
            // Composite onto HybridHdr (LastOutputIsHybrid) after those passes.
            // Skip while suspended / mid-reload — recording BeginRendering on a dying HybridHdr DeviceLost.
            if (LastOutputIsHybrid && !_rtTraceSuspended && !HasRtPresentFailure)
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
