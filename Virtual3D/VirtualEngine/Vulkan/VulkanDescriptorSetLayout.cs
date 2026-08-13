using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Vulkan
{
    public unsafe class VulkanDescriptorSetLayout : IDisposable
    {
        private Draw.VulkanRTContext _ctx;
        private DescriptorSetLayout _layout;

        public DescriptorSetLayout Handle => _layout;

        public VulkanDescriptorSetLayout(Draw.VulkanRTContext ctx)
        {
            _ctx = ctx;

            var binding = new DescriptorSetLayoutBinding
            {
                Binding = 0,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                StageFlags = ShaderStageFlags.FragmentBit
            };

            var layoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = 1,
                PBindings = &binding
            };

            if (_ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &layoutInfo, null, out _layout) != Result.Success)
            {
                throw new Exception("Failed to create descriptor set layout.");
            }
        }

        public VulkanDescriptorSetLayout(Draw.VulkanRTContext ctx, uint bindingCount)
        {
            _ctx = ctx;

            var bindings = stackalloc DescriptorSetLayoutBinding[(int)bindingCount];
            for (uint i = 0; i < bindingCount; i++)
            {
                bindings[i] = new DescriptorSetLayoutBinding
                {
                    Binding = i,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = ShaderStageFlags.FragmentBit
                };
            }

            var layoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                BindingCount = bindingCount,
                PBindings = bindings
            };

            if (_ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &layoutInfo, null, out _layout) != Result.Success)
            {
                throw new Exception("Failed to create descriptor set layout.");
            }
        }

        public void Dispose()
        {
            if (_layout.Handle != 0)
            {
                _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _layout, null);
                _layout = default;
            }
        }
    }
}
