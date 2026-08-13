using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Graphics.Vulkan
{
    public unsafe sealed class DescriptorSetLayoutVK : DescriptorSetLayout
    {
        private readonly Virtual3D.Draw.VulkanRTContext _context;
        private readonly bool _ownsHandle;
        internal Silk.NET.Vulkan.DescriptorSetLayout Handle;
        public override nint NativeHandle => (nint)(long)Handle.Handle;

        internal DescriptorSetLayoutVK(Virtual3D.Draw.VulkanRTContext context, ReadOnlySpan<DescriptorBinding> bindings, bool updateAfterBind = false)
        {
            _context = context;
            _ownsHandle = true;
            var native = stackalloc DescriptorSetLayoutBinding[bindings.Length];
            for (int i = 0; i < bindings.Length; i++)
                native[i] = new DescriptorSetLayoutBinding
                {
                    Binding = bindings[i].Binding,
                    DescriptorType = VulkanConversions.ToVkDescriptor(bindings[i].Type),
                    DescriptorCount = Math.Max(1u, bindings[i].Count),
                    StageFlags = VulkanConversions.ToVk(bindings[i].Stages)
                };
            var info = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = (uint)bindings.Length,
                PBindings = native,
                Flags = updateAfterBind ? DescriptorSetLayoutCreateFlags.UpdateAfterBindPoolBit : 0
            };
            if (_context.Vk.CreateDescriptorSetLayout(_context.Device, &info, null, out Handle) != Result.Success)
                throw new InvalidOperationException("Failed to create Vulkan descriptor set layout.");
        }

        internal DescriptorSetLayoutVK(Virtual3D.Draw.VulkanRTContext context, Silk.NET.Vulkan.DescriptorSetLayout existing, bool ownsHandle = false)
        {
            _context = context;
            Handle = existing;
            _ownsHandle = ownsHandle;
        }

        internal static DescriptorSetLayoutVK WrapExisting(Virtual3D.Draw.VulkanRTContext context, Silk.NET.Vulkan.DescriptorSetLayout existing)
            => new(context, existing, ownsHandle: false);

        public override void Dispose()
        {
            if (_ownsHandle && Handle.Handle != 0)
                _context.Vk.DestroyDescriptorSetLayout(_context.Device, Handle, null);
            Handle = default;
        }
    }
}
