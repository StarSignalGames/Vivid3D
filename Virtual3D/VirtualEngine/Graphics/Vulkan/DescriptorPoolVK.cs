using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Graphics.Vulkan
{
    public unsafe sealed class DescriptorPoolVK : DescriptorPool
    {
        private readonly Virtual3D.Draw.VulkanRTContext _context;
        internal Silk.NET.Vulkan.DescriptorPool Handle;
        public override nint NativeHandle => (nint)(long)Handle.Handle;
        internal DescriptorPoolVK(Virtual3D.Draw.VulkanRTContext context, in DescriptorPoolDesc desc)
        {
            _context = context;
            var sizes = desc.PoolSizes ?? Array.Empty<DescriptorPoolSize>();
            var native = stackalloc Silk.NET.Vulkan.DescriptorPoolSize[sizes.Length];
            for (int i = 0; i < sizes.Length; i++) native[i] = new Silk.NET.Vulkan.DescriptorPoolSize { Type = VulkanConversions.ToVkDescriptor(sizes[i].Type), DescriptorCount = sizes[i].Count };
            DescriptorPoolCreateFlags flags = 0;
            if (desc.FreeIndividualSets) flags |= DescriptorPoolCreateFlags.FreeDescriptorSetBit;
            if (desc.UpdateAfterBind) flags |= DescriptorPoolCreateFlags.UpdateAfterBindBit;
            var info = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                MaxSets = Math.Max(1u, desc.MaxSets),
                PoolSizeCount = (uint)sizes.Length,
                PPoolSizes = native,
                Flags = flags
            };
            if (_context.Vk.CreateDescriptorPool(_context.Device, &info, null, out Handle) != Result.Success)
                throw new InvalidOperationException("Failed to create Vulkan descriptor pool.");
        }
        public override DescriptorSet Allocate(DescriptorSetLayout layout)
        {
            if (layout is not DescriptorSetLayoutVK vkLayout) throw new ArgumentException("Layout must be Vulkan.", nameof(layout));
            var handle = vkLayout.Handle;
            var info = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = Handle, DescriptorSetCount = 1, PSetLayouts = &handle };
            if (_context.Vk.AllocateDescriptorSets(_context.Device, &info, out var set) != Result.Success) throw new InvalidOperationException("Failed to allocate Vulkan descriptor set.");
            return new DescriptorSetVK(set);
        }
        public override void Dispose() { if (Handle.Handle != 0) _context.Vk.DestroyDescriptorPool(_context.Device, Handle, null); Handle = default; }
    }
}
