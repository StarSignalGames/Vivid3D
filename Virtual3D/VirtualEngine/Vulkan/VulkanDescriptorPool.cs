using System;
using System.Collections.Generic;
using Silk.NET.Vulkan;

namespace Virtual3D.Vulkan
{
    public unsafe class VulkanDescriptorPool : IDisposable
    {
        private readonly Draw.VulkanRTContext _ctx;
        private readonly object _gate = new();
        private readonly List<PoolBucket> _buckets = new();
        private uint _nextBucketCapacity;
        private readonly uint _descriptorsPerSet;

        private sealed class PoolBucket
        {
            public DescriptorPool Pool;
            public uint Capacity;
            public uint Allocated;
        }

        /// <summary>Handle of the newest bucket — used as the cache key for freshly allocated sets.</summary>
        public DescriptorPool Handle
        {
            get
            {
                lock (_gate)
                    return _buckets.Count > 0 ? _buckets[^1].Pool : default;
            }
        }

        /// <param name="descriptorsPerSet">
        /// Combined-image-sampler bindings per allocated set (e.g. 3 for YUV video).
        /// Pool descriptor counts are sized as <c>maxSets * descriptorsPerSet</c>.
        /// </param>
        public VulkanDescriptorPool(Draw.VulkanRTContext ctx, uint maxSets = 8192, uint descriptorsPerSet = 1)
        {
            _ctx = ctx;
            _descriptorsPerSet = Math.Max(1u, descriptorsPerSet);
            _nextBucketCapacity = Math.Max(256u, maxSets);
            AddBucket(_nextBucketCapacity);
        }

        public DescriptorSet Allocate(DescriptorSetLayout layout)
        {
            if (TryAllocateFromExisting(layout, out DescriptorSet set))
                return set;

            // Append a larger bucket instead of resetting — keeps in-flight sets valid.
            uint next = _nextBucketCapacity < 65536u
                ? Math.Min(_nextBucketCapacity * 2u, 65536u)
                : _nextBucketCapacity + 8192u;
            Console.WriteLine($"[VulkanDescriptorPool] Draw2D pool exhausted — adding bucket ({next} sets).");
            AddBucket(next);
            _nextBucketCapacity = next;

            if (TryAllocateFromExisting(layout, out set))
                return set;

            throw new Exception("Failed to allocate descriptor set.");
        }

        public void Free(DescriptorSet set, ulong poolHandle)
        {
            if (set.Handle == 0 || poolHandle == 0)
                return;

            lock (_gate)
            {
                for (int i = 0; i < _buckets.Count; i++)
                {
                    var bucket = _buckets[i];
                    if (bucket.Pool.Handle != poolHandle)
                        continue;

                    var local = set;
                    _ctx.Vk.FreeDescriptorSets(_ctx.Device, bucket.Pool, 1, &local);
                    if (bucket.Allocated > 0)
                        bucket.Allocated--;
                    return;
                }
            }
        }

        /// <summary>Free a set allocated from the current (newest) bucket.</summary>
        public void Free(DescriptorSet set) => Free(set, Handle.Handle);

        public void UpdateImage(DescriptorSet set, ImageView view, Sampler sampler, ImageLayout layout = ImageLayout.ShaderReadOnlyOptimal)
        {
            var imageInfo = new DescriptorImageInfo
            {
                ImageLayout = layout,
                ImageView = view,
                Sampler = sampler
            };

            var writeInfo = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = 0,
                DstArrayElement = 0,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                PImageInfo = &imageInfo
            };

            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 1, &writeInfo, 0, null);
        }

        public void UpdateImages(DescriptorSet set, ImageView[] views, Sampler[] samplers, ImageLayout[] layouts)
        {
            int count = views.Length;
            var imageInfos = stackalloc DescriptorImageInfo[count];
            var writeInfos = stackalloc WriteDescriptorSet[count];

            for (int i = 0; i < count; i++)
            {
                imageInfos[i] = new DescriptorImageInfo
                {
                    ImageLayout = layouts[i],
                    ImageView = views[i],
                    Sampler = samplers[i]
                };

                writeInfos[i] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = set,
                    DstBinding = (uint)i,
                    DstArrayElement = 0,
                    DescriptorType = DescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    PImageInfo = &imageInfos[i]
                };
            }

            _ctx.Vk.UpdateDescriptorSets(_ctx.Device, (uint)count, writeInfos, 0, null);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                foreach (var bucket in _buckets)
                {
                    if (bucket.Pool.Handle != 0)
                        _ctx.Vk.DestroyDescriptorPool(_ctx.Device, bucket.Pool, null);
                }
                _buckets.Clear();
            }
        }

        private bool TryAllocateFromExisting(DescriptorSetLayout layout, out DescriptorSet set)
        {
            set = default;
            lock (_gate)
            {
                if (_buckets.Count == 0)
                    return false;

                // Always allocate from the newest bucket so the public Handle matches the set's pool.
                var bucket = _buckets[^1];
                if (bucket.Allocated >= bucket.Capacity)
                    return false;

                var allocInfo = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = bucket.Pool,
                    DescriptorSetCount = 1,
                    PSetLayouts = &layout
                };

                Result res = _ctx.Vk.AllocateDescriptorSets(_ctx.Device, &allocInfo, out set);
                if (res == Result.Success && set.Handle != 0)
                {
                    bucket.Allocated++;
                    return true;
                }

                set = default;
                return false;
            }
        }

        private void AddBucket(uint capacity)
        {
            var poolSize = new DescriptorPoolSize
            {
                Type = DescriptorType.CombinedImageSampler,
                DescriptorCount = capacity * _descriptorsPerSet
            };

            var poolInfo = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                PoolSizeCount = 1,
                PPoolSizes = &poolSize,
                MaxSets = capacity,
                Flags = DescriptorPoolCreateFlags.FreeDescriptorSetBit
            };

            if (_ctx.Vk.CreateDescriptorPool(_ctx.Device, &poolInfo, null, out var pool) != Result.Success)
                throw new Exception("Failed to create descriptor pool.");

            lock (_gate)
            {
                _buckets.Add(new PoolBucket
                {
                    Pool = pool,
                    Capacity = capacity,
                    Allocated = 0
                });
            }
        }
    }
}
