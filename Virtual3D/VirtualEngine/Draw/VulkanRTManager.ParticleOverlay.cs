using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Draw
{
    public unsafe partial class VulkanRTManager
    {
        private Image _particleOverlayImage;
        private DeviceMemory _particleOverlayMemory;
        private ImageView _particleOverlayView;

        private Image _particleOverlayLinearDepthImage;
        private DeviceMemory _particleOverlayLinearDepthMemory;
        private ImageView _particleOverlayLinearDepthView;

        private const float ParticleOverlayDepthClear = 9999f;

        private Pipeline _particleOverlayPipeline;
        private PipelineLayout _particleOverlayPipelineLayout;
        private DescriptorSetLayout _particleOverlayDescriptorLayout;
        private DescriptorSet[] _particleOverlayDescriptorSets = new DescriptorSet[2];

        public ImageView ParticleOverlayView => _particleOverlayView;
        public ImageView ParticleOverlayLinearDepthView => _particleOverlayLinearDepthView;

        private void CreateParticleOverlayImage()
        {
            if (_particleOverlayView.Handle != 0)
            {
                _ctx.Vk.DestroyImageView(_ctx.Device, _particleOverlayView, null);
                _particleOverlayView = default;
            }
            if (_particleOverlayLinearDepthView.Handle != 0)
            {
                _ctx.Vk.DestroyImageView(_ctx.Device, _particleOverlayLinearDepthView, null);
                _particleOverlayLinearDepthView = default;
            }
            if (_particleOverlayImage.Handle != 0)
            {
                _ctx.Vk.DestroyImage(_ctx.Device, _particleOverlayImage, null);
                _particleOverlayImage = default;
            }
            if (_particleOverlayLinearDepthImage.Handle != 0)
            {
                _ctx.Vk.DestroyImage(_ctx.Device, _particleOverlayLinearDepthImage, null);
                _particleOverlayLinearDepthImage = default;
            }
            if (_particleOverlayMemory.Handle != 0)
            {
                _ctx.Vk.FreeMemory(_ctx.Device, _particleOverlayMemory, null);
                _particleOverlayMemory = default;
            }
            if (_particleOverlayLinearDepthMemory.Handle != 0)
            {
                _ctx.Vk.FreeMemory(_ctx.Device, _particleOverlayLinearDepthMemory, null);
                _particleOverlayLinearDepthMemory = default;
            }

            (_particleOverlayImage, _particleOverlayMemory, _) = CreateInternalImage(
                (uint)_renderWidth,
                (uint)_renderHeight,
                Format.R16G16B16A16Sfloat,
                ImageUsageFlags.StorageBit
                    | ImageUsageFlags.SampledBit
                    | ImageUsageFlags.ColorAttachmentBit
                    | ImageUsageFlags.TransferSrcBit
                    | ImageUsageFlags.TransferDstBit);
            _particleOverlayView = CreateView(_particleOverlayImage, Format.R16G16B16A16Sfloat);

            (_particleOverlayLinearDepthImage, _particleOverlayLinearDepthMemory, _) = CreateInternalImage(
                (uint)_renderWidth,
                (uint)_renderHeight,
                Format.R32Sfloat,
                ImageUsageFlags.StorageBit
                    | ImageUsageFlags.SampledBit
                    | ImageUsageFlags.ColorAttachmentBit
                    | ImageUsageFlags.TransferSrcBit
                    | ImageUsageFlags.TransferDstBit);
            _particleOverlayLinearDepthView = CreateView(_particleOverlayLinearDepthImage, Format.R32Sfloat);

            ExecuteOneTimeCommands(cmd =>
            {
                TransitionImageLayout(cmd, _particleOverlayImage, Format.R16G16B16A16Sfloat, ImageLayout.Undefined, ImageLayout.General);
                TransitionImageLayout(cmd, _particleOverlayLinearDepthImage, Format.R32Sfloat, ImageLayout.Undefined, ImageLayout.General);
            });
        }

        private void InitParticleOverlayPipeline()
        {
            if (_particleOverlayPipeline.Handle != 0)
                return;

            var code = VulkanShaderCompiler.LoadShaderBytes("particle_hybrid_overlay.comp.spv");
            var module = CreateShaderModule(code);
            var stageInfo = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.ComputeBit,
                Module = module,
                PName = (byte*)SilkMarshal.StringToPtr("main")
            };

            var bindings = new DescriptorSetLayoutBinding[]
            {
                new DescriptorSetLayoutBinding
                {
                    Binding = 0,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                },
                new DescriptorSetLayoutBinding
                {
                    Binding = 1,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                },
                new DescriptorSetLayoutBinding
                {
                    Binding = 2,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                },
                new DescriptorSetLayoutBinding
                {
                    Binding = 3,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                },
                new DescriptorSetLayoutBinding
                {
                    Binding = 4,
                    DescriptorType = DescriptorType.StorageImage,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.ComputeBit
                }
            };

            fixed (DescriptorSetLayoutBinding* pBindings = bindings)
            {
                var layoutInfo = new DescriptorSetLayoutCreateInfo
                {
                    SType = StructureType.DescriptorSetLayoutCreateInfo,
                    BindingCount = (uint)bindings.Length,
                    PBindings = pBindings
                };
                _ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &layoutInfo, null, out _particleOverlayDescriptorLayout);
            }

            var dsLayout = _particleOverlayDescriptorLayout;
            var pipelineLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &dsLayout
            };
            _ctx.Vk.CreatePipelineLayout(_ctx.Device, &pipelineLayoutInfo, null, out _particleOverlayPipelineLayout);

            var pipelineInfo = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Stage = stageInfo,
                Layout = _particleOverlayPipelineLayout
            };
            _ctx.Vk.CreateComputePipelines(_ctx.Device, default, 1, &pipelineInfo, null, out _particleOverlayPipeline);
            _ctx.Vk.DestroyShaderModule(_ctx.Device, module, null);
            SilkMarshal.Free((nint)stageInfo.PName);

            for (int i = 0; i < 2; i++)
            {
                var dsLayoutAlloc = _particleOverlayDescriptorLayout;
                var allocInfo = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 1,
                    PSetLayouts = &dsLayoutAlloc
                };
                _ctx.Vk.AllocateDescriptorSets(_ctx.Device, &allocInfo, out _particleOverlayDescriptorSets[i]);
            }
        }

        public void UpdateParticleOverlayDescriptors(int fIdx)
        {
            if (_particleOverlayView.Handle == 0
                || _particleOverlayLinearDepthView.Handle == 0
                || _hybridHdrView.Handle == 0
                || _renderLinearDepthView.Handle == 0
                || _rayResultView.Handle == 0)
                return;

            var ds = _particleOverlayDescriptorSets[fIdx];
            if (ds.Handle == 0)
                return;

            var imageInfos = stackalloc DescriptorImageInfo[5];
            imageInfos[0] = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = _particleOverlayView,
                ImageLayout = ImageLayout.General
            };
            imageInfos[1] = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = _particleOverlayLinearDepthView,
                ImageLayout = ImageLayout.General
            };
            imageInfos[2] = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = _renderLinearDepthView,
                ImageLayout = ImageLayout.General
            };
            imageInfos[3] = new DescriptorImageInfo
            {
                Sampler = _sampler,
                ImageView = _rayResultView,
                ImageLayout = ImageLayout.General
            };
            imageInfos[4] = new DescriptorImageInfo
            {
                ImageView = _hybridHdrView,
                ImageLayout = ImageLayout.General
            };

            var writes = stackalloc WriteDescriptorSet[5];
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = ds,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &imageInfos[0]
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = ds,
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &imageInfos[1]
            };
            writes[2] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = ds,
                DstBinding = 2,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &imageInfos[2]
            };
            writes[3] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = ds,
                DstBinding = 3,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &imageInfos[3]
            };
            writes[4] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = ds,
                DstBinding = 4,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageImage,
                PImageInfo = &imageInfos[4]
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 5, writes, 0, null);
        }

        public void CompositeParticleOverlay(CommandBuffer cmd, int frameIdx)
        {
            if (_particleOverlayView.Handle == 0
                || _particleOverlayLinearDepthView.Handle == 0
                || _hybridHdrView.Handle == 0)
                return;

            InitParticleOverlayPipeline();
            UpdateParticleOverlayDescriptors(frameIdx);

            var barriers = stackalloc ImageMemoryBarrier[3];
            barriers[0] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = _particleOverlayImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            barriers[1] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = _particleOverlayLinearDepthImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            barriers[2] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
                OldLayout = ImageLayout.General,
                NewLayout = ImageLayout.General,
                Image = _hybridHdrImage,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };
            VulkanSync.SubmitBarriers(_ctx.Vk, cmd, 0, 0, null, 0, null, 3, barriers);

            RainWeatherGpu.Current?.CaptureReflectColor(cmd, _hybridHdrImage, this);

            _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _particleOverlayPipeline);
            var ds = _particleOverlayDescriptorSets[frameIdx];
            _ctx.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _particleOverlayPipelineLayout, 0, 1, &ds, 0, null);
            _ctx.Vk.CmdDispatch(cmd, ((uint)_renderWidth + 15) / 16, ((uint)_renderHeight + 15) / 16, 1);
        }
    }
}
