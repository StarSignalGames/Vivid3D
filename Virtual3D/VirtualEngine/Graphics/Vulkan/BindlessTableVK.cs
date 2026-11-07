using System;
using System.Collections.Generic;
using Silk.NET.Vulkan;
using Virtual3D.Vulkan;

namespace Virtual3D.Graphics.Vulkan
{
    /// <summary>
    /// One bindless descriptor array shared by every Vulkan 2D draw. A texture takes a fixed slot the first
    /// time it is drawn and vertices carry that slot, so one batch can mix textures without rebinding.
    /// Each slot holds the texture's own image view, sampler and layout, so sampling matches a direct bind.
    /// Slot 0 is reserved for the white texture (fallback when the table is full).
    /// </summary>
    public unsafe sealed class BindlessTableVK : IDisposable
    {
        /// <summary>Slots in the shared array. Overflow falls back to slot 0.</summary>
        public const uint Capacity = 16384;

        private readonly Virtual3D.Draw.VulkanRTContext _ctx;
        private readonly Dictionary<object, uint> _slots = new(ReferenceEqualityComparer.Instance);
        private readonly List<object> _retained = new();
        private Silk.NET.Vulkan.DescriptorSetLayout _layout;
        private Silk.NET.Vulkan.DescriptorPool _pool;
        private Silk.NET.Vulkan.DescriptorSet _set;
        private uint _next = 1;
        private readonly uint _capacity;
        private bool _overflowLogged;
        private bool _disposed;

        /// <summary>Layout of the shared set (set 0 for bindless 2D pipelines).</summary>
        public Silk.NET.Vulkan.DescriptorSetLayout Layout => _layout;

        /// <summary>True when the layout, pool and shared set were all created.</summary>
        public bool IsCreated => _layout.Handle != 0 && _pool.Handle != 0 && _set.Handle != 0;

        /// <summary>The single shared descriptor set holding every slot.</summary>
        public Silk.NET.Vulkan.DescriptorSet Set => _set;

        /// <param name="capacity">Number of slots (default <see cref="Capacity"/>). Smaller values let tests reach overflow cheaply.</param>
        public BindlessTableVK(Virtual3D.Draw.VulkanRTContext ctx, uint capacity = Capacity)
        {
            _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
            if (capacity < 2)
                throw new ArgumentOutOfRangeException(nameof(capacity), "A table needs at least two slots (slot 0 is reserved).");
            _capacity = capacity;

            var binding = new DescriptorSetLayoutBinding
            {
                Binding = 0,
                DescriptorType = Silk.NET.Vulkan.DescriptorType.CombinedImageSampler,
                DescriptorCount = _capacity,
                StageFlags = ShaderStageFlags.FragmentBit
            };
            var bindingFlags = DescriptorBindingFlags.UpdateAfterBindBit | DescriptorBindingFlags.PartiallyBoundBit;
            var flagsInfo = new DescriptorSetLayoutBindingFlagsCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutBindingFlagsCreateInfo,
                BindingCount = 1,
                PBindingFlags = &bindingFlags
            };
            var layoutInfo = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                PNext = &flagsInfo,
                Flags = DescriptorSetLayoutCreateFlags.UpdateAfterBindPoolBit,
                BindingCount = 1,
                PBindings = &binding
            };
            if (_ctx.Vk.CreateDescriptorSetLayout(_ctx.Device, &layoutInfo, null, out _layout) != Result.Success)
                throw new InvalidOperationException("Failed to create bindless 2D descriptor set layout.");

            var poolSize = new Silk.NET.Vulkan.DescriptorPoolSize
            {
                Type = Silk.NET.Vulkan.DescriptorType.CombinedImageSampler,
                DescriptorCount = _capacity
            };
            var poolInfo = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                Flags = DescriptorPoolCreateFlags.UpdateAfterBindBit,
                MaxSets = 1,
                PoolSizeCount = 1,
                PPoolSizes = &poolSize
            };
            if (_ctx.Vk.CreateDescriptorPool(_ctx.Device, &poolInfo, null, out _pool) != Result.Success)
                throw new InvalidOperationException("Failed to create bindless 2D descriptor pool.");

            var layoutHandle = _layout;
            var allocInfo = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _pool,
                DescriptorSetCount = 1,
                PSetLayouts = &layoutHandle
            };
            if (_ctx.Vk.AllocateDescriptorSets(_ctx.Device, &allocInfo, out _set) != Result.Success)
                throw new InvalidOperationException("Failed to allocate bindless 2D descriptor set.");
        }

        /// <summary>
        /// Slot for <paramref name="texture"/>, assigning and writing one on first use. The texture is kept
        /// alive for as long as its slot is in use, so a slot never points at a freed image.
        /// </summary>
        public uint GetOrAddSlot(VulkanTexture texture)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(BindlessTableVK));
            if (_slots.TryGetValue(texture, out uint existing))
                return existing;
            if (_next >= _capacity)
            {
                if (!_overflowLogged)
                {
                    _overflowLogged = true;
                    Console.WriteLine($"[Bindless] {_capacity} texture slots exhausted; further textures draw from slot 0 (white).");
                }
                return 0;
            }

            uint slot = _next++;
            WriteSlot(slot, texture);
            _slots[texture] = slot;
            _retained.Add(texture);
            return slot;
        }

        private void WriteSlot(uint slot, VulkanTexture texture)
        {
            var imageInfo = new DescriptorImageInfo
            {
                ImageLayout = texture.PreferredLayout,
                ImageView = texture.ImageView,
                Sampler = texture.Sampler
            };
            var write = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = _set,
                DstBinding = 0,
                DstArrayElement = slot,
                DescriptorType = Silk.NET.Vulkan.DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                PImageInfo = &imageInfo
            };
            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 1, &write, 0, null);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (_pool.Handle != 0) _ctx.Vk.DestroyDescriptorPool(_ctx.Device, _pool, null);
            if (_layout.Handle != 0) _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, _layout, null);
            _pool = default;
            _layout = default;
            _set = default;
            _slots.Clear();
            _retained.Clear();
        }
    }
}
