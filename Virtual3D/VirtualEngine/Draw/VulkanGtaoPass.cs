using System;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;
using Silk.NET.Vulkan;
using Virtual3D.Graphics.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Draw
{
    public partial class VulkanRasterManager
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct GtaoPushConstants
        {
            public Matrix4 InvProjection;
            public Vector2 FullResolution;
            public float Radius;
            public float Intensity;
            public int Quality;
        }

        private Pipeline _gtaoPipeline;
        private PipelineLayout _gtaoPipelineLayout;
        private DescriptorSetLayout _gtaoDescriptorSetLayout;
        private DescriptorSet _gtaoDescriptorSet;
        private VirtualRenderNative.DescImage[] _vrDescImages = new VirtualRenderNative.DescImage[32];
        private VirtualRenderNative.DescBuffer[] _vrDescBuffers = new VirtualRenderNative.DescBuffer[16];
        private VirtualRenderNative.DescWrite[] _vrDescWrites = new VirtualRenderNative.DescWrite[8];
        private bool _descNativeThisSample;
        private bool _descCsharpThisSample;

        /// <summary>
        /// Routes legacy Vulkan descriptor handles through the HAL descriptor writer while the
        /// deferred pass resources are progressively promoted to HAL-owned TextureViews.
        /// </summary>
        private unsafe void UpdateDeferredDescriptorSet(DescriptorSet set, ReadOnlySpan<WriteDescriptorSet> writes)
        {
            if (writes.Length > 0 && TryWriteDescriptorsNative(writes))
            {
                _descNativeThisSample = true;
                return;
            }

            _descCsharpThisSample = true;
            int writeCount = 0;
            for (int i = 0; i < writes.Length; i++)
                writeCount += (int)writes[i].DescriptorCount;

            var halWrites = new Virtual3D.Graphics.DescriptorWrite[writeCount];
            int halWriteIndex = 0;
            for (int i = 0; i < writes.Length; i++)
            {
                var native = writes[i];
                for (uint element = 0; element < native.DescriptorCount; element++)
                {
                    DescriptorImageInfo* image = native.PImageInfo == null ? null : native.PImageInfo + (int)element;
                    DescriptorBufferInfo* buffer = native.PBufferInfo == null ? null : native.PBufferInfo + (int)element;
                    halWrites[halWriteIndex++] = new Virtual3D.Graphics.DescriptorWrite
                    {
                        Binding = native.DstBinding,
                        ArrayElement = native.DstArrayElement + element,
                        Type = native.DescriptorType switch
                        {
                            DescriptorType.StorageImage => Virtual3D.Graphics.DescriptorType.StorageImage,
                            DescriptorType.CombinedImageSampler => Virtual3D.Graphics.DescriptorType.CombinedImageSampler,
                            DescriptorType.StorageBuffer => Virtual3D.Graphics.DescriptorType.StorageBuffer,
                            _ => Virtual3D.Graphics.DescriptorType.UniformBuffer
                        },
                        BufferHandle = buffer == null ? 0 : (nint)(long)buffer->Buffer.Handle,
                        BufferOffset = buffer == null ? 0 : buffer->Offset,
                        BufferRange = buffer == null ? 0 : buffer->Range,
                        ImageViewHandle = image == null ? 0 : (nint)(long)image->ImageView.Handle,
                        SamplerHandle = image == null ? 0 : (nint)(long)image->Sampler.Handle,
                        ImageState = image == null
                            ? Virtual3D.Graphics.ResourceState.Undefined
                            : FromVkImageLayout(image->ImageLayout)
                    };
                }
            }

            Graphics!.UpdateDescriptorSet(DescriptorSetVK.WrapExisting(set), halWrites);
        }

        private unsafe bool TryWriteDescriptorsNative(ReadOnlySpan<WriteDescriptorSet> writes)
        {
            if (!VirtualRenderNative.IsResident)
                return false;

            int imageCount = 0;
            int bufferCount = 0;
            for (int i = 0; i < writes.Length; i++)
            {
                var native = writes[i];
                if (native.DstSet.Handle == 0 || native.DescriptorCount == 0)
                    return false;
                bool image = native.DescriptorType == DescriptorType.CombinedImageSampler
                    || native.DescriptorType == DescriptorType.StorageImage
                    || native.DescriptorType == DescriptorType.SampledImage
                    || native.DescriptorType == DescriptorType.Sampler;
                bool buffer = native.DescriptorType == DescriptorType.StorageBuffer
                    || native.DescriptorType == DescriptorType.UniformBuffer;
                if (image == buffer)
                    return false;
                if (image)
                {
                    if (native.PImageInfo == null)
                        return false;
                    imageCount += (int)native.DescriptorCount;
                }
                else
                {
                    if (native.PBufferInfo == null)
                        return false;
                    bufferCount += (int)native.DescriptorCount;
                }
            }

            if (_vrDescImages.Length < imageCount)
                _vrDescImages = new VirtualRenderNative.DescImage[Math.Max(imageCount, _vrDescImages.Length * 2)];
            if (_vrDescBuffers.Length < bufferCount)
                _vrDescBuffers = new VirtualRenderNative.DescBuffer[Math.Max(bufferCount, _vrDescBuffers.Length * 2)];
            if (_vrDescWrites.Length < writes.Length)
                _vrDescWrites = new VirtualRenderNative.DescWrite[Math.Max(writes.Length, _vrDescWrites.Length * 2)];

            int imageIndex = 0;
            int bufferIndex = 0;
            for (int i = 0; i < writes.Length; i++)
            {
                var native = writes[i];
                bool image = native.DescriptorType == DescriptorType.CombinedImageSampler
                    || native.DescriptorType == DescriptorType.StorageImage
                    || native.DescriptorType == DescriptorType.SampledImage
                    || native.DescriptorType == DescriptorType.Sampler;
                var write = new VirtualRenderNative.DescWrite
                {
                    Set = native.DstSet.Handle,
                    Binding = native.DstBinding,
                    ArrayElement = native.DstArrayElement,
                    Type = (uint)native.DescriptorType,
                    Count = native.DescriptorCount,
                    ResourceIndex = (uint)(image ? imageIndex : bufferIndex)
                };
                if (image)
                {
                    for (uint e = 0; e < native.DescriptorCount; e++)
                    {
                        DescriptorImageInfo info = native.PImageInfo[e];
                        _vrDescImages[imageIndex++] = new VirtualRenderNative.DescImage
                        {
                            View = info.ImageView.Handle,
                            Sampler = info.Sampler.Handle,
                            Layout = (uint)info.ImageLayout
                        };
                    }
                }
                else
                {
                    for (uint e = 0; e < native.DescriptorCount; e++)
                    {
                        DescriptorBufferInfo info = native.PBufferInfo[e];
                        _vrDescBuffers[bufferIndex++] = new VirtualRenderNative.DescBuffer
                        {
                            Buffer = info.Buffer.Handle,
                            Offset = info.Offset,
                            Range = info.Range
                        };
                    }
                }
                _vrDescWrites[i] = write;
            }

            fixed (VirtualRenderNative.DescWrite* pWrites = _vrDescWrites)
            fixed (VirtualRenderNative.DescImage* pImages = _vrDescImages)
            fixed (VirtualRenderNative.DescBuffer* pBuffers = _vrDescBuffers)
            {
                var batch = new VirtualRenderNative.DescBatch
                {
                    WriteCount = (uint)writes.Length,
                    ImageCount = (uint)imageCount,
                    BufferCount = (uint)bufferCount,
                    Writes = pWrites,
                    Images = imageCount > 0 ? pImages : null,
                    Buffers = bufferCount > 0 ? pBuffers : null
                };
                return VirtualRenderNative.WriteDescriptors(ref batch);
            }
        }

        private static Virtual3D.Graphics.ResourceState FromVkImageLayout(ImageLayout layout) => layout switch
        {
            ImageLayout.General => Virtual3D.Graphics.ResourceState.General,
            ImageLayout.ShaderReadOnlyOptimal => Virtual3D.Graphics.ResourceState.ShaderRead,
            ImageLayout.ColorAttachmentOptimal => Virtual3D.Graphics.ResourceState.ColorAttachment,
            ImageLayout.DepthStencilAttachmentOptimal => Virtual3D.Graphics.ResourceState.DepthAttachment,
            ImageLayout.DepthAttachmentOptimal => Virtual3D.Graphics.ResourceState.DepthAttachment,
            ImageLayout.DepthStencilReadOnlyOptimal => Virtual3D.Graphics.ResourceState.DepthRead,
            ImageLayout.DepthReadOnlyOptimal => Virtual3D.Graphics.ResourceState.DepthRead,
            ImageLayout.TransferSrcOptimal => Virtual3D.Graphics.ResourceState.TransferSrc,
            ImageLayout.TransferDstOptimal => Virtual3D.Graphics.ResourceState.TransferDst,
            ImageLayout.PresentSrcKhr => Virtual3D.Graphics.ResourceState.Present,
            _ => Virtual3D.Graphics.ResourceState.Undefined
        };

        private unsafe void InitGtaoPipeline()
        {
            var bindings = stackalloc DescriptorSetLayoutBinding[3];
            bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            var setInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 3, PBindings = bindings };
            _vk.CreateDescriptorSetLayout(_device, &setInfo, null, out _gtaoDescriptorSetLayout);

            var pushRange = new PushConstantRange { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = (uint)sizeof(GtaoPushConstants) };
            var layout = _gtaoDescriptorSetLayout;
            var layoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &layout,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushRange
            };
            _vk.CreatePipelineLayout(_device, &layoutInfo, null, out _gtaoPipelineLayout);
            var gtaoHal = CreateComputePipeline(
                VulkanShaderCompiler.LoadShaderBytes("gtao.comp.spv"),
                new[] { _gtaoDescriptorSetLayout },
                new[] { new Virtual3D.Graphics.PushConstantRangeDesc { Stages = Virtual3D.Graphics.ShaderStage.Compute, Offset = 0, Size = (uint)sizeof(GtaoPushConstants) } });
            _gtaoPipeline = ((PipelineStateVK)gtaoHal).VkPipeline;

            var allocInfo = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _descriptorPool,
                DescriptorSetCount = 1,
                PSetLayouts = &layout
            };
            _vk.AllocateDescriptorSets(_device, &allocInfo, out _gtaoDescriptorSet);
        }

        private unsafe void RenderGtao(CommandBuffer cmd, Matrix4 invProjection)
        {
            if (!GameRenderer.EnableGtao)
            {
                // Deferred always multiplies ambient by GTAO. Skipping the pass without a
                // neutral clear leaves 0 after resize/recreate and kills hemi/IBL fill.
                ClearGtaoNeutral(cmd);
                return;
            }
            if (_gtaoPipeline.Handle == 0)
                return;

            Graphics!.UpdateDescriptorSet(DescriptorSetVK.WrapExisting(_gtaoDescriptorSet),
            [
                new Virtual3D.Graphics.DescriptorWrite
                {
                    Binding = 0,
                    Type = Virtual3D.Graphics.DescriptorType.CombinedImageSampler,
                    ImageView = GBuffer.DepthView,
                    Sampler = _renderContext.LinearSampler,
                    ImageState = Virtual3D.Graphics.ResourceState.ShaderRead
                },
                new Virtual3D.Graphics.DescriptorWrite
                {
                    Binding = 1,
                    Type = Virtual3D.Graphics.DescriptorType.CombinedImageSampler,
                    ImageView = GBuffer.NormalView,
                    Sampler = _renderContext.LinearSampler,
                    ImageState = Virtual3D.Graphics.ResourceState.General
                },
                new Virtual3D.Graphics.DescriptorWrite
                {
                    Binding = 2,
                    Type = Virtual3D.Graphics.DescriptorType.StorageImage,
                    ImageView = GBuffer.GtaoView,
                    ImageState = Virtual3D.Graphics.ResourceState.General
                }
            ]);

            Hal(cmd).BindPipelineRaw(PipelineBindPoint.Compute, _gtaoPipeline);
            fixed (DescriptorSet* pSet = &_gtaoDescriptorSet)
                Hal(cmd).BindDescriptorSetsRaw(PipelineBindPoint.Compute, _gtaoPipelineLayout, 0, 1, pSet);
            var constants = new GtaoPushConstants
            {
                InvProjection = invProjection,
                FullResolution = new Vector2(_rt.RenderWidth, _rt.RenderHeight),
                Radius = GameRenderer.GtaoRadius,
                Intensity = GameRenderer.EnableGtao ? GameRenderer.GtaoIntensity : 0.0f,
                Quality = GameRenderer.GtaoQuality
            };
            Hal(cmd).PushConstantsRaw(_gtaoPipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(GtaoPushConstants), &constants);
            Hal(cmd).DispatchRaw((uint)((_rt.RenderWidth / 2 + 7) / 8), (uint)((_rt.RenderHeight / 2 + 7) / 8), 1);

            VulkanSync.MemoryBarrier(_vk, cmd, AccessFlags.ShaderWriteBit, AccessFlags.ShaderReadBit,
                srcStageOverride: PipelineStageFlags2.ComputeShaderBit,
                dstStageOverride: PipelineStageFlags2.FragmentShaderBit);
        }

        /// <summary>
        /// Tool previews skip the GTAO compute pass; deferred still multiplies material AO by GTAO.
        /// Uninitialized GTAO reads as 0 and kills all ambient/indirect fill (black patches).
        /// </summary>
        private unsafe void ClearGtaoNeutral(CommandBuffer cmd)
        {
            if (_rt.GtaoImage.Handle == 0)
                return;

            TransitionTrackedLayout(cmd, _rt.GtaoImage, Format.R16Sfloat, ref _gtaoImageLayout, ImageLayout.TransferDstOptimal);
            var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
            var clear = new ClearColorValue(1f, 0f, 0f, 0f);
            _vk.CmdClearColorImage(cmd, _rt.GtaoImage, ImageLayout.TransferDstOptimal, &clear, 1, &range);
            TransitionTrackedLayout(cmd, _rt.GtaoImage, Format.R16Sfloat, ref _gtaoImageLayout, ImageLayout.General);
        }

        private ImageLayout _gtaoImageLayout = ImageLayout.Undefined;
    }
}
