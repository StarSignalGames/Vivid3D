using System;
using Virtual3D.Draw;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Virtual3D.Graphics.Vulkan
{
    /// <summary>
    /// Vulkan GPU buffer wrapping <see cref="VulkanBuffer"/>.
    /// </summary>
    public unsafe sealed class GPUBufferVK : GPUBuffer
    {
        private VulkanBuffer? _buffer;
        private readonly GPUBufferUsage _usage;
        private readonly GPUBufferUsageFlags _usageFlags;
        private readonly GPUMemoryUsage _memoryUsage;
        private readonly bool _ownsHandle;
        private bool _disposed;

        public override nint NativeHandle => _buffer != null ? (nint)(long)_buffer.Buffer.Handle : 0;
        public override ulong SizeBytes => _buffer?.Size ?? 0;
        public override GPUBufferUsage Usage => _usage;
        public override GPUBufferUsageFlags UsageFlags => _usageFlags;
        public override GPUMemoryUsage MemoryUsage => _memoryUsage;
        public override ulong DeviceAddress => _buffer != null && (_usageFlags & GPUBufferUsageFlags.ShaderDeviceAddress) != 0
            ? _buffer.GetDeviceAddress()
            : 0;
        public override void* MappedData => _buffer != null ? _buffer.MappedData : null;

        internal VkBuffer VkBuffer => _buffer!.Buffer;
        /// <summary>Underlying engine buffer for gradual migration of VulkanBuffer-typed fields.</summary>
        internal VulkanBuffer Inner => _buffer!;

        internal GPUBufferVK(VulkanBuffer buffer, GPUBufferUsage usage, GPUMemoryUsage memoryUsage, GPUBufferUsageFlags? usageFlags = null, bool ownsHandle = true)
        {
            _buffer = buffer;
            _usage = usage;
            _usageFlags = usageFlags ?? VulkanConversions.FromLegacy(usage);
            _memoryUsage = memoryUsage;
            _ownsHandle = ownsHandle;
        }

        internal static GPUBufferVK WrapExisting(
            GraphicsAPIVK api,
            VulkanBuffer buffer,
            GPUBufferUsage usage = GPUBufferUsage.Vertex,
            GPUMemoryUsage memoryUsage = GPUMemoryUsage.DeviceLocal,
            GPUBufferUsageFlags? usageFlags = null)
        {
            ArgumentNullException.ThrowIfNull(api);
            ArgumentNullException.ThrowIfNull(buffer);
            return new GPUBufferVK(buffer, usage, memoryUsage, usageFlags, ownsHandle: false);
        }

        /// <summary>
        /// Transfers ownership of the underlying <see cref="VulkanBuffer"/> out of this wrapper.
        /// Used by gradual migrations that still store legacy <see cref="VulkanBuffer"/> fields.
        /// </summary>
        internal VulkanBuffer DetachInner()
        {
            ThrowIfDisposed();
            var buffer = _buffer!;
            _buffer = null;
            _disposed = true;
            GC.SuppressFinalize(this);
            return buffer;
        }

        public override void Write(ulong dstOffset, void* src, ulong sizeBytes)
        {
            ThrowIfDisposed();
            if (src == null || sizeBytes == 0)
                return;
            _buffer!.CopyFromAt(src, dstOffset, sizeBytes);
        }

        public override void FlushMappedRange(ulong offset, ulong size)
        {
            ThrowIfDisposed();
            // Host-coherent Draw2D VBOs do not need an explicit flush.
            _ = offset;
            _ = size;
        }

        public override void Dispose()
        {
            if (_disposed)
                return;
            if (_ownsHandle)
                _buffer?.Dispose();
            _buffer = null;
            _disposed = true;
            GC.SuppressFinalize(this);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(GPUBufferVK));
        }
    }
}
