using System;

namespace Virtual3D.Graphics
{
    /// <summary>
    /// Abstract GPU texture (2D / 3D / cube) for sampling, storage, or attachments.
    /// </summary>
    public abstract unsafe class Texture : IDisposable
    {
        /// <summary>Raw native image / resource handle (VkImage / ID3D12Resource*).</summary>
        public abstract nint NativeHandle { get; }

        /// <summary>Default full-resource view handle (VkImageView / SRV/RTV ptr).</summary>
        public abstract nint NativeViewHandle { get; }

        public abstract uint Width { get; }
        public abstract uint Height { get; }
        public abstract uint Depth { get; }
        public abstract uint MipLevels { get; }
        public abstract GPUFormat Format { get; }
        public abstract TextureUsage Usage { get; }
        public abstract TextureDimension Dimension { get; }

        /// <summary>Stable id for caching / FFI.</summary>
        public abstract ulong Id { get; }

        /// <summary>Default view covering all mips/layers.</summary>
        public abstract TextureView DefaultView { get; }

        /// <summary>
        /// Shader-visible sampled view. For depth textures that also have a DSV default view,
        /// this is the SRV used when binding as a CombinedImageSampler.
        /// </summary>
        public virtual TextureView SampledView => DefaultView;

        /// <summary>
        /// UAV / storage-image view when the texture was created with <see cref="TextureUsage.Storage"/>.
        /// Falls back to <see cref="DefaultView"/> on backends that share one view.
        /// </summary>
        public virtual TextureView StorageView => DefaultView;

        /// <summary>
        /// Upload tightly packed RGBA8 pixels (2D only). Length must be Width*Height*4.
        /// </summary>
        public abstract void UploadRGBA8(ReadOnlySpan<byte> pixels);

        /// <summary>
        /// Upload tightly packed RGBA32F pixels (2D only). Length must be Width*Height*4 floats.
        /// </summary>
        public virtual void UploadFloatRGBA(ReadOnlySpan<float> pixels)
            => throw new NotSupportedException($"{GetType().Name} does not support float texture uploads.");

        public abstract void Dispose();
    }
}
