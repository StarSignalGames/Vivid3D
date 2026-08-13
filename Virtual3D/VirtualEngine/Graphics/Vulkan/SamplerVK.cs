using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Graphics.Vulkan
{
    public unsafe sealed class SamplerVK : Sampler
    {
        private readonly Virtual3D.Draw.VulkanRTContext _context;
        internal Silk.NET.Vulkan.Sampler Handle;
        public override nint NativeHandle => (nint)(long)Handle.Handle;

        private readonly bool _ownsHandle;

        internal SamplerVK(Virtual3D.Draw.VulkanRTContext context, in SamplerDesc desc)
        {
            _context = context;
            _ownsHandle = true;
            var info = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = VulkanConversions.ToVkFilter(desc.MagFilter),
                MinFilter = VulkanConversions.ToVkFilter(desc.MinFilter),
                MipmapMode = desc.MipFilter == FilterMode.Nearest ? SamplerMipmapMode.Nearest : SamplerMipmapMode.Linear,
                AddressModeU = VulkanConversions.ToVk(desc.AddressU),
                AddressModeV = VulkanConversions.ToVk(desc.AddressV),
                AddressModeW = VulkanConversions.ToVk(desc.AddressW),
                AnisotropyEnable = desc.MaxAnisotropy > 1f,
                MaxAnisotropy = Math.Max(1f, desc.MaxAnisotropy),
                CompareEnable = desc.CompareEnable,
                CompareOp = VulkanConversions.ToVk(desc.CompareOp),
                MinLod = desc.MinLod,
                MaxLod = desc.MaxLod
            };
            if (_context.Vk.CreateSampler(_context.Device, &info, null, out Handle) != Result.Success)
                throw new InvalidOperationException("Failed to create Vulkan sampler.");
        }

        internal SamplerVK(Virtual3D.Draw.VulkanRTContext context, Silk.NET.Vulkan.Sampler existing, bool ownsHandle = false)
        {
            _context = context;
            Handle = existing;
            _ownsHandle = ownsHandle;
        }

        internal static SamplerVK WrapExisting(Virtual3D.Draw.VulkanRTContext context, Silk.NET.Vulkan.Sampler existing)
            => new(context, existing, ownsHandle: false);

        public override void Dispose()
        {
            if (_ownsHandle && Handle.Handle != 0) _context.Vk.DestroySampler(_context.Device, Handle, null);
            Handle = default;
        }
    }
}
