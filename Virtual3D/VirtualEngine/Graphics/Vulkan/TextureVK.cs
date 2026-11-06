using System;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Graphics.Vulkan
{
    /// <summary>
    /// Vulkan texture wrapping <see cref="VulkanTexture"/> with Draw2D descriptor caching.
    /// </summary>
    public unsafe sealed class TextureVK : Texture
    {
        private readonly GraphicsAPIVK _api;
        private VulkanTexture? _texture;
        private readonly uint _width;
        private readonly uint _height;
        private readonly uint _depth;
        private readonly uint _mipLevels;
        private readonly GPUFormat _format;
        private readonly TextureUsage _usage;
        private readonly TextureDimension _dimension;
        private TextureViewVK? _defaultView;
        private bool _disposed;

        public override nint NativeHandle => _texture != null ? (nint)(long)_texture.Handle.Handle : 0;
        public override nint NativeViewHandle => _texture != null ? (nint)(long)_texture.ImageView.Handle : 0;
        internal VulkanTexture? VkTexture => _texture;
        public override uint Width => _width;
        public override uint Height => _height;
        public override uint Depth => _depth;
        public override uint MipLevels => _mipLevels;
        public override GPUFormat Format => _format;
        public override TextureUsage Usage => _usage;
        public override TextureDimension Dimension => _dimension;
        public override ulong Id => (ulong)(nint)NativeHandle;
        public override TextureView DefaultView => _defaultView ??= new TextureViewVK(_api, this, new TextureViewDesc { Format = _format, MipCount = _mipLevels, LayerCount = 1 }, _texture!.ImageView);

        internal VulkanTexture Inner => _texture!;
        internal Image VkImage => _texture!.Handle;

        /// <summary>
        /// Adapts an engine-owned Vulkan texture for HAL binding without taking ownership.
        /// </summary>
        internal static TextureVK WrapExisting(GraphicsAPIVK api, VulkanTexture tex)
        {
            if (api == null) throw new ArgumentNullException(nameof(api));
            if (tex == null) throw new ArgumentNullException(nameof(tex));

            tex.IsWrapper = true;
            return new TextureVK(api, tex);
        }

        /// <summary>
        /// Non-owning wrap of a raw Vulkan image/view pair (GBuffer / post targets).
        /// </summary>
        internal static TextureVK WrapRaw(
            GraphicsAPIVK api,
            Image image,
            ImageView view,
            uint width,
            uint height,
            Format format,
            uint mipLevels = 1,
            TextureUsage usage = TextureUsage.Sampled | TextureUsage.ColorAttachment,
            bool depthAspect = false)
        {
            if (api == null) throw new ArgumentNullException(nameof(api));
            var wrap = new VulkanTexture(api.Context, width, height, image, view, default, format);
            wrap.IsWrapper = true;
            return new TextureVK(api, wrap, Math.Max(1u, mipLevels), usage, depthAspect);
        }

        private TextureVK(GraphicsAPIVK api, VulkanTexture texture)
            : this(api, texture, Math.Max(1u, texture.MipLevels), TextureUsage.Sampled, depthAspect: false)
        {
        }

        private TextureVK(GraphicsAPIVK api, VulkanTexture texture, uint mipLevels, TextureUsage usage, bool depthAspect)
        {
            _api = api;
            _texture = texture;
            _width = texture.Width;
            _height = texture.Height;
            _depth = 1;
            _mipLevels = mipLevels;
            _format = VulkanConversions.FromVk(texture.Format);
            _usage = usage;
            _dimension = TextureDimension.Tex2D;
            _defaultView = new TextureViewVK(api, this,
                new TextureViewDesc { Format = _format, MipCount = _mipLevels, LayerCount = 1, DepthAspect = depthAspect },
                texture.ImageView);
        }

        internal TextureVK(GraphicsAPIVK api, uint width, uint height)
        {
            if (width == 0 || height == 0)
                throw new ArgumentOutOfRangeException(nameof(width));

            _api = api;
            _width = width;
            _height = height;
            _depth = 1;
            _mipLevels = 1;
            _format = GPUFormat.R8G8B8A8Unorm;
            _usage = TextureUsage.Sampled | TextureUsage.TransferDst;
            _dimension = TextureDimension.Tex2D;

            // Create with opaque white; UploadRGBA8 replaces contents.
            byte[] initial = new byte[width * height * 4];
            for (int i = 0; i < initial.Length; i += 4)
            {
                initial[i] = 255;
                initial[i + 1] = 255;
                initial[i + 2] = 255;
                initial[i + 3] = 255;
            }

            _texture = new VulkanTexture(api.Context, api.Transfer, width, height, initial, generateMipmaps: false, Silk.NET.Vulkan.Format.R8G8B8A8Unorm);
            _texture.CachedLayout = ImageLayout.ShaderReadOnlyOptimal;
            _texture.PreferredLayout = ImageLayout.ShaderReadOnlyOptimal;
        }

        internal TextureVK(GraphicsAPIVK api, in TextureDesc desc)
        {
            if (desc.Width == 0 || desc.Height == 0 || desc.Format == GPUFormat.Undefined)
                throw new ArgumentException("Texture dimensions and format must be specified.", nameof(desc));
            if (desc.Dimension is not (TextureDimension.Tex2D or TextureDimension.Tex3D))
                throw new NotSupportedException("TextureVK supports 2D and 3D textures; cube creation is not implemented.");

            _api = api;
            _width = desc.Width;
            _height = desc.Height;
            _depth = desc.Dimension == TextureDimension.Tex3D ? Math.Max(1u, desc.Depth) : 1;
            _mipLevels = Math.Max(1u, desc.MipLevels);
            _format = desc.Format;
            _usage = desc.Usage;
            _dimension = desc.Dimension;

            var format = VulkanConversions.ToVk(_format);
            if (format == Silk.NET.Vulkan.Format.Undefined)
                throw new NotSupportedException($"Vulkan does not support {_format}.");
            var usage = VulkanConversions.ToVk(_usage);
            if (usage == 0)
                throw new ArgumentException("Texture usage must be specified.", nameof(desc));

            bool concurrent = api.Context.QueueFamilyIndex != api.Context.ComputeQueueFamilyIndex;
            uint* queueFamilies = stackalloc uint[2];
            if (concurrent)
            {
                queueFamilies[0] = api.Context.QueueFamilyIndex;
                queueFamilies[1] = api.Context.ComputeQueueFamilyIndex;
            }
            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = _dimension == TextureDimension.Tex3D ? ImageType.Type3D : ImageType.Type2D,
                Format = format,
                Extent = new Extent3D(_width, _height, _depth),
                MipLevels = _mipLevels,
                ArrayLayers = 1,
                Samples = VulkanConversions.ToVkSampleCount(desc.SampleCount > 0 ? desc.SampleCount : 1),
                Tiling = ImageTiling.Optimal,
                Usage = usage,
                SharingMode = concurrent ? SharingMode.Concurrent : SharingMode.Exclusive,
                QueueFamilyIndexCount = concurrent ? 2u : 0u,
                PQueueFamilyIndices = concurrent ? queueFamilies : null,
                InitialLayout = ImageLayout.Undefined
            };
            if (api.Context.Vk.CreateImage(api.Context.Device, &imageInfo, null, out var image) != Result.Success)
                throw new InvalidOperationException("Failed to create Vulkan image.");
            api.Context.Vk.GetImageMemoryRequirements(api.Context.Device, image, out var requirements);
            var allocation = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = requirements.Size,
                MemoryTypeIndex = api.Context.FindMemoryType(requirements.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            if (api.Context.Vk.AllocateMemory(api.Context.Device, &allocation, null, out var memory) != Result.Success)
            {
                api.Context.Vk.DestroyImage(api.Context.Device, image, null);
                throw new InvalidOperationException("Failed to allocate Vulkan image memory.");
            }
            api.Context.Vk.BindImageMemory(api.Context.Device, image, memory, 0);

            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = _dimension == TextureDimension.Tex3D ? ImageViewType.Type3D : ImageViewType.Type2D,
                Format = format,
                SubresourceRange = new ImageSubresourceRange(VulkanConversions.AspectFor(_format), 0, _mipLevels, 0, 1)
            };
            if (api.Context.Vk.CreateImageView(api.Context.Device, &viewInfo, null, out var view) != Result.Success)
            {
                api.Context.Vk.FreeMemory(api.Context.Device, memory, null);
                api.Context.Vk.DestroyImage(api.Context.Device, image, null);
                throw new InvalidOperationException("Failed to create Vulkan image view.");
            }
            _texture = new VulkanTexture(api.Context, image, memory, view, _width, _height, _mipLevels, format, false)
            {
                CachedLayout = ImageLayout.Undefined,
                PreferredLayout = (_usage & TextureUsage.DepthStencil) != 0
                    ? ImageLayout.DepthStencilAttachmentOptimal
                    : (_usage & TextureUsage.ColorAttachment) != 0 ? ImageLayout.ColorAttachmentOptimal : ImageLayout.ShaderReadOnlyOptimal
            };
        }

        public override void UploadRGBA8(ReadOnlySpan<byte> pixels)
        {
            ThrowIfDisposed();
            ulong expected = (ulong)_width * _height * 4u;
            if ((ulong)pixels.Length < expected)
                throw new ArgumentException($"Expected at least {expected} bytes of RGBA8 data.", nameof(pixels));

            byte[] copy = pixels.Slice(0, (int)expected).ToArray();
            _texture!.UpdateData(_api.Transfer, copy);
            _texture.CachedLayout = ImageLayout.ShaderReadOnlyOptimal;
        }

        internal Silk.NET.Vulkan.DescriptorSet GetOrCreateDescriptorSet()
        {
            ThrowIfDisposed();
            ulong poolHandle = _api.DescriptorPool.Handle.Handle;
            if (_texture!.GetCachedDescriptorSet(poolHandle, out Silk.NET.Vulkan.DescriptorSet cachedSet) &&
                _texture.CachedLayout == _texture.PreferredLayout &&
                cachedSet.Handle != 0)
            {
                return cachedSet;
            }

            Silk.NET.Vulkan.DescriptorSet set = cachedSet.Handle == 0
                ? _api.DescriptorPool.Allocate(_api.DescriptorSetLayout.Handle)
                : cachedSet;

            _api.DescriptorPool.UpdateImage(set, _texture.ImageView, _texture.Sampler, _texture.PreferredLayout);
            _texture.SetCachedDescriptorSet(poolHandle, set);
            _texture.CachedLayout = _texture.PreferredLayout;
            return set;
        }

        public override void Dispose()
        {
            if (_disposed)
                return;
            if (_texture != null && !_texture.IsWrapper)
                _texture.Dispose();
            _defaultView?.Dispose();
            _texture = null;
            _disposed = true;
            GC.SuppressFinalize(this);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(TextureVK));
        }
    }
}
