using System;

namespace Virtual3D.Graphics
{
    /// <summary>
    /// Abstract GPU buffer (vertex / index / staging / storage / uniform).
    /// </summary>
    public abstract unsafe class GPUBuffer : IDisposable
    {
        /// <summary>Raw native handle (VkBuffer / ID3D12Resource*).</summary>
        public abstract nint NativeHandle { get; }

        public abstract ulong SizeBytes { get; }
        public abstract GPUBufferUsage Usage { get; }
        public abstract GPUBufferUsageFlags UsageFlags { get; }
        public abstract GPUMemoryUsage MemoryUsage { get; }

        /// <summary>Device address when created with ShaderDeviceAddress; otherwise 0.</summary>
        public abstract ulong DeviceAddress { get; }

        /// <summary>
        /// Persistent host mapping when MemoryUsage == HostVisible; otherwise null.
        /// </summary>
        public abstract void* MappedData { get; }

        public abstract void Write(ulong dstOffset, void* src, ulong sizeBytes);
        public abstract void FlushMappedRange(ulong offset, ulong size);

        public abstract void Dispose();
    }
}
