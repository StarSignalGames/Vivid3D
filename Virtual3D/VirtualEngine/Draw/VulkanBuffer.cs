using System;
using Silk.NET.Vulkan;
using Virtual3D.Core;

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
        private string? _debugName;
        private string? _traceKey;
        public void* MappedData => _mappedData;

        public Silk.NET.Vulkan.Buffer Buffer => _buffer;
        public DeviceMemory Memory => _memory;
        public ulong Size => _size;

        private bool _nonCoherent;

        /// <param name="preferred">
        /// Optional memory type to try first (for example host-cached readback memory). When no such memory
        /// type exists, the buffer falls back to <paramref name="properties"/>.
        /// </param>
        public VulkanBuffer(Vk vk, Device device, PhysicalDevice physicalDevice, ulong size, BufferUsageFlags usage, MemoryPropertyFlags properties, string? debugName = null, MemoryPropertyFlags? preferred = null)
        {
            _vk = vk;
            _device = device;
            _size = size;
            _debugName = debugName;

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

            Result createResult = _vk.CreateBuffer(_device, &bufferInfo, null, out _buffer);
            if (createResult != Result.Success)
            {
                ThrowBufferFailure("create", size, createResult);
            }

            MemoryRequirements memReqs;
            _vk.GetBufferMemoryRequirements(_device, _buffer, out memReqs);

            uint memoryType;
            if (preferred is { } pref && TryFindMemoryType(physicalDevice, memReqs.MemoryTypeBits, pref, out uint preferredIndex))
            {
                memoryType = preferredIndex;
                // Cached memory without the coherent bit must be invalidated before the host reads it.
                _nonCoherent = !pref.HasFlag(MemoryPropertyFlags.HostCoherentBit);
            }
            else
            {
                memoryType = FindMemoryType(physicalDevice, memReqs.MemoryTypeBits, properties);
            }

            var allocInfo = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = memReqs.Size,
                MemoryTypeIndex = memoryType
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

            Result allocResult = _vk.AllocateMemory(_device, &allocInfo, null, out _memory);
            if (allocResult != Result.Success)
            {
                _vk.DestroyBuffer(_device, _buffer, null);
                _buffer = default;
                ThrowBufferFailure("allocate", size, allocResult);
            }

            _vk.BindBufferMemory(_device, _buffer, _memory, 0);

            if (properties.HasFlag(MemoryPropertyFlags.HostVisibleBit))
            {
                void* pData;
                _vk.MapMemory(_device, _memory, 0, size, 0, &pData);
                _mappedData = pData;
            }

            // Trace large buffers. Named growable pools upsert; dispose clears the row.
            if (memReqs.Size >= 256 * 1024)
            {
                try
                {
                    string hostOrDevice = properties.HasFlag(MemoryPropertyFlags.HostVisibleBit) ? "HostVisible" : "DeviceLocal";
                    bool named = !string.IsNullOrWhiteSpace(debugName);
                    // Particle pools are NoteGpuResourceLive'd by ParticleSystemManager.
                    if (!(named && debugName!.StartsWith("particles.", StringComparison.Ordinal)))
                    {
                        string name = named ? debugName! : $"vk.Buffer {memReqs.Size}";
                        // Named buffers replace a single live row; anonymous still get a unique key cleared on Dispose.
                        bool live = named;
                        _traceKey = ResourceLoadTrace.NoteGpuResource(name, (long)memReqs.Size, hostOrDevice, replaceLive: live);
                    }
                }
                catch { /* ignore */ }
            }
        }

        private static void ThrowBufferFailure(string operation, ulong size, Result result)
        {
            string msg = $"Failed to {operation} Vulkan buffer ({size} bytes): {result}";
            if (result is Result.ErrorOutOfDeviceMemory or Result.ErrorOutOfHostMemory)
                throw new GpuOutOfMemoryException(msg);
            throw new Exception(msg);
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

        /// <summary>
        /// Makes GPU writes visible to the host. Needed before reading a non-coherent mapped buffer, after the
        /// GPU work that wrote it has finished (its fence has signalled).
        /// </summary>
        public void InvalidateHostRange()
        {
            if (!_nonCoherent || _mappedData == null || _memory.Handle == 0)
                return;
            var range = new MappedMemoryRange
            {
                SType = StructureType.MappedMemoryRange,
                Memory = _memory,
                Offset = 0,
                Size = ~0UL // VK_WHOLE_SIZE
            };
            _vk.InvalidateMappedMemoryRanges(_device, 1, &range);
        }

        private bool TryFindMemoryType(PhysicalDevice physicalDevice, uint typeFilter, MemoryPropertyFlags properties, out uint index)
        {
            PhysicalDeviceMemoryProperties memProperties;
            _vk.GetPhysicalDeviceMemoryProperties(physicalDevice, out memProperties);
            for (uint i = 0; i < memProperties.MemoryTypeCount; i++)
            {
                if ((typeFilter & (1 << (int)i)) != 0 && (memProperties.MemoryTypes[(int)i].PropertyFlags & properties) == properties)
                {
                    index = i;
                    return true;
                }
            }
            index = 0;
            return false;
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
            try
            {
                if (!string.IsNullOrEmpty(_traceKey))
                    ResourceLoadTrace.ClearGpuResourceKey(_traceKey);
                else if (!string.IsNullOrEmpty(_debugName))
                    ResourceLoadTrace.ClearGpuResourceLive(_debugName);
            }
            catch { /* ignore */ }
            _traceKey = null;

            if (_mappedData != null) _vk.UnmapMemory(_device, _memory);
            _mappedData = null;
            if (_buffer.Handle != 0)
            {
                _vk.DestroyBuffer(_device, _buffer, null);
                _buffer = default;
            }
            if (_memory.Handle != 0)
            {
                _vk.FreeMemory(_device, _memory, null);
                _memory = default;
            }
        }
    }
}
