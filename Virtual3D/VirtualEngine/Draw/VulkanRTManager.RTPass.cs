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
        /// Records the RT pass with C# VulkanSync image barriers and Rust GPU commands.
        /// When <paramref name="composeViaHybrid"/> is true, compose prep barriers were recorded but
        /// <see cref="ComposeHybrid"/> and post barriers must run in the caller (push-descriptor path).
        /// </summary>
        private bool RecordRTPassManaged(CommandBuffer cmd, VirtualRustIO.RtPassParamsRust* p, out bool composeViaHybrid)
        {
            composeViaHybrid = false;
            VulkanRasterManager.EnsureRustRasterVulkanReady();
            if (!VirtualRustIO.IsAvailable || !VulkanRasterManager.RustRasterDispatchReady)
                return false;
            var rw = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit;
            var caW = AccessFlags.ColorAttachmentWriteBit;
            var dsW = AccessFlags.DepthStencilAttachmentWriteBit;
            var shW = AccessFlags.ShaderWriteBit;
            var shR = AccessFlags.ShaderReadBit;
            var xr = AccessFlags.TransferReadBit;
            var xw = AccessFlags.TransferWriteBit;
            var memRw = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit;
            var caR = AccessFlags.ColorAttachmentReadBit;

            // ── 1. Sync raster G-buffer outputs for RT/compute ───────────────────
            InsertRTImageBarrier(cmd, _renderColorImage, ImageLayout.General, ImageLayout.General, caW, rw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderNormalImage, ImageLayout.General, ImageLayout.General, caW, rw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderAlbedoImage, ImageLayout.General, ImageLayout.General, caW, rw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderVelocityImage, ImageLayout.General, ImageLayout.General, caW, rw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderDepthImage, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.ShaderReadOnlyOptimal, dsW, shR, DepthSubresource);
            InsertRTImageBarrier(cmd, _rayResultImage, ImageLayout.General, ImageLayout.General, 0, shW, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderLinearDepthImage, ImageLayout.General, ImageLayout.General, caW, shR, ColorSubresource);

            if (p->HasRtGeometry != 0
                && p->RtPipeline != 0
                && p->RtPipelineLayout != 0
                && p->RaygenRegion.DeviceAddress != 0)
            {
                if (VirtualRustIO.Raster_RecordRTTrace(p) == 0)
                    return false;

                // ── 3. Temporal accumulate ───────────────────────────────────────
                InsertRTImageBarrier(cmd, _rayResultImage, ImageLayout.General, ImageLayout.General, shW, rw, ColorSubresource);
                InsertRTImageBarrier(cmd, _renderNormalImage, ImageLayout.General, ImageLayout.General, shW, shR, ColorSubresource);
                InsertRTImageBarrier(cmd, _renderAlbedoImage, ImageLayout.General, ImageLayout.General, shW, shR, ColorSubresource);
                InsertRTImageBarrier(cmd, _historyImage, ImageLayout.General, ImageLayout.General, 0, shR, ColorSubresource);
                InsertRTImageBarrier(cmd, _historyNormalImage, ImageLayout.General, ImageLayout.General, 0, shR, ColorSubresource);

                if (VirtualRustIO.Raster_RecordRTTemporal(p) == 0)
                    return false;

                // ── 4. Copy result to history ────────────────────────────────────
                InsertRTImageBarrier(cmd, _historyImage, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, 0, xw, ColorSubresource);
                InsertRTImageBarrier(cmd, _historyNormalImage, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, 0, xw, ColorSubresource);
                InsertRTImageBarrier(cmd, _historyVarianceImage, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, 0, xw, ColorSubresource);
                InsertRTImageBarrier(cmd, _rayResultImage, ImageLayout.General, ImageLayout.TransferSrcOptimal, shW, xr, ColorSubresource);
                InsertRTImageBarrier(cmd, _renderNormalImage, ImageLayout.General, ImageLayout.TransferSrcOptimal, shW, xr, ColorSubresource);
                InsertRTImageBarrier(cmd, _renderVarianceImage, ImageLayout.General, ImageLayout.TransferSrcOptimal, shW, xr, ColorSubresource);

                if (VirtualRustIO.Raster_RecordRTCopyHistory(p) == 0)
                    return false;

                InsertRTImageBarrier(cmd, _historyImage, ImageLayout.TransferDstOptimal, ImageLayout.General, xw, shR, ColorSubresource);
                InsertRTImageBarrier(cmd, _historyNormalImage, ImageLayout.TransferDstOptimal, ImageLayout.General, xw, shR, ColorSubresource);
                InsertRTImageBarrier(cmd, _historyVarianceImage, ImageLayout.TransferDstOptimal, ImageLayout.General, xw, shR, ColorSubresource);
                InsertRTImageBarrier(cmd, _rayResultImage, ImageLayout.TransferSrcOptimal, ImageLayout.General, xr, rw | caR, ColorSubresource);
                InsertRTImageBarrier(cmd, _renderNormalImage, ImageLayout.TransferSrcOptimal, ImageLayout.General, xr, rw | caR, ColorSubresource);
                InsertRTImageBarrier(cmd, _renderVarianceImage, ImageLayout.TransferSrcOptimal, ImageLayout.General, xr, shW, ColorSubresource);

                // ── 5. Denoise (4 A-Trous passes) ────────────────────────────────
                if (p->DenoisePipeline != 0 && p->DenoisePipelineLayout != 0)
                {
                    foreach (int step in new[] { 1, 2, 4, 8 })
                    {
                        InsertRTImageBarrier(cmd, _rayResultImage, ImageLayout.General, ImageLayout.General, shW, shR, ColorSubresource);
                        InsertRTImageBarrier(cmd, _historyVarianceImage, ImageLayout.General, ImageLayout.General, shW, shR, ColorSubresource);
                        InsertRTImageBarrier(cmd, _denoiseImage, ImageLayout.Undefined, ImageLayout.General, 0, shW, ColorSubresource);

                        if (VirtualRustIO.Raster_RecordRTDenoiseDispatch(p, step) == 0)
                            return false;

                        InsertRTImageBarrier(cmd, _denoiseImage, ImageLayout.General, ImageLayout.TransferSrcOptimal, shW, xr, ColorSubresource);
                        InsertRTImageBarrier(cmd, _rayResultImage, ImageLayout.General, ImageLayout.TransferDstOptimal, shW, xw, ColorSubresource);

                        if (VirtualRustIO.Raster_RecordRTDenoiseCopyBack(p) == 0)
                            return false;

                        InsertRTImageBarrier(cmd, _denoiseImage, ImageLayout.TransferSrcOptimal, ImageLayout.General, xr, rw, ColorSubresource);
                        InsertRTImageBarrier(cmd, _rayResultImage, ImageLayout.TransferDstOptimal, ImageLayout.General, xw, rw, ColorSubresource);
                    }
                }
            }

            // ── 6. Compose hybrid ────────────────────────────────────────────────
            InsertRTImageBarrier(cmd, _renderColorImage, ImageLayout.General, ImageLayout.General, caW | shW, shR, ColorSubresource);
            InsertRTImageBarrier(cmd, _rayResultImage, ImageLayout.General, ImageLayout.General, shW | xw, shR, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderLinearDepthImage, ImageLayout.General, ImageLayout.General, caW | shW, shR, ColorSubresource);
            InsertRTImageBarrier(cmd, _hybridHdrImage, ImageLayout.Undefined, ImageLayout.General, 0, shW, ColorSubresource);

            if (p->ComposePipeline != 0 && p->ComposePipelineLayout != 0)
            {
                if (VirtualRustIO.Raster_RecordRTCompose(p) == 0)
                    return false;
            }
            else
            {
                composeViaHybrid = true;
                return true;
            }

            // ── 7. Restore image states for the next pass ────────────────────────
            InsertRTImageBarrier(cmd, _renderColorImage, ImageLayout.General, ImageLayout.General, memRw, memRw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderDepthImage, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.ShaderReadOnlyOptimal, memRw, memRw, DepthSubresource);
            InsertRTImageBarrier(cmd, _hybridHdrImage, ImageLayout.General, ImageLayout.General, memRw, memRw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderAlbedoImage, ImageLayout.General, ImageLayout.General, memRw, memRw, ColorSubresource);
            InsertRTImageBarrier(cmd, _renderVelocityImage, ImageLayout.General, ImageLayout.General, memRw, memRw, ColorSubresource);

            return true;
        }
    }
}
