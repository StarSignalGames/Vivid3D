using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Graphics.Vulkan
{
    public unsafe sealed class TextureViewVK : TextureView
    {
        private readonly GraphicsAPIVK _api;
        private readonly TextureVK _texture;
        internal ImageView Handle;
        private readonly bool _ownsHandle;
        public override nint NativeHandle => (nint)(long)Handle.Handle;
        public override Texture Texture => _texture;
        public override GPUFormat Format { get; }

        internal TextureViewVK(GraphicsAPIVK api, TextureVK texture, in TextureViewDesc desc, ImageView existing = default)
        {
            _api = api; _texture = texture; Format = desc.Format == GPUFormat.Undefined ? texture.Format : desc.Format;
            if (existing.Handle != 0) { Handle = existing; return; }
            _ownsHandle = true;
            var range = new ImageSubresourceRange {
                AspectMask = desc.DepthAspect ? ImageAspectFlags.DepthBit : VulkanConversions.AspectFor(Format),
                BaseMipLevel = desc.BaseMipLevel, LevelCount = desc.MipCount == 0 ? texture.MipLevels : desc.MipCount,
                BaseArrayLayer = desc.BaseArrayLayer, LayerCount = desc.LayerCount == 0 ? 1u : desc.LayerCount };
            var info = new ImageViewCreateInfo { SType = StructureType.ImageViewCreateInfo, Image = texture.VkImage,
                ViewType = texture.Dimension == TextureDimension.Cube ? ImageViewType.TypeCube : texture.Dimension == TextureDimension.Tex3D ? ImageViewType.Type3D : ImageViewType.Type2D,
                Format = VulkanConversions.ToVk(Format), SubresourceRange = range };
            if (_api.Context.Vk.CreateImageView(_api.Context.Device, &info, null, out Handle) != Result.Success)
                throw new InvalidOperationException("Failed to create Vulkan image view.");
        }
        public override void Dispose() { if (_ownsHandle && Handle.Handle != 0) _api.Context.Vk.DestroyImageView(_api.Context.Device, Handle, null); Handle = default; }
    }
}
