using System;
using Silk.NET.Vulkan;
using Virtual3D.Draw;

namespace Virtual3D.Vulkan
{
    public unsafe class VulkanTexture : IDisposable
    {
        private VulkanRTContext _ctx;
        private Image _image;
        private DeviceMemory _memory;
        // True when _memory came from VulkanImageMemoryPool, so Dispose returns it there instead of freeing it.
        private bool _pooledMemory;
        private uint _memoryTypeIndex;
        private ImageView _imageView;
        private uint _width;
        private uint _height;
        private uint _mipLevels;
        private Format _format;
        private Sampler _sampler;
        private bool _ownsSampler;
        private SamplerAddressMode _samplerAddressMode = SamplerAddressMode.Repeat;
        private float _appliedMipLodBias;

        public Image Handle => _image;
        public ImageView ImageView => _imageView;
        /// <summary>Underlying image handle (readback, tests and diagnostics).</summary>
        internal Image Image => _image;
        public Sampler Sampler => _sampler;
        
        public void Use(OpenTK.Graphics.OpenGL4.TextureUnit unit) { } // Legacy GL shim
        public void Use() { } // Legacy GL shim

        public uint Width => _width;
        public uint Height => _height;
        public uint MipLevels => _mipLevels;
        public Format Format => _format;
        /// <summary>Device-local VkDeviceMemory allocation size (0 for wrappers / unknown).</summary>
        public ulong DeviceMemoryBytes { get; private set; }
        public DescriptorSet CachedDescriptorSet { get; set; }
        private readonly System.Collections.Generic.Dictionary<ulong, DescriptorSet> _poolDescriptorCache = new System.Collections.Generic.Dictionary<ulong, DescriptorSet>();

        public bool GetCachedDescriptorSet(ulong poolHandle, out DescriptorSet set)
        {
            lock (_poolDescriptorCache)
            {
                return _poolDescriptorCache.TryGetValue(poolHandle, out set);
            }
        }

        public void SetCachedDescriptorSet(ulong poolHandle, DescriptorSet set)
        {
            lock (_poolDescriptorCache)
            {
                _poolDescriptorCache[poolHandle] = set;
            }
        }

        /// <summary>Release Draw2D descriptor sets before destroying the image.</summary>
        public void FreeCachedDescriptorSets()
        {
            Dictionary<ulong, DescriptorSet> snapshot;
            lock (_poolDescriptorCache)
            {
                if (_poolDescriptorCache.Count == 0)
                    return;
                snapshot = new Dictionary<ulong, DescriptorSet>(_poolDescriptorCache);
                _poolDescriptorCache.Clear();
            }

            if (!Virtual3D.Graphics.Graphics.IsInitialized)
                return;
            if (Virtual3D.Graphics.Graphics.API is not Virtual3D.Graphics.Vulkan.GraphicsAPIVK api)
                return;

            foreach (var kv in snapshot)
            {
                if (kv.Value.Handle != 0)
                    api.DescriptorPool.Free(kv.Value, kv.Key);
            }
        }

        public ImageLayout CachedLayout { get; set; } = ImageLayout.Undefined;
        public ImageLayout PreferredLayout { get; set; } = ImageLayout.ShaderReadOnlyOptimal;
        public bool IsCube { get; set; }
        public bool IsWrapper { get; set; }

        private VulkanTexture() { }

        public VulkanTexture(VulkanRTContext ctx, uint width, uint height, Image image, ImageView imageView, Sampler sampler, Format format)
        {
            _ctx = ctx;
            _width = width;
            _height = height;
            _image = image;
            _imageView = imageView;
            _sampler = sampler;
            _format = format;
            _mipLevels = 1;
            IsWrapper = true;
        }

        public VulkanTexture(VulkanRTContext ctx, Image image, DeviceMemory memory, ImageView view, uint w, uint h, uint mips, Format format, bool isCube)
        {
            _ctx = ctx;
            _image = image;
            _memory = memory;
            _imageView = view;
            _width = w;
            _height = h;
            _mipLevels = mips;
            _format = format;
            IsCube = isCube;
            _sampler = default; // Will use global sampler or be set later
        }

        public VulkanTexture(
            VulkanRTContext ctx,
            VulkanTransfer transfer,
            uint width,
            uint height,
            byte[] data,
            bool generateMipmaps = true,
            Format format = Format.R8G8B8A8Unorm,
            bool clampToEdge = false)
        {
            _ctx = ctx;
            _width = width;
            _height = height;
            _format = format;
            _mipLevels = generateMipmaps ? (uint)(Math.Floor(Math.Log2(Math.Max(width, height))) + 1) : 1;
            _ownsSampler = true;
            _samplerAddressMode = clampToEdge ? SamplerAddressMode.ClampToEdge : SamplerAddressMode.Repeat;
            var addressMode = _samplerAddressMode;

            ulong imageSize = (ulong)data.Length;

            // 1. Staging buffer (pooled)
            var stagingBuffer = VulkanStagingPool.Rent(_ctx, imageSize);
            
            fixed (void* pData = data)
            {
                stagingBuffer.CopyFrom(pData, imageSize);
            }

            // 2. Create Image
            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Extent = new Extent3D(width, height, 1),
                MipLevels = _mipLevels,
                ArrayLayers = 1,
                Format = _format,
                Tiling = ImageTiling.Optimal,
                InitialLayout = ImageLayout.Undefined,
                Usage = ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
                SharingMode = SharingMode.Exclusive,
                Samples = SampleCountFlags.Count1Bit
            };

            if (_ctx.Vk.CreateImage(_ctx.Device, &imageInfo, null, out _image) != Result.Success)
            {
                throw new Exception("Failed to create Vulkan texture image.");
            }

            MemoryRequirements memReqs;
            _ctx.Vk.GetImageMemoryRequirements(_ctx.Device, _image, out memReqs);

            // Reuse memory from a freed texture of the same size when possible; allocate otherwise.
            uint memoryType = FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit);
            if (!VulkanImageMemoryPool.TryRent(_ctx, memReqs.Size, memoryType, out _memory))
            {
                var allocInfo = new MemoryAllocateInfo
                {
                    SType = StructureType.MemoryAllocateInfo,
                    AllocationSize = memReqs.Size,
                    MemoryTypeIndex = memoryType
                };

                if (_ctx.Vk.AllocateMemory(_ctx.Device, &allocInfo, null, out _memory) != Result.Success)
                {
                    throw new Exception("Failed to allocate image memory.");
                }
            }
            _pooledMemory = true;
            _memoryTypeIndex = memoryType;

            DeviceMemoryBytes = memReqs.Size;
            TraceImageGpu("Sampled", memReqs.Size);
            _ctx.Vk.BindImageMemory(_ctx.Device, _image, _memory, 0);

            // 3. Copy Data to Image
            bool uploaded = false;
            try
            {
            uploaded = transfer.ExecuteOneTimeCommand(cmd =>
            {
                TransitionImageLayout(cmd, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, _mipLevels);
                CopyBufferToImage(cmd, stagingBuffer.Buffer, _image, width, height);
                
                if (generateMipmaps)
                {
                    GenerateMipmaps(cmd);
                }
                else
                {
                    TransitionImageLayout(cmd, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, _mipLevels);
                }
            });
            }
            finally
            {
                // Only a finished copy may return its buffer; a timed-out one is still in use by the GPU.
                if (uploaded) VulkanStagingPool.Return(_ctx, stagingBuffer); else stagingBuffer.Dispose();
            }

            // 4. Create Image View
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = _image,
                ViewType = ImageViewType.Type2D,
                Format = _format,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, _mipLevels, 0, 1)
            };

            if (_ctx.Vk.CreateImageView(_ctx.Device, &viewInfo, null, out _imageView) != Result.Success)
            {
                throw new Exception("Failed to create image view.");
            }

            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                AddressModeU = addressMode,
                AddressModeV = addressMode,
                AddressModeW = addressMode,
                AnisotropyEnable = true,
                MaxAnisotropy = 16.0f,
                BorderColor = BorderColor.IntOpaqueBlack,
                UnnormalizedCoordinates = false,
                CompareEnable = false,
                CompareOp = CompareOp.Always,
                MipmapMode = SamplerMipmapMode.Linear,
                // Bias only while FSR is active (0 when Off). Do not cache a non-zero value
                // into long-lived textures across disable — FsrRecommendedMipLodBias returns 0 then.
                MipLodBias = Virtual3D.Draw.GameRenderer.FsrRecommendedMipLodBias,
                MinLod = 0.0f,
                MaxLod = _mipLevels
            };

            if (_ctx.Vk.CreateSampler(_ctx.Device, &samplerInfo, null, out _sampler) != Result.Success)
            {
                throw new Exception("Failed to create texture sampler.");
            }
            _appliedMipLodBias = samplerInfo.MipLodBias;
        }

        /// <summary>
        /// Recreate owned sampler with current <see cref="GameRenderer.FsrRecommendedMipLodBias"/>.
        /// No-op for wrapper textures / shared samplers.
        /// </summary>
        public void RefreshFsrMipLodBias()
        {
            if (!_ownsSampler || IsWrapper || _ctx == null || _sampler.Handle == 0)
                return;
            float bias = GameRenderer.FsrRecommendedMipLodBias;
            if (Math.Abs(bias - _appliedMipLodBias) < 1e-4f)
                return;

            var old = _sampler;
            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                AddressModeU = _samplerAddressMode,
                AddressModeV = _samplerAddressMode,
                AddressModeW = _samplerAddressMode,
                AnisotropyEnable = true,
                MaxAnisotropy = 16.0f,
                BorderColor = BorderColor.IntOpaqueBlack,
                UnnormalizedCoordinates = false,
                CompareEnable = false,
                CompareOp = CompareOp.Always,
                MipmapMode = SamplerMipmapMode.Linear,
                MipLodBias = bias,
                MinLod = 0.0f,
                MaxLod = _mipLevels
            };
            if (_ctx.Vk.CreateSampler(_ctx.Device, &samplerInfo, null, out _sampler) != Result.Success)
                return;
            _appliedMipLodBias = bias;
            _ctx.Vk.DestroySampler(_ctx.Device, old, null);
        }

        public void UpdateData(VulkanTransfer transfer, byte[] data)
        {
            if (IsWrapper) return;
            ulong imageSize = (ulong)data.Length;

            using var stagingBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, imageSize, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            fixed (void* pData = data)
            {
                stagingBuffer.CopyFrom(pData, imageSize);
            }

            transfer.ExecuteOneTimeCommand(cmd =>
            {
                RecordUploadFromStaging(cmd, stagingBuffer.Buffer);
            });
        }

        /// <summary>
        /// Records a full-image upload from an already-filled staging buffer.
        /// Used to batch multiple plane updates (e.g. video YUV) into one submit.
        /// </summary>
        public void RecordUploadFromStaging(VulkanCommandBuffer cmd, Silk.NET.Vulkan.Buffer stagingBuffer)
        {
            if (IsWrapper) return;

            var barrierDst = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.Undefined,
                NewLayout = ImageLayout.TransferDstOptimal,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = _image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, _mipLevels, 0, 1),
                SrcAccessMask = AccessFlags.ShaderReadBit,
                DstAccessMask = AccessFlags.TransferWriteBit
            };

            cmd.SubmitBarriers(0, 0, null, 0, null, 1, &barrierDst);

            CopyBufferToImage(cmd, stagingBuffer, _image, _width, _height);

            var barrierShader = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = ImageLayout.TransferDstOptimal,
                NewLayout = ImageLayout.ShaderReadOnlyOptimal,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = _image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, _mipLevels, 0, 1),
                SrcAccessMask = AccessFlags.TransferWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit
            };

            cmd.SubmitBarriers(0, 0, null, 0, null, 1, &barrierShader);
            CachedLayout = ImageLayout.ShaderReadOnlyOptimal;
        }

        /// <summary>
        /// Uploads a sub-rectangle of pixel data to the GPU texture.
        /// <paramref name="regionData"/> must be a tightly-packed RGBA8 array of
        /// exactly <paramref name="w"/> × <paramref name="h"/> × 4 bytes.
        /// </summary>
        public void UpdateSubData(VulkanTransfer transfer, byte[] regionData, int x, int y, int w, int h)
        {
            if (IsWrapper) return;
            if (w <= 0 || h <= 0) return;

            ulong dataSize = (ulong)regionData.Length;
            using var stagingBuffer = new VulkanBuffer(_ctx.Vk, _ctx.Device, _ctx.PhysicalDevice, dataSize,
                BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            fixed (void* pData = regionData)
            {
                stagingBuffer.CopyFrom(pData, dataSize);
            }

            transfer.ExecuteOneTimeCommand(cmd =>
            {
                var barrierDst = new ImageMemoryBarrier
                {
                    SType               = StructureType.ImageMemoryBarrier,
                    OldLayout           = ImageLayout.ShaderReadOnlyOptimal,
                    NewLayout           = ImageLayout.TransferDstOptimal,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Image               = _image,
                    SubresourceRange    = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                    SrcAccessMask       = AccessFlags.ShaderReadBit,
                    DstAccessMask       = AccessFlags.TransferWriteBit
                };
                cmd.SubmitBarriers(0, 0, null, 0, null, 1, &barrierDst);

                var region = new BufferImageCopy
                {
                    BufferOffset      = 0,
                    BufferRowLength   = 0,     // tightly packed
                    BufferImageHeight = 0,
                    ImageSubresource  = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                    ImageOffset       = new Offset3D(x, y, 0),
                    ImageExtent       = new Extent3D((uint)w, (uint)h, 1)
                };
                // Barriers collapse TransferDst→General under unified layouts; copy must match.
                cmd.CmdCopyBufferToImage(
                    stagingBuffer.Buffer,
                    _image,
                    VulkanSync.NormalizeLayout(ImageLayout.TransferDstOptimal),
                    1,
                    &region);

                var barrierShader = new ImageMemoryBarrier
                {
                    SType               = StructureType.ImageMemoryBarrier,
                    OldLayout           = ImageLayout.TransferDstOptimal,
                    NewLayout           = ImageLayout.ShaderReadOnlyOptimal,
                    SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                    Image               = _image,
                    SubresourceRange    = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                    SrcAccessMask       = AccessFlags.TransferWriteBit,
                    DstAccessMask       = AccessFlags.ShaderReadBit
                };
                cmd.SubmitBarriers(0, 0, null, 0, null, 1, &barrierShader);
            });
        }


        private void TransitionImageLayout(VulkanCommandBuffer cmd, ImageLayout oldLayout, ImageLayout newLayout, uint mipLevels)
        {
            VulkanSync.TransitionImageLayout(_ctx.Vk, cmd.Handle, _image, _format, oldLayout, newLayout, ImageAspectFlags.ColorBit, mipLevels, 1);
        }

        private void CopyBufferToImage(VulkanCommandBuffer cmd, Silk.NET.Vulkan.Buffer buffer, Image image, uint width, uint height)
        {
            var region = new BufferImageCopy
            {
                BufferOffset = 0,
                BufferRowLength = 0,
                BufferImageHeight = 0,
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                ImageOffset = new Offset3D(0, 0, 0),
                ImageExtent = new Extent3D(width, height, 1)
            };

            // TransitionImageLayout/SubmitBarriers normalize TransferDst→General when
            // VK_KHR_unified_image_layouts is on; the copy layout must match.
            cmd.CmdCopyBufferToImage(
                buffer,
                image,
                VulkanSync.NormalizeLayout(ImageLayout.TransferDstOptimal),
                1,
                &region);
        }

        private void GenerateMipmaps(VulkanCommandBuffer cmd)
        {
            FormatProperties formatProperties;
            _ctx.Vk.GetPhysicalDeviceFormatProperties(_ctx.PhysicalDevice, _format, out formatProperties);

            if (!formatProperties.OptimalTilingFeatures.HasFlag(FormatFeatureFlags.SampledImageFilterLinearBit))
            {
                throw new Exception("Texture image format does not support linear blitting.");
            }

            var barrier = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                Image = _image,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };

            int mipWidth = (int)_width;
            int mipHeight = (int)_height;

            // Mip levels 1..N-1 start as UNDEFINED — blit destinations must be TRANSFER_DST_OPTIMAL
            if (_mipLevels > 1)
            {
                var initHigherMips = new ImageMemoryBarrier
                {
                    SType = StructureType.ImageMemoryBarrier,
                    OldLayout = ImageLayout.Undefined,
                    NewLayout = ImageLayout.TransferDstOptimal,
                    Image = _image,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 1, _mipLevels - 1, 0, 1),
                    DstAccessMask = AccessFlags.TransferWriteBit
                };
                cmd.SubmitBarriers(0, 0, null, 0, null, 1, &initHigherMips);
            }

            for (uint i = 1; i < _mipLevels; i++)
            {
                barrier.SubresourceRange.BaseMipLevel = i - 1;
                barrier.OldLayout = ImageLayout.TransferDstOptimal;
                barrier.NewLayout = ImageLayout.TransferSrcOptimal;
                barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
                barrier.DstAccessMask = AccessFlags.TransferReadBit;

                cmd.SubmitBarriers(0, 0, null, 0, null, 1, &barrier);

                var blit = new ImageBlit
                {
                    SrcOffsets = new ImageBlit.SrcOffsetsBuffer
                    {
                        Element0 = new Offset3D(0, 0, 0),
                        Element1 = new Offset3D(mipWidth, mipHeight, 1)
                    },
                    SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, i - 1, 0, 1),
                    DstOffsets = new ImageBlit.DstOffsetsBuffer
                    {
                        Element0 = new Offset3D(0, 0, 0),
                        Element1 = new Offset3D(mipWidth > 1 ? mipWidth / 2 : 1, mipHeight > 1 ? mipHeight / 2 : 1, 1)
                    },
                    DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, i, 0, 1)
                };

                ImageLayout blitSrc = VulkanSync.NormalizeLayout(ImageLayout.TransferSrcOptimal);
                ImageLayout blitDst = VulkanSync.NormalizeLayout(ImageLayout.TransferDstOptimal);
                _ctx.Vk.CmdBlitImage(cmd.Handle, _image, blitSrc, _image, blitDst, 1, &blit, Filter.Linear);

                barrier.OldLayout = ImageLayout.TransferSrcOptimal;
                barrier.NewLayout = ImageLayout.ShaderReadOnlyOptimal;
                barrier.SrcAccessMask = AccessFlags.TransferReadBit;
                barrier.DstAccessMask = AccessFlags.ShaderReadBit;

                cmd.SubmitBarriers(0, 0, null, 0, null, 1, &barrier);

                if (mipWidth > 1) mipWidth /= 2;
                if (mipHeight > 1) mipHeight /= 2;
            }

            barrier.SubresourceRange.BaseMipLevel = _mipLevels - 1;
            barrier.OldLayout = ImageLayout.TransferDstOptimal;
            barrier.NewLayout = ImageLayout.ShaderReadOnlyOptimal;
            barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;

            cmd.SubmitBarriers(0, 0, null, 0, null, 1, &barrier);
        }

        private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
        {
            PhysicalDeviceMemoryProperties memProperties;
            _ctx.Vk.GetPhysicalDeviceMemoryProperties(_ctx.PhysicalDevice, out memProperties);

            for (uint i = 0; i < memProperties.MemoryTypeCount; i++)
            {
                if ((typeFilter & (1 << (int)i)) != 0 && (memProperties.MemoryTypes[(int)i].PropertyFlags & properties) == properties)
                {
                    return i;
                }
            }

            throw new Exception("Failed to find suitable memory type.");
        }

        /// <summary>Empty texture suitable as a swapchain region copy destination.</summary>
        public static VulkanTexture CreateEmptyCopyTarget(VulkanRTContext ctx, uint width, uint height, Format format)
        {
            var tex = new VulkanTexture();
            tex._ctx = ctx;
            tex._width = width;
            tex._height = height;
            tex._mipLevels = 1;
            tex._format = format;

            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Extent = new Extent3D(width, height, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Format = format,
                Tiling = ImageTiling.Optimal,
                InitialLayout = ImageLayout.Undefined,
                Usage = ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.SampledBit,
                SharingMode = SharingMode.Exclusive,
                Samples = SampleCountFlags.Count1Bit
            };

            if (ctx.Vk.CreateImage(ctx.Device, &imageInfo, null, out tex._image) != Result.Success)
                throw new Exception("Failed to create copy-target texture image.");

            MemoryRequirements memReqs;
            ctx.Vk.GetImageMemoryRequirements(ctx.Device, tex._image, out memReqs);

            // Reuse memory from a freed texture of the same size when possible; allocate otherwise.
            uint memoryType = tex.FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit);
            if (!VulkanImageMemoryPool.TryRent(ctx, memReqs.Size, memoryType, out tex._memory))
            {
                var allocInfo = new MemoryAllocateInfo
                {
                    SType = StructureType.MemoryAllocateInfo,
                    AllocationSize = memReqs.Size,
                    MemoryTypeIndex = memoryType
                };

                if (ctx.Vk.AllocateMemory(ctx.Device, &allocInfo, null, out tex._memory) != Result.Success)
                    throw new Exception("Failed to allocate copy-target texture memory.");
            }
            tex._pooledMemory = true;
            tex._memoryTypeIndex = memoryType;

            tex.DeviceMemoryBytes = memReqs.Size;
            tex.TraceImageGpu("CopyTarget", memReqs.Size);
            ctx.Vk.BindImageMemory(ctx.Device, tex._image, tex._memory, 0);

            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = tex._image,
                ViewType = ImageViewType.Type2D,
                Format = format,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };

            if (ctx.Vk.CreateImageView(ctx.Device, &viewInfo, null, out tex._imageView) != Result.Success)
                throw new Exception("Failed to create copy-target texture view.");

            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge,
                AnisotropyEnable = false,
                BorderColor = BorderColor.IntOpaqueBlack,
                UnnormalizedCoordinates = false,
                CompareEnable = false,
                CompareOp = CompareOp.Always,
                MipmapMode = SamplerMipmapMode.Nearest,
                MipLodBias = 0.0f,
                MinLod = 0.0f,
                MaxLod = 1.0f
            };

            if (ctx.Vk.CreateSampler(ctx.Device, &samplerInfo, null, out tex._sampler) != Result.Success)
                throw new Exception("Failed to create copy-target texture sampler.");

            tex.CachedLayout = ImageLayout.Undefined;
            return tex;
        }

        /// <summary>Empty texture usable as a color attachment and as a sampled UI blur source.</summary>
        public static VulkanTexture CreateEmptyColorTarget(VulkanRTContext ctx, uint width, uint height, Format format)
        {
            var tex = new VulkanTexture();
            tex._ctx = ctx;
            tex._width = width;
            tex._height = height;
            tex._mipLevels = 1;
            tex._format = format;

            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Extent = new Extent3D(width, height, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Format = format,
                Tiling = ImageTiling.Optimal,
                InitialLayout = ImageLayout.Undefined,
                Usage = ImageUsageFlags.ColorAttachmentBit
                    | ImageUsageFlags.SampledBit
                    | ImageUsageFlags.TransferDstBit
                    | ImageUsageFlags.TransferSrcBit,
                SharingMode = SharingMode.Exclusive,
                Samples = SampleCountFlags.Count1Bit
            };

            if (ctx.Vk.CreateImage(ctx.Device, &imageInfo, null, out tex._image) != Result.Success)
                throw new Exception("Failed to create UI color-target texture image.");

            MemoryRequirements memReqs;
            ctx.Vk.GetImageMemoryRequirements(ctx.Device, tex._image, out memReqs);

            // Reuse memory from a freed texture of the same size when possible; allocate otherwise.
            uint memoryType = tex.FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit);
            if (!VulkanImageMemoryPool.TryRent(ctx, memReqs.Size, memoryType, out tex._memory))
            {
                var allocInfo = new MemoryAllocateInfo
                {
                    SType = StructureType.MemoryAllocateInfo,
                    AllocationSize = memReqs.Size,
                    MemoryTypeIndex = memoryType
                };

                if (ctx.Vk.AllocateMemory(ctx.Device, &allocInfo, null, out tex._memory) != Result.Success)
                    throw new Exception("Failed to allocate UI color-target texture memory.");
            }
            tex._pooledMemory = true;
            tex._memoryTypeIndex = memoryType;

            tex.DeviceMemoryBytes = memReqs.Size;
            tex.TraceImageGpu("ColorTarget", memReqs.Size);
            ctx.Vk.BindImageMemory(ctx.Device, tex._image, tex._memory, 0);

            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = tex._image,
                ViewType = ImageViewType.Type2D,
                Format = format,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };

            if (ctx.Vk.CreateImageView(ctx.Device, &viewInfo, null, out tex._imageView) != Result.Success)
                throw new Exception("Failed to create UI color-target texture view.");

            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge,
                AnisotropyEnable = false,
                BorderColor = BorderColor.IntOpaqueBlack,
                UnnormalizedCoordinates = false,
                CompareEnable = false,
                CompareOp = CompareOp.Always,
                MipmapMode = SamplerMipmapMode.Linear,
                MipLodBias = 0.0f,
                MinLod = 0.0f,
                MaxLod = 1.0f
            };

            if (ctx.Vk.CreateSampler(ctx.Device, &samplerInfo, null, out tex._sampler) != Result.Success)
                throw new Exception("Failed to create UI color-target texture sampler.");

            tex.CachedLayout = ImageLayout.Undefined;
            tex.PreferredLayout = ImageLayout.ShaderReadOnlyOptimal;
            return tex;
        }

        private string? _gpuTraceKey;

        /// <summary>Records this image's device memory in the GPU ledger (unique row, cleared on Dispose).</summary>
        private void TraceImageGpu(string kind, ulong bytes)
        {
            try
            {
                _gpuTraceKey = Virtual3D.Core.ResourceLoadTrace.NoteGpuResource($"img.{kind}", (long)bytes, "DeviceLocal");
            }
            catch { /* ignore */ }
        }

        public void Dispose()
        {
            if (IsWrapper) return;

            try
            {
                if (!string.IsNullOrEmpty(_gpuTraceKey))
                    Virtual3D.Core.ResourceLoadTrace.ClearGpuResourceKey(_gpuTraceKey);
            }
            catch { /* ignore */ }
            _gpuTraceKey = null;

            FreeCachedDescriptorSets();

            if (_sampler.Handle != 0)
            {
                _ctx.Vk.DestroySampler(_ctx.Device, _sampler, null);
                _sampler = default;
            }
            if (_imageView.Handle != 0)
            {
                _ctx.Vk.DestroyImageView(_ctx.Device, _imageView, null);
                _imageView = default;
            }
            if (_image.Handle != 0)
            {
                _ctx.Vk.DestroyImage(_ctx.Device, _image, null);
                _image = default;
            }
            if (_memory.Handle != 0)
            {
                if (_pooledMemory)
                    VulkanImageMemoryPool.Return(_ctx, _memory, DeviceMemoryBytes, _memoryTypeIndex);
                else
                    _ctx.Vk.FreeMemory(_ctx.Device, _memory, null);
                _memory = default;
            }
        }
    }
}
