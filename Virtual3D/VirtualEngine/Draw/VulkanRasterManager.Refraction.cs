using System;
using System.Collections.Generic;
using System.IO;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.ECS;
using Virtual3D.Vulkan;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRasterManager
    {
        private readonly List<int> _refractionUserEntities = new(64);
        private Image _refractionGrabImage;
        private DeviceMemory _refractionGrabMemory;
        private ImageView _refractionGrabView;
        private ImageLayout _refractionGrabLayout = ImageLayout.Undefined;
        private Image _refractionDepthGrabImage;
        private DeviceMemory _refractionDepthGrabMemory;
        private ImageView _refractionDepthGrabView;
        private ImageLayout _refractionDepthGrabLayout = ImageLayout.Undefined;
        private int _refractionGrabWidth;
        private int _refractionGrabHeight;

        private void GatherRefractionUserEntities(
            ECSRegistry registry,
            IReadOnlyList<int>? visibleEntities)
        {
            _refractionUserEntities.Clear();
            if (visibleEntities == null)
                return;

            for (int i = 0; i < visibleEntities.Count; i++)
            {
                int entity = visibleEntities[i];
                if ((uint)entity >= (uint)registry.EntityCount
                    || !registry.EntityActive[entity]
                    || (registry.ComponentMask[entity] & ECSRegistry.MaskRenderable) == 0)
                    continue;

                ref var renderable = ref registry.Renderables[entity];
                if (IsRasterVisibleKind(renderable.RenderKind)
                    && IsRefractionUserMaterial(renderable))
                {
                    _refractionUserEntities.Add(entity);
                    if (renderable.Material is UserMaterial um)
                        QueueUserMaterialRefractionPipelineBuild(um);
                }
            }
        }

        private void EnsureRefractionGrabResources()
        {
            if (_graphicsCbRecording)
                return;
            if (_refractionUserEntities.Count == 0 && !_waterSurfacesActive)
                return;

            int w = Math.Max(1, _rt.RenderWidth);
            int h = Math.Max(1, _rt.RenderHeight);
            if (_refractionGrabView.Handle != 0
                && _refractionDepthGrabView.Handle != 0
                && w == _refractionGrabWidth
                && h == _refractionGrabHeight)
                return;

            WaitForOverlayGpuSafe();
            DestroyRefractionGrabResources();

            (_refractionGrabImage, _refractionGrabMemory, _) = _rt.CreatePublicInternalImage(
                (uint)w, (uint)h, Format.R16G16B16A16Sfloat,
                ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit);
            _refractionGrabView = _rt.CreatePublicView(_refractionGrabImage, Format.R16G16B16A16Sfloat);
            _refractionGrabLayout = ImageLayout.Undefined;

            (_refractionDepthGrabImage, _refractionDepthGrabMemory, _) = _rt.CreatePublicInternalImage(
                (uint)w, (uint)h, Format.R32Sfloat,
                ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit);
            _refractionDepthGrabView = _rt.CreatePublicView(_refractionDepthGrabImage, Format.R32Sfloat);
            _refractionDepthGrabLayout = ImageLayout.Undefined;

            _refractionGrabWidth = w;
            _refractionGrabHeight = h;
        }

        private void DestroyRefractionGrabResources()
        {
            if (_refractionGrabView.Handle != 0 || _refractionGrabImage.Handle != 0)
                _rt.DestroyPublicImage(_refractionGrabImage, _refractionGrabMemory, _refractionGrabView);
            _refractionGrabView = default;
            _refractionGrabImage = default;
            _refractionGrabMemory = default;
            _refractionGrabLayout = ImageLayout.Undefined;

            if (_refractionDepthGrabView.Handle != 0 || _refractionDepthGrabImage.Handle != 0)
                _rt.DestroyPublicImage(_refractionDepthGrabImage, _refractionDepthGrabMemory, _refractionDepthGrabView);
            _refractionDepthGrabView = default;
            _refractionDepthGrabImage = default;
            _refractionDepthGrabMemory = default;
            _refractionDepthGrabLayout = ImageLayout.Undefined;

            _refractionGrabWidth = 0;
            _refractionGrabHeight = 0;
        }

        private void QueueUserMaterialRefractionPipelineBuild(UserMaterial userMat)
        {
            string spvPath = ResolveUserMaterialSpvPath(userMat.VulkanRefractionSpvPath);
            if (string.IsNullOrEmpty(spvPath) || !spvPath.EndsWith(".spv", StringComparison.OrdinalIgnoreCase) || !File.Exists(spvPath))
                return;
            string pipelineKey = MakeForwardAlphaPipelineKey(spvPath, userMat.CullBackface, 1, opaque: true);
            if (_customForwardAlphaPipelines.ContainsKey(pipelineKey))
                return;

            try
            {
                GetOrCreateCustomForwardAlphaPipeline(spvPath, userMat, userMat.CullBackface, 1, opaqueColor: true);
                GameRenderer.InvalidateAllCaches();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[VulkanRasterManager] Failed to build refraction pipeline for {spvPath}: {ex.Message}");
            }
        }

        private void CopyHdrToRefractionGrab(CommandBuffer cmd)
        {
            if (_refractionGrabImage.Handle == 0 || _rt.RenderColorImage.Handle == 0)
                return;

            if (_refractionGrabLayout != ImageLayout.General)
            {
                _rt.TransitionPublicImageLayout(
                    cmd, _refractionGrabImage, Format.R16G16B16A16Sfloat,
                    _refractionGrabLayout, ImageLayout.General);
                _refractionGrabLayout = ImageLayout.General;
            }

            RainWeatherGpu.CopyColor(
                _rt, cmd, _rt.RenderColorImage, _refractionGrabImage,
                _rt.RenderWidth, _rt.RenderHeight);

            var restoreHdr = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = _rt.RenderColorImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                SrcAccessMask = AccessFlags.TransferReadBit,
                DstAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.ColorAttachmentReadBit | AccessFlags.ShaderWriteBit
            };
            VulkanSync.SubmitBarriers(_vk, cmd, 0, 0, null, 0, null, 1, &restoreHdr);

            if (_refractionDepthGrabImage.Handle == 0 || _rt.MainLinearDepthImage.Handle == 0)
                return;

            if (_refractionDepthGrabLayout != ImageLayout.General)
            {
                _rt.TransitionPublicImageLayout(
                    cmd, _refractionDepthGrabImage, Format.R32Sfloat,
                    _refractionDepthGrabLayout, ImageLayout.General);
                _refractionDepthGrabLayout = ImageLayout.General;
            }

            RainWeatherGpu.CopyColor(
                _rt, cmd, _rt.MainLinearDepthImage, _refractionDepthGrabImage,
                _rt.RenderWidth, _rt.RenderHeight);

            var restoreDepth = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = _rt.MainLinearDepthImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                SrcAccessMask = AccessFlags.TransferReadBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit
            };
            VulkanSync.SubmitBarriers(_vk, cmd, 0, 0, null, 0, null, 1, &restoreDepth);
        }

        private void RenderRefractionUserMaterials(
            CommandBuffer cmd,
            ECSRegistry registry,
            Matrix4 view,
            Matrix4 vulkanProj)
        {
            if (_refractionUserEntities.Count == 0)
                return;
            if (_refractionGrabView.Handle == 0 || _refractionDepthGrabView.Handle == 0)
                EnsureRefractionGrabResources();
            if (_refractionGrabView.Handle == 0 || _refractionDepthGrabView.Handle == 0)
                return;

            CopyHdrToRefractionGrab(cmd);

            TransitionTrackedLayout(
                cmd,
                _rt.MainDepthImage,
                Format.D32Sfloat,
                ref _mainDepthLayout,
                ImageLayout.DepthStencilAttachmentOptimal,
                ImageAspectFlags.DepthBit);

            var colorAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = _rt.RenderColorView,
                ImageLayout = ImageLayout.General,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };
            var depthAttachment = new RenderingAttachmentInfo
            {
                SType = StructureType.RenderingAttachmentInfo,
                ImageView = HalImageView(GBuffer.DepthView),
                ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
                LoadOp = AttachmentLoadOp.Load,
                StoreOp = AttachmentStoreOp.Store
            };
            var renderingInfo = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight)),
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &colorAttachment,
                PDepthAttachment = &depthAttachment
            };

            BeginHalRendering(cmd, &renderingInfo);
            var viewport = new Viewport(0, _rt.RenderHeight, _rt.RenderWidth, -_rt.RenderHeight, 0, 1);
            SetViewport(cmd, in viewport);
            var scissor = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)_rt.RenderWidth, (uint)_rt.RenderHeight));
            SetScissor(cmd, in scissor);
            SetGraphicsDepthCullState(cmd, true, false, CullModeFlags.None);

            Vector3 camPos = view.Inverted().ExtractTranslation();
            DescriptorSet* dsArr = stackalloc DescriptorSet[1];

            for (int i = 0; i < _refractionUserEntities.Count; i++)
            {
                int entity = _refractionUserEntities[i];
                ref var renderable = ref registry.Renderables[entity];
                if (renderable.Material is not UserMaterial userMat || renderable.Mesh == null)
                    continue;

                var spvPath = ResolveUserMaterialSpvPath(userMat.VulkanRefractionSpvPath);
                if (string.IsNullOrEmpty(spvPath) || !File.Exists(spvPath))
                    continue;

                string pipelineKey = MakeForwardAlphaPipelineKey(spvPath, userMat.CullBackface, 1, opaque: true);
                if (!_customForwardAlphaPipelines.TryGetValue(pipelineKey, out var matPipeline))
                {
                    try { matPipeline = GetOrCreateCustomForwardAlphaPipeline(spvPath, userMat, userMat.CullBackface, 1, opaqueColor: true); }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[VulkanRasterManager] Refraction pipeline failed for {spvPath}: {ex.Message}");
                        continue;
                    }
                }

                var matDS = matPipeline.DescriptorSets[_frameIndex];
                UpdateCustomDescriptorSetsForMaterial(_frameIndex, userMat, spvPath, matDS);

                Hal(cmd).BindPipeline(matPipeline.HalPipeline);
                if (matPipeline.DescriptorSetLayout.Handle != 0)
                {
                    dsArr[0] = matDS;
                    BindHalDescriptorSets(cmd, PipelineBindPoint.Graphics, matPipeline.HalPipeline, 0, 1, dsArr);
                }

                var push = new UserMatForwardAlphaPush
                {
                    Model = registry.Transforms[entity].WorldMatrix,
                    View = view,
                    Proj = vulkanProj,
                    CamPosPad = new Vector4(camPos, 0f)
                };
                Hal(cmd).PushConstants(
                    matPipeline.HalPipeline,
                    Virtual3D.Graphics.ShaderStage.Vertex | Virtual3D.Graphics.ShaderStage.Fragment,
                    0,
                    (uint)sizeof(UserMatForwardAlphaPush),
                    &push);

                var meshResource = _rt.GetOrImportMesh(renderable.Mesh);
                Hal(cmd).BindVertexBuffer(0, HalBuffer(meshResource.VertexBuffer, Virtual3D.Graphics.GPUBufferUsage.Vertex), 0);
                Hal(cmd).BindIndexBuffer(HalBuffer(meshResource.IndexBuffer, Virtual3D.Graphics.GPUBufferUsage.Index), 0, Virtual3D.Graphics.IndexType.UInt32);
                Hal(cmd).DrawIndexed(meshResource.IndexCount, 1, 0, 0, 0);
            }

            Hal(cmd).EndRendering();

            TransitionTrackedLayout(
                cmd,
                _rt.MainDepthImage,
                Format.D32Sfloat,
                ref _mainDepthLayout,
                ImageLayout.ShaderReadOnlyOptimal,
                ImageAspectFlags.DepthBit);
        }
    }
}
