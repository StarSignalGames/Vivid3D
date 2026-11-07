using System;
using System.IO;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Virtual3D.Core;
using Virtual3D.Vulkan;
using OpenTK.Mathematics;

namespace Virtual3D.Draw
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct TSRConstants
    {
        public Vector2 uRenderSize;
        public Vector2 uDisplaySize;
        public Vector2 uJitterOffset;
        public float uTemporalWeight;
        public float padding;
    }

    public class TSRUpscaler : IUpscaler
    {
        public string Name => "Temporal Super Resolution (Vulkan TSR3)";

        private int _width, _height;
        private int _renderWidth, _renderHeight;
        private float _temporalWeight = 0.90f;
        private bool _initialized;
        /// <summary>False after history recreate until one clean frame has been written.</summary>
        private bool _historyValid;

        private Pipeline _pipeline;
        private PipelineLayout _pipelineLayout;
        private DescriptorSetLayout _descriptorSetLayout;
        private DescriptorSet[] _descriptorSets = new DescriptorSet[2];
        private Sampler _sampler;

        private CommandPool _commandPool;
        private CommandBuffer[] _commandBuffers = new CommandBuffer[2];
        private Fence[] _fences = new Fence[2];

        private Image _historyImage;
        private DeviceMemory _historyMemory;
        private ImageView _historyView;

        public void Initialize(int width, int height)
        {
            _width = width;
            _height = height;

            var mgr = VulkanRTManager.Current;
            if (mgr == null) return;

            _renderWidth = mgr.RenderWidth;
            _renderHeight = mgr.RenderHeight;

            if (!_initialized)
            {
                InitializeVulkan(mgr);
                _initialized = true;
            }
        }

        public unsafe void Resize(int width, int height, int renderW = 0, int renderH = 0)
        {
            if (renderW == 0) renderW = width;
            if (renderH == 0) renderH = height;

            if (_width == width && _height == height && _renderWidth == renderW && _renderHeight == renderH) return;

            _width = width;
            _height = height;
            _renderWidth = renderW;
            _renderHeight = renderH;

            var mgr = VulkanRTManager.Current;
            if (mgr == null || !_initialized) return;

            mgr.Context.SafeDeviceWaitIdle();

            // Recreate history image at new display size
            if (_historyView.Handle != 0) mgr.Context.Vk.DestroyImageView(mgr.Context.Device, _historyView, null);
            if (_historyImage.Handle != 0) mgr.Context.Vk.DestroyImage(mgr.Context.Device, _historyImage, null);
            if (_historyMemory.Handle != 0) Virtual3D.Core.ResourceLoadTrace.ReleaseDeviceMemory(_historyMemory.Handle);
            if (_historyMemory.Handle != 0) mgr.Context.Vk.FreeMemory(mgr.Context.Device, _historyMemory, null);

            CreateHistoryImage(mgr);
            _historyValid = false;
        }

        private unsafe void CreateHistoryImage(VulkanRTManager mgr)
        {
            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = Format.R8G8B8A8Unorm,
                Extent = new Extent3D((uint)_width, (uint)_height, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit,
                SharingMode = SharingMode.Exclusive,
                InitialLayout = ImageLayout.Undefined
            };

            if (mgr.Context.Vk.CreateImage(mgr.Context.Device, &imageInfo, null, out _historyImage) != Result.Success)
                throw new Exception("[TSR] Failed to create history image.");

            MemoryRequirements memReqs;
            mgr.Context.Vk.GetImageMemoryRequirements(mgr.Context.Device, _historyImage, out memReqs);

            // Find memory type
            PhysicalDeviceMemoryProperties memProperties;
            mgr.Context.Vk.GetPhysicalDeviceMemoryProperties(mgr.Context.PhysicalDevice, out memProperties);
            uint memTypeIndex = 0;
            for (uint i = 0; i < memProperties.MemoryTypeCount; i++)
            {
                if ((memReqs.MemoryTypeBits & (1 << (int)i)) != 0 && (memProperties.MemoryTypes[(int)i].PropertyFlags & MemoryPropertyFlags.DeviceLocalBit) == MemoryPropertyFlags.DeviceLocalBit)
                {
                    memTypeIndex = i;
                    break;
                }
            }

            var allocInfo = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = memReqs.Size,
                MemoryTypeIndex = memTypeIndex
            };

            if (mgr.Context.Vk.AllocateMemory(mgr.Context.Device, &allocInfo, null, out _historyMemory) != Result.Success)
                throw new Exception("[TSR] Failed to allocate history memory.");
            Virtual3D.Core.ResourceLoadTrace.NoteDeviceMemory(_historyMemory.Handle, (long)allocInfo.AllocationSize, "tsr.history");

            mgr.Context.Vk.BindImageMemory(mgr.Context.Device, _historyImage, _historyMemory, 0);

            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = _historyImage,
                ViewType = ImageViewType.Type2D,
                Format = Format.R8G8B8A8Unorm,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };

            if (mgr.Context.Vk.CreateImageView(mgr.Context.Device, &viewInfo, null, out _historyView) != Result.Success)
                throw new Exception("[TSR] Failed to create history image view.");

            mgr.ExecuteOneTimeCommands(cmd => {
                var barrier = new ImageMemoryBarrier
                {
                    SType = StructureType.ImageMemoryBarrier,
                    OldLayout = ImageLayout.Undefined,
                    NewLayout = ImageLayout.General,
                    Image = _historyImage,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                    DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit
                };
                VulkanSync.SubmitBarriers(mgr.Context.Vk, cmd, 0, 0, null, 0, null, 1, &barrier);
                var black = new ClearColorValue(0f, 0f, 0f, 1f);
                var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
                mgr.Context.Vk.CmdClearColorImage(cmd, _historyImage, ImageLayout.General, &black, 1, &range);
            });
            _historyValid = false;
        }

        private unsafe void InitializeVulkan(VulkanRTManager mgr)
        {
            var poolInfo = new CommandPoolCreateInfo { SType = StructureType.CommandPoolCreateInfo, QueueFamilyIndex = mgr.Context.QueueFamilyIndex, Flags = CommandPoolCreateFlags.ResetCommandBufferBit };
            mgr.Context.Vk.CreateCommandPool(mgr.Context.Device, &poolInfo, null, out _commandPool);

            var allocInfoCB = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = _commandPool, Level = CommandBufferLevel.Primary, CommandBufferCount = 2 };
            fixed (CommandBuffer* pCB = _commandBuffers) mgr.Context.Vk.AllocateCommandBuffers(mgr.Context.Device, &allocInfoCB, pCB);

            var fenceInfo = new FenceCreateInfo { SType = StructureType.FenceCreateInfo, Flags = FenceCreateFlags.SignaledBit };
            mgr.Context.Vk.CreateFence(mgr.Context.Device, &fenceInfo, null, out _fences[0]);
            mgr.Context.Vk.CreateFence(mgr.Context.Device, &fenceInfo, null, out _fences[1]);

            CreateHistoryImage(mgr);

            var bindings = stackalloc DescriptorSetLayoutBinding[5];
            bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[3] = new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
            bindings[4] = new DescriptorSetLayoutBinding { Binding = 4, DescriptorType = DescriptorType.StorageImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };

            var layoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 5,
                PBindings = bindings
            };
            mgr.Context.Vk.CreateDescriptorSetLayout(mgr.Context.Device, &layoutInfo, null, out _descriptorSetLayout);

            var pushConstant = new PushConstantRange
            {
                StageFlags = ShaderStageFlags.ComputeBit,
                Offset = 0,
                Size = (uint)sizeof(TSRConstants)
            };

            var pipelineLayoutInfo = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = (DescriptorSetLayout*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref _descriptorSetLayout),
                PushConstantRangeCount = 1,
                PPushConstantRanges = &pushConstant
            };
            mgr.Context.Vk.CreatePipelineLayout(mgr.Context.Device, &pipelineLayoutInfo, null, out _pipelineLayout);

            var shaderCode = VulkanShaderCompiler.LoadShaderBytes("tsr_accumulate.comp.spv");
            var shaderModule = mgr.CreatePublicShaderModule(shaderCode);

            var shaderStageInfo = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.ComputeBit,
                Module = shaderModule,
                PName = (byte*)Marshal.StringToHGlobalAnsi("main")
            };

            var pipelineInfo = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Layout = _pipelineLayout,
                Stage = shaderStageInfo
            };
            mgr.Context.Vk.CreateComputePipelines(mgr.Context.Device, default, 1, &pipelineInfo, null, out _pipeline);

            Marshal.FreeHGlobal((IntPtr)shaderStageInfo.PName);
            mgr.Context.Vk.DestroyShaderModule(mgr.Context.Device, shaderModule, null);

            var allocInfo = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = mgr.DescriptorPool,
                DescriptorSetCount = 1,
                PSetLayouts = (DescriptorSetLayout*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref _descriptorSetLayout)
            };
            mgr.Context.Vk.AllocateDescriptorSets(mgr.Context.Device, &allocInfo, out _descriptorSets[0]);
            mgr.Context.Vk.AllocateDescriptorSets(mgr.Context.Device, &allocInfo, out _descriptorSets[1]);

            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge,
                MipmapMode = SamplerMipmapMode.Linear,
                MaxLod = 1.0f
            };
            mgr.Context.Vk.CreateSampler(mgr.Context.Device, &samplerInfo, null, out _sampler);
        }

        public bool Upscale(RenderTarget2D input, RenderTarget2D velocity, RenderTarget2D depth, RenderTarget2D output, Vector2 jitter)
        {
            var mgr = VulkanRTManager.Current;
            if (mgr == null) return false;

            if (!_initialized)
            {
                Initialize(mgr.Width, mgr.Height);
                if (!_initialized) return false;
            }

            // Never begin the pass without a valid source/target: the fence below is reset up
            // front, so an abort after that point would strand the next frame's wait.
            if (mgr.MainSdrColorView.Handle == 0 || mgr.MainUpscaleOutputView.Handle == 0)
                return false;

            unsafe
            {
                var cmd = _commandBuffers[GameRenderer.FrameIndex];
                fixed (Fence* pFence = &_fences[GameRenderer.FrameIndex])
                {
                    mgr.Context.Vk.WaitForFences(mgr.Context.Device, 1, pFence, true, ulong.MaxValue);
                    mgr.Context.Vk.ResetFences(mgr.Context.Device, 1, pFence);
                }

                var beginInfo = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
                mgr.Context.Vk.BeginCommandBuffer(cmd, &beginInfo);

                // Source is the tone-mapped render-resolution frame (scene + grid + gizmos), so
                // the accumulator works in display-referred SDR and its output can be presented
                // directly. Sampling it with a linear clamp sampler performs the spatial upscale.
                var colorImg  = mgr.MainSdrColorImage;
                var colorView = mgr.MainSdrColorView;

                // Jitter arrives in NDC (added to clip.xy). The raster viewport is Y-flipped, so
                // a +Y clip offset moves the image up in UV space.
                var jitterUv = new Vector2(jitter.X * 0.5f, -jitter.Y * 0.5f);

                // Update Descriptor Set (host-side, C# owns descriptor lifecycle)
                var colorInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = colorView, ImageLayout = ImageLayout.General };
                var velInfo   = new DescriptorImageInfo { Sampler = _sampler, ImageView = mgr.MainVelocityView, ImageLayout = ImageLayout.General };
                var depthInfo = new DescriptorImageInfo { Sampler = _sampler, ImageView = mgr.MainLinearDepthView, ImageLayout = ImageLayout.General };
                var histInfo  = new DescriptorImageInfo { Sampler = _sampler, ImageView = _historyView, ImageLayout = ImageLayout.General };
                var outInfo   = new DescriptorImageInfo { ImageView = mgr.MainUpscaleOutputView, ImageLayout = ImageLayout.General };

                var writes = stackalloc WriteDescriptorSet[5];
                writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSets[GameRenderer.FrameIndex], DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &colorInfo };
                writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSets[GameRenderer.FrameIndex], DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &velInfo };
                writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSets[GameRenderer.FrameIndex], DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &depthInfo };
                writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSets[GameRenderer.FrameIndex], DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &histInfo };
                writes[4] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _descriptorSets[GameRenderer.FrameIndex], DstBinding = 4, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &outInfo };
                mgr.Context.Vk.UpdateDescriptorSets(mgr.Context.Device, 5, writes, 0, null);

                uint groupsX = (uint)(mgr.Width + 7) / 8;
                uint groupsY = (uint)(mgr.Height + 7) / 8;

                // Rust records: barriers + bind + push + dispatch + copy-to-history + final barrier
                bool recordedByRust = false;
                if (VirtualRustIO.IsAvailable)
                {
                    var tsrParams = new VirtualRustIO.TSRPassParams
                    {
                        Cmd                = (ulong)cmd.Handle,
                        Pipeline           = _pipeline.Handle,
                        PipelineLayout     = _pipelineLayout.Handle,
                        DescriptorSet      = _descriptorSets[GameRenderer.FrameIndex].Handle,
                        ColorImage         = colorImg.Handle,
                        VelocityImage      = mgr.MainVelocityImage.Handle,
                        LinearDepthImage   = mgr.MainLinearDepthImage.Handle,
                        HistoryImage       = _historyImage.Handle,
                        UpscaleOutputImage = mgr.MainUpscaleOutputImage.Handle,
                        DispatchX          = groupsX,
                        DispatchY          = groupsY,
                        CopyWidth          = (uint)mgr.Width,
                        CopyHeight         = (uint)mgr.Height,
                        Push = new VirtualRustIO.TSRPushRust
                        {
                            RenderSize     = new Vector2(mgr.RenderWidth, mgr.RenderHeight),
                            DisplaySize    = new Vector2(mgr.Width, mgr.Height),
                            JitterOffset   = -jitterUv,
                            TemporalWeight = _historyValid ? _temporalWeight : 0f,
                        },
                    };
                    recordedByRust = VirtualRustIO.Raster_RecordTSRUpscale(&tsrParams) != 0;
                }

                if (!recordedByRust)
                {
                    // C# fallback
                    var barriers = stackalloc ImageMemoryBarrier[5];
                    barriers[0] = CreateBarrier(colorImg, ImageLayout.General, ImageLayout.General, AccessFlags.ShaderReadBit);
                    barriers[1] = CreateBarrier(mgr.MainVelocityImage, ImageLayout.General, ImageLayout.General, AccessFlags.ShaderReadBit);
                    barriers[2] = CreateBarrier(mgr.MainLinearDepthImage, ImageLayout.General, ImageLayout.General, AccessFlags.ShaderReadBit);
                    barriers[3] = CreateBarrier(_historyImage, ImageLayout.General, ImageLayout.General, AccessFlags.ShaderReadBit);
                    barriers[4] = CreateBarrier(mgr.MainUpscaleOutputImage, ImageLayout.General, ImageLayout.General, AccessFlags.ShaderWriteBit);
                    VulkanSync.SubmitBarriers(mgr.Context.Vk, cmd, 0, 0, null, 0, null, 5, barriers);

                    mgr.Context.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _pipeline);
                    mgr.Context.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _pipelineLayout, 0, 1, in _descriptorSets[GameRenderer.FrameIndex], 0, null);

                    var constants = new TSRConstants
                    {
                        uRenderSize    = new Vector2(mgr.RenderWidth, mgr.RenderHeight),
                        uDisplaySize   = new Vector2(mgr.Width, mgr.Height),
                        uJitterOffset  = -jitterUv,
                        uTemporalWeight = _historyValid ? _temporalWeight : 0f,
                    };
                    mgr.Context.Vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(TSRConstants), &constants);
                    mgr.Context.Vk.CmdDispatch(cmd, groupsX, groupsY, 1);

                    var postBarrier = CreateBarrier(mgr.MainUpscaleOutputImage, ImageLayout.General, ImageLayout.General, AccessFlags.TransferReadBit);
                    VulkanSync.SubmitBarriers(mgr.Context.Vk, cmd, 0, 0, null, 0, null, 1, &postBarrier);

                    var copyRegion = new ImageCopy
                    {
                        SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                        SrcOffset      = new Offset3D(0, 0, 0),
                        DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                        DstOffset      = new Offset3D(0, 0, 0),
                        Extent         = new Extent3D((uint)mgr.Width, (uint)mgr.Height, 1),
                    };
                    mgr.Context.Vk.CmdCopyImage(cmd, mgr.MainUpscaleOutputImage, ImageLayout.General, _historyImage, ImageLayout.General, 1, &copyRegion);

                    var finalBarrier = CreateBarrier(mgr.MainUpscaleOutputImage, ImageLayout.General, ImageLayout.General, AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit);
                    VulkanSync.SubmitBarriers(mgr.Context.Vk, cmd, 0, 0, null, 0, null, 1, &finalBarrier);
                }

                // 8. End and Submit Command Buffer (matching FSR3Upscaler pattern)
                mgr.Context.Vk.EndCommandBuffer(cmd);

                var sync = mgr.Context.FrameSync;
                var timeline = sync.TimelineSemaphore;
                int fIdx = GameRenderer.FrameIndex;
                ulong ppValue = sync.PpComplete(fIdx);

                // Match raster/compute: never wait on an unset (0) or export-poisoned slot.
                if (ppValue == 0 || GameManager.CineExportInProgress)
                {
                    mgr.Context.SafeSubmit(
                        cmd,
                        _fences[fIdx],
                        ReadOnlySpan<SemaphoreSubmitInfo>.Empty,
                        ReadOnlySpan<SemaphoreSubmitInfo>.Empty);
                }
                else
                {
                    ReadOnlySpan<SemaphoreSubmitInfo> waitInfos = stackalloc SemaphoreSubmitInfo[]
                    {
                        VulkanFrameSync.TimelineWait(
                            timeline,
                            ppValue,
                            PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.ColorAttachmentOutputBit),
                    };

                    ulong presentationSignal = sync.AllocateSignalValue();
                    sync.SetPresentationReady(fIdx, presentationSignal);
                    ReadOnlySpan<SemaphoreSubmitInfo> signalInfos = stackalloc SemaphoreSubmitInfo[]
                    {
                        VulkanFrameSync.TimelineSignal(timeline, presentationSignal),
                    };
                    mgr.Context.SafeSubmit(cmd, _fences[fIdx], waitInfos, signalInfos);
                }
            }

            _historyValid = true;
            mgr.UpscalePresentWritten = true;
            return true;
        }

        public unsafe void WaitForGpuComplete(int frameIdx)
        {
            if (!_initialized || frameIdx < 0 || frameIdx >= _fences.Length)
                return;

            var mgr = VulkanRTManager.Current;
            if (mgr == null)
                return;

            var fence = _fences[frameIdx];
            if (fence.Handle != 0)
                mgr.Context.Vk.WaitForFences(mgr.Context.Device, 1, &fence, true, ulong.MaxValue);
        }

        private ImageMemoryBarrier CreateBarrier(Image image, ImageLayout oldLayout, ImageLayout newLayout, AccessFlags dstAccess)
        {
            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = oldLayout,
                NewLayout = newLayout,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                SrcAccessMask = AccessFlags.None,
                DstAccessMask = dstAccess,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored
            };

            if (oldLayout == ImageLayout.General) barrier.SrcAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit;
            else if (oldLayout == ImageLayout.ShaderReadOnlyOptimal) barrier.SrcAccessMask = AccessFlags.ShaderReadBit;

            if (newLayout == ImageLayout.General) barrier.DstAccessMask |= AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit;

            return barrier;
        }

        public unsafe void Dispose()
        {
            if (!_initialized) return;
            var mgr = VulkanRTManager.Current;
            if (mgr == null) return;

            mgr.Context.SafeDeviceWaitIdle();

            if (_sampler.Handle != 0) mgr.Context.Vk.DestroySampler(mgr.Context.Device, _sampler, null);
            if (_pipeline.Handle != 0) mgr.Context.Vk.DestroyPipeline(mgr.Context.Device, _pipeline, null);
            if (_pipelineLayout.Handle != 0) mgr.Context.Vk.DestroyPipelineLayout(mgr.Context.Device, _pipelineLayout, null);
            if (_descriptorSetLayout.Handle != 0) mgr.Context.Vk.DestroyDescriptorSetLayout(mgr.Context.Device, _descriptorSetLayout, null);

            if (_historyView.Handle != 0) mgr.Context.Vk.DestroyImageView(mgr.Context.Device, _historyView, null);
            if (_historyImage.Handle != 0) mgr.Context.Vk.DestroyImage(mgr.Context.Device, _historyImage, null);
            if (_historyMemory.Handle != 0) Virtual3D.Core.ResourceLoadTrace.ReleaseDeviceMemory(_historyMemory.Handle);
            if (_historyMemory.Handle != 0) mgr.Context.Vk.FreeMemory(mgr.Context.Device, _historyMemory, null);

            if (_fences[0].Handle != 0) mgr.Context.Vk.DestroyFence(mgr.Context.Device, _fences[0], null);
            if (_fences[1].Handle != 0) mgr.Context.Vk.DestroyFence(mgr.Context.Device, _fences[1], null);
            fixed (CommandBuffer* pCB = _commandBuffers) mgr.Context.Vk.FreeCommandBuffers(mgr.Context.Device, _commandPool, 2, pCB);
            if (_commandPool.Handle != 0) mgr.Context.Vk.DestroyCommandPool(mgr.Context.Device, _commandPool, null);

            _initialized = false;
        }
    }
}
