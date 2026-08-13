using System;
using Silk.NET.Vulkan;

namespace Virtual3D.Draw
{
    public unsafe class VulkanBuffer : IDisposable
    {
        private Vk _vk;
        private Device _device;
        private Silk.NET.Vulkan.Buffer _buffer;
        private DeviceMemory _memory;
        private ulong _size;
        private void* _mappedData;
        public void* MappedData => _mappedData;

        public Silk.NET.Vulkan.Buffer Buffer => _buffer;
        public DeviceMemory Memory => _memory;
        public ulong Size => _size;

        public VulkanBuffer(Vk vk, Device device, PhysicalDevice physicalDevice, ulong size, BufferUsageFlags usage, MemoryPropertyFlags properties)
        {
            _vk = vk;
            _device = device;
            _size = size;

            var ctx = VulkanRTManager.Current?.Context;
            bool isConcurrent = ctx != null && ctx.QueueFamilyIndex != ctx.ComputeQueueFamilyIndex;
            uint* queueFamilyIndices = stackalloc uint[2];
            if (isConcurrent)
            {
                queueFamilyIndices[0] = ctx.QueueFamilyIndex;
                queueFamilyIndices[1] = ctx.ComputeQueueFamilyIndex;
            }

            var bufferInfo = new BufferCreateInfo
            {
                SType = StructureType.BufferCreateInfo,
                Size = size,
                Usage = usage,
                SharingMode = isConcurrent ? SharingMode.Concurrent : SharingMode.Exclusive,
                QueueFamilyIndexCount = isConcurrent ? 2u : 0u,
                PQueueFamilyIndices = isConcurrent ? queueFamilyIndices : null
            };

            if (_vk.CreateBuffer(_device, &bufferInfo, null, out _buffer) != Result.Success)
            {
                throw new Exception("Failed to create Vulkan buffer.");
            }

            MemoryRequirements memReqs;
            _vk.GetBufferMemoryRequirements(_device, _buffer, out memReqs);

            var allocInfo = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = memReqs.Size,
                MemoryTypeIndex = FindMemoryType(physicalDevice, memReqs.MemoryTypeBits, properties)
            };

            var flagsInfo = new MemoryAllocateFlagsInfo
            {
                SType = StructureType.MemoryAllocateFlagsInfo,
                Flags = MemoryAllocateFlags.MemoryAllocateDeviceAddressBit
            };

            // If we need device address (for RT), we need to chain the allocate info
            if (usage.HasFlag(BufferUsageFlags.ShaderDeviceAddressBit))
            {
                allocInfo.PNext = &flagsInfo;
            }

            if (_vk.AllocateMemory(_device, &allocInfo, null, out _memory) != Result.Success)
            {
                throw new Exception("Failed to allocate Vulkan buffer memory.");
            }

            _vk.BindBufferMemory(_device, _buffer, _memory, 0);

            if (properties.HasFlag(MemoryPropertyFlags.HostVisibleBit))
            {
                void* pData;
                _vk.MapMemory(_device, _memory, 0, size, 0, &pData);
                _mappedData = pData;
            }
        }

        public void CopyFrom(void* data, ulong size)
        {
            if (_mappedData == null) throw new Exception("Cannot copy to unmapped buffer.");
            System.Buffer.MemoryCopy(data, _mappedData, size, size);
        }

        public void CopyFromAt(void* data, ulong offset, ulong size)
        {
            if (_mappedData == null) throw new Exception("Cannot copy to unmapped buffer.");
            if (offset + size > _size) throw new ArgumentOutOfRangeException(nameof(offset), "Copy range exceeds buffer size.");
            System.Buffer.MemoryCopy(data, (byte*)_mappedData + offset, size, size);
        }

        public ulong GetDeviceAddress()
        {
            var addressInfo = new BufferDeviceAddressInfo
            {
                SType = StructureType.BufferDeviceAddressInfo,
                Buffer = _buffer
            };
            return _vk.GetBufferDeviceAddress(_device, &addressInfo);
        }

        private uint FindMemoryType(PhysicalDevice physicalDevice, uint typeFilter, MemoryPropertyFlags properties)
        {
            PhysicalDeviceMemoryProperties memProperties;
            _vk.GetPhysicalDeviceMemoryProperties(physicalDevice, out memProperties);

            for (uint i = 0; i < memProperties.MemoryTypeCount; i++)
            {
                if ((typeFilter & (1 << (int)i)) != 0 && (memProperties.MemoryTypes[(int)i].PropertyFlags & properties) == properties)
                {
                    return i;
                }
            }

            throw new Exception("Failed to find suitable memory type.");
        }

        public void Dispose()
        {
            if (_mappedData != null) _vk.UnmapMemory(_device, _memory);
            _vk.DestroyBuffer(_device, _buffer, null);
            _vk.FreeMemory(_device, _memory, null);
        }
    }
}
