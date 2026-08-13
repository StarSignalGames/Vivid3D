using System;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;

namespace Virtual3D.Graphics.DX12
{
    /// <summary>
    /// Direct3D 12 buffer backed by a committed ID3D12Resource (UPLOAD heap for host-visible,
    /// DEFAULT heap for device-local; device-local writes go through a temporary staging buffer).
    /// </summary>
    public unsafe sealed class GPUBufferDX12 : GPUBuffer
    {
        private readonly GraphicsAPIDX12 _api;
        internal ComPtr<ID3D12Resource> Resource;
        private void* _mapped;
        private readonly ulong _sizeBytes;
        private readonly GPUBufferUsage _usage;
        private readonly GPUMemoryUsage _memoryUsage;
        private bool _disposed;

        internal GPUBufferUsageFlags? UsageFlagsOverride;

        public override nint NativeHandle => (nint)Resource.Handle;
        public override ulong SizeBytes => _sizeBytes;
        public override GPUBufferUsage Usage => _usage;
        public override GPUBufferUsageFlags UsageFlags => UsageFlagsOverride ?? (_usage switch
        {
            GPUBufferUsage.Index => GPUBufferUsageFlags.Index,
            GPUBufferUsage.Uniform => GPUBufferUsageFlags.Uniform,
            GPUBufferUsage.Staging => GPUBufferUsageFlags.Staging,
            GPUBufferUsage.Storage => GPUBufferUsageFlags.Storage,
            _ => GPUBufferUsageFlags.Vertex
        });
        public override GPUMemoryUsage MemoryUsage => _memoryUsage;
        public override ulong DeviceAddress => Resource.Handle != null ? Resource.Handle->GetGPUVirtualAddress() : 0;
        public override void* MappedData => _mapped;

        internal ulong GpuVirtualAddress => DeviceAddress;

        private DescriptorAllocation? _structuredSrv;
        /// <summary>Descriptor-heap index for SM6.6 ResourceDescriptorHeap bindless pulls (0 if not created).</summary>
        internal uint BindlessSrvIndex => _structuredSrv?.Index ?? 0;

        /// <summary>Tracked D3D12 resource state for DeviceLocal buffers (ignored for UPLOAD heaps).</summary>
        internal ResourceStates CurrentState;

        /// <summary>Create (or return) a structured-buffer SRV in the shader-visible heap for bindless indexing.</summary>
        internal uint EnsureStructuredSrv(uint structureStride)
        {
            if (_structuredSrv is { } existing)
                return existing.Index;

            var alloc = _api.CbvSrvUavHeap.Allocate();
            uint stride = Math.Max(1u, structureStride);
            uint numElements = (uint)(_sizeBytes / stride);
            var srvDesc = new ShaderResourceViewDesc
            {
                Format = Silk.NET.DXGI.Format.FormatUnknown,
                ViewDimension = SrvDimension.SrvDimensionBuffer,
                Shader4ComponentMapping = 0x1688
            };
            srvDesc.Anonymous.Buffer.FirstElement = 0;
            srvDesc.Anonymous.Buffer.NumElements = Math.Max(1u, numElements);
            srvDesc.Anonymous.Buffer.StructureByteStride = stride;
            srvDesc.Anonymous.Buffer.Flags = BufferSrvFlags.BufferSrvFlagNone;
            _api.Device.Handle->CreateShaderResourceView(Resource.Handle, &srvDesc, alloc.Cpu);
            _structuredSrv = alloc;
            return alloc.Index;
        }

        internal GPUBufferDX12(GraphicsAPIDX12 api, ulong sizeBytes, GPUBufferUsage usage, GPUMemoryUsage memoryUsage)
        {
            _api = api;
            _sizeBytes = Math.Max(1ul, sizeBytes);
            _usage = usage;
            _memoryUsage = memoryUsage;

            bool hostVisible = memoryUsage == GPUMemoryUsage.HostVisible;
            var heapProps = new HeapProperties
            {
                Type = hostVisible ? Silk.NET.Direct3D12.HeapType.HeapTypeUpload : Silk.NET.Direct3D12.HeapType.HeapTypeDefault
            };

            var resourceDesc = new ResourceDesc
            {
                Dimension = ResourceDimension.ResourceDimensionBuffer,
                Alignment = 0,
                Width = _sizeBytes,
                Height = 1,
                DepthOrArraySize = 1,
                MipLevels = 1,
                Format = Silk.NET.DXGI.Format.FormatUnknown,
                SampleDesc = new Silk.NET.DXGI.SampleDesc(1, 0),
                Layout = TextureLayout.TextureLayoutRowMajor,
                Flags = usage == GPUBufferUsage.Storage
                    ? ResourceFlags.ResourceFlagAllowUnorderedAccess
                    : ResourceFlags.ResourceFlagNone
            };

            var initialState = hostVisible ? ResourceStates.ResourceStateGenericRead : ResourceStates.ResourceStateCommon;
            CurrentState = initialState;

            int hr = api.Device.CreateCommittedResource(&heapProps, HeapFlags.HeapFlagNone, &resourceDesc, initialState, null, out Resource);
            SilkMarshal.ThrowHResult(hr);

            if (hostVisible)
            {
                void* mapped = null;
                Resource.Handle->Map(0, (Silk.NET.Direct3D12.Range*)null, &mapped);
                _mapped = mapped;
            }
        }

        public override void Write(ulong dstOffset, void* src, ulong sizeBytes)
        {
            ThrowIfDisposed();
            if (src == null || sizeBytes == 0)
                return;
            if (dstOffset + sizeBytes > _sizeBytes)
                throw new ArgumentOutOfRangeException(nameof(sizeBytes));

            if (_mapped != null)
            {
                Buffer.MemoryCopy(src, (byte*)_mapped + dstOffset, _sizeBytes - dstOffset, sizeBytes);
                return;
            }

            using var staging = new GPUBufferDX12(_api, sizeBytes, GPUBufferUsage.Staging, GPUMemoryUsage.HostVisible);
            staging.Write(0, src, sizeBytes);
            _api.ExecuteImmediate(QueueKind.Graphics, cmd => cmd.CopyBuffer(staging, this, 0, dstOffset, sizeBytes));
        }

        public override void FlushMappedRange(ulong offset, ulong size)
        {
            ThrowIfDisposed();
            // UPLOAD heaps are host-coherent from the GPU's perspective; no explicit flush needed.
            _ = offset;
            _ = size;
        }

        public override void Dispose()
        {
            if (_disposed)
                return;
            if (_structuredSrv is { } srv)
            {
                _api.CbvSrvUavHeap.Free(srv);
                _structuredSrv = null;
            }
            if (_mapped != null)
            {
                Resource.Handle->Unmap(0, (Silk.NET.Direct3D12.Range*)null);
                _mapped = null;
            }
            Resource.Dispose();
            _disposed = true;
            GC.SuppressFinalize(this);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(GPUBufferDX12));
        }
    }
}
